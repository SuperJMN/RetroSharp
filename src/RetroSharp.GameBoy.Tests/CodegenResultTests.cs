namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Language.Frontend;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Language fragments leave the values they compute on the Game Boy and stay within their cost
/// budgets (<see cref="CodegenResultCases"/>).
/// </summary>
[LongRunning]
public sealed class CodegenResultTests
{
    [Fact]
    public void A_loop_with_a_proven_first_pass_costs_no_more_than_a_do_loop()
    {
        static string Program(string loop) => $$"""
            void Main()
            {
                u8 count = 0;
                i16 i = -3;
                {{loop}}
                u8 done = 1;
                while (true) { }
            }
            """;
        const string body = "{ i += 1; if (i == 3) { continue; } count += 1; }";
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(
            GameBoyCodegenRun.Run(Program($"while (i < 6) {body}")),
            GameBoyCodegenRun.Run(Program($"do {body} while (i < 6);")),
            "i=6 count=8", "a loop entered at least once");
    }

    [Fact]
    public void Sequential_words_fit_while_the_loop_keeps_its_running_total() =>
        GameBoyCodegenRun.Run(LocalStorageOverlayCases.SequentialWords).AssertValues("total=29070");

    [Theory]
    [InlineData(0, "total=4278")]
    [InlineData(1, "total=4370")]
    public void An_early_exit_can_borrow_storage_needed_only_after_it(int choose, string expected) =>
        GameBoyCodegenRun.Run(LocalStorageOverlayCases.ExclusivePaths(choose)).AssertValues(expected);

    [Fact]
    public void The_low_byte_of_a_word_sum_costs_no_extra_space_and_keeps_its_sign_conversions() =>
        CodegenResultCases.AssertLowLane(GameBoyCodegenRun.Run(CodegenResultCases.LowLane("u16")),
            GameBoyCodegenRun.Run(CodegenResultCases.LowLane("u8")));

    public static TheoryData<string> Cases => CodegenResultCases.Names;

    [Fact]
    public void A_word_boundary_needs_only_a_high_byte_comparison_on_Game_Boy()
    {
        var adjacent = GameBoyCodegenRun.Run(CodegenResultCases.PositionScan(6142));
        var boundary = GameBoyCodegenRun.Run(CodegenResultCases.PositionScan(6143));
        adjacent.AssertValues("hits=2");
        boundary.AssertValues("hits=2");
        Assert.True(boundary.ProgramBytes < adjacent.ProgramBytes);
        Assert.True(boundary.SpanCycles() <= adjacent.SpanCycles());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_fragment_leaves_its_values_within_its_budget(string name)
    {
        var codegenCase = CodegenResultCases.Named(name);
        var run = GameBoyCodegenRun.Run(codegenCase.Source, directory: codegenCase.Directory);
        CodegenResultCases.Assert(codegenCase, run);
    }

    [Fact]
    public void A_field_read_before_a_call_is_held_only_when_the_call_may_write_it()
    {
        var (direct, byHand, values, what) = CodegenResultCases.ReceiverReadPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(GameBoyCodegenRun.Run(direct), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void An_inline_parameter_untouched_by_a_nested_call_costs_no_extra_bytes_or_cycles()
    {
        var (direct, byHand, values, what) = CodegenResultCases.StableInlinePrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(GameBoyCodegenRun.Run(direct), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void Type_aliases_add_no_bytes_or_cycles()
    {
        var (aliased, plain, longer) = CodegenResultCases.AliasPrograms;
        CodegenResultCases.AssertAliasesCostNothing(GameBoyCodegenRun.Run(aliased), GameBoyCodegenRun.Run(plain), GameBoyCodegenRun.Run(longer));
    }

    [Fact]
    public void Whole_struct_copies_cost_what_their_field_stores_written_by_hand_cost()
    {
        var (copied, byHand, values, what) = CodegenResultCases.StructCopyPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(GameBoyCodegenRun.Run(copied), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void Initializer_assignments_cost_what_their_field_stores_written_by_hand_cost()
    {
        var (initialized, byHand, values, what) = CodegenResultCases.InitializerAssignmentPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(GameBoyCodegenRun.Run(initialized), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_struct_declared_with_an_initializer_costs_what_its_declaration_and_stores_cost()
    {
        var (initialized, byHand, values, what) = CodegenResultCases.DeclarationInitializerPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(GameBoyCodegenRun.Run(initialized), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_value_helper_evaluates_an_argument_it_reads_more_than_once_once_at_no_more_than_the_hand_written_cost()
    {
        var (direct, byHand, values, what) = CodegenResultCases.BoundArgumentPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(GameBoyCodegenRun.Run(direct), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_shared_value_function_keeps_its_shared_body()
    {
        var (source, inlineSource, function, parameter, values) = CodegenResultCases.SharedValueFunctionProgram;
        var run = GameBoyCodegenRun.Run(source);
        var inlined = GameBoyCodegenRun.Run(inlineSource);
        run.AssertValues(values);
        inlined.AssertValues(values);
        Assert.True(run.Variables.ContainsKey(SharedBody.SlotName(function, parameter)));
        Assert.True(run.ProgramBytes < inlined.ProgramBytes, $"Expected shared value function ({run.ProgramBytes} bytes) to be smaller than inlined ({inlined.ProgramBytes} bytes).");
    }

    [Fact]
    public void Repeated_loop_positions_and_value_helpers_bind_held_values_at_no_more_than_hand_written_cost()
    {
        var (direct, byHand, values, what) = CodegenResultCases.RepeatedLoopAndValueHelperPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(GameBoyCodegenRun.Run(direct), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_helper_value_computed_by_statements_costs_what_storing_it_in_a_local_by_hand_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.InlineResultPrograms;
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(GameBoyCodegenRun.Run(direct), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_struct_or_class_value_computed_by_statements_costs_what_filling_it_by_hand_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.AggregateResultPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(GameBoyCodegenRun.Run(direct), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_const_array_read_at_a_constant_index_costs_what_its_element_written_as_a_literal_costs()
    {
        var (direct, byHand, values, what) = CodegenResultCases.ConstArrayConstantIndexPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(GameBoyCodegenRun.Run(direct), GameBoyCodegenRun.Run(byHand), values, what);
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
        CodegenResultCases.AssertCostsNoMoreThanWrittenByHand(GameBoyCodegenRun.Run(alias), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void A_class_nested_in_a_union_case_costs_what_its_fields_written_in_the_case_cost()
    {
        var (nested, byHand, values, what) = CodegenResultCases.UnionNestedAggregatePrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(GameBoyCodegenRun.Run(nested), GameBoyCodegenRun.Run(byHand), values, what);
    }

    [Fact]
    public void Sibling_scopes_share_bytes_and_live_locals_keep_theirs_across_subroutine_calls()
    {
        var run = GameBoyCodegenRun.Run(LocalStorageOverlayCases.Program);

        Assert.True(
            run.Variables.ContainsKey(RetroSharp.Language.Frontend.SharedBody.SlotName(LocalStorageOverlayCases.Scribble, "seed")),
            "Scribble is no longer a subroutine, so the test no longer calls one from a nested block.");
        LocalStorageOverlayCases.AssertSharedAndKept(run);
    }

    [Fact]
    public void A_subroutine_names_its_parameter_though_a_closed_block_of_main_declared_the_name()
    {
        // The SDK call in Move's body names its parameter x, which the subroutine aliases to its
        // parameter slot; Main's block declared an x of its own, dead by the time the body is
        // emitted after Main (#1433).
        const string source = """
            import RetroSharp.Portable2D;

            void Move(u8 x)
            {
                Camera.SetPosition(x, 0);
            }

            void Main()
            {
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                u8 done = 0;
                {
                    u8 x = 3;
                    done = x;
                }
                Move(1);
                Move(2);
                done = 1;
                while (true) { }
            }
            """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source);

        Assert.True(
            build.Report.UserVariables.Any(variable => variable.Name == RetroSharp.Language.Frontend.SharedBody.SlotName("Move", "x")),
            "Move is no longer a subroutine, so the test no longer emits its body after Main.");
    }

    [Fact]
    public void A_variable_used_after_its_block_ended_is_an_error()
    {
        var exception = Assert.ThrowsAny<Exception>(() => GameBoyCodegenRun.Run(LocalStorageOverlayCases.OutOfScopeSource));

        Assert.Contains(LocalStorageOverlayCases.OutOfScopeError, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dead_locals_in_a_function_share_bytes_while_live_loop_locals_are_preserved() =>
        LocalStorageOverlayCases.AssertLivenessReusedAndPreserved(GameBoyCodegenRun.Run(LocalStorageOverlayCases.LivenessProgram));

    // #4505: a scoped local takes high RAM, which LDH reaches a machine cycle sooner than work RAM, so the same loop
    // costs less over a block's locals than over Main's own, the block's test and copy included; once high RAM is
    // full, a scoped local takes work RAM, and both keep their values.
    [Fact]
    public void Scoped_locals_take_high_ram_first_and_work_ram_once_it_is_full()
    {
        var run = GameBoyCodegenRun.Run(
            """
            void Main()
            {
                u8 mark = 0;
                u8 done = 0;
                u16 mainSum = 0;
                u8 mainI = 0;
                u16 scopedSum = 0;
                u16 spilledSum = 0;
                mark = 1;
                while (mainI < 40) { mainSum += mainI; mainI++; }
                mark = 2;
                if (mark == 2)
                {
                    u16 sum = 0;
                    u8 i = 0;
                    while (i < 40) { sum += i; i++; }
                    scopedSum = sum;
                }

                mark = 3;
                if (mainSum != 0)
                {
                    u16 sum = 0;
                    for (u8 i = 0; i < 40; i++) { sum += i; }
                    u8 fill[86];
                    fill[0] = 1;
                    u16 a0 = sum;
                    u16 a1 = a0 + 1;
                    u16 a2 = a1 + 1;
                    u16 a3 = a2 + 1;
                    u16 a4 = a3 + 1;
                    u16 a5 = a4 + 1;
                    u16 a6 = a5 + 1;
                    u16 a7 = a6 + 1;
                    u16 a8 = a7 + 1;
                    u16 a9 = a8 + 1;
                    spilledSum = a0 + a1 + a2 + a3 + a4 + a5 + a6 + a7 + a8 + a9 + sum + fill[0] - 1;
                }

                done = 1;
                while (true) { }
            }
            """);

        Assert.True(
            run.Variables.Values.Any(variable => variable.Address >= 0xFF80) && run.Variables.Values.Any(variable => variable.Address is >= 0xC000 and < 0xC0E0 && variable.Name.Contains("a9", StringComparison.Ordinal)),
            "The scoped locals no longer fill high RAM and spill into work RAM, so the test no longer exercises both.");
        run.AssertValues("mainSum=780 scopedSum=780 spilledSum=8625");
        Assert.True(
            run.SpanCycles(2) < run.SpanCycles(1),
            $"The loop over scoped locals took {run.SpanCycles(2)} cycles, no fewer than the {run.SpanCycles(1)} of the same loop over Main's own.");
    }
}
