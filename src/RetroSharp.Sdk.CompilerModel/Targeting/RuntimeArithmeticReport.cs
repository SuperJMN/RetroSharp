namespace RetroSharp.Sdk.CompilerModel;

using System.Globalization;

/// <summary>
/// The runtime multiply, divide and shift loops a target emits inline for a user expression, one
/// per row of the worst-case cost table in the language specification (§5). Constant operands
/// lower to direct code instead and are not one of these.
/// </summary>
public enum RuntimeArithmeticOperation
{
    Multiply8,
    UnsignedDivide8,
    SignedDivide8,
    Multiply16,
    UnsignedDivide16,
    SignedDivide16,
    Shift8,
    Shift16,
}

public static class RuntimeArithmeticOperations
{
    public static IReadOnlyList<RuntimeArithmeticOperation> All { get; } = Enum.GetValues<RuntimeArithmeticOperation>();

    /// <summary>The stable id the build report names the operation by.</summary>
    public static string Id(this RuntimeArithmeticOperation operation) => operation switch
    {
        RuntimeArithmeticOperation.Multiply8 => "multiply-8",
        RuntimeArithmeticOperation.UnsignedDivide8 => "divide-8",
        RuntimeArithmeticOperation.SignedDivide8 => "signed-divide-8",
        RuntimeArithmeticOperation.Multiply16 => "multiply-16",
        RuntimeArithmeticOperation.UnsignedDivide16 => "divide-16",
        RuntimeArithmeticOperation.SignedDivide16 => "signed-divide-16",
        RuntimeArithmeticOperation.Shift8 => "shift-8",
        RuntimeArithmeticOperation.Shift16 => "shift-16",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    /// <summary>The loop that computes <paramref name="symbol"/> at the given width and signedness.</summary>
    public static RuntimeArithmeticOperation Classify(string symbol, bool word, bool signed) => symbol switch
    {
        "*" => word ? RuntimeArithmeticOperation.Multiply16 : RuntimeArithmeticOperation.Multiply8,
        "/" or "%" when signed => word ? RuntimeArithmeticOperation.SignedDivide16 : RuntimeArithmeticOperation.SignedDivide8,
        "/" or "%" => word ? RuntimeArithmeticOperation.UnsignedDivide16 : RuntimeArithmeticOperation.UnsignedDivide8,
        "<<" or ">>" => word ? RuntimeArithmeticOperation.Shift16 : RuntimeArithmeticOperation.Shift8,
        _ => throw new ArgumentOutOfRangeException(nameof(symbol), symbol, "Only *, /, %, << and >> emit a runtime arithmetic loop."),
    };
}

/// <summary>
/// One emitted runtime arithmetic loop: the function whose body holds it, the loop, and the
/// operator as written. A helper expanded at two call sites emits, and records, two loops.
/// </summary>
public sealed record RuntimeArithmeticSequence(string Function, RuntimeArithmeticOperation Operation, string Operator);

/// <summary>
/// Records the runtime arithmetic loops a compiler emits. A loop belongs to the innermost function
/// on the <see cref="UserFunctionCallStack"/> that the author wrote, so a compiler-generated
/// function never names one; outside every authored function it belongs to the entry point. A function
/// is named as <paramref name="spell"/> spells it, as its author does.
/// </summary>
public sealed class RuntimeArithmeticRecorder(
    UserFunctionCallStack functions,
    Func<string, bool> isAuthored,
    Func<string, string>? spell = null,
    string entryPoint = "Main")
{
    private readonly List<RuntimeArithmeticSequence> sequences = [];

    public IReadOnlyList<RuntimeArithmeticSequence> Sequences => sequences;

    /// <summary>Records the loop that computes <paramref name="symbol"/> at the given width and signedness.</summary>
    public void Record(string symbol, bool word, bool signed = false) =>
        sequences.Add(new RuntimeArithmeticSequence(
            Spell(functions.InnermostAuthored(isAuthored, entryPoint)),
            RuntimeArithmeticOperations.Classify(symbol, word, signed),
            symbol));

    private string Spell(string function) => spell?.Invoke(function) ?? function;
}

/// <summary>
/// The worst-case cost of each runtime arithmetic loop on one target, in its native CPU unit: what
/// <c>r = x op y</c> over variables costs beyond <c>r = x</c>, so the loop and moving the second
/// operand into place. A target owns its table and a calibration test measures it on the target's
/// test CPU; the language specification (§5) prints the same numbers.
/// </summary>
public sealed record RuntimeArithmeticCostTable(string Unit, IReadOnlyDictionary<RuntimeArithmeticOperation, long> WorstCase)
{
    public long this[RuntimeArithmeticOperation operation] => WorstCase[operation];
}

/// <summary>
/// The runtime arithmetic loops of a build, per function, priced at their worst case. A total is
/// what every loop in the function costs once, not a per-frame figure: how often each loop runs
/// depends on the control flow around it, so the CPU-work frame estimate does not include it.
/// </summary>
public sealed record RuntimeArithmeticReport(
    string Unit,
    int Count,
    long WorstCaseTotal,
    IReadOnlyList<RuntimeArithmeticFunctionReport> Functions)
{
    /// <summary>
    /// One line for a build log, or null when the program emits no loop, such as
    /// <c>Runtime arithmetic: 3 loops, worst case 2,500 cpu-cycles (Main 2 loops, 1,400; Score 1 loop, 1,100).</c>
    /// </summary>
    public string? Summary()
    {
        if (Count == 0)
        {
            return null;
        }

        var functions = string.Join("; ", Functions.Select(function =>
            string.Create(CultureInfo.InvariantCulture, $"{function.Function} {Loops(function.Count)}, {function.WorstCaseTotal:N0}")));
        return string.Create(CultureInfo.InvariantCulture, $"Runtime arithmetic: {Loops(Count)}, worst case {WorstCaseTotal:N0} {Unit} ({functions}).");

        static string Loops(int count) => count == 1 ? "1 loop" : string.Create(CultureInfo.InvariantCulture, $"{count} loops");
    }

    public static RuntimeArithmeticReport Create(IEnumerable<RuntimeArithmeticSequence> sequences, RuntimeArithmeticCostTable costs)
    {
        ArgumentNullException.ThrowIfNull(sequences);
        ArgumentNullException.ThrowIfNull(costs);

        var functions = sequences
            .GroupBy(sequence => sequence.Function, StringComparer.Ordinal)
            .OrderBy(function => function.Key, StringComparer.Ordinal)
            .Select(function =>
            {
                var operations = function
                    .GroupBy(sequence => (sequence.Operation, sequence.Operator))
                    .OrderBy(operation => operation.Key.Operation)
                    .ThenBy(operation => operation.Key.Operator, StringComparer.Ordinal)
                    .Select(operation =>
                    {
                        var worstCase = costs[operation.Key.Operation];
                        var count = operation.Count();
                        return new RuntimeArithmeticOperationReport(
                            operation.Key.Operation.Id(),
                            operation.Key.Operator,
                            count,
                            worstCase,
                            checked(worstCase * count));
                    })
                    .ToArray();
                return new RuntimeArithmeticFunctionReport(
                    function.Key,
                    operations.Sum(operation => operation.Count),
                    operations.Sum(operation => operation.WorstCaseTotal),
                    operations);
            })
            .ToArray();
        return new RuntimeArithmeticReport(
            costs.Unit,
            functions.Sum(function => function.Count),
            functions.Sum(function => function.WorstCaseTotal),
            functions);
    }
}

/// <summary>The runtime arithmetic loops one function's body emits.</summary>
public sealed record RuntimeArithmeticFunctionReport(
    string Function,
    int Count,
    long WorstCaseTotal,
    IReadOnlyList<RuntimeArithmeticOperationReport> Operations);

/// <summary>The loops of one kind and operator in a function, each priced at <paramref name="WorstCase"/>.</summary>
public sealed record RuntimeArithmeticOperationReport(
    string Operation,
    string Operator,
    int Count,
    long WorstCase,
    long WorstCaseTotal);
