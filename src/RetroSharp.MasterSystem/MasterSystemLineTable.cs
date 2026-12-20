namespace RetroSharp.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Equal-length lines of read-only data, such as a world's tile columns or its flag rows, behind a
/// table with one pointer per line. Lines that fit one 16 KiB bank with their table are one blob
/// with 2-byte pointers.
/// </summary>
/// <remarks>
/// A larger set is split across consecutive data banks. Every one of those banks starts with the
/// same table, whose 3-byte entries add the line's bank to its pointer, and then holds as many
/// whole lines as fit. A reader that maps any of those banks can therefore walk the table and map
/// the bank of the line it needs. Only a table that actually spans multiple banks is bank-aligned;
/// a table that fits in one bank packs into shared data banks.
///
/// In a program that activates worlds (#2271, #4577), every table of a kind takes the 3-byte entries
/// once one of them is split (<paramref name="split"/>), so one reader walks any of them, and the
/// reader finds the active table's start and end in RAM (<paramref name="activeStart"/>,
/// <paramref name="activeEnd"/>).
/// </remarks>
public sealed class MasterSystemLineTable(
    string label,
    string endLabel,
    int count,
    int lineLength,
    Func<int, byte[]> line,
    bool? split = null,
    ushort? activeStart = null,
    ushort? activeEnd = null)
{
    private const int PointerBytes = 2;
    private const int SplitEntryBytes = 3;

    /// <summary>Whether <paramref name="count"/> lines of <paramref name="lineLength"/> bytes need a split multi-bank table.</summary>
    public static bool IsSplitFor(int count, int lineLength) =>
        (PointerBytes * count) + (count * lineLength) > MasterSystemRomBuilder.BankSize;

    /// <summary>Whether the lines and their table take more than one bank, or its entries are a split table's.</summary>
    public bool IsSplit { get; } = split ?? IsSplitFor(count, lineLength);

    private int EntryBytes => IsSplit ? SplitEntryBytes : PointerBytes;

    // The lines each blob holds after its table: all of them in one bank, or as many as fit when split.
    private int LinesPerBlob => IsSplit ? (MasterSystemRomBuilder.BankSize - (SplitEntryBytes * count)) / lineLength : count;

    /// <summary>
    /// Whether some split layout fits: a bank holds the table and at least one line.
    /// </summary>
    public static bool Fits(int count, int lineLength) =>
        (SplitEntryBytes * count) + lineLength <= MasterSystemRomBuilder.BankSize;

    /// <summary>The data blobs for submission through <see cref="IZ80FamilyRomDataAllocator"/>.</summary>
    public IEnumerable<Z80FamilyRomDataBlob> RomDataBlobs() =>
        Blobs().Select(blob => new Z80FamilyRomDataBlob(blob.Label, blob.Length, blob.Labels, blob.Build, blob.BankAligned));

    /// <summary>
    /// The data blobs: one blob, or one bank-aligned blob per bank of a split table, each starting
    /// with the whole table. The blobs of a split table must be placed in consecutive banks.
    /// </summary>
    internal IEnumerable<MasterSystemDataBlob> Blobs()
    {
        if (IsSplit && !Fits(count, lineLength))
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Master System data '{label}' has {count} lines of {lineLength} bytes; a 16 KiB bank cannot hold its table and one line.");
        }

        var tableLength = EntryBytes * count;
        var perBlob = LinesPerBlob;
        var blobs = (count + perBlob - 1) / perBlob;
        for (var blob = 0; blob < blobs; blob++)
        {
            var currentBlob = blob;
            var first = blob * perBlob;
            var lines = Math.Min(perBlob, count - first);
            var blobLabel = blob == 0 ? label : $"{label}_bank{blob}";
            var labels = blob == 0
                ? new Dictionary<string, int> { [label] = 0, [endLabel] = tableLength }
                : new Dictionary<string, int> { [blobLabel] = 0 };
            yield return new MasterSystemDataBlob(
                blobLabel,
                tableLength + (lines * lineLength),
                labels,
                (address, ownBank) =>
                {
                    var firstBank = ownBank - currentBlob;
                    var bytes = new byte[tableLength + (lines * lineLength)];
                    for (var index = 0; index < count; index++)
                    {
                        var entry = index * EntryBytes;
                        var lineAddress = address + tableLength + ((index % perBlob) * lineLength);
                        bytes[entry] = (byte)lineAddress;
                        bytes[entry + 1] = (byte)(lineAddress >> 8);
                        if (IsSplit)
                        {
                            bytes[entry + 2] = (byte)(firstBank + (index / perBlob));
                        }
                    }

                    for (var index = 0; index < lines; index++)
                    {
                        line(first + index).CopyTo(bytes, tableLength + (index * lineLength));
                    }

                    return bytes;
                })
            {
                BankAligned = blobs > 1,
            };
        }
    }

    /// <summary>HL = line index: HL = the address of its table entry. Clobbers DE.</summary>
    public void EmitEntryAddressToHl(IZ80FamilyCodeBuilder builder)
    {
        if (IsSplit)
        {
            builder.Emit(0x54); // LD D,H
            builder.Emit(0x5D); // LD E,L
            builder.Emit(0x29); // ADD HL,HL
            builder.AddHlDe();
        }
        else
        {
            builder.Emit(0x29); // ADD HL,HL
        }

        if (activeStart is { } start)
        {
            builder.LoadDeAbsolute(start);
        }
        else
        {
            builder.LoadDeLabel(label);
        }

        builder.AddHlDe();
    }

    /// <summary>
    /// HL = a table entry, with a bank holding the table mapped: DE = the line's first byte, and a
    /// split table maps the line's bank. Leaves HL on the entry's last byte and clobbers A.
    /// </summary>
    public void EmitReadEntryToDe(IZ80FamilyCodeBuilder builder)
    {
        builder.Emit(0x5E); // LD E,(HL)
        builder.IncrementHl();
        builder.Emit(0x56); // LD D,(HL)
        if (IsSplit)
        {
            builder.IncrementHl();
            builder.LoadAFromHl();
            EmitSelectLineBankFromA(builder);
        }
    }

    /// <summary>
    /// DE walks the table, C = a byte offset into the line: HL = that byte of DE's line, with its
    /// bank mapped when split, and DE steps to the next entry. Clobbers A.
    /// </summary>
    public void EmitWalkEntryToHl(IZ80FamilyCodeBuilder builder)
    {
        builder.Emit(0x1A); // LD A,(DE)
        builder.AddAFromC();
        builder.LoadLFromA();
        builder.Emit(0x13); // INC DE
        builder.Emit(0x1A); // LD A,(DE)
        builder.AdcAImmediate(0);
        builder.LoadHFromA();
        builder.Emit(0x13); // INC DE
        if (IsSplit)
        {
            builder.Emit(0x1A); // LD A,(DE): the line's bank
            builder.Emit(0x13); // INC DE
            EmitSelectLineBankFromA(builder);
        }
    }

    /// <summary>DE walks the table: past its last entry, DE wraps to the first. Clobbers A.</summary>
    public void EmitWrapWalker(IZ80FamilyCodeBuilder builder, string ready)
    {
        builder.LoadAFromE();
        EmitCompareEnd(builder, high: false);
        builder.JumpRelative(0x20, ready); // JR NZ
        builder.LoadAFromD();
        EmitCompareEnd(builder, high: true);
        builder.JumpRelative(0x20, ready); // JR NZ
        if (activeStart is { } start)
        {
            builder.LoadDeAbsolute(start);
        }
        else
        {
            builder.LoadDeLabel(label);
        }

        builder.Label(ready);
    }

    /// <summary>HL walks the table: past its last entry, HL wraps to the first. Clobbers A.</summary>
    public void EmitWrapEntry(IZ80FamilyCodeBuilder builder)
    {
        var ready = builder.CreateLabel("line_table_entry_ready");
        builder.LoadAFromL();
        EmitCompareEnd(builder, high: false);
        builder.JumpRelative(0x20, ready); // JR NZ
        builder.LoadAFromH();
        EmitCompareEnd(builder, high: true);
        builder.JumpRelative(0x20, ready); // JR NZ
        builder.LoadHlLabel(label);
        builder.Label(ready);
    }

    // CP A with a byte of the table's end: the active table's, from RAM, or this one's. Keeps every register.
    private void EmitCompareEnd(IZ80FamilyCodeBuilder builder, bool high)
    {
        if (activeEnd is { } end)
        {
            builder.Emit(0xE5); // PUSH HL
            builder.LoadHl((ushort)(high ? end + 1 : end));
            builder.Emit(0xBE); // CP (HL)
            builder.Emit(0xE1); // POP HL
            return;
        }

        builder.Emit(0xFE); // CP n
        if (high)
        {
            builder.EmitLabelHighByte(endLabel);
        }
        else
        {
            builder.EmitLabelLowByte(endLabel);
        }
    }

    // A = the bank byte of a split table's entry: maps that line's bank into slot 2.
    private static void EmitSelectLineBankFromA(IZ80FamilyCodeBuilder builder) =>
        builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);
}
