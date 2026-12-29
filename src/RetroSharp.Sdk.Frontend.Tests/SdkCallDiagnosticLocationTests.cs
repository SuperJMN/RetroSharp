namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class SdkCallDiagnosticLocationTests
{
    // An error in the author's call is placed on the argument that causes it, or on the call when it is the
    // call as a whole that is wrong.
    [Theory]
    [InlineData("camera_set_position(70000, 0, 3, 0);", DiagnosticCodes.SdkArgumentOutOfRange, "70000")]
    [InlineData("camera_set_position(x + 1, 0, 3, 0);", DiagnosticCodes.SdkArgumentForm, "x + 1")]
    [InlineData("camera_set_position(0, 0, 7, 0);", DiagnosticCodes.SdkArgumentOutOfRange, "7")]
    [InlineData("camera_set_position(0, 0, 3, 4);", DiagnosticCodes.SdkArgumentOutOfRange, "4")]
    [InlineData("camera_set_position(1);", DiagnosticCodes.SdkArgumentForm, "camera_set_position(1)")]
    public void A_collector_error_is_placed_on_the_argument_or_call_that_causes_it(string statement, string code, string located)
    {
        var (text, call) = Parse(statement);

        var target = new TargetIntrinsicCatalog("gg", "Game Gear", []).WithFunctionSpelling(_ => "Camera.Place");
        var error = DiagnosticAssert.Throws(() => Portable2DAnalysis.ReadSetCameraPosition(call, target), code, text, located);
        Assert.Contains("Camera.Place", error.Message);
    }

    [Fact]
    public void A_library_forwarding_a_named_argument_to_another_slot_reports_the_written_parameter()
    {
        // The helper forwards the same argument twice. Both values have the same location.
        var (text, call) = Parse("Forward(7);");
        var library = new RetroSharpParser().Parse(new SourceFile("library.rcs", """
            extern void place(i16 x, i16 y, i16 axes, i16 within);
            void Move(i16 y, i16 axes) { place(0, y, axes, 0); }
            """) { IsLibrary = true }).Value;
        var helper = new RetroSharpParser().Parse(new SourceFile("helper.rcs",
            "void Forward(i16 value) { Move(y: value, axes: value); }")).Value;
        var forwarded = Expand(library, "Move", Expand(helper, "Forward", call));

        var error = DiagnosticAssert.Throws(() => Portable2DAnalysis.ReadSetCameraPosition(forwarded, new("gg", "Game Gear", [])),
            DiagnosticCodes.SdkArgumentOutOfRange, text, "7");
        Assert.Equal("'Move' argument 2 must be between 1 and 3 on Game Gear.", error.Message);
    }

    [Theory]
    [InlineData("(i16)axes", "7", "'Move' argument 1 must be between 1 and 3 on Game Gear.")]
    [InlineData("4", "Move(7)", "A value supplied by 'Move' must be between 1 and 3 on Game Gear.")]
    public void A_library_cast_forwards_an_argument_and_a_library_literal_belongs_to_the_call(string operand, string located, string message)
    {
        var (text, call) = Parse("Move(7);");
        var library = new RetroSharpParser().Parse(new SourceFile("library.rcs", $$"""
            extern void place(i16 x, i16 y, i16 axes, i16 within);
            void Move(i16 axes) { place(0, 0, {{operand}}, 0); }
            """) { IsLibrary = true }).Value;
        var forwarded = Expand(library, "Move", call);
        var error = DiagnosticAssert.Throws(() => Portable2DAnalysis.ReadSetCameraPosition(forwarded, new("gg", "Game Gear", [])),
            DiagnosticCodes.SdkArgumentOutOfRange, text, located);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void An_argument_that_is_not_constant_is_placed_at_the_argument()
    {
        var (text, call) = Parse("camera_set_position(x, 0);");

        DiagnosticAssert.Throws(
            () => SdkCallReader.ConstValue(call.Parameters.First(), "argument 1"),
            DiagnosticCodes.SdkArgumentNotConstant,
            text,
            "x");
    }

    private static FunctionCall Expand(ProgramSyntax program, string name, FunctionCall call)
    {
        var function = program.Functions.Single(f => f.Name == name);
        var body = LanguageFrontend.ExpandStatementHelper(function, call, LanguageFrontend.FunctionsByName(program));
        return Assert.IsType<FunctionCall>(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(body.Statements)).Expression);
    }

    private static (string Text, FunctionCall Call) Parse(string statement)
    {
        var text = $"void Main() {{ i16 x = 1; {statement} }}";
        var program = new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value;
        var main = program.Functions.Single(function => function.Name == "Main");
        var call = main.Block.Statements.OfType<ExpressionStatementSyntax>().Select(s => s.Expression).OfType<FunctionCall>().Single();
        return (text, call);
    }
}
