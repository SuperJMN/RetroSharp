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

    [Theory]
    [InlineData("void Main() { i16 x = «Sprite.Asset(\"marker.png\")» + 1; }", "Sprite.Asset", "SpriteAsset")]
    [InlineData("void Main() { «Sprite.Asset(\"marker.png\")»; }", "Sprite.Asset", "SpriteAsset")]
    [InlineData("void Main() { «Sfx.Asset(\"tone.vgm\")»; }", "Sfx.Asset", "SfxAsset")]
    [InlineData("void Main() { Music.Play(«Music.Asset(\"theme.vgm\")»); }", "Music.Asset", "MusicAsset")]
    [InlineData("void Main() { u8 run = 0; «Animation.Clip(run, 0, 4)»; }", "Animation.Clip", "AnimationClip")]
    [InlineData("void Main() { let x = «RetroSharp.Portable2D.Sprite.Asset(\"marker.png\")»; }", "RetroSharp.Portable2D.Sprite.Asset", "SpriteAsset")]
    [InlineData("static class Data { static MusicAsset Tune = «Music.Asset(\"theme.vgm\")»; } void Main() { Music.Play(Data.Tune); }", "Music.Asset", "MusicAsset")]
    [InlineData("static class Data { static SceneAsset Level = «Scene.Load(\"level.tmj\")»; } void Main() { }", "Scene.Load", "SceneAsset")]
    [InlineData("MusicAsset Theme = Music.Asset(\"theme.vgm\"); void Main() { MusicAsset song = Theme; song = «Music.Asset(\"new.vgm\")»; }", "Music.Asset", "MusicAsset")]
    [InlineData("MusicAsset Theme = Music.Asset(\"theme.vgm\"); void Main() { Music.Play(true ? Theme : «Music.Asset(\"new.vgm\")»); }", "Music.Asset", "MusicAsset")]
    public void A_misplaced_resource_factory_points_to_the_call_and_suggests_a_declaration(string body, string factory, string type)
    {
        var file = Path.Combine(workspace.FullName, "game.rcs");
        var marked = $"import RetroSharp.Portable2D;\n{body}\n";
        File.WriteAllText(file, marked.Replace("«", "").Replace("»", ""));
        var plugins = SdkRegistryResolver.ResolvePlugins([], includeHostPortable2D: true);

        foreach (var target in new[] { "gb", "nes", "sms", "gg" })
        {
            var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(file, null, null, null, target, [], [])));
            var result = TargetBuildExecutor.Execute(input, plugins, TextWriter.Null);

            var error = Assert.Single(result.Diagnostics);
            Assert.Equal(DiagnosticCodes.ResourceSymbolUse, error.Code);
            Assert.Equal(file, error.Location.Document!.Path);
            Assert.Equal(marked.IndexOf('«'), error.Location.Start);
            Assert.Equal(marked.IndexOf('»') - marked.IndexOf('«') - 1, error.Location.Length);
            Assert.Equal($"'{factory}' must initialize a resource declaration. Write '{type} Name = {factory}(...);' at top level and use 'Name' to refer to it.", error.Message);
        }
    }

    [Theory]
    [InlineData("void Run(Package obj) { obj.Read(); }", "void", "{}")]
    [InlineData("void Run(I obj) { obj.Read(); }", "void", "{}")]
    [InlineData("void Run<T>(T obj) where T : I { obj.Read(); }", "void", "{}")]
    [InlineData("void Run(I obj) { let x = obj.Read(); }", "i16", "=> 5;")]
    [InlineData("void Run<T>(T obj) where T : I { let x = obj.Read(); }", "i16", "=> 5;")]
    [InlineData("union Data(Package) : I; void Run(Package p) { Data obj = p; obj.Read(); }", "void", "{}")]
    public void A_factory_chosen_for_a_receiver_call_suggests_the_top_level_factory(string body, string type, string implementation)
    {
        var file = Path.Combine(workspace.FullName, "game.rcs");
        var source = $$"""
            import RetroSharp.Portable2D;
            interface I { {{type}} Read(); }
            struct Package : I { u8 dummy; [resource("music_asset")] {{type}} Read() {{implementation}} }
            {{body}}
            void Main() { Package obj; Run(obj); }
            """;
        File.WriteAllText(file, source);
        var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(file, null, null, null, "gb", [], [])));

        var error = Assert.Single(Compile(input).Diagnostics);

        Assert.Equal(DiagnosticCodes.ResourceSymbolUse, error.Code);
        Assert.Equal(file, error.Location.Document!.Path);
        Assert.Equal("obj.Read()", source.Substring(error.Location.Start, error.Location.Length));
        Assert.Equal("'obj.Read' must initialize a resource declaration. Write 'MusicAsset Name = Music.Asset(...);' at top level and use 'Name' to refer to it.", error.Message);
    }

    [Theory]
    [InlineData("[resource(\"music_asset\")] void Load(string s) {} void Load<T>(T i) where T : I {}", "Load(i);")]
    [InlineData("[target(\"gb\")] void Load(Item i) {} [resource(\"music_asset\")] void Load<T>(T i) where T : I {}", "Load(i);")]
    [InlineData("[resource(\"music_asset\")] void Load<T>(T i) where T : I {} void Load(Item i) {} void Run<T>(T item) where T : I { Load(item); }", "Run(i);")]
    public void An_ordinary_call_can_share_a_name_with_a_factory(string functions, string call)
    {
        var file = Path.Combine(workspace.FullName, "game.rcs");
        File.WriteAllText(file, $$"""
            import RetroSharp.Portable2D;
            interface I {}
            struct Item : I { u8 dummy; }
            {{functions}}
            void Main() { Item i; {{call}} }
            """);
        var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(file, null, null, null, "gb", [], [])));

        Prepare(input, SdkRegistryResolver.ResolvePlugins([], includeHostPortable2D: true));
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
