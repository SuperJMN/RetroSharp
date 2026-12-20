namespace RetroSharp.Sdk.CompilerModel.Tests;

using Xunit;

public sealed class RuntimeArithmeticReportTests
{
    private static readonly RuntimeArithmeticCostTable Costs = new(
        "test-cycles",
        RuntimeArithmeticOperations.All.ToDictionary(operation => operation, operation => 100L + (long)operation));

    [Fact]
    public void A_loop_belongs_to_the_innermost_authored_function_being_emitted()
    {
        var functions = new UserFunctionCallStack(new NoBytes(), name => name);
        var recorder = new RuntimeArithmeticRecorder(functions, name => !name.StartsWith("__rs_", StringComparison.Ordinal));

        recorder.Record("*", word: false);
        functions.Add("Score");
        functions.Add("Digit");
        recorder.Record("%", word: true);
        functions.Remove("Digit");
        recorder.Record("/", word: true, signed: true);
        functions.Add("__rs_generated");
        recorder.Record(">>", word: true);
        functions.Remove("__rs_generated");
        functions.Remove("Score");
        recorder.Record("<<", word: false);

        Assert.Equal(
            [
                new RuntimeArithmeticSequence("Main", RuntimeArithmeticOperation.Multiply8, "*"),
                new RuntimeArithmeticSequence("Digit", RuntimeArithmeticOperation.UnsignedDivide16, "%"),
                new RuntimeArithmeticSequence("Score", RuntimeArithmeticOperation.SignedDivide16, "/"),
                new RuntimeArithmeticSequence("Score", RuntimeArithmeticOperation.Shift16, ">>"),
                new RuntimeArithmeticSequence("Main", RuntimeArithmeticOperation.Shift8, "<<"),
            ],
            recorder.Sequences);
    }

    [Fact]
    public void The_summary_names_each_function_and_is_absent_without_loops()
    {
        var report = RuntimeArithmeticReport.Create(
            [
                new RuntimeArithmeticSequence("Main", RuntimeArithmeticOperation.UnsignedDivide16, "/"),
                new RuntimeArithmeticSequence("Main", RuntimeArithmeticOperation.UnsignedDivide16, "%"),
                new RuntimeArithmeticSequence("Score", RuntimeArithmeticOperation.Shift8, "<<"),
            ],
            new RuntimeArithmeticCostTable("cpu-cycles", RuntimeArithmeticOperations.All.ToDictionary(operation => operation, _ => 1_150L)));

        Assert.Equal(
            "Runtime arithmetic: 3 loops, worst case 3,450 cpu-cycles (Main 2 loops, 2,300; Score 1 loop, 1,150).",
            report.Summary());
        Assert.Null(RuntimeArithmeticReport.Create([], Costs).Summary());
    }

    [Fact]
    public void The_report_counts_and_prices_each_function_and_the_program()
    {
        var report = RuntimeArithmeticReport.Create(
            [
                new RuntimeArithmeticSequence("Main", RuntimeArithmeticOperation.Shift8, ">>"),
                new RuntimeArithmeticSequence("Score", RuntimeArithmeticOperation.UnsignedDivide16, "%"),
                new RuntimeArithmeticSequence("Main", RuntimeArithmeticOperation.UnsignedDivide16, "/"),
                new RuntimeArithmeticSequence("Score", RuntimeArithmeticOperation.UnsignedDivide16, "/"),
                new RuntimeArithmeticSequence("Score", RuntimeArithmeticOperation.UnsignedDivide16, "/"),
            ],
            Costs);

        var divide = Costs[RuntimeArithmeticOperation.UnsignedDivide16];
        var shift = Costs[RuntimeArithmeticOperation.Shift8];
        Assert.Equal("test-cycles", report.Unit);
        Assert.Equal(5, report.Count);
        Assert.Equal(4 * divide + shift, report.WorstCaseTotal);
        Assert.Equal(
            [
                new RuntimeArithmeticOperationReport("divide-16", "/", 1, divide, divide),
                new RuntimeArithmeticOperationReport("shift-8", ">>", 1, shift, shift),
            ],
            report.Functions.Single(function => function.Function == "Main").Operations);
        var score = report.Functions.Single(function => function.Function == "Score");
        Assert.Equal(3, score.Count);
        Assert.Equal(3 * divide, score.WorstCaseTotal);
        Assert.Equal(
            [
                new RuntimeArithmeticOperationReport("divide-16", "%", 1, divide, divide),
                new RuntimeArithmeticOperationReport("divide-16", "/", 2, divide, 2 * divide),
            ],
            score.Operations);
        Assert.Equal(["Main", "Score"], report.Functions.Select(function => function.Function));
    }

    [Theory]
    [InlineData("*", false, false, RuntimeArithmeticOperation.Multiply8)]
    [InlineData("*", true, true, RuntimeArithmeticOperation.Multiply16)]
    [InlineData("%", false, false, RuntimeArithmeticOperation.UnsignedDivide8)]
    [InlineData("/", false, true, RuntimeArithmeticOperation.SignedDivide8)]
    [InlineData("/", true, false, RuntimeArithmeticOperation.UnsignedDivide16)]
    [InlineData("%", true, true, RuntimeArithmeticOperation.SignedDivide16)]
    [InlineData("<<", false, false, RuntimeArithmeticOperation.Shift8)]
    [InlineData(">>", true, true, RuntimeArithmeticOperation.Shift16)]
    public void An_operator_selects_the_loop_of_its_width_and_signedness(string symbol, bool word, bool signed, RuntimeArithmeticOperation expected)
    {
        Assert.Equal(expected, RuntimeArithmeticOperations.Classify(symbol, word, signed));
    }

    // No builder: these tests emit no bytes.
    private sealed class NoBytes : IFunctionCopies
    {
        public void EnterCopy(string function)
        {
        }

        public void LeaveCopy(string function)
        {
        }
    }
}
