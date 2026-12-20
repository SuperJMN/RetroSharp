using CSharpFunctionalExtensions;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// A caller that only asks whether a call fits a function gets "no" for the calls the binding rules
/// reject, with the diagnostic that rejects them, and nothing else: a failure of the compiler itself
/// is not an answer to that question and propagates.
/// </summary>
public class TryBindHelperArgumentsTests
{
    [Fact]
    public void A_call_the_rules_reject_is_answered_with_its_diagnostic_and_not_thrown()
    {
        var function = Function(new ParameterSyntax("u8", "a"));
        var call = new FunctionCall("F", [new ConstantSyntax("1"), new ConstantSyntax("2")]);

        var fits = LanguageFrontend.TryBindHelperArguments(function, call, out var bound, out var rejection);

        fits.Should().BeFalse();
        bound.Should().BeNull();
        rejection!.Code.Should().Be(DiagnosticCodes.CallArgumentMismatch);
        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LanguageFrontend.BindHelperArguments(function, call));
        thrown.Diagnostics.Should().ContainSingle().Which.Should().Be(rejection);
    }

    [Fact]
    public void A_call_that_fits_is_bound_with_its_defaults()
    {
        var function = Function(
            new ParameterSyntax("u8", "a"),
            new ParameterSyntax("u8", "b", Maybe<ExpressionSyntax>.From(new ConstantSyntax("7"))));

        var fits = LanguageFrontend.TryBindHelperArguments(
            function, new FunctionCall("F", [new ConstantSyntax("1")]), out var bound, out _);

        fits.Should().BeTrue();
        bound!.Keys.Should().Equal("a", "b");
    }

    [Fact]
    public void A_default_the_bound_arguments_cannot_be_substituted_into_is_a_rejection_with_its_diagnostic()
    {
        var parsed = new RetroSharpParser().Parse(
            "inline u8 F(ref u8 item, u8 b = item.Value()) { return b; } void Main() { u8 items[2]; F(ref items[0]); }");
        parsed.Should().Succeed();
        var function = parsed.Value.Functions.Single(candidate => candidate.Name == "F");
        var call = parsed.Value.Functions.Single(candidate => candidate.Name == "Main").Block.Statements
            .OfType<ExpressionStatementSyntax>().Single().Expression.Should().BeOfType<FunctionCall>().Subject;

        var fits = LanguageFrontend.TryBindHelperArguments(function, call, out var bound, out var rejection);

        fits.Should().BeFalse();
        bound.Should().BeNull();
        rejection!.Code.Should().Be(DiagnosticCodes.CallArgumentMismatch);
        var thrown = Assert.Throws<CompilerDiagnosticException>(() => LanguageFrontend.BindHelperArguments(function, call));
        thrown.Diagnostics.Should().ContainSingle().Which.Should().Be(rejection);
    }

    [Fact]
    public void A_failure_of_the_compiler_while_binding_is_not_turned_into_a_call_that_does_not_fit()
    {
        // A default that cannot be substituted is a broken invariant, never a verdict on the call.
        var function = Function(
            new ParameterSyntax("u8", "a", Maybe<ExpressionSyntax>.From(new RefArgumentSyntax(new ConstantSyntax("1")))));
        var call = new FunctionCall("F", []);

        Assert.Throws<InternalCompilerError>(() => LanguageFrontend.TryBindHelperArguments(function, call, out _, out _));
    }

    private static FunctionSyntax Function(params ParameterSyntax[] parameters) =>
        new("void", "F", parameters, new BlockSyntax([]));
}
