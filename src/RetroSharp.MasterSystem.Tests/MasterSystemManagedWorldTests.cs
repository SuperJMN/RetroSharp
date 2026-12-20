namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemManagedWorldTests
{
    // The room is 64x40 tiles, so the camera stops at 512 - 256 and 320 - 192.
    private const int MaxCameraX = 256;
    private const int MaxCameraY = 128;

    [Fact]
    public void Managed_world_follows_the_hero_smoothly_across_the_room_and_back()
    {
        var compiled = Compile();
        var machine = new MasterSystemTestMachine(compiled.Rom);
        var room = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path("samples/shared/managed-world/room.tmx")).World;
        machine.RunFrames(30);
        Assert.Equal((0, 0), MasterSystemCameraTests.ShownCamera(machine, compiled));
        Assert.Equal((72, 64), HeroScreen(machine));

        machine.Held.Add("right");
        Walk(machine, compiled, room, 420, "right");
        var camera = MasterSystemCameraTests.ShownCamera(machine, compiled);
        Assert.InRange(camera.X, 1, MaxCameraX);

        machine.Held.Clear();
        machine.Held.Add("down");
        Walk(machine, compiled, room, 420, "down");
        camera = MasterSystemCameraTests.ShownCamera(machine, compiled);
        Assert.InRange(camera.Y, 1, MaxCameraY);

        machine.Held.Clear();
        machine.Held.Add("left");
        Walk(machine, compiled, room, 300, "left");
        Assert.True(MasterSystemCameraTests.ShownCamera(machine, compiled).X < camera.X, "the camera did not follow the hero back");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Managed_camera_manual_position_holds_until_follow_resumes()
    {
        var compiled = Compile(source => source
            .Replace("Camera.Follow(player);", "Camera.Follow(player); Camera.SetLookahead(20, 0);", StringComparison.Ordinal)
            .Replace("Player player;", "Player player; i16 steps;", StringComparison.Ordinal)
            .Replace("i16 nextX = player.x;", "steps += 1;\n        if (steps == 2) { Camera.SetPosition(0, 0); }\n        if (steps == 300) { Camera.ResumeFollow(); }\n        i16 nextX = player.x;", StringComparison.Ordinal));
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(30);
        machine.Held.Add("right");
        machine.RunFrames(250);
        Assert.Equal((0, 0), MasterSystemCameraTests.ShownCamera(machine, compiled));
        machine.RunFrames(200);
        Assert.True(MasterSystemCameraTests.ShownCamera(machine, compiled).X > 0, "the camera did not resume following");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Draw_world_hides_offscreen_pieces_and_keeps_visible_ones_at_both_edges()
    {
        // A hero half past each horizontal edge and two far outside the room; the camera is at
        // (0, 0), so world and screen coordinates match.
        var machine = new MasterSystemTestMachine(Compile(source => source.Replace(
            "Sprite.DrawWorld(Hero, player.x, player.y, 0);",
            "Sprite.DrawWorld(Hero, -8, 40, 0); Sprite.DrawWorld(Hero, 248, 64, 0); Sprite.DrawWorld(Hero, -40, -40, 0); Sprite.DrawWorld(Hero, 3000, 3000, 0);",
            StringComparison.Ordinal)).Rom);
        machine.RunFrames(30);

        var pieces = VisiblePieces(machine);
        Assert.Contains((0, 40), pieces);
        Assert.Contains((0, 48), pieces);
        Assert.Contains((248, 64), pieces);
        Assert.Contains((248, 72), pieces);
        Assert.DoesNotContain(pieces, piece => piece.X is 248 && piece.Y is 40 or 48);
        Assert.DoesNotContain(pieces, piece => piece.X is 0 && piece.Y is 64 or 72);
        // The HUD marker at (8, 8) and the two visible halves: nothing of the far heroes.
        Assert.Equal(4 + 2 + 2, pieces.Count);
        Assert.Equal(0, machine.ResetCount);
    }

    // Every frame: the camera moves at most two pixels per axis inside the room, the screen shows
    // the room under it with VRAM written outside the picture, and the hero, drawn in world space,
    // stays on screen while the camera follows it.
    private static void Walk(MasterSystemTestMachine machine, MasterSystemCompileResult compiled, MasterSystemWorld room, int frames, string input)
    {
        var previous = MasterSystemCameraTests.ShownCamera(machine, compiled);
        (int X, int Y)? followed = null;
        for (var frame = 0; frame < frames; frame++)
        {
            machine.RunFrame();
            var camera = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, (x, y) => room.TileAt(x % room.Width, y % room.Height), $"{input} frame {frame}");
            Assert.InRange(Math.Abs(camera.X - previous.X), 0, 2);
            Assert.InRange(Math.Abs(camera.Y - previous.Y), 0, 2);
            Assert.InRange(camera.X, 0, MaxCameraX);
            Assert.InRange(camera.Y, 0, MaxCameraY);
            Assert.All(machine.LastFrameVramWrites, write => Assert.False(
                MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                $"{input} frame {frame} wrote VRAM ${write.Address:X4} on visible line {write.Scanline}"));
            // While the camera moves along the input's axis, the hero holds its place on screen,
            // so Sprite.DrawWorld projects through the camera the screen shows.
            var hero = HeroScreen(machine);
            var horizontal = input is "right" or "left";
            var moving = horizontal ? camera.X != previous.X : camera.Y != previous.Y;
            if (moving)
            {
                followed ??= hero;
                var axis = horizontal ? (hero.X, followed.Value.X) : (hero.Y, followed.Value.Y);
                Assert.True(Math.Abs(axis.Item1 - axis.Item2) <= 2, $"{input} frame {frame}: the hero moved on screen from {followed} to {hero} while the camera followed it");
            }

            previous = camera;
        }
    }

    // The first hardware sprite is the hero's top-left piece, drawn first by Sprite.DrawWorld.
    private static (int X, int Y) HeroScreen(MasterSystemTestMachine machine)
    {
        var piece = Assert.Single(MasterSystemSampleObservation.ShownPieces(machine, 0, 1));
        return (piece.X, piece.Y);
    }

    // The sprites the frame shows, as screen pixels.
    private static List<(int X, int Y)> VisiblePieces(MasterSystemTestMachine machine) =>
        MasterSystemSampleObservation.ShownPieces(machine).Select(piece => (piece.X, piece.Y)).ToList();

    private static MasterSystemCompileResult Compile(Func<string, string>? edit = null)
    {
        // The project resolves its assets from its own directory.
        var directory = TestRepository.Path("samples/managed-world");
        var source = File.ReadAllText(Path.Combine(directory, "src", "main.rcs"));
        return MasterSystemRomCompiler.CompileSourceWithReport(
            edit?.Invoke(source) ?? source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
    }
}
