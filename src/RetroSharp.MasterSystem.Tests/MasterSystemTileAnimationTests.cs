namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Lowering;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;
using Zafiro.MasterSystem.Debug.Core;

// tiled-animation's one animated tile cycles three frames of 6 ticks (100 ms each) at three places;
// a fourth place shows its last frame as a plain tile.
public sealed class MasterSystemTileAnimationTests
{
    private const int BootFrames = 20;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Held_uploads_keep_their_turn_and_take_the_latest_patterns_across_banks(bool gameGear)
    {
        var table = new byte[16384 + 164];
        new byte[] { 20, 1, 64, 0 }.CopyTo(table, 0);
        new byte[] { 30, 1, 96, 0 }.CopyTo(table, 8);
        new byte[] { 20, 4, 32, 64 }.CopyTo(table, 16384);
        new byte[] { 20, 0, 64, 0 }.CopyTo(table, 16);
        new byte[] { 20, 5, 64, 0 }.CopyTo(table, 24);
        new byte[] { 255, 2, 64, 0 }.CopyTo(table, 32);
        new byte[] { 20, 2, 224, 63 }.CopyTo(table, 40); // crosses a mapper window
        new byte[] { 20, 1, 160, 64 }.CopyTo(table, 48); // missing patterns
        new byte[] { 20, 1, 64, 0 }.CopyTo(table, 16384 + 160); // incomplete
        for (byte i = 0; i < 33; i++)
        {
            new byte[] { (byte)(60 + i), 1, 64, 0 }.CopyTo(table, 256 + i * 8);
        }
        new byte[] { 60, 1, 96, 0 }.CopyTo(table, 520);
        Array.Fill(table, (byte)11, 64, 32);
        Array.Fill(table, (byte)22, 96, 32);
        Array.Fill(table, (byte)33, 16384 + 32, 128);
        var plugins = BankReadTests.PluginWith(analysis => analysis.DeclareBankedData("rows", table));
        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            """
            [intrinsic("vblank_tile_upload")] extern void upload(string table, u16 offset);
            [intrinsic("vblank_tile_upload_hold")] extern void hold(bool paused);
            [intrinsic("vblank_wait")] extern void wait();

            void Main()
            {
                wait();
                u8 phase = 1;
                upload("rows", 0);
                upload("rows", 8);
                hold(true);
                wait();
                phase = 2;
                upload("rows", 16384);
                upload("rows", 16);
                upload("rows", 24);
                upload("rows", 32);
                upload("rows", 40);
                upload("rows", 48);
                upload("rows", 1);
                upload("rows", 16544);
                upload("rows", 32768);
                hold(false);
                wait();
                phase = 3;
                wait();

                // Destination 33 cannot displace any of the 32. The first can still be replaced.
                phase = 4;
                for (u16 offset = 256; offset < 520; offset += 8) { upload("rows", offset); }
                upload("rows", 520);
                while (true) { wait(); phase += 1; }
            }
            """,
            sdkPluginRegistry: plugins,
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
        var phase = result.UserVariables.Single(variable => variable.Name == "phase").Address;
        var machine = new MasterSystemTestMachine(result.Rom, gameGear);
        var writes = new List<(int Phase, int Address, byte Value)>();
        for (var frame = 0; frame < 40; frame++)
        {
            var before = machine.Peek(phase);
            machine.RunFrame();
            if (before == 0) continue;
            writes.AddRange(machine.LastFrameVramWrites.Select(write => ((int)before, (int)write.Address, (byte)write.Value)));
        }

        Assert.Equal(Enumerable.Range(20 * 32, 128).Select(address => (2, address, (byte)33))
            .Concat(Enumerable.Range(30 * 32, 32).Select(address => (3, address, (byte)22))), writes.Take(160));
        Assert.Equal(Enumerable.Range(60 * 32, 32).Select(address => (address, (byte)22))
            .Concat(Enumerable.Range(61 * 32, 31 * 32).Select(address => (address, (byte)11))),
            writes.Skip(160).Select(write => (write.Address, write.Value)));
        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Animated_tiles_keep_their_durations_and_hold_while_switched_off(bool gameGear)
    {
        var directory = TileAnimationScenario.WriteWorld();
        try
        {
            var result = MasterSystemRomCompiler.CompileSourceWithReport(
                TileAnimationScenario.Program,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
            var waits = Assert.Single(result.UserVariables, variable => variable.Name == "waits").Address;
            var machine = new MasterSystemTestMachine(result.Rom, gameGear);
            var width = gameGear ? 160 : 256;
            uint[] pixels = [];
            var unsafeWrites = new List<string>();

            TileAnimationScenario.Run(new TileAnimationScreen(
                () =>
                {
                    var started = machine.Peek(waits) != 0; // boot writes with the display off
                    machine.RunFrame();
                    pixels = machine.ScreenPixels();
                    unsafeWrites.AddRange(machine.LastFrameVramWrites
                        .Where(_ => started)
                        .Where(write => MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline))
                        .Select(write => $"${write.Address:X4} on line {write.Scanline}"));
                },
                () => machine.Peek(waits),
                (x, y) => pixels[y * width + x]));

            Assert.Empty(unsafeWrites);
            Assert.Equal(0, machine.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void An_activated_world_animates_and_shows_its_frame_again_after_reactivation()
    {
        // The games load their one world as a SceneAsset, which boot activates. Reactivating it
        // copies the first frame over the animated tile and restarts its timer.
        var animated = AnimatedTile();
        var compiled = CompileWithReport(
            """
            import RetroSharp.Portable2D;

            SceneAsset Stage = Scene.Load("assets/maps/animated.tmj");

            void Main()
            {
                Video.Init();
                u8 ticks = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    if (ticks == 44) { Scene.BeginActivate(Stage); }
                    Scene.AdvanceActivation();
                    if (ticks < 200) { ticks += 1; }
                }
            }
            """);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(BootFrames);
        var shown = new List<int>();
        var reactivated = false;
        for (var frame = 0; frame < 120; frame++)
        {
            machine.RunFrame();
            if (machine.Peek(compiled.RamAddress("world activation.PendingWorld")) != 0)
            {
                reactivated = true;
                shown.Clear();
                continue;
            }

            shown.Add(ShownFrame(machine, animated));
        }

        Assert.True(reactivated, "the scene was not activated again");
        Assert.Equal(0, shown[0]);
        Assert.Equal(animated.Frames.Count, shown.Distinct().Count());
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Sprites_an_animation_upload_and_a_diagonal_camera_step_share_the_vertical_blank()
    {
        // The worst frames the runner meets: the sprite table, an animated tile's patterns and a
        // camera step that crosses tiles on both axes. Every frame's writes stay before the picture,
        // the screen shows the world and the animation shows all its frames.
        var animated = AnimatedTile();
        var world = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path("samples/tiled-animation/assets/maps/animated.tmj")).World;
        var compiled = CompileWithReport(
            """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("../shared/managed-audio/hero.png", 16, 16);
            SceneAsset Stage = Scene.Load("assets/maps/animated.tmj");

            void Main()
            {
                Video.Init();
                Camera.Init(48, 0, 30);
                i16 x = 0;
                i16 y = 0;
                i16 step = 1;
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.Apply();
                    Sprite.Draw(Hero, 72, 64, 0);
                    x += step;
                    y += step;
                    if (y == 48) { step = -1; }
                    if (y == 0) { step = 1; }
                    Camera.SetPosition(x, y);
                }
            }
            """);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(BootFrames);

        var shown = new HashSet<int>();
        var diagonalSteps = 0;
        var previous = MasterSystemCameraTests.ShownCamera(machine, compiled);
        for (var frame = 0; frame < 240; frame++)
        {
            machine.RunFrame();
            shown.Add(ShownFrame(machine, animated));
            Assert.All(machine.LastFrameVramWrites, write => Assert.False(
                MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                $"frame {frame} wrote VRAM ${write.Address:X4} on visible line {write.Scanline}"));
            var camera = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, (x, y) => world.TileAt(x % world.Width, y % world.Height), $"frame {frame}");
            diagonalSteps += camera.X / 8 != previous.X / 8 && camera.Y / 8 != previous.Y / 8 ? 1 : 0;
            previous = camera;
        }

        Assert.Equal(animated.Frames.Count, shown.Count);
        Assert.True(diagonalSteps > 0, "the camera never crossed tiles on both axes");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Runner_lift_uploads_its_animated_tiles_one_per_frame_from_a_data_bank()
    {
        // runner-lift's map: three 16x16 animated tiles (384 bytes, more than one frame wait
        // uploads), each frame 12 ticks or more, loaded as the game loads it: one SceneAsset, which
        // boot activates and which puts the data, the animation frames too, in data banks. The
        // uploads follow Camera.Apply.
        const string map = "benchmarks/runner-lift/assets/maps/Part2.tmx";
        var imported = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path(map));
        var animatedTiles = imported.AnimatedTiles;
        Assert.Equal(3, animatedTiles.Count);
        var compiled = MasterSystemRomCompiler.CompileSource(
            $$"""
            import RetroSharp.Portable2D;

            SceneAsset Stage = Scene.Load("{{map}}");

            void Main()
            {
                Video.Init();
                Camera.Init({{imported.World.Width}}, {{imported.World.StreamY}}, {{imported.World.Height}});
                i16 x = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Scene.AdvanceActivation();
                    Camera.Apply();
                    x += 1;
                    Camera.SetPosition(x, 0);
                }
            }
            """,
            TestRepository.Path("."),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        Assert.True(compiled.Length > 32 * 1024, "the scene should need data banks");
        var machine = new MasterSystemTestMachine(compiled);
        machine.RunFrames(BootFrames);

        // Some of these animations repeat a frame's art, so tiles are told apart by their patterns.
        var shown = animatedTiles.Select(_ => new HashSet<string>(StringComparer.Ordinal)).ToArray();
        for (var frame = 0; frame < 240; frame++)
        {
            machine.RunFrame();
            Assert.All(machine.LastFrameVramWrites, write => Assert.False(
                MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                $"frame {frame} wrote VRAM ${write.Address:X4} on visible line {write.Scanline}"));
            for (var index = 0; index < animatedTiles.Count; index++)
            {
                var patterns = machine.Vram(animatedTiles[index].StableTile * MasterSystemVram.TileBytes, animatedTiles[index].PatternBytes);
                shown[index].Add(Convert.ToHexString(patterns));
                Assert.Contains(animatedTiles[index].Frames, authored => authored.Patterns.SequenceEqual(patterns));
            }

            var patternWrites = machine.LastFrameVramWrites.Count(write => animatedTiles.Any(tile =>
                write.Address >= tile.StableTile * MasterSystemVram.TileBytes &&
                write.Address < tile.StableTile * MasterSystemVram.TileBytes + tile.PatternBytes));
            Assert.True(patternWrites is 0 or 128, $"frame {frame}: {patternWrites} pattern writes");
        }

        Assert.All(animatedTiles.Zip(shown), tile => Assert.Equal(
            tile.First.Frames.Select(frame => Convert.ToHexString(frame.Patterns)).Distinct().Count(),
            tile.Second.Count));
        Assert.Equal(0, machine.ResetCount);
    }

    // 32 animated 16x16 tiles, 4096 pattern bytes, four cells per frame beside 16 sprites a frame (a scene of 16x16
    // tiles takes no Tilemap.Set, #2368). Every other animation changes every 2 or 3 ticks, so it waits for its upload almost always; the
    // rest change after 2 and 58 ticks. A lap of 32 frames outlasts frames that short, so the build gives the shared
    // warning. A waiting root keeps its turn when it changes frame again, so no animation waits for its tiles
    // more than one lap, and the timers tick before the frame wait, so the vertical blank keeps its time for the
    // writes (#1652).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Many_animated_tiles_take_turns_and_write_only_in_the_vertical_blank(bool gameGear)
    {
        const int animations = 32;
        var directory = WriteTurnsWorld(animations);
        try
        {
            var (longestWait, unsafeWrites, resets, warnings, _) = ObserveTurns(directory, gameGear, sets: false);

            Assert.Contains(warnings, warning => warning.Contains($"uploads the {animations} animated tiles of 'Scene.Load' at {MasterSystemTileUploads.TilesPerVBlank} tiles per frame", StringComparison.Ordinal));
            Assert.Empty(unsafeWrites);
            // Fairness under overload: a root waits behind at most one upload per other root.
            // (each root is a 16x16 tile, four cells).
            var lap = animations * 4 / MasterSystemTileUploads.TilesPerVBlank;
            Assert.All(longestWait, frames => Assert.InRange(frames, 0, lap));
            Assert.Equal(0, resets);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Single-cell roots that change frame on the same tick are written whole: all in one vertical blank when their cells fit
    // the room together, otherwise at least two (the conservative warning charges one cell per begin),
    // so the last of them waits at most the vertical blanks that needs for all of them, less the first.
    [Theory]
    [InlineData(4, 1)]
    [InlineData(32, 16)]
    public void Roots_changing_together_are_written_as_many_to_a_vertical_blank_as_the_room_holds(int animations, int blanks)
    {
        var directory = WriteTurnsWorld(animations, size: 8);
        try
        {
            var (longestWait, unsafeWrites, resets, _, _) = ObserveTurns(directory, gameGear: false);

            Assert.Empty(unsafeWrites);
            Assert.All(longestWait, frames => Assert.InRange(frames, 0, blanks - 1));
            Assert.Equal(0, resets);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The animated tiles' job must stay inside the ~20 lines a MasterSystemVBlankBudget job assumes, however the waiting
    // roots are spread out. It is the time from the last other VRAM write of the frame (the sprite table) to the last
    // pattern write, which includes the search for the first waiting root. The bound is the longest job of the form this
    // one replaced, measured on the same machine: its first job of a ring of 32 four-cell roots (3,890 cycles, no miss)
    // plus a lap of 31 misses at 29 cycles each (899), 4,789; its together form of 4 setups and 128 bytes took 4,139.
    // The test world has 16 sprites and staggered frames, so the waiting roots are few and spread round the ring.
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void The_longest_job_of_the_animated_tiles_is_no_longer_than_the_one_per_blank_form_had(int size)
    {
        // The one-per-blank form's worst job: its first job over 32 four-cell roots (3,890 T) and a lap of 31 misses
        // (29 T each). A cost check: a correct change to the frame wait's code between jobs raises it, with its reason.
        const long longestJobCycles = 4_789;
        var directory = WriteTurnsWorld(32, size, staggered: true);
        try
        {
            var (_, unsafeWrites, resets, _, worstJob) = ObserveTurns(directory, gameGear: false, frames: 600, sets: size == 8);

            Assert.Empty(unsafeWrites);
            Assert.InRange(worstJob, 1, longestJobCycles);
            Assert.Equal(0, resets);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Set_enabled_without_animated_tiles_does_nothing()
    {
        var rom = Compile(
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    BackgroundAnimation.SetEnabled(false);
                }
            }
            """);
        var machine = new MasterSystemTestMachine(rom);
        machine.RunFrames(10);

        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_activated_world_animates_its_own_tiles_and_restarts_them_on_every_activation(bool gameGear)
    {
        // Two worlds whose animated tiles differ in art and in number: the second world's second animated tile sits where
        // the first world has a static one. A third world animates nothing. The program switches between them while they animate.
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = WriteTwoAnimatedWorlds();
        try
        {
            var result = MasterSystemRomCompiler.CompileSourceWithReport(
                """
                import RetroSharp.Portable2D;

                SceneAsset First = Scene.Load("first.tmj");
                SceneAsset Second = Scene.Load("second.tmj");
                SceneAsset Plain = Scene.Load("plain.tmj");

                void Main()
                {
                    Video.Init();
                    Scene.BeginActivate(First);
                    u16 ticks = 0;
                    while (true)
                    {
                        Video.WaitVBlank();
                        if (ticks == 60) { Scene.BeginActivate(Second); }
                        if (ticks == 130) { Scene.BeginActivate(First); }
                        if (ticks == 200) { Scene.BeginActivate(Second); }
                        if (ticks == 240) { Scene.BeginActivate(Plain); }
                        if (ticks == 290) { Scene.BeginActivate(First); }
                        Scene.AdvanceActivation();
                        if (ticks < 400) { ticks += 1; }
                    }
                }
                """,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: profile);
            var worlds = new[] { "first.tmj", "second.tmj" }
                .Select(name => MasterSystemTiledWorldImporter.Import(profile, Path.Combine(directory, name)).AnimatedTiles)
                .ToArray();
            Assert.Equal([1, 2], worlds.Select(world => world.Count));
            Assert.Equal(worlds[1][1].StableTile, worlds[0][0].StableTile + 1); // the first world has a static tile there
            var machine = new MasterSystemTestMachine(result.Rom, gameGear);
            var shown = new List<int>[] { [], [] };
            byte[]? plainSlots = null;
            var firstRuns = new List<(int World, int Frame, int Length)>();
            var counting = false;
            var activating = false; // the first activation is boot's, before the frames are sampled

            for (var frame = 0; frame < 360; frame++)
            {
                var displayOn = machine.DisplayEnabled;
                machine.RunFrame();
                foreach (var (write, on) in MasterSystemVideoWriteSafety.InOrder(machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites), displayOn))
                {
                    Assert.True(MasterSystemVideoWriteSafety.IsSafe(write, on),
                        $"frame {frame}: {write.Space} ${write.Address:X4} written on line {write.Scanline} with the display on.");
                }

                if (machine.Peek(result.RamAddress("world activation.PendingWorld")) != 0)
                {
                    activating = frame >= BootFrames;
                    continue;
                }

                var active = machine.Peek(result.RamAddress("world activation.ActiveWorld")) - 1;
                if (active < 0 || frame < BootFrames)
                {
                    continue;
                }

                if (active == 2)
                {
                    // A world without animated tiles runs none: its tiles at the animated slots stay its own static art.
                    var slots = worlds.SelectMany(world => world).Select(tile => machine.Vram(tile.StableTile * MasterSystemVram.TileBytes, tile.PatternBytes)).ToArray();
                    Assert.DoesNotContain(slots, slot => worlds.SelectMany(world => world).SelectMany(tile => tile.Frames).Any(animated => animated.Patterns.SequenceEqual(slot)));
                    var joined = slots.SelectMany(slot => slot).ToArray();
                    plainSlots ??= joined;
                    Assert.Equal(plainSlots, joined);
                    activating = false;
                    counting = false;
                    continue;
                }

                var current = ShownFrame(machine, worlds[active][0]);
                shown[active].Add(current);
                Assert.Equal(current, worlds[active].Skip(1).Select(tile => ShownFrame(machine, tile)).FirstOrDefault(current));
                if (activating)
                {
                    firstRuns.Add((active, current, 0));
                    activating = false;
                    counting = true;
                }

                // How long the frame the world starts on stays: its own duration, not the previous world's.
                if (counting && firstRuns[^1] is var (runWorld, runFrame, runLength) && current == runFrame)
                {
                    firstRuns[^1] = (runWorld, runFrame, runLength + 1);
                }
                else
                {
                    counting = false;
                }

                // The other world's animated tile slot holds this world's own tiles, never that world's frames.
                foreach (var other in worlds[1 - active])
                {
                    var otherPatterns = machine.Vram(other.StableTile * MasterSystemVram.TileBytes, other.PatternBytes);
                    Assert.DoesNotContain(other.Frames, otherFrame => otherFrame.Patterns.SequenceEqual(otherPatterns));
                }
            }

            Assert.NotNull(plainSlots);
            Assert.Equal(new[] { (1, 0), (0, 0), (1, 0), (0, 0) }, firstRuns.Select(run => (run.World, run.Frame)));
            Assert.All(firstRuns, run => Assert.InRange(run.Length, run.World == 0 ? 4 : 16, run.World == 0 ? 8 : 20)); // 6 and 18 ticks
            Assert.All(worlds.Select((world, index) => (world, index)), pair => Assert.Equal(pair.world[0].Frames.Count, shown[pair.index].Distinct().Count()));
            Assert.Equal(0, machine.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Two 16x12 worlds of 8x8 tiles, in art of their own, each placing its first animated tile (two frames of 100 and
    // 150 ms in the first world, of 300 and 200 ms in the second) and a third tile: the first world's is static, the second world's is a second animated tile;
    // and a third world, plain.tmj, in art of its own, that animates nothing.
    private static string WriteTwoAnimatedWorlds()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-tile-animation", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        (byte, byte, byte, byte)[] colors = [(255, 255, 255, 255), (0, 0, 0, 255), (255, 0, 0, 255), (0, 0, 255, 255)];
        Func<int, int, int>[][] art =
        [
            [(x, y) => x % 4, (x, y) => y % 4, (x, y) => (x + y) % 4, (x, y) => (x + 2 * y) % 4],
            [(x, y) => (x + 1) / 2 % 4, (x, y) => (y + 2) / 2 % 4, (x, y) => (x * y + 1) % 4, (x, y) => (x ^ y) % 4],
            [(x, y) => (x + y / 2) % 4, (x, y) => (3 * y + x / 2) % 4, (x, y) => (x * 3 + y * 2) % 4, (x, y) => (x / 2 + y / 2) % 4],
        ];
        string[] names = ["first", "second", "plain"];
        for (var world = 0; world < 3; world++)
        {
            TestPng.Write(Path.Combine(directory, $"{names[world]}.png"), 32, 8, (x, y) => colors[art[world][x / 8](x % 8, y)]);
            var second = world != 1 ? string.Empty : """, { "id": 2, "animation": [{ "tileid": 2, "duration": 300 }, { "tileid": 3, "duration": 200 }] }""";
            var (first, next) = world == 0 ? (100, 150) : (300, 200);
            var tiles = world == 2
                ? string.Empty
                : $$"""{ "id": 0, "animation": [{ "tileid": 0, "duration": {{first}} }, { "tileid": 1, "duration": {{next}} }] }{{second}}""";
            File.WriteAllText(
                Path.Combine(directory, $"{names[world]}.tsj"),
                $$"""
                { "type": "tileset", "name": "{{names[world]}}", "tilewidth": 8, "tileheight": 8, "tilecount": 4, "columns": 4,
                  "image": "{{names[world]}}.png", "imagewidth": 32, "imageheight": 8,
                  "tiles": [{{tiles}}] }
                """);
            var data = new int[16 * 12];
            data[2 * 16] = 1;
            data[(2 * 16) + 1] = 3;
            File.WriteAllText(
                Path.Combine(directory, $"{names[world]}.tmj"),
                $$"""
                { "type": "map", "orientation": "orthogonal", "infinite": false, "width": 16, "height": 12, "tilewidth": 8, "tileheight": 8,
                  "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                  "tilesets": [{ "firstgid": 1, "source": "{{names[world]}}.tsj" }],
                  "layers": [
                    { "type": "tilelayer", "name": "background", "width": 16, "height": 12, "data": [{{string.Join(",", data)}}] },
                    { "type": "tilelayer", "name": "scene", "width": 16, "height": 12, "data": [{{string.Join(",", new int[16 * 12])}}] }
                  ] }
                """);
        }

        return directory;
    }

    // The animation frame the stable tiles hold now.
    private static int ShownFrame(MasterSystemTestMachine machine, MasterSystemAnimatedTile animated)
    {
        var patterns = machine.Vram(animated.StableTile * MasterSystemVram.TileBytes, animated.PatternBytes);
        var index = animated.Frames.ToList().FindIndex(frame => frame.Patterns.SequenceEqual(patterns));
        Assert.True(index >= 0, "the animated tile shows none of its frames");
        return index;
    }

    // Runs the turns world beside 16 sprites and, when it sets tiles, 16 run-time Tilemap.Set calls a frame, which a
    // world of 16x16 tiles does not take (#2368), for the given frames, and tells how many frames each animation waited
    // for its tiles after changing frame, and the writes outside the vertical blank.
    private static (int[] LongestWait, List<string> UnsafeWrites, int Resets, IReadOnlyList<string> Warnings, long WorstJobCycles) ObserveTurns(string directory, bool gameGear, int frames = 240, bool sets = true)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var source = """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);

            void Main()
            {
                Video.Init();
                Scene.Load("turns.tmj");
                u8 waits = 0;
                u8 x = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    waits += 1;
                    x = (x + 1) & 7;
                    for (u8 i = 0; i < 16; i++)
                    {
                        Tilemap.Set(x + i, 22, x);
                        Sprite.Draw(Hero, (i16)(8 + (i & 7) * 16), (i16)(100 + (i >> 3) * 20), 0);
                    }
                }
            }
            """;
        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            sets ? source : source.Replace("Tilemap.Set(x + i, 22, x);", "", StringComparison.Ordinal),
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var animatedTiles = MasterSystemTiledWorldImporter.Import(profile, Path.Combine(directory, "turns.tmj")).AnimatedTiles;
        var machine = new MasterSystemTestMachine(result.Rom, gameGear);
        var waits = result.UserVariables.Single(variable => variable.Name == "waits").Address;
        var completed = 0;
        var writes = new int[animatedTiles.Count];
        var waiting = new int[animatedTiles.Count];
        var longestWait = new int[animatedTiles.Count];
        var unsafeWrites = new List<string>();
        var worstJob = 0L;

        for (var frame = 0; frame < frames; frame++)
        {
            machine.RunFrame();
            var advanced = machine.Peek(waits) != (byte)completed;
            if (completed == 0 && !advanced) continue;
            unsafeWrites.AddRange(machine.LastFrameVramWrites
                .Where(write => MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline))
                .Select(write => $"frame {frame}: ${write.Address:X4} on line {write.Scanline}"));
            worstJob = Math.Max(worstJob, JobCycles(machine.LastFrameVramWrites, animatedTiles));
            if (!advanced) continue;
            completed++;
            // An animation waits from a change of its frame until a write to its tiles.
            for (var index = 0; index < animatedTiles.Count; index++)
            {
                var start = animatedTiles[index].StableTile * MasterSystemVram.TileBytes;
                var end = start + animatedTiles[index].PatternBytes;
                var tile = animatedTiles[index];
                var tick = completed % tile.Frames.Sum(art => art.DurationTicks);
                var due = tick == 0 || tick == tile.Frames[0].DurationTicks;
                var wrote = machine.LastFrameVramWrites.Any(write => write.Address >= start && write.Address < end);
                if (wrote) writes[index]++;
                waiting[index] = wrote ? 0 : due || waiting[index] > 0 ? waiting[index] + 1 : 0;
                longestWait[index] = Math.Max(longestWait[index], waiting[index]);
            }
        }

        Assert.All(writes, count => Assert.True(count > 0, "A tile never received an upload."));
        return (longestWait, unsafeWrites, machine.ResetCount, [.. result.Warnings.Select(warning => warning.Message)], worstJob);
    }

    // The cycles from the last VRAM write that is not a pattern of an animated tile to the last pattern write of the
    // frame; 0 when no animated tile was written.
    private static long JobCycles(IReadOnlyList<BusAccess> writes, IReadOnlyList<MasterSystemAnimatedTile> animatedTiles)
    {
        bool IsPattern(BusAccess write) => animatedTiles.Any(tile =>
            write.Address >= tile.StableTile * MasterSystemVram.TileBytes
            && write.Address < tile.StableTile * MasterSystemVram.TileBytes + tile.PatternBytes);
        var ordered = writes.OrderBy(write => write.Cycle).ToList();
        var first = ordered.FindIndex(IsPattern);
        if (first < 0)
        {
            return 0;
        }

        var before = ordered.Take(first).LastOrDefault(write => !IsPattern(write));
        return (long)ordered.Last(IsPattern).Cycle - (before is null ? (long)ordered[first].Cycle : (long)before.Cycle);
    }

    // A world of `animations` animated tiles of size x size pixels (16 unless said), each of two frames: its own art, then art they share, for 33 and
    // 50 ms, or for every other animation 33 and 967 ms, or staggered so that few change on a frame; and the 16x16 hero.png.
    private static string WriteTurnsWorld(int animations, int size = 16, bool staggered = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-tile-animation", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        (byte, byte, byte, byte)[] colors = [(255, 255, 255, 255), (0, 0, 0, 255), (255, 0, 0, 255), (0, 0, 255, 255)];
        var tiles = animations + 1;
        TestPng.Write(Path.Combine(directory, "turns.png"), tiles * size, size, (x, y) => colors[x / size < animations ? (x / size + y * 3 + x) % 4 : 1]);
        TestPng.Write(Path.Combine(directory, "hero.png"), 16, 16, (x, y) => colors[(x + y) % 3 + 1]);
        var animated = string.Join(
            ",\n",
            Enumerable.Range(0, animations).Select(tile =>
                $$"""{ "id": {{tile}}, "animation": [{ "tileid": {{tile}}, "duration": {{(staggered ? 100 + 23 * tile : 33)}} }, { "tileid": {{animations}}, "duration": {{(staggered ? 70 + 31 * tile : tile % 2 == 0 ? 50 : 967)}} }] }"""));
        File.WriteAllText(
            Path.Combine(directory, "turns.tsj"),
            $$"""
            { "type": "tileset", "name": "turns", "tilewidth": {{size}}, "tileheight": {{size}}, "tilecount": {{tiles}}, "columns": {{tiles}},
              "image": "turns.png", "imagewidth": {{tiles * size}}, "imageheight": {{size}}, "tiles": [{{animated}}] }
            """);
        const int width = 16;
        const int height = 12;
        var cells = new int[width * height];
        for (var tile = 0; tile < animations; tile++)
        {
            cells[(2 + size / 8 * (tile / 8)) * width + tile % 8 * (size / 8)] = tile + 1;
        }

        File.WriteAllText(
            Path.Combine(directory, "turns.tmj"),
            $$"""
            { "type": "map", "orientation": "orthogonal", "infinite": false, "width": {{width}}, "height": {{height}}, "tilewidth": {{size}}, "tileheight": {{size}},
              "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
              "tilesets": [{ "firstgid": 1, "source": "turns.tsj" }],
              "layers": [
                { "type": "tilelayer", "name": "background", "width": {{width}}, "height": {{height}}, "data": [{{string.Join(",", cells)}}] },
                { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{string.Join(",", new int[width * height])}}] }
              ] }
            """);
        return directory;
    }

    private static MasterSystemAnimatedTile AnimatedTile() =>
        Assert.Single(MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path("samples/tiled-animation/assets/maps/animated.tmj")).AnimatedTiles);

    private static byte[] Compile(string source) => CompileWithReport(source).Rom;

    private static MasterSystemCompileResult CompileWithReport(string source) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Path("samples/tiled-animation"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
