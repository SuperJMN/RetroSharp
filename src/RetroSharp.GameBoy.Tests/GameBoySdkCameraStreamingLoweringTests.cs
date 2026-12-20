namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoySdkCameraStreamingLoweringTests
{
    [Fact]
    public void Camera_set_position_validates_arity_at_the_sdk_boundary()
    {
        const string source = """
                              void Main() {
                                  Camera.SetPosition(0);
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CompileSource(source), DiagnosticCodes.CallArgumentMismatch);

        Assert.Contains("argument 2", exception.Message, StringComparison.Ordinal);
    }
}
