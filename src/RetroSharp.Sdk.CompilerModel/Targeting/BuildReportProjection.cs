namespace RetroSharp.Sdk.CompilerModel;

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

// Target-neutral JSON written by `--build-report-out`: where the ROM's bytes went
// (segments by owner and bank), where code labels landed, the static per-frame CPU estimate,
// the worst-case price of each runtime multiply, divide and shift loop per function, and the
// locals the compiler allocated for constructs with no cheaper lowering, each with the function
// and position of its construct and why it needs storage. It feeds tools/roms/diff_roms.py, which
// compares two builds; it is a diagnostic, not a stable contract. Each target supplies only what
// its build report knows (a target without cartridge profiles passes none), and ordering is fixed
// so that two builds of the same program serialize identically. Since version 2 the symbols list
// every code label of the program on every target; a version 1 report may list only a few. Since
// version 3 the code owners say which function or runtime routine each run of code bytes belongs
// to, as the compiler recorded it while emitting, so a profiler names the code at any address
// (tools/perf/frame_budget.py) without reading labels; the marks place the points a tool must
// recognize, by kind. The fonts list the glyphs each font loads for the prints, their bytes (#3232) and their first
// background tile (#3234). The functions say what each function the program emits costs, from where every target
// enters a copy of one (UserFunctionCallStack): its copies and their bytes as placed, with and without the copies nested
// in them, Main included, beside the code no function owns, which sum to the code owners' bytes (#3748). A library adds sections of its own after these, each under the name it gives it
// (BuildReportSection).
public static class BuildReportProjection
{
    public const string Contract = "retrosharp.build-report";
    public const int Version = 3;

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public static string Serialize(
        string target,
        string? profile,
        byte[] rom,
        IEnumerable<BuildReportSegment> segments,
        IEnumerable<BuildReportSymbol> symbols,
        IEnumerable<BuildReportCodeOwner> codeOwners,
        IEnumerable<BuildReportMark> marks,
        SdkCpuWorkReport? cpuWork,
        RuntimeArithmeticReport? runtimeArithmetic = null,
        IReadOnlyList<CompilerStorageSlot>? compilerStorage = null,
        Func<CompilerStorageSlot, CompilerStorageSlot>? placeStorage = null,
        IReadOnlyList<BuildReportFont>? fonts = null,
        IReadOnlyList<BuildReportSection>? sections = null,
        BuildReportFunctionCosts? functions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(rom);
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(codeOwners);
        ArgumentNullException.ThrowIfNull(marks);

        var placedCode = codeOwners.ToArray();

        var document = new BuildReportDocument(
            Contract,
            Version,
            target,
            profile,
            rom.Length,
            Convert.ToHexStringLower(SHA256.HashData(rom)),
            segments
                .OrderBy(segment => segment.Bank)
                .ThenBy(segment => segment.CpuAddress)
                .ThenBy(segment => segment.Owner, StringComparer.Ordinal)
                .ToArray(),
            symbols
                .OrderBy(symbol => symbol.Bank ?? -1)
                .ThenBy(symbol => symbol.Address)
                .ThenBy(symbol => symbol.Name, StringComparer.Ordinal)
                .ToArray(),
            placedCode
                .OrderBy(range => range.Bank ?? -1)
                .ThenBy(range => range.Address)
                .ToArray(),
            marks
                .OrderBy(mark => mark.Kind, StringComparer.Ordinal)
                .ThenBy(mark => mark.Bank ?? -1)
                .ThenBy(mark => mark.Address)
                .ToArray(),
            cpuWork,
            runtimeArithmetic,
            compilerStorage?.Select(slot => placeStorage?.Invoke(slot) ?? slot).ToArray(),
            fonts is { Count: > 0 } ? fonts : null,
            functions is null ? null : new BuildReportFunctions(placedCode.Sum(owner => owner.Length), functions.RuntimeBytes, functions.Functions))
        {
            Sections = sections?.ToDictionary(section => section.Name, section => section.Content, StringComparer.Ordinal),
        };
        return JsonSerializer.Serialize(document, IndentedJson) + "\n";
    }

    /// <summary>The marks of a build report's JSON (<see cref="Serialize"/>), none when it has none.</summary>
    public static IReadOnlyList<BuildReportMark> ReadMarks(string buildReport)
    {
        using var document = JsonDocument.Parse(buildReport);
        return document.RootElement.TryGetProperty("marks", out var marks)
            ? marks.Deserialize<BuildReportMark[]>(IndentedJson)!
            : [];
    }

    private sealed record BuildReportDocument(
        string Contract,
        int Version,
        string Target,
        string? Profile,
        int RomSize,
        string RomSha256,
        IReadOnlyList<BuildReportSegment> Segments,
        IReadOnlyList<BuildReportSymbol> Symbols,
        IReadOnlyList<BuildReportCodeOwner> CodeOwners,
        IReadOnlyList<BuildReportMark> Marks,
        SdkCpuWorkReport? CpuWork,
        RuntimeArithmeticReport? RuntimeArithmetic,
        IReadOnlyList<CompilerStorageSlot>? CompilerStorage,
        IReadOnlyList<BuildReportFont>? Fonts,
        BuildReportFunctions? Functions)
    {
        // Each library's section under the name it gives it, after the fields above.
        [JsonExtensionData]
        public Dictionary<string, object>? Sections { get; init; }
    }
}

// The program's code, as its code owners place it, and what each function costs of it.
internal sealed record BuildReportFunctions(int CodeBytes, int RuntimeBytes, IReadOnlyList<BuildReportFunctionCost> ByFunction);

/// <summary>
/// A font the program loads glyphs of: the characters of those glyphs, in the font's order, their bytes, and the background
/// tile of its first, the others following it (#3234), the icons its prints show, in declaration order, after the
/// characters (#3376); under a HUD drawn with sprites the glyphs the HUD can show take the first of those tiles (#4248).
/// </summary>
public sealed record BuildReportFont(string Name, string Glyphs, int Bytes, int FirstTile)
{
    /// <summary>The icons the font's prints show, by name, whose glyphs follow the characters'.</summary>
    public IReadOnlyList<string> Icons { get; init; } = [];
}

/// <summary>
/// A section of the build report a library names and fills in, which the report writes under <paramref name="Name"/>
/// after its own fields, <paramref name="Content"/> as its JSON object.
/// </summary>
public sealed record BuildReportSection(string Name, object Content);

/// <summary>One contiguous run of ROM bytes placed for <paramref name="Owner"/> in a physical bank.</summary>
public sealed record BuildReportSegment(string Owner, int Bank, ushort CpuAddress, int Length);

/// <summary>A code or data label; <paramref name="Bank"/> is null when the label lives in fixed memory.</summary>
public sealed record BuildReportSymbol(string Name, int? Bank, int Address);

/// <summary>
/// A run of code bytes that belong to <paramref name="Owner"/>. An owner begins where a routine is
/// entered from outside, as the compiler recorded it where it created the entry: Main, a user function
/// by its compiled name, a label that an instruction calls, a jump the compiler generates into a helper
/// (bank continuation, far jumps, the program start), or an entry point published to the hardware or the
/// runtime (an interrupt vector's handler, the runtime ABI exports). Loading the address of data is not
/// an entry, so a data table belongs to the routine before it. A label that is only the target of a
/// branch or an ordinary jump begins nothing, and a routine made from a generated label
/// is named by the prefix it was generated from, so two of them share a name. An inlined function
/// belongs to its caller. <paramref name="Bank"/> is null in fixed memory.
/// </summary>
public sealed record BuildReportCodeOwner(string Owner, int? Bank, int Address, int Length);

/// <summary>A point of the code a tool must recognize, by <paramref name="Kind"/>; <paramref name="Bank"/> is null in fixed memory.</summary>
public sealed record BuildReportMark(string Kind, int? Bank, int Address)
{
    public const string FrameWaitEntry = "frame-wait-entry";
    public const string FrameWaitEnd = "frame-wait-end";
}

/// <summary>
/// A code-bank cut placed by the linker (#4807): the bank ending at <paramref name="Address"/>, the bank continuing
/// after it, the function the cut falls in, how many jumps of the program cross it (total and backward), and the
/// unused padding bytes left after its continuation stub and veneers.
/// </summary>
public sealed record BuildReportBankCut(
    int FromBank,
    int ToBank,
    ushort Address,
    string Function,
    int CrossingJumps,
    int CrossingBackwardJumps,
    int PaddingBytes)
{
    /// <summary>The build report's <c>bankCuts</c> section when the program cuts at least one code bank; empty otherwise.</summary>
    public static IEnumerable<BuildReportSection> ReportSection(IReadOnlyList<BuildReportBankCut> cuts) =>
        cuts.Count > 0 ? [new BuildReportSection("bankCuts", cuts)] : [];
}

/// <summary>The owners the compiler assigns code that no function of the program owns.</summary>
public static class BuildReportOwners
{
    /// <summary>The program's Main, with the phases the target splits it in.</summary>
    public const string Main = "Main";

    /// <summary>Boot code and whatever no routine entered from outside owns.</summary>
    public const string Runtime = "the runtime";

    /// <summary>The linker's bank-switching veneers, which only exist to cross into a bank, from fixed memory or from another bank.</summary>
    public const string BankVeneers = "bank veneers";
}
