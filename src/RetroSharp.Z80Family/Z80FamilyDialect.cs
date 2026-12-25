namespace RetroSharp.Z80Family;

/// <summary>The unit a dialect counts instruction cost in.</summary>
internal enum Z80FamilyCycleUnit
{
    /// <summary>SM83 machine cycles (four clock periods each).</summary>
    MachineCycles,

    /// <summary>Z80 T-states (one clock period each).</summary>
    TStates,
}

/// <summary>The bytes of one encoded operation and what executing it once costs.</summary>
internal sealed record Z80FamilyInstruction(byte[] Bytes, int Cycles);

/// <summary>
/// Encodes the operations whose bytes differ between the SM83 and the Z80 (ADR 0004). Shared code
/// asks for the operation, not the instruction; every other helper of
/// <see cref="Z80FamilyBuilder"/> uses an encoding identical in both CPUs.
/// </summary>
internal abstract class Z80FamilyDialect
{
    public abstract Z80FamilyCycleUnit CycleUnit { get; }

    /// <summary>A = (address), in the shortest form the CPU has for that address.</summary>
    public abstract Z80FamilyInstruction LoadAAbsolute(ushort address);

    /// <summary>(address) = A, in the shortest form the CPU has for that address.</summary>
    public abstract Z80FamilyInstruction StoreAAbsolute(ushort address);

    /// <summary>
    /// Whether the byte at <paramref name="address"/> reads back what was stored there, unlike a hardware
    /// register: work RAM on both CPUs, and the SM83's high RAM.
    /// </summary>
    public virtual bool ReadsBackStores(ushort address) => address is >= 0xC000 and <= 0xDFFF;

    /// <summary>
    /// A = ($FF00 + offset). The high page holds SM83 I/O registers; a dialect without one rejects
    /// the operation rather than touching whatever hardware sits at that address.
    /// </summary>
    public abstract Z80FamilyInstruction LoadAHighPage(byte offset);

    /// <summary>($FF00 + offset) = A. See <see cref="LoadAHighPage"/>.</summary>
    public abstract Z80FamilyInstruction StoreAHighPage(byte offset);

    /// <summary>($FF00 + C) = A. See <see cref="LoadAHighPage"/>.</summary>
    public abstract Z80FamilyInstruction StoreAHighPageC();

    /// <summary>A = (HL), then HL += 1.</summary>
    public abstract Z80FamilyInstruction LoadAFromHlIncrement();

    /// <summary>(HL) = A, then HL += 1.</summary>
    public abstract Z80FamilyInstruction StoreAToHlIncrement();

    /// <summary>A = (HL), then HL -= 1.</summary>
    public abstract Z80FamilyInstruction LoadAFromHlDecrement();

    /// <summary>(HL) = A, then HL -= 1.</summary>
    public abstract Z80FamilyInstruction StoreAToHlDecrement();

    /// <summary>Swaps the nibbles of A. Flags are undefined afterwards.</summary>
    public abstract Z80FamilyInstruction SwapA();

    /// <summary>HL = SP + offset. Flags are undefined afterwards.</summary>
    public abstract Z80FamilyInstruction LoadHlFromSpOffset(sbyte offset);

    /// <summary>
    /// Copies B bytes (1..255) from DE to HL, steps both pointers in the given direction, leaves B zero, and clobbers A;
    /// flags are undefined afterwards. The loop branches backward over itself, so it must stay in one
    /// program bank. Cycles are per copied byte, counting the taken branch.
    /// </summary>
    public abstract Z80FamilyInstruction CopyBBytesFromDeToHl(bool backward = false);

    /// <summary>
    /// B -= 1, then a relative jump by <paramref name="displacement"/> when B is not zero. Flags are
    /// undefined afterwards. Cycles count the taken branch.
    /// </summary>
    public abstract Z80FamilyInstruction DecrementBJumpIfNotZero(sbyte displacement);

    /// <summary>HL = (address), low byte first. Clobbers A; flags are kept.</summary>
    public abstract Z80FamilyInstruction LoadHlAbsolute(ushort address);

    /// <summary>(address) = HL, low byte first. Clobbers A; flags are kept.</summary>
    public abstract Z80FamilyInstruction StoreHlAbsolute(ushort address);

    /// <summary>DE = (address), low byte first. Keeps HL and flags; may clobber A.</summary>
    public abstract Z80FamilyInstruction LoadDeAbsolute(ushort address);

    /// <summary>(address) = DE, low byte first. Keeps HL and flags; may clobber A.</summary>
    public abstract Z80FamilyInstruction StoreDeAbsolute(ushort address);

    /// <summary>BC = (address), low byte first. Keeps HL, DE and flags; may clobber A.</summary>
    public abstract Z80FamilyInstruction LoadBcAbsolute(ushort address);

    /// <summary>HL = HL - DE. Keeps DE; may clobber A and flags.</summary>
    public abstract Z80FamilyInstruction SubtractDeFromHl();
}

/// <summary>The Game Boy CPU encodings, in machine cycles.</summary>
internal sealed class Sm83Dialect : Z80FamilyDialect
{
    public static Sm83Dialect Instance { get; } = new();

    public override Z80FamilyCycleUnit CycleUnit => Z80FamilyCycleUnit.MachineCycles;

    // The high page ($FF00-$FFFF) takes the two-byte LDH form, which is a machine cycle shorter.
    public override Z80FamilyInstruction LoadAAbsolute(ushort address) =>
        address >= 0xFF00 ? LoadAHighPage(Low(address)) : new([0xFA, Low(address), High(address)], 4);

    public override Z80FamilyInstruction StoreAAbsolute(ushort address) =>
        address >= 0xFF00 ? StoreAHighPage(Low(address)) : new([0xEA, Low(address), High(address)], 4);

    // The high RAM below the interrupt-enable register.
    public override bool ReadsBackStores(ushort address) => base.ReadsBackStores(address) || address is >= 0xFF80 and <= 0xFFFE;

    public override Z80FamilyInstruction LoadAHighPage(byte offset) => new([0xF0, offset], 3);

    public override Z80FamilyInstruction StoreAHighPage(byte offset) => new([0xE0, offset], 3);

    public override Z80FamilyInstruction StoreAHighPageC() => new([0xE2], 2);

    public override Z80FamilyInstruction LoadAFromHlIncrement() => new([0x2A], 2);

    public override Z80FamilyInstruction StoreAToHlIncrement() => new([0x22], 2);

    public override Z80FamilyInstruction LoadAFromHlDecrement() => new([0x3A], 2);

    public override Z80FamilyInstruction StoreAToHlDecrement() => new([0x32], 2);

    public override Z80FamilyInstruction SwapA() => new([0xCB, 0x37], 2);

    public override Z80FamilyInstruction LoadHlFromSpOffset(sbyte offset) => new([0xF8, unchecked((byte)offset)], 3);

    // LD A,(DE); LD (HL+/-),A; INC/DEC DE; DEC B; JR NZ,-6.
    public override Z80FamilyInstruction CopyBBytesFromDeToHl(bool backward = false) =>
        new([0x1A, backward ? (byte)0x32 : (byte)0x22, backward ? (byte)0x1B : (byte)0x13, 0x05, 0x20, 0xFA], 10);

    // DEC B; JR NZ,d.
    public override Z80FamilyInstruction DecrementBJumpIfNotZero(sbyte displacement) =>
        new([0x05, 0x20, unchecked((byte)displacement)], 4);

    // LD HL,address; LD A,(HL+); LD H,(HL); LD L,A.
    public override Z80FamilyInstruction LoadHlAbsolute(ushort address) =>
        new([0x21, Low(address), High(address), 0x2A, 0x66, 0x6F], 8);

    // LD A,L; LD (address),A; LD A,H; LD (address+1),A.
    public override Z80FamilyInstruction StoreHlAbsolute(ushort address)
    {
        var low = StoreAAbsolute(address);
        var high = StoreAAbsolute(unchecked((ushort)(address + 1)));
        return new([0x7D, .. low.Bytes, 0x7C, .. high.Bytes], 1 + low.Cycles + 1 + high.Cycles);
    }

    // LD A,(address); LD E,A; LD A,(address+1); LD D,A.
    public override Z80FamilyInstruction LoadDeAbsolute(ushort address)
    {
        var low = LoadAAbsolute(address);
        var high = LoadAAbsolute(unchecked((ushort)(address + 1)));
        return new([.. low.Bytes, 0x5F, .. high.Bytes, 0x57], low.Cycles + 1 + high.Cycles + 1);
    }

    // LD A,E; LD (address),A; LD A,D; LD (address+1),A.
    public override Z80FamilyInstruction StoreDeAbsolute(ushort address)
    {
        var low = StoreAAbsolute(address);
        var high = StoreAAbsolute(unchecked((ushort)(address + 1)));
        return new([0x7B, .. low.Bytes, 0x7A, .. high.Bytes], 1 + low.Cycles + 1 + high.Cycles);
    }

    // LD A,(address); LD C,A; LD A,(address+1); LD B,A.
    public override Z80FamilyInstruction LoadBcAbsolute(ushort address)
    {
        var low = LoadAAbsolute(address);
        var high = LoadAAbsolute(unchecked((ushort)(address + 1)));
        return new([.. low.Bytes, 0x4F, .. high.Bytes, 0x47], low.Cycles + 1 + high.Cycles + 1);
    }

    // LD A,L; SUB E; LD L,A; LD A,H; SBC A,D; LD H,A.
    public override Z80FamilyInstruction SubtractDeFromHl() =>
        new([0x7D, 0x93, 0x6F, 0x7C, 0x9A, 0x67], 6);

    private static byte Low(ushort value) => (byte)(value & 0xFF);

    private static byte High(ushort value) => (byte)(value >> 8);
}

/// <summary>The Master System and Game Gear CPU encodings, in T-states.</summary>
internal sealed class Z80Dialect : Z80FamilyDialect
{
    public static Z80Dialect Instance { get; } = new();

    public override Z80FamilyCycleUnit CycleUnit => Z80FamilyCycleUnit.TStates;

    public override Z80FamilyInstruction LoadAAbsolute(ushort address) => new([0x3A, Low(address), High(address)], 13);

    public override Z80FamilyInstruction StoreAAbsolute(ushort address) => new([0x32, Low(address), High(address)], 13);

    // $FFFC-$FFFF are the Sega mapper registers, so a high-page access would switch banks.
    public override Z80FamilyInstruction LoadAHighPage(byte offset) => throw NoHighPage();

    public override Z80FamilyInstruction StoreAHighPage(byte offset) => throw NoHighPage();

    public override Z80FamilyInstruction StoreAHighPageC() => throw NoHighPage();

    // LD A,(HL); INC HL.
    public override Z80FamilyInstruction LoadAFromHlIncrement() => new([0x7E, 0x23], 13);

    // LD (HL),A; INC HL.
    public override Z80FamilyInstruction StoreAToHlIncrement() => new([0x77, 0x23], 13);

    // LD A,(HL); DEC HL.
    public override Z80FamilyInstruction LoadAFromHlDecrement() => new([0x7E, 0x2B], 13);

    // LD (HL),A; DEC HL.
    public override Z80FamilyInstruction StoreAToHlDecrement() => new([0x77, 0x2B], 13);

    // RLCA x4 rotates A by four bits, which swaps its nibbles.
    public override Z80FamilyInstruction SwapA() => new([0x07, 0x07, 0x07, 0x07], 16);

    // LD HL,offset; ADD HL,SP.
    public override Z80FamilyInstruction LoadHlFromSpOffset(sbyte offset)
    {
        var value = unchecked((ushort)(short)offset);
        return new([0x21, Low(value), High(value), 0x39], 21);
    }

    // LD A,(DE); LD (HL),A; INC/DEC HL; INC/DEC DE; DJNZ -6. LDIR would be faster but counts in BC and copies
    // from HL to DE, so it cannot keep this operation's contract.
    public override Z80FamilyInstruction CopyBBytesFromDeToHl(bool backward = false) =>
        new([0x1A, 0x77, backward ? (byte)0x2B : (byte)0x23, backward ? (byte)0x1B : (byte)0x13, 0x10, 0xFA], 39);

    // DJNZ d.
    public override Z80FamilyInstruction DecrementBJumpIfNotZero(sbyte displacement) =>
        new([0x10, unchecked((byte)displacement)], 13);

    // LD HL,(address).
    public override Z80FamilyInstruction LoadHlAbsolute(ushort address) => new([0x2A, Low(address), High(address)], 16);

    // LD (address),HL.
    public override Z80FamilyInstruction StoreHlAbsolute(ushort address) => new([0x22, Low(address), High(address)], 16);

    // LD DE,(address).
    public override Z80FamilyInstruction LoadDeAbsolute(ushort address) => new([0xED, 0x5B, Low(address), High(address)], 20);

    // LD (address),DE.
    public override Z80FamilyInstruction StoreDeAbsolute(ushort address) => new([0xED, 0x53, Low(address), High(address)], 20);

    // LD BC,(address).
    public override Z80FamilyInstruction LoadBcAbsolute(ushort address) => new([0xED, 0x4B, Low(address), High(address)], 20);

    // OR A; SBC HL,DE.
    public override Z80FamilyInstruction SubtractDeFromHl() => new([0xB7, 0xED, 0x52], 19);

    private static NotSupportedException NoHighPage() =>
        new("The Z80 has no SM83 high I/O page; hardware access belongs to the target's own lowering.");

    private static byte Low(ushort value) => (byte)(value & 0xFF);

    private static byte High(ushort value) => (byte)(value >> 8);
}
