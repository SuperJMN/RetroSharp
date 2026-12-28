namespace RetroSharp.GameBoy.Tests;

using System.Text.Json.Nodes;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Tiled triggers in a game whose camera follows the player (#1445, #1497). samples/tiled-triggers is one
/// (<see cref="TiledTriggersScenario"/>); this class covers what the sample's two rooms do not.
/// </summary>
public sealed class TiledTriggersCameraFollowTests
{
    // The sample's room is 512 px wide and the screen 160, so the camera stops at 352, which the follow's dead zone,
    // 60 to 100 px into the screen for the player's centre, reaches once the 16-pixel player is at DoorX, on the door at
    // 448; a player at the door's entry, x 256, has his centre at the middle of the screen with the camera at 184.
    private const int RightEnd = 512 - 160;
    private const int DoorX = RightEnd + 160 * 5 / 8 - 8;
    private const int EntryX = 256;
    private const int Centred = EntryX + 8 - 160 / 2;

    // The camera starts in the world the game's setup activates before Camera.Follow. A door declared
    // before the game whose handler activates a world is no part of that setup: here the game has one
    // world, which is active before Main, and the door restarts it with the player at its entry.
    [Fact]
    public void A_door_declared_before_the_game_restarts_the_only_world_with_the_camera_on_the_player()
    {
        var sample = TestRepository.Directory(TiledTriggersScenario.SampleDirectory);
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-tiled-triggers-restart", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var map = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "../shared/tiled-triggers/room-a.tmj")))!;
        map["tilesets"]![0]!["source"] = Path.GetFullPath(Path.Combine(sample, "../shared/world-activation/stage1.tsj"));
        var door = map["layers"]![1]!["objects"]![0]!;
        Assert.Equal("Door", (string?)door["type"]);
        door["properties"]![0]!["value"] = "room/middle";
        door["properties"]![1]!["value"] = "ThemeA";
        File.WriteAllText(Path.Combine(directory, "room.tmj"), map.ToJsonString());
        try
        {
            Run(sample, directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Run(string sample, string directory)
    {
        var source = Edit(File.ReadAllText(Path.Combine(sample, TiledTriggersScenario.SourcePath)),
            ("../shared/tiled-triggers/room-a.tmj", Path.Combine(directory, "room.tmj")),
            ("SceneAsset RoomB = Scene.Load(\"../shared/tiled-triggers/room-b.tmj\");\n", ""),
            ("MusicAsset ThemeB = Music.Asset(\"../shared/managed-audio/theme.vgz\");\n", ""),
            ("        Scene.Activate(RoomA);\n", ""));
        Assert.True(source.IndexOf("struct Door", StringComparison.Ordinal) < source.IndexOf("struct TriggersGame", StringComparison.Ordinal),
            "The door is no longer declared before the game, so its activation is not the last one before Camera.Follow.");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, sample, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        int Word(string name) => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8);
        int X() => Word("game.player.x");
        int Camera() => GameBoyShownCamera.Read(cpu, build).X;

        cpu.RunFrames(120);
        Assert.Equal(24, X());
        Assert.Equal(0, Camera());
        cpu.Held.Add("right");
        for (var i = 0; i < 400 && X() < DoorX; i++) cpu.RunPhysicalFrame();
        cpu.Held.Clear();
        // The camera, two pixels a frame at most, catches up with the player.
        for (var i = 0; i < 4; i++) cpu.RunPhysicalFrame();
        Assert.True(Camera() == RightEnd, $"By the door the camera is at x {Camera()}, not at the right end {RightEnd}: the room does not scroll.");

        cpu.Held.Add("up");
        cpu.RunPhysicalFrame();
        cpu.RunPhysicalFrame();
        cpu.Held.Clear();
        for (var i = 0; i < 600 && (!GameBoyShownCamera.LcdOn(cpu) || Camera() != Centred); i++) cpu.RunPhysicalFrame();
        for (var i = 0; i < 10; i++) cpu.RunPhysicalFrame();

        Assert.Equal(EntryX, X());
        Assert.True(Camera() == Centred, $"After the restart the camera is at x {Camera()}, not at {Centred}, where the player at its entry is at the middle of the screen.");
        Assert.InRange(cpu.ResetCount, 0, 1);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
    }

    private static string Edit(string text, params (string Old, string New)[] edits)
    {
        foreach (var (old, replacement) in edits)
        {
            Assert.Contains(old, text, StringComparison.Ordinal);
            text = text.Replace(old, replacement, StringComparison.Ordinal);
        }

        return text;
    }
}
