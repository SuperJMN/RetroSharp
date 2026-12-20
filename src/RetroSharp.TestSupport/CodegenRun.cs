namespace RetroSharp.TestSupport;

using System.Globalization;
using Xunit;

/// <summary>A variable a build placed, named as the source spells it: <c>x</c>, <c>position.x</c>, <c>actors[1].y</c>.</summary>
internal sealed record CodegenVariable(string Name, string Type, int Address, int Size);

/// <summary>
/// What a compiled program left when it ran on a target's test CPU until it set <c>done</c> to 1:
/// its variables by name, the CPU cycles it took, the size of its program, and the cost of the
/// spans it marked. A test checks the values a fragment computes and bounds its cost from above,
/// instead of pinning the instructions the compiler emits, so a correct codegen change does not
/// break it. Each target builds one: <c>GameBoyCodegenRun</c>, <c>NesCodegenRun</c> and
/// <c>MasterSystemCodegenRun</c>.
/// </summary>
/// <remarks>
/// A program marks a span by storing increasing values in a <c>u8 mark</c> before and after it; a
/// span's cost is the cycles from a write of its value to the next write to <c>mark</c>, which
/// includes that store. Cycles are the target's own: Game Boy T-cycles, NES CPU cycles and Master
/// System T-states. A target whose interrupts run during the program (the NES and Master System
/// vertical blanks) can lengthen one pass of a span, so a span that runs more than once costs its
/// cheapest pass; a budget checked on a span that runs once keeps the headroom of such a pass.
/// </remarks>
internal sealed class CodegenRun<TMachine>
{
    public const string Done = "done";

    /// <summary>Whether <paramref name="variable"/> is the program's <c>done</c>: a local of Main, or a field of the game it runs as <c>game</c>.</summary>
    public static bool IsDone(string variable) => variable is Done or "game." + Done;
    public const string Mark = "mark";

    private readonly Func<int, byte> read;

    internal CodegenRun(
        string target,
        TMachine machine,
        IEnumerable<CodegenVariable> variables,
        Func<int, byte> read,
        IReadOnlyList<(int Value, long Cycle)> markWrites,
        long cycles,
        int? programBytes)
    {
        Target = target;
        Machine = machine;
        Variables = variables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        this.read = read;
        MarkWrites = markWrites;
        Cycles = cycles;
        ProgramBytes = programBytes;
    }

    /// <summary>The target's name, for messages.</summary>
    public string Target { get; }

    /// <summary>The test CPU or machine, stopped where the program set <c>done</c>.</summary>
    public TMachine Machine { get; }

    public IReadOnlyDictionary<string, CodegenVariable> Variables { get; }

    /// <summary>Every write to <c>mark</c>, in order, with the cycle it happened at.</summary>
    public IReadOnlyList<(int Value, long Cycle)> MarkWrites { get; }

    /// <summary>The cycles from power-on until <c>done</c> was set.</summary>
    public long Cycles { get; }

    /// <summary>The bytes of the program's code and data, where the target's build tells them.</summary>
    public int? ProgramBytes { get; }

    /// <summary>
    /// A variable's final value: one byte or a little-endian word by its size, sign-extended when its
    /// type is signed.
    /// </summary>
    public int Value(string name) => CodegenVariables.Value(CodegenVariables.Find(Target, Variables, name), address => read(address));

    /// <summary>Checks final values written as <c>name=value</c> pairs separated by spaces.</summary>
    public void AssertValues(string expected) => CodegenVariables.AssertValues(Target, expected, Value);

    /// <summary>
    /// The cycles of the cheapest pass through the span a write of <c>mark = <paramref name="from"/></c>
    /// opens and the next write to <c>mark</c> closes.
    /// </summary>
    public long SpanCycles(int from = 1)
    {
        var spans = MarkWrites
            .Zip(MarkWrites.Skip(1))
            .Where(pair => pair.First.Value == from)
            .Select(pair => pair.Second.Cycle - pair.First.Cycle)
            .ToArray();
        if (spans.Length == 0)
        {
            throw new InvalidOperationException(
                $"{Target}: no span opens with mark = {from} and closes with a later write to mark; the test no longer measures it.");
        }

        return spans.Min();
    }

    /// <summary>Checks that a marked span costs at most <paramref name="budget"/> cycles.</summary>
    public void AssertSpanWithin(long budget, string what, int from = 1)
    {
        var cycles = SpanCycles(from);
        Assert.True(cycles <= budget, $"{Target}: {what} took {cycles} cycles, over its budget of {budget}.");
    }

    /// <summary>Checks that the program's code and data take at most <paramref name="budget"/> bytes.</summary>
    public void AssertProgramBytesWithin(int budget, string what)
    {
        var bytes = ProgramBytes ?? throw new InvalidOperationException($"{Target}: the build does not tell the program's size.");
        Assert.True(bytes <= budget, $"{Target}: {what} takes {bytes} bytes, over its budget of {budget}.");
    }

    public static IEnumerable<(string Name, int Value)> Expectations(string expected) =>
        expected.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('='))
            .Select(pair => (pair[0], int.Parse(pair[1], CultureInfo.InvariantCulture)));
}

/// <summary>
/// The variables a build placed, read by name alike on every target's run: the snapshot a program left
/// (<see cref="CodegenRun{TMachine}"/>) and the program still running (<c>ProgramRun</c>).
/// </summary>
internal static class CodegenVariables
{
    /// <summary>The variable named <paramref name="name"/>, or an error that names the target and lists the variables it has.</summary>
    public static CodegenVariable Find(string target, IReadOnlyDictionary<string, CodegenVariable> variables, string name) =>
        variables.TryGetValue(name, out var variable)
            ? variable
            : throw new InvalidOperationException(
                $"{target}: the program has no variable '{name}'. It has: {string.Join(", ", variables.Keys.Order(StringComparer.Ordinal))}.");

    /// <summary>One byte or a little-endian word by the variable's size, unsigned whatever its type.</summary>
    public static int Unsigned(CodegenVariable variable, Func<int, int> read) =>
        read(variable.Address) | (variable.Size == 2 ? read(variable.Address + 1) << 8 : 0);

    /// <summary>One byte or a little-endian word by the variable's size, sign-extended when its type is signed.</summary>
    public static int Value(CodegenVariable variable, Func<int, int> read)
    {
        var value = Unsigned(variable, read);
        return variable.Type switch
        {
            "i8" => (sbyte)value,
            "i16" => (short)value,
            _ => value,
        };
    }

    /// <summary>Checks values written as <c>name=value</c> pairs separated by spaces.</summary>
    public static void AssertValues(string target, string expected, Func<string, int> value)
    {
        foreach (var (name, expectedValue) in CodegenRun<object>.Expectations(expected))
        {
            var actual = value(name);
            Assert.True(actual == expectedValue, $"{target}: {name} is {actual}, not {expectedValue}.");
        }
    }
}
