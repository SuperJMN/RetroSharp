namespace RetroSharp.Architecture.Tests;

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using RetroSharp.TestSupport;

/// <summary>
/// Runs Microsoft.CodeAnalysis.BannedApiAnalyzers, as Directory.Build.targets gives it to a project, with one of the
/// repository's lists of banned symbols, on a source compiled against the runtime's assemblies.
/// </summary>
internal static class BannedSymbolsProbe
{
    private const string SymbolIsBanned = "RS0030";

    /// <summary>The calls of <paramref name="source"/> that the list at <paramref name="list"/>, relative to the checkout, bans.</summary>
    public static async Task<ImmutableArray<Diagnostic>> Banned(string source, string list)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Probe", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        var options = new AnalyzerOptions([new RepositoryFile(TestRepository.File(list))]);
        var diagnostics = await compilation.WithAnalyzers([new CSharpSymbolIsBannedAnalyzer()], options).GetAnalyzerDiagnosticsAsync();
        return diagnostics.Where(diagnostic => diagnostic.Id == SymbolIsBanned).ToImmutableArray();
    }

    private sealed class RepositoryFile(string path) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(File.ReadAllText(path));
    }
}
