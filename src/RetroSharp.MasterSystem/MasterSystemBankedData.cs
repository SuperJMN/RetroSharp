namespace RetroSharp.MasterSystem;

using RetroSharp.Z80Family.Lowering;
using Layout = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Read-only data that may live in a switchable bank: its labels at their offsets (the first at 0)
/// and its bytes for a given base address and bank, so data that points into itself (a world's
/// column table) is built where it lands.
/// </summary>
internal sealed record MasterSystemDataBlob(
    string Label,
    int Length,
    IReadOnlyDictionary<string, int> Labels,
    Func<int, int, byte[]> Build)
{
    /// <summary>
    /// Whether the blob starts a bank of its own, as the banks of a split line table do; such blobs
    /// take consecutive banks in the order they come.
    /// </summary>
    internal bool BankAligned { get; init; }

    internal static MasterSystemDataBlob Of(string label, byte[] bytes) =>
        new(label, bytes.Length, new Dictionary<string, int> { [label] = 0 }, (_, _) => bytes);

    internal static MasterSystemDataBlob From(Z80FamilyRomDataBlob blob) =>
        new(blob.Label, blob.Length, blob.Labels, blob.Build) { BankAligned = blob.BankAligned };
}

/// <summary>
/// Where each data blob lives. A program that fits in 32 KiB keeps every blob in the fixed region;
/// one that does not puts every blob that fits a 16 KiB bank in data banks from bank 2, packed
/// largest first, and its switchable code banks follow. A larger blob stays in the fixed region.
/// Bank-aligned blobs come first, each at the start of a new bank, in their order, so a split table's
/// banks are consecutive; other blobs may fill the rest of those banks.
/// Code reads a banked blob from the fixed region: it maps the blob's bank into slot 2, reads, and
/// maps the program flow's bank back.
/// </summary>
internal sealed class MasterSystemDataPlacement
{
    private readonly Dictionary<string, (int Bank, int Offset)> banked = new(StringComparer.Ordinal);
    private readonly List<List<(MasterSystemDataBlob Blob, int Offset)>> banks = [];

    private MasterSystemDataPlacement()
    {
    }

    /// <summary>Every blob in the fixed region.</summary>
    internal static MasterSystemDataPlacement Fixed { get; } = new();

    /// <summary>The switchable bank the program's code starts in, after the data banks.</summary>
    internal int FirstCodeBank => MasterSystemSegaMapperBanking.FirstSwitchableBank + banks.Count;

    /// <summary>
    /// Packs the blobs into 16 KiB data banks from bank 2: the bank-aligned ones first, each in a
    /// new bank, then the rest largest first; one larger than a bank stays in the fixed region.
    /// </summary>
    internal static MasterSystemDataPlacement InBanks(IEnumerable<MasterSystemDataBlob> blobs)
    {
        var placement = new MasterSystemDataPlacement();
        var all = blobs.ToList();
        foreach (var blob in all.Where(blob => blob.BankAligned))
        {
            placement.banks.Add([(blob, 0)]);
            placement.banked.Add(blob.Label, (MasterSystemSegaMapperBanking.FirstSwitchableBank + placement.banks.Count - 1, 0));
        }

        foreach (var blob in all
            .Where(blob => !blob.BankAligned && blob.Length <= MasterSystemRomBuilder.BankSize)
            .OrderByDescending(blob => blob.Length)
            .ThenBy(blob => blob.Label, StringComparer.Ordinal))
        {
            var bank = placement.banks.FindIndex(contents => Used(contents) + blob.Length <= MasterSystemRomBuilder.BankSize);
            if (bank < 0)
            {
                placement.banks.Add([]);
                bank = placement.banks.Count - 1;
            }

            var offset = Used(placement.banks[bank]);
            placement.banks[bank].Add((blob, offset));
            placement.banked.Add(blob.Label, (MasterSystemSegaMapperBanking.FirstSwitchableBank + bank, offset));
        }

        return placement;
    }

    /// <summary>The bank a blob lives in, or null when it is in the fixed region.</summary>
    internal int? BankOf(string label) => banked.TryGetValue(label, out var place) ? place.Bank : null;

    /// <summary>Gives every banked blob's labels their slot 2 addresses.</summary>
    internal void DeclareBankedLabels(SmsBuilder builder)
    {
        foreach (var contents in banks)
        {
            foreach (var (blob, offset) in contents)
            {
                foreach (var (label, labelOffset) in blob.Labels)
                {
                    builder.ExternalLabel(label, (ushort)(MasterSystemSegaMapperBanking.WindowAddress + offset + labelOffset));
                }
            }
        }
    }

    /// <summary>Emits a blob at the current fixed-region address unless it lives in a bank.</summary>
    internal void EmitIfFixed(SmsBuilder builder, MasterSystemDataBlob blob)
    {
        if (banked.ContainsKey(blob.Label))
        {
            return;
        }

        // The blob is built for the address the placement gives it, which its labels name.
        builder.EmitAtAddress(blob.Length, address =>
        {
            foreach (var (label, offset) in blob.Labels)
            {
                builder.ExternalLabel(label, (ushort)(address + offset));
            }

            return blob.Build(address, 0);
        });
    }

    /// <summary>The bytes of every data bank, in bank order.</summary>
    internal IEnumerable<byte[]> BankImages() =>
        banks.Select((contents, index) =>
        {
            var image = new byte[MasterSystemRomBuilder.BankSize];
            foreach (var (blob, offset) in contents)
            {
                blob.Build(MasterSystemSegaMapperBanking.WindowAddress + offset, MasterSystemSegaMapperBanking.FirstSwitchableBank + index).CopyTo(image, offset);
            }

            return image;
        });

    /// <summary>Maps a blob's bank into slot 2 when it is banked.</summary>
    internal void EmitSelect(SmsBuilder builder, string label)
    {
        if (BankOf(label) is { } bank)
        {
            builder.LoadAImmediate(bank);
            builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);
        }
    }

    /// <summary>Maps the bank recorded at an address into slot 2.</summary>
    internal static void EmitSelectStored(SmsBuilder builder, ushort bankAddress)
    {
        builder.LoadA(bankAddress);
        builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);
    }

    /// <summary>Maps the first code bank back into slot 2, as boot leaves it before the flow bank is recorded.</summary>
    internal void EmitSelectFirstCodeBank(SmsBuilder builder)
    {
        builder.LoadAImmediate(FirstCodeBank);
        builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);
    }

    /// <summary>Maps the program flow's bank back into slot 2 after a banked blob was read.</summary>
    internal static void EmitRestoreFlowBank(SmsBuilder builder) => EmitSelectStored(builder, Layout.ProgramBank.Current);

    private static int Used(List<(MasterSystemDataBlob Blob, int Offset)> contents) =>
        contents.Count == 0 ? 0 : contents[^1].Offset + contents[^1].Blob.Length;
}
