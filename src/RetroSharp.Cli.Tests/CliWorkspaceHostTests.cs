namespace RetroSharp.Cli.Tests;

using System.IO.Compression;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RetroSharp.Core;
using RetroSharp.LanguageServer;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugin.TestFixture;
using Xunit;

/// <summary>
/// How the language server sees a source file: which files compile with it, and the compiler's verdict
/// from a child <c>retrosharp check</c> process.
/// </summary>
public sealed class CliWorkspaceHostTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-host-tests-");
    private readonly CliWorkspaceHost host = new("dotnet", [Path.Combine(AppContext.BaseDirectory, "RetroSharp.Cli.dll")]);

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public void A_file_listed_by_a_project_compiles_with_the_project_sources_in_order_and_sees_the_bundled_sdk()
    {
        var player = Write("src/player.rcs", "struct Player { u8 x; }");
        var main = Write("src/main.rcs", "void Main() { }");
        var project = Write("game.retrosharp.json", """{ "target": "gb", "sources": ["src/player.rcs", "src/main.rcs"] }""");

        var layout = host.ResolveLayout(main);

        Assert.Equal((project, WorkspaceLayoutKind.Project), (layout.Key, layout.Kind));
        Assert.Equal([player, main], layout.SourcePaths);
        Assert.Contains(layout.LibrarySourcePaths, path => path.EndsWith(Path.Combine("RetroSharp.Portable2D", "src", "runtime.rcs"), StringComparison.Ordinal));
        Assert.DoesNotContain(layout.Namespaces.Keys, path => path == player || path == main);
    }

    [Fact]
    public void A_physical_project_gives_each_source_the_namespace_of_its_folder_and_opens_the_sdk_root()
    {
        var board = Write("src/level-art/board.rcs", "struct Board { }");
        var main = Write("src/main.rcs", "void Main() { }");
        Write("game.retrosharp.json", """{ "target": "gb", "namespaceMode": "physical", "rootNamespace": "Game", "sources": ["src/level-art/board.rcs", "src/main.rcs"] }""");

        var layout = host.ResolveLayout(main);

        Assert.Equal(["Game", "LevelArt"], layout.Namespaces[board]);
        Assert.Equal(["Game"], layout.Namespaces[main]);
        Assert.Equal(["RetroSharp.Portable2D"], layout.NamespaceRoots);
    }

    [Fact]
    public async Task The_language_server_finds_names_through_the_namespaces_of_a_physical_project()
    {
        var levelBoard = Write("src/level/board.rcs", "struct Board { u8 rows; }");
        var menuBoard = Write("src/menu/board.rcs", "struct Board { u8 items; }");
        var main = Write("src/main.rcs", "using Game.Menu;\nvoid Main() { }\nvoid Show(Board menu, Level.Board level, Random random) { }\n");
        Write("game.retrosharp.json", """{ "target": "gb", "namespaceMode": "physical", "rootNamespace": "Game", "sources": ["src/level/board.rcs", "src/menu/board.rcs", "src/main.rcs"] }""");
        await using var server = await LanguageServerSession.StartAsync(host);
        await server.OpenAsync(main);

        async Task<(string Path, int Line)> DefinitionAsync(int character)
        {
            var definition = Assert.Single((await server.RequestAsync("textDocument/definition", main, new JsonObject { ["line"] = 2, ["character"] = character }))!.AsArray());
            return (new Uri(definition!["uri"]!.GetValue<string>()).LocalPath, definition["range"]!["start"]!["line"]!.GetValue<int>());
        }

        Assert.Equal((menuBoard, 0), await DefinitionAsync(10));
        Assert.Equal((levelBoard, 0), await DefinitionAsync(28));
        var random = await DefinitionAsync(41);
        Assert.True(IsBundledPortable2D(random.Path), random.Path);
        Assert.EndsWith("random.rcs", random.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_of_a_project_whose_manifest_is_not_json_stands_alone()
    {
        var main = Write("main.rcs", "void Main() { }");
        Write("game.retrosharp.json", """{ "target": "gb", "sources": ["main.rcs"] """);

        Assert.Equal(WorkspaceLayoutKind.StandaloneSource, host.ResolveLayout(main).Kind);
    }

    [Fact]
    public void A_file_beside_a_project_manifest_that_cannot_be_read_stands_alone()
    {
        var main = Write("main.rcs", "void Main() { }");
        File.CreateSymbolicLink(Path.Combine(workspace.FullName, "game.retrosharp.json"), Path.Combine(workspace.FullName, "missing.json"));

        Assert.Equal(WorkspaceLayoutKind.StandaloneSource, host.ResolveLayout(main).Kind);
    }

    [Theory]
    [InlineData("""{ "target": "gb", "namespaceMode": "nested", "sources": ["src/main.rcs"] }""")]
    [InlineData("""{ "target": "gb", "namespaceMode": "physical", "rootNamespace": ".", "sources": ["src/main.rcs"] }""")]
    public void A_project_whose_namespaces_cannot_be_read_gives_its_files_none(string manifest)
    {
        var main = Write("src/main.rcs", "void Main() { }");
        Write("game.retrosharp.json", manifest);

        var layout = host.ResolveLayout(main);

        Assert.Equal(WorkspaceLayoutKind.Project, layout.Kind);
        Assert.DoesNotContain(main, layout.Namespaces.Keys);
    }

    // An SDK product the project names that cannot be composed leaves the project with its libraryPaths and the bundled SDK,
    // as its check reports the product.
    [Theory]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "packageDependencies": { "Acme.Local": "1.0.0" }, "localOverrides": { "Acme.Local": "local" } }""",
        """{ "schemaVersion": 1, "packageId": "Acme.Local", "version": "1.0.0", "libraryManifest": "retrosharp/retrosharp-library.json" }""", Library)]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "packageDependencies": { "Acme.Local": "1.0.0" }, "localOverrides": { "Acme.Local": "local" } }""",
        """{ "schemaVersion": "1", "packageId": "Acme.Local", "version": "1.0.0", "kind": "source-library", "libraryManifest": "retrosharp/retrosharp-library.json" }""", Library)]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "sdkDependencies": { "Acme.Local": "1.0.0" }, "localOverrides": { "Acme.Local": "local" } }""",
        """{ "schemaVersion": 1, "packageId": "Acme.Local", "version": "1.0.0", "kind": "sdk-plugin", "libraryManifest": "retrosharp/retrosharp-library.json" }""", Library)]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "packageDependencies": { "Acme.Local": "1.0.0" }, "localOverrides": { "Acme.Local": "lo\u0000cal" } }""",
        null, Library)]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "libraryPaths": ["missing"] }""",
        null, Library)]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "libraryPaths": ["local/retrosharp"] }""",
        null, """{ "import": "Acme.Local", "sources": [] }""")]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "libraryPaths": ["local/retrosharp"] }""",
        null, """{ "import": "Acme.Local", "sources": ["src/a.rcs"], "namespaceMode": "nested" }""")]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "libraryPaths": ["local/retrosharp"] }""",
        null, """{ "import": "Acme.Local", "sources": [null] }""")]
    public void A_project_whose_sdk_product_cannot_be_read_is_still_laid_out_as_a_project(string project, string? package, string library)
    {
        var main = Write("main.rcs", "void Main() { }");
        var manifest = Write("game.retrosharp.json", project);
        WriteProduct(package, library);

        var layout = host.ResolveLayout(main);

        Assert.Equal((manifest, WorkspaceLayoutKind.Project), (layout.Key, layout.Kind));
        Assert.Contains(layout.LibrarySourcePaths, IsBundledPortable2D);
    }

    // A library the build will reject for a reason other than its import does not keep the project's other products out
    // of its layout: only that library is left out.
    [Theory]
    [InlineData("""{ "import": "Acme.Broken", "sources": [] }""")]
    [InlineData("""{ "import": "Acme.Broken", "sources": "src/b.rcs" }""")]
    public void A_broken_library_beside_a_local_override_leaves_the_override_in_the_layout(string broken)
    {
        var main = Write("main.rcs", "void Main() { }");
        Write("game.retrosharp.json", """
            { "target": "gb", "sources": ["main.rcs"], "libraryPaths": ["broken"],
              "packageDependencies": { "Acme.Local": "1.0.0" }, "localOverrides": { "Acme.Local": "local" } }
            """);
        var overridden = WriteProduct(
            """{ "schemaVersion": 1, "packageId": "Acme.Local", "version": "1.0.0", "kind": "source-library", "libraryManifest": "retrosharp/retrosharp-library.json" }""",
            Library);
        Write("broken/retrosharp-library.json", broken);

        Assert.Contains(overridden, host.ResolveLayout(main).LibrarySourcePaths);
    }

    // A file of a library whose manifest, or whose product's metadata, cannot be read is laid out as the build reads it:
    // alone when the manifest is broken, and without the product's plugin when only the metadata is.
    [Theory]
    [InlineData("""{ "schemaVersion": 1, "packageId": "Acme.Local", "version": "1.0.0", "kind": "sdk-plugin", "libraryManifest": "retrosharp/retrosharp-library.json" }""",
        Library, WorkspaceLayoutKind.Library)]
    [InlineData(null, """{ "import": "Acme.Local", "sources": ["/a.rcs"] }""", WorkspaceLayoutKind.StandaloneSource)]
    [InlineData(null, """{ "import": "Acme.Local", "sources": ["src/a.rcs", null] }""", WorkspaceLayoutKind.StandaloneSource)]
    [InlineData(null, """{ "import": "Acme.Local", "sources": ["src/a.rcs"], """, WorkspaceLayoutKind.StandaloneSource)]
    public void A_file_of_a_library_that_cannot_be_read_is_laid_out_as_the_build_reads_it(string? package, string library, WorkspaceLayoutKind kind)
    {
        var source = WriteProduct(package, library);

        Assert.Equal(kind, host.ResolveLayout(source).Kind);
    }

    [Fact]
    public void A_file_of_a_project_with_a_source_path_no_file_can_have_stands_alone()
    {
        var main = Write("main.rcs", "void Main() { }");
        Write("game.retrosharp.json", """{ "target": "gb", "sources": ["main.rcs", "ma\u0000in.rcs"] }""");

        Assert.Equal(WorkspaceLayoutKind.StandaloneSource, host.ResolveLayout(main).Kind);
    }

    [Fact]
    public async Task A_project_whose_manifest_breaks_after_its_layout_is_checked_and_reports_the_manifest()
    {
        var main = Write("main.rcs", "void Main() { }");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes"], "sources": ["main.rcs"] }""");
        var layout = host.ResolveLayout(main);
        File.WriteAllText(project, """{ "targets": ["gb", "nes"], "sources": ["main.rcs"] """);

        var report = await host.CheckAsync(layout, ["gb"], CancellationToken.None);

        Assert.Equal((DiagnosticCodes.ProjectManifestInvalid, project), (Assert.Single(report.Diagnostics).Code, report.Diagnostics[0].Path));
    }

    [Fact]
    public async Task A_project_whose_manifest_is_deleted_after_its_layout_is_checked_and_reports_it_missing()
    {
        var main = Write("main.rcs", "void Main() { }");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes"], "sources": ["main.rcs"] }""");
        var layout = host.ResolveLayout(main);
        File.Delete(project);

        var report = await host.CheckAsync(layout, ["gb"], CancellationToken.None);

        Assert.Contains(project, report.Error);
    }

    [Fact]
    public void A_host_whose_executable_cannot_start_lays_a_file_out_without_plugin_sources()
    {
        var scratch = Write("scratch.rcs", "void Main() { }");

        var layout = new CliWorkspaceHost(Path.Combine(workspace.FullName, "missing-retrosharp"), []).ResolveLayout(scratch);

        Assert.Contains(layout.LibrarySourcePaths, IsBundledPortable2D);
        Assert.DoesNotContain(layout.LibrarySourcePaths, path => path.StartsWith(CliWorkspaceHost.PluginSourcesDirectory, StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_no_project_lists_stands_alone()
    {
        Write("game.retrosharp.json", """{ "target": "gb", "sources": ["main.rcs"] }""");
        var scratch = Write("scratch.rcs", "void Main() { }");

        var layout = host.ResolveLayout(scratch);

        Assert.Equal((scratch, WorkspaceLayoutKind.StandaloneSource), (layout.Key, layout.Kind));
        Assert.Equal([scratch], layout.SourcePaths);
    }

    [Fact]
    public async Task A_standalone_file_is_checked_for_each_default_target_in_a_child_process()
    {
        var main = Write("main.rcs", "void Main()\n{\n    u8 x = foo;\n}\n");

        var report = await host.CheckAsync(host.ResolveLayout(main), ["gb", "nes"], CancellationToken.None);

        Assert.Null(report.Error);
        Assert.Equal(
            [("gb", "RS3106", new TextRange(new TextPosition(2, 11), new TextPosition(2, 14))), ("nes", "RS3106", new TextRange(new TextPosition(2, 11), new TextPosition(2, 14)))],
            report.Targets.Select(target => (target.Target, Assert.Single(target.Diagnostics).Code, Assert.Single(target.Diagnostics).Range)));
    }

    [Fact]
    public async Task A_diagnostic_every_child_process_reports_before_its_targets_is_reported_once_with_its_place()
    {
        Write("one.rcs", "void Main() { }\n");
        var two = Write("two.rcs", "\nenum Foo { A ; }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes"], "sources": ["one.rcs", "two.rcs"] }""");

        var report = await host.CheckAsync(host.ResolveLayout(two), ["gb"], CancellationToken.None);

        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(("RS1001", two, 1), (diagnostic.Code, diagnostic.Path, diagnostic.Range!.Value.Start.Line));
        Assert.Empty(report.Targets);
    }

    [Fact]
    public void A_project_sees_the_sources_of_a_package_from_nuget_once_it_is_restored()
    {
        WritePackage("Acme.Timing", "timing.rcs", "struct Timing { }");
        var main = Write("main.rcs", "void Main() { }");
        var project = Write("game.retrosharp.json", """
            { "target": "gb", "sources": ["main.rcs"], "packageSources": ["feed"], "packageDependencies": { "Acme.Timing": "1.0.0" } }
            """);

        var beforeRestore = host.ResolveLayout(main);
        Restore(project);
        var afterRestore = host.ResolveLayout(main);

        Assert.DoesNotContain(beforeRestore.LibrarySourcePaths, path => path.EndsWith("timing.rcs", StringComparison.Ordinal));
        Assert.Contains(afterRestore.LibrarySourcePaths, path =>
            path.StartsWith(Path.Combine(workspace.FullName, ".retrosharp", "packages"), StringComparison.Ordinal) &&
            path.EndsWith("timing.rcs", StringComparison.Ordinal));
        Assert.Contains(afterRestore.LibrarySourcePaths, IsBundledPortable2D);
    }

    // A checkout of Portable2D itself, as RetroSharp's own: its files are the library, not a second copy of the bundled one,
    // and the bundled plugin's source package is a file of it.
    [Fact]
    public void A_library_file_sees_the_bundled_sdk_unless_it_is_the_bundled_library_itself()
    {
        var own = Write("portable2d/src/runtime.rcs", "struct Video { }");
        Write("portable2d/retrosharp-library.json", """{ "importPath": "RetroSharp.Portable2D", "sources": ["src/runtime.rcs"] }""");
        var other = Write("kinematics/src/motion.rcs", "struct Motion { }");
        Write("kinematics/retrosharp-library.json", """{ "import": "Acme.Kinematics", "sources": ["src/motion.rcs"] }""");

        var ownLayout = host.ResolveLayout(own);
        var otherLayout = host.ResolveLayout(other);

        Assert.Equal(WorkspaceLayoutKind.Library, ownLayout.Kind);
        Assert.Equal([own], ownLayout.SourcePaths);
        var package = Assert.Single(ownLayout.LibrarySourcePaths);
        Assert.Equal("RetroSharp.Portable2D.rcs", Path.GetFileName(package));
        var packageLayout = host.ResolveLayout(package);
        Assert.Equal([package], packageLayout.SourcePaths);
        Assert.Equal([own], packageLayout.LibrarySourcePaths);
        Assert.Contains(otherLayout.LibrarySourcePaths, IsBundledPortable2D);
    }

    [Fact]
    public void A_project_that_pins_portable2d_sees_its_pinned_sources_instead_of_the_bundled_ones()
    {
        WritePackage("RetroSharp.Portable2D", "pinned.rcs", "struct Pinned { }", sdk: true);
        var main = Write("main.rcs", "void Main() { }");
        var project = Write("game.retrosharp.json", """
            { "target": "gb", "sources": ["main.rcs"], "packageSources": ["feed"], "sdkDependencies": { "RetroSharp.Portable2D": "1.0.0" } }
            """);
        Restore(project);

        var layout = host.ResolveLayout(main);

        Assert.Contains(layout.LibrarySourcePaths, path => path.EndsWith("pinned.rcs", StringComparison.Ordinal));
        Assert.DoesNotContain(layout.LibrarySourcePaths, IsBundledPortable2D);
    }

    [Fact]
    public async Task The_language_server_navigates_from_project_code_into_a_restored_package()
    {
        var timing = "static class Timing\n{\n    static inline u8 Ticks() => 1;\n}\n";
        WritePackage("Acme.Timing", "timing.rcs", timing);
        var main = Write("main.rcs", "void Main()\n{\n    u8 t = Timing.Ticks();\n}\n");
        Restore(Write("game.retrosharp.json", """
            { "target": "gb", "sources": ["main.rcs"], "packageSources": ["feed"], "packageDependencies": { "Acme.Timing": "1.0.0" } }
            """));
        await using var server = await LanguageServerSession.StartAsync(host);
        await server.OpenAsync(main);
        var ticks = new JsonObject { ["line"] = 2, ["character"] = 20 };

        var definition = Assert.Single((await server.RequestAsync("textDocument/definition", main, ticks))!.AsArray());
        var references = (await server.RequestAsync("textDocument/references", main, ticks))!.AsArray();

        var declaration = new Uri(definition!["uri"]!.GetValue<string>()).LocalPath;
        Assert.StartsWith(Path.Combine(workspace.FullName, ".retrosharp", "packages"), declaration, StringComparison.Ordinal);
        Assert.EndsWith("timing.rcs", declaration, StringComparison.Ordinal);
        Assert.Equal(2, definition["range"]!["start"]!["line"]!.GetValue<int>());
        Assert.Equal(
            [(declaration, 2), (main, 2)],
            references.Select(reference => (new Uri(reference!["uri"]!.GetValue<string>()).LocalPath, reference["range"]!["start"]!["line"]!.GetValue<int>()))
                .Order());
    }

    // Sprite is declared in the source package of the bundled Portable2D plugin, not in a library file, and Asset is a member
    // Music and Sfx declare too. The package, opened from there, is a file of the project's Portable2D: only parsed, and
    // its names go to the library's other files.
    [Fact]
    public async Task The_language_server_navigates_to_a_class_of_the_bundled_plugins_source_package()
    {
        var main = Write("main.rcs", "import RetroSharp.Portable2D;\nSpriteAsset Hero = Sprite.Asset(\"hero.png\", 16, 16);\nvoid Main() { Sprite.Draw(Hero, 0, 0, 0); }\n");
        Write("game.retrosharp.json", """{ "target": "gb", "sources": ["main.rcs"] }""");
        await using var server = await LanguageServerSession.StartAsync(host);
        await server.OpenAsync(main);

        async Task<(string Path, string Text)> DeclarationAsync(string path, int line, int character)
        {
            var definition = Assert.Single((await server.RequestAsync("textDocument/definition", path, new JsonObject { ["line"] = line, ["character"] = character }))!.AsArray());
            var range = definition!["range"]!;
            var declaration = new Uri(definition["uri"]!.GetValue<string>()).LocalPath;
            var text = File.ReadAllLines(declaration)[range["start"]!["line"]!.GetValue<int>()];
            return (declaration, text[range["start"]!["character"]!.GetValue<int>()..range["end"]!["character"]!.GetValue<int>()] + " in " + text.Trim());
        }

        var (sprite, spriteText) = await DeclarationAsync(main, 1, 20);
        Assert.Equal("Sprite in static class Sprite", spriteText);
        Assert.StartsWith("Asset in static [resource(\"RetroSharp.Portable2D.SpriteAsset\")] void Asset(", (await DeclarationAsync(main, 1, 28)).Text);
        Assert.StartsWith("Draw in static void Draw(i16 spriteId", (await DeclarationAsync(main, 2, 22)).Text);
        var symbols = (await server.RequestAsync("workspace/symbol", new JsonObject { ["query"] = "Sprite" }))!.AsArray();
        Assert.Contains(symbols, symbol => symbol!["name"]!.GetValue<string>() == "Sprite" && symbol["kind"]!.GetValue<int>() == 5
            && new Uri(symbol["location"]!["uri"]!.GetValue<string>()).LocalPath == sprite);
        Assert.Equal(["RetroSharp", "Portable2D"], host.ResolveLayout(main).Namespaces[sprite]);

        await server.OpenAsync(sprite);
        var package = File.ReadAllLines(sprite);
        var line = Array.FindIndex(package, text => text.Contains("__rs_sprite_shows(Effect effect)", StringComparison.Ordinal));
        var (effect, effectText) = await DeclarationAsync(sprite, line, package[line].IndexOf("Effect effect", StringComparison.Ordinal) + 1);
        Assert.True(IsBundledPortable2D(effect), effect);
        Assert.StartsWith("Effect in enum Effect", effectText);
        var packageLayout = host.ResolveLayout(sprite);
        Assert.Equal(WorkspaceLayoutKind.Library, packageLayout.Kind);
        Assert.Equal([sprite], packageLayout.SourcePaths);
    }

    // A local override of an SDK product brings a plugin of its own, which the build loads and so does a file of its
    // library: its package, opened, is a file of that library, in the library's root namespace.
    [Fact]
    public async Task A_package_of_a_plugin_other_than_the_bundled_one_opens_as_a_file_of_its_library_in_its_root_namespace()
    {
        var product = Path.GetDirectoryName(SdkPluginPackageFixture.Stage(workspace.FullName, typeof(TestSdkPluginEntryPoint).Assembly.Location,
            TestSdkPluginEntryPoint.PluginId, "1.0.0-test", typeof(TestSdkPluginEntryPoint).FullName!))!;
        var library = Path.Combine(product, "retrosharp", "src", "ping.rcs");
        Directory.CreateDirectory(Path.GetDirectoryName(library)!);
        File.WriteAllText(library, "struct Pong { }");
        File.WriteAllText(Path.Combine(product, "retrosharp", "retrosharp-library.json"),
            """{ "import": "RetroSharp.TestPlugin", "namespaceMode": "physical", "sources": ["src/ping.rcs"] }""");
        var main = Write("main.rcs", "import RetroSharp.TestPlugin;\nvoid Main() { TestPlugin.Ping(); }\n");
        Write("game.retrosharp.json", $$"""
            { "target": "gb", "sources": ["main.rcs"], "sdkDependencies": { "RetroSharp.TestPlugin": "1.0.0-test" },
              "localOverrides": { "RetroSharp.TestPlugin": "{{Path.GetRelativePath(workspace.FullName, product)}}" } }
            """);
        await using var server = await LanguageServerSession.StartAsync(host);
        await server.OpenAsync(main);

        var definition = Assert.Single((await server.RequestAsync("textDocument/definition", main, new JsonObject { ["line"] = 1, ["character"] = 16 }))!.AsArray());
        var package = new Uri(definition!["uri"]!.GetValue<string>()).LocalPath;
        var packageLayout = host.ResolveLayout(package);

        Assert.Equal("RetroSharp.TestPlugin.rcs", Path.GetFileName(package));
        Assert.Equal(WorkspaceLayoutKind.Library, packageLayout.Kind);
        Assert.Equal(["RetroSharp", "TestPlugin"], packageLayout.Namespaces[package]);
        Assert.Equal([package], packageLayout.SourcePaths);
        Assert.Contains(library, packageLayout.LibrarySourcePaths);
        Assert.Equal(["RetroSharp", "TestPlugin"], host.ResolveLayout(library).Namespaces[package]);
    }

    private static bool IsBundledPortable2D(string path) =>
        path.StartsWith(Path.Combine(AppContext.BaseDirectory, "sdk", "RetroSharp.Portable2D"), StringComparison.Ordinal);

    private static void Restore(string project)
    {
        var output = new StringWriter();
        var exitCode = CliRunner.Run(["deps", "restore", project], output, output);
        Assert.True(exitCode == 0, output.ToString());
    }

    /// <summary>
    /// A package in the workspace's <c>feed</c> folder. An SDK package carries a managed assembly as its plugin, which
    /// restore validates but the language server never loads.
    /// </summary>
    private void WritePackage(string id, string sourceName, string source, bool sdk = false)
    {
        var feed = Directory.CreateDirectory(Path.Combine(workspace.FullName, "feed"));
        using var archive = ZipFile.Open(Path.Combine(feed.FullName, $"{id}.1.0.0.nupkg"), ZipArchiveMode.Create);
        WriteEntry(archive, $"{id}.nuspec",
            $"<package><metadata><id>{id}</id><version>1.0.0</version><authors>test</authors><description>test</description></metadata></package>");
        var plugin = Path.GetFileName(typeof(ISdkPluginEntryPoint).Assembly.Location);
        WriteEntry(archive, "retrosharp-package.json", JsonSerializer.Serialize(sdk
            ? new
            {
                schemaVersion = 1, packageId = id, version = "1.0.0", kind = "sdk-plugin",
                libraryManifest = "retrosharp/retrosharp-library.json",
                plugin = (object)new
                {
                    assembly = "plugin/net10.0/" + plugin,
                    requiredContractVersion = SdkPluginPackage.HostContractVersion,
                    requiredCompilerAbi = SdkPluginDescriptor.StaticCompilerAbi,
                    targetFramework = "net10.0", entryPoint = "Entry",
                    dependencies = Array.Empty<string>(),
                },
            }
            : new
            {
                schemaVersion = 1, packageId = id, version = "1.0.0", kind = "source-library",
                libraryManifest = "retrosharp/retrosharp-library.json",
                plugin = (object)null!,
            }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
        WriteEntry(archive, "retrosharp/retrosharp-library.json", JsonSerializer.Serialize(new
        {
            import = id, sources = new[] { "src/" + sourceName }, targets = new[] { "gb", "nes" },
        }));
        WriteEntry(archive, "retrosharp/src/" + sourceName, source);
        if (sdk)
        {
            archive.CreateEntryFromFile(typeof(ISdkPluginEntryPoint).Assembly.Location, "plugin/net10.0/" + plugin);
        }
    }

    private static void WriteEntry(ZipArchive archive, string name, string contents)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(contents);
    }

    /// <summary>A language server on in-process pipes, spoken to with LSP's Content-Length framing.</summary>
    private sealed class LanguageServerSession : IAsyncDisposable
    {
        private readonly AnonymousPipeServerStream toServer = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream fromServer = new(PipeDirection.In);
        private readonly Task<int> server;
        private int nextId;

        private LanguageServerSession(IWorkspaceHost host)
        {
            var input = new AnonymousPipeClientStream(PipeDirection.In, toServer.ClientSafePipeHandle);
            var output = new AnonymousPipeClientStream(PipeDirection.Out, fromServer.ClientSafePipeHandle);
            // The server's output closes when it stops, so a read waiting for an answer ends instead of hanging. No check
            // of an opened file runs on its own: its delay never ends, and the server cancels it when it stops.
            server = Task.Run(async () =>
            {
                await using (output)
                {
                    return await new RetroSharpLanguageServer(input, output, host, Timeout.InfiniteTimeSpan).RunAsync();
                }
            });
        }

        public static async Task<LanguageServerSession> StartAsync(IWorkspaceHost host)
        {
            var session = new LanguageServerSession(host);
            await session.SendAsync("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
            return session;
        }

        public Task OpenAsync(string path) => WriteAsync(new JsonObject
        {
            ["method"] = "textDocument/didOpen",
            ["params"] = new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = new Uri(path).AbsoluteUri, ["languageId"] = "retrosharp", ["version"] = 1, ["text"] = File.ReadAllText(path),
                },
            },
        });

        public Task<JsonNode?> RequestAsync(string method, JsonObject parameters) => SendAsync(method, parameters);

        public Task<JsonNode?> RequestAsync(string method, string path, JsonObject position) => SendAsync(method, new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = new Uri(path).AbsoluteUri },
            ["position"] = position.DeepClone(),
            ["context"] = new JsonObject { ["includeDeclaration"] = true },
        });

        public async ValueTask DisposeAsync()
        {
            await SendAsync("shutdown", null);
            await WriteAsync(new JsonObject { ["method"] = "exit" });
            Assert.Equal(0, await server);
            toServer.Dispose();
            fromServer.Dispose();
        }

        private async Task<JsonNode?> SendAsync(string method, JsonObject? parameters)
        {
            var id = ++nextId;
            await WriteAsync(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters });
            while (true)
            {
                var message = await ReadAsync();
                if (message["id"]?.GetValue<int>() == id)
                {
                    return message["result"];
                }
            }
        }

        private async Task WriteAsync(JsonObject message)
        {
            var body = Encoding.UTF8.GetBytes(message.ToJsonString());
            await toServer.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
            await toServer.WriteAsync(body);
            await toServer.FlushAsync();
        }

        private async Task<JsonObject> ReadAsync()
        {
            var header = new StringBuilder();
            var buffer = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await fromServer.ReadExactlyAsync(buffer);
                header.Append((char)buffer[0]);
            }

            var length = int.Parse(header.ToString().Split("Content-Length:")[1].Split("\r\n")[0].Trim());
            var body = new byte[length];
            await fromServer.ReadExactlyAsync(body);
            return JsonNode.Parse(body)!.AsObject();
        }
    }

    private const string Library = """{ "import": "Acme.Local", "sources": ["src/a.rcs"] }""";

    /// <summary>An SDK product in <c>local</c>: its metadata, when given, and its library of one source, which it returns.</summary>
    private string WriteProduct(string? package, string library)
    {
        if (package is not null)
        {
            Write("local/retrosharp-package.json", package);
        }

        Write("local/retrosharp/retrosharp-library.json", library);
        return Write("local/retrosharp/src/a.rcs", "u8 A() { return 1; }");
    }

    private string Write(string relativePath, string text)
    {
        var path = Path.Combine(workspace.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
}
