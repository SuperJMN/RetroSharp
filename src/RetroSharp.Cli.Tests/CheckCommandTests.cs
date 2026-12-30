namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <c>retrosharp check</c> compiles like a build but leaves the workspace untouched, and its JSON report
/// is what the language server turns into diagnostics.
/// </summary>
public sealed class CheckCommandTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-check-tests-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public void A_project_that_compiles_reports_every_target_and_writes_nothing()
    {
        var project = WriteProject("void Main()\n{\n    u8 x = 1;\n}\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = CliRunner.Run(["check", project], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Equal($"gb: ok{Environment.NewLine}nes: ok{Environment.NewLine}", stdout.ToString());
        Assert.Equal(["game.retrosharp.json", "main.rcs"], workspace.EnumerateFileSystemInfos().Select(entry => entry.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_json_report_carries_each_target_compiler_error()
    {
        var project = WriteProject("void Main()\n{\n    u8 x = foo;\n}\n");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var targets = report.RootElement.GetProperty("targets").EnumerateArray()
            .Select(target => (target.GetProperty("target").GetString(), target.GetProperty("diagnostics")[0].GetProperty("code").GetString()));
        Assert.Equal([("gb", "RS3106"), ("nes", "RS3106")], targets);
        Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("error").ValueKind);
    }

    // An error that is born as a diagnostic reaches the report with its code and the author's exact range, not as text.
    [Fact]
    public void The_json_report_carries_a_diagnostic_with_its_path_and_range()
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "one.rcs"), "void Main() { }\nstruct Foo { u8 a; }\n");
        var two = Path.Combine(workspace.FullName, "two.rcs");
        File.WriteAllText(two, "\nenum Foo { A }\n");
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb"], "sources": ["one.rcs", "two.rcs"], "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": "." }""");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var diagnostic = DiagnosticLocationGuard.Diagnostics(report.RootElement).Single();
        Assert.Equal("RS1009", diagnostic.GetProperty("code").GetString());
        Assert.Equal(two, diagnostic.GetProperty("path").GetString());
        var range = diagnostic.GetProperty("range");
        Assert.Equal((1, 0, 1, 8), (
            range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("start").GetProperty("column").GetInt32(),
            range.GetProperty("end").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("column").GetInt32()));
    }

    [Fact]
    public void The_json_report_places_a_program_error_in_the_compiled_file_without_a_range()
    {
        var source = Path.Combine(workspace.FullName, "main.rcs");
        File.WriteAllText(source, "void Helper() { }\n");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", "--target", "gb", source], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var diagnostic = report.RootElement.GetProperty("targets")[0].GetProperty("diagnostics").EnumerateArray().Single();
        Assert.Equal(("RS1010", source, false), (diagnostic.GetProperty("code").GetString(), diagnostic.GetProperty("path").GetString(), diagnostic.TryGetProperty("range", out var range) && range.ValueKind != JsonValueKind.Null));
    }

    // A target limit on a typed SDK declaration is placed on the author's factory call.
    [Fact]
    public void The_json_report_places_a_palette_slot_beyond_the_target_on_the_factory_call()
    {
        var source = Path.Combine(workspace.FullName, "main.rcs");
        File.WriteAllText(source, "import RetroSharp.Portable2D;\nBackgroundPalette Background = Palette.Background(1, 0, 1, 2, 3);\nvoid Main() { Video.Init(); }\n");
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb"], "sources": ["main.rcs"], "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": "." }""");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var diagnostic = report.RootElement.GetProperty("targets")[0].GetProperty("diagnostics")[0];
        Assert.Equal("RS1602", diagnostic.GetProperty("code").GetString());
        Assert.Equal(source, diagnostic.GetProperty("path").GetString());
        var range = diagnostic.GetProperty("range");
        Assert.Equal((1, 31, 1, 64), (
            range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("start").GetProperty("column").GetInt32(),
            range.GetProperty("end").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("column").GetInt32()));
    }

    // An error of the language frontend, of a target's plan or of a plugin hook (#2535) is placed on the node that causes it, found by `check`.
    [Theory]
    [InlineData("void Main()\n{\n    let speed = 2;\n    speed = 3;\n}\n", "RS3102", "speed")]
    [InlineData("void Main()\n{\n    u8 done = 0;\n    {\n        u8 gone = 1;\n    }\n    done = gone;\n}\n", "RS3101", "gone")]
    [InlineData("import RetroSharp.Portable2D;\nvoid Main()\n{\n    Video.Init();\n    i16 selectedWorld = 0;\n    Scene.BeginActivate(selectedWorld);\n}\n", "RS1402", "selectedWorld")]
    [InlineData("import RetroSharp.Portable2D;\nvoid Main()\n{\n    Video.Init();\n    SpriteAsset b = Sprite.Asset(\"marker.png\");\n    Sprite.Draw(b, 8, 16, 3);\n}\n", "RS1602", "3")]
    [InlineData("import RetroSharp.Portable2D;\nvoid Main()\n{\n    Video.Init();\n    SpriteAsset s = Sprite.Asset(\"missing.png\");\n}\n", "RS1900", "Sprite.Asset(\"missing.png\")")]
    [InlineData("import RetroSharp.Portable2D;\nvoid Main()\n{\n    Video.Init();\n    SpriteAsset s = Sprite.Asset(\"marker.png\", 0, 8);\n}\n", "RS1900", "Sprite.Asset(\"marker.png\", 0, 8)")]
    [InlineData("[intrinsic(\"no_such_intrinsic\")] extern u8 gb_missing(u8 x);\n\nvoid Main()\n{\n    u8 v = gb_missing(1);\n}\n", "RS3103", "[intrinsic(\"no_such_intrinsic\")] extern u8 gb_missing(u8 x);")]
    public void The_json_report_places_an_error_at_the_node_that_causes_it(string source, string code, string located)
    {
        File.Copy(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"), Path.Combine(workspace.FullName, "marker.png"));
        var file = Path.Combine(workspace.FullName, "main.rcs");
        File.WriteAllText(file, source);
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb"], "sources": ["main.rcs"], "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": "." }""");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var diagnostic = report.RootElement.GetProperty("targets")[0].GetProperty("diagnostics")[0];
        AssertLocated(diagnostic, code, file, source, located);
    }

    private static void AssertLocated(JsonElement diagnostic, string code, string file, string source, string located)
    {
        Assert.Equal(code, diagnostic.GetProperty("code").GetString());
        Assert.Equal(file, diagnostic.GetProperty("path").GetString());
        var offset = source.LastIndexOf(located, StringComparison.Ordinal);
        var line = source[..offset].Count(c => c == '\n');
        var column = offset - (source.LastIndexOf('\n', offset) + 1);
        var range = diagnostic.GetProperty("range");
        Assert.Equal((line, column, line, column + located.Length), (
            range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("start").GetProperty("column").GetInt32(),
            range.GetProperty("end").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("column").GetInt32()));
    }

    [Fact]
    public void An_activation_query_without_activation_storage_points_to_the_call() =>
        ReportErrorAt("import RetroSharp.Portable2D;\nvoid Main() { Video.Init(); bool active = Scene.IsActivating(); }\n",
            "Scene.IsActivating()", "RS1700", "Scene.BeginActivate", "gb", "sms", "gg");

    [Theory]
    [InlineData("Scene.Strip(\"absent.png\")", "Scene.Strip")]
    [InlineData("Text.Print()", "Text.Print")]
    [InlineData("Text.Print(0, 1, 2)", "Text.Print")]
    [InlineData("Hud.Print()", "Hud.Print")]
    [InlineData("Game.Run()", "Game.Run")]
    [InlineData("Tilemap.Set(0, 1)", "Tilemap.Set")]
    [InlineData("Tilemap.Fill()", "Tilemap.Fill")]
    public void A_missing_argument_names_the_call_as_written(string call, string name) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Main() {{ Video.Init(); {call}; }}\n",
            call, "RS1205", $"for '{name}'", "nes", "gb", "sms", "gg", "md");

    [Fact]
    public void An_extra_argument_names_the_call_as_written() =>
        ReportErrorAt("import RetroSharp.Portable2D;\nvoid Main() { Video.Init(); Tilemap.Set(0, 1, 2, 3); }",
            "3", "RS1205", "for 'Tilemap.Set'", "gb");

    [Fact]
    public void A_missing_argument_in_a_managed_game_points_to_the_registration() =>
        ReportErrorAt("""
            import RetroSharp.Portable2D;
            struct Demo : IGame {
                void Start() { Camera.Follow(); }
                void Update() {}
                void Draw() {}
            }
            void Main() { Demo game; Game.Run(ref game); }
            """, "Camera.Follow()", "RS1205", "for 'Camera.Follow'", "gb");

    [Theory]
    [InlineData("Game.Run(ref missing)", "ref missing")]
    [InlineData("SpawnLayer(missing, 0, \"actors\", 0, 0)", "missing")]
    public void An_unknown_argument_that_prevents_type_inference_points_to_the_argument(string call, string argument) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Main() {{ {call}; }}",
            argument, "RS3106", "undeclared variable 'missing'", "gb");

    [Fact]
    public void A_print_declared_without_a_sink_points_to_its_call() =>
        ReportErrorAt("""
            import RetroSharp.Portable2D;
            [resource("RetroSharp.Portable2D.TextPrint")] void Write(i16 font, i16 x, i16 y) {}
            void Main() { Write(0, 1, 2); }
            """, "Write(0, 1, 2)", "RS1148", "'Write' has no text", "gb");

    [Theory]
    [InlineData("TextNumber", "Declare 'Write' with 3 parameters")]
    [InlineData("TextCells", "Declare 'Write' with 1 parameter")]
    [InlineData("TextIcon", "'Write' needs a parameter named 'icon'")]
    public void A_malformed_text_part_names_its_own_function(string kind, string message) =>
        ReportErrorAt($$"""
            import RetroSharp.Portable2D;
            void Main() { Write(); }
            [resource("RetroSharp.Portable2D.{{kind}}")] void Write() {}
            """, $"[resource(\"RetroSharp.Portable2D.{kind}\")] void Write() {{}}", "RS1400", message, "gb");

    [Fact]
    public void A_dynamic_print_width_points_to_the_argument() =>
        ReportErrorAt("""
            import RetroSharp.Portable2D;
            void Show(i16 font, i16 x, i16 y, u8 width, [text_sink_args("font", "x", "y")] TextLine text)
            {
                TextLine.__rs_number(width, 10, false);
                Text.Print(font, x, y, text);
            }
            void Main() { u8 size = 3; Show(0, 1, 2, size, "A"); }
            """, "size", "RS1601", "width is not a compile-time constant", "gb");

    [Fact]
    public void A_missing_music_envelope_points_to_the_factory() =>
        ReportErrorAt("import RetroSharp.Portable2D;\nMusicAsset Theme = Music.Asset(\"theme.ogg\");\nvoid Main() { Video.Init(); }",
            "Music.Asset(\"theme.ogg\")", "RS1900", "'theme.ogg' does not exist", "nes", "gb", "sms", "gg", "md");

    [Theory]
    [InlineData("gg", "Camera.AabbOverlaps(0, 0, 8, flags: 9, height: 8)", "9", "'Camera.AabbOverlaps' argument 5 must be between 0 and 7 on Game Gear.")]
    [InlineData("md", "Camera.AabbTiles(0, 0, 8, 8, 9)", "9", "'Camera.AabbTiles' argument 5 must be between 0 and 7 on Mega Drive.")]
    [InlineData("sms", "Scene.AabbTiles(0, 0, 8, 8, 9)", "9", "'Scene.AabbTiles' argument 5 must be between 0 and 7 on Master System.")]
    [InlineData("nes", "Scene.AabbHitTop(0, 0, 8, 256, 1)", "256", "'Scene.AabbHitTop' argument 4 must be between 0 and 255 on NES.")]
    [InlineData("gb", "Scene.TileFlagsAt(256, 0)", "256", "'Scene.TileFlagsAt' argument 1 must be between 0 and 255 on Game Boy.")]
    [InlineData("gg", "Scene.Collect(0, 0, 8, 33, 1)", "33", "'Scene.Collect' argument 4 must be between 1 and 32 on Game Gear.")]
    [InlineData("gg", "Tilemap.Set(3, 28, 1)", "Tilemap.Set(3, 28, 1)", "'Tilemap.Set' argument 2 must be between 0 and 27 on Game Gear.")]
    [InlineData("gg", "Tilemap.Set(3, 28, tile)", "28", "'Tilemap.Set' argument 2 must be between 0 and 27 on Game Gear.")]
    [InlineData("md", "Tilemap.Set(3, tile, 256)", "256", "'Tilemap.Set' argument 3 must be between 0 and 255 on Mega Drive.")]
    public void Operand_ranges_name_the_written_call_and_target(string target, string call, string located, string message) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Main() {{ Video.Init(); u8 tile = 1; {call}; Video.WaitVBlank(); }}\n",
            located, "RS1602", message, target);

    [Theory]
    [InlineData("Paint(32, 0, 1)", "Paint(32, 0, 1)")]
    [InlineData("Paint(32, 0, tile)", "32")]
    public void A_tile_write_uses_its_declared_name_in_setup_and_at_runtime(string call, string located) =>
        ReportErrorAt($$"""
            import RetroSharp.Portable2D;
            [resource("tilemap_set")] void Paint(i16 x, i16 y, i16 tile) {}
            void Main() { Video.Init(); u8 tile = 1; {{call}}; Video.WaitVBlank(); }
            """, located, "RS1602", "'Paint' argument 1 must be between 0 and 31 on Game Gear.", "gg");

    [Theory]
    [InlineData("Scene.Column(0, 1);", "Scene.Column(1, 1, 1)", "'Scene.Column' on Game Gear needs 1 tile per column")]
    [InlineData("Scene.Flags(0, 1);", "Scene.Flags(1, 1, 1)", "'Scene.Flags' on Game Gear needs 1 flag per column")]
    [InlineData("Scene.Column(0, 1, 1); Scene.Flags(0, 1);", "Scene.Map(1, 0, 2)", "'Scene.Map' argument 3 on Game Gear exceeds the 1 row of declared flags")]
    public void Scene_dimensions_name_the_mismatched_declaration(string setup, string call, string message) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Main() {{ Video.Init(); {setup} {call}; }}\n",
            call, "RS1600", message, "gg");

    [Theory]
    [InlineData("Sprite.Draw(Marker, 8, 5, 256)", "256", "'Sprite.Draw' argument 4 must be between 0 and 255 on Game Gear.")]
    [InlineData("Sprite.DrawWorld(Marker, 8, 5, 2)", "2", "'Sprite.DrawWorld' argument 4 asks for frame 2 of sprite 'Marker', which has 1 frame on Game Gear. Use frame 0.")]
    public void A_sprite_frame_out_of_range_points_to_the_frame_in_the_draw(string call, string located, string message)
    {
        File.Copy(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"), Path.Combine(workspace.FullName, "marker.png"));
        ReportErrorAt($$"""
            import RetroSharp.Portable2D;
            SpriteAsset Marker = Sprite.Asset("marker.png");
            void Main() { Video.Init(); {{call}}; }
            """, located, "RS1602", message, "gg");
    }

    [Theory]
    [InlineData("StartView(0, 11, 2)", "0", "'StartView' argument 1 must be 1 on Game Boy.")]
    [InlineData("StartView(1, 32, 2)", "32", "'StartView' argument 2 must be between 0 and 31 on Game Boy.")]
    [InlineData("StartView(1, 11, 5)", "5", "'StartView' argument 3 must be between 1 and 2 on Game Boy.")]
    public void A_camera_band_names_the_authors_extern(string call, string located, string message) =>
        ReportErrorAt($$"""
            import RetroSharp.Portable2D;
            [intrinsic("RetroSharp.Portable2D.CameraInit")] extern void StartView(i16 width, i16 row, i16 height);
            void Main() { Video.Init(); Scene.Column(0, 0, 4); Scene.Map(1, 11, 2); {{call}}; }
            """, located, "RS1602", message, "gb");

    [Fact]
    public void A_palette_limit_names_the_authors_declaration() =>
        ReportErrorAt("""
            import RetroSharp.Portable2D;
            [resource("palette_sprite")] void Ink(i16 slot, i16 a, i16 b, i16 c, i16 d) {}
            void Main() { Video.Init(); Ink(7, 0, 1, 2, 3); }
            """, "Ink(7, 0, 1, 2, 3)", "RS1602", "'Ink' argument 1 must be between 0 and 3 on Game Gear.", "gg");

    [Fact]
    public void A_tile_kind_names_the_authors_extern() =>
        ReportErrorAt("""
            import RetroSharp.Portable2D;
            enum TileKind { None, Coin }
            [intrinsic("RetroSharp.Portable2D.WorldCollect")] extern u8 Pick(i16 x, i16 y, i16 width, i16 height, i16 kind);
            void Main() { Video.Init(); Pick(0, 0, 8, 8, 3); }
            """, "3", "RS1602", "'Pick' argument 5 on Game Gear cannot use kind 3. Use TileKind.Coin (1).", "gg");

    [Theory]
    [InlineData("v", "RS1402", "cannot use runtime local 'v'")]
    [InlineData("5", "RS1600", "needs a compile-time asset")]
    public void A_music_call_points_to_the_argument_that_is_not_an_asset(string argument, string code, string reason) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Main() {{ Video.Init(); u8 v = 1; Music.Play({argument}); }}\n",
            argument, code, $"Music.Play argument 1 {reason}. Pass the name of a declared MusicAsset.", "gg");

    [Theory]
    [InlineData("", "Camera.SetPosition(8, 0)", "Camera.SetPosition needs a scene. Load one with Scene.Load")]
    [InlineData("", "Camera.SetY(8)", "Camera.SetY needs a scene. Load one with Scene.Load")]
    [InlineData("", "Camera.VerticalScrollMax()", "Camera.VerticalScrollMax needs a scene. Load one with Scene.Load.")]
    [InlineData("", "Camera.AabbOverlaps(0, 0, 8, 8, 1)", "Camera.AabbOverlaps reads tiles of a scene")]
    [InlineData("", "Scene.AabbTiles(0, 0, 8, 8, 1)", "Scene.AabbTiles reads tiles of a scene")]
    [InlineData("TileTouch touch = Scene.TouchTiles(0, 0, 16, 16);", "touch.Next()", "TileTouch.Next reads tiles of a scene")]
    [InlineData("return; bool ok =", "Scene.SetTile(0, 0, \"sky\")", "Tiled map")]
    [InlineData("", "Scene.AdvanceActivation()", "SceneAsset")]
    public void Every_target_places_an_operation_error_on_the_call(string setup, string call, string advice) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Main()\n{{\n    Video.Init();\n    {setup}\n    {call};\n}}\n",
            call, "RS1700", advice, "gb", "nes", "sms", "gg", "md");

    // A scene call that cannot be read is no reason to say that the program has no scene.
    [Theory]
    [InlineData("Scene.Load()", "Video.WaitVBlank()", "got 0", "gb", "nes", "sms", "gg", "md")]
    [InlineData("Scene.Load()", "Camera.Init(0, 0, 0)", "got 0", "gb", "nes", "sms", "gg", "md")]
    [InlineData("Scene.Load(\"a.tmj\", 1)", "Camera.Init(0, 0, 0)", "got 2", "gb", "nes", "sms", "gg", "md")]
    [InlineData("Scene.Load()", "Scene.TileFlagsAt(0, 0)", "got 0", "gb", "nes", "sms", "gg", "md")]
    [InlineData("Scene.Load()", "Scene.SetTile(0, 0, \"sky\")", "got 0", "gb", "nes", "sms", "gg", "md")]
    [InlineData("Scene.Load()", "u16 width = Scene.Width()", "got 0", "gb", "nes", "sms", "gg", "md")]
    [InlineData("Scene.Column()", "Camera.Init(0, 0, 0)", "at least one tile", "gb", "nes", "sms", "gg")]
    [InlineData("Scene.Flags()", "Camera.Init(0, 0, 0)", "at least one flag value", "gb", "nes", "sms", "gg")]
    public void An_incomplete_scene_call_is_reported_before_a_call_that_needs_the_scene(
        string call, string needsScene, string advice, params string[] targets) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Main()\n{{\n    Video.Init();\n    {call};\n    {needsScene};\n}}\n",
            call, "RS1600", advice, targets);

    [Theory]
    [InlineData("Scene.Load()", "'Scene.Load' expects 1 arguments, got 0.", "gb", "nes", "sms", "gg", "md")]
    [InlineData("Scene.Column()", "'Scene.Column' expects an index and at least one tile.", "gb", "nes", "sms", "gg")]
    public void An_incomplete_scene_call_is_reported_before_a_follow_that_needs_the_scene(string call, string message, params string[] targets) =>
        ReportErrorAt($$"""
            import RetroSharp.Portable2D;
            struct Runner : ICameraTarget {
                i16 x;
                pure i16 X() => x;
                pure i16 Y() => 0;
                pure i16 Width() => 16;
                pure i16 Height() => 16;
            }
            struct Demo : IGame {
                Runner runner;
                void Start() { {{call}}; Camera.Follow(runner); }
                void Update() {}
                void Draw() {}
            }
            void Main() { Demo game; Game.Run(ref game); }
            """, call, "RS1600", message, targets);

    [Fact]
    public void A_column_with_a_run_time_tile_is_reported_before_a_camera_that_needs_the_scene() =>
        ReportErrorAt("import RetroSharp.Portable2D;\nvoid Main() { Video.Init(); u8 tile = 1; Scene.Column(0, tile); Camera.Init(0, 0, 0); }\n",
            "tile", "RS1601", "'Scene.Column' argument 2", "gb", "nes", "sms", "gg");

    [Theory]
    [InlineData("=> Scene.Column();", "Scene.Column()", "at least one tile")]
    [InlineData("{ return Scene.Flags(); }", "Scene.Flags()", "at least one flag value")]
    public void An_incomplete_scene_call_a_helper_returns_is_reported_at_the_call(string body, string call, string advice) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Go() {body}\nvoid Main() {{ Video.Init(); Go(); }}\n",
            call, "RS1600", advice, "gb", "nes", "sms", "gg");

    [Fact]
    public void An_incomplete_scene_call_of_a_text_sink_is_reported_at_the_call() =>
        ReportErrorAt("""
            import RetroSharp.Portable2D;
            [text_sink] struct Sink { u8 a; void Begin() { Scene.Column(); } void Text(string s) { } }
            void Show(Sink s) { }
            void Main() { Video.Init(); Show($"hello"); }
            """, "Scene.Column()", "RS1600", "at least one tile", "gb", "nes", "sms", "gg");

    // Only gb's function is a scene column, whichever the program writes first.
    [Theory]
    [InlineData(Column, Plain)]
    [InlineData(Plain, Column)]
    public void An_incomplete_scene_call_is_judged_by_the_function_its_target_calls(string first, string second)
    {
        var source = $"import RetroSharp.Portable2D;\n{first}\n{second}\nvoid Main() {{ Video.Init(); Tint(0); }}\n";

        ReportErrorAt(source, "Tint(0)", "RS1600", "at least one tile", "gb");
        CheckProgram(source, "nes");
    }

    private const string Column = "[target(\"gb\")] [resource(\"world_column\")] void Tint(i16 i) { }";
    private const string Plain = "[target(\"nes\")] void Tint(i16 i) { }";

    [Fact]
    public void An_incomplete_scene_call_of_another_target_is_not_this_builds_error() =>
        CheckProgram("""
            import RetroSharp.Portable2D;
            [target("gb")] void Load() { Scene.Load(); }
            [target("nes")] void Load() { }
            void Main() { Video.Init(); Load(); }
            """, "nes");

    [Theory]
    [InlineData("if (1 == 2) { Scene.Column(); }")]
    [InlineData("Zero.Tint(5);")]
    public void A_scene_call_left_out_or_given_its_index_as_a_receiver_is_complete(string statement) =>
        CheckProgram($$"""
            import RetroSharp.Portable2D;
            const i16 Zero = 0;
            [resource("world_column")] void Tint(this i16 index, i16 tile) { }
            void Main() { Video.Init(); {{statement}} }
            """, "nes");

    [Theory]
    [InlineData("Tilemap.Set(0, 0, Scene.TileKindAt(0, 0))", "Scene.TileKindAt(0, 0)", "Scene.Load")]
    [InlineData("Tilemap.SetScroll(Scene.TileKindAt(0, 0), 0)", "Scene.TileKindAt(0, 0)", "Scene.Load")]
    [InlineData("Tilemap.Set(0, 0, Camera.VerticalScrollMax())", "Camera.VerticalScrollMax()", "Load one with Scene.Load.")]
    [InlineData("Tilemap.Set(0, 0, Scene.SetTile(0, 0, \"sky\") ? 1 : 0)", "Scene.SetTile(0, 0, \"sky\")", "Tiled map")]
    [InlineData("Tilemap.Set(0, 0, Scene.AdvanceActivation() ? 1 : 0)", "Scene.AdvanceActivation()", "SceneAsset")]
    public void A_query_in_a_statement_argument_points_to_the_inner_call(string statement, string query, string advice) =>
        ReportErrorAt($"import RetroSharp.Portable2D;\nvoid Main() {{ Video.Init(); {statement}; Video.WaitVBlank(); }}\n",
            query, "RS1700", advice, "gb", "nes", "sms", "gg", "md");

    [Fact]
    public void A_collect_in_a_tile_write_needs_a_scene() =>
        ReportErrorAt("""
            import RetroSharp.Portable2D;
            enum TileKind { None, Coin }
            void Main()
            {
                Video.Init();
                Tilemap.Set(0, 0, Scene.Collect(0, 0, 8, 8, TileKind.Coin));
                Video.WaitVBlank();
            }
            """, "Scene.Collect(0, 0, 8, 8, TileKind.Coin)", "RS1700", "Tiled map", "gb", "nes", "sms", "gg", "md");

    [Fact]
    public void A_query_in_a_discarded_helper_arm_needs_no_scene() =>
        CheckProgram("""
            import RetroSharp.Portable2D;
            void Query(bool enabled) { if (enabled) { bool ok = Scene.AabbTiles(0, 0, 8, 8, 1); } }
            void Main() { Video.Init(); Query(false); Video.WaitVBlank(); }
            """, "gb", "nes", "sms", "gg", "md");

    [Fact]
    public void A_move_in_a_discarded_helper_arm_needs_no_scene() =>
        CheckProgram("""
            import RetroSharp.Portable2D;
            void Move(bool enabled) { if (enabled) { Camera.SetPosition(0, 0); } }
            void Main() { Video.Init(); Move(false); Video.WaitVBlank(); }
            """, "gb", "nes", "sms", "gg", "md");

    [Theory]
    [InlineData("", "")]
    [InlineData("Scene.Column(0, 1, 2); Scene.Map(1, 0, 2);", "")]
    [InlineData("", "i16 x = Camera.X(); i16 y = Camera.Y();")]
    public void A_discarded_vertical_move_needs_no_camera_stream(string setup, string reads) =>
        CheckProgram($$"""
            import RetroSharp.Portable2D;
            void Move(bool enabled) { if (enabled) { Camera.SetPosition(0, 5); } }
            void Main() { Video.Init(); {{setup}} Move(false); {{reads}} Video.WaitVBlank(); }
            """, "gb", "nes");

    [Fact]
    public void A_query_in_a_discarded_write_needs_no_activation_storage() =>
        CheckProgram("""
            import RetroSharp.Portable2D;
            void Main() { Video.Init(); return; Tilemap.Set(0, 0, Scene.AdvanceActivation() ? 1 : 0); }
            """, "gb", "sms", "gg", "md");

    [Fact]
    public void A_storage_transfer_uses_the_written_generic_extern_name() =>
        ReportErrorAt("""
            struct Pair { u8 first; u8 second; }
            [intrinsic("battery_ram_out")] extern void CopyToSave<T>(u16 at, T storage);
            void Main() { Pair pair; u16 spot = 4; CopyToSave(spot, pair); }
            """, "spot", "RS1601", "CopyToSave argument 1 is not a compile-time constant integer.", "md");

    [Fact]
    public void A_rom_read_uses_the_written_extern_name() =>
        ReportErrorAt("""
            [intrinsic("bank_read")] pure extern u8 ReadPayload(string table, u16 offset);
            void Main() { u8 first = ReadPayload("missing", 0); }
            """, "\"missing\"", "RS3104", "ReadPayload argument 1 names ROM data table 'missing'", "md");

    [Fact]
    public void A_rejected_constant_operand_suggests_a_value_in_the_written_position() =>
        ReportErrorAt("""
            import RetroSharp.Portable2D;
            [intrinsic("RetroSharp.Portable2D.CameraInit")] extern void StartView(i16 width, i16 row, i16 height);
            void Main()
            {
                Video.Init();
                Scene.Column(0, 0, 4);
                Scene.Map(1, 11, 2);
                StartView(1, row: 11, height: 1);
            }
            """, "row: 11", "RS1601", "StartView argument 2 requires a compile-time constant integer. Pass a literal or a constant expression in this position without a parameter name.", "gb");

    [Theory]
    [InlineData("gb", "", "Scene.RepeatVertically()", "Scene height (42 rows) must be between 1 and 32 on Game Boy.")]
    [InlineData("gb", "Camera.Init(1, 0, 1);", "Scene.RepeatVertically()", "Scene height (42 rows) must be between 1 and 32 on Game Boy.")]
    [InlineData("nes", "", "Scene.RepeatVertically()", "Scene height (42 rows) must be between 1 and 30 on NES.")]
    [InlineData("nes", "Camera.Init(1, 0, 1);", "Scene.RepeatVertically()", "Scene height (42 rows) must be between 1 and 30 on NES.")]
    [InlineData("gb", "Camera.Init(2, 0, 1);", "2", "'Camera.Init' argument 1 must be 1 on Game Boy.")]
    public void A_repeating_scene_supplies_the_camera_rows_but_keeps_the_written_width(
        string target, string setup, string location, string message)
    {
        var rows = string.Join(", ", Enumerable.Repeat(0, 42));
        ReportErrorAt($$"""
            import RetroSharp.Portable2D;
            void Main()
            {
                Video.Init();
                Scene.Column(0, {{rows}});
                Scene.Map(1, 0, 42);
                Scene.RepeatVertically();
                {{setup}}
                Camera.SetX(1);
                Video.WaitVBlank();
            }
            """, location, "RS1602", message, target);
    }

    [Theory]
    [InlineData("", null, "Scene height (60 rows) must be between 1 and 32 on Game Boy.")]
    [InlineData("Camera.Init(1, 0, 1);", null, "Scene height (60 rows) must be between 1 and 32 on Game Boy.")]
    [InlineData("Camera.Init(1, 32, 1);", "32", "'Camera.Init' argument 2 must be between 0 and 31 on Game Boy.")]
    public void The_tallest_activated_scene_supplies_the_camera_height_after_checking_the_written_band(
        string setup, string? operand, string message)
    {
        var maps = TestRepository.Directory("samples/top-down-rooms/assets/maps").Replace('\\', '/');
        var tower = $"Scene.Load(\"{maps}/tower.tmj\")";
        ReportErrorAt($$"""
            import RetroSharp.Portable2D;
            enum TileKind { None, Chest, Bush, Heart, Gem }
            SceneAsset Tower = {{tower}};
            SceneAsset Hall = Scene.Load("{{maps}}/hall.tmj");
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Hall);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                {{setup}}
                Camera.SetX(1);
                Camera.Apply();
                Video.WaitVBlank();
            }
            """, operand ?? tower, "RS1602", message, "gb");
    }

    [Fact]
    public void A_query_in_a_tile_write_uses_the_declared_scene()
    {
        var path = TestRepository.File("samples/shared/tiled-triggers/room-a.tmj").Replace('\\', '/');
        var source = $$"""
            import RetroSharp.Portable2D;
            SceneAsset Room = Scene.Load("{{path}}");
            void Main()
            {
                Video.Init();
                Tilemap.Set(0, 0, Scene.IsActive(Room) ? 1 : 0);
                Video.WaitVBlank();
            }
            """;

        CheckProgram(source, "gb", "nes", "sms", "gg");
        ReportErrorAt(source, "Tilemap.Set(0, 0, Scene.IsActive(Room) ? 1 : 0)", "RS3402", "Scene.SetTile", "md");
    }

    private void CheckProgram(string source, params string[] targets)
    {
        var project = WriteTargetProject(source, targets);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = CliRunner.Run(["check", project], stdout, stderr);
        Assert.True(exitCode == 0, stderr.ToString());
    }

    [Fact]
    public void An_offset_too_large_for_a_sprite_piece_points_to_the_draw()
    {
        TestPng.Write(Path.Combine(workspace.FullName, "tower.png"), 8, 272, (_, _) => ((byte)40, (byte)120, (byte)60, (byte)255));
        const string source = """
            import RetroSharp.Portable2D;
            SpriteAsset Tower = Sprite.Asset("tower.png", 8, 272);
            void Main()
            {
                Video.Init();
                Sprite.Draw(Tower, 24, 8, 0);
            }
            """;

        ReportErrorAt(source, "Sprite.Draw(Tower, 24, 8, 0)", "RS1700", "smaller", "gb", "nes", "sms", "gg", "md");
    }

    [Fact]
    public void A_hit_top_narrowed_through_a_helper_points_to_the_query()
    {
        const string query = "Scene.AabbHitTop(0, 248, 8, 8, 1)";
        var source = $$"""
            import RetroSharp.Portable2D;
            i16 Top() { return {{query}}; }
            void Main()
            {
                Video.Init();
                Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(0, 33))}});
                Scene.Map(32, 0, 33);
                Camera.SetPosition(0, 1);
                u8 hit = (u8)Top();
            }
            """;

        ReportErrorAt(source, query, "RS1700", "i16", "gb", "nes", "sms", "gg");
    }

    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_scene_too_tall_to_scroll_points_to_the_vertical_move_and_names_the_target(string target)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            void Main()
            {
                Video.Init();
                Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(0, 257))}});
                Scene.Map(1, 0, 257);
                Camera.SetX(1);
                Camera.SetPosition(0, 8);
                Camera.Apply();
            }
            """;

        ReportErrorAt(source, "Camera.SetPosition(0, 8)", "RS1700", $"Target '{target}'", target);
    }

    private string WriteTargetProject(string source, string[] targets)
    {
        var file = Path.Combine(workspace.FullName, "main.rcs");
        File.WriteAllText(file, source);
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, JsonSerializer.Serialize(new { targets, sources = new[] { "main.rcs" } }));
        return project;
    }

    private void ReportErrorAt(string source, string call, string code, string advice, params string[] targets)
    {
        var project = WriteTargetProject(source, targets);
        var file = Path.Combine(workspace.FullName, "main.rcs");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var results = report.RootElement.GetProperty("targets");
        Assert.Equal(targets.Length, results.GetArrayLength());
        Assert.All(results.EnumerateArray(), result =>
        {
            var diagnostic = Assert.Single(result.GetProperty("diagnostics").EnumerateArray());
            AssertLocated(diagnostic, code, file, source, call);
            Assert.Contains(advice, diagnostic.GetProperty("message").GetString(), StringComparison.Ordinal);
        });
    }

    // An error in a resource file is placed on the file and carries a note at the declaration that names it, which is what the
    // author reads in the report, the build output and the editor alike.
    [Fact]
    public void The_json_report_places_a_resource_error_in_its_file_with_a_note_at_the_declaration()
    {
        var source = "import RetroSharp.Portable2D;\nSceneAsset Stage = Scene.Load(\"stage.tmj\");\nvoid Main() { Video.Init(); }\n";
        var map = Path.Combine(workspace.FullName, "stage.tmj");
        File.WriteAllText(map, """{ "type": "map", "orientation": "orthogonal", "infinite": false, "width": 1, "height": 1, "tilewidth": 8, "tileheight": 8, "layers": [] }""");
        var file = Path.Combine(workspace.FullName, "main.rcs");
        File.WriteAllText(file, source);
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb"], "sources": ["main.rcs"], "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": "." }""");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var diagnostic = report.RootElement.GetProperty("targets")[0].GetProperty("diagnostics")[0];
        Assert.Equal("RS3301", diagnostic.GetProperty("code").GetString());
        Assert.Equal(map, diagnostic.GetProperty("path").GetString());
        var note = diagnostic.GetProperty("notes").EnumerateArray().Single();
        Assert.Equal(file, note.GetProperty("path").GetString());
        Assert.Equal("resource 'Stage' declared here", note.GetProperty("message").GetString());
        var start = note.GetProperty("range").GetProperty("start");
        Assert.Equal((1, 0), (start.GetProperty("line").GetInt32(), start.GetProperty("column").GetInt32()));
    }

    // An error of the manifest reaches the report as a diagnostic located in the manifest, which is how the language server shows it.
    [Fact]
    public void The_json_report_carries_a_manifest_error_at_its_place_in_the_manifest()
    {
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, "{ /* é */ \"Target\": \"gb\", \"Sources\": [ \"main.rcs\", \"gone.rcs\" ] }");
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), "void Main() { }\n");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var diagnostic = DiagnosticLocationGuard.Diagnostics(report.RootElement).Single();
        Assert.Equal("RS3002", diagnostic.GetProperty("code").GetString());
        Assert.Equal(project, diagnostic.GetProperty("path").GetString());
        var range = diagnostic.GetProperty("range");
        Assert.Equal((0, 51, 0, 61), (
            range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("start").GetProperty("column").GetInt32(),
            range.GetProperty("end").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("column").GetInt32()));
    }

    // A build prints a compile error that carries its place at that place, not where the quoted names are found.
    [Fact]
    public void A_build_prints_a_diagnostic_where_the_compiler_placed_it()
    {
        var source = Path.Combine(workspace.FullName, "main.rcs");
        File.WriteAllText(source, "void Main() { }\nstatic class Bag { u8 count; }\n");
        var stderr = new StringWriter();

        var exitCode = CliRunner.Run(["--target", "gb", "--capacity-report", source], new StringWriter(), stderr);

        // The cause comes first, before the note that no capacity report was written.
        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:2:1: error: Static class 'Bag' may only declare const members", DiagnosticLocationGuard.WithoutCodes(stderr.ToString()), StringComparison.Ordinal);
        Assert.Contains("No capacity report: the build failed.", stderr.ToString(), StringComparison.Ordinal);
    }

    // A syntax error in a library's own source is a diagnostic at that file, for the report and for a build alike.
    [Fact]
    public void A_syntax_error_in_a_local_library_is_reported_at_its_file()
    {
        var library = Directory.CreateDirectory(Path.Combine(workspace.FullName, "acme")).FullName;
        File.WriteAllText(Path.Combine(library, "retrosharp-library.json"), "{ \"import\": \"Acme\", \"sources\": [\"acme.rcs\"] }");
        var acme = Path.Combine(library, "acme.rcs");
        File.WriteAllText(acme, "struct Acme\n{\n    u8 a = ;\n}\n");
        var source = Path.Combine(workspace.FullName, "main.rcs");
        File.WriteAllText(source, "import Acme;\nvoid Main() { }\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var json = CliRunner.Run(["check", "--json", "--target", "gb", "--no-default-libraries", "--lib-path", library, source], stdout, new StringWriter());
        var build = CliRunner.Run(["--target", "gb", "--no-default-libraries", "--lib-path", library, source], new StringWriter(), stderr);

        Assert.Equal(1, json);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var target = report.RootElement.GetProperty("targets").EnumerateArray().Single();
        Assert.Equal(0, target.GetProperty("errors").GetArrayLength());
        var diagnostic = target.GetProperty("diagnostics").EnumerateArray().Single();
        Assert.Equal("RS1001", diagnostic.GetProperty("code").GetString());
        Assert.Equal(acme, diagnostic.GetProperty("path").GetString());
        Assert.Equal((2, 9), (
            diagnostic.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(),
            diagnostic.GetProperty("range").GetProperty("start").GetProperty("column").GetInt32()));
        Assert.Equal(1, build);
        Assert.StartsWith($"{acme}:3:10: error: ", DiagnosticLocationGuard.WithoutCodes(stderr.ToString()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("p = { x: 1 };", "write 'target = T { ... };'")]
    [InlineData("p += P { x: 1 };", "is not an expression")]
    [InlineData("u8 q = Id(P { x: 1 });", "is not an expression")]
    public void A_struct_initializer_written_where_none_fits_says_what_to_write_instead(string statement, string advice)
    {
        var project = WriteProject("struct P { u8 x; }\nu8 Id(P p) { return 0; }\nvoid Main()\n{\n    P p;\n    " + statement + "\n}\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = CliRunner.Run(["check", project], stdout, stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains(advice, stdout + stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Output_options_are_rejected_because_check_writes_nothing()
    {
        var project = WriteProject("void Main() { }");
        var stderr = new StringWriter();

        var exitCode = CliRunner.Run(["check", project, "--out", Path.Combine(workspace.FullName, "game.gb")], new StringWriter(), stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("check writes no outputs", stderr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("import RetroSharp.Portable2D;", "")]
    [InlineData("using RetroSharp.Portable2D;\nimport RetroSharp.Portable2D;", "")]
    [InlineData("import RetroSharp.Portable2D;", "using RetroSharp.Portable2D;")]
    public void The_order_of_sources_does_not_change_the_program_that_compiles(string mainHeader, string tilesHeader)
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "tiles.rcs"), tilesHeader + "\nconst byte Wall = 3;\nconst byte Floor = 1;\n");
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), mainHeader + "\n\nvoid Main()\n{\n    u8 tile = Wall + Floor;\n}\n");
        var roms = new List<byte[]>();

        foreach (var sources in new[] { """["tiles.rcs", "main.rcs"]""", """["main.rcs", "tiles.rcs"]""" })
        {
            var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
            var rom = Path.Combine(workspace.FullName, $"game{roms.Count}.gb");
            File.WriteAllText(project, $$"""{ "targets": ["gb"], "sources": {{sources}} }""");
            var stderr = new StringWriter();

            var exitCode = CliRunner.Run([project, "--target", "gb", "--out", rom], new StringWriter(), stderr);

            Assert.True(exitCode == 0, stderr.ToString());
            roms.Add(File.ReadAllBytes(rom));
        }

        Assert.Equal(roms[0], roms[1]);
    }

    [Fact]
    public void A_later_physical_source_that_uses_a_namespace_before_its_import_compiles()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "level"));
        File.WriteAllText(Path.Combine(workspace.FullName, "src", "level", "tiles.rcs"), "const byte Wall = 3;\n");
        File.WriteAllText(Path.Combine(workspace.FullName, "src", "main.rcs"), "using Game.Level;\nimport RetroSharp.Portable2D;\n\nvoid Main()\n{\n    u8 tile = Wall;\n}\n");
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/level/tiles.rcs", "src/main.rcs"] }""");
        var stderr = new StringWriter();

        var exitCode = CliRunner.Run(["check", project], new StringWriter(), stderr);

        Assert.True(exitCode == 0, stderr.ToString());
    }

    [Fact]
    public void A_reserved_NES_attribute_has_its_own_range_in_the_report()
    {
        var source = Path.Combine(workspace.FullName, "bad.rcs");
        File.WriteAllText(source, "[target(\"nes\")]\n  [__rs_nes_probe]\nvoid Main() { }\n");
        var stdout = new StringWriter();

        var exitCode = CliRunner.Run(["check", "--json", "--target", "nes", source], stdout, new StringWriter());

        Assert.Equal(1, exitCode);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var diagnostic = Assert.Single(DiagnosticLocationGuard.Diagnostics(report.RootElement));
        Assert.Equal("RS1014", diagnostic.GetProperty("code").GetString());
        Assert.Equal(source, diagnostic.GetProperty("path").GetString());
        var range = diagnostic.GetProperty("range");
        Assert.Equal((1, 2, 1, 18), (
            range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("start").GetProperty("column").GetInt32(),
            range.GetProperty("end").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("column").GetInt32()));
    }

    // A syntax error is a diagnostic at its file and range in the report, whether the project's sources are composed by
    // concatenation or into physical namespaces, and whether the parser or the lexer (a stray '$') finds it; a build
    // prints it at that place; so does a project with an SDK library, whose merge the compiler's own parse does not map back.
    [Theory]
    [InlineData("", "    byte tile = ;", 16)]
    [InlineData("", "    byte tile = 1;$", 18)]
    [InlineData(""", "libraries": ["RetroSharp.Portable2D"] """, "    byte tile = ;", 16)]
    [InlineData(""", "libraries": ["RetroSharp.Portable2D"] """, "    Camera.Follow(player, ;", 26)]
    [InlineData(""", "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": "." """, "    byte tile = ;", 16)]
    [InlineData(""", "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": "." """, "    byte tile = 1;$", 18)]
    public void A_syntax_error_in_a_later_source_is_a_diagnostic_at_that_file_and_line(string composition, string statement, int column)
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "tiles.rcs"), "const byte Wall = 3;\n");
        var main = Path.Combine(workspace.FullName, "main.rcs");
        File.WriteAllText(main, $"void Main()\n{{\n{statement}\n}}\n");
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, $$"""{ "targets": ["gb"], "sources": ["tiles.rcs", "main.rcs"]{{composition}} }""");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var json = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());
        var build = CliRunner.Run([project], new StringWriter(), stderr);

        Assert.Equal(1, json);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("error").ValueKind);
        var diagnostic = DiagnosticLocationGuard.Diagnostics(report.RootElement).Single();
        Assert.Equal("RS1001", diagnostic.GetProperty("code").GetString());
        Assert.Equal(main, diagnostic.GetProperty("path").GetString());
        Assert.Equal((2, column), (
            diagnostic.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(),
            diagnostic.GetProperty("range").GetProperty("start").GetProperty("column").GetInt32()));
        Assert.Equal(1, build);
        Assert.StartsWith($"{main}:3:{column + 1}: error: ", DiagnosticLocationGuard.WithoutCodes(stderr.ToString()), StringComparison.Ordinal);
    }

    // Every source is read as written before anything is composed, so the syntax errors of all of them come out, each at
    // its file and line.
    [Fact]
    public void Each_source_with_a_syntax_error_is_reported_in_a_physical_namespace_project()
    {
        var first = Path.Combine(workspace.FullName, "a.rcs");
        var second = Path.Combine(workspace.FullName, "b.rcs");
        File.WriteAllText(first, "void A()\n{\n    byte tile = ;\n}\n");
        File.WriteAllText(second, "void Main()\n{\n\n    byte tile = ;\n}\n");
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb"], "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": ".", "sources": ["a.rcs", "b.rcs"] }""");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var json = CliRunner.Run(["check", "--json", project], stdout, new StringWriter());
        var build = CliRunner.Run([project], new StringWriter(), stderr);

        Assert.Equal(1, json);
        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        Assert.Equal(
            [(first, 2), (second, 3)],
            DiagnosticLocationGuard.Diagnostics(report.RootElement).Select(diagnostic => (diagnostic.GetProperty("path").GetString(), diagnostic.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32())));
        Assert.Equal(1, build);
        var lines = DiagnosticLocationGuard.WithoutCodes(stderr.ToString()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith($"{first}:3:", lines[0], StringComparison.Ordinal);
        Assert.StartsWith($"{second}:4:", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_syntax_error_in_a_source_given_by_a_relative_path_is_reported_by_its_full_path()
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), "void Main()\n{\n    byte tile = ;\n}\n");
        var stdout = new StringWriter();
        var main = Path.Combine(workspace.FullName, "main.rcs");

        CliRunner.Run(["check", "--json", "--target", "gb", Path.GetRelativePath(Directory.GetCurrentDirectory(), main)], stdout, new StringWriter());

        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        Assert.Equal(main, DiagnosticLocationGuard.Diagnostics(report.RootElement).Single().GetProperty("path").GetString());
    }

    [Theory]
    [InlineData("// the game\nimport RetroSharp.Portable2D;\n\n// more\nusing Game;\nvoid Main()\n{\n    Undeclared value;\n}\n", false, 8)]
    [InlineData("// the game\n\nimport RetroSharp.Portable2D;\n// more\nimport RetroSharp.Portable2D;\nvoid Main()\n{\n    Undeclared value;\n}\n", true, 8)]
    public void An_error_in_the_first_source_is_placed_on_the_line_it_has_in_the_file(string main, bool withSecondSource, int line)
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), main);
        File.WriteAllText(Path.Combine(workspace.FullName, "tiles.rcs"), "import RetroSharp.Portable2D;\nconst byte Wall = 3;\n");
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, $$"""{ "targets": ["gb"], "sources": {{(withSecondSource ? """["main.rcs", "tiles.rcs"]""" : """["main.rcs"]""")}} }""");
        var stdout = new StringWriter();

        CliRunner.Run(["check", "--json", project], stdout, new StringWriter());

        using var report = DiagnosticLocationGuard.ParseReport(stdout.ToString());
        var diagnostic = report.RootElement.GetProperty("targets")[0].GetProperty("diagnostics").EnumerateArray().Single();
        Assert.Equal(Path.Combine(workspace.FullName, "main.rcs"), diagnostic.GetProperty("path").GetString());
        Assert.Equal(line - 1, diagnostic.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
    }

    private string WriteProject(string source)
    {
        File.WriteAllText(Path.Combine(workspace.FullName, "main.rcs"), source);
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb", "nes"], "sources": ["main.rcs"] }""");
        return project;
    }
}
