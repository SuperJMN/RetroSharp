using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Sdk;

public sealed record CompilerGeneratedRomTable
{
    private readonly byte[] data;

    public CompilerGeneratedRomTable(string FunctionName, byte[] Data)
    {
        this.FunctionName = FunctionName;
        data = Data.ToArray();
    }

    public string FunctionName { get; }

    public byte[] Data => data.ToArray();

    public string Label => $"generated_rom_table_{FunctionName}";

    /// <summary>Who declared it, as an error about it names it: a plugin's stage or analyzer, an asset, project data, a const array.</summary>
    public string Owner { get; init; } = "the compiler";

    /// <summary>Whether the project's own data declares it, whose names the author writes.</summary>
    public bool OfProject { get; init; }

    /// <summary>The most bytes a lookup table holds: its lookup indexes it with a <c>u8</c>.</summary>
    public const int MaxBytes = 256;

    /// <summary>The most bytes a banked data table holds: <c>bank_read</c> indexes it with a <c>u16</c>.</summary>
    public const int MaxBankedBytes = 65536;

    /// <summary>
    /// Whether this table is banked ROM data read through <c>bank_read(name, offset)</c> (1..65,536 bytes, no
    /// <c>u8 name(u8 index)</c> lookup function declared).
    /// </summary>
    public bool IsBanked { get; init; }

    /// <summary>
    /// The one rule of a table's name and size, whoever declares it: an identifier that is not a keyword, and 1..256
    /// bytes (or 1..65,536 for a banked data table). Null when it holds, else what is wrong.
    /// </summary>
    internal static string? ProblemOf(string name, int length, bool banked = false)
    {
        var max = banked ? MaxBankedBytes : MaxBytes;
        return !IsIdentifier(name) || LanguageKeywords.All.Contains(name)
            ? $"ROM table name '{name}' must be an identifier that is not a keyword"
            : length is 0 || length > max
                ? $"ROM table '{name}' must hold 1..{max} bytes, got {length}"
                : null;
    }

    /// <summary>A table a plugin's stage, analyzer or asset importer declares: one that breaks <see cref="ProblemOf"/> breaks the plugin's contract.</summary>
    internal static CompilerGeneratedRomTable Declared(string name, byte[] data, string owner) =>
        ProblemOf(name, data.Length) is { } problem
            ? throw new RetroSharp.Sdk.Plugin.SdkPluginContractException($"{problem}.")
            : new CompilerGeneratedRomTable(name, data) { Owner = owner };

    /// <summary>A banked ROM data table an analyzer declares for <c>bank_read</c>: 1..65,536 bytes, no lookup function.</summary>
    internal static CompilerGeneratedRomTable DeclaredBanked(string name, byte[] data, string owner) =>
        ProblemOf(name, data.Length, banked: true) is { } problem
            ? throw new RetroSharp.Sdk.Plugin.SdkPluginContractException($"{problem}.")
            : new CompilerGeneratedRomTable(name, data) { Owner = owner, IsBanked = true };

    /// <summary>
    /// The tables of every source of a build (analyzers, asset importers, project data, const arrays) by
    /// name: a name two declare is an error naming both, the project's when its data declares one of them, and else an
    /// internal error, since no author wrote either name. A const array's table takes a name no other declaration has.
    /// </summary>
    public static IReadOnlyDictionary<string, CompilerGeneratedRomTable> Merge(IEnumerable<CompilerGeneratedRomTable> tables)
    {
        var merged = new SortedDictionary<string, CompilerGeneratedRomTable>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            if (merged.TryGetValue(table.FunctionName, out var other))
            {
                var message = other.Owner == table.Owner
                    ? $"ROM table '{table.FunctionName}' is declared twice by {table.Owner}."
                    : $"ROM table '{table.FunctionName}' is declared by both {other.Owner} and {table.Owner}.";
                throw table.OfProject || other.OfProject
                    ? Diagnostics.Error(SourceSpan.Program, DiagnosticCodes.ProjectFieldInvalid, $"{message[..^1]}: rename the project's table or its entry.")
                    : new InternalCompilerError(message);
            }

            merged.Add(table.FunctionName, table);
        }

        return merged;
    }

    /// <summary>
    /// After target selection, each table's lookup is the one function of its name the program declares, a receiver
    /// function apart: a declared one is an error at its name, naming the table's owner.
    /// </summary>
    public static void RequireOwnNames(IEnumerable<CompilerGeneratedRomTable> tables, ProgramSyntax program)
    {
        var byName = tables.Where(table => !table.IsBanked).ToDictionary(table => table.FunctionName, StringComparer.Ordinal);
        foreach (var function in program.Functions)
        {
            if (!function.IsCompilerGenerated
                && function.Parameters.FirstOrDefault() is not { IsReceiver: true }
                && byName.TryGetValue(function.Name, out var table))
            {
                throw Diagnostics.Error(
                    function.NameSpan.Document is null ? function.Span : function.NameSpan,
                    DiagnosticCodes.ReservedFunctionName,
                    $"Function '{function.Name}' has the name of the ROM table of {table.Owner}, whose lookup the compiler declares: rename the function.");
            }
        }
    }

    /// <summary>
    /// The table is read where its lookup is called, never through a bank switch: a target places it in
    /// ROM that is always mapped. The language's const arrays need it, as a read costs what it reads as, and
    /// so do the tables the SDK's analyzers declare, which their generated code reads in its loops (#3756).
    /// </summary>
    public bool ReadInPlace { get; init; }

    /// <summary>Declares the lookup of each table the program reads but its source does not declare.</summary>
    public static ProgramSyntax DeclareLookups(ProgramSyntax program, IEnumerable<string> tables) =>
        program.With(functions: program.Functions
            .Concat(tables.Select(table => GeneratedRomTableLookup.Declare("u8", table)))
            .ToList());

    internal static IReadOnlyDictionary<string, CompilerGeneratedRomTable> Validate(
        IReadOnlyDictionary<string, CompilerGeneratedRomTable>? tables,
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        IReadOnlyDictionary<string, EnumSyntax> enums)
    {
        if (tables is null || tables.Count == 0)
        {
            return new Dictionary<string, CompilerGeneratedRomTable>(StringComparer.Ordinal);
        }

        var validated = new Dictionary<string, CompilerGeneratedRomTable>(StringComparer.Ordinal);
        foreach (var (functionName, table) in tables)
        {
            if (functionName != table.FunctionName)
            {
                throw new InvalidOperationException(
                    $"Compiler-generated ROM table key '{functionName}' does not match function '{table.FunctionName}'.");
            }

            if (table.IsBanked)
            {
                if (table.Data.Length is 0 or > MaxBankedBytes)
                {
                    throw new InternalCompilerError(
                        $"Banked ROM data table '{functionName}' must contain 1..{MaxBankedBytes} byte values, got {table.Data.Length}.");
                }

                validated.Add(functionName, table);
                continue;
            }

            if (!functions.TryGetValue(functionName, out var function)
                || function is not { Parameters: [{ Type: "u8", IsReceiver: false }] }
                || (function.Type is not ("u8" or "i8" or "bool") && !enums.ContainsKey(function.Type)))
            {
                throw new InvalidOperationException(
                    $"Compiler-generated ROM lookup function '{functionName}' must return a byte (u8, i8, bool or an enum) and accept one u8 index.");
            }

            if (table.Data.Length is 0 or > MaxBytes)
            {
                throw new InvalidOperationException(
                    $"Compiler-generated ROM lookup function '{functionName}' must contain 1..{MaxBytes} byte values, got {table.Data.Length}.");
            }

            validated.Add(functionName, table);
        }

        return validated;
    }

    private static bool IsIdentifier(string value) =>
        !string.IsNullOrEmpty(value)
        && (value[0] == '_' || char.IsAsciiLetter(value[0]))
        && value.Skip(1).All(character => character == '_' || char.IsAsciiLetterOrDigit(character));
}
