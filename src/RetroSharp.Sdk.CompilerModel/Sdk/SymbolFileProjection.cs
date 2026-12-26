using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Sdk.CompilerModel;

/// <summary>A symbol of a debugger symbol file: its CPU address, and the bank that must be mapped there when it has one.</summary>
public readonly record struct DebuggerSymbol(int? Bank, int Address);

// Target-neutral resolution, serialization and reading of the debugger symbol files
// emitted by `--symbols-out` and of post-link symbol tables. This is an
// external-facing debugging artifact (consumed by the target debug MCPs), so
// its exact format — dedup-by-name, collision validation, ordering by bank
// (none first), address then name, and the "{Address:X4} {Name}" line shape,
// "{Bank:X2}:{Address:X4} {Name}" for a symbol in a bank — must stay
// byte-for-byte stable across targets. Each target supplies only its label
// (used in the collision error message) and its symbols:
// RuntimeMemoryMap.Symbols(), its report's, and where its functions begin.
// ParseSymbols is the one reader of that format in this repository (the tests,
// RetroSharp.Timeline), so a change to it is made here, beside the writer.
public static class SymbolFileProjection
{
    public static IReadOnlyDictionary<string, ushort> ResolveSymbols(
        string targetLabel,
        IEnumerable<(string Name, ushort Address)> symbols)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        return Resolve(targetLabel, symbols.Select(symbol => (symbol.Name, new DebuggerSymbol(null, symbol.Address))))
            .ToDictionary(symbol => symbol.Key, symbol => checked((ushort)symbol.Value.Address), StringComparer.Ordinal);
    }

    /// <summary>
    /// The symbol file: the <paramref name="memory"/> symbols and the <paramref name="code"/> ones, a code symbol in a
    /// bank with the bank it needs mapped.
    /// </summary>
    public static string SerializeSymbols(
        string targetLabel,
        IEnumerable<(string Name, ushort Address)> memory,
        IEnumerable<BuildReportSymbol> code) =>
        string.Join(
            "\n",
            Resolve(targetLabel, memory.Select(symbol => (symbol.Name, new DebuggerSymbol(null, symbol.Address))).Concat(code.Select(symbol => (symbol.Name, new DebuggerSymbol(symbol.Bank, symbol.Address)))))
                .OrderBy(symbol => symbol.Value.Bank ?? -1)
                .ThenBy(symbol => symbol.Value.Address)
                .ThenBy(symbol => symbol.Key, StringComparer.Ordinal)
                .Select(symbol => symbol.Value.Bank is { } bank
                    ? $"{bank:X2}:{symbol.Value.Address:X4} {symbol.Key}"
                    : $"{symbol.Value.Address:X4} {symbol.Key}")) +
        "\n";

    /// <summary>
    /// The symbols of a symbol file by name, as the debug MCP servers load it: one <c>ADDR name</c> or
    /// <c>BANK:ADDR name</c> line per symbol, both in hexadecimal, the name being the rest of the line.
    /// </summary>
    /// <exception cref="InvalidDataException">A line the servers would skip, or a name given twice.</exception>
    public static IReadOnlyDictionary<string, DebuggerSymbol> ParseSymbols(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var symbols = new Dictionary<string, DebuggerSymbol>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', 2);
            if (parts.Length != 2 || parts[1].Trim().Length == 0 || parts[1].IndexOfAny([';', '#']) >= 0)
            {
                throw new InvalidDataException($"The debuggers skip the symbol line '{line}': it names no symbol they read.");
            }

            var place = parts[0].Split(':');
            if (place.Length > 2)
            {
                throw new InvalidDataException($"The symbol line '{line}' gives '{parts[0]}', which is no ADDR or BANK:ADDR.");
            }

            int? bank = place.Length == 2 ? Hex(place[0], line, int.MaxValue) : null;
            if (!symbols.TryAdd(parts[1], new DebuggerSymbol(bank, Hex(place[^1], line, bank is null ? 0xFFFFFF : ushort.MaxValue))))
            {
                throw new InvalidDataException($"The symbol line '{line}' names '{parts[1]}' a second time.");
            }
        }

        return symbols;
    }

    private static int Hex(string text, string line, int max) =>
        int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) && value >= 0 && value <= max
            ? value
            : throw new InvalidDataException($"The symbol line '{line}' gives '{text}', which is no hexadecimal number up to {max:X}.");

    private static Dictionary<string, DebuggerSymbol> Resolve(
        string targetLabel,
        IEnumerable<(string Name, DebuggerSymbol Place)> symbols)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLabel);
        ArgumentNullException.ThrowIfNull(symbols);

        var placesByName = new Dictionary<string, DebuggerSymbol>(StringComparer.Ordinal);
        foreach (var (name, place) in symbols)
        {
            if (placesByName.TryGetValue(name, out var previous))
            {
                if (previous != place)
                {
                    throw new InternalCompilerError(
                        $"{targetLabel} debugger symbol '{name}' maps to both {Spell(previous)} and {Spell(place)}.");
                }

                continue;
            }

            placesByName.Add(name, place);
        }

        return placesByName;
    }

    private static string Spell(DebuggerSymbol place) =>
        place.Bank is { } bank ? $"${bank:X2}:{place.Address:X4}" : $"${place.Address:X4}";
}
