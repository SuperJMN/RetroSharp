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
    public static TheoryData<string> Cases => CodegenResultCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_fragment_leaves_its_values_within_its_budget(string name)
    {
        var codegenCase = CodegenResultCases.Named(name);
        var run = MasterSystemCodegenRun.Run(codegenCase.Source);
        CodegenResultCases.Assert(codegenCase, run);
    }

    [Theory]
    [InlineData(CodegenResultCases.FieldReadThroughAParameter)]
    [InlineData(CodegenResultCases.TargetReadBeforeItsValue)]
    [InlineData(CodegenResultCases.PartPassedBesideAWrite)]
    [InlineData(CodegenResultCases.WordAgainstAHighByteBoundary)]
    [InlineData(CodegenResultCases.SignedWordAgainstAHighByteBoundary)]
    [InlineData(CodegenResultCases.EqualHighBytes)]
    public void A_fragment_leaves_its_values_on_the_Game_Gear(string name)
    {
        var codegenCase = CodegenResultCases.Named(name);
        CodegenResultCases.Assert(codegenCase, RunOnGameGear(codegenCase.Source));
    }

    private static CodegenRun<MasterSystemTestMachine> RunOnGameGear(string source) =>
        MasterSystemCodegenRun.Run(MasterSystemCodegenRun.Compile(source, MasterSystemProfile.GameGear), gameGear: true);

    [Fact]
    public void A_field_read_before_a_call_is_held_only_when_the_call_may_write_it()
    {
        var (direct, byHand, values, what) = CodegenResultCases.ReceiverReadPrograms;
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);

        CodegenResultCases.AssertCostsWhatWrittenByHand(RunOnGameGear(direct), RunOnGameGear(byHand), values, what);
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
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(initialized), MasterSystemCodegenRun.Run(byHand), values, what);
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
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(direct), MasterSystemCodegenRun.Run(byHand), values, what);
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
        CodegenResultCases.AssertCostsWhatWrittenByHand(MasterSystemCodegenRun.Run(alias), MasterSystemCodegenRun.Run(byHand), values, what);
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
