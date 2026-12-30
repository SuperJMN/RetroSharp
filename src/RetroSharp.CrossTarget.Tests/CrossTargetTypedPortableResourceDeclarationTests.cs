namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using GbCompiler = ExplicitPortable2DTestHost.GameBoy;

[LongRunning]
public sealed class CrossTargetTypedPortableResourceDeclarationTests
{
    [Fact]
    public void Typed_portable_resources_are_ordered_descriptors_erased_from_runtime_storage()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset Player = Sprite.Asset("player.aseprite");
                              AnimationClip PlayerRun = Animation.Clip(Player, "run");
                              MusicAsset RunnerTheme = Music.Asset("theme.vgz");
                              SfxAsset JumpSfx = Sfx.Asset("jump.vgm");
                              SceneAsset Stage1 = Scene.Load("stage1.tmj");
                              BackgroundPalette RunnerBackgroundPalette = Palette.Background(0, 0, 1, 2, 3);
                              SpritePalette RunnerSpritePalette = Palette.Sprite(0, 0, 0, 1, 3);

                              void Main()
                              {
                                  Audio.Init();
                                  Music.Play(RunnerTheme);
                                  Sfx.Play(JumpSfx);
                                  i16 frame = Animation.Frame(PlayerRun, 0);
                              }
                              """;

        var gameBoy = Prepare(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities);
        var nes = Prepare(source, NesTarget.Intrinsics, NesTarget.Capabilities);

        Assert.Equal(
            ["Player", "PlayerRun", "RunnerTheme", "JumpSfx", "Stage1", "RunnerBackgroundPalette", "RunnerSpritePalette"],
            gameBoy.TypedResources.Select(resource => resource.Handle.Name));
        Assert.Equal(
            gameBoy.TypedResources.Select(ResourceSummary),
            nes.TypedResources.Select(ResourceSummary));
        Assert.Empty(gameBoy.LoweredProgram.TopLevelDeclarations);
        Assert.Empty(nes.LoweredProgram.TopLevelDeclarations);

        var runtimeSource = SyntaxString(gameBoy.LoweredProgram);
        Assert.DoesNotContain("theme.vgz", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("jump.vgm", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("stage1.tmj", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("SpriteAsset Player", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("AnimationClip PlayerRun", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("MusicAsset RunnerTheme", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("SfxAsset JumpSfx", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("SceneAsset Stage1", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("BackgroundPalette RunnerBackgroundPalette", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("SpritePalette RunnerSpritePalette", runtimeSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Typed_animation_is_accepted_by_animation_frame_on_both_targets()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/actor-framework/actors.rcs"));
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset ActorSprite = Sprite.Asset("assets/sprites/actor.aseprite");
                              AnimationClip ActorWalk = Animation.Clip(ActorSprite, "walk");

                              void Main()
                              {
                                  Video.Init();
                                  i16 frame = Animation.Frame(ActorWalk, 0);
                                  Sprite.Draw(ActorSprite, 8, 8, frame);
                              }
                              """;

        Assert.NotEmpty(GbCompiler.CompileSource(source, baseDirectory));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory));
    }

    [Fact]
    public void An_animation_clip_at_every_byte_limit_builds_on_both_targets()
    {
        // The last frame, a duration and the clip's total each reach 255.
        const string source = "import RetroSharp.Portable2D; AnimationClip Run = Animation.Clip(255, 255); void Main() { }";

        Assert.NotEmpty(GbCompiler.CompileSource(source));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source));
    }

    [Fact]
    public void An_animation_duration_that_is_no_constant_is_reported_at_it()
    {
        const string source = "import RetroSharp.Portable2D; u8 Ticks() => 8; AnimationClip Run = Animation.Clip(0, Ticks()); void Main() { }";

        var error = DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(source), DiagnosticCodes.SdkArgumentNotConstant).Diagnostics[0];

        Assert.Equal("Ticks()", error.Location.Document!.Text.Substring(error.Location.Start, error.Location.Length));
        Assert.Equal("Animation clip 'Run' frame duration is not a compile-time constant integer. Write the value directly as a literal or a constant expression.", error.Message);
    }

    // The binder reads a repeat mode by its member's number, so the library declares AnimationRepeat's members in the
    // order of the modes it binds them to.
    [Fact]
    public void The_library_declares_the_repeat_modes_in_the_order_the_binder_reads_them()
    {
        var path = Path.Combine(TestRepository.Directory("sdk/RetroSharp.Portable2D/src"), "animation.rcs");
        var library = new RetroSharp.Parser.RetroSharpParser().Parse(new SourceFile(path, File.ReadAllText(path))).Value;

        Assert.Equal(Enum.GetNames<SdkPluginAnimationRepeat>(), library.Enums.Single(declared => declared.Name == "AnimationRepeat").Members.Select(member => member.Name));
    }

    public static TheoryData<string, string> SharedDiagnostics => new()
    {
        {
            "SpriteAsset Player = Sprite.Asset(\"player.png\"); AnimationClip player_run = Animation.Clip(Player, \"run\"); void Main() { }",
            "Resource symbol 'player_run' must use PascalCase and contain no underscores."
        },
        {
            "MusicAsset Shared = Music.Asset(\"a.vgz\"); SfxAsset Shared = Sfx.Asset(\"b.vgm\"); void Main() { }",
            "Resource symbol 'Shared' is declared more than once."
        },
        {
            "MusicAsset Theme = Sfx.Asset(\"theme.vgm\"); void Main() { }",
            "Resource declaration 'Theme' must use type 'SfxAsset' for factory 'Sfx.Asset'."
        },
        {
            "AnimationClip Run = Animation.Clip(0); void Main() { }",
            "Animation.Clip for 'Run' expects 2+ arguments; got 1."
        },
        {
            "AnimationClip Run = Animation.Clip(); void Main() { }",
            "Animation.Clip for 'Run' expects 2+ arguments; got 0."
        },
        {
            "AnimationClip Run = Animation.Clip(-1, 1); void Main() { }",
            "Animation clip 'Run' frame indices must fit in one byte."
        },
        {
            "AnimationClip Run = Animation.Clip(255, 1, 1); void Main() { }",
            "Animation clip 'Run' frame indices must fit in one byte."
        },
        {
            "AnimationClip Run = Animation.Clip(0, 0); void Main() { }",
            "Animation clip 'Run' frame durations must be compile-time integer constants from 1 to 255."
        },
        {
            "AnimationClip Run = Animation.Clip(255, 0, 1); void Main() { }",
            "Animation clip 'Run' frame durations must be compile-time integer constants from 1 to 255."
        },
        {
            "AnimationClip Run = Animation.Clip(0, 128, 128); void Main() { }",
            "Animation clip 'Run' total duration must be 255 ticks or less."
        },
        {
            "AnimationClip Run = Animation.Clip(firstFrame: 3, 2, 1); void Main() { }",
            "Animation.Clip for 'Run' does not accept named arguments for its variadic duration list."
        },
        {
            "AnimationClip Run = Animation.Clip(AnimationRepeat.PingPong, 0, 50, 100, 50); void Main() { }",
            "Animation clip 'Run' total duration must be 255 ticks or less, the way back included."
        },
        {
            "AnimationClip Run = Animation.Clip(AnimationRepeat.PingPongOnce, 0, 128, 127); void Main() { }",
            "Animation clip 'Run' total duration must be 255 ticks or less, the way back included."
        },
        {
            "AnimationRepeat Mode() => AnimationRepeat.Loop; AnimationClip Run = Animation.Clip(Mode(), 0, 1); void Main() { }",
            "Animation clip 'Run' repeat mode is not a compile-time constant integer. Write the value directly as a literal or a constant expression."
        },
        {
            "enum Frames { Zero, One } AnimationClip Run = Animation.Clip(Frames, 1); void Main() { }",
            "'Frames' in the declaration of 'Run' names a type, not a variable: write a member of it, such as 'Frames.Name', or a variable."
        },
        {
            "AnimationClip Run = Animation.Clip(Frame(), 1); void Main() { }",
            "Function 'Frame' called in the declaration of 'Run' is not declared; call 'Animation.Frame', or declare 'Frame'."
        },
        {
            "enum Frames { Zero, One } AnimationClip Run = Animation.Clip(Frames.One, 0); void Main() { }",
            "Animation clip 'Run' frame durations must be compile-time integer constants from 1 to 255."
        },
        {
            "AnimationClip Run = Animation.Clip(AnimationRepeat.Bounce, 0, 1); void Main() { }",
            "Use of undeclared name 'AnimationRepeat.Bounce' in the declaration of 'Run': 'AnimationRepeat' is a type, and it declares no constant, const array, static field or enum member 'Bounce'."
        },
        {
            "SpriteAsset Player = Sprite.Asset(\"player.png\"); void Main() { AnimationClip localClip = Animation.Clip(Player, \"run\"); }",
            "Animation.Clip may only initialize a top-level AnimationClip resource declaration or a straight-line block-local SpriteAsset in Main."
        },
        {
            "MusicAsset Theme = Music.Asset(); void Main() { }",
            "Music.Asset for 'Theme' expects 1 arguments; got 0."
        },
        {
            "SfxAsset Jump = Sfx.Asset(\"\"); void Main() { }",
            "SFX asset 'Jump' path must not be empty."
        },
        {
            "SfxAsset Jump = Sfx.Asset(); void Main() { }",
            "Sfx.Asset for 'Jump' expects 1 arguments; got 0."
        },
        {
            "SceneAsset Stage = Scene.Load(\"a.tmj\", \"b.tmj\"); void Main() { }",
            "Scene.Load for 'Stage' expects 1 arguments; got 2."
        },
        {
            "SceneAsset Stage = Scene.Load(\"\"); void Main() { }",
            "Scene asset 'Stage' path must not be empty."
        },
        {
            "SceneAsset Stage = Scene.Load(\"\"); void Main() { Video.WaitVBlank(); }",
            "Scene asset 'Stage' path must not be empty."
        },
        {
            "BackgroundPalette Background = Palette.Background(0, 0, 1, 2); void Main() { }",
            "Palette.Background for 'Background' expects 5 arguments; got 4."
        },
        {
            "const u8 First = 0; BackgroundPalette Background = Palette.Background(First + Slot, 0, 1, 2, 3); void Main() { }",
            "Use of undeclared name 'Slot' in the declaration of 'Background'; a top-level declaration sees the program's top-level names and the members of its types: declare it or import the namespace that declares it."
        },
        {
            "u8 Slot() => 0; BackgroundPalette Background = Palette.Background(Slot(), 0, 1, 2, 3); void Main() { }",
            "Palette.Background argument 1 is not a compile-time constant integer. Write the value directly as a literal or a constant expression."
        },
        {
            "bool Pick() => true; FontAsset Ui = Font.Asset(\"font.png\", Pick() ? \"AB\" : \"CD\"); void Main() { }",
            "Font 'Ui' characters is not a compile-time constant string. Write the value directly as a literal or a constant expression."
        },
        {
            "BackgroundPalette Background = Palette.Background(-1, 0, 1, 2, 3); void Main() { }",
            "Background palette 'Background' slot must be a non-negative compile-time integer constant."
        },
        {
            "SpritePalette Sprites = Palette.Sprite(0, 0, 1, 2, 4); void Main() { }",
            "Sprite palette 'Sprites' tone 3 must be a compile-time integer constant from 0 to 3."
        },
    };

    [Theory]
    [MemberData(nameof(SharedDiagnostics))]
    public void Typed_portable_resource_shared_diagnostics_match_on_both_targets(string body, string expected)
    {
        var source = "import RetroSharp.Portable2D; " + body;

        Assert.Equal(expected, Assert.ThrowsAny<InvalidOperationException>(() => GbCompiler.CompileSource(source)).Message);
        Assert.Equal(expected, Assert.ThrowsAny<InvalidOperationException>(() => ExplicitPortable2DTestHost.Nes.CompileSource(source)).Message);
    }

    [Fact]
    public void Typed_portable_resource_target_limits_are_checked_after_shared_binding()
    {
        const string paletteSource = """
                                     import RetroSharp.Portable2D;
                                     BackgroundPalette Background = Palette.Background(1, 0, 1, 2, 3);
                                     void Main() { Video.Init(); }
                                     """;
        var exception = DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSource(paletteSource), DiagnosticCodes.SdkArgumentOutOfRange);
        // Its place, the factory call, is asserted through the CLI (CheckCommandTests).
        Assert.Contains("'Palette.Background' argument 1 must be 0 on Game Boy.", exception.Message, StringComparison.Ordinal);
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(paletteSource));
    }

    [Fact]
    public void A_file_a_music_envelope_names_is_refused_in_its_file_with_notes_at_the_envelope_and_the_declaration()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-envelope-named-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var log = Path.Combine(directory, "theme.vgm");
            File.WriteAllText(log, "not a vgm log");
            File.WriteAllText(
                Path.Combine(directory, "theme.music.json"),
                """
                {
                  "format": "retrosharp.music.v1",
                  "platforms": {
                    "gb": { "format": "vgm", "path": "theme.vgm" },
                    "nes": { "format": "vgm", "path": "theme.vgm" }
                  }
                }
                """);
            const string source = """
                                  import RetroSharp.Portable2D;
                                  MusicAsset Theme = Music.Asset("theme.music.json");
                                  void Main() { Audio.Init(); Music.Play(Theme); }
                                  """;

            foreach (var compile in new Action[]
            {
                () => GbCompiler.CompileSource(source, directory),
                () => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
            })
            {
                var error = Assert.Throws<CompilerDiagnosticException>(compile);
                Assert.Equal(DiagnosticCodes.ResourceFileInvalid, error.Diagnostics[0].Code);
                Assert.Equal(Path.GetFullPath(log), error.Diagnostics[0].Location.Document!.Path);
                Assert.Equal("resource 'Theme' declared here", Assert.Single(error.Diagnostics[0].Notes.Where(note => note.Message.EndsWith("declared here", StringComparison.Ordinal))).Message);
                var named = Assert.Single(error.Diagnostics[0].Notes.Where(note => note.Message == "the file is named here"));
                Assert.Equal(Path.GetFullPath(Path.Combine(directory, "theme.music.json")), named.Location.Document!.Path);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Typed_path_resources_report_applicable_target_variant_and_format_diagnostics()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), $"retrosharp-typed-resource-diagnostics-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDirectory, "gb-only.json"),
                """
                {
                  "format": "retrosharp.music.v1",
                  "platforms": {
                    "gb": { "format": "vgm", "path": "theme.gb.vgm" }
                  }
                }
                """);
            File.WriteAllText(
                Path.Combine(tempDirectory, "nes-only.json"),
                """
                {
                  "format": "retrosharp.music.v1",
                  "platforms": {
                    "nes": { "format": "vgm", "path": "theme.vgm" }
                  }
                }
                """);
            File.WriteAllText(
                Path.Combine(tempDirectory, "no-playable.json"),
                """
                {
                  "format": "retrosharp.music.v1",
                  "platforms": {}
                }
                """);

            const string gbOnlyMusic = """
                                       import RetroSharp.Portable2D;
                                       MusicAsset Theme = Music.Asset("gb-only.json");
                                       void Main() { Audio.Init(); Music.Play(Theme); }
                                       """;
            const string nesOnlyMusic = """
                                        import RetroSharp.Portable2D;
                                        MusicAsset Theme = Music.Asset("nes-only.json");
                                        void Main() { Audio.Init(); Music.Play(Theme); }
                                        """;
            const string noPlayableMusic = """
                                           import RetroSharp.Portable2D;
                                           MusicAsset Theme = Music.Asset("no-playable.json");
                                           void Main() { Audio.Init(); Music.Play(Theme); }
                                           """;
            Assert.Equal(
                "Music asset 'gb-only.json' platform variant 'gb' names 'theme.gb.vgm', which does not exist.",
                DiagnosticAssert.ThrowsInFile(() => ExplicitPortable2DTestHost.Nes.CompileSource(gbOnlyMusic, tempDirectory), DiagnosticCodes.ResourceContentInvalid, Path.Combine(tempDirectory, "gb-only.json")).Message);
            Assert.Equal(
                "Music asset 'nes-only.json' platform variant 'nes' names 'theme.vgm', which does not exist.",
                DiagnosticAssert.ThrowsInFile(() => GbCompiler.CompileSource(nesOnlyMusic, tempDirectory), DiagnosticCodes.ResourceContentInvalid, Path.Combine(tempDirectory, "nes-only.json")).Message);
            Assert.Equal(
                "Music asset 'no-playable.json' declares no platform variant the NES plays ('nes', 'gb', 'sms').",
                DiagnosticAssert.ThrowsInFile(() => ExplicitPortable2DTestHost.Nes.CompileSource(noPlayableMusic, tempDirectory), DiagnosticCodes.ResourceContentInvalid, Path.Combine(tempDirectory, "no-playable.json")).Message);
            Assert.Equal(
                "Music asset 'no-playable.json' declares no platform variant the Game Boy plays ('gb', 'nes', 'sms').",
                DiagnosticAssert.ThrowsInFile(() => GbCompiler.CompileSource(noPlayableMusic, tempDirectory), DiagnosticCodes.ResourceContentInvalid, Path.Combine(tempDirectory, "no-playable.json")).Message);

            const string invalidSfxFormat = """
                                            import RetroSharp.Portable2D;
                                            SfxAsset Effect = Sfx.Asset("effect.bin");
                                            void Main() { Audio.Init(); Sfx.Play(Effect); }
                                            """;
            Assert.Equal(
                "Game Boy SFX asset 'effect.bin' must use VGM/VGZ input.",
                DiagnosticAssert.ThrowsInFile(() => GbCompiler.CompileSource(invalidSfxFormat, tempDirectory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(tempDirectory, "effect.bin")).Message);
            Assert.Equal(
                "NES SFX asset 'effect.bin' must use VGM/VGZ input.",
                DiagnosticAssert.ThrowsInFile(() => ExplicitPortable2DTestHost.Nes.CompileSource(invalidSfxFormat, tempDirectory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(tempDirectory, "effect.bin")).Message);

            const string invalidWorldFormat = """
                                              import RetroSharp.Portable2D;
                                              SceneAsset Stage = Scene.Load("stage.world");
                                              void Main() { Video.Init(); }
                                              """;
            const string worldError = "Tiled map 'stage.world' must use the .tmj, .json, or .tmx format.";
            var world = Path.Combine(tempDirectory, "stage.world");
            foreach (var error in new[]
            {
                DiagnosticAssert.ThrowsInFile(() => GbCompiler.CompileSource(invalidWorldFormat, tempDirectory), DiagnosticCodes.ResourceContentInvalid, world),
                DiagnosticAssert.ThrowsInFile(() => ExplicitPortable2DTestHost.Nes.CompileSource(invalidWorldFormat, tempDirectory), DiagnosticCodes.ResourceContentInvalid, world),
            })
            {
                Assert.Equal(worldError, error.Message);
                Assert.Equal("resource 'Stage' declared here", Assert.Single(error.Diagnostics[0].Notes).Message);
            }
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    // The file read is not always the declared path: a platform variant, or the image of a tileset a declared map names.
    // Each error still lists where the author wrote the declaration, and through which tileset it came.
    [Fact]
    public void An_error_in_a_platform_variant_or_a_tileset_image_leads_back_to_the_declaration()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-resource-chain-").FullName;
        try
        {
            // A PNG signature and an 8x8 header, cut off where its data would follow.
            byte[] truncatedPng = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 8, 0, 0, 0, 8, 8, 6, 0, 0, 0];
            File.WriteAllBytes(Path.Combine(directory, "hero.gb.png"), truncatedPng);
            const string sprite = """
                                  import RetroSharp.Portable2D;
                                  SpriteAsset Hero = Sprite.Asset("hero.png");
                                  void Main() { while (true) { Sprite.Draw(Hero, 0, 0, 0); } }
                                  """;
            var variant = DiagnosticAssert.ThrowsInFile(() => GbCompiler.CompileSource(sprite, directory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(directory, "hero.gb.png"));
            Assert.Equal("resource 'Hero' declared here", Assert.Single(variant.Diagnostics[0].Notes).Message);

            File.WriteAllText(Path.Combine(directory, "tiles.png"), "not a PNG");
            File.WriteAllText(
                Path.Combine(directory, "tiles.tsj"),
                """{ "type": "tileset", "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2, "image": "tiles.png", "imagewidth": 16, "imageheight": 8 }""");
            File.WriteAllText(
                Path.Combine(directory, "stage.tmj"),
                """
                {
                  "type": "map", "orientation": "orthogonal", "infinite": false, "width": 1, "height": 1, "tilewidth": 8, "tileheight": 8,
                  "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                  "tilesets": [ { "firstgid": 1, "source": "tiles.tsj" } ],
                  "layers": [
                    { "type": "tilelayer", "name": "background", "width": 1, "height": 1, "data": [1] },
                    { "type": "tilelayer", "name": "scene", "width": 1, "height": 1, "data": [0] }
                  ]
                }
                """);
            const string scene = """
                                 import RetroSharp.Portable2D;
                                 SceneAsset Stage = Scene.Load("stage.tmj");
                                 void Main() { Video.Init(); }
                                 """;
            var tileset = DiagnosticAssert.ThrowsInFile(() => GbCompiler.CompileSource(scene, directory), DiagnosticCodes.ResourceFileInvalid, Path.Combine(directory, "tiles.png"));

            Assert.Equal(
                [
                    ("image of tileset 'tiles' named here", Path.Combine(directory, "tiles.tsj")),
                    ("tileset 'tiles' referenced here", Path.Combine(directory, "stage.tmj")),
                    ("resource 'Stage' declared here", ""),
                ],
                tileset.Diagnostics[0].Notes.Select(note => (note.Message, note.Location.Document!.Path)));

            // A tile kind the game does not declare is an error in the tileset file, at the property that names it.
            var kindTileset = """{ "type": "tileset", "name": "kinds", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2, "image": "kinds.png", "imagewidth": 16, "imageheight": 8, "tiles": [ { "id": 0, "properties": [ { "name": "kind", "type": "string", "value": "Gem" } ] } ] }""";
            File.WriteAllText(Path.Combine(directory, "kinds.tsj"), kindTileset);
            File.WriteAllText(Path.Combine(directory, "kinds.png"), "not read");
            File.WriteAllText(
                Path.Combine(directory, "kinds.tmj"),
                File.ReadAllText(Path.Combine(directory, "stage.tmj")).Replace("tiles.tsj", "kinds.tsj").Replace("\"data\": [0]", "\"data\": [1]"));
            var kinds = DiagnosticAssert.Throws(
                () => GbCompiler.CompileSource(
                    """
                    import RetroSharp.Portable2D;
                    enum TileKind { None, Coin }
                    SceneAsset Stage = Scene.Load("kinds.tmj");
                    void Main() { Video.Init(); }
                    """,
                    directory),
                DiagnosticCodes.ResourceContentInvalid,
                kindTileset,
                "\"Gem\"");
            Assert.Equal(Path.Combine(directory, "kinds.tsj"), kinds.Diagnostics[0].Location.Document!.Path);
            Assert.Equal(
                [
                    ("tileset 'kinds' referenced here", Path.Combine(directory, "kinds.tmj")),
                    ("resource 'Stage' declared here", ""),
                ],
                kinds.Diagnostics[0].Notes.Select(note => (note.Message, note.Location.Document!.Path)));

            // A scene read for the camera's start, centred over narrow scenes (#3620), points at its declaration too.
            File.WriteAllText(Path.Combine(directory, "broken.tmj"), "not a map");
            var broken = DiagnosticAssert.ThrowsInDocument(
                () => ExplicitPortable2DTestHost.Nes.CompileSource(scene.Replace("stage.tmj", "broken.tmj"), directory),
                DiagnosticCodes.ResourceFileInvalid,
                Path.Combine(directory, "broken.tmj"));
            Assert.Equal("resource 'Stage' declared here", Assert.Single(broken.Diagnostics[0].Notes).Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Typed_portable_resources_materialize_and_their_consumers_compile_on_both_targets()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/audio-mixed-load/audio-mixed-load.retrosharp.json"));
        const string source = """
                              import RetroSharp.Portable2D;

                              BackgroundPalette RunnerBackgroundPalette = Palette.Background(0, 0, 1, 2, 3);
                              SpritePalette RunnerSpritePalette = Palette.Sprite(0, 0, 0, 1, 3);
                              SpriteAsset Player = Sprite.Asset("../shared/platformer-assets/sprites/pilot-player.aseprite");
                              AnimationClip PlayerRun = Animation.Clip(Player, "run");
                              MusicAsset RunnerTheme = Music.Asset("../shared/platformer-assets/music/runner.vgz");
                              SfxAsset JumpSfx = Sfx.Asset("../shared/platformer-assets/sfx/jump.vgm");
                              SceneAsset Stage1 = Scene.Load("../tiled-hscroll/assets/maps/stage1-short.tmj");

                              void Main()
                              {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(RunnerTheme);
                                  Sfx.Play(JumpSfx);
                                  i16 frame = Animation.Frame(PlayerRun, 0);
                              }
                              """;

        Assert.NotEmpty(GbCompiler.CompileSource(source, baseDirectory));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory));
    }

    private static PreparedTargetProgram Prepare(
        string source,
        TargetIntrinsicCatalog intrinsics,
        RetroSharp.Sdk.CompilerModel.Target2DCapabilities capabilities) =>
        TargetFrontendPreparation.Prepare(
            new FrontendRequest(source, intrinsics, capabilities)
            {
                // The scene the program declares, which the preparation reads for the camera (#3620).
                BaseDirectory = TestRepository.Path("validation/fixtures/world-activation-cross-target-v1/assets"),
                BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
                PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
            });

    private static string SyntaxString(RetroSharp.Parser.ProgramSyntax program)
    {
        var visitor = new RetroSharp.Parser.PrintNodeVisitor();
        program.Accept(visitor);
        return visitor.ToString();
    }

    private static string ResourceSummary(SdkTypedResourceDeclaration declaration) => declaration switch
    {
        SdkPluginTagClipResourceDeclaration animation => $"{animation.Handle.ResourceId}:{animation.Handle.Name}:{animation.Sprite.Name}:{animation.Tag}",
        SdkPluginMusicAssetResourceDeclaration music => $"{music.Handle.ResourceId}:{music.Handle.Name}:{music.Interpretation.SourceForm}",
        SoundEffectAssetDeclaration soundEffect => $"{soundEffect.Handle.ResourceId}:{soundEffect.Handle.Name}:{soundEffect.DeclaredPath}",
        WorldAssetDeclaration world => $"{world.Handle.ResourceId}:{world.Handle.Name}:{world.DeclaredPath}",
        SdkPluginPaletteResourceDeclaration palette => $"{palette.Handle.ResourceId}:{palette.Handle.Name}:{palette.Descriptor.Slot}:{string.Join(',', palette.Descriptor.Tones)}",
        SdkPluginSpriteAssetResourceDeclaration sprite => $"{sprite.Handle.ResourceId}:{sprite.Handle.Name}:{sprite.Descriptor.DeclaredPath}:{sprite.Descriptor.SourceFrameWidth}:{sprite.Descriptor.SourceFrameHeight}:{sprite.Descriptor.MaxPaletteSlots}",
        _ => throw new InvalidOperationException($"Unknown typed resource descriptor '{declaration.GetType().Name}'."),
    };
}
