namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

/// <summary>
/// A HUD under a camera that scrolls the map on the NES (#1226) shows through a split of the picture, which takes MMC3,
/// the cycles the build report gives it and a price in the vertical blank, shows name-table cells the scenes leave, and
/// whose interrupt writes the split's scroll in the horizontal blank of the line before the HUD's, once a frame, and whose
/// NMI writes the frame's back (#3990). What samples/scrolling-hud's picture shows is RuntimeTilemapSetCases.ScrollingHudCase's.
/// </summary>
public sealed class NesScrollSplitTests
{
    private const int Mmc3Mapper = 4;

    // The HUD's one row is row 28, above row 29, which a television may crop (#3477): its first line.
    private const int HudLine = 224;

    // samples/scrolling-hud's map takes name-table rows 0 to 39; the HUD's is the first past them that starts a block of 4
    // rows, row 12 of the lower-left name table, whose attribute byte no column of the map writes: 240 + 12 * 8.
    private const int HudScrollY = 336;

    private const string Sample = "samples/scrolling-hud/scrolling-hud.rcs";

    // The sample's split: from the HUD's line, name-table rows 42 and 43.
    private static readonly NesScrollSplit SampleSplit = new(HudLine, 42, 0);

    [Fact]
    public void The_hud_split_takes_mmc3_and_reports_its_line_rows_and_cycles()
    {
        var build = NesSampleProjectBuilds.Build(Sample);
        Assert.Equal(Mmc3Mapper, (build.Rom[6] >> 4) | (build.Rom[7] & 0xF0));
        Assert.Equal("a split of the screen, at screen rows 28 to 28", build.Report.ExtensionSections.Hud().Shown);
        Assert.Contains($"at line {HudLine} shows name-table rows 42 to 43, which the scenes leave, in at most {SampleSplit.FrameCycles} CPU cycles a frame; the build takes MMC3 for it", build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);
    }

    // Scenes within the left name tables' 32 columns leave the right ones, whose rows the split takes from the first,
    // whatever rows the scenes take (#3361); otherwise its rows start at the first block of 4 rows at or past those the
    // scenes take (rows 0, 4, ... 28 of each name table) and those above the split's line, which a camera at Y 0 shows
    // below shorter scenes (#3671), and end by the 60th: a HUD of two rows, from line 224, takes rows 28 and 29 after
    // scenes of 10 rows, fits after scenes of 55 rows, in rows 58 and 59, and not after 59.
    [Theory]
    [InlineData(224, 10, 64, 28, 0)]
    [InlineData(224, 60, 32, 0, 32)]
    [InlineData(232, 40, 64, 42, 0)]
    [InlineData(224, 54, 33, 54, 0)]
    [InlineData(224, 55, 64, 58, 0)]
    [InlineData(224, 59, 64, null, null)]
    public void The_split_takes_the_right_name_tables_or_the_first_block_of_rows_past_the_scenes(int line, int rowsTaken, int columnsTaken, int? nameTableRow, int? nameTableColumn)
    {
        var split = NesScrollSplit.Beside(line, rowsTaken, columnsTaken);
        Assert.Equal((nameTableRow, nameTableColumn), (split?.NameTableRow, split?.NameTableColumn));
    }

    // A scene 10 rows tall, of one tile: a camera that moves horizontally may show all 64 columns, which the seed fills
    // with the scene, so the split takes the rows past the 28 that a camera at Y 0 shows above it (#3671); one that never
    // does shows the left 32, so the seed stops there and the split takes the right name tables (#3361), unless the scene
    // is wider than them, whose columns past 32 its run-time writes still name. A call that sets the X to 0, a literal or
    // not, moves a camera that starts left of a scene narrower than the screen (#3609), as the one description of the
    // camera says (#3620); a call no run reaches moves nothing.
    [Theory]
    [InlineData(8, "SetPosition(x, 0)", "shows name-table rows 28 to 29, which")]
    [InlineData(8, "SetY(x)", "shows name-table rows 0 to 1 of the right name tables, which")]
    [InlineData(8, "SetY(x); if (x == 200) { return; Camera.SetX(x); } Camera.Apply()", "shows name-table rows 0 to 1 of the right name tables, which")]
    [InlineData(8, "SetPosition(0, x)", "shows name-table rows 28 to 29, which")]
    [InlineData(8, "SetPosition(0, 0)", "shows name-table rows 28 to 29, which")]
    [InlineData(40, "SetPosition(0, x)", "shows name-table rows 28 to 29, which")]
    public void The_split_takes_the_right_name_tables_only_under_a_camera_that_never_moves_horizontally_over_narrow_scenes(int width, string position, string rows)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "0123456789LINES");

            void Main()
            {
                Video.Init();
                Scene.Load("map.tmj");
                Hud.Print(Ui, 1, 0, "LINES");
                u8 x = 0;
                while (true) { Video.WaitVBlank(); x += 1; Camera.{{position}}; Camera.Apply(); }
            }
            """;
        var font = TestRepository.File("samples/scrolling-hud/assets/fonts/font.png");
        var directory = CollectiblePrograms.Worlds(font, 8, width, 10, ("map.tmj", Enumerable.Repeat(2, width * 10).ToArray(), null));
        File.Copy(font, Path.Combine(directory, "font.png"), overwrite: true);

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        Assert.Contains(rows, build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);
    }

    // The sample's map with its scene cut to its 30 rows from row 4: its background layer, from the same row, still
    // colors the 36 rows to its end, so the split's rows start past those, at 38.
    [Fact]
    public void A_background_layer_past_the_scene_keeps_its_rows_from_the_split()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-split-slice-");
        try
        {
            var sample = TestRepository.Directory("samples/scrolling-hud");
            var mapsDir = Path.Combine(sample, "assets", "maps");
            var map = JsonNode.Parse(File.ReadAllText(Path.Combine(mapsDir, "scrolling-hud.tmj")))!;
            var properties = map["properties"]!.AsArray();
            properties.Single(property => (string?)property!["name"] == "retrosharpSceneY")!["value"] = 4;
            properties.Single(property => (string?)property!["name"] == "retrosharpSceneHeight")!["value"] = 30;
            var tileset = map["tilesets"]![0]!;
            tileset["source"] = Path.GetFullPath(Path.Combine(mapsDir, (string)tileset["source"]!));
            Directory.CreateDirectory(Path.Combine(directory.FullName, "assets", "maps"));
            Directory.CreateDirectory(Path.Combine(directory.FullName, "assets", "fonts"));
            Directory.CreateDirectory(Path.Combine(directory.FullName, "assets", "icons"));
            File.WriteAllText(Path.Combine(directory.FullName, "assets", "maps", "scrolling-hud.tmj"), map.ToJsonString());
            File.Copy(Path.Combine(sample, "assets", "fonts", "font.png"), Path.Combine(directory.FullName, "assets", "fonts", "font.png"));
            File.Copy(Path.Combine(sample, "assets", "icons", "face.png"), Path.Combine(directory.FullName, "assets", "icons", "face.png"));

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                File.ReadAllText(TestRepository.File(Sample)),
                directory.FullName,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);

            Assert.Contains("shows name-table rows 38 to 39", build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A single short scene whose background layer fills rows 0 to 57 under a one-row HUD (#3701): the split takes rows
    // 58 and 59, and the camera starts centred over the scene's 18 rows all the same, at Y -32, whose lines above row 0
    // the picture hides (#4096).
    [Fact]
    public void A_short_scene_whose_background_layer_fills_to_the_hud_starts_centred()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-split-bg-start-");
        try
        {
            var sample = TestRepository.Directory("samples/scrolling-hud");
            var mapsDir = Path.Combine(sample, "assets", "maps");
            var map = JsonNode.Parse(File.ReadAllText(Path.Combine(mapsDir, "scrolling-hud.tmj")))!;
            var width = (int)map["width"]!;
            map["height"] = 58;
            var properties = map["properties"]!.AsArray();
            properties.Single(property => (string?)property!["name"] == "retrosharpSceneHeight")!["value"] = 18;
            foreach (var layer in map["layers"]!.AsArray())
            {
                if ((string?)layer!["type"] == "tilelayer")
                {
                    var data = layer["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
                    layer["height"] = 58;
                    layer["data"] = new JsonArray([.. Enumerable.Range(0, 58).SelectMany(row => Enumerable.Range(0, width).Select(col => (JsonNode)data[((row % 40) * width) + col]))]);
                }
            }

            var tileset = map["tilesets"]![0]!;
            tileset["source"] = Path.GetFullPath(Path.Combine(mapsDir, (string)tileset["source"]!));
            File.WriteAllText(Path.Combine(directory.FullName, "scrolling-hud.tmj"), map.ToJsonString());
            File.Copy(Path.Combine(sample, "assets", "fonts", "font.png"), Path.Combine(directory.FullName, "font.png"));

            const string source = """
                import RetroSharp.Portable2D;

                FontAsset Ui = Font.Asset("font.png", "0123456789LINES");

                void Main()
                {
                    Video.Init();
                    Scene.Load("scrolling-hud.tmj");
                    Hud.Print(Ui, 1, 0, "LINES");
                    i16 startY = Camera.Y();
                    while (true)
                    {
                        Camera.SetPosition(0, 0);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory.FullName,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.Contains("shows name-table rows 58 to 59", build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);

            var cpu = new NesTestCpu(build.Rom);
            cpu.RunFrames(15);
            var address = build.Report.UserVariables.Single(variable => variable.Name == "startY").Address;
            var startY = (short)(cpu.Ram(address) | (cpu.Ram((ushort)(address + 1)) << 8));
            Assert.Equal(-32, startY);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // The same single short scene with a 58-row background layer under Game.Run + Camera.Follow and a vertical camera
    // placement (#3701): the follow's boot settle ends at the centred start, rendering turns on, Camera.Y stays -32
    // with the lines above row 0 hidden (#4096), and Update keeps stepping.
    [Fact]
    public void A_followed_short_scene_whose_background_layer_fills_to_the_hud_shows_centred()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-split-bg-follow-");
        try
        {
            var sample = TestRepository.Directory("samples/scrolling-hud");
            var mapsDir = Path.Combine(sample, "assets", "maps");
            var map = JsonNode.Parse(File.ReadAllText(Path.Combine(mapsDir, "scrolling-hud.tmj")))!;
            var width = (int)map["width"]!;
            map["height"] = 58;
            var properties = map["properties"]!.AsArray();
            properties.Single(property => (string?)property!["name"] == "retrosharpSceneHeight")!["value"] = 18;
            foreach (var layer in map["layers"]!.AsArray())
            {
                if ((string?)layer!["type"] == "tilelayer")
                {
                    var data = layer["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
                    layer["height"] = 58;
                    layer["data"] = new JsonArray([.. Enumerable.Range(0, 58).SelectMany(row => Enumerable.Range(0, width).Select(col => (JsonNode)data[((row % 40) * width) + col]))]);
                }
            }

            var tileset = map["tilesets"]![0]!;
            tileset["source"] = Path.GetFullPath(Path.Combine(mapsDir, (string)tileset["source"]!));
            File.WriteAllText(Path.Combine(directory.FullName, "scrolling-hud.tmj"), map.ToJsonString());
            File.Copy(Path.Combine(sample, "assets", "fonts", "font.png"), Path.Combine(directory.FullName, "font.png"));

            const string source = """
                import RetroSharp.Portable2D;

                FontAsset Ui = Font.Asset("font.png", "0123456789LINES");
                SceneAsset Room = Scene.Load("scrolling-hud.tmj");

                struct Anchor : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    pure i16 X() => x;
                    pure i16 Y() => y;
                }

                struct FollowSplitGame : IGame
                {
                    Anchor anchor;
                    i16 cameraY;
                    u8 ticks;

                    void Start()
                    {
                        anchor.x = 64;
                        anchor.y = 96;
                        Hud.Print(Ui, 1, 0, "LINES");
                        Camera.Follow(anchor);
                    }

                    void Update()
                    {
                        ticks += 1;
                        cameraY = Camera.Y();
                        if (ticks == 250) { Camera.SetPosition(0, 0); }
                    }

                    void Draw()
                    {
                    }
                }

                void Main()
                {
                    FollowSplitGame game;
                    Game.Run(ref game);
                }
                """;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory.FullName,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.Contains("shows name-table rows 58 to 59", build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);

            var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
            run.RunFrames(40);
            Assert.True(run.DisplayOn, "the followed short scene never turned rendering on");
            Assert.Equal(-32, run.Signed("game.cameraY"));
            AssertBackdropAround(NesUnderTest.Cpu(run), sceneTop: 32, sceneBottom: HudLine);
            Assert.True(run.Byte("game.ticks") > 10, $"Update did not keep stepping (ticks={run.Byte("game.ticks")})");
            run.AssertVideoSafe();
            Assert.Equal(0, run.Resets);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // samples/top-down-rooms with a HUD row and field/tower cut to fit under it (#3716):
    // - with 29-tile (58-row) zones, the HUD split takes rows 58..59 and leaves no blank rows above row 0, and the
    //   18-row hall is centred at Y = -32 all the same, the lines above row 0 hidden (#4096);
    // - with 27-tile (54-row) zones, the HUD split takes rows 54..55 and leaves rows 56..59 blank, and the hall is
    //   centred at Y = -32.
    // In both cases, booting in the hall shows one HUD row at line 224 (none above the room), draws the hero in OAM,
    // keeps Camera.Y at its expected limit at both ends of the room, steps at full speed, and survives Hall -> Field -> Hall.
    [Theory]
    [InlineData(29, -32)]
    [InlineData(27, -32)]
    public void A_short_scene_under_a_hud_shows_one_hud_row_the_hero_and_its_camera_limits(int zoneTiles, int expectedCameraY)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-hud-short-scene-");
        try
        {
            var source = RoomsUnderHud(directory, zoneTiles);
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            var splitRow = zoneTiles * 2;
            Assert.Contains($"shows name-table rows {splitRow} to {splitRow + 1}", build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);

            var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
            var frame = 0;
            while (!run.DisplayOn && frame < 30)
            {
                run.RunFrames(++frame);
            }

            // The first picture already shows only the backdrop above the hall (#4096).
            AssertBackdropAround(NesUnderTest.Cpu(run), sceneTop: -expectedCameraY, sceneBottom: 144 - expectedCameraY);
            run.RunFrames(frame = 30);
            Assert.True(run.DisplayOn, "the hall did not turn rendering on after boot");
            var stepsAt30 = run.Word("game.steps");

            // Complete the 90 idle frames of #3716 and check full-speed stepping (not half-speed 30..32 steps/60 frames).
            run.RunFrames(frame = 90);
            var stepsIn60Frames = run.Word("game.steps") - stepsAt30;
            Assert.True(stepsIn60Frames >= 55, $"expected full-speed stepping in the hall, got {stepsIn60Frames} steps in 60 frames");
            Assert.Equal(expectedCameraY, run.Signed("game.cameraY"));

            AssertShortScenePictureAndHero(run, sceneHeightPixels: 144, expectedCameraY, expectedHeroScreenX: 80, expectedHeroScreenY: 64 - expectedCameraY, sceneLeft: 48, sceneWidth: 160);

            // Walk to the top and bottom walls of the hall: Camera.Y stays at expectedCameraY at both ends (walking up
            // hits the lower limit in both cases; walking down hits the upper limit when expectedCameraY < 0 and guards
            // against a negative maxY at Y = 0).
            void HoldFor(string button, int frames)
            {
                run.Held.Add(button);
                run.RunFrames(frame += frames);
                run.Held.Clear();
            }

            HoldFor("up", 40);
            Assert.Equal(16, run.Word("game.player.y"));
            Assert.Equal(expectedCameraY, run.Signed("game.cameraY"));
            Assert.Contains(run.ShownSprites, sprite => sprite.X == 80 && sprite.Y == 16 - expectedCameraY);

            HoldFor("down", 60);
            Assert.Equal(112, run.Word("game.player.y"));
            Assert.Equal(expectedCameraY, run.Signed("game.cameraY"));
            Assert.Contains(run.ShownSprites, sprite => sprite.X == 80 && sprite.Y == 112 - expectedCameraY);

            // Return to the door row and walk right into the field, then back left into the hall.
            run.Held.Add("up");
            for (var step = 0; run.Word("game.player.y") > 66 && step < 40; step++)
            {
                run.RunFrames(++frame);
            }

            run.Held.Clear();
            run.RunFrames(frame += 4);
            Assert.Equal(64, run.Word("game.player.y"));

            void ThroughDoor(string button, string door)
            {
                run.Held.Add(button);
                var walked = 0;
                while (run.DisplayOn && walked < 240)
                {
                    walked++;
                    run.RunFrames(++frame);
                }

                Assert.False(run.DisplayOn, $"the hero never reached {door}");
                var dark = 0;
                while (!run.DisplayOn && dark <= 20)
                {
                    dark++;
                    run.RunFrames(++frame);
                }

                run.Held.Clear();
                Assert.True(run.DisplayOn, $"the scene behind {door} never turned rendering on after {dark} frames");
                run.RunFrames(frame += 8);
            }

            ThroughDoor("right", "the hall's door to the field");
            var fieldMaxY = (zoneTiles * 16) - HudLine;
            Assert.InRange(run.Signed("game.cameraY"), 1, fieldMaxY);
            var fieldHeroScreenY = run.Word("game.player.y") - run.Signed("game.cameraY");
            Assert.Contains(run.ShownSprites, sprite => sprite.Y == fieldHeroScreenY);
            AssertSingleHudRowAtBottom(NesUnderTest.Cpu(run));

            ThroughDoor("left", "the field's door back to the hall");
            Assert.Equal(expectedCameraY, run.Signed("game.cameraY"));
            var returnHeroScreenX = run.Word("game.player.x") + 48;
            var returnHeroScreenY = run.Word("game.player.y") - expectedCameraY;
            AssertShortScenePictureAndHero(run, sceneHeightPixels: 144, expectedCameraY, returnHeroScreenX, returnHeroScreenY, sceneLeft: 48, sceneWidth: 160);

            run.AssertVideoSafe();
            Assert.Equal(0, run.Resets);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // The game places the camera itself (#4096), which moves 8 pixels a call: over the hall, from its centred start
    // down to Y 0, the picture hides only the lines still above row 0, and at Y 0 none; in the field, a camera placed
    // above its top stops there, not at the hall's start; and back in the hall, its first picture hides the lines above
    // its start again.
    [Fact]
    public void A_camera_placed_over_a_short_scene_under_a_hud_hides_only_the_lines_above_row_zero()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-hud-short-scene-");
        try
        {
            var source = RoomsUnderHud(directory, zoneTiles: 29)
                .Replace("Camera.Follow(player);", "", StringComparison.Ordinal)
                .Replace(
                    "steps += 1;",
                    "steps += 1;\n        if (Input.IsDown(Button.Select)) { Camera.SetPosition(0, 0); }\n        if (Input.WasPressed(Button.B)) { Camera.SetPosition(0, -100); }",
                    StringComparison.Ordinal);
            var run = NesUnderTest.Instance.Run(NesUnderTest.Of(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName)));
            var cpu = NesUnderTest.Cpu(run);
            var frame = 30;
            run.RunFrames(frame);
            Assert.Equal(-32, run.Signed("game.cameraY"));
            AssertBackdropAround(cpu, sceneTop: 32, sceneBottom: 176);

            void Place(int frames, int expectedY)
            {
                run.Held.Add("select");
                run.RunFrames(frame += frames);
                run.Held.Clear();
                run.RunFrames(frame += 2);
                Assert.Equal(expectedY, run.Signed("game.cameraY"));
                AssertBackdropAround(cpu, sceneTop: -expectedY, sceneBottom: 144 - expectedY);
                var backdrop = cpu.PpuVram(0x3F00);
                Assert.True(
                    Enumerable.Range(-expectedY, 8).Any(line => Enumerable.Range(0, 256).Any(x => cpu.BackgroundColor(x, line) != backdrop)),
                    $"the hall's top row does not show at line {-expectedY} under a camera at Y {expectedY}");
                AssertSingleHudRowAtBottom(cpu);
            }

            Place(1, -24);
            Place(10, 0);

            run.Held.Add("right");
            while (run.DisplayOn && frame < 200)
            {
                run.RunFrames(++frame);
            }

            run.Held.Clear();
            run.RunFrames(frame += 30);
            Assert.True(run.DisplayOn, "the hero never reached the field");
            run.Held.Add("b");
            run.RunFrames(++frame);
            run.Held.Clear();
            run.RunFrames(frame += 60);
            Assert.Equal(0, run.Signed("game.cameraY"));

            run.Held.Add("left");
            while (run.DisplayOn && frame < 400)
            {
                run.RunFrames(++frame);
            }

            while (!run.DisplayOn && frame < 430)
            {
                run.RunFrames(++frame);
            }

            run.Held.Clear();
            Assert.True(run.DisplayOn, "the hero never came back to the hall");
            AssertBackdropAround(cpu, sceneTop: 32, sceneBottom: 176);
            run.AssertVideoSafe();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // The top-down rooms sample with a one-row HUD and its zones cropped to zoneTiles cells, which counts its steps and
    // keeps the camera's Y.
    private static string RoomsUnderHud(DirectoryInfo directory, int zoneTiles)
    {
        var sample = TestRepository.Directory("samples/top-down-rooms");
        foreach (var file in Directory.EnumerateFiles(sample, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(directory.FullName, Path.GetRelativePath(sample, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }

        File.Copy(TestRepository.File("samples/scrolling-hud/assets/fonts/font.png"), Path.Combine(directory.FullName, "font.png"));
        CropTilemapRows(Path.Combine(directory.FullName, "assets", "maps", "field.tmj"), zoneTiles);
        CropTilemapRows(Path.Combine(directory.FullName, "assets", "maps", "tower.tmj"), zoneTiles);
        return File.ReadAllText(Path.Combine(sample, "src", "main.rcs"))
            .Replace(
                "SpriteAsset Sword = Sprite.Asset(\"assets/sprites/sword.png\", 16, 16);",
                "SpriteAsset Sword = Sprite.Asset(\"assets/sprites/sword.png\", 16, 16);\nFontAsset Ui = Font.Asset(\"font.png\", \"0123456789LINES\");",
                StringComparison.Ordinal)
            .Replace(
                "Player player;",
                "Player player;\n    i16 cameraY;\n    u16 steps;",
                StringComparison.Ordinal)
            .Replace(
                "Scene.Activate(Hall);",
                "Scene.Activate(Hall);\n        Hud.Print(Ui, 0, 0, \"LI 3\");",
                StringComparison.Ordinal)
            .Replace(
                "bool walking = false;",
                "steps += 1;\n        cameraY = Camera.Y();\n        bool walking = false;",
                StringComparison.Ordinal);
    }

    // A full-width 256x192 (32x24 cells) short room beside a scrolling zone under a one-row HUD (#3716, the #3607 lair
    // shape): both camera limits are -16 (centred), with a 54-row zone (split at 54..55, 4 blank rows left) and with a
    // 58-row zone (split at 58..59, no blank rows left), whose lines above row 0 the picture hides (#4096). Placing the target near the top
    // and near the bottom exercises both the lower and upper vertical limits, and OAM draws the hero at every position.
    [Theory]
    [InlineData(29, -16)]
    [InlineData(27, -16)]
    public void A_full_width_short_scene_under_a_hud_keeps_its_camera_limits_and_sprites(int zoneTiles, int expectedCameraY)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-hud-lair-scene-");
        try
        {
            var sample = TestRepository.Directory("samples/top-down-rooms");
            foreach (var file in Directory.EnumerateFiles(sample, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(directory.FullName, Path.GetRelativePath(sample, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }

            File.Copy(TestRepository.File("samples/scrolling-hud/assets/fonts/font.png"), Path.Combine(directory.FullName, "font.png"));
            CropTilemapRows(Path.Combine(directory.FullName, "assets", "maps", "field.tmj"), zoneTiles);
            ResizeTilemap(Path.Combine(directory.FullName, "assets", "maps", "hall.tmj"), widthTiles: 16, heightTiles: 12);

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Lair = Scene.Load("assets/maps/hall.tmj");
                SceneAsset Field = Scene.Load("assets/maps/field.tmj");
                SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);
                FontAsset Ui = Font.Asset("font.png", "0123456789LINES");
                enum TileKind { None, Chest, Bush, Heart, Gem }

                struct Player : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    pure i16 X() => x;
                    pure i16 Y() => y;
                }

                struct LairGame : IGame
                {
                    Player player;
                    i16 cameraY;
                    u16 steps;

                    void Start()
                    {
                        player.x = 120;
                        player.y = 96;
                        Scene.Activate(Lair);
                        Hud.Print(Ui, 0, 0, "LI 3");
                        Camera.Follow(player);
                    }

                    void Update()
                    {
                        steps += 1;
                        cameraY = Camera.Y();
                    }

                    void Draw()
                    {
                        Sprite.DrawWorld(Hero, player.x, player.y, 0);
                    }
                }

                void Main()
                {
                    LairGame game;
                    Game.Run(ref game);
                }
                """;

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            var splitRow = zoneTiles * 2;
            Assert.Contains($"shows name-table rows {splitRow} to {splitRow + 1}", build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);

            var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
            var frame = 30;
            run.RunFrames(frame);
            Assert.True(run.DisplayOn, "the lair did not turn rendering on after boot");
            var stepsAt30 = run.Word("game.steps");

            run.RunFrames(frame = 90);
            var stepsIn60Frames = run.Word("game.steps") - stepsAt30;
            Assert.True(stepsIn60Frames >= 55, $"expected full-speed stepping in the lair, got {stepsIn60Frames} steps in 60 frames");
            Assert.Equal(expectedCameraY, run.Signed("game.cameraY"));

            AssertShortScenePictureAndHero(run, sceneHeightPixels: 192, expectedCameraY, expectedHeroScreenX: 120, expectedHeroScreenY: 96 - expectedCameraY, sceneLeft: 0, sceneWidth: 256);

            // Target near the top (16 - 56 = -40, using default KeepY top edge Viewport.Height / 4) exercises the lower
            // vertical limit; target near the bottom (160 - 112 = +48, past Viewport.Height / 2) exercises the upper
            // vertical limit. Both must hold Camera.Y at expectedCameraY.
            run.SetWord("game.player.y", 16);
            run.RunFrames(frame += 20);
            Assert.Equal(expectedCameraY, run.Signed("game.cameraY"));
            Assert.Contains(run.ShownSprites, sprite => sprite.X == 120 && sprite.Y == 16 - expectedCameraY);

            run.SetWord("game.player.y", 160);
            run.RunFrames(frame += 20);
            Assert.Equal(expectedCameraY, run.Signed("game.cameraY"));
            Assert.Contains(run.ShownSprites, sprite => sprite.X == 120 && sprite.Y == 160 - expectedCameraY);

            run.AssertVideoSafe();
            Assert.Equal(0, run.Resets);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void AssertShortScenePictureAndHero(
        RetroSharp.TestSupport.ProgramRun run,
        int sceneHeightPixels,
        int expectedCameraY,
        int expectedHeroScreenX,
        int expectedHeroScreenY,
        int sceneLeft,
        int sceneWidth)
    {
        var cpu = NesUnderTest.Cpu(run);
        var sceneTop = -expectedCameraY;
        var sceneBottom = sceneTop + sceneHeightPixels;
        AssertBackdropAround(cpu, sceneTop, sceneBottom);
        var backdrop = cpu.PpuVram(0x3F00);

        Assert.True(
            Enumerable.Range(sceneTop, sceneHeightPixels).Any(line => Enumerable.Range(sceneLeft, sceneWidth).Any(x => cpu.BackgroundColor(x, line) != backdrop)),
            $"the short scene (lines {sceneTop}..{sceneBottom - 1}) shows no background art");

        AssertSingleHudRowAtBottom(cpu);

        // The 16x16 hero renders as four 8x8 OAM entries at (x, y), (x+8, y), (x, y+8), (x+8, y+8).
        var heroSprites = run.ShownSprites
            .Where(sprite => (sprite.X == expectedHeroScreenX || sprite.X == expectedHeroScreenX + 8)
                && (sprite.Y == expectedHeroScreenY || sprite.Y == expectedHeroScreenY + 8))
            .ToArray();
        Assert.Equal(4, heroSprites.Length);
    }

    // The next drawn picture's lines above the HUD outside the scene's show only the backdrop.
    private static void AssertBackdropAround(NesTestCpu cpu, int sceneTop, int sceneBottom)
    {
        cpu.RunUntilScanline(240);
        var backdrop = cpu.PpuVram(0x3F00);
        var marginPixels = (
            from line in Enumerable.Range(0, HudLine)
            where line < sceneTop || line >= sceneBottom
            from x in Enumerable.Range(0, 256)
            where cpu.BackgroundColor(x, line) != backdrop
            select $"{x},{line}").ToArray();
        Assert.True(
            marginPixels.Length == 0,
            $"pixels outside the short scene (lines {sceneTop}..{sceneBottom - 1}) are not the backdrop: {string.Join(' ', marginPixels.Take(8))}");
    }

    private static void AssertSingleHudRowAtBottom(NesTestCpu cpu)
    {
        cpu.RunUntilScanline(240);
        var backdrop = cpu.PpuVram(0x3F00);
        Assert.True(
            Enumerable.Range(HudLine, 8).Any(line => Enumerable.Range(0, 256).Any(x => cpu.BackgroundColor(x, line) != backdrop)),
            $"the HUD row at line {HudLine} shows no glyph");
    }

    private static void CropTilemapRows(string path, int rows)
    {
        var map = JsonNode.Parse(File.ReadAllText(path))!;
        var width = (int)map["width"]!;
        map["height"] = rows;
        foreach (var layer in map["layers"]!.AsArray())
        {
            if ((string?)layer!["type"] == "tilelayer")
            {
                layer["height"] = rows;
                layer["data"] = new JsonArray([.. layer["data"]!.AsArray().Take(width * rows).Select(cell => (JsonNode)(int)cell!)]);
            }
        }

        File.WriteAllText(path, map.ToJsonString());
    }

    private static void ResizeTilemap(string path, int widthTiles, int heightTiles)
    {
        var map = JsonNode.Parse(File.ReadAllText(path))!;
        map["width"] = widthTiles;
        map["height"] = heightTiles;
        foreach (var layer in map["layers"]!.AsArray())
        {
            if ((string?)layer!["type"] == "tilelayer")
            {
                layer["width"] = widthTiles;
                layer["height"] = heightTiles;
                layer["data"] = new JsonArray([.. Enumerable.Range(0, heightTiles).SelectMany(row => Enumerable.Range(0, widthTiles).Select(col =>
                    (JsonNode)(row == 0 || row == heightTiles - 1 || col == 0 || col == widthTiles - 1 ? 2 : 1)))]);
            }
        }

        File.WriteAllText(path, map.ToJsonString());
    }

    // The vertical blank's model prices the split's work: the sample's, against the same program with its texts printed
    // by Text.Print in the same row, which has no HUD and no split.
    [Fact]
    public void The_vertical_blank_prices_the_split()
    {
        var source = File.ReadAllText(TestRepository.File(Sample));
        var withoutHud = source.Replace("Hud.Print(Ui, 1, 0,", "Text.Print(Ui, 1, 28,", StringComparison.Ordinal);
        Assert.DoesNotContain("Hud.Print", withoutHud, StringComparison.Ordinal);

        Assert.Equal(VideoSafeModel(withoutHud) + SampleSplit.VideoSafeCycles, VideoSafeModel(source));
    }

    // samples/scrolling-hud's map and font, its camera 4 pixels a frame across and 2 down, a fade in every 8 frames,
    // whose colors the vertical blank writes to the palette beside the HUD's count, printed on every frame, and a step
    // that takes about two frames every 64.
    private const string LateStepsAndFades = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("assets/fonts/font.png", "0123456789LINES");
        SceneAsset Map = Scene.Load("assets/maps/scrolling-hud.tmj");

        struct SplitGame : IGame
        {
            u8 ticks;
            u8 x;
            bool forward;

            void Start()
            {
                forward = true;
                Hud.Print(Ui, 1, 0, "LINES");
            }

            void Update()
            {
                ticks += 1;
                if ((ticks & 7) == 0) { Screen.Play(Effect.FadeIn, 4); }
                Hud.Print(Ui, 7, 0, $"{ticks:D3}");
                if ((ticks & 63) == 0) { u16 busy = 0; while (busy < 3000) { busy += 1; } }
                if (forward) { x += 4; forward = x < 64; }
                else { x -= 4; forward = x == 0; }
                Camera.SetPosition(x, x >> 1);
            }

            void Draw()
            {
            }
        }

        void Main()
        {
            SplitGame game;
            Game.Run(ref game);
        }
        """;

    // Over 600 frames with palette writes in vertical blanks and late steps, each picture shows the camera down to the
    // HUD's line and the HUD's rows from it, the split's interrupt staying within the reported cycles; the picture's first
    // line shows the camera 4 and 2 pixels further than the frame before or, after a late step, where it was.
    [Fact]
    public void The_split_holds_through_palette_writes_and_late_steps_whose_frames_start_from_the_camera()
    {
        var (late, top) = (0, (X: -1, Y: -1));
        AssertSplitFrames(Compile(LateStepsAndFades), 600, (frame, shown) =>
        {
            var (dx, dy) = (Math.Abs(shown.X - top.X), Math.Abs(shown.Y - top.Y));
            Assert.True(
                top.X < 0 || (dx, dy) is (4, 2) or (0, 0),
                $"frame {frame}: the picture's first line shows {shown.X},{shown.Y} after {top.X},{top.Y}, not the camera 4 and 2 pixels further or where it was.");
            late += top.X >= 0 && (dx, dy) == (0, 0) ? 1 : 0;
            top = shown;
        });
        Assert.True(late >= 5, $"only {late} of the 600 frames repeat the one before: the program's steps no longer run late.");
    }

    // FCEUmm's MMC3 counts once per line, the pre-render line included, at dot 266, whatever A12 does: the split shows the
    // HUD from its line and writes in the horizontal blank before it there too (#4087).
    [Fact]
    public void The_split_shows_the_hud_from_its_line_on_an_mmc3_that_counts_each_line_once() =>
        AssertSplitFrames(Compile(LateStepsAndFades), 120, (_, _) => { }, mmc3CountsLines: true);

    // A program that does not wait for frames applies its camera at any line; with a split it keeps the scroll, which the
    // NMI writes back: before the program applies its camera, every frame shows the boot's scroll,
    // and after it applies the camera once, every frame shows the camera, with the split on each. The print waits a
    // vertical blank for each of the HUD's 64 cells, its row and row 29 below it (#3477), so the camera shows at about
    // frame 95.
    [Fact]
    public void A_program_without_frame_waits_keeps_the_split_and_the_camera()
    {
        const string withoutFrameWaits = """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("assets/fonts/font.png", "0123456789LINES");

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                u8 outer = 0;
                while (outer < 255)
                {
                    u8 inner = 0;
                    while (inner < 255) { inner += 1; }
                    outer += 1;
                }

                Hud.Print(Ui, 1, 0, "LINES");
                Camera.SetPosition(8, 0);
                Camera.Apply();
                while (true) { }
            }
            """;

        var tops = new List<int>();
        AssertSplitFrames(Compile(withoutFrameWaits), 120, (_, shown) => tops.Add(shown.X));
        var boot = tops.TakeWhile(x => x == 0).Count();
        Assert.True(
            boot > 0 && boot < tops.Count && tops.Skip(boot).All(x => x == 8),
            $"the picture's first line showed the X scrolls {string.Join(", ", tops)}, not the boot's 0 and then the camera's 8 to the end.");
    }

    private static byte[] Compile(string source) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            TestRepository.Directory("samples/scrolling-hud"),
            sdkLibraryImports: [Portable2DTestLibrary.Import]).Rom;

    private static long VideoSafeModel(string source)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            TestRepository.Directory("samples/scrolling-hud"),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        return Assert.IsType<long>(Assert.Single(build.Report.CpuWork.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe).KnownUpper);
    }

    // frames frames from the 30th: each picture shows, from line 0, the scroll of its first line, one line further down
    // each line, and from the HUD's line its rows at scroll X 0; the interrupt comes once a frame, two lines before the HUD,
    // and its last two writes, its X scroll and its address, land in the horizontal blank of the line before the HUD, within the reported cycles
    // with the NMI's restore and arming. onFrame sees each frame's first line's scroll. mmc3CountsLines counts as FCEUmm.
    private static void AssertSplitFrames(byte[] rom, int frames, Action<int, (int X, int Y)> onFrame, bool mmc3CountsLines = false)
    {
        var cpu = new NesTestCpu(rom) { Mmc3CountsLines = mmc3CountsLines };
        cpu.RunFrames(30);
        var (irqCycles, entries, inIrq, lastCycles) = (0L, 0, false, 0L);
        cpu.OnStep = step =>
        {
            // An interrupt's entry takes 7 cycles before its first instruction; each of its instructions, those to the next.
            var enters = cpu.InIrqHandler && !inIrq;
            irqCycles += (enters ? 7 : 0) + (inIrq ? step.Cycle - lastCycles : 0);
            entries += enters ? 1 : 0;
            (inIrq, lastCycles) = (cpu.InIrqHandler, step.Cycle);
        };

        for (var frame = 0; frame < frames; frame++)
        {
            var (writesBefore, cyclesBefore) = (cpu.PpuWrites.Count, irqCycles);
            cpu.RunUntilScanline(240);
            var top = cpu.ShownScroll(0);
            var wrong = Enumerable.Range(0, 240)
                .Select(line => (Line: line, Shown: cpu.ShownScroll(line), Expected: line < HudLine ? (top.X, (top.Y + line) % 480) : (0, HudScrollY + line - HudLine)))
                .FirstOrDefault(line => line.Shown != line.Expected);
            Assert.True(wrong == default, $"frame {frame}: line {wrong.Line} shows the scroll {wrong.Shown}, not {wrong.Expected}.");
            onFrame(frame, top);
            cpu.RunFrames(cpu.PhysicalFrames + 1);

            var writes = cpu.PpuWrites.Skip(writesBefore).Where(write => write.InIrqHandler)
                .Select(write => (write.Register, Timing: cpu.PpuTiming(write.Cycle, true)))
                .ToArray();
            var shown = string.Join(", ", writes.Select(write => $"${write.Register:X4} at {write.Timing.Scanline}:{write.Timing.Dot}"));
            Assert.True(
                writes.Length >= 2
                && writes[^2..].Select(write => write.Register).SequenceEqual<ushort>([0x2005, 0x2006])
                && writes.All(write => write.Timing.Scanline >= HudLine - 2)
                && writes[^2..].All(write => write.Timing is { Scanline: HudLine - 1, Dot: >= 257 and <= 320 }),
                $"frame {frame}: the split's interrupt writes {shown}, not from line {HudLine - 2} on with its X scroll and address last, in the horizontal blank of line {HudLine - 1}.");
            Assert.True(
                irqCycles - cyclesBefore <= SampleSplit.FrameCycles,
                $"frame {frame}: the split's interrupt took {irqCycles - cyclesBefore} CPU cycles, more than the {SampleSplit.FrameCycles} the report gives.");
        }

        Assert.True(entries == frames, $"the split's interrupt came {entries} times in {frames} frames, not once a frame.");
    }
}
