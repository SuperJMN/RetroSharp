namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.MasterSystem;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// Extension points and generated documents (#2624): a function of SDK library source marked <c>[extension]</c> has a
/// default body, which a document an analyzer adds, as Roslyn's generators add source, or a policy's late
/// implementation replaces; the program compiles the implementation, and an error in a document is reported in it.
/// </summary>
public sealed class SdkPluginGeneratorTests : IDisposable
{
    private const string ImportPath = "Tests.Gen";

    private const string Package = """
        static class GenStore
        {
            static u8 value;
        }

        [extension] u8 Speed() { return 1; }

        u8 Faster() { return 3; }

        [extension] void Note() { }

        inline void Store() { GenStore.value = Speed(); Note(); }

        [extension] u8 Twice(u8 x = 1) { return x; }

        interface IKind { pure u8 Kind(); }

        interface IOther { pure u8 Other(); }

        [extension] u8 Pick<T>(T item) where T : IKind { return 1; }

        [extension] inline void Stamp<P>(ref P item, u8 tag) { GenStore.value = 1; }

        inline void StoreStamp<P>(ref P item) { Stamp(ref item, 0); }

        [extension] inline void Kinded<T>(ref T item) where T : IKind { }

        [extension] inline void Pair<A, B>(ref A a, ref B b) { }

        [extension] inline void Only<P>(u8 x) { }
        """;

    private const string Main = """
        import Tests.Gen;
        void Main() { Store(); }
        """;

    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-generator-");

    public void Dispose() => workspace.Delete(recursive: true);

    public static TheoryData<bool> LibraryModes => new() { false, true };

    // The program stores what the point returns: the document's implementation where an analyzer adds one, in a plain
    // library or in a physical one, whose names the composition coins; otherwise the default.
    [Theory]
    [MemberData(nameof(LibraryModes))]
    public void A_generated_document_implements_an_extension_point_in_place_of_its_default(bool physical)
    {
        Assert.Equal([2], Stored(Prepare(Generator(("speed", "u8 Speed() { return 2; }")), physical: physical)));
        Assert.Equal([1], Stored(Prepare(Generator(), physical: physical)));
    }

    // A point with a parameter: the document's body reads it, and a call that omits it passes the point's default.
    [Theory]
    [MemberData(nameof(LibraryModes))]
    public void A_generated_document_implements_an_extension_point_with_parameters(bool physical)
    {
        var plugin = Generator([("twice", "u8 Twice(u8 x) { return x + 3; }")], Package + "\ninline void StoreTwice() { GenStore.value = Twice(); }");

        Assert.Equal([1, 4], Stored(Prepare(plugin, main: "import Tests.Gen;\nvoid Main() { Store(); StoreTwice(); }", physical: physical)));
    }

    // A document's function of a generic point's name with concrete types in place of the point's type parameters
    // specializes the point for them, as C++'s explicit specialization: a call that specializes the point for a type it
    // names runs its body, any other the point's default (#2966). The document names the author's types by 'global::'.
    [Theory]
    [InlineData("Hero", false, 5)]
    [InlineData("Foe", false, 6)]
    [InlineData("Other", false, 1)]
    [InlineData("Hero", true, 5)]
    [InlineData("Foe", true, 6)]
    [InlineData("Other", true, 1)]
    public void A_generated_document_specializes_a_generic_point_for_given_type_arguments(string type, bool physical, int stored)
    {
        var plugin = Generator(
            ("hero", "inline void Stamp(ref global::Hero item, u8 tag) { GenStore.value = 5; }"),
            ("foe", "inline void Stamp(ref global::Foe item, u8 tag) { GenStore.value = 6; }"));
        var main = $"import Tests.Gen;\nstruct Hero {{ u8 x; }}\nstruct Foe {{ u8 y; }}\nstruct Other {{ u8 z; }}\nvoid Main() {{ {type} item; StoreStamp(ref item); }}";

        // Store, which the package declares, stores the default of Speed first.
        Assert.Equal([1, stored], Stored(Prepare(plugin, main: main, physical: physical)));
    }

    // A specialization the point cannot have is an error at the document's function: a shape that is not the point's,
    // types that are not the point's for one vector, a vector two documents specialize, or one that breaks a constraint.
    [Theory]
    [InlineData(new[] { "inline void Pair<A>(ref A a, ref global::Hero b) { }" }, "<generated Tests.Gen.Speed/doc0>", DiagnosticCodes.PluginSourceError, "not its signature")]
    [InlineData(new[] { "inline void Stamp(ref global::Hero item) { }" }, "<generated Tests.Gen.Speed/doc0>", DiagnosticCodes.PluginSourceError, "not its signature")]
    [InlineData(new[] { "inline void Stamp(ref global::Hero item, u16 tag) { }" }, "<generated Tests.Gen.Speed/doc0>", DiagnosticCodes.GenericDeclaration, "'Stamp'")]
    [InlineData(new[] { "inline void Stamp(ref global::Hero item, u8 tag) { }", "inline void Stamp(ref global::Hero item, u8 tag) { }" }, "<generated Tests.Gen.Speed/doc1>", DiagnosticCodes.GenericDeclaration, "already specialized")]
    [InlineData(new[] { "inline void Only(u8 x) { }" }, "<generated Tests.Gen.Speed/doc0>", DiagnosticCodes.GenericDeclaration, "'Only'")]
    [InlineData(new[] { "inline void Kinded(ref global::Hero item) { }" }, "<generated Tests.Gen.Speed/doc0>", DiagnosticCodes.GenericTypeArgument, "IKind")]
    public void A_specialization_a_point_cannot_have_is_an_error_at_the_document(string[] documents, string document, string code, string message)
    {
        var plugin = Generator(documents.Select((text, index) => ($"doc{index}", text)).ToArray(), Package);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin, main: Main + "\nstruct Hero { u8 x; }"));

        var diagnostic = error.Diagnostics.First();
        Assert.Equal(code, diagnostic.Code);
        Assert.EndsWith(document, diagnostic.Location.Document!.Path, StringComparison.Ordinal);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }

    // The issue's case (#2966): library source forwards a generic Update to an extension point; an analyzer reads in the
    // view the game's type Update is called with, and adds a document that specializes the point for it, whose body calls
    // a method of a game type with a member of a game enum, by the names the view gives. It builds on every target. The
    // game's files are in namespaces (#2972), and the library declares a class of the name of the game's, which has no
    // OnEnter: the view names the game's declarations by their authors' paths, which the document's bind reads through the
    // game's namespaces (#2889).
    [Fact]
    public void A_document_specializes_a_point_for_the_game_type_the_view_gives_on_every_target()
    {
        const string package = """
            [extension] inline void TriggersUpdate<P>(ref P player, u8 x) { }

            static class Triggers
            {
                static inline void Update<P>(ref P player, u8 x) { TriggersUpdate(ref player, x); }
            }

            struct Door { u8 shut; }
            """;
        var named = new List<string>();
        var plugin = new SdkPluginDescriptor(ImportPath, "1", SdkPluginDescriptor.StaticCompilerAbi, new(ImportPath, package), [], [], [], [], [],
            SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers: [new SdkPluginProgramAnalyzer(ImportPath + ".Triggers", analysis =>
            {
                var player = analysis.View.Declarations.SelectMany(symbol => symbol.Members.Prepend(symbol))
                    .Select(symbol => symbol.Body).OfType<SdkPluginFlow>().SelectMany(Flows)
                    .Single(flow => flow.Call?.Target?.Name == "Update").Call!.TypeArguments![0];
                var door = Assert.Single(analysis.View.Find("Game.Door"));
                var open = Assert.Single(analysis.View.Find("Game.Kind.Open"));
                named.AddRange([player.GlobalName, door.GlobalName, open.GlobalName]);
                analysis.AddSource("triggers", $$"""
                    inline void TriggersUpdate(ref {{player.GlobalName}} player, u8 x)
                    {
                        {{door.GlobalName}} door;
                        door.OnEnter(ref player, x, {{open.GlobalName}});
                    }
                    """);
            })]);
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src"));
        File.WriteAllText(Path.Combine(workspace.FullName, "src", "main.rcs"), """
            import Tests.Gen;
            struct Player { u8 x; }
            enum Kind { Shut, Open }
            struct Door { u8 open; void OnEnter(ref Player player, u8 x, Kind kind) { if (kind == Kind.Open) { open = player.x + x; } } }
            void Main() { Player player; Triggers.Update(ref player, 3); }
            """);
        File.WriteAllText(Path.Combine(workspace.FullName, "game.retrosharp.json"),
            """{ "targets": ["gb", "nes", "sms", "gg"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/main.rcs"] }""");

        foreach (var input in ProjectBuildInputResolver.Resolve(new CliOptions(Path.Combine(workspace.FullName, "game.retrosharp.json"), null, null, null, null, [], [])))
        {
            var result = TargetBuildExecutor.Execute(input, new SdkPluginRegistry([plugin]), new StringWriter());
            Assert.False(result.Failed, $"{input.Target}: {string.Join("; ", result.Errors.Concat(result.Diagnostics.Select(diagnostic => diagnostic.Message)))}");
        }

        Assert.Equal(["global::Game.Player", "global::Game.Door", "global::Game.Kind.Open"], named.Distinct());
        Assert.Equal(12, named.Count);

        static IEnumerable<SdkPluginFlow> Flows(SdkPluginFlow flow) => flow.Children.SelectMany(Flows).Prepend(flow);
    }

    // The issue's case (#2978): library source takes a layer as a string, which the game passes as a literal, and the
    // document's body selects by it; the build is the one of a document that writes only the selected code, so no string
    // reaches emitted code, on every target.
    [Theory]
    [InlineData("triggers", "player.x = x + 1;")]
    [InlineData("doors", "player.x = x + 2;")]
    [InlineData("enemies", "")]
    public void A_document_selects_by_the_string_a_game_passes_on_every_target(string layer, string selected)
    {
        const string package = """
            import RetroSharp.Portable2D;

            [extension] inline void ZonesUpdate<P>(SceneAsset scene, string layer, ref P player, u8 x) { }

            static class Zones
            {
                static inline void Update<P>(SceneAsset scene, string layer, ref P player, u8 x) { ZonesUpdate(scene, layer, ref player, x); }
            }
            """;
        CopyActorFramework();
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), $$"""
            import RetroSharp.Portable2D;
            import Tests.Gen;
            struct Player { u8 x; }
            SceneAsset Room = Scene.Load("actors.tmj");
            void Main() { Player player; player.x = 0; Zones.Update(Room, "{{layer}}", ref player, 3); u8 done = player.x; }
            """);
        File.WriteAllText(Path.Combine(workspace.FullName, "game.retrosharp.json"), """{ "targets": ["gb", "nes", "sms", "gg"], "sources": ["main.rcs"] }""");

        var selecting = Roms("selecting", """
            if (layer == "triggers") { player.x = x + 1; }
            if (layer != "triggers" && layer == "doors") { player.x = x + 2; }
            """);
        var written = Roms("written", selected);

        Assert.Equal(written, selecting);

        IReadOnlyList<byte[]> Roms(string name, string body)
        {
            var plugin = new SdkPluginDescriptor(ImportPath, "1", SdkPluginDescriptor.StaticCompilerAbi, new(ImportPath, package), [], [], [], [], [],
                SdkPluginCompatibilityDescriptor.Unspecified,
                ProgramAnalyzers: [new SdkPluginProgramAnalyzer(ImportPath + ".Zones", analysis => analysis.AddSource("zones", $$"""
                    inline void ZonesUpdate(SceneAsset scene, string layer, ref global::Player player, u8 x) { {{body}} }
                    """))]);
            return ProjectBuildInputResolver.Resolve(new CliOptions(Path.Combine(workspace.FullName, "game.retrosharp.json"), null, null, null, null, [], []))
                .Select(input =>
                {
                    var output = Path.Combine(workspace.FullName, $"{name}.{input.Target}");
                    var result = TargetBuildExecutor.Execute(input with { OutputPath = output }, new SdkPluginRegistry([Portable2DPlugin.Create(), plugin]), new StringWriter());
                    Assert.False(result.Failed, $"{input.Target}: {string.Join("; ", result.Errors.Concat(result.Diagnostics.Select(diagnostic => diagnostic.Message)))}");
                    return File.ReadAllBytes(output);
                })
                .ToList();
        }
    }

    // The name a specialization takes in the program is the compiler's: a declaration of it is an error at the declaration.
    [Fact]
    public void A_declaration_of_the_name_of_a_specialization_is_an_error_at_it()
    {
        var plugin = Generator([("doc0", "inline void Stamp(ref global::Hero item, u8 tag) { }")], Package + "\nvoid __rs_spec_0_Stamp() { }");

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin, main: Main + "\nstruct Hero { u8 x; }"));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal((DiagnosticCodes.PluginSourceError, "<sdk plugin Tests.Gen>"), (diagnostic.Code, diagnostic.Location.Document!.Path));
        Assert.Contains("'__rs_spec_0_Stamp'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_error_in_a_generated_document_is_reported_in_it()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(Generator(("speed", "u8 Speed()\n{\n    return missing;\n}"))));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.UndeclaredVariable, diagnostic.Code);
        Assert.Equal("<generated Tests.Gen.Speed/speed>", diagnostic.Location.Document!.Path);
        Assert.Equal(2, diagnostic.Location.Document.PositionOf(diagnostic.Location.Start).Line);
    }

    // Each rule of extension points, in the author's source, the package or a document, and where it is reported.
    public static TheoryData<string, string, string[], string, string> Rules => new()
    {
        { "[extension] u8 Fast() { return 1; }", "", [], "main.rcs", "only SDK library source declares an extension point" },
        { "", "static class Tool { [extension] static u8 Fast() { return 1; } }", [], "<sdk plugin Tests.Gen>", "only a top-level function" },
        { "", "struct Item { u8 a; } [extension] inline u8 Fast(this Item item) { return 1; }", [], "<sdk plugin Tests.Gen>", "only a top-level function" },
        { "", "[extension] extern u8 Fast();", [], "<sdk plugin Tests.Gen>", "only a top-level function" },
        { "", "[extension] [target(\"gb\")] u8 Fast() { return 1; } [target(\"nes\")] u8 Fast() { return 2; }", [], "<sdk plugin Tests.Gen>", "target variants" },
        { "", "", ["u16 Speed() { return 2; }"], "<generated Tests.Gen.Speed/doc0>", "not its signature" },
        { "", "", ["u8 Twice(u8 x = 2) { return x; }"], "<generated Tests.Gen.Speed/doc0>", "not its signature" },
        { "", "", ["u8 Twice(u8 y) { return y; }"], "<generated Tests.Gen.Speed/doc0>", "not its signature" },
        { "", "", ["u8 Twice(u16 x) { return 2; }"], "<generated Tests.Gen.Speed/doc0>", "not its signature" },
        { "", "", ["u8 Pick<T>(T item) where T : IOther { return 2; }"], "<generated Tests.Gen.Speed/doc0>", "not its signature" },
        { "", "", ["extern u8 Speed();"], "<generated Tests.Gen.Speed/doc0>", "not its signature" },
        { "", "", ["u8 stray;"], "<generated Tests.Gen.Speed/doc0>", "no top-level variable but a const array" },
        { "", "", ["static class Spare { [extension] static u8 Fast() { return 1; } }"], "<generated Tests.Gen.Speed/doc0>", "declares no extension point" },
        { "", "", ["u8 Speed() { return 2; }", "u8 Speed() { return 3; }"], "<generated Tests.Gen.Speed/doc1>", "already implemented" },
        { "", "", ["[extension] u8 Speed() { return 2; }"], "<generated Tests.Gen.Speed/doc0>", "declares no extension point" },
        { "", "", ["import Tests.Gen; u8 Speed() { return 2; }"], "<generated Tests.Gen.Speed/doc0>", "import" },
        { "", "", ["using Tests.Gen; u8 Speed() { return 2; }"], "<generated Tests.Gen.Speed/doc0>", "using" },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void An_extension_point_rule_is_reported_where_it_is_broken(string authored, string package, string[] documents, string document, string message)
    {
        var plugin = Generator(documents.Select((text, index) => ($"doc{index}", text)).ToArray(), Package + "\n" + package);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin, main: Main + "\n" + authored));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.PluginSourceError, diagnostic.Code);
        Assert.EndsWith(document, diagnostic.Location.Document!.Path, StringComparison.Ordinal);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_extension_point_implementation_may_differ_in_inline()
    {
        var inlineImpl = Generator(("doc0", "inline u8 Speed() { return 2; }"));
        var plainImpl = Generator([("doc0", "u8 Speed() { return 2; }")], Package.Replace("[extension] u8 Speed()", "[extension] inline u8 Speed()"));

        Assert.True(Prepare(inlineImpl).LoweredProgram.Functions.Single(function => function.Name.EndsWith("Speed", StringComparison.Ordinal)).IsInline);
        Assert.False(Prepare(plainImpl).LoweredProgram.Functions.Single(function => function.Name.EndsWith("Speed", StringComparison.Ordinal)).IsInline);
    }

    [Fact]
    public void An_analyzer_adds_a_document_once_by_name_and_only_to_a_library_the_program_imports()
    {
        var twice = Generator(("speed", "u8 Speed() { return 2; }"), ("speed", "u8 Speed() { return 2; }"));
        Assert.Contains("'speed'", Assert.Throws<InternalCompilerError>(() => Prepare(twice)).Message, StringComparison.Ordinal);

        var unimported = Generator(("speed", "u8 Speed() { return 2; }"));
        Assert.Contains(ImportPath, Assert.Throws<InternalCompilerError>(() => Prepare(unimported, main: "void Main() { }")).Message, StringComparison.Ordinal);
    }

    // An analyzer publishes RAM a static field of its own document keeps (#4307), under a name no one else publishes: a
    // field of its library's own source is not one of its documents'.
    [Fact]
    public void An_analyzer_publishes_a_static_field_of_its_own_document_under_a_name_of_its_own()
    {
        SdkPluginDescriptor Publishing(params (string Name, string Place)[] publications) => Analyzer(analysis =>
        {
            analysis.AddSource("tally", "static class GenTally { static u8 count; }");
            foreach (var (name, place) in publications)
                analysis.PublishStorage(name, place, (_, storage) => storage);
        });

        var published = Assert.Single(Prepare(Publishing(("Tally", "GenTally.count"))).TrackedStorage.Publications);
        Assert.Equal(("Tally", "count"), (published.Publication.Name, published.Place.Place.Root.Name));
        Assert.Contains("'GenStore.value', which is no static field of a document it adds",
            Assert.Throws<InternalCompilerError>(() => Prepare(Publishing(("Store", "GenStore.value")))).Message, StringComparison.Ordinal);
        Assert.Contains("'Tally', which is already published",
            Assert.Throws<InternalCompilerError>(() => Prepare(Publishing(("Tally", "GenTally.count"), ("Tally", "GenTally.count")))).Message, StringComparison.Ordinal);
    }

    // A document declares helpers, types and const arrays of its own beside the points it implements, which only the
    // documents name.
    [Fact]
    public void A_generated_document_declares_helpers_and_types_of_its_own()
    {
        var plugin = Generator(("speed", """
            static class GenTally { static u8 seen; }
            const u8 GenSteps[] = [5, 6];
            void Mark() { GenTally.seen = 6; }
            u8 Speed() { return GenSteps[1]; }
            void Note() { Mark(); }
            """));

        Assert.Contains(6, Stored(Prepare(plugin)));
    }

    // A generator reads the map and the PNG of resources of the view, declares a ROM table that its document reads, and
    // keeps what it read in a static field of its document (#2958).
    [Fact]
    public void A_generator_reads_resources_declares_a_rom_table_and_a_static_field_of_its_document()
    {
        CopyActorFramework();
        var room = Path.Combine(workspace.FullName, "actors.tmj");
        File.WriteAllText(room, File.ReadAllText(room)
            .Replace("\"retrosharpStreamY\", \"type\": \"int\", \"value\": 0", "\"retrosharpStreamY\", \"type\": \"int\", \"value\": 1", StringComparison.Ordinal));
        (int Width, int Height, int StreamRow, int Colors) read = default;
        var plugin = Analyzer(analysis =>
        {
            var room = analysis.View.Declarations.Single(symbol => symbol is { Kind: SdkPluginSymbolKind.Global, Name: "Room" });
            var map = Portable2DTiledMap.Read(analysis, room);
            var hero = analysis.View.Declarations.Single(symbol => symbol is { Kind: SdkPluginSymbolKind.Global, Name: "Hero" });
            read = (map.Width, map.Height, map.StreamRow, analysis.CountOpaquePngColors(hero));
            analysis.DeclareRomTable("gen_spawns", map.ObjectLayers["actors"].Select(spawn => (byte)(spawn.X / 8)).ToArray());
            analysis.AddSource("speed", $$"""
                static class GenTally { static u8 colors; }
                u8 Speed() { return gen_spawns(1); }
                void Note() { GenTally.colors = {{read.Colors}}; }
                """);
        });

        var prepared = Prepare(plugin, main: ActorMain, portable2D: true);

        Assert.Equal((60, 2, 1, 3), read);
        Assert.Equal([4, 21], prepared.GeneratedRomTables["gen_spawns"].Data);
        Assert.Contains(3, Stored(prepared));
    }

    // A document's helper is a file of its plugin's library: it takes a resource and passes it on, as the library's own
    // functions do (#2958).
    [Fact]
    public void A_document_helper_passes_a_resource_parameter_on_as_its_library_does()
    {
        CopyActorFramework();
        var plugin = Analyzer(analysis => analysis.AddSource("paint", """
            void Show(SpriteAsset sprite) { Sprite.Draw(sprite, 0, 0, 0, false, 0); }
            void Paint(SpriteAsset sprite) { Show(sprite); }
            """), "import RetroSharp.Portable2D;\n[extension] void Paint(SpriteAsset sprite) { }\nvoid Present(SpriteAsset sprite) { Paint(sprite); }\n" + Package);

        var error = Record.Exception(() => Prepare(plugin, main: ActorMain.Replace("void Main() { Store(); }", "void Main() { Video.Init(); Present(Hero); }", StringComparison.Ordinal), portable2D: true));

        Assert.Null(error);
    }

    // A map a generator reads is reported where it is broken, with a note at the resource that declares it (#2584).
    [Fact]
    public void A_broken_map_a_generator_reads_is_reported_in_it_with_a_note_at_its_declaration()
    {
        CopyActorFramework();
        File.WriteAllText(Path.Combine(workspace.FullName, "actors.tmj"), """{ "type": "map", "orientation": "orthogonal", "infinite": true }""");
        var plugin = Analyzer(analysis => analysis.ReadResource(analysis.View.Declarations.Single(symbol => symbol is { Kind: SdkPluginSymbolKind.Global, Name: "Room" })));

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin, main: ActorMain, portable2D: true));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.EndsWith("actors.tmj", diagnostic.Location.Document!.Path, StringComparison.Ordinal);
        var note = Assert.Single(diagnostic.Notes);
        Assert.Equal(("resource 'Room' declared here", true), (note.Message, note.Location.Document!.Path.EndsWith("main.rcs", StringComparison.Ordinal)));
    }

    // Over a program whose bind fails, the bind's errors explain an author's error the analyses raise, such as a map an
    // analyzer reads (#3237) or a resource whose factory call does not bind, a misspelled static method of the factory's
    // class included, which the bind judges at the top level too (#3535), but never a contract an analyzer breaks, an
    // internal error that propagates (#3518).
    [Fact]
    public void A_bind_error_comes_before_an_analyzers_author_error_but_not_before_its_broken_contract()
    {
        CopyActorFramework();
        File.WriteAllText(Path.Combine(workspace.FullName, "actors.tmj"), """{ "type": "map", "orientation": "orthogonal", "infinite": true }""");
        var unbound = ActorMain.Replace("Store();", "Store(); Nope();", StringComparison.Ordinal);
        var reading = Analyzer(analysis => analysis.ReadResource(analysis.View.Declarations.Single(symbol => symbol is { Kind: SdkPluginSymbolKind.Global, Name: "Room" })));
        var breaking = Analyzer(analysis => analysis.DeclareConstant("Viewport", "Width", 1, analysis.View.Declarations.Single(symbol => symbol.Name == "Room").Span!));

        var read = Assert.Throws<CompilerDiagnosticException>(() => Prepare(reading, main: unbound, portable2D: true));
        var unboundFactory = Assert.Throws<CompilerDiagnosticException>(() =>
            Prepare(reading, main: ActorMain.Replace("Scene.Load(", "Nope(", StringComparison.Ordinal), portable2D: true));
        var misspelledFactory = Assert.Throws<CompilerDiagnosticException>(() =>
            Prepare(reading, main: ActorMain.Replace("Scene.Load(", "Scene.Lod(", StringComparison.Ordinal), portable2D: true));
        var broken = Assert.Throws<InternalCompilerError>(() => Prepare(breaking, main: unbound, portable2D: true));

        Assert.Equal(DiagnosticCodes.UndeclaredCall, Assert.Single(read.Diagnostics).Code);
        Assert.Equal(DiagnosticCodes.UndeclaredCall, Assert.Single(unboundFactory.Diagnostics).Code);
        var misspelled = Assert.Single(misspelledFactory.Diagnostics);
        Assert.Equal((DiagnosticCodes.UnresolvedStaticCall, "Unknown static or receiver method 'Scene.Lod'."), (misspelled.Code, misspelled.Message));
        Assert.Contains("'Viewport.Width', which the target alone decides", broken.Message, StringComparison.Ordinal);
    }

    // A top-level variable is a resource, so one an analyzer reads that no factory call initializes, written with no
    // initializer or with a value, is the author's error at its declaration, as the resource binder gives it, and not a
    // contract the analyzer broke (#3532).
    [Theory]
    [InlineData("SceneAsset Room;")]
    [InlineData("u8 Room = 3;")]
    public void A_resource_an_analyzer_reads_that_no_factory_initializes_is_an_error_at_its_declaration(string room)
    {
        CopyActorFramework();
        var reading = Analyzer(analysis => analysis.ReadResource(analysis.View.Declarations.Single(symbol => symbol is { Kind: SdkPluginSymbolKind.Global, Name: "Room" })));
        var main = ActorMain.Replace("SceneAsset Room = Scene.Load(\"actors.tmj\");", room, StringComparison.Ordinal);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(reading, main: main, portable2D: true));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(
            (DiagnosticCodes.ResourceDeclaration, "Top-level declaration 'Room' must initialize a registered compile-time resource factory.", room),
            (diagnostic.Code, diagnostic.Message, main.Substring(diagnostic.Location.Start, diagnostic.Location.Length)));
    }

    public static TheoryData<string, string> ContextErrors => new()
    {
        { "read-function", "no top-level variable" },
        { "read-constant", "no top-level variable" },
        { "read-pathless", "Resource 'Shades' names no file" },
        { "read-unread", "Portable2D reads the file of a scene or font, not of a 'RetroSharp.Portable2D.SpriteAsset' resource" },
        { "table-name", "must be an identifier that is not a keyword" },
        { "table-keyword", "ROM table name 'union' must be an identifier that is not a keyword" },
        { "table-size", "must hold 1..256 bytes, got 0" },
        { "constant-unknown", "names the constant '__rs_nothing', which the target does not give" },
        { "constant-twice", "declares the constant 'Viewport.Height' more than once" },
        { "constant-later", "reads the constant '__rs_hud_sprites', which the target decides after the program's analyses" },
        { "fact-foreign", "declares the fact 'RetroSharp.Portable2D.HudRows', which is not namespaced under its plugin's id 'Tests.Gen'" },
        { "fact-prefix", "declares the fact 'Tests.General.Rows', which is not namespaced under its plugin's id 'Tests.Gen'" },
        { "fact-fabricated-symbol", "referenced a symbol its program view did not give" },
    };

    // A reading of what is no resource, or a table of another form, breaks the plugin's contract.
    [Theory]
    [MemberData(nameof(ContextErrors))]
    public void A_reading_or_a_table_of_another_form_is_a_contract_error_naming_the_analyzer(string kind, string message)
    {
        var plugin = Analyzer(analysis =>
        {
            switch (kind)
            {
                case "read-function": analysis.ReadResource(analysis.View.Declarations.Single(symbol => symbol.Name == "Faster")); break;
                case "read-constant": analysis.CountOpaquePngColors(analysis.View.Declarations.Single(symbol => symbol.Name == "Limit")); break;
                case "read-pathless": analysis.CountOpaquePngColors(analysis.View.Declarations.Single(symbol => symbol.Name == "Shades")); break;
                case "read-unread": analysis.ReadResource(analysis.View.Declarations.Single(symbol => symbol.Name == "Hero")); break;
                case "table-name": analysis.DeclareRomTable("if", [1]); break;
                case "table-keyword": analysis.DeclareRomTable("union", [1]); break;
                case "constant-unknown": analysis.DeclareConstant("", "__rs_nothing", 1, analysis.View.Declarations.Single(symbol => symbol.Name == "Limit").Span!); break;
                case "constant-later": analysis.TargetConstant("", "__rs_hud_sprites"); break;
                case "fact-foreign": analysis.DeclareFact(Portable2DPlugin.HudRowsFactId, 2, analysis.View.Declarations.Single(symbol => symbol.Name == "Limit").Span!); break;
                case "fact-prefix": analysis.DeclareFact("Tests.General.Rows", 2, analysis.View.Declarations.Single(symbol => symbol.Name == "Limit").Span!); break;
                case "fact-fabricated-symbol":
                    analysis.DeclareFact(
                        "Tests.Gen.Rows",
                        2,
                        analysis.View.Declarations.Single(symbol => symbol.Name == "Limit").Span!,
                        [new SdkPluginSymbol(SdkPluginSymbolKind.Field, "fake", "", () => throw new NotSupportedException())]);
                    break;
                case "constant-twice":
                    var limit = analysis.View.Declarations.Single(symbol => symbol.Name == "Limit").Span!;
                    analysis.DeclareConstant("Viewport", "Height", 100, limit);
                    analysis.DeclareConstant("Viewport", "Height", 100, limit);
                    break;
                default: analysis.DeclareRomTable("gen_empty", []); break;
            }
        }, Package + "\nconst u8 Limit = 3;");

        var error = Assert.Throws<InternalCompilerError>(() => Prepare(plugin, main: """
            import RetroSharp.Portable2D;
            import Tests.Gen;
            BackgroundPalette Shades = Palette.Background(0, 0, 1, 2, 3);
            SpriteAsset Hero = Sprite.Asset("actor.png");
            void Main() { Store(); }
            """, portable2D: true));

        Assert.Contains("program analyzer 'Tests.Gen.Speed'", error.Message, StringComparison.Ordinal);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    // An analyzer can read a declared FontAsset resource to inspect its path and character set.
    [Fact]
    public void An_analyzer_reads_a_declared_font_asset_path_and_characters()
    {
        TestPng.Write(Path.Combine(workspace.FullName, "font.png"), 32, 8, (x, y) => ((x + y) & 1) == 0 ? ((byte)0xFF, (byte)0xFF, (byte)0xFF) : ((byte)0x00, (byte)0x00, (byte)0x00));
        string? readPath = null;
        string? readCharacters = null;
        string? readPrintable = null;
        var plugin = Analyzer(analysis =>
        {
            var font = analysis.View.Declarations.Single(symbol => symbol is { Kind: SdkPluginSymbolKind.Global, Name: "Ui" });
            var reading = analysis.ReadResource(font);
            readPath = reading.GetProperty("Path").GetString();
            readCharacters = reading.GetProperty("Characters").GetString();
            readPrintable = reading.GetProperty("PrintableCharacters").GetString();
        });

        Prepare(plugin, main: """
            import RetroSharp.Portable2D;
            import Tests.Gen;
            FontAsset Ui = Font.Asset("font.png", "ABCD");
            void Main() { Store(); }
            """, portable2D: true);

        Assert.Equal("font.png", readPath);
        Assert.Equal("ABCD", readCharacters);
        Assert.Equal("ABCD ", readPrintable);
    }

    // A fact under the analyzer's plugin's id is the plugin's own, which the host accepts.
    [Fact]
    public void A_fact_under_the_plugins_id_is_accepted()
    {
        var plugin = Analyzer(analysis =>
            analysis.DeclareFact("Tests.Gen.Rows", 2, analysis.View.Declarations.Single(symbol => symbol.Name == "Limit").Span!),
            Package + "\nconst u8 Limit = 3;");

        Prepare(plugin, main: """
            import RetroSharp.Portable2D;
            import Tests.Gen;
            void Main() { Store(); }
            """, portable2D: true);
    }

    // An analyzer's table shares the one rule of tables with every other source: a name is declared once in a build.
    [Fact]
    public void A_table_name_declared_twice_is_an_error_naming_its_owner()
    {
        var plugin = Analyzer(analysis =>
        {
            analysis.DeclareRomTable("gen_table", [1]);
            analysis.DeclareRomTable("gen_table", [2]);
        });

        var error = Assert.Throws<InternalCompilerError>(() => Prepare(plugin));

        Assert.Contains("is declared twice by SDK plugin 'Tests.Gen' program analyzer 'Tests.Gen.Speed'", error.Message, StringComparison.Ordinal);
    }

    // A function the program declares does not take a table's name, as its lookup is the compiler's (#2958).
    [Fact]
    public void A_function_with_a_tables_name_is_an_error_at_the_function_naming_the_tables_owner()
    {
        var plugin = Analyzer(analysis => analysis.DeclareRomTable("Faster", [1]));

        var error = DiagnosticAssert.ThrowsCode(() => Prepare(plugin), DiagnosticCodes.ReservedFunctionName);

        var at = error.Diagnostics[0].Location;
        Assert.Equal(
            ("Function 'Faster' has the name of the ROM table of SDK plugin 'Tests.Gen' program analyzer 'Tests.Gen.Speed', whose lookup the compiler declares: rename the function.", "Faster"),
            (error.Diagnostics[0].Message, at.Document!.Text.Substring(at.Start, at.Length)));
    }

    // A library the generator's document does not belong to, whose root declares a static class the author names.
    private const string OtherLibrary = "static class Tally { static u8 count; }";

    // The document declares a class of a name the author or a library file names: a name outside the documents names
    // what it named without them (#2958), whether the document shadows it or makes it ambiguous.
    public static TheoryData<string, string> ChangedNames => new()
    {
        { "using Tests.Gen;\n", "shadows" },
        { "", "ambiguous" },
    };

    [Theory]
    [MemberData(nameof(ChangedNames))]
    public void An_author_name_a_document_would_change_is_an_error_at_the_name(string usings, string _)
    {
        var main = $"import Tests.Gen;\nimport Tests.Other;\n{usings}void Main() {{ Tally.count = 1; Store(); }}";
        Assert.Contains(1, Stored(Prepare(Generator(), main: main, physical: true, otherLibrary: OtherLibrary)));
        var plugin = Generator(("tally", "static class Tally { static u8 count; }"));

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin, main: main, physical: true, otherLibrary: OtherLibrary));

        var diagnostic = error.Diagnostics.First();
        Assert.Equal(DiagnosticCodes.PluginSourceError, diagnostic.Code);
        Assert.EndsWith("main.rcs", diagnostic.Location.Document!.Path, StringComparison.Ordinal);
        Assert.Contains("<generated Tests.Gen.Speed/tally>", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("Tally", main.Substring(diagnostic.Location.Start, diagnostic.Location.Length), StringComparison.Ordinal);
    }

    // Of two analyzers' documents, the error names the one whose class makes the author's name ambiguous (#2958).
    [Fact]
    public void A_changed_name_names_only_the_document_that_changed_it()
    {
        var plugin = new SdkPluginDescriptor(ImportPath, "1", SdkPluginDescriptor.StaticCompilerAbi, new(ImportPath, Package), [], [], [], [], [],
            SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers:
            [
                new SdkPluginProgramAnalyzer(ImportPath + ".Tally", analysis => analysis.AddSource("tally", "static class Tally { static u8 count; }")),
                new SdkPluginProgramAnalyzer(ImportPath + ".Spare", analysis => analysis.AddSource("spare", "static class Spare { static u8 count; }")),
            ]);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin,
            main: "import Tests.Gen;\nimport Tests.Other;\nvoid Main() { Tally.count = 1; Store(); }", physical: true, otherLibrary: OtherLibrary));

        Assert.StartsWith("'Tally' would name a declaration of the generated document <generated Tests.Gen.Tally/tally> instead", error.Diagnostics.First().Message, StringComparison.Ordinal);
    }

    // A name the program declares without writing it, such as an immutable ROM table accessor, is named as the call names it.
    [Fact]
    public void A_changed_name_the_program_declares_unwritten_is_named_as_its_call_names_it()
    {
        var plugin = Generator(("probe", "u8 data_values(u8 index) { return 0; }"));

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin,
            main: "import Tests.Gen;\nusing Tests.Gen;\nvoid Main() { u8 x = data_values(0); Store(); }",
            physical: true,
            immutableDataJson: """{ "tables": [{ "name": "values", "type": "u8", "values": [1, 2] }] }"""));

        Assert.StartsWith("'data_values' would name a declaration of the generated document <generated Tests.Gen.Speed/probe>", error.Diagnostics.First().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_library_name_a_document_would_change_is_a_contract_error_naming_the_analyzer()
    {
        var plugin = Generator(("tally", "static class Tally { static u8 count; }"));

        var error = Assert.Throws<InternalCompilerError>(() => Prepare(plugin, main: "import Tests.Gen;\nimport Tests.Other;\nvoid Main() { Store(); }",
            physical: true, otherLibrary: OtherLibrary, spare: "inline void Count() { Tally.count = 2; }"));

        Assert.Contains("program analyzer 'Tests.Gen.Speed'", error.Message, StringComparison.Ordinal);
        Assert.Contains("'Tally'", error.Message, StringComparison.Ordinal);
    }

    // An extension point is its library's: a document of another library that calls one is an error at the call, in it.
    [Fact]
    public void A_document_calls_no_extension_point_of_another_library()
    {
        var plugin = Generator(("borrow", "inline u8 Borrow() { return Slow(); }"));

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin, main: "import Tests.Gen;\nimport Tests.Other;\nvoid Main() { Store(); }"));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(("<generated Tests.Gen.Speed/borrow>", "Slow()"), (diagnostic.Location.Document!.Path, diagnostic.Location.Document.Text.Substring(diagnostic.Location.Start, diagnostic.Location.Length)));
        Assert.StartsWith("'Slow' is an extension point of Tests.Other", diagnostic.Message, StringComparison.Ordinal);
    }

    private const string ActorMain = """
        import RetroSharp.Portable2D;
        import Tests.Gen;
        SceneAsset Room = Scene.Load("actors.tmj");
        SpriteAsset Hero = Sprite.Asset("actor.png");
        void Main() { Store(); }
        """;

    // A package constant over Viewport.Height, which the test analyzers read.
    private const string Half = Package + "\nconst i16 Half = Viewport.Height / 2;";

    // A program whose analyzers declare no constant binds and runs them once (#3370), on the Master System too, whose
    // preparation runs again only for a program that reads Hud.UsesSprites (#3375): this one imports the SDK, which
    // declares it, and reads it nowhere.
    [Fact]
    public void An_analyzer_that_declares_no_constant_runs_once()
    {
        var runs = 0;

        Prepare(Analyzer(_ => runs++), main: "import RetroSharp.Portable2D;\n" + Main, portable2D: true, masterSystem: true);

        Assert.Equal(1, runs);
    }

    // An analyzer declares a constant that it reads itself: the program is bound and analyzed again with the declared
    // value, which holds there, and keeps it (#3370). The Game Boy's playfield is 144 pixels high until it declares 100.
    [Fact]
    public void A_constant_an_analyzer_declares_and_reads_holds_when_a_run_over_it_declares_it_again()
    {
        var read = new List<object?>();
        var plugin = Analyzer(analysis =>
        {
            var half = analysis.View.Declarations.Single(symbol => symbol.Name == "Half");
            read.Add(half.Value);
            analysis.DeclareConstant("Viewport", "Height", 100, half.Span!);
        }, Half);

        var prepared = Prepare(plugin);

        Assert.Equal([72, 50], read);
        var height = prepared.LoweredProgram.Constants.Single(constant => constant.Name == Portable2DConstants.All.Named("Viewport", "Height")!.Lowered);
        Assert.Equal("100", Assert.IsType<ConstantSyntax>(height.Value).Value.ToString());
    }

    // The analyses decide only some constants, such as the playfield's height; a declaration of a constant the target alone
    // decides breaks the plugin's contract (#3370): one games read and one of the SDK's own, decided after the analyses.
    [Theory]
    [InlineData("Viewport", "Width")]
    [InlineData("", "__rs_hud_sprites")]
    public void A_constant_the_target_alone_decides_is_a_contract_error(string owner, string name)
    {
        var plugin = Analyzer(analysis => analysis.DeclareConstant(owner, name, 1, analysis.View.Declarations.Single(symbol => symbol.Name == "Half").Span!), Half);

        var error = Assert.Throws<InternalCompilerError>(() => Prepare(plugin));

        Assert.Contains($"declares the constant '{TargetConstants.Spelling(owner, name)}', which the target alone decides", error.Message, StringComparison.Ordinal);
    }

    // The words the errors name the sprite effects' constant by, which no game can name.
    private const string Effects = "whether Flash and Glow sprites show in a palette of their own (1 for yes)";
    private const string Both = "Viewport.Height and " + Effects;

    public static TheoryData<string, string, string, string, int> Unsettled => new()
    {
        // 144 gives 100, and 100 gives 144 again: the second run comes back to the first's values.
        { "cycle", "Viewport.Height", "100, then 144, run by run", "Viewport.Height", 2 },
        // Each run declares 8 more, until the rounds end: one for each constant the target gives, and one more.
        { "growth", "Viewport.Height", "152, then 160, then 168, then ", "Viewport.Height", Portable2DConstants.All.Symbols.Count + 1 },
        // The sprite effects' constant comes and goes with the height, declared before it: the error is at the height, the
        // last that changed, and names both.
        { "both", "Viewport.Height", "100, then 144, run by run", Both, 2 },
        // The same, declared after the height: the error is at the sprite effects' constant, which changed last.
        { "effects-last", Effects, "1, then 0, run by run", Both, 2 },
        // 144 gives 100, and 100 gives nothing, so the height goes back to the target's: the error is at the last place
        // that declared it.
        { "dropped", "Viewport.Height", "100, then 144, run by run", "Viewport.Height", 2 },
    };

    // A constant whose value never holds, as each run over it declares another, is an error at its declaration, which
    // names it and what changed between the last two runs (#3370).
    [Theory]
    [MemberData(nameof(Unsettled))]
    public void A_constant_whose_value_never_holds_is_an_error_at_its_declaration(string kind, string constant, string values, string changed, int runs)
    {
        var ran = 0;
        var plugin = Analyzer(analysis =>
        {
            ran++;
            var half = analysis.View.Declarations.Single(symbol => symbol.Name == "Half");
            foreach (var (owner, name, value) in Unsettling(kind, 2 * (int)half.Value!))
                analysis.DeclareConstant(owner, name, value, half.Span!);
        }, Half);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(plugin));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.StartsWith($"The program's analyses never settle {constant}: they give it " + values, diagnostic.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            $" and {changed} changed between the last two runs; decide it here from values that do not change with {changed}.",
            diagnostic.Message,
            StringComparison.Ordinal);
        Assert.Equal("Half", diagnostic.Location.Document!.Text.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
        Assert.Equal(runs, ran);
    }

    // What each unsettled analyzer declares, over the height it reads.
    private static (string Owner, string Name, int Value)[] Unsettling(string kind, int height) => kind switch
    {
        "cycle" => [("Viewport", "Height", height == 144 ? 100 : 144)],
        "growth" => [("Viewport", "Height", height + 8)],
        "both" => [("", "__rs_sprite_palette_effects", height == 144 ? 1 : 0), ("Viewport", "Height", height == 144 ? 100 : 144)],
        "effects-last" => [("Viewport", "Height", height == 144 ? 100 : 144), ("", "__rs_sprite_palette_effects", height == 144 ? 1 : 0)],
        _ => height == 144 ? [("Viewport", "Height", 100)] : [],
    };

    private void CopyActorFramework()
    {
        File.WriteAllText(
            Path.Combine(workspace.FullName, "actors.tmj"),
            File.ReadAllText(TestRepository.File("samples/actor-framework/assets/maps/actors.tmj"))
                .Replace("../tilesets/ground.png", "ground.png", StringComparison.Ordinal));
        File.Copy(TestRepository.File("samples/actor-framework/assets/tilesets/ground.png"), Path.Combine(workspace.FullName, "ground.png"));
        File.Copy(TestRepository.File("samples/actor-framework/assets/sprites/actor.png"), Path.Combine(workspace.FullName, "actor.png"));
    }

    private static SdkPluginDescriptor Analyzer(
        Action<SdkPluginProgramAnalysis> analyze, string package = Package) =>
        new(ImportPath, "1", SdkPluginDescriptor.StaticCompilerAbi, new(ImportPath, package), [], [], [], [], [],
            SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers: [new SdkPluginProgramAnalyzer(ImportPath + ".Speed", analyze)]);

    private static SdkPluginDescriptor Generator(params (string Name, string Text)[] documents) => Generator(documents, Package);

    private static SdkPluginDescriptor Generator((string Name, string Text)[] documents, string package) =>
        new(ImportPath, "1", SdkPluginDescriptor.StaticCompilerAbi, new(ImportPath, package), [], [], [], [], [],
            SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers: [new SdkPluginProgramAnalyzer(ImportPath + ".Speed", analysis =>
            {
                foreach (var (name, text) in documents) analysis.AddSource(name, text);
            })]);

    private PreparedTargetProgram Prepare(
        SdkPluginDescriptor plugin, string main = Main, bool physical = false, bool portable2D = false, string? otherLibrary = null, string spare = "u8 Spare() { return 0; }",
        bool masterSystem = false, string? immutableDataJson = null)
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), main);
        var immutableEntry = string.Empty;
        if (immutableDataJson is not null)
        {
            File.WriteAllText(Path.Combine(workspace.FullName, "data.immutable.json"), immutableDataJson);
            immutableEntry = "\"immutableData\": [{ \"name\": \"data\", \"path\": \"data.immutable.json\" }], ";
        }

        File.WriteAllText(Path.Combine(workspace.FullName, "game.retrosharp.json"), $$"""{ "targets": ["gb"], {{immutableEntry}}"sources": ["main.rcs"] }""");
        var input = Assert.Single(ProjectBuildInputResolver.Resolve(new CliOptions(
            Path.Combine(workspace.FullName, "game.retrosharp.json"), null, null, null, null, [], [])));
        // Another library, which declares a point of its own, or a physical one of the given source.
        var other = otherLibrary is null ? new SdkLibrary("Tests.Other", _ => "[extension] u8 Slow() { return 1; }") : PhysicalLibrary("Tests.Other", "other", otherLibrary);
        IReadOnlyList<SdkLibrary> libraries = physical ? [other, PhysicalLibrary(ImportPath, "lib", spare)] : [other];
        return TargetFrontendPreparation.Prepare(
            new FrontendRequest(
                input.Sources,
                masterSystem ? MasterSystemTarget.Intrinsics : GameBoyTarget.Intrinsics,
                masterSystem ? MasterSystemTarget.Capabilities : GameBoyTarget.Capabilities)
            {
                BaseDirectory = input.BaseDirectory,
                BaseLibraryRegistry = new SdkLibraryRegistry(portable2D ? [Portable2DLibrary(), .. libraries] : libraries),
                PluginRegistry = new SdkPluginRegistry(portable2D ? [Portable2DPlugin.Create(), plugin] : [plugin]),
                ProjectImmutableData = input.ProjectImmutableData,
            });
    }

    private static SdkLibrary Portable2DLibrary()
    {
        Assert.True(SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")]).TryResolve("RetroSharp.Portable2D", out var library));
        return library!;
    }

    // A library whose files are in the namespaces of their folders, under its import path.
    private SdkLibrary PhysicalLibrary(string importPath, string directory, string source)
    {
        var library = workspace.CreateSubdirectory(directory);
        Directory.CreateDirectory(Path.Combine(library.FullName, "src"));
        File.WriteAllText(Path.Combine(library.FullName, "src", "spare.rcs"), source);
        File.WriteAllText(Path.Combine(library.FullName, "retrosharp-library.json"),
            $$"""{ "import": "{{importPath}}", "rootNamespace": "{{importPath}}", "sourceRoot": "src", "namespaceMode": "physical", "targets": ["gb"], "sources": ["src/spare.rcs"] }""");
        Assert.True(SdkLibraryRegistry.FromDirectories([library.FullName]).TryResolve(importPath, out var resolved));
        return resolved!;
    }

    // The constants the program stores, GenStore.value its one store, the call of the point folded.
    private static IReadOnlyList<object> Stored(PreparedTargetProgram prepared)
    {
        var stores = new Stores();
        foreach (var function in prepared.LoweredProgram.Functions) stores.Visit(function.Block);
        return stores.Values;
    }

    private sealed class Stores : SyntaxWalker
    {
        public List<object> Values { get; } = [];

        protected override void VisitAssignment(AssignmentSyntax node)
        {
            // Decimal constants only: the SDK's own stores write hexadecimal ones.
            if ((node.Right is CastSyntax cast ? cast.Expression : node.Right) is ConstantSyntax constant
                && int.TryParse(Convert.ToString(constant.Value, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture, out var value))
                Values.Add(value);
            base.VisitAssignment(node);
        }
    }
}
