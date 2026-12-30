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
    [Fact]
    public void Zero_tests_recover_after_a_call_and_a_join_and_a_comparison_still_supplies_carry()
    {
        var builder = new PrgBuilder(0xE000);
        builder.LoadAImmediate(0);
        builder.CallSubroutine("changeFlags");
        builder.TestA();
        builder.BranchRelative(0xD0, "failed");
        builder.LoadXImmediate(1);
        builder.JumpAbsolute("join");
        builder.LoadAImmediate(1);
        builder.Label("join");
        builder.TestA();
        builder.BranchRelative(0xD0, "failed");
        builder.LoadAImmediate(0);
        builder.ClearCarry();
        builder.CompareImmediate(0);
        builder.RotateLeftA();
        builder.Return();
        builder.Label("failed");
        builder.LoadAImmediate(2);
        builder.Return();
        builder.Label("changeFlags");
        builder.LoadXImmediate(1);
        builder.Return();

        var rom = NesMmc3TestRomBuilder.Create();
        NesMmc3TestRomBuilder.WritePrg(rom, NesMmc3TestRomBuilder.DefaultPrgBankCount - 1, 0xE000, builder.Build());
        Assert.Equal(1, new NesTestCpu(rom).RunRoutine(0xE000).A);
    }

    public static TheoryData<string> Cases => CodegenResultCases.Names;

    [Fact]
    public void An_inlined_argument_survives_a_variable_shift_in_the_other_operand()
    {
        NesCodegenRun.Run("""
            static class G { static i8 t; static i8 r; }
            i8 Clamp(i8 a, i8 top)
            {
                if (a > top) { return top; }
                if (a < -100) { return -100; }
                return a;
            }
            void Main()
            {
                u8 n = 9;
                i8 top = 79;
                G.t = -2;
                u8 pass = 0;
                while (pass < 2)
                {
                    G.r = (i8)(Clamp(G.t, top) & (i8)(top + (i8)(G.t << n)));
                    pass += 1;
                }
                i8 result = G.r;
                u8 done = 1;
                while (true) { }
            }
            """).AssertValues("result=78");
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

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_fragment_leaves_its_values_within_its_budget(string name)
    {
        var codegenCase = CodegenResultCases.Named(name);
        var run = NesCodegenRun.Run(codegenCase.Source, directory: codegenCase.Directory);
        CodegenResultCases.Assert(codegenCase, run);
    }

    // Equal high bytes force the low-byte comparison too. Leave room for placement
    // changes but less than the cost of spilling even one byte (13 cycles).
    [Theory]
    [InlineData("u16", 65534, 65535, 45, 54)]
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
    public void Comparing_to_a_word_boundary_needs_only_one_extra_byte_comparison()
    {
        static string Program(int boundary) => $$"""
            void Main() {
                u16 below = 511;
                u16 edge = 512;
                u16 above = 513;
                u8 hits = 0;
                if (below < {{boundary}}) { hits += 1; }
                if (edge < {{boundary}}) { hits += 2; }
                if (above >= {{boundary}}) { hits += 4; }
                u8 done = 1;
                while (true) { }
            }
            """;

        var aligned = NesCodegenRun.Run(Program(512));
        var both = NesCodegenRun.Run(Program(513));

        aligned.AssertValues("hits=5");
        both.AssertValues("hits=7");
        // Per comparison there is room for a load and a compare, including
        // an absolute address, without another conditional branch.
        Assert.True(both.ProgramBytes <= aligned.ProgramBytes + 3 * 5);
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
        run.AssertSpanWithin(55, "adding a signed byte to an indexed word");
        run.AssertSpanWithin(39, "subtracting an unsigned byte from an indexed word", from: 3);
    }

    [Fact]
    public void A_field_read_before_a_call_is_held_only_when_the_call_may_write_it()
    {
        var (direct, byHand, values, what) = CodegenResultCases.ReceiverReadPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void An_inline_parameter_untouched_by_a_nested_call_costs_no_extra_bytes_or_cycles()
    {
        var (direct, byHand, values, what) = CodegenResultCases.StableInlinePrograms;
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
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(initialized), NesCodegenRun.Run(byHand), values, what);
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
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what);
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
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_helper_value_computed_by_statements_costs_what_storing_it_in_a_local_by_hand_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.InlineResultPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(NesCodegenRun.Run(direct), NesCodegenRun.Run(byHand), values, what);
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
