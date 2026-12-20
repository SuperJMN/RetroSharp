namespace RetroSharp.Cli.Tests;

using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>A diagnostic of the compiled program is placed in the file the author wrote (#2476).</summary>
public sealed class DiagnosticLocationTests : IDisposable
{
    private const string ExtraSource = "import RetroSharp.Portable2D;\n// the author's second file\nstatic class Bad\n{\n    u8 field;\n}\n";

    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-diagnostic-location-");

    public void Dispose() => workspace.Delete(recursive: true);

    // The error is in a second file, composed either by concatenation or by the physical-namespace composer, which
    // parses each file itself, so a syntax error would never reach the merged parse in the second case. The second file
    // starts with an import, which composing hoists: its document is still the file as written.
    [Theory]
    [InlineData("")]
    [InlineData(""", "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": "." """)]
    public void A_node_error_in_the_second_file_is_placed_in_that_file(string composition)
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), "import RetroSharp.Portable2D;\nvoid Main() { }\n");
        var extra = Path.Combine(workspace.FullName, "extra.rcs");
        File.WriteAllText(extra, ExtraSource);
        File.WriteAllText(
            Path.Combine(workspace.FullName, "game.retrosharp.json"),
            $$"""{ "targets": ["gb"], "libraries": ["RetroSharp.Portable2D"], "sources": ["main.rcs", "extra.rcs"]{{composition}} }""");

        var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(
            Path.Combine(workspace.FullName, "game.retrosharp.json"), null, null, null, null, [], [])));

        AssertErrorIsInFile(Compile(input), extra);
    }

    // A source file built on its own is a project of one file: its diagnostics carry its path too.
    [Fact]
    public void A_node_error_in_a_source_built_without_a_manifest_is_placed_in_that_file()
    {
        var file = Path.Combine(workspace.FullName, "loose.rcs");
        File.WriteAllText(file, ExtraSource);

        var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(InputPath: file, OutputPath: null, RuntimeAbiOutputPath: null, SymbolsOutputPath: null, Target: "gb", LibraryPaths: [], PluginPaths: [])));

        AssertErrorIsInFile(Compile(input), file);
    }

    // The post-bind resource guard reports an author's misuse of a resource symbol at the identifier or call that
    // causes it, in the author's file (#2526).
    [Theory]
    [InlineData("i16 x = Sprite.Asset(\"marker.png\") + 1;", "Sprite.Asset(\"marker.png\")", "Post-bind resource guard requires 'RetroSharp_Portable2D_Sprite::Asset' to declare its resource with a canonical symbol.")]
    public void A_resource_symbol_misuse_found_by_the_post_bind_guard_is_placed_at_the_authors_code(string body, string located, string message)
    {
        var file = Path.Combine(workspace.FullName, "loose.rcs");
        File.Copy(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"), Path.Combine(workspace.FullName, "marker.png"));
        var source = $"import RetroSharp.Portable2D;\nvoid Main() {{\n    Video.Init();\n    {body}\n}}\n";
        File.WriteAllText(file, source);
        var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(InputPath: file, OutputPath: null, RuntimeAbiOutputPath: null, SymbolsOutputPath: null, Target: "gb", LibraryPaths: [], PluginPaths: [])));

        var error = Compile(input).Diagnostics[0];

        Assert.Equal(DiagnosticCodes.ResourceSymbolUse, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(Path.GetFullPath(file), error.Location.Document!.Path);
        Assert.Equal(source.LastIndexOf(located, StringComparison.Ordinal), error.Location.Start);
        Assert.Equal(located, source.Substring(error.Location.Start, error.Location.Length));
    }

    // An author's resource declaration with an unknown id is placed at the id in the attribute, in the author's file (#2567).
    [Fact]
    public void An_unknown_resource_declaration_is_placed_at_the_id_in_the_attribute()
    {
        var file = Path.Combine(workspace.FullName, "loose.rcs");
        const string source = "static class P { static inline [resource(\"bogus_thing\")] void Foo(i16 a) { } }\nvoid Main() { P.Foo(1); }\n";
        File.WriteAllText(file, source);
        var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(InputPath: file, OutputPath: null, RuntimeAbiOutputPath: null, SymbolsOutputPath: null, Target: "gb", LibraryPaths: [], PluginPaths: [])));

        var error = Compile(input).Diagnostics[0];

        Assert.Equal(DiagnosticCodes.ResourceDeclaration, error.Code);
        Assert.Contains("'bogus_thing'", error.Message);
        Assert.Equal(Path.GetFullPath(file), error.Location.Document!.Path);
        Assert.Equal("\"bogus_thing\"", source.Substring(error.Location.Start, error.Location.Length));
    }

    private static void AssertErrorIsInFile(CompilerDiagnosticException error, string file)
    {
        var location = error.Diagnostics[0].Location;
        Assert.Equal(Path.GetFullPath(file), location.Document!.Path);
        Assert.Equal(File.ReadAllText(file), location.Document.Text);
        Assert.Equal(new TextPosition(2, 0), location.Document.PositionOf(location.Start));
    }

    private static CompilerDiagnosticException Compile(RetroSharpBuildInput input) =>
        Assert.Throws<CompilerDiagnosticException>(() => Prepare(input, SdkRegistryResolver.ResolvePlugins(input.PluginPaths, includeHostPortable2D: !input.NoDefaultLibraries)));

    private static PreparedTargetProgram Prepare(RetroSharpBuildInput input, SdkPluginRegistry plugins) =>
        TargetFrontendPreparation.Prepare(
            new FrontendRequest(
                input.Sources,
                GameBoyTarget.Intrinsics,
                GameBoyTarget.Capabilities)
            {
                BaseDirectory = input.BaseDirectory,
                BaseLibraryRegistry = SdkRegistryResolver.ResolveLibraries(input.LibraryPaths, includeHostDefault: !input.NoDefaultLibraries),
                LibraryImports = input.LibraryImports,
                PluginRegistry = plugins,
                AssetImports = input.AssetImports,
                ProjectImmutableData = input.ProjectImmutableData,
            });
}
