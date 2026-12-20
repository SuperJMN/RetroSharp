namespace RetroSharp.Z80Family.Sdk;

using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// How a Z80-family cartridge's battery-backed RAM is reached: the cartridge (<see cref="BatteryRamCartridge"/>), the
/// register a byte opens the RAM through (a write of 0 closes it), and where the RAM appears.
/// </summary>
internal sealed record Z80FamilyBatteryRamHardware(
    BatteryRamCartridge Cartridge,
    ushort Register,
    byte Open,
    ushort Start);

/// <summary>
/// The cartridge RAM's hardware work (<see cref="TargetIntrinsicCatalog.BatteryRam"/>) on the Game Boy, the Master System
/// and the Game Gear: a call loads its operands and calls one of three routines, which open the RAM, copy, and close it
/// again, so a power-off while the game runs finds it closed. What every target decides the same way is
/// <see cref="BatteryRamWork"/>'s; only the hardware (<see cref="Z80FamilyBatteryRamHardware"/>) differs between these
/// targets. The target emits the routines (<see cref="EmitRoutines"/>) with its fixed routines: on the Master System the
/// open RAM hides the ROM bank in slot 2, so the routines and what they read lie in slots 0 and 1, and the interrupt
/// handlers read nothing of slot 2.
/// </summary>
internal sealed class Z80FamilyBatteryRam
{
    private const string CopyLabel = "battery_ram_copy";
    private const string ReadLabel = "battery_ram_read_byte";
    private const string WriteLabel = "battery_ram_write_byte";

    // The copy loop counts in one byte.
    private const int LongestCopy = 255;

    private readonly Z80FamilyBuilder builder;
    private readonly Z80FamilyLanguageCompiler core;
    private readonly Z80FamilyLanguageProgram program;
    private readonly SdkResourceDeclarationRegistry resourceDeclarations;
    private readonly Z80FamilyBatteryRamHardware hardware;
    private readonly BatteryRamWork work;

    internal Z80FamilyBatteryRam(
        Z80FamilyBuilder builder,
        Z80FamilyLanguageCompiler core,
        Z80FamilyLanguageProgram program,
        SdkResourceDeclarationRegistry resourceDeclarations,
        Z80FamilyBatteryRamHardware hardware,
        bool isUsed)
    {
        this.builder = builder;
        this.core = core;
        this.program = program;
        this.resourceDeclarations = resourceDeclarations;
        this.hardware = hardware;
        work = new BatteryRamWork(hardware.Cartridge, isUsed);
    }

    /// <summary>Whether the program calls the hardware work (<see cref="IsCalledBy"/>), which so needs the routines and the cartridge.</summary>
    internal bool IsUsed => work.IsUsed;

    /// <summary>
    /// The cartridge RAM of a program that calls its hardware work, with the storages it copies to and from it; null for
    /// any other program.
    /// </summary>
    internal BatteryRamUse? Use => work.Use;

    /// <summary>
    /// The routines a call enters, when the program uses them. The copy: DE = from, HL = to, B = bytes (1-255); clobbers
    /// A, B, DE and HL. The byte read: DE = place, A = its byte; clobbers DE. The byte write: DE = place, B = the byte;
    /// clobbers A and DE.
    /// </summary>
    internal void EmitRoutines()
    {
        if (!IsUsed)
        {
            return;
        }

        builder.Label(CopyLabel);
        EmitOpen();
        builder.CopyBBytesFromDeToHl();
        EmitCloseAndReturn();

        builder.Label(ReadLabel);
        EmitPlaceInDe();
        EmitOpen();
        builder.Emit(0x1A); // LD A,(DE)
        builder.LoadEFromA();
        EmitClose();
        builder.LoadAFromE();
        builder.Emit(0xC9); // RET

        builder.Label(WriteLabel);
        EmitPlaceInDe();
        EmitOpen();
        builder.LoadAFromB();
        builder.Emit(0x12); // LD (DE),A
        EmitCloseAndReturn();
    }

    /// <summary>
    /// battery_ram_out(at, storage) and battery_ram_in(at, ref storage): the storage's bytes, in the order its type declares
    /// them, to or from the RAM's bytes from at on. Clobbers A, B, DE and HL.
    /// </summary>
    internal void EmitCopy(FunctionSyntax function, FunctionCall call, bool writes)
    {
        foreach (var chunk in work.Place(function, call, program.TargetIntrinsics, resourceDeclarations, core.StorageRuns, hardware.Start, LongestCopy))
        {
            builder.LoadDe((ushort)(writes ? chunk.InStorage : chunk.InRam));
            builder.LoadHl((ushort)(writes ? chunk.InRam : chunk.InStorage));
            builder.Emit(0x06, (byte)chunk.Length); // LD B,n
            builder.JumpAbsolute(0xCD, CopyLabel); // CALL
        }
    }

    /// <summary>battery_ram_read(at): A = the byte at at. Clobbers DE and what evaluating at clobbers.</summary>
    internal void EmitRead(FunctionCall call)
    {
        core.EmitWordOperandToDe(call.Parameters.Single());
        builder.JumpAbsolute(0xCD, ReadLabel); // CALL
    }

    /// <summary>battery_ram_write(at, value): the byte at at holds value; at is evaluated first. Clobbers A, B and DE.</summary>
    internal void EmitWrite(FunctionCall call)
    {
        var args = call.Parameters.ToList();
        core.EmitWordOperandToDe(args[0]);
        core.PushTemporaryDe();
        core.EmitExpressionToA(args[1]);
        core.PopTemporaryDe();
        builder.LoadBFromA();
        builder.JumpAbsolute(0xCD, WriteLabel); // CALL
    }

    /// <summary>Whether the program calls the cartridge RAM's hardware work (<see cref="BatteryRamWork.IsCalledBy"/>).</summary>
    internal static bool IsCalledBy(Z80FamilyLanguageProgram program) => BatteryRamWork.IsCalledBy(program.Functions, program.TargetIntrinsics);

    // DE = the address of the RAM's byte at the place in DE, which wraps at the RAM's size, so no place lies outside it.
    private void EmitPlaceInDe()
    {
        builder.LoadAFromD();
        builder.AndImmediate((hardware.Cartridge.Bytes - 1) >> 8);
        builder.OrImmediate(hardware.Start >> 8);
        builder.LoadDFromA();
    }

    private void EmitOpen()
    {
        builder.LoadAImmediate(hardware.Open);
        builder.StoreA(hardware.Register);
    }

    private void EmitClose()
    {
        builder.XorA();
        builder.StoreA(hardware.Register);
    }

    private void EmitCloseAndReturn()
    {
        EmitClose();
        builder.Emit(0xC9); // RET
    }
}
