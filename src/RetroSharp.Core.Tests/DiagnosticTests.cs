namespace RetroSharp.Core.Tests;

using Xunit;

public sealed class DiagnosticTests
{
    [Fact]
    public void A_diagnostic_error_keeps_its_message_and_location()
    {
        var file = new SourceFile("/game/main.rcs", "u8 x = y;");
        var span = new SourceSpan(file, 7, 1);

        var exception = Diagnostics.Error(span, "RS0001", "Use of undeclared variable 'y'.");

        Assert.IsAssignableFrom<InvalidOperationException>(exception);
        Assert.Equal("Use of undeclared variable 'y'.", exception.Message);
        Assert.Equal(new Diagnostic("RS0001", DiagnosticSeverity.Error, "Use of undeclared variable 'y'.", span), Assert.Single(exception.Diagnostics));
    }

    [Fact]
    public void Several_diagnostics_join_their_messages_by_line()
    {
        var exception = new CompilerDiagnosticException(
        [
            new Diagnostic("RS0001", DiagnosticSeverity.Error, "first", default),
            new Diagnostic("RS0002", DiagnosticSeverity.Error, "second", default),
        ]);

        Assert.Equal("first" + Environment.NewLine + "second", exception.Message);
    }

    [Fact]
    public void Annotate_preserves_a_diagnostic_subclass_when_no_note_applies()
    {
        var file = new SourceFile("/game/main.rcs", "void Main() {}");
        var locations = new ProgramLocations(
            new SourceSpan(file, 0, 4),
            new Dictionary<string, SourceSpan>(),
            new[] { new DeclaredResourceFile("Map", new SourceSpan(file, 0, 4)) }.ToLookup(_ => "/game/map.tmj"));
        var subclass = new TypedDiagnosticException(Diagnostics.At(SourceSpan.Program, DiagnosticCodes.TargetCapacityExceeded, "full"));

        Assert.Same(subclass, locations.Annotate(subclass));
    }

    private sealed class TypedDiagnosticException(Diagnostic diagnostic) : CompilerDiagnosticException(diagnostic);
}
