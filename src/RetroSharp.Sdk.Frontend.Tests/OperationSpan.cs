namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// The location an operation built by hand carries, as the call of the author's program it stands for, and the
/// assertion that a validator reports its error there with the code of its kind.
/// </summary>
internal static class OperationSpan
{
    private const string Call = "Sprite.Draw(hero, 8, 16, 0);";

    public static SourceSpan At { get; } = new(new SourceFile("game.rcs", Call), 0, Call.Length);

    public static CompilerDiagnosticException Rejects(string code, Target2DCapabilities capabilities, SpriteDraw operation) =>
        Located(code, () => Portable2DChecks.Validate(capabilities, operation with { Span = At }));

    public static CompilerDiagnosticException Rejects(string code, Target2DCapabilities capabilities, SdkCameraOperation operation) =>
        Located(code, () => Portable2DChecks.Validate(capabilities, operation with { Span = At }));

    public static CompilerDiagnosticException Rejects(string code, Target2DCapabilities capabilities, SdkCollisionOperation operation) =>
        Located(code, () => Portable2DChecks.Validate(capabilities, operation with { Span = At }));

    public static CompilerDiagnosticException Located(string code, Action action)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(action);
        Assert.Equal(code, error.Diagnostics[0].Code);
        Assert.Equal(At, error.Diagnostics[0].Location);
        return error;
    }
}
