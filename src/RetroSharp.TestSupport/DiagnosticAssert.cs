using RetroSharp.Core;
using Xunit;

namespace RetroSharp.TestSupport;

/// <summary>
/// The assertion for an error of the author's program: it is a diagnostic with the code of its kind, placed on the
/// source text that causes it. It returns the exception so a test still checks the message.
/// </summary>
public static class DiagnosticAssert
{
    public static CompilerDiagnosticException Throws(Action action, string code, string source, string located) =>
        Located(Assert.Throws<CompilerDiagnosticException>(action), code, source, located);

    public static CompilerDiagnosticException Throws(Func<object?> action, string code, string source, string located) =>
        Located(Assert.Throws<CompilerDiagnosticException>(action), code, source, located);

    /// <summary>
    /// For a program compiled from a string that the target merges with the SDK library first: the span is in the merged
    /// text and the diagnostic has no document, so only its code is checked, and the message by the caller.
    /// </summary>
    public static CompilerDiagnosticException ThrowsCode(Func<object?> action, string code)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(action);
        Assert.Equal(code, error.Diagnostics[0].Code);
        return error;
    }

    /// <summary>
    /// For a program the test host merges before the error: the span is in the document the
    /// diagnostic names, not in the test's string, so the text there is checked, for the first diagnostic.
    /// </summary>
    public static CompilerDiagnosticException ThrowsAt(Func<object?> action, string code, string located)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(action);
        var diagnostic = error.Diagnostics[0];
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(located, diagnostic.Location.Document!.Text.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
        return error;
    }

    /// <summary>The error of a resource file the author supplied: its code, and the whole of the file at <paramref name="path"/>.</summary>
    public static CompilerDiagnosticException ThrowsInFile(Action action, string code, string path) =>
        InFile(Assert.Throws<CompilerDiagnosticException>(action), code, path);

    /// <summary>The error of a Tiled map or tileset: its code, and a span (a layer, a map) inside the document at <paramref name="path"/>.</summary>
    public static CompilerDiagnosticException ThrowsInDocument(Action action, string code, string path)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(action);
        var diagnostic = error.Diagnostics[0];
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(Path.GetFullPath(path), diagnostic.Location.Document!.Path);
        return error;
    }

    public static CompilerDiagnosticException InFile(CompilerDiagnosticException error, string code, string path)
    {
        var diagnostic = error.Diagnostics[0];
        Assert.Equal(code, diagnostic.Code);
        Assert.True(diagnostic.Location.IsWholeFile);
        Assert.Equal(Path.GetFullPath(path), diagnostic.Location.Document!.Path);
        return error;
    }

    /// <summary>An error about the whole program (<see cref="SourceSpan.Program"/>): its code and program location.</summary>
    public static T Program<T>(T error, string code) where T : CompilerDiagnosticException
    {
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(code, diagnostic.Code);
        Assert.True(diagnostic.Location.IsProgram, $"Expected a whole-program location (SourceSpan.Program), got {diagnostic.Location}.");
        return error;
    }

    /// <summary>An error about the whole program (<see cref="SourceSpan.Program"/>), thrown by <paramref name="action"/>.</summary>
    public static CompilerDiagnosticException ThrowsProgram(Action action, string code) =>
        Program(Assert.Throws<CompilerDiagnosticException>(action), code);

    public static CompilerDiagnosticException ThrowsProgram(Func<object?> action, string code) =>
        Program(Assert.Throws<CompilerDiagnosticException>(action), code);

    /// <summary>The first diagnostic of an error already caught, for a test that reaches it through a build result.</summary>
    public static CompilerDiagnosticException Located(CompilerDiagnosticException error, string code, string source, string located)
    {
        var diagnostic = error.Diagnostics[0];
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(located, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
        return error;
    }
}
