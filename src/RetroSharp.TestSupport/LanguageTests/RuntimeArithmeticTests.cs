namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Multiplication, division, remainder and shifts over runtime values compute the language's result
/// on every target: byte destinations at 8 bits, word destinations at 16 bits, signed division
/// truncating toward zero, and defined results for division by zero and long shifts. Division by a
/// constant power of two emits no division loop, another constant divisor emits it, and a word
/// comparison evaluates each computed operand once. Each target project derives a sealed class that
/// names its <see cref="ITargetUnderTest"/> and the bytes that open its CPU's division loops.
/// </summary>
[LongRunning]
public abstract class RuntimeArithmeticTests
{
    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The bytes that open the byte division loop in the ROM, <c>null</c> for any byte.</summary>
    protected abstract int?[] ByteDivideLoop { get; }

    /// <summary>The bytes that open the word division loop in the ROM, <c>null</c> for any byte.</summary>
    protected abstract int?[] WordDivideLoop { get; }

    public static TheoryData<string, string, int> Cases => RuntimeArithmeticCases.All;

    [Fact]
    public void A_captured_word_keeps_its_sign_for_each_use_in_an_inline_expression()
    {
        var run = Target.RunToDone("""
            inline i16 Split(i16 n) => n / 2 + n % 2;
            void Main()
            {
                i16 x = -17;
                i16 result = Split(x - 2);
                u8 done = 1;
                while (true) { }
            }
            """);
        run.AssertValues("result=-10");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Runtime_arithmetic_computes_the_language_result(string type, string expression, int expected)
    {
        var run = Target.RunToDone(RuntimeArithmeticCases.Source(type, expression));

        Assert.Equal(RuntimeArithmeticCases.Normalize(type, expected), RuntimeArithmeticCases.Normalize(type, run.Unsigned("result")));
    }

    public static TheoryData<string, string, int> IndexedDestinations => RuntimeArithmeticCases.IndexedDestinations;

    [Theory]
    [MemberData(nameof(IndexedDestinations))]
    public void Runtime_arithmetic_stores_into_a_runtime_indexed_destination(string destination, string statement, int expected)
    {
        var run = Target.RunToDone(RuntimeArithmeticCases.StatementSource(statement));

        Assert.Equal(expected, run.Unsigned(destination));
    }

    public static TheoryData<string, string, string, string, int> CompoundAssignments => RuntimeArithmeticCases.CompoundAssignments;

    [Theory]
    [MemberData(nameof(CompoundAssignments))]
    public void A_compound_assignment_leaves_the_value_of_the_long_form(string type, string place, string binaryOperator, string operand, int expected)
    {
        var run = Target.RunToDone(RuntimeArithmeticCases.CompoundAssignmentSource(type, place, binaryOperator, operand));

        Assert.Equal(expected, run.Unsigned(place));
    }

    [Theory]
    [InlineData("u16", "x", "*", "3")]
    [InlineData("u8", "x", "/", "n")]
    [InlineData("u8", "x", "%", "n")]
    [InlineData("u8", "x", "<<", "3")]
    [InlineData("u16", "x", ">>", "3")]
    [InlineData("u8", "slot.b", "<<", "s")]
    [InlineData("u16", "arr[1]", ">>", "s")]
    [InlineData("u8", "arr[1]", "*", "n")]
    public void A_compound_assignment_compiles_to_the_code_of_the_long_form(string type, string place, string binaryOperator, string operand)
    {
        var compound = Target.Compile(RuntimeArithmeticCases.CompoundAssignmentSource(type, place, binaryOperator, operand));
        var longForm = Target.Compile(RuntimeArithmeticCases.CompoundAssignmentSource(type, place, binaryOperator, operand, longForm: true));

        Assert.Equal(longForm, compound);
    }

    [Fact]
    public void A_compound_assignment_evaluates_an_index_with_effects_once()
    {
        var run = Target.RunToDone(RuntimeArithmeticCases.CompoundAssignmentWithEffectfulIndexSource);

        Assert.Equal(40, run.Unsigned("arr[1]"));
        Assert.Equal(12, run.Unsigned("items[2].a"));
        Assert.Equal(5, run.Unsigned("items[1].a"));
        Assert.Equal(2, run.Unsigned("counter.next"));
    }

    [Fact]
    public void A_wide_literal_argument_splits_into_its_bytes()
    {
        var run = Target.RunToDone(RuntimeArithmeticCases.WideLiteralArgumentSource);

        Assert.Equal(0xBE, run.Byte("pair.high"));
        Assert.Equal(0xEF, run.Byte("pair.low"));
    }

    public static TheoryData<string, string> Rejected => RuntimeArithmeticCases.Rejected;

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Constant_zero_divisors_and_negative_shift_counts_are_rejected(string statement, string diagnostic)
    {
        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(RuntimeArithmeticCases.StatementSource(statement)), DiagnosticCodes.ConstantOperandOutOfRules);
        Assert.Equal(diagnostic, exception.Message);
    }

    [Fact]
    public void A_constant_substituted_into_a_helper_operand_gives_the_runtime_result()
    {
        var run = Target.RunToDone(RuntimeArithmeticCases.SubstitutedConstantOperandsSource);

        foreach (var (name, expected) in RuntimeArithmeticCases.SubstitutedConstantOperandResults)
        {
            var value = run.Unsigned(name);
            Assert.True(expected == value, $"{name}: expected {expected}, got {value}.");
        }
    }

    public static TheoryData<string, string> PowerOfTwoDivisions => RuntimeArithmeticCases.PowerOfTwoDivisions;

    [Theory]
    [MemberData(nameof(PowerOfTwoDivisions))]
    public void Division_by_a_constant_power_of_two_emits_no_division_loop(string type, string expression)
    {
        var rom = Target.Compile(RuntimeArithmeticCases.Source(type, expression));
        Assert.False(ByteSequences.ContainsPattern(rom, ByteDivideLoop), $"{expression} should not emit the byte division loop.");
        Assert.False(ByteSequences.ContainsPattern(rom, WordDivideLoop), $"{expression} should not emit the word division loop.");
    }

    [Theory]
    [InlineData("u8", "a8 / 3")]
    [InlineData("u16", "a16 / 3")]
    public void Division_by_another_constant_emits_the_division_loop(string type, string expression)
    {
        var rom = Target.Compile(RuntimeArithmeticCases.Source(type, expression));
        Assert.True(ByteSequences.ContainsPattern(rom, type == "u8" ? ByteDivideLoop : WordDivideLoop));
    }

    public static TheoryData<string, int> WordComparisonDivisions => RuntimeArithmeticCases.WordComparisonDivisions;

    [Theory]
    [MemberData(nameof(WordComparisonDivisions))]
    public void A_word_comparison_evaluates_each_computed_operand_once(string condition, int divisions)
    {
        var rom = Target.Compile(RuntimeArithmeticCases.IfSource(condition));
        Assert.Equal(divisions, ByteSequences.CountPattern(rom, WordDivideLoop));
    }

    public static TheoryData<string, bool> ComputedWordComparisons => RuntimeArithmeticCases.ComputedWordComparisons;

    [Theory]
    [MemberData(nameof(ComputedWordComparisons))]
    public void A_word_comparison_with_computed_operands_branches_on_the_language_result(string condition, bool holds)
    {
        var run = Target.RunToDone(RuntimeArithmeticCases.ConditionSource(condition));

        Assert.Equal(holds ? 1 : 2, run.Byte("result"));
        Assert.Equal(holds ? 1 : 2, run.Byte("either"));
    }
}
