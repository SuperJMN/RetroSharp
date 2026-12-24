namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Language fragments leave the values they compute on the NES and stay within their cost budgets
/// (<see cref="CodegenResultCases"/>).
/// </summary>
[LongRunning]
public sealed class CodegenResultTests
{
    public static TheoryData<string> Cases => CodegenResultCases.Names;

    [Fact]
    public void Reusing_an_array_name_cannot_write_past_the_new_array()
    {
        var run = NesCodegenRun.Run("""
            struct Wide { u16 x; u8 y; }
            struct Narrow { u16 x; }
            void Main()
            {
                u8 i = 2;
                u16 first = 0;
                u16 adjacent = 0;
                u16 last = 0;
                {
                    Wide slots[3];
                    slots[2].x = 9;
                    first = slots[i].x;
                }
                {
                    Narrow slots[3];
                    u16 guard = 42;
                    slots[i].x = 1234;
                    adjacent = guard;
                    last = slots[2].x;
                }
                u8 done = 1;
                while (true) { }
            }
            """);
        run.AssertValues("first=9 adjacent=42 last=1234");
    }


    [Theory]
    [InlineData("i8 x = -128; i8 r = x / -128;", "r=1")]
    [InlineData("i8 x = -128; i8 r = x % -128;", "r=0")]
    [InlineData("u8 x = 2; u8 y = 3; u8 r = 0; if (((x * y) & 255) == 0) { r = 1; }", "r=0")]
    [InlineData("u8 x = 2; u8 y = 3; u8 r = 0; if (((x * y) & 255) != 0) { r = 1; }", "r=1")]
    public void Arithmetic_uses_the_signed_divisor_and_tests_the_result_of_a_masked_product(string body, string expected)
    {
        NesCodegenRun.Run("void Main() { " + body + " u8 done = 1; while (true) { } }").AssertValues(expected);
    }

    [Fact]
    public void A_shadowing_array_uses_its_own_stride_and_leaves_the_outer_selection_intact()
    {
        var run = NesCodegenRun.Run("""
            struct Small { u8 x; u8 y; }
            struct Big { u8 x; u8 y; u8 z; }
            void Main()
            {
                u8 i = 1;
                Small slots[3];
                slots[1].x = 9;
                u8 first = slots[i].x;
                u8 inner = 0;
                {
                    Big slots[3];
                    slots[1].x = 11;
                    inner = slots[i].x;
                }
                u8 last = slots[i].x;
                u8 done = 1;
                while (true) { }
            }
            """);
        run.AssertValues("first=9 inner=11 last=9");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_fragment_leaves_its_values_within_its_budget(string name)
    {
        var codegenCase = CodegenResultCases.Named(name);
        var run = NesCodegenRun.Run(codegenCase.Source);
        CodegenResultCases.Assert(codegenCase, run);
    }

    // Equal high bytes force the low-byte comparison too. Leave room for placement
    // changes but less than the cost of spilling even one byte (13 cycles).
    [Theory]
    [InlineData("u16", 65534, 65535, 45, 57)]
    [InlineData("i16", 32766, 32767, 62, 71)]
    public void Word_comparisons_read_both_bytes_within_the_NES_budget(
        string type, int smaller, int larger, int fixedBudget, int indexedBudget)
    {
        var source = CodegenResultCases.Fragment(
            "",
            $$"""
            {{type}} left = {{smaller}};
            {{type}} right = {{larger}};
            {{type}} words[2];
            u8 index = 1;
            words[0] = left;
            words[index] = right;
            u8 hits = 0;
            """,
            "if (left < right) { hits += 1; }",
            "if (left < words[index]) { hits += 2; }");
        var run = NesCodegenRun.Run(source);

        run.AssertValues("hits=3");
        run.AssertSpanWithin(fixedBudget, "word comparison with a variable");
        run.AssertSpanWithin(indexedBudget, "word comparison with an indexed element", from: 3);
    }

    [Fact]
    public void Word_updates_carry_and_borrow_directly_from_stored_operands()
    {
        var source = CodegenResultCases.Fragment(
            "",
            """
            u16 value = 65535;
            u16 delta = 257;
            u8 step = 255;
            u16 other = 256;
            """,
            "value += delta; other -= step;",
            "delta = other - delta; other = value + step;");
        var run = NesCodegenRun.Run(source);

        run.AssertValues("value=256 delta=65280 other=511");
        // Allow a few cycles of placement variation, less than a round trip
        // through a temporary for the high byte.
        run.AssertSpanWithin(48, "compound word updates");
        run.AssertSpanWithin(84, "word arithmetic with a destination read on the right", from: 3);
    }

    [Fact]
    public void Indexed_word_updates_widen_the_byte_operand_and_keep_the_index()
    {
        var source = CodegenResultCases.Fragment(
            "",
            """
            u16 words[2] = [7, 257];
            u8 index = 1;
            i8 step = -1;
            u8 width = 255;
            """,
            "words[index] += step;",
            "words[index] -= width;");
        var run = NesCodegenRun.Run(source);

        run.AssertValues("words[0]=7 words[1]=1");
        run.AssertSpanWithin(100, "adding a signed byte to an indexed word");
        run.AssertSpanWithin(82, "subtracting an unsigned byte from an indexed word", from: 3);
    }

    [Fact]
    public void A_field_read_before_a_call_is_held_only_when_the_call_may_write_it()
    {
        var (direct, byHand, values, what) = CodegenResultCases.ReceiverReadPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void Type_aliases_add_no_bytes_or_cycles()
    {
        var (aliased, plain, longer) = CodegenResultCases.AliasPrograms;
        CodegenResultCases.AssertAliasesCostNothing(NesCodegenRun.Run(aliased), NesCodegenRun.Run(plain), NesCodegenRun.Run(longer));
    }

    [Fact]
    public void Whole_struct_copies_cost_what_their_field_stores_written_by_hand_cost()
    {
        var (copied, byHand, values, what) = CodegenResultCases.StructCopyPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(NesCodegenRun.Run(copied), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void Initializer_assignments_stay_within_budget_over_field_stores()
    {
        var (initialized, byHand, values, what) = CodegenResultCases.InitializerAssignmentPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(initialized), NesCodegenRun.Run(byHand), values, what,
            extraBytes: 12, extraCycles: 16);
    }

    [Fact]
    public void A_struct_declared_with_an_initializer_costs_what_its_declaration_and_stores_cost()
    {
        var (initialized, byHand, values, what) = CodegenResultCases.DeclarationInitializerPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(NesCodegenRun.Run(initialized), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_value_helper_evaluates_an_argument_it_reads_more_than_once_once_within_budget()
    {
        var (direct, byHand, values, what) = CodegenResultCases.BoundArgumentPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what,
            extraBytes: 174, extraCycles: 210);
    }

    [Fact]
    public void A_shared_value_function_keeps_its_shared_body()
    {
        var (source, inlineSource, function, parameter, values) = CodegenResultCases.SharedValueFunctionProgram;
        var run = NesCodegenRun.Run(source);
        var inlined = NesCodegenRun.Run(inlineSource);
        run.AssertValues(values);
        inlined.AssertValues(values);
        Assert.True(run.Variables.ContainsKey(RetroSharp.Language.Frontend.SharedBody.SlotName(function, parameter)));
        Assert.True(run.ProgramBytes < inlined.ProgramBytes, $"Expected shared value function ({run.ProgramBytes} bytes) to be smaller than inlined ({inlined.ProgramBytes} bytes).");
    }

    [Fact]
    public void Repeated_loop_positions_and_value_helpers_bind_held_values_within_budget()
    {
        var (direct, byHand, values, what) = CodegenResultCases.RepeatedLoopAndValueHelperPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what,
            extraBytes: 7, extraCycles: 52);
    }

    [Fact]
    public void A_helper_value_computed_by_statements_costs_what_storing_it_in_a_local_by_hand_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.InlineResultPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_struct_or_class_value_computed_by_statements_costs_what_filling_it_by_hand_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.AggregateResultPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_const_array_read_at_a_constant_index_costs_what_its_element_written_as_a_literal_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.ConstArrayConstantIndexPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what);
    }

    [Theory]
    [InlineData("constant")]
    [InlineData("named constant")]
    [InlineData("constant expression")]
    [InlineData("runtime")]
    [InlineData("in a helper")]
    [InlineData("nested field")]
    [InlineData("value helper")]
    [InlineData("value helper at a parameter index")]
    [InlineData("runtime, written after")]
    public void A_ref_local_costs_what_the_element_chain_written_by_hand_costs(string index)
    {
        var (alias, byHand, values, what) = CodegenResultCases.RefLocalPrograms(index);
        CodegenResultCases.AssertCostsWhatWrittenByHand(NesCodegenRun.Run(alias), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_class_nested_in_a_union_case_costs_what_its_fields_written_in_the_case_cost()
    {
        var (nested, byHand, values, what) = CodegenResultCases.UnionNestedAggregatePrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(NesCodegenRun.Run(nested), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void Sibling_scopes_share_bytes_and_live_locals_keep_theirs_across_shared_body_calls()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(LocalStorageOverlayCases.Program);

        Assert.True(
            build.Report.SharedUserBodies.Any(function => function.Function == LocalStorageOverlayCases.Scribble),
            "Scribble no longer shares one body, so the test no longer calls a body emitted after Main from a nested block.");
        LocalStorageOverlayCases.AssertSharedAndKept(NesCodegenRun.Run(build));
    }

    [Fact]
    public void A_variable_used_after_its_block_ended_is_an_error()
    {
        var exception = Assert.ThrowsAny<Exception>(() => NesCodegenRun.Run(LocalStorageOverlayCases.OutOfScopeSource));

        Assert.Contains(LocalStorageOverlayCases.OutOfScopeError, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dead_locals_in_a_function_share_bytes_while_live_loop_locals_are_preserved()
    {
        LocalStorageOverlayCases.AssertLivenessReusedAndPreserved(NesCodegenRun.Run(LocalStorageOverlayCases.LivenessProgram));
        var pinnedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(LocalStorageOverlayCases.PinnedScratchWithSharedBodyProgram);
        Assert.True(
            pinnedBuild.Report.SharedUserBodies.Any(function => function.Function == "Churn@churner"),
            "Churn@churner no longer shares one body, so the test no longer exercises lazy pinned scratch with a shared body.");
        LocalStorageOverlayCases.AssertPinnedScratchPreservesSharedBodyCallLocals(NesCodegenRun.Run(pinnedBuild));
    }

}
