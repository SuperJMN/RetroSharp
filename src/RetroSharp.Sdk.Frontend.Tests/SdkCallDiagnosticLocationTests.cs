namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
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

        DiagnosticAssert.Throws(() => Portable2DAnalysis.ReadSetCameraPosition(call), code, text, located);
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

    private static (string Text, FunctionCall Call) Parse(string statement)
    {
        var text = $"void Main() {{ i16 x = 1; {statement} }}";
        var program = new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value;
        var main = program.Functions.Single(function => function.Name == "Main");
        var call = main.Block.Statements.OfType<ExpressionStatementSyntax>().Select(s => s.Expression).OfType<FunctionCall>().Single();
        return (text, call);
    }
}
