namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Language fragments leave the values they compute on the Master System and stay within their cost
/// budgets (<see cref="CodegenResultCases"/>).
/// </summary>
public sealed class MasterSystemCodegenResultTests
{
    [Theory]
    [InlineData(0, "total=4278")]
    [InlineData(1, "total=4370")]
    public void An_early_exit_can_borrow_storage_needed_only_after_it(int choose, string expected)
    {
        var source = LocalStorageOverlayCases.ExclusivePaths(choose);
        MasterSystemCodegenRun.Run(source).AssertValues(expected);
        RunOnGameGear(source).AssertValues(expected);
    }

    [Fact]
    public void The_low_byte_of_a_word_sum_costs_no_extra_space_and_keeps_its_sign_conversions()
    {
        var wide = CodegenResultCases.LowLane("u16");
        var narrow = CodegenResultCases.LowLane("u8");
        CodegenResultCases.AssertLowLane(MasterSystemCodegenRun.Run(wide), MasterSystemCodegenRun.Run(narrow));
        CodegenResultCases.AssertLowLane(RunOnGameGear(wide), RunOnGameGear(narrow));
    }

    public static TheoryData<string> Cases => CodegenResultCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_fragment_leaves_its_values_within_its_budget(string name)
    {
        var codegenCase = CodegenResultCases.Named(name);
        var run = MasterSystemCodegenRun.Run(codegenCase.Source, directory: codegenCase.Directory);
        CodegenResultCases.Assert(codegenCase, run);
    }

    [Theory]
    [InlineData(CodegenResultCases.CopyBytes)]
    [InlineData(CodegenResultCases.BoundBytes)]
    [InlineData(CodegenResultCases.ShiftBytes)]
    [InlineData(CodegenResultCases.FillBytes)]
    [InlineData(CodegenResultCases.SumBytes)]
    [InlineData(CodegenResultCases.Overlap)]
    [InlineData(CodegenResultCases.AliasedLimit)]
    [InlineData(CodegenResultCases.WrappedOffset)]
    [InlineData(CodegenResultCases.ReusedArrayName)]
    [InlineData(CodegenResultCases.ShadowedArray)]
    [InlineData(CodegenResultCases.InlineArgument)]
    [InlineData(CodegenResultCases.FieldReadThroughAParameter)]
    [InlineData(CodegenResultCases.TargetReadBeforeItsValue)]
    [InlineData(CodegenResultCases.PartPassedBesideAWrite)]
    public void A_fragment_leaves_its_values_on_the_Game_Gear(string name)
    {
        var codegenCase = CodegenResultCases.Named(name);
        CodegenResultCases.Assert(codegenCase, RunOnGameGear(codegenCase.Source));
    }

    private static CodegenRun<MasterSystemTestMachine> RunOnGameGear(string source) =>
        MasterSystemCodegenRun.Run(MasterSystemCodegenRun.Compile(source, MasterSystemProfile.GameGear), gameGear: true);

    [Theory]
    [InlineData(">", 2)]
    [InlineData("<=", 4)]
    public void The_last_word_on_a_page_needs_no_extra_space_or_scan_time(string op, int hits)
    {
        var adjacent = CodegenResultCases.PositionScan(6142, op);
        var boundary = CodegenResultCases.PositionScan(6143, op);
        Check(MasterSystemCodegenRun.Run(adjacent), MasterSystemCodegenRun.Run(boundary));
        Check(RunOnGameGear(adjacent), RunOnGameGear(boundary));

        void Check(CodegenRun<MasterSystemTestMachine> original, CodegenRun<MasterSystemTestMachine> shorter)
        {
            original.AssertValues($"hits={hits}");
            shorter.AssertValues($"hits={hits}");
            // Testing against the start of the next page needs only the high byte.
            Assert.True(shorter.ProgramBytes < original.ProgramBytes);
            Assert.True(shorter.SpanCycles() <= original.SpanCycles());
        }
    }

    [Fact]
    public void A_frame_wait_through_two_calls_keeps_its_timing_at_a_word_boundary()
    {
        static string Source(int bound) => CodegenResultCases.PositionScan(bound, declarations:
            "import RetroSharp.Portable2D; void Wait() { Video.WaitVBlank(); } void Present() { Wait(); }", after: "Present();");
        var adjacent = MasterSystemCodegenRun.Run(Source(6142));
        var boundary = MasterSystemCodegenRun.Run(Source(6143));
        adjacent.AssertValues("hits=2");
        boundary.AssertValues("hits=2");
        Assert.True(boundary.ProgramBytes < adjacent.ProgramBytes);
        // The shorter scan reaches the same wait at a different polling phase.
        Assert.InRange(boundary.Cycles, adjacent.Cycles - 2, adjacent.Cycles);
    }

    [Fact]
    public void A_program_one_byte_over_the_flat_limit_stays_banked()
    {
        var source = CodegenResultCases.PositionScan(6143);
        var flat = MasterSystemCodegenRun.Compile(source);
        var limit = flat.CodeMap!.OwnerRuns.Max(run => run.Start + run.Length);
        var capacity = MasterSystemBankCrossing.MainInCodeBank with { UnbankedProgramBytes = limit - 1 };
        var banked = MasterSystemBankCrossing.Compile(source, capacity: capacity);
        MasterSystemBankCrossing.AssertMainInCodeBank(banked);
        MasterSystemCodegenRun.Run(banked).AssertValues("hits=2");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sequential_words_fit_while_the_loop_keeps_its_running_total(bool gameGear)
    {
        var program = MasterSystemCodegenRun.Compile(LocalStorageOverlayCases.SequentialWords,
            gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
        MasterSystemCodegenRun.Run(program, gameGear: gameGear).AssertValues("total=29070");
    }

    // The new comparison has no unreachable jump after the low byte. Check the
    // cost of skipping the block on both sides of the short-branch range.
    [Fact]
    public void A_page_boundary_inside_a_skipped_block_preserves_the_time_to_jump_across_it()
    {
        static string Source(int bound, int additions) => CodegenResultCases.Fragment(
            "", "u16 w = 6143; u8 skip = 1; u8 a = 0; u8 b = 1;",
            $$"""
            if (skip == 0)
            {
                if (w > {{bound}}) { a += 1; }
                {{string.Join(" ", Enumerable.Repeat("a += b;", additions))}}
            }
            """);
        static long Check(int additions)
        {
            var adjacent = MasterSystemCodegenRun.Run(Source(6142, additions));
            var boundary = MasterSystemCodegenRun.Run(Source(6143, additions));
            adjacent.AssertValues("a=0");
            boundary.AssertValues("a=0");
            Assert.True(boundary.ProgramBytes < adjacent.ProgramBytes);
            Assert.Equal(adjacent.SpanCycles(), boundary.SpanCycles());
            return adjacent.SpanCycles();
        }

        Assert.True(Check(2) > Check(40), "The two blocks must straddle the JR range.");
    }

    [Fact]
    public void A_field_read_before_a_call_is_held_only_when_the_call_may_write_it()
    {
        var (direct, byHand, values, what) = CodegenResultCases.ReceiverReadPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);

        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(RunOnGameGear(direct), RunOnGameGear(byHand), values, what);
    }

    [Fact]
    public void An_inline_parameter_untouched_by_a_nested_call_costs_no_extra_bytes_or_cycles()
    {
        var (direct, byHand, values, what) = CodegenResultCases.StableInlinePrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);

        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(RunOnGameGear(direct), RunOnGameGear(byHand), values, what);
    }

    [Fact]
    public void Type_aliases_add_no_bytes_or_cycles()
    {
        var (aliased, plain, longer) = CodegenResultCases.AliasPrograms;
        CodegenResultCases.AssertAliasesCostNothing(MasterSystemCodegenRun.Run(aliased), MasterSystemCodegenRun.Run(plain), MasterSystemCodegenRun.Run(longer));
    }

    [Fact]
    public void Whole_struct_copies_cost_what_their_field_stores_written_by_hand_cost()
    {
        var (copied, byHand, values, what) = CodegenResultCases.StructCopyPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(copied), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void Initializer_assignments_cost_what_their_field_stores_written_by_hand_cost()
    {
        var (initialized, byHand, values, what) = CodegenResultCases.InitializerAssignmentPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(MasterSystemCodegenRun.Run(initialized), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_struct_declared_with_an_initializer_costs_what_its_declaration_and_stores_cost()
    {
        var (initialized, byHand, values, what) = CodegenResultCases.DeclarationInitializerPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(initialized), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_value_helper_evaluates_an_argument_it_reads_more_than_once_once_at_no_more_than_the_hand_written_cost()
    {
        var (direct, byHand, values, what) = CodegenResultCases.BoundArgumentPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_shared_value_function_keeps_its_shared_body()
    {
        var (source, inlineSource, function, parameter, values) = CodegenResultCases.SharedValueFunctionProgram;
        var run = MasterSystemCodegenRun.Run(source);
        var inlined = MasterSystemCodegenRun.Run(inlineSource);
        run.AssertValues(values);
        inlined.AssertValues(values);
        Assert.True(run.Variables.ContainsKey(RetroSharp.Language.Frontend.SharedBody.SlotName(function, parameter)));
        Assert.True(run.ProgramBytes < inlined.ProgramBytes, $"Expected shared value function ({run.ProgramBytes} bytes) to be smaller than inlined ({inlined.ProgramBytes} bytes).");
    }

    [Fact]
    public void Repeated_loop_positions_and_value_helpers_bind_held_values_at_no_more_than_hand_written_cost()
    {
        var (direct, byHand, values, what) = CodegenResultCases.RepeatedLoopAndValueHelperPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_helper_value_computed_by_statements_costs_what_storing_it_in_a_local_by_hand_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.InlineResultPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_struct_or_class_value_computed_by_statements_costs_what_filling_it_by_hand_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.AggregateResultPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_const_array_read_at_a_constant_index_costs_what_its_element_written_as_a_literal_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.ConstArrayConstantIndexPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);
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
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(MasterSystemCodegenRun.Run(alias), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_class_nested_in_a_union_case_costs_what_its_fields_written_in_the_case_cost()
    {
        var (nested, byHand, values, what) = CodegenResultCases.UnionNestedAggregatePrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(nested), MasterSystemCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void Sibling_scopes_share_bytes_and_live_locals_keep_theirs_across_inline_calls()
    {
        LocalStorageOverlayCases.AssertSharedAndKept(MasterSystemCodegenRun.Run(LocalStorageOverlayCases.Program));
    }

    [Fact]
    public void A_variable_used_after_its_block_ended_is_an_error()
    {
        var exception = Assert.ThrowsAny<Exception>(() => MasterSystemCodegenRun.Run(LocalStorageOverlayCases.OutOfScopeSource));

        Assert.Contains(LocalStorageOverlayCases.OutOfScopeError, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dead_locals_in_a_function_share_bytes_while_live_loop_locals_are_preserved() =>
        LocalStorageOverlayCases.AssertLivenessReusedAndPreserved(MasterSystemCodegenRun.Run(LocalStorageOverlayCases.LivenessProgram));
}
