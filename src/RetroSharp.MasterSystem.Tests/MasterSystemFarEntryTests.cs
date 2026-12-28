namespace RetroSharp.MasterSystem.Tests;

using System.Text.Json.Nodes;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary><see cref="FarEntryScenario"/> on the Master System and the Game Gear (#1509).</summary>
public sealed class MasterSystemFarEntryTests
{
    // The activation's copy takes about 10 frames and the place writes the camera's columns once, about 3 more:
    // the level shows 13 to 15 frames after the request, whatever column the entry lies at. The place sets
    // the camera's row too (#3331), so an entry far below the level's top row takes no longer.
    private const int PlacedDarkFrames = 18;

    [Theory]
    [InlineData(false, FarEntryScenario.NearX)]
    [InlineData(false, FarEntryScenario.PlayerX)]
    [InlineData(false, FarEntryScenario.EndX)]
    [InlineData(true, FarEntryScenario.NearX)]
    [InlineData(true, FarEntryScenario.PlayerX)]
    [InlineData(true, FarEntryScenario.EndX)]
    public void An_entry_shows_the_level_soon_with_the_camera_on_the_player_and_every_tile_in_place(bool gameGear, int playerX)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = FarEntryScenario.WriteStillWideWorlds();
        try
        {
            var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
                FarEntryScenario.Source(playerX),
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: profile);
            var variables = Variables(compiled);
            var phase = variables["game.phase"];
            var level = TiledWorld(Path.Combine(directory, "stage1.tmx"), profile);
            var machine = NewMachine(compiled, gameGear);
            void Frame(string context)
            {
                var displayOn = machine.DisplayEnabled;
                var resets = machine.ResetCount;
                machine.RunFrame();
                Assert.True(machine.ResetCount == resets, $"{context}: the game reset.");
                foreach (var (write, on) in MasterSystemVideoWriteSafety.InOrder(machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites), displayOn))
                {
                    Assert.True(MasterSystemVideoWriteSafety.IsSafe(write, on),
                        $"{context}: {write.Space} ${write.Address:X4} written on line {write.Scanline} with the display on.");
                }
            }

            (int X, int Y) AssertShowsLevel(string context) => MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, level, context);

            for (var i = 0; i < 3_000 && machine.Peek(phase) == 0; i++)
            {
                Frame("before the door");
            }

            Assert.True(machine.Peek(phase) == 1, "the game never reached the far entry: Stage2's activation at boot did not end");
            Assert.True(machine.DisplayEnabled, "Stage2 does not show before the far entry, so the test does not see the display go off for Stage1.");
            var dark = 0;
            while (dark < FarEntryScenario.MaximumDarkFrames && !(machine.DisplayEnabled && machine.Peek(compiled.RamAddress("world activation.ActiveWorld")) == 1))
            {
                Assert.True(machine.Peek(phase) == 1, "the game ran before the level showed");
                Frame("entering the level");
                dark++;

                // With the display off too, the scroll registers stand for the camera the state holds, a step from it
                // at most: the place sets them with the position (#3331).
                MasterSystemCameraTests.ShownCamera(machine, compiled, $"entering the level, dark frame {dark}");
            }

            Assert.True(machine.DisplayEnabled && machine.Peek(compiled.RamAddress("world activation.ActiveWorld")) == 1,
                $"the level did not show within {FarEntryScenario.MaximumDarkFrames} frames of the request");
            Assert.True(dark <= PlacedDarkFrames,
                $"the level showed {dark} frames after the request, more than the {PlacedDarkFrames} its copy and one write of the camera's columns take");
            var cameraX = AssertShowsLevel($"the level's first picture, after {dark} dark frames").X;
            var centred = FarEntryScenario.CentredX(playerX, profile.Capabilities.ScreenPixels.Width, 320 * 8);
            Assert.True(cameraX == centred,
                $"after {dark} dark frames the level's first picture has the camera at x {cameraX}, not at {centred}, which centres the player at x {playerX} within the level");

            // Every tile the first picture shows stays in place while the camera stands still, and the columns the camera
            // streams from there, walking right and then left, are the level's.
            for (var i = 0; i < FarEntryScenario.StandFrames - 1; i++)
            {
                Frame("standing in the level");
                Assert.True(machine.DisplayEnabled, "the level went dark again after it showed");
                Assert.Equal(cameraX, AssertShowsLevel($"standing in the level, frame {i}").X);
            }

            var minimum = cameraX;
            var maximum = cameraX;
            for (var i = 0; i < FarEntryScenario.RightFrames + FarEntryScenario.LeftFrames + 8; i++)
            {
                Frame("walking in the level");
                Assert.True(machine.DisplayEnabled, "the level went dark again after it showed");
                var camera = AssertShowsLevel($"walking in the level, frame {i}");
                minimum = Math.Min(minimum, camera.X);
                maximum = Math.Max(maximum, camera.X);
            }

            Assert.True(minimum <= cameraX - 16, $"the camera went no further left than x {minimum} from {cameraX}, so the test does not watch it stream leftward from the entry");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A quarter of a second, as SceneChangeLengthTests allows the sample's doors.
    private const int FarDownDarkFrames = 15;

    // The columns of the sample's tower the shaft keeps: 14 hardware tiles, narrower than both screens, and no power of
    // two, so a column cursor left of column 0 wraps to the scene's columns only through a floored modulo.
    private const int ShaftColumns = 7;

    // The rows of the sample's field the strip keeps: 18 hardware tiles, no taller than either screen.
    private const int StripRows = 9;

    // The scenes each program enters after the hall, in order: the map, and whether the player walks up and back
    // there, and left and back.
    private static readonly Dictionary<string, (string Map, bool WalksUp, bool WalksLeft)[]> FarScenes = new()
    {
        ["shaft and field"] = [("shaft.tmj", true, false), ("field.tmj", true, true)],
        ["shaft"] = [("shaft.tmj", true, false)],
        ["strip"] = [("strip.tmj", false, true)],
    };

    private const string FarDownSource = """
                                         import RetroSharp.Portable2D;

                                         SceneAsset Hall = Scene.Load("hall.tmj");
                                         SceneAsset Shaft = Scene.Load("shaft.tmj");
                                         SceneAsset Field = Scene.Load("field.tmj");

                                         // The kinds the sample's tileset names.
                                         enum TileKind { None, Chest, Bush, Heart, Gem }

                                         struct Player : ICameraTarget
                                         {
                                             i16 x;
                                             i16 y;

                                             pure i16 X() => x;
                                             pure i16 Y() => y;
                                         }

                                         struct FarDownGame : IGame
                                         {
                                             Player player;
                                             u8 phase;
                                             u8 wait;

                                             void Start()
                                             {
                                                 player.x = 32;
                                                 player.y = 64;
                                                 Scene.Activate(Hall);
                                                 Camera.Follow(player);
                                             }

                                             void Update()
                                             {
                                                 wait += 1;
                                                 if (phase == 0)
                                                 {
                                                     if (wait == 30) { phase = 1; wait = 0; player.y = 400; Scene.Activate(Shaft); }
                                                     return;
                                                 }
                                                 if (wait > 10 && wait <= 110) { player.y -= 2; if (phase == 2) { player.x -= 2; } }
                                                 if (wait > 110 && wait <= 170) { player.y += 2; if (phase == 2) { player.x += 2; } }
                                                 if (phase == 1 && wait == 180) { phase = 2; wait = 0; player.x = 592; player.y = 400; Scene.Activate(Field); }
                                             }

                                             void Draw()
                                             {
                                             }
                                         }

                                         void Main()
                                         {
                                             FarDownGame game;
                                             Game.Run(ref game);
                                         }
                                         """;

    // The program without its field: its scenes are no wider than the name table, so its camera streams rows only.
    private static readonly string ShaftOnlySource = FarDownSource
        .Replace("SceneAsset Field = Scene.Load(\"field.tmj\");", string.Empty, StringComparison.Ordinal)
        .Replace("Scene.Activate(Field);", string.Empty, StringComparison.Ordinal);

    // The program with the strip in the shaft's place, entered at its far right, where the player walks left and back:
    // its scenes are no taller than the name table, so its camera streams columns only.
    private static readonly string StripSource = ShaftOnlySource
        .Replace("shaft.tmj", "strip.tmj", StringComparison.Ordinal)
        .Replace("player.y = 400;", "player.x = 592;", StringComparison.Ordinal)
        .Replace("player.y -= 2;", "player.x -= 2;", StringComparison.Ordinal)
        .Replace("player.y += 2;", "player.x += 2;", StringComparison.Ordinal);

    private static readonly Dictionary<string, string> FarSources = new()
    {
        ["shaft and field"] = FarDownSource,
        ["shaft"] = ShaftOnlySource,
        ["strip"] = StripSource,
    };

    // A shaft narrower than the screen and taller, entered far down, and then, in the program that has it, the sample's
    // field far down and right: the camera is placed on both axes, so each shows soon, and what it shows is the scene
    // under the camera, at the entry and in every row and column streamed from there as the player walks up and back
    // (and left and back in the field), which only the cursors a walk would have left give (#3331). Over the shaft the
    // camera stays at its start, left of column 0, and only its Y is placed; without the field the camera streams no
    // column, and is placed all the same; and the program of the strip, entered at its far right, streams no row.
    // While the display is off, the scroll registers stand for the camera the state holds, a step from it at most.
    [Theory]
    [InlineData(false, "shaft and field")]
    [InlineData(true, "shaft and field")]
    [InlineData(false, "shaft")]
    [InlineData(true, "shaft")]
    [InlineData(false, "strip")]
    [InlineData(true, "strip")]
    public void An_entry_far_into_a_scene_shows_soon_and_streams_the_scene_from_there(bool gameGear, string program)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = WriteShaftAndRooms();
        try
        {
            Assert.True(ShaftColumns * 2 < profile.Capabilities.ScreenTiles.Width, "the shaft is as wide as the screen, so the test no longer enters a narrow scene");
            Assert.True(StripRows * 2 <= profile.Capabilities.ScreenTiles.Height, "the strip is taller than the screen, so its camera no longer streams columns only");
            var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
                FarSources[program],
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: profile);
            var phase = Variables(compiled)["game.phase"];
            var machine = NewMachine(compiled, gameGear);
            for (var i = 0; i < 600 && !machine.DisplayEnabled; i++)
            {
                machine.RunFrame();
            }

            Assert.True(machine.DisplayEnabled, "the hall never showed");
            var entered = 0;
            foreach (var (map, walksUp, walksLeft) in FarScenes[program])
            {
                entered++;
                // Above and below a scene the blank tile shows (#3374), as over the strip, shorter than the Master System's
                // screen and centred on it (#3635).
                var tiles = TiledWorld(Path.Combine(directory, map), profile);
                var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, map)))!["height"]!.GetValue<int>() * 2;
                int Scene(int column, int row) => row < 0 || row >= rows ? 0 : tiles(column, row);
                for (var i = 0; i < 600 && machine.DisplayEnabled; i++)
                {
                    machine.RunFrame();
                }

                // A camera that streams no column stays at the scene's start, which the name table's image holds (#3631),
                // as it holds a start above a scene shorter than the screen (#3635).
                int ImageStartX() => program == "shaft" ? MasterSystemCameraTests.AppliedCamera(machine, compiled).X : 0;
                var dark = 0;
                while (!machine.DisplayEnabled && dark <= FarDownDarkFrames)
                {
                    machine.RunFrame();
                    dark++;
                    MasterSystemCameraTests.ShownCamera(machine, compiled, $"{map}, dark frame {dark}", ImageStartX(), MasterSystemCameraTests.ImageStartY(machine, compiled));
                }

                Assert.True(dark <= FarDownDarkFrames, $"{map}: no picture {dark} frames after the display went off; the change allows {FarDownDarkFrames}");
                Assert.Equal((entered, entered + 1), (machine.Peek(phase), machine.Peek(compiled.RamAddress("world activation.ActiveWorld"))));
                var first = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, Scene, $"{map}, its first picture", imageStartX: ImageStartX(), imageStartY: MasterSystemCameraTests.ImageStartY(machine, compiled));
                Assert.True(Math.Max(first.X, first.Y) >= 200, $"{map}: its first picture has the camera at {first}, so the test no longer enters far into the scene");
                var (left, top) = first;
                for (var frame = 0; frame < 175; frame++)
                {
                    machine.RunFrame();
                    Assert.True(machine.DisplayEnabled, $"{map}: the scene went dark again after it showed");
                    var camera = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, Scene, $"{map}, frame {frame}", imageStartX: ImageStartX(), imageStartY: MasterSystemCameraTests.ImageStartY(machine, compiled));
                    (left, top) = (Math.Min(left, camera.X), Math.Min(top, camera.Y));
                }

                // The camera streamed rows and columns from the entry where the player walked: the test watches them.
                Assert.Equal((walksUp, walksLeft), (top <= first.Y - 64, left <= first.X - 32));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The sample's hall and field with their tileset, the shaft, which is the first columns of its tower, and the strip,
    // the first rows of its field, both without their objects. Returns the directory, which the caller deletes.
    private static string WriteShaftAndRooms()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-far-down-").FullName;
        var sample = TestRepository.Path("samples/top-down-rooms/assets");
        foreach (var file in new[] { "hall.tmj", "field.tmj" })
        {
            File.WriteAllText(
                Path.Combine(directory, file),
                File.ReadAllText(Path.Combine(sample, "maps", file)).Replace("../tilesets/rooms.tsj", "rooms.tsj", StringComparison.Ordinal));
        }

        foreach (var file in new[] { "rooms.tsj", "tiles.png" })
        {
            File.Copy(Path.Combine(sample, "tilesets", file), Path.Combine(directory, file));
        }

        WriteCrop(Path.Combine(sample, "maps", "tower.tmj"), Path.Combine(directory, "shaft.tmj"), ShaftColumns, int.MaxValue);
        WriteCrop(Path.Combine(sample, "maps", "field.tmj"), Path.Combine(directory, "strip.tmj"), int.MaxValue, StripRows);
        return directory;
    }

    // A map's tile layer cut to its first columns and rows.
    private static void WriteCrop(string source, string destination, int columns, int rows)
    {
        var map = JsonNode.Parse(File.ReadAllText(source).Replace("../tilesets/rooms.tsj", "rooms.tsj", StringComparison.Ordinal))!.AsObject();
        var (width, height) = (map["width"]!.GetValue<int>(), map["height"]!.GetValue<int>());
        var scene = map["layers"]!.AsArray().Single(layer => layer!["type"]!.GetValue<string>() == "tilelayer")!.DeepClone().AsObject();
        scene["data"] = new JsonArray([.. scene["data"]!.AsArray().Where((_, cell) => cell % width < columns && cell / width < rows).Select(cell => cell!.DeepClone())]);
        (scene["width"], scene["height"]) = (Math.Min(width, columns), Math.Min(height, rows));
        map["layers"] = new JsonArray(scene);
        (map["width"], map["height"]) = (Math.Min(width, columns), Math.Min(height, rows));
        File.WriteAllText(destination, map.ToJsonString());
    }
}
