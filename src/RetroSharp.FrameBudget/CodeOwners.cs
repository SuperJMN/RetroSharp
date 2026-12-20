namespace RetroSharp.FrameBudget;

using System.Text.Json;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Names the code at an address from the code owners of a build report: the function or runtime
/// routine the compiler recorded as the owner of the bytes there, in the fixed code or in the bank
/// the window holds. Nothing is recovered from label text, and an address no owner covers is
/// <see cref="Unnamed"/>.
/// </summary>
internal sealed class CodeOwners
{
    internal const string Unnamed = "(no owner)";
    internal const string Ram = "(ram)";
    private const int FixedBank = -1;

    private readonly Dictionary<int, (ushort Start, int End, string Owner)[]> byBank;
    private readonly Func<ushort, ushort?> windowStart;
    private readonly Dictionary<(ushort Address, int Bank), string> cache = [];
    private readonly Dictionary<(ushort Address, int Bank), int> banks = [];

    private CodeOwners(
        Dictionary<int, (ushort Start, int End, string Owner)[]> byBank,
        IReadOnlyList<BuildReportMark> marks,
        Func<ushort, ushort?> windowStart)
    {
        this.byBank = byBank;
        Marks = marks;
        this.windowStart = windowStart;
    }

    /// <summary>The points of the code the compiler marked, each by its kind.</summary>
    internal IReadOnlyList<BuildReportMark> Marks { get; }

    /// <summary>
    /// The code owners of a build report, or null when it lists none. <paramref name="windowStart"/> gives the start of the memory window an address
    /// lies in, or null when the address is not ROM.
    /// </summary>
    internal static CodeOwners? FromBuildReport(string path, Func<ushort, ushort?> windowStart)
    {
        var report = File.ReadAllText(path);
        using var document = JsonDocument.Parse(report);
        var root = document.RootElement;
        if (!root.TryGetProperty("codeOwners", out var owners) || owners.GetArrayLength() == 0)
        {
            return null;
        }

        var ranges = owners.EnumerateArray()
            .Select(range => (Bank: BankOf(range), Address: range.GetProperty("address").GetUInt16(), Length: range.GetProperty("length").GetInt32(), Owner: range.GetProperty("owner").GetString()!));
        return Create(ranges, BuildReportProjection.ReadMarks(report), windowStart);
    }

    internal static CodeOwners Create(
        IEnumerable<(int Bank, ushort Address, int Length, string Owner)> ranges,
        IReadOnlyList<BuildReportMark> marks,
        Func<ushort, ushort?> windowStart) =>
        new(ranges
                .GroupBy(range => range.Bank)
                .ToDictionary(
                    bank => bank.Key,
                    bank => bank
                        .OrderBy(range => range.Address)
                        .Select(range => (range.Address, range.Address + range.Length, range.Owner))
                        .ToArray()),
            marks,
            windowStart);

    /// <summary>The owner of the instruction at <paramref name="address"/>, with <paramref name="bank"/> mapped into its window.</summary>
    internal string At(ushort address, int? bank)
    {
        var key = (address, bank ?? FixedBank);
        if (cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var name = Resolve(address, bank);
        cache[key] = name;
        return name;
    }

    private static int BankOf(JsonElement element) =>
        element.TryGetProperty("bank", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : FixedBank;

    private string Resolve(ushort address, int? bank) =>
        windowStart(address) is null ? Ram : Owner(ReportBank(address, bank), address) ?? Unnamed;

    // The bank the build report gives the code at an address, with a bank mapped into its window: that bank when it
    // owns code there, and otherwise fixed code. A cartridge without banks reports only fixed code, in its second
    // window too, where the machine still names bank 1.
    private int ReportBank(ushort address, int? bank)
    {
        var key = (address, bank ?? FixedBank);
        if (!banks.TryGetValue(key, out var reported))
        {
            reported = bank is { } mapped && Owner(mapped, address) is not null ? mapped : FixedBank;
            banks[key] = reported;
        }

        return reported;
    }

    private string? Owner(int bank, ushort address)
    {
        if (!byBank.TryGetValue(bank, out var ranges))
        {
            return null;
        }

        // The last range starting at or before the address; the list is ordered by start.
        int low = 0, high = ranges.Length - 1, found = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (ranges[middle].Start <= address)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found >= 0 && address < ranges[found].End ? ranges[found].Owner : null;
    }
}
