namespace RetroSharp.Architecture.Tests;

using System.Globalization;
using RetroSharp.GameBoy;
using RetroSharp.MasterSystem;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;

// The language specification (§5) prints each target's worst-case price of every runtime arithmetic loop: the
// target's cost table, which the target's own tests measure on its CPU and its build report prints.
public sealed class RuntimeArithmeticPriceDocumentationTests
{
    private static readonly Dictionary<string, RuntimeArithmeticCostTable> TablesByColumn = new(StringComparer.Ordinal)
    {
        ["Game Boy (T-cycles)"] = GameBoyRuntimeArithmeticCosts.Table,
        ["NES (CPU cycles)"] = NesRuntimeArithmeticCosts.Table,
        ["Master System (T-states)"] = MasterSystemRuntimeArithmeticCosts.Table,
    };

    public static TheoryData<string> Columns => new(TablesByColumn.Keys);

    [Theory]
    [MemberData(nameof(Columns))]
    public void The_language_specification_prints_each_targets_prices(string column)
    {
        Assert.Equal(
            TablesByColumn[column].WorstCase.OrderBy(entry => entry.Key),
            DocumentedWorstCases(column).OrderBy(entry => entry.Key));
    }

    private static IReadOnlyDictionary<RuntimeArithmeticOperation, long> DocumentedWorstCases(string columnHeader)
    {
        var lines = File.ReadAllLines(Path.Combine(TestRepository.Root(), "docs", "RetroSharp.Language.md"));
        var header = Array.FindIndex(lines, line => line.TrimStart().StartsWith("| Operation (build report id) |", StringComparison.Ordinal));
        Assert.True(header >= 0, "The §5 runtime arithmetic cost table is missing from RetroSharp.Language.md.");
        var column = Array.IndexOf(Cells(lines[header]), columnHeader);
        Assert.True(column > 0, $"The §5 cost table has no '{columnHeader}' column.");

        var result = new Dictionary<RuntimeArithmeticOperation, long>();
        foreach (var line in lines.Skip(header + 2).TakeWhile(line => line.TrimStart().StartsWith('|')))
        {
            var cells = Cells(line);
            var operation = RuntimeArithmeticOperations.All.Single(candidate => cells[0].Contains($"`{candidate.Id()}`", StringComparison.Ordinal));
            result.Add(operation, long.Parse(cells[column], NumberStyles.AllowThousands, CultureInfo.InvariantCulture));
        }

        return result;
    }

    private static string[] Cells(string row) => row.Trim().Trim('|').Split('|').Select(cell => cell.Trim()).ToArray();
}
