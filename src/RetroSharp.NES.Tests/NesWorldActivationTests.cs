namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class NesWorldActivationTests
{
    [Fact]
    public void Distinct_worlds_use_banked_chr_and_packed_prg_resource_working_sets()
    {
        var directory = WriteTwoWorlds();
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");

                                  void Main()
                                  {
                                      Video.Init();
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;

            var plan = Assert.IsType<NesActivatedMaps>(ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram.RuntimeBackground.ActivatedMaps);
            var result = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            Assert.Equal("nes-mmc3-tvrom-v1", result.Report.SelectedProfile);
            Assert.Equal(16 * 1_024, result.Report.ChrRomSize);
            var descriptorBanks = result.Report.Segments
                .Where(segment => segment.Owner.StartsWith("world-activation:", StringComparison.Ordinal))
                .Select(segment => segment.PhysicalBank)
                .ToArray();
            Assert.Single(descriptorBanks.Distinct());
            var descriptorSegments = result.Report.Segments
                .Where(segment => segment.Owner.StartsWith("world-activation:", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(0, descriptorSegments[0].RelativeOffset);
            Assert.Equal(descriptorSegments[0].Length, descriptorSegments[1].RelativeOffset);
            Assert.True(descriptorSegments[1].CpuAddress > descriptorSegments[0].CpuAddress);

            var prgBytes = result.Rom[4] * 16 * 1_024;
            var chrStart = 16 + prgBytes;
            var firstWorldPattern = result.Rom.AsSpan(chrStart + 4 * 1_024 + NesBackgroundPatternTable.FirstTile * 16, 16);
            var secondWorldPattern = result.Rom.AsSpan(chrStart + 8 * 1_024 + NesBackgroundPatternTable.FirstTile * 16, 16);
            Assert.False(firstWorldPattern.SequenceEqual(secondWorldPattern));

            var cpu = new NesTestCpu(result.Rom);
            cpu.RunFrames(400);

            Assert.True(
                cpu.RenderingEnabled && plan.Worlds[1].NameTables.Take(2_048).SequenceEqual(Enumerable.Range(0, 2_048).Select(offset => cpu.PpuVram((ushort)(0x2000 + offset)))),
                "Stage2 does not show its nametables");
            Assert.Contains(cpu.ChrBankWrites, write => write is (2, 8));
            Assert.Contains(cpu.ChrBankWrites, write => write is (5, 11));
            Assert.Contains(descriptorBanks[1], cpu.R6BankWrites);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Single_world_stays_auto_active_before_its_first_explicit_activation_operation()
    {
        var directory = WriteTwoWorlds();
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");

                                  void Main()
                                  {
                                      u8 BootCollision = 0;
                                      u8 BootObserved = 0;
                                      u8 BeginStarted = 0;
                                      Video.Init();
                                      Camera.Init(1, 0, 1);
                                      BootCollision = (u8)Camera.AabbTiles(128, 0, 8, 8, 1);
                                      BootObserved = 1;
                                      for (u8 hold = 0; hold < 8; hold++) { Video.WaitVBlank(); }
                                      BeginStarted = 1;
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var prepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram;
            var plan = Assert.IsType<NesActivatedMaps>(prepared.RuntimeBackground.ActivatedMaps);
            var descriptor = Assert.Single(plan.Worlds);
            var result = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var variables = result.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
            var cpu = new NesTestCpu(result.Rom);
            var observedBoot = false;

            for (var frame = 1; frame <= 20 && !observedBoot; frame++)
            {
                cpu.RunFrames(frame);
                if (cpu.Ram(variables["BootObserved"].Address) == 0 ||
                    cpu.Ram(variables["BeginStarted"].Address) != 0)
                {
                    continue;
                }

                Assert.Equal(1, cpu.Ram(variables["BootCollision"].Address));
                Assert.True(
                    descriptor.NameTables.Take(2_048).SequenceEqual(
                        Enumerable.Range(0, 2_048).Select(offset => cpu.PpuVram((ushort)(0x2000 + offset)))),
                    "The single declared scene was not present in PPU nametables before its first explicit activation operation.");
                observedBoot = true;
            }

            Assert.True(observedBoot);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A setup cell is drawn at boot, before a program of two scenes activates either, so no tileset numbers its tile
    // (#2368): the build says so on every target, as the rule lives in the shared static setup.
    [Fact]
    public void A_setup_tile_in_a_program_of_two_scenes_fails_the_build()
    {
        var directory = WriteTwoWorlds();
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");

                                  void Main()
                                  {
                                      Video.Init();
                                      Tilemap.Set(3, 2, 5);
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;

            var error = Assert.ThrowsAny<Exception>(() => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));

            Assert.Contains("before any of its 2 scenes is active, so no scene's tileset numbers tile 5", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void World_commit_finishes_inside_its_modelled_bound_and_the_ntsc_vblank_window()
    {
        var directory = WriteTwoWorlds();
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");

                                  void Main()
                                  {
                                      Video.Init();
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var prepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null);
            var activation = Assert.IsType<NesActivatedMaps>(prepared.VideoProgram.RuntimeBackground.ActivatedMaps);
            var modelledCycles = Portable2DNesWorldActivationCommitBudget.Calculate(
                activation.Worlds.Count,
                activation.PacksWorlds,
                NesFramePlan.OamDmaCycles,
                scrollScheduleCycles: 0);
            Assert.InRange(modelledCycles, 1, 2_273);

            var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
            cpu.RunFrames(400);

            // Stage2's commit turns rendering back on.
            var stage2Commit = cpu.PpuWrites.Last(write => write.Register == 0x2001 && (write.Value & 0x18) != 0 && !write.RenderingEnabled);
            var commitNmi = Assert.Single(cpu.NmiObservations.Where(observation =>
                stage2Commit.Cycle >= observation.StartCycle &&
                stage2Commit.Cycle <= observation.Cycle));
            Assert.True(
                commitNmi.DurationCycles <= modelledCycles,
                $"Measured {commitNmi.DurationCycles} cycles exceeded the modelled {modelledCycles}-cycle activation commit.");
            Assert.Equal(1, cpu.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Each activation restarts its world's animation, though the world before it had stepped its animation on: the
    // animated cell at map cell (2, 5) first steps a full frame's duration after rendering turns back on, to the
    // animation's second frame, and then on through its frames in order. Stage1 holds long enough to leave its
    // animation on a frame other than the first, so Stage1's second activation would show it if it went on from there.
    [Fact]
    public void Activated_world_restarts_its_native_background_animation()
    {
        var mapPath = TestRepository.File("samples/tiled-animation/assets/maps/animated.tmj");
        var directory = Path.GetDirectoryName(mapPath);
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("animated.tmj");
                              SceneAsset Stage2 = Scene.Load("animated.tmj");

                              void Main()
                                  {
                                      Video.Init();
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      for (u8 hold1 = 0; hold1 < 32; hold1++) { Video.WaitVBlank(); }
                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      for (u8 hold2 = 0; hold2 < 3; hold2++) { Video.WaitVBlank(); }
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      while (true) { Video.WaitVBlank(); }
                                  }
                              """;
        var prepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: null,
            sdkPluginRegistry: null).VideoProgram;
        var plan = Assert.IsType<NesActivatedMaps>(prepared.RuntimeBackground.ActivatedMaps);
        var animations = plan.Animations.Select(world => Assert.Single(world.Plan.Definitions)).ToArray();
        var frameTicks = animations[0].Frames[0].DurationTicks;
        var cell = NesNameTableRing.NameTableAddress(column: 4, nameTableRow: 10);
        Assert.True(
            animations.Select((animation, world) => plan.Worlds[world].NameTables[10 * 32 + 4] == animation.Frames[0].TileIds[0] && animation.Frames[1].TileIds[0] != animation.Frames[0].TileIds[0]).All(starts => starts),
            "map cell (2, 5) no longer starts each scene's animation, or its first two frames show the same tile");
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));

        // The tile the cell shows on each frame since each time rendering turned on.
        var shown = new List<List<int>>();
        for (var frame = 0; frame < 600 && (shown.Count < 3 || shown[^1].Count < 4 * frameTicks); frame++)
        {
            var wasRendering = cpu.RenderingEnabled;
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            if (cpu.RenderingEnabled)
            {
                if (!wasRendering)
                {
                    shown.Add([]);
                }

                shown[^1].Add(cpu.PpuVram(cell));
            }
        }

        // Stage2 shows for less than a frame's duration before Stage1 comes back.
        Assert.True(shown.Count == 3 && shown[1].Count < frameTicks, $"rendering turned on {shown.Count} times, showing Stage2 for {shown.ElementAtOrDefault(1)?.Count} frames");
        Assert.True(
            shown[0][^1] != animations[0].Frames[0].TileIds[0],
            "Stage1 showed its animation's first frame when Stage2 replaced it: the test no longer leaves Stage1's animation mid-cycle, so a second activation that went on from there would pass too");
        foreach (var tiles in new[] { shown[0], shown[2] })
        {
            var steps = tiles.Skip(1).Zip(tiles).Select((pair, frame) => (Frame: frame + 1, pair.First, Changed: pair.First != pair.Second)).Where(step => step.Changed).ToArray();
            Assert.True(
                steps.Length >= 3 &&
                steps.Select((step, index) => Math.Abs(step.Frame - (index + 1) * frameTicks) <= 1 && step.First == animations[0].Frames[(index + 1) % animations[0].Frames.Count].TileIds[0]).All(stepped => stepped),
                $"after Stage1's activation the cell showed {string.Join(", ", tiles)}: its steps do not start from the animation's first frame, every {frameTicks} frames");
        }

        Assert.DoesNotContain(
            cpu.PpuWrites,
            write => write.Register == 0x2007 &&
                     cpu.IsUnsafe(write));
    }

    // A game that runs its own loop draws while Scene.AdvanceActivation steps the upload, whose prepare cleared the
    // OAM shadow for the commit to publish: the draw leaves the shadow alone until the new world is on screen. Only
    // the clears ($FF) write it while a chunk is pending. The start-up RAM clear writes 0 everywhere, so the chunk
    // byte is only read once the program has set it idle ($FF).
    [Fact]
    public void A_sprite_drawn_while_a_world_is_pending_leaves_the_oam_shadow_alone()
    {
        var directory = ManagedGameFixture.DirectoryPath("transitions");
        var source = """
                     import RetroSharp.Portable2D;

                     SpriteAsset Hero = Sprite.Asset("assets/hero.png");
                     BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
                     SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);
                     SceneAsset RoomA = Scene.Load("assets/room-a.tmx");
                     SceneAsset RoomB = Scene.Load("assets/room-b.tmx");

                     void Main()
                         {
                             Video.Init();
                             Scene.BeginActivate(RoomA);
                             while (!Scene.AdvanceActivation()) { Sprite.Draw(Hero, 40, 40, 0, false, 0); Video.WaitVBlank(); }
                             for (u8 hold = 0; hold < 30; hold++) { Sprite.Draw(Hero, 40, 40, 0, false, 0); Video.WaitVBlank(); }
                             Scene.BeginActivate(RoomB);
                             while (!Scene.AdvanceActivation()) { Sprite.Draw(Hero, 40, 40, 0, false, 0); Video.WaitVBlank(); }
                             while (true) { Sprite.Draw(Hero, 40, 40, 0, false, 0); Video.WaitVBlank(); }
                         }
                     """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        var chunk = build.RamAddress("world activation.NextNameTableChunk");
        cpu.TracedRamBytes.Add(chunk);
        cpu.TracedRamBytes.UnionWith(Enumerable.Range(NesRuntimeMemoryLayout.Sprite.OamShadow, 256).Select(address => (ushort)address));

        cpu.RunFrames(300);

        // Each write paired with the chunk byte the program last wrote before it, from the first time it reads idle.
        byte? chunkState = null;
        var writes = cpu.RamByteWrites
            .Select(write => (Write: write, Chunk: chunkState = write.Address == chunk && (chunkState is not null || write.Value == 0xFF) ? write.Value : chunkState))
            .Where(entry => entry.Chunk is not null)
            .ToList();
        var draws = writes.Where(entry => entry.Write.Address != chunk && entry.Write.Value != 0xFF).ToList();

        Assert.Contains(writes, entry => entry.Write.Address == chunk && entry.Chunk != 0xFF);
        Assert.Contains(draws, entry => entry.Chunk == 0xFF);
        Assert.DoesNotContain(draws, entry => entry.Chunk != 0xFF);
    }

    // The animation of the world on screen stops while a world is pending, also when the pending world is the one on
    // screen: it neither advances nor commits to the nametable the new world uploads into, so the new world's first
    // frame shows its own animation's first frame.
    [Theory]
    [InlineData("Stage2")]
    [InlineData("Stage1")]
    public void Animation_of_the_old_world_stops_while_a_world_is_pending(string next)
    {
        const int hold = 32;
        var mapPath = TestRepository.File("samples/tiled-animation/assets/maps/animated.tmj");
        var directory = Path.GetDirectoryName(mapPath);
        var source = $$"""
                     import RetroSharp.Portable2D;

                     SceneAsset Stage1 = Scene.Load("animated.tmj");
                     SceneAsset Stage2 = Scene.Load("animated.tmj");

                     void Main()
                         {
                             Video.Init();
                             Scene.BeginActivate(Stage1);
                             while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                             for (u8 hold1 = 0; hold1 < {{hold}}; hold1++) { Video.WaitVBlank(); }
                             Scene.BeginActivate({{next}});
                             while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                             while (true) { Video.WaitVBlank(); }
                         }
                     """;
        var prepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: null,
            sdkPluginRegistry: null).VideoProgram;
        var plan = Assert.IsType<NesActivatedMaps>(prepared.RuntimeBackground.ActivatedMaps);
        var animation = Assert.Single(plan.Animations[0].Plan.Definitions);
        var first = animation.Frames[0].TileIds[0];
        var cell = NesNameTableRing.NameTableAddress(column: 4, nameTableRow: 10);
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));

        // The cell on each frame from the second request, which turns rendering off once Stage1 has shown for its hold,
        // to the frame rendering is on again.
        var shown = new List<int>();
        var rendered = 0;
        for (var frame = 0; frame < 600; frame++)
        {
            var wasRendering = cpu.RenderingEnabled;
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            rendered += cpu.RenderingEnabled ? 1 : 0;
            if (shown.Count > 0 || (wasRendering && !cpu.RenderingEnabled && rendered >= hold))
            {
                shown.Add(cpu.PpuVram(cell));
                if (cpu.RenderingEnabled)
                {
                    break;
                }
            }
        }

        var uploaded = shown.IndexOf(first);
        Assert.True(uploaded >= 0 && shown.Skip(uploaded).All(tile => tile == first),
            $"the cell showed {string.Join(", ", shown)} from the second request on: Stage1's animation went on writing it, or {next} never uploaded its first frame");
    }

    // A single declared world is on screen from boot, and its animation runs before its first activation.
    [Fact]
    public void A_startup_world_animates_before_its_first_activation()
    {
        const int hold = 64;
        var mapPath = TestRepository.File("samples/tiled-animation/assets/maps/animated.tmj");
        var directory = Path.GetDirectoryName(mapPath);
        var source = $$"""
                     import RetroSharp.Portable2D;

                     SceneAsset Stage1 = Scene.Load("animated.tmj");

                     void Main()
                         {
                             Video.Init();
                             for (u8 hold1 = 0; hold1 < {{hold}}; hold1++) { Video.WaitVBlank(); }
                             Scene.BeginActivate(Stage1);
                             while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                             while (true) { Video.WaitVBlank(); }
                         }
                     """;
        var prepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: null,
            sdkPluginRegistry: null).VideoProgram;
        var plan = Assert.IsType<NesActivatedMaps>(prepared.RuntimeBackground.ActivatedMaps);
        Assert.True(plan.HasStartupWorld, "the program no longer starts with its scene active");
        var animation = Assert.Single(plan.Animations[0].Plan.Definitions);
        var frames = 4 * animation.Frames[0].DurationTicks;
        Assert.True(frames < hold, "the hold before the activation no longer spans the animation's first steps");
        var cell = NesNameTableRing.NameTableAddress(column: 4, nameTableRow: 10);
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));

        var shown = new List<int>();
        for (var frame = 0; frame < frames; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            shown.Add(cpu.PpuVram(cell));
        }

        Assert.True(shown.Contains(animation.Frames[1].TileIds[0]),
            $"the cell showed {string.Join(", ", shown)}: the startup scene's animation never reached its second frame");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stage1_stage2_stage1_commits_distinct_visual_palette_and_collision_state_atomically(bool mmc3)
    {
        var directory = WriteTwoWorlds();
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");

                                  void Main()
                                  {
                                      u8 Stage1Collision = 0;
                                      u8 Stage2RejectsStage1 = 0;
                                      u8 Stage2Collision = 0;
                                      u8 Stage1CollisionAgain = 0;
                                      u8 Stage2WorldCollision = 0;
                                      u8 Stage1RejectsStage2WorldCollision = 0;
                                      Video.Init();
                                      Camera.Init(1, 0, 1);

                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      Stage1Collision = (u8)Camera.AabbTiles(128, 0, 8, 8, 1);
                                      for (u8 hold1 = 0; hold1 < 3; hold1++) { Video.WaitVBlank(); }

                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      Stage2RejectsStage1 = (u8)Camera.AabbTiles(128, 0, 8, 8, 1);
                                      Stage2Collision = (u8)Camera.AabbTiles(128, 0, 8, 8, 4);
                                      Stage2WorldCollision = Scene.AabbTiles(0, 0, 8, 8, 4);
                                      for (u8 hold2 = 0; hold2 < 3; hold2++) { Video.WaitVBlank(); }

                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      Stage1CollisionAgain = (u8)Camera.AabbTiles(128, 0, 8, 8, 1);
                                      Stage1RejectsStage2WorldCollision = Scene.AabbTiles(0, 0, 8, 8, 4);
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var prepared = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram;
            var plan = Assert.IsType<NesActivatedMaps>(prepared.RuntimeBackground.ActivatedMaps);
            var rom = mmc3
                ? ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTests(source, directory)
                : ExplicitPortable2DTestHost.Nes.CompileSource(source, directory);
            var cpu = new NesTestCpu(rom);

            // The frame on which rendering turns back on after each activation shows its world's whole image and palette.
            var shown = 0;
            for (var frame = 1; frame <= 900 && shown < 3; frame++)
            {
                var wasRendering = cpu.RenderingEnabled;
                cpu.RunFrames(frame);
                if (wasRendering || !cpu.RenderingEnabled)
                {
                    continue;
                }

                var descriptor = plan.Worlds[shown++ % 2];
                Assert.True(
                    descriptor.NameTables.Take(2048).SequenceEqual(Enumerable.Range(0, 2048).Select(offset => cpu.PpuVram((ushort)(0x2000 + offset)))),
                    $"scene {descriptor.Index} does not show its nametables when rendering turns on");
                Assert.Equal(descriptor.BackgroundPalette, Enumerable.Range(0, 16).Select(offset => cpu.PpuVram((ushort)(0x3F00 + offset))));
            }

            Assert.Equal(3, shown);
            cpu.RunFrames(cpu.PhysicalFrames + 2);
            Assert.NotEqual(0, cpu.Ram(0));
            Assert.Equal(0, cpu.Ram(1));
            Assert.NotEqual(0, cpu.Ram(2));
            Assert.NotEqual(0, cpu.Ram(3));
            Assert.NotEqual(0, cpu.Ram(4));
            Assert.Equal(0, cpu.Ram(5));
            Assert.Equal(1, cpu.ResetCount);
            Assert.DoesNotContain(
                cpu.PpuWrites,
                write => write.Register == 0x2007 &&
                         cpu.IsUnsafe(write));
            Assert.DoesNotContain(
                cpu.OamWrites,
                cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A program of one scene that activates it at start shows nothing before the activation's commit: the boot leaves
    // rendering off and the activation claims that hold, so rendering turns on once, on the activated scene (#3454).
    // One that waits frames first, as a title would, shows its picture from its first frame wait, and the scene after.
    [Theory]
    [InlineData(0, 1)]
    [InlineData(10, 2)]
    public void Rendering_turns_on_at_the_first_frame_wait_or_activation_and_not_at_boot(int framesBefore, int renderingOnWrites)
    {
        var directory = WriteTwoWorlds();
        try
        {
            var source = $$"""
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");

                                  void Main()
                                  {
                                      Video.Init();
                                      for (u8 wait = 0; wait < {{framesBefore}}; wait++) { Video.WaitVBlank(); }
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
            cpu.RunFrames(200);

            Assert.True(cpu.RenderingEnabled, "the activated scene is not shown");
            Assert.Equal(renderingOnWrites, cpu.PpuWrites.Count(write => write.Register == 0x2001 && (write.Value & 0x18) != 0));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A program of one scene whose camera follows a scout shows the scene before any activation, and turns rendering on
    // once: the follow, registered in Start before any frame wait, claims the boot's hold and shows the scene once it
    // settles (#3454).
    [Fact]
    public void A_follow_shows_the_scene_before_any_activation_turning_rendering_on_once()
    {
        var directory = WriteTwoWorlds(Wide, Tall, tilePixels: 16);
        try
        {
            var source = ScriptedGame.Source(
                """
                SceneAsset Stage1 = Scene.Load("stage1.tmj");

                struct Scout : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    pure i16 X() => x;
                    pure i16 Y() => y;
                }
                """,
                "Scout scout; u8 activated;",
                "scout.x = 100; scout.y = 50; Camera.Follow(scout);",
                ScriptedGame.Wait(60),
                "activated = 1; Scene.Activate(Stage1);");
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var activated = build.Report.UserVariables.Single(variable => variable.Name == "game.activated").Address;
            var cpu = new NesTestCpu(build.Rom);
            for (var frame = 1; frame <= 200 && cpu.Ram(activated) == 0; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.True(cpu.Ram(activated) == 1 && cpu.RenderingEnabled, "the follow did not show the scene before the activation");
            Assert.Equal(1, cpu.PpuWrites.Count(write => write.Register == 0x2001 && (write.Value & 0x18) != 0));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Scene.Aabb asks every activatable world for the flags, not only the one that starts: the
    // platform flag only Stage2 has hits once Stage2 is active, and misses in Stage1.
    [Fact]
    public void World_aabb_hits_a_flag_only_the_second_activated_world_has()
    {
        var directory = WriteTwoWorlds();
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");

                                  void Main()
                                  {
                                      u8 phase = 0;
                                      bool stage1Hit = true;
                                      i16 stage1Top = 0;
                                      bool stage2Hit = false;
                                      i16 stage2Top = 0;
                                      Video.Init();
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      stage1Hit = Scene.AabbTiles(0, 2, 8, 4, 4);
                                      stage1Top = Scene.AabbHitTop(0, 2, 8, 4, 4);
                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      stage2Hit = Scene.AabbTiles(0, 2, 8, 4, 4);
                                      stage2Top = Scene.AabbHitTop(0, 2, 8, 4, 4);
                                      phase = 1;
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var scenes = Assert.IsAssignableFrom<IReadOnlyList<Portable2DNesActivatedScene>>(NesLibraryStaticSetup.Of(ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram).Scenes.Activated);
            Assert.True(
                scenes[0].Name == "Stage1" && scenes[1].Name == "Stage2",
                "the test no longer declares Stage1 then Stage2");
            Assert.False(
                scenes[0].Map.PresentFlags.HasFlag(RetroSharp.Sdk.Portable2D.WorldTileFlags.Platform),
                "Stage1 has a platform tile, so the test no longer queries a flag only the second scene has");
            Assert.True(scenes[1].Map.PresentFlags.HasFlag(RetroSharp.Sdk.Portable2D.WorldTileFlags.Platform), "Stage2 lost its platform tile");

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
            var cpu = new NesTestCpu(build.Rom);
            var phase = variables["phase"].Address;
            for (var frame = 1; frame <= 600 && cpu.Ram(phase) != 1; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(1, cpu.Ram(phase));
            Assert.Equal(0, cpu.Ram(variables["stage1Hit"].Address));
            Assert.Equal(0xFFFF, Word(cpu, variables["stage1Top"].Address));
            Assert.Equal(1, cpu.Ram(variables["stage2Hit"].Address));
            Assert.Equal(0, Word(cpu, variables["stage2Top"].Address));
            Assert.Equal(1, cpu.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Two worlds animate 33 cells each through CHR pages, with an animation of 8 frames and one of 16 that change
    // together: a page for every combination of their frames would take 4 + 2 x (3 + 128) pages, past the MMC3's 256,
    // but their timers show only 16 combinations, so both fit, and each world, once activated, shows the frames its
    // timers are on (#2268). The program switches to the cave and back; with a camera that follows a scout the worlds
    // are 90x1 and 75x2 cells, which the nametables cannot hold whole, so they stream as one shape and both are
    // padded to 90x2 (#2292).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_worlds_whose_frame_combinations_would_overflow_the_chr_pages_each_animate_their_own_frames(bool streamed)
    {
        var directory = streamed
            ? WriteBankedAnimatedWorlds(eightFramesMs: 100, sixteenFramesMs: 100, outsideTiles: 30, caveTiles: 25, caveRows: 2)
            : WriteBankedAnimatedWorlds(eightFramesMs: 100, sixteenFramesMs: 100);
        try
        {
            var follow = streamed
                ? "scout.x = 100; scout.y = 4; Camera.Follow(scout);"
                : "";
            var source = ScriptedGame.Source(
                """
                SceneAsset Outside = Scene.Load("outside.tmj");
                SceneAsset Cave = Scene.Load("cave.tmj");

                struct Scout : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    pure i16 X() => x;
                    pure i16 Y() => y;
                }
                """,
                "Scout scout;",
                follow + " Scene.Activate(Outside);",
                ScriptedGame.Wait(150),
                "Scene.Activate(Cave);",
                ScriptedGame.Wait(150),
                "Scene.Activate(Outside);");
            var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram;
            var plan = Assert.IsType<NesActivatedMaps>(program.RuntimeBackground.ActivatedMaps);
            Assert.Equal(streamed, plan.PacksWorlds);
            var animations = plan.Animations.ToDictionary(
                world => (int)world.WorldIndex,
                world => NesStreamedBackgroundTests.BankedAnimation.Of(world.Plan, program.LibraryScene(world.WorldIndex).LoweredWorld));
            Assert.True(
                4 + plan.Animations.Sum(world => 3 + world.Plan.Definitions.Aggregate(1, (product, definition) => product * definition.Frames.Count)) > 256,
                "A page for every combination of the scenes' frames no longer overflows the MMC3's 256 CHR pages; the test does not exercise storing only the combinations shown.");
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var cpu = new NesTestCpu(build.Rom);

            var shown = animations.Keys.ToDictionary(world => world, _ => new HashSet<string>());
            var wrong = new List<string>();
            for (var frame = 0; frame < 600; frame++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
                cpu.RunUntilScanline(240);
                if ((cpu.PpuMask & 0x08) == 0
                    || cpu.Ram(build.RamAddress("world activation.Activating")) != 0
                    || cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) != 0)
                {
                    continue;
                }

                // Before its first activation the program has no world to show (255).
                var world = cpu.Ram(build.RamAddress("world activation.ActiveWorld"));
                if (world == 255)
                {
                    continue;
                }

                var frames = animations[world].FrameIndices(cpu, build.Report);
                shown[world].Add(string.Join(", ", frames));
                if (!animations[world].Shows(cpu, frames))
                {
                    wrong.Add($"frame {frame}: scene {world} on frames {string.Join(", ", frames)} shows CHR page {animations[world].ShownPage(cpu)?.ToString() ?? "none"} of its own");
                }
            }

            Assert.True(shown.Values.All(combinations => combinations.Count >= 8), $"the scenes showed {string.Join(" and ", shown.Values.Select(combinations => combinations.Count))} combinations of frames, not each at least 8");
            Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong.Take(12)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string StreamedSparseAnimationSource() => ScriptedGame.Source(
        """
        SceneAsset Outside = Scene.Load("outside.tmj");
        SceneAsset Cave = Scene.Load("cave.tmj");

        struct Scout : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }
        """,
        "Scout scout; u8 phase;",
        "scout.x = 128; scout.y = 40; Camera.Follow(scout); Scene.Activate(Outside);",
        "if (scout.x < 620) { scout.x += 2; return; }",
        ScriptedGame.Wait(40),
        "phase = 1; scout.x = 128; scout.y = 40; Scene.Activate(Cave);",
        ScriptedGame.Wait(24),
        "if (scout.x < 560) { scout.x += 2; return; }",
        ScriptedGame.Wait(40),
        "phase = 2; scout.x = 620; scout.y = 40; Scene.Activate(Outside);",
        ScriptedGame.Wait(40),
        "phase = 3;");

    private static ushort NameTableAddress(int column, int row) =>
        (ushort)(0x2000 + ((column % 64) / 32) * 0x400 + row * 32 + (column % 32));

    // Two streamed worlds of different shapes (100x30 and 80x40 8x8 tiles) both animating a few 16x16 cells over 3
    // frames (non-power-of-two, so CHR banking cannot take them), with animated cells past column 63 and Cave carrying
    // a larger R6 column animation table than Outside (#2310, #4572). Runs both fixed-PRG and R6 code-banked so
    // EmitPublishVisibleCameraXRefreshingSubroutine is exercised while R6 holds a program bank.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Streamed_worlds_with_few_animated_cells_animate_their_own_frames_and_streamed_columns(bool codeBanked)
    {
        var directory = WriteStreamedSparseAnimatedWorlds(outsideUsesChrBanks: false);
        try
        {
            var source = StreamedSparseAnimationSource();
            var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram;
            var plan = Assert.IsType<NesActivatedMaps>(program.RuntimeBackground.ActivatedMaps);
            Assert.True(plan.PacksWorlds, "the scenes no longer stream, so the test does not exercise streamed tile-rewriting animations");
            var outsideAnim = plan.Animations[0].Plan;
            var caveAnim = plan.Animations[1].Plan;
            Assert.True(outsideAnim.RewritesTiles, "Outside no longer animates by rewriting nametable tiles");
            Assert.True(caveAnim.RewritesTiles, "Cave no longer animates by rewriting nametable tiles");
            var outsideTableLen = Portable2DNesFrames.ColumnsTable.TablesOf(
                Portable2DNesFrames.ColumnsTable.Create(WorldPackSerializer.Deserialize(plan.Worlds[0].PackedWorld.SerializedBytes), outsideAnim), 0).Length;
            var caveTableLen = Portable2DNesFrames.ColumnsTable.TablesOf(
                Portable2DNesFrames.ColumnsTable.Create(WorldPackSerializer.Deserialize(plan.Worlds[1].PackedWorld.SerializedBytes), caveAnim), 0).Length;
            Assert.True(
                caveTableLen > outsideTableLen,
                $"Cave's column animation table ({caveTableLen} B) is no longer larger than Outside's ({outsideTableLen} B); variable-length R6 packed tables are not exercised.");

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                programCapacity: codeBanked ? NesBankCrossing.ProgramOutgrowsFixedPrg : null);
            if (codeBanked)
            {
                NesBankCrossing.AssertCodeBanked(build);
            }
            var phaseAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
            var cpu = new NesTestCpu(build.Rom);
            var outsideDef = outsideAnim.Definitions[0];
            var caveDef = caveAnim.Definitions[0];
            var outsideFramesBefore = new HashSet<int>();
            var outsideFramesAfter = new HashSet<int>();
            var caveStartFrames = new HashSet<int>();
            var caveStreamedFrames = new HashSet<int>();
            var leadPreparedOutside = new List<(int Column, byte Tile, byte FrameAtPrepare, byte FrameAtCommit)>();
            var leadPreparedCave = new List<(int Column, byte Tile, byte FrameAtPrepare, byte FrameAtCommit)>();
            var seenOutsideLeadCols = new HashSet<int>();
            var seenCaveLeadCols = new HashSet<int>();
            var spuriousCaveRefreshes = 0;
            var sawCaveEnteringRefresh = false;
            var previousOutsideFrame = -1;
            var previousCaveFrame = -1;
            var wrong = new List<string>();

            for (var frame = 0; frame < 900 && cpu.Ram(phaseAddress) < 3; frame++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
                cpu.RunUntilScanline(240);
                if ((cpu.PpuMask & 0x08) == 0 || cpu.Ram(build.RamAddress("world activation.Activating")) != 0)
                {
                    previousOutsideFrame = -1;
                    previousCaveFrame = -1;
                    continue;
                }

                var active = cpu.Ram(build.RamAddress("world activation.ActiveWorld"));
                var phase = cpu.Ram(phaseAddress);
                var vx = NesNameTableRing.ShownCameraX(cpu, build.Report);

                if (active == 0)
                {
                    var frameIndex = cpu.Ram(build.Report.AnimationFrame(outsideDef.Id));
                    var expectedTile = outsideDef.Frames[frameIndex].TileIds[0];
                    var prepareTile = outsideDef.Frames[previousOutsideFrame >= 0 ? previousOutsideFrame : frameIndex].TileIds[0];
                    // Columns 70 and 76 are empty in Outside's initial seed, so the first non-zero tile written there
                    // while off-screen came straight from column prepare.
                    foreach (var col in new[] { 70, 76 })
                    {
                        var tile = cpu.PpuVram(NameTableAddress(col, 4));
                        if (!seenOutsideLeadCols.Contains(col) && vx + 256 <= col * 8 && tile != 0)
                        {
                            seenOutsideLeadCols.Add(col);
                            leadPreparedOutside.Add((col, tile, prepareTile, expectedTile));
                        }
                    }

                    previousOutsideFrame = frameIndex;
                    if (vx <= 70 * 8 && 70 * 8 < vx + 256 && cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) == 0)
                    {
                        (phase == 0 ? outsideFramesBefore : outsideFramesAfter).Add(frameIndex);
                        var tile70 = cpu.PpuVram(NameTableAddress(70, 4));
                        if (tile70 != expectedTile)
                        {
                            wrong.Add($"frame {frame} phase {phase}: Outside col 70 tile ${tile70:X2} != frame {frameIndex} tile ${expectedTile:X2}");
                        }
                    }
                }
                else if (active == 1)
                {
                    var frameIndex = cpu.Ram(build.Report.AnimationFrame(caveDef.Id));
                    var expectedTile = caveDef.Frames[frameIndex].TileIds[0];
                    var prepareTile = caveDef.Frames[previousCaveFrame >= 0 ? previousCaveFrame : frameIndex].TileIds[0];
                    // Columns 66 and 72 are empty in Cave's initial seed, so the first non-zero tile written there
                    // while off-screen proves Cave's R6 column animation table stamped the live frame.
                    foreach (var col in new[] { 66, 72 })
                    {
                        var tile = cpu.PpuVram(NameTableAddress(col, 4));
                        if (!seenCaveLeadCols.Contains(col) && vx + 256 <= col * 8 && tile != 0)
                        {
                            seenCaveLeadCols.Add(col);
                            leadPreparedCave.Add((col, tile, prepareTile, expectedTile));
                        }
                    }

                    // Cave's animated columns are 4..5, 66..67 and 72..73: between vx 80..240 (entering cols 41..61),
                    // EmitPublishVisibleCameraXRefreshingSubroutine checks Cave's R6 column map and must not fire
                    // spurious refresh requests, while col 66..67 entering (vx 264..312) must request a refresh.
                    var refreshPending = (cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit)
                        & Portable2DNesFrames.RefreshRequest) != 0;
                    if (vx is >= 80 and <= 240 && refreshPending)
                    {
                        spuriousCaveRefreshes++;
                    }
                    else if (vx is >= 264 and <= 312 && refreshPending)
                    {
                        sawCaveEnteringRefresh = true;
                    }

                    previousCaveFrame = frameIndex;
                    if (cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) != 0)
                    {
                        continue;
                    }

                    if (vx <= 4 * 8 && 4 * 8 < vx + 256)
                    {
                        caveStartFrames.Add(frameIndex);
                        var tile4 = cpu.PpuVram(NameTableAddress(4, 4));
                        if (tile4 != expectedTile)
                        {
                            wrong.Add($"frame {frame}: Cave col 4 tile ${tile4:X2} != frame {frameIndex} tile ${expectedTile:X2}");
                        }
                    }

                    foreach (var col in new[] { 66, 72 })
                    {
                        if (vx <= col * 8 && col * 8 < vx + 256)
                        {
                            caveStreamedFrames.Add(frameIndex);
                            var tile = cpu.PpuVram(NameTableAddress(col, 4));
                            if (tile != expectedTile)
                            {
                                wrong.Add($"frame {frame}: Cave col {col} tile ${tile:X2} != frame {frameIndex} tile ${expectedTile:X2}");
                            }
                        }
                    }
                }
            }

            Assert.Equal(3, cpu.Ram(phaseAddress));
            Assert.Equal(1, cpu.ResetCount);
            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong.Take(12)));
            Assert.Equal(3, outsideFramesBefore.Count);
            Assert.Equal(3, outsideFramesAfter.Count);
            Assert.Equal(3, caveStartFrames.Count);
            Assert.Equal(3, caveStreamedFrames.Count);
            Assert.Equal(2, leadPreparedOutside.Count);
            Assert.Contains(leadPreparedOutside, entry => entry.Tile != outsideDef.Frames[0].TileIds[0]);
            Assert.All(leadPreparedOutside, entry => Assert.True(
                entry.Tile == entry.FrameAtPrepare || entry.Tile == entry.FrameAtCommit,
                $"Outside col {entry.Column} lead-prepared tile ${entry.Tile:X2} matched neither prepare frame ${entry.FrameAtPrepare:X2} nor commit frame ${entry.FrameAtCommit:X2}."));
            Assert.Equal(2, leadPreparedCave.Count);
            Assert.Contains(leadPreparedCave, entry => entry.Tile != caveDef.Frames[0].TileIds[0]);
            Assert.All(leadPreparedCave, entry => Assert.True(
                entry.Tile == entry.FrameAtPrepare || entry.Tile == entry.FrameAtCommit,
                $"Cave col {entry.Column} lead-prepared tile ${entry.Tile:X2} matched neither prepare frame ${entry.FrameAtPrepare:X2} nor commit frame ${entry.FrameAtCommit:X2}."));
            Assert.Equal(0, spuriousCaveRefreshes);
            Assert.True(sawCaveEnteringRefresh, "Cave col 66..67 entering the viewport did not request an animation refresh.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // World 0 animates through CHR banks while World 1 animates a few cells by rewriting nametable tiles: the shared
    // column prepare routine and per-scene R6 tables still stamp World 1's streamed columns past column 63 while
    // World 0 keeps its CHR-banked frames (#2310, #4572).
    [Fact]
    public void Streamed_CHR_banked_world_and_few_cell_animated_world_animate_their_own_frames()
    {
        var directory = WriteStreamedSparseAnimatedWorlds(outsideUsesChrBanks: true);
        try
        {
            var source = StreamedSparseAnimationSource();
            var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram;
            var plan = Assert.IsType<NesActivatedMaps>(program.RuntimeBackground.ActivatedMaps);
            Assert.True(plan.PacksWorlds, "the scenes no longer stream");
            var outsideAnim = plan.Animations[0].Plan;
            var caveAnim = plan.Animations[1].Plan;
            Assert.True(outsideAnim.UsesChrBanks, "Outside no longer animates through CHR banks");
            Assert.True(caveAnim.RewritesTiles, "Cave no longer animates by rewriting nametable tiles");

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var phaseAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
            var cpu = new NesTestCpu(build.Rom);
            var outsideBanked = NesStreamedBackgroundTests.BankedAnimation.Of(outsideAnim, program.LibraryScene(0).LoweredWorld);
            var caveDef = caveAnim.Definitions[0];
            var outsideFramesBefore = new HashSet<int>();
            var outsideFramesAfter = new HashSet<int>();
            var caveStartFrames = new HashSet<int>();
            var caveStreamedFrames = new HashSet<int>();
            var leadPreparedCave = new List<(int Column, byte Tile, byte FrameAtPrepare, byte FrameAtCommit)>();
            var seenCaveLeadCols = new HashSet<int>();
            var previousCaveFrame = -1;
            var wrong = new List<string>();

            for (var frame = 0; frame < 900 && cpu.Ram(phaseAddress) < 3; frame++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
                cpu.RunUntilScanline(240);
                if ((cpu.PpuMask & 0x08) == 0 || cpu.Ram(build.RamAddress("world activation.Activating")) != 0)
                {
                    previousCaveFrame = -1;
                    continue;
                }

                var active = cpu.Ram(build.RamAddress("world activation.ActiveWorld"));
                var phase = cpu.Ram(phaseAddress);
                var vx = NesNameTableRing.ShownCameraX(cpu, build.Report);

                if (active == 0)
                {
                    if (cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) != 0)
                    {
                        continue;
                    }

                    var frames = outsideBanked.FrameIndices(cpu, build.Report);
                    (phase == 0 ? outsideFramesBefore : outsideFramesAfter).Add(frames[0]);
                    if (!outsideBanked.Shows(cpu, frames))
                    {
                        wrong.Add($"frame {frame}: Outside banked frame {frames[0]} did not match CHR page");
                    }
                }
                else if (active == 1)
                {
                    var frameIndex = cpu.Ram(build.Report.AnimationFrame(caveDef.Id));
                    var expectedTile = caveDef.Frames[frameIndex].TileIds[0];
                    var prepareTile = caveDef.Frames[previousCaveFrame >= 0 ? previousCaveFrame : frameIndex].TileIds[0];
                    foreach (var col in new[] { 66, 72 })
                    {
                        var tile = cpu.PpuVram(NameTableAddress(col, 4));
                        if (!seenCaveLeadCols.Contains(col) && vx + 256 <= col * 8 && tile != 0)
                        {
                            seenCaveLeadCols.Add(col);
                            leadPreparedCave.Add((col, tile, prepareTile, expectedTile));
                        }
                    }

                    previousCaveFrame = frameIndex;
                    if (cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) != 0)
                    {
                        continue;
                    }

                    if (vx <= 4 * 8 && 4 * 8 < vx + 256)
                    {
                        caveStartFrames.Add(frameIndex);
                        var tile4 = cpu.PpuVram(NameTableAddress(4, 4));
                        if (tile4 != expectedTile)
                        {
                            wrong.Add($"frame {frame}: Cave col 4 tile ${tile4:X2} != frame {frameIndex} tile ${expectedTile:X2}");
                        }
                    }

                    foreach (var col in new[] { 66, 72 })
                    {
                        if (vx <= col * 8 && col * 8 < vx + 256)
                        {
                            caveStreamedFrames.Add(frameIndex);
                            var tile = cpu.PpuVram(NameTableAddress(col, 4));
                            if (tile != expectedTile)
                            {
                                wrong.Add($"frame {frame}: Cave col {col} tile ${tile:X2} != frame {frameIndex} tile ${expectedTile:X2}");
                            }
                        }
                    }
                }
            }

            Assert.Equal(3, cpu.Ram(phaseAddress));
            Assert.Equal(1, cpu.ResetCount);
            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong.Take(12)));
            Assert.Equal(2, outsideFramesBefore.Count);
            Assert.Equal(2, outsideFramesAfter.Count);
            Assert.Equal(3, caveStartFrames.Count);
            Assert.Equal(3, caveStreamedFrames.Count);
            Assert.Equal(2, leadPreparedCave.Count);
            Assert.Contains(leadPreparedCave, entry => entry.Tile != caveDef.Frames[0].TileIds[0]);
            Assert.All(leadPreparedCave, entry => Assert.True(
                entry.Tile == entry.FrameAtPrepare || entry.Tile == entry.FrameAtCommit,
                $"Cave col {entry.Column} lead-prepared tile ${entry.Tile:X2} matched neither prepare frame ${entry.FrameAtPrepare:X2} nor commit frame ${entry.FrameAtCommit:X2}."));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A 32-column repeating scene activated beside a 96-column static scene streams as one shape and seeds all 64
    // columns of the ring. Scrolling across the first ring and past 512 px (more than two full rings) keeps every
    // visible copy on screen animated and in sync, refreshes entering columns past X = 512, and leaves no unsafe PPU
    // write while crossing the seam (#2310).
    [Fact]
    public void A_narrow_repeating_streamed_world_animates_its_aliased_cells_across_the_64_column_ring()
    {
        var directory = WriteWideAndRepeatingAnimatedWorlds();
        try
        {
            var source = ScriptedGame.Source(
                """
                SceneAsset Wide = Scene.Load("wide.tmj");
                SceneAsset Loop = Scene.Load("loop.tmj");
                """,
                "u8 phase; i16 cx;",
                "Scene.RepeatHorizontally(Loop); Camera.Init(96, 0, 30); Scene.Activate(Loop);",
                "if (cx < 128) { cx += 2; Camera.SetPosition(cx, 0); return; }",
                ScriptedGame.Wait(30),
                "if (cx < 1128) { cx += 2; Camera.SetPosition(cx, 0); return; }",
                ScriptedGame.Wait(35),
                "if (cx < 1280) { cx += 2; Camera.SetPosition(cx, 0); return; }",
                ScriptedGame.Wait(20),
                "phase = 1; Scene.Activate(Wide);",
                "Camera.SetPosition(0, 0);",
                ScriptedGame.Wait(4),
                "Camera.SetPosition(64, 0);",
                ScriptedGame.Wait(8),
                "phase = 2;");
            var plan = Assert.IsType<NesActivatedMaps>(ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram.RuntimeBackground.ActivatedMaps);
            Assert.True(plan.PacksWorlds, "the scenes no longer stream");
            Assert.True(plan.Animations[0].Plan.IsEmpty, "Wide should have no animations");
            var loopAnim = plan.Animations[1].Plan;
            Assert.True(loopAnim.RewritesTiles, "Loop no longer animates by rewriting nametable tiles");

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var phaseAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
            var cpu = new NesTestCpu(build.Rom);
            var def = loopAnim.Definitions[0];
            var firstRingFrames = new HashSet<int>();
            var pastRingCol30Frames = new HashSet<int>();
            var pastRingCol32Frames = new HashSet<int>();
            var pastRingEnteredCol62Frames = new HashSet<int>();
            var wrong = new List<string>();
            // Animated cells sit at row 2 in ring columns 0, 30, 32 and 62.
            var col0Addr = NameTableAddress(0, 2);
            var col30Addr = NameTableAddress(30, 2);
            var col32Addr = NameTableAddress(32, 2);
            var col62Addr = NameTableAddress(62, 2);

            static bool RingColumnVisible(int visibleX, int column)
            {
                var min = ((column * 8) - 255) & 511;
                return ((visibleX - min) & 511) < 255 + 16;
            }

            for (var frame = 0; frame < 1100 && cpu.Ram(phaseAddress) < 2; frame++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
                cpu.RunUntilScanline(240);
                if ((cpu.PpuMask & 0x08) == 0
                    || cpu.Ram(build.RamAddress("world activation.Activating")) != 0
                    || cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) != 0)
                {
                    continue;
                }

                if (cpu.Ram(build.RamAddress("world activation.ActiveWorld")) == 1)
                {
                    var vx = NesNameTableRing.ShownCameraX(cpu, build.Report);
                    var frameIndex = cpu.Ram(build.Report.AnimationFrame(def.Id));
                    var expectedTile = def.Frames[frameIndex].TileIds[0];

                    if (vx >= 120 && vx < 512 && RingColumnVisible(vx, 32))
                    {
                        firstRingFrames.Add(frameIndex);
                        var actual = cpu.PpuVram(col32Addr);
                        if (actual != expectedTile)
                        {
                            wrong.Add($"frame {frame} vx={vx}: Loop col 32 tile ${actual:X2} != frame {frameIndex} tile ${expectedTile:X2}");
                        }
                    }

                    if (vx >= 512)
                    {
                        foreach (var (col, addr, seen) in new (int, ushort, HashSet<int>?)[]
                                 {
                                     (0, col0Addr, null),
                                     (30, col30Addr, pastRingCol30Frames),
                                     (32, col32Addr, pastRingCol32Frames),
                                     (62, col62Addr, pastRingEnteredCol62Frames),
                                 })
                        {
                            if (!RingColumnVisible(vx, col))
                            {
                                continue;
                            }

                            seen?.Add(frameIndex);
                            var actual = cpu.PpuVram(addr);
                            if (actual != expectedTile)
                            {
                                wrong.Add($"frame {frame} vx={vx}: Loop ring col {col} tile ${actual:X2} != frame {frameIndex} tile ${expectedTile:X2}");
                            }
                        }
                    }
                }
            }

            Assert.Equal(2, cpu.Ram(phaseAddress));
            Assert.Equal(1, cpu.ResetCount);
            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong.Take(12)));
            Assert.Equal(3, firstRingFrames.Count);
            Assert.Equal(3, pastRingCol30Frames.Count);
            Assert.Equal(3, pastRingCol32Frames.Count);
            Assert.Equal(3, pastRingEnteredCol62Frames.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Frames that change at different times show all 128 combinations in each world: the second does not fit, and the
    // error names it, the pages it asks for and those left, and what to write instead.
    [Fact]
    public void A_world_whose_shown_frame_combinations_overflow_the_chr_pages_is_refused_by_name()
    {
        var directory = WriteBankedAnimatedWorlds(eightFramesMs: 17, sixteenFramesMs: 150);
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Outside = Scene.Load("outside.tmj");
                                  SceneAsset Cave = Scene.Load("cave.tmj");

                                  void Main()
                                  {
                                      Video.Init();
                                      Scene.BeginActivate(Outside);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      Scene.BeginActivate(Cave);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;

            var error = DiagnosticAssert.ThrowsAt(
                () => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
                RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded,
                """Scene.Load("cave.tmj")""");
            Assert.Contains(error.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "cave.tmj"));
            Assert.StartsWith(
                "NES scene 'cave.tmj' animates its background by switching 1 KiB CHR pages: it needs 131, 3 for its tiles and one for each of the 128 combinations of frames its animations show, and the MMC3 addresses 256 pages, of which 121 are left for it. Give its animations fewer frames, or frame durations whose changes fall together",
                error.Message,
                StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A world of 256x30 8x8 tiles, as wide as Scene.Aabb reads on NES, and one of 96x40, drawn with 16-pixel tiles as
    // runner-lift's are, which a camera that follows a scout streams as one 256x40 shape (#2267). After each switch the
    // program counts the flags Hits asks for. The first two switches enter far into the world, the second halfway
    // across, the last two near its start, and after the last the scout walks right, so the camera streams columns of
    // the world it entered near past the ones the switch wrote.
    private static string StreamedWorldsSource => StreamedWorldsSourceAt(300);

    private static string StreamedWorldsSourceAt(int firstSceneY) => ScriptedGame.Source(
        """
        SceneAsset Stage1 = Scene.Load("stage1.tmj");
        SceneAsset Stage2 = Scene.Load("stage2.tmj");

        struct Scout : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }
        """,
        "Scout scout; u8 done; u8 hits1; u8 hits2; u8 hits3; u8 hits4;",
        "scout.x = 100; scout.y = 50; Camera.Follow(scout);",
        $"scout.x = 700; scout.y = {firstSceneY}; Scene.Activate(Stage2);",
        Hits("hits1") + " scout.x = 1100; scout.y = 200; Scene.Activate(Stage1);",
        Hits("hits2") + " scout.x = 100; scout.y = 200; Scene.Activate(Stage2);",
        Hits("hits3") + " scout.x = 100; scout.y = 230; Scene.Activate(Stage1);",
        Hits("hits4"),
        "if (scout.x < 600) { scout.x += 2; return; }",
        ScriptedGame.Wait(2),
        "done = 1;");

    // Counts into the game's u8 named name the wide world's flag on a cell inside both worlds (+1) and on one past the tall
    // world's width (+2), and the tall world's flag on a cell inside both (+4) and on one below the wide world (+8).
    // It asks for the first cell again last (+16), so the next world's first question is the cell the last world
    // answered, which the collision lookup's cache holds.
    private static string Hits(string name) =>
        $"{name} = 0; " +
        $"if (Scene.AabbTiles(81, 1, 2, 2, 1)) {{ {name} += 1; }} " +
        $"if (Scene.AabbTiles(1601, 1, 2, 2, 1)) {{ {name} += 2; }} " +
        $"if (Scene.AabbTiles(1, 113, 2, 2, 4)) {{ {name} += 4; }} " +
        $"if (Scene.AabbTiles(721, 305, 2, 2, 4)) {{ {name} += 8; }} " +
        $"if (Scene.AabbTiles(81, 1, 2, 2, 1)) {{ {name} += 16; }}";

    // The two worlds in 16-pixel cells.
    private static readonly (int Width, int Height, Func<int, int, bool> Cells) Wide = (128, 15, (column, row) => (column + row) % 5 == 0);

    private static readonly (int Width, int Height, Func<int, int, bool> Cells) Tall = (48, 20, (column, row) => (column * 3 + row) % 7 == 0);

    // A world of 16-pixel cells in 8x8 tiles.
    private static (int Width, int Height, Func<int, int, bool> Cells) Tiles((int Width, int Height, Func<int, int, bool> Cells) world) =>
        (world.Width * 2, world.Height * 2, (column, row) => world.Cells(column / 2, row / 2));

    // A wide world and a tall one switch back and forth under a camera that follows a scout. Every time the picture
    // comes back on, the screen shows the active world's cells around the scout, from a camera within that world, and
    // collision answers from that world; video memory is written only in vertical blank, and nothing resets.
    //
    // The 30-cell case is runner-lift's: the cave of 96x60 tiles beside an exterior of 256x30, both padded to 256x60, so a
    // streamed column holds every one of the four-screen nametables' 60 rows (#2289); the scout enters it near its
    // bottom, so the camera shows rows 40 to 59, which the 20-cell world, 40 rows, never has.
    [Theory]
    [InlineData(20, 300)]
    [InlineData(30, 470)]
    public void Worlds_of_different_shapes_switch_with_the_camera_on_the_player_and_the_active_world_shown_and_collided(int tallCells, int firstSceneY)
    {
        var tall = Tall with { Height = tallCells };
        var source = StreamedWorldsSourceAt(firstSceneY);
        var directory = WriteTwoWorlds(Wide, tall, tilePixels: 16);
        try
        {
            var plan = Assert.IsType<NesActivatedMaps>(ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram.RuntimeBackground.ActivatedMaps);
            Assert.True(plan.PacksWorlds, "the scenes no longer stream, so the test no longer switches streamed scenes");
            Assert.True(
                Wide.Cells(5, 0) && !Tall.Cells(5, 0) && Wide.Cells(100, 0) && Tall.Cells(0, 7) && !Wide.Cells(0, 7) && Tall.Cells(45, 19),
                "Hits no longer asks for a cell of one scene only");

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
            var cpu = new NesTestCpu(build.Rom);
            var done = variables["game.done"].Address;
            var shownWorlds = new List<int>();
            var darkFrames = new List<int>();
            var dark = 0;
            var placing = new NesHeldPlaceCycles(cpu, build);
            for (var frame = 1; frame <= 3000 && cpu.Ram(done) != 1; frame++)
            {
                var wasRendering = cpu.RenderingEnabled;
                var darkBefore = dark;
                // The scout stays where the program put it before the switch until the switch ends.
                var (scoutX, scoutY) = (Word(cpu, variables["game.scout.x"].Address), Word(cpu, variables["game.scout.y"].Address));
                cpu.RunFrames(frame);
                placing.EndFrame();
                dark = cpu.RenderingEnabled ? 0 : dark + 1;
                if (wasRendering || !cpu.RenderingEnabled)
                {
                    continue;
                }

                // Before its first activation the program has no world to show (255).
                var world = cpu.Ram(build.RamAddress("world activation.ActiveWorld"));
                if (world == 255)
                {
                    continue;
                }

                darkFrames.Add(darkBefore);
                shownWorlds.Add(world);
                AssertShowsTheWorldAroundTheScout(
                    cpu,
                    Tiles(world == 0 ? Wide : tall),
                    scoutX,
                    scoutY,
                    $"frame {frame}, scene {world}");
            }

            Assert.Equal(1, cpu.Ram(done));
            AssertShowsTheWorldAroundTheScout(
                cpu,
                Tiles(Wide),
                Word(cpu, variables["game.scout.x"].Address),
                Word(cpu, variables["game.scout.y"].Address),
                "after the walk");
            Assert.Equal([1, 0, 1, 0], shownWorlds);
            Assert.Equal(
                [12, 19, 12, 19],
                new[] { "hits1", "hits2", "hits3", "hits4" }.Select(name => (int)cpu.Ram(variables["game." + name].Address)));
            // A quarter of a second, as in the sample (docs/SceneActivation.md): the far entries take 11 to 14 frames, most
            // of them the screen's 33 columns of the 256-column world, which the held camera writes 6 a frame (#3429);
            // walking there took about 60.
            Assert.All(darkFrames, frames => Assert.InRange(frames, 0, 15));
            // The far entries spend 15,000 to 20,000 cycles a frame on their columns and rows, in the frame's first call.
            Assert.InRange(placing.Most, 10_000, NesHeldPlaceCycles.MostAFrame);
            Assert.Equal(1, cpu.ResetCount);
            // Every write, turning rendering off for the switch and on again included, waits for the vertical blank.
            Assert.DoesNotContain(
                cpu.PpuWrites,
                write => cpu.IsUnsafe(write with { RenderingEnabled = write.RenderingEnabled || (write.Register == 0x2001 && (write.Value & 0x18) != 0) }));
            Assert.DoesNotContain(
                cpu.OamWrites,
                cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Scene.TileKindAt in a world of 320 tiles and then in a narrower one that activates after it, under a camera that
    // streams them packed (#2318): the wide world answers its kind at a column below 256, at 290 and at its last, and
    // none at a tile without one or past its end; the narrow world answers none at those pixels and its own kind where
    // it has one.
    [Fact]
    public void Tile_kinds_are_read_past_the_256th_column_of_a_wide_world_and_not_in_a_narrower_one_that_activates_after_it()
    {
        var wide = (Width: 160, Height: 15, Cells: (Func<int, int, bool>)((column, row) => (column + row) % 5 == 0));
        var directory = WriteTwoWorlds(wide, Tall, tilePixels: 16, kinds: true);
        string[] reads = ["Low", "High", "Last", "Sky", "Past", "Own"];
        string Fields(string prefix) => string.Concat(reads.Select(read => $"i16 {prefix}{read}; "));
        static string Reads(string prefix) =>
            $"{prefix}Low = Scene.TileKindAt(81, 1); {prefix}High = Scene.TileKindAt(2321, 1); " +
            $"{prefix}Last = Scene.TileKindAt(2553, 17); {prefix}Sky = Scene.TileKindAt(2337, 1); " +
            $"{prefix}Past = Scene.TileKindAt(2561, 1); {prefix}Own = Scene.TileKindAt(1, 113);";
        var source = ScriptedGame.Source(
            """
            SceneAsset Stage1 = Scene.Load("stage1.tmj");
            SceneAsset Stage2 = Scene.Load("stage2.tmj");

            enum TileKind { None, Mud }

            struct Scout : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
            }
            """,
            "Scout scout; u8 done; " + Fields("wide") + Fields("narrow"),
            "scout.x = 100; scout.y = 50; Camera.Follow(scout);",
            "scout.x = 2300; Scene.Activate(Stage1);",
            Reads("wide") + " scout.x = 100; Scene.Activate(Stage2);",
            Reads("narrow") + " done = 1;");
        try
        {
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
            var cpu = new NesTestCpu(build.Rom);
            for (var frame = 1; frame <= 3000 && cpu.Ram(variables["game.done"].Address) != 1; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(1, cpu.Ram(variables["game.done"].Address));
            string[] names = [.. new[] { "wide", "narrow" }.SelectMany(prefix => reads.Select(read => prefix + read))];
            Assert.Equal(
                "wideLow=1 wideHigh=1 wideLast=1 wideSky=0 widePast=0 wideOwn=0 narrowLow=0 narrowHigh=0 narrowLast=0 narrowSky=0 narrowPast=0 narrowOwn=1",
                string.Join(' ', names.Select(name => $"{name}={Word(cpu, variables["game." + name].Address)}")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A hall of 10x9 tiles of 16 pixels and a field of 48x24, which the camera streams as one 96x48 shape through the
    // four-screen nametables, as samples/top-down-rooms' rooms (#3328). In the hall, the second scene declared, SetTile
    // changes a cell of its own and none in the padding past its right or bottom edge. In the field the game turns the sky at tile (10, 10) into ground
    // with Scene.SetTile and collects the Coin at (12, 10), then walks far enough right for the
    // camera to write other columns over theirs, and back, so they stream in again. Both cells show, collide and read
    // as changed before and after the walk, and video memory is written only in the vertical blank.
    [Fact]
    public void A_tile_changed_and_one_collected_in_a_streamed_scene_stay_so_while_the_camera_scrolls_away_and_back()
    {
        int[] Map(int width, int height, Func<int, int, int> tile) =>
            [.. Enumerable.Range(0, width * height).Select(cell => tile(cell % width, cell / width))];
        object Property(string name, string value) => new { name, type = "string", value };
        object[] tiles =
        [
            new { id = 0, properties = new[] { Property("name", "sky") } },
            new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid"), Property("name", "ground") } },
            new { id = 2, properties = new[] { Property("kind", "Coin"), Property("collected", "sky") } },
        ];
        var directory = CollectiblePrograms.Worlds(
            "collectibles",
            16,
            ("hall.tmj", 10, 9, Map(10, 9, (_, row) => row == 8 ? 2 : 1), tiles),
            ("field.tmj", 48, 24, Map(48, 24, (column, row) => (column, row) switch
            {
                (_, 23) => 2,
                (12, 10) => 3,
                _ => 1,
            }), tiles));
        string Reads(string suffix) =>
            $"solid{suffix} = Scene.AabbTiles(160, 160, 16, 16, CollisionFlag.Solid) ? 1 : 0; coin{suffix} = Scene.TileKindAt(192, 160);";
        var source = ScriptedGame.Source(
            """
            SceneAsset Field = Scene.Load("field.tmj");
            SceneAsset Hall = Scene.Load("hall.tmj");

            enum TileKind { None, Coin }

            struct Scout : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
            }
            """,
            "Scout scout; u8 done; i16 hallIn; i16 hallRight; i16 hallBelow; i16 set; i16 taken; i16 again; " +
            "i16 solidBefore; i16 coinBefore; i16 solidAfter; i16 coinAfter; i16 solidBack; i16 coinBack;",
            "scout.x = 32; scout.y = 32; Camera.Follow(scout); Scene.Activate(Hall);",
            // A change queues its cell's four tiles, all a vertical blank redraws, so each waits for the queue to drain.
            "hallRight = Scene.SetTile(160, 32, \"ground\") ? 1 : 0;",
            ScriptedGame.Wait(4),
            "hallBelow = Scene.SetTile(32, 144, \"ground\") ? 1 : 0;",
            ScriptedGame.Wait(4),
            "hallIn = Scene.SetTile(32, 32, \"ground\") ? 1 : 0; scout.x = 200; scout.y = 160; Scene.Activate(Field);",
            Reads("Before") + " set = Scene.SetTile(160, 160, \"ground\") ? 1 : 0;",
            "taken = Scene.Collect(192, 160, 16, 16, TileKind.Coin);",
            ScriptedGame.Wait(4),
            Reads("After"),
            "if (scout.x < 740) { scout.x += 4; return; }",
            "if (scout.x > 200) { scout.x -= 4; return; }",
            ScriptedGame.Wait(4),
            Reads("Back") + " again = Scene.Collect(192, 160, 16, 16, TileKind.Coin); done = 1;");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        NesTestCpu cpu = new(build.Rom);

        // The four-screen nametables hold the field's 8x8 column c in ring column c mod 64 and its row r in ring row r.
        int Shown(int x, int y) => cpu.PpuVram((ushort)(0x2000 + ((x & 32) != 0 ? 0x400 : 0) + (y >= 30 ? 0x800 : 0) + y % 30 * 32 + (x & 31)));
        int[] Cell(int column, int row) =>
            [Shown(column * 2, row * 2), Shown(column * 2 + 1, row * 2), Shown(column * 2, row * 2 + 1), Shown(column * 2 + 1, row * 2 + 1)];
        void AssertShown(string when)
        {
            Assert.False(Cell(10, 9).SequenceEqual(Cell(10, 23)), $"{when}: the sky is not told from the ground; the test cannot see the change.");
            Assert.True(Cell(10, 10).SequenceEqual(Cell(10, 23)), $"{when}: the changed cell shows {string.Join(", ", Cell(10, 10))}, not the ground's {string.Join(", ", Cell(10, 23))}.");
            Assert.True(Cell(12, 10).SequenceEqual(Cell(12, 9)), $"{when}: the collected cell shows {string.Join(", ", Cell(12, 10))}, not the sky's {string.Join(", ", Cell(12, 9))}.");
        }

        var frame = 0;
        void RunUntil(string variable, int value)
        {
            while (++frame <= 3000 && cpu.Ram(variables[variable].Address) < value)
            {
                cpu.RunFrames(frame);
            }

            Assert.True(cpu.Ram(variables[variable].Address) >= value, $"The game did not reach {variable} {value} in 3000 frames.");
        }

        RunUntil("game.step", 9);
        AssertShown("Once the game changed them");
        RunUntil("game.done", 1);
        AssertShown("After the walk away and back");
        string[] names = ["hallIn", "hallRight", "hallBelow", "set", "taken", "again", "solidBefore", "coinBefore", "solidAfter", "coinAfter", "solidBack", "coinBack"];
        Assert.Equal(
            "hallIn=1 hallRight=0 hallBelow=0 set=1 taken=1 again=0 solidBefore=0 coinBefore=1 solidAfter=1 coinAfter=0 solidBack=1 coinBack=0",
            string.Join(' ', names.Select(name => $"{name}={Word(cpu, variables["game." + name].Address)}")));

        Assert.Equal(1, cpu.ResetCount);
        Assert.DoesNotContain(
            cpu.PpuWrites,
            write => cpu.IsUnsafe(write with { RenderingEnabled = write.RenderingEnabled || (write.Register == 0x2001 && (write.Value & 0x18) != 0) }));
    }

    private static readonly (int Width, int Height, Func<int, int, bool> Cells) Narrow = (10, 15, (column, row) => (column * 3 + row) % 7 == 0);

    // Over a repeating wide world a camera that keeps a lead wraps freely past both ends (#4035), though the program
    // also packs a narrow shown-once world. After the switch from the wide world to one under 32 columns, the camera
    // walks wherever it is asked
    // over the narrow world (#3540): right of its edge, past the end of the wide world, left of its first column and
    // back over it. Each X reads back, and the screen shows the world once, as the activation showed it, palettes
    // included, and the screen colour on every other column: the world shows once, and the camera's column does not
    // count round at its width (#3522). Its camera boxes find the world's tiles where the screen shows them and nothing
    // elsewhere. The narrow world's 22 columns leave its last attribute block two columns outside it, beside its last
    // column of tiles of a second palette, which no column outside the world repaints. The wide world's 256 columns
    // keep the camera's column in a word, its 100 in a byte, which a program with a narrow world widens to a word.
    // Both worlds are 60 rows tall, as the sample's tower is, and the camera shows their lower half too, where the
    // blank columns left of the narrow world show the screen colour on every row of the band.
    [Theory]
    [InlineData(128)]
    [InlineData(50)]
    public void A_camera_that_keeps_a_lead_walks_past_a_narrow_active_worlds_ends_onto_the_backdrop(int wideCells)
    {
        var narrow = Narrow with { Width = 11, Height = 30 };
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Wide = Scene.Load("stage1.tmj");
            SceneAsset Narrow = Scene.Load("stage2.tmj");

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Wide);
                Camera.Init({{wideCells * 2}}, 0, 60);
                i16 target = 0;
                i16 targetY = 0;
                i16 shownX = 0;
                i16 shownY = 0;
                i16 hits = 0;
                u8 activate = 0;
                while (true)
                {
                    if (activate == 1)
                    {
                        Scene.BeginActivate(Narrow);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                        activate = 2;
                    }

                    Camera.SetPosition(target, targetY);
                    Video.WaitVBlank();
                    Camera.Apply();
                    shownX = Camera.X();
                    shownY = Camera.Y();
                    i16 count = 0;
                    u8 sx = 0;
                    i16 lineY = shownY + 40;
                    while (sx < 248) { count += Camera.AabbTiles(sx, lineY, 2, 2, 4); sx += 8; }
                    hits = count;
                }
            }
            """;
        var directory = WriteTwoWorlds(Wide with { Width = wideCells, Height = 30 }, narrow, tilePixels: 16);
        try
        {
            // Every cell of the narrow world but those of its first column takes a second tile, of three other colours,
            // which the world gives another palette than the first.
            string[] Cell(params string[] rows) => [.. rows.Concat(rows).Select(row => row + row)];
            (byte R, byte G, byte B, byte A)[] colours =
            [
                (0x00, 0x00, 0x00, 0x00), (0xAB, 0xE7, 0xFF, 0xFF), (0x83, 0xD3, 0x13, 0xFF), (0xAB, 0x00, 0x13, 0xFF),
                (0xFF, 0x00, 0xFF, 0xFF), (0x00, 0x00, 0xFF, 0xFF), (0xFF, 0xFF, 0x00, 0xFF),
            ];
            NesTestAssets.WriteSpritePngFile(
                directory,
                "stage2.png",
                16,
                16,
                colours,
                Cell("66666666", "66666666", "64444446", "64555546", "64555546", "64444446", "66666666", "66666666"),
                Cell("33333333", "33333333", "31111113", "31222213", "31222213", "31111113", "33333333", "33333333"));
            var path = Path.Combine(directory, "stage2.tmj");
            var map = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            var tileset = map["tilesets"]![0]!;
            tileset["tilecount"] = 2;
            tileset["columns"] = 2;
            tileset["imagewidth"] = 32;
            var data = map["layers"]![0]!["data"]!.AsArray();
            foreach (var cell in Enumerable.Range(0, data.Count).Where(cell => cell % narrow.Width != 0))
            {
                data[cell] = (int)data[cell]! * 2;
            }

            File.WriteAllText(path, map.ToJsonString());

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            void WalkTo(int requested, int stands, int y = 0)
            {
                cpu.SetRam(Address("target"), (byte)requested);
                cpu.SetRam((ushort)(Address("target") + 1), (byte)(requested >> 8));
                cpu.SetRam(Address("targetY"), (byte)y);
                cpu.SetRam((ushort)(Address("targetY") + 1), (byte)(y >> 8));
                for (var walked = 0; walked < 1500 && ((short)Word(cpu, Address("shownX")) != stands || Word(cpu, Address("shownY")) != y); walked++)
                {
                    cpu.RunFrames(++frame);
                }

                for (var settle = 0; settle < 4; settle++)
                {
                    cpu.RunFrames(++frame);
                }

                Assert.True(stands == (short)Word(cpu, Address("shownX")), $"the camera asked for X {requested} stands at X {(short)Word(cpu, Address("shownX"))}, not {stands}.");
                Assert.True(y == Word(cpu, Address("shownY")), $"the camera asked for Y {y} stands at Y {Word(cpu, Address("shownY"))}.");
            }

            // Over the repeating wide world, once the program runs its loop, the camera walks past both ends (#4035).
            for (; frame < 60; frame++)
            {
                cpu.RunFrames(frame + 1);
            }

            var wideEnd = (wideCells * 2 - 32) * 8;
            foreach (var (requested, stands) in new[] { (wideEnd + 64, wideEnd + 64), (-48, -48), (0, 0) })
            {
                WalkTo(requested, stands);
            }

            cpu.SetRam(Address("activate"), 1);
            for (var activation = 0; activation < 600 && cpu.Ram(Address("activate")) != 2; activation++)
            {
                cpu.RunFrames(++frame);
            }

            Assert.Equal(1, cpu.Ram(build.RamAddress("world activation.ActiveWorld")));
            var tiles = Tiles(narrow);
            // The activation's picture of the world's 480 lines from X 0, where the program's camera walks from the
            // centred start: the upper half as it shows, the lower one from Y 240. The X the program read before the
            // activation is not the camera's any more.
            cpu.SetRam(Address("shownX"), 0x7F);
            WalkTo(0, 0);
            var activated = Enumerable.Range(0, tiles.Width * 8).Select(x => Enumerable.Range(0, 240).Select(y => cpu.BackgroundColor(x, y)).ToList()).ToArray();
            WalkTo(0, 0, 240);
            foreach (var x in Enumerable.Range(0, tiles.Width * 8))
            {
                activated[x].AddRange(Enumerable.Range(0, 240).Select(y => cpu.BackgroundColor(x, y)));
            }

            WalkTo(0, 0);
            var firstPalette = Enumerable.Range(0, 4).Select(index => (uint)cpu.PpuVram((ushort)(0x3F00 + index))).ToArray();
            Assert.True(
                activated[^16..].Any(column => column.Any(colour => !firstPalette.Contains(colour))),
                "The narrow world's last column shows only colours of the first palette, so the test no longer sees its attribute block.");
            foreach (var (cameraX, cameraY) in new[] { (200, 0), (2048, 0), (-48, 0), (-48, 240), (-1000, 240), (-1000, 0), (0, 0) })
            {
                WalkTo(cameraX, cameraX, cameraY);
                var context = $"the camera asked for X {cameraX}, Y {cameraY}";
                AssertShowsTheWorldAroundTheScout(cpu, tiles, cameraX, cameraY + 8, context, leavesTheWorld: true);
                var changed = (
                    from x in Enumerable.Range(0, 256)
                    where cameraX + x >= 0 && cameraX + x < activated.Length
                    from y in Enumerable.Range(0, 240)
                    where cpu.BackgroundColor(x, y) != activated[cameraX + x][cameraY + y]
                    select $"{cameraX + x},{cameraY + y}").ToArray();
                Assert.True(changed.Length == 0, $"{context}: {changed.Length} pixels of the world differ from the activation's picture, first {string.Join(' ', changed.Take(8))}.");
                // A box 2 pixels wide at each eighth screen pixel of line 40.
                var shown = Enumerable.Range(0, 31).Count(box => (cameraX + box * 8) / 8 is var column && column >= 0 && column < tiles.Width && tiles.Cells(column, (cameraY + 40) / 8));
                Assert.True(shown == (short)Word(cpu, Address("hits")), $"{context}: the camera boxes find {(short)Word(cpu, Address("hits"))} tiles, not the {shown} the screen shows.");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }


    // A narrow world of 16 columns packed beside one of 32 that repeats, so that the activation keeps in RAM which the
    // active one does, or beside a shorter one of its own width or of 24 columns, which shows once too. A camera that
    // streams no columns, placed at X -64 over the narrow one, reads that X back, shows the screen colour left and
    // right of the world and the world between, and its camera boxes find the world's tile and nothing on either side.
    // Asked for X -400, it stops at the active narrow world's own width less the ring's 64 columns, in pixels: -384
    // (#3522, #3612, #3902), and shows the screen colour there.
    [Theory]
    [InlineData(32, 30, -384)]
    [InlineData(16, 20, -384)]
    [InlineData(24, 20, -384)]
    public void A_still_camera_left_of_a_narrow_active_world_shows_and_finds_it_once(int otherWidth, int otherHeight, int stopsAt)
    {
        var repeatWide = otherWidth >= 32 ? "Scene.RepeatHorizontally(Wide);" : "";
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Wide = Scene.Load("stage1.tmj");
            SceneAsset Narrow = Scene.Load("stage2.tmj");

            void Main()
            {
                Video.Init();
                {{repeatWide}}
                Scene.BeginActivate(Narrow);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                u8 frames = 0;
                i16 cameraX = -64;
                while (frames < 70) { Camera.SetPosition(cameraX, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 shownX = Camera.X();
                i16 left = 0;
                i16 right = 0;
                u8 sx = 0;
                while (sx < 64) { left += Camera.AabbTiles(sx, 40, 2, 2, 4); sx += 8; }
                sx = 192;
                while (sx < 248) { right += Camera.AabbTiles(sx, 40, 2, 2, 4); sx += 8; }
                i16 inside = Camera.AabbTiles(90, 40, 2, 2, 4);
                u8 done = 1;
                cameraX = -400;
                frames = 0;
                while (frames < 70) { Camera.SetPosition(cameraX, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 stoppedX = Camera.X();
                done = 2;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        (int Width, int Height, Func<int, int, bool> Cells) narrow = (16, 30, (column, row) => (column * 3 + row) % 7 == 0);
        var directory = WriteTwoWorlds((otherWidth, otherHeight, (column, row) => (column + row) % 5 == 0), narrow, tilePixels: 8);
        try
        {
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 1;
            for (; frame <= 600 && cpu.Ram(Address("done")) != 1; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(1, cpu.Ram(Address("done")));
            AssertShowsTheWorldAroundTheScout(cpu, narrow, 0, 8, "a still camera at X -64", leavesTheWorld: true);
            // Row 5 holds the world's tile at its column 3, screen X 88, and at column 10, on the screen's left past
            // the world's 16 columns counted round.
            Assert.Equal(
                "shownX=-64 left=0 right=0 inside=1",
                string.Join(' ', new[] { "shownX", "left", "right", "inside" }.Select(name => $"{name}={(short)Word(cpu, Address(name))}")));
            for (; frame <= 1200 && cpu.Ram(Address("done")) != 2; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(2, cpu.Ram(Address("done")));
            Assert.Equal(stopsAt, (short)Word(cpu, Address("stoppedX")));
            AssertShowsTheWorldAroundTheScout(cpu, narrow, stopsAt + 128, 8, $"a still camera stopped at X {stopsAt}", leavesTheWorld: true);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Packed worlds of 32 columns divide the 64-column still ring and repeat horizontally, so the camera keeps its
    // signed 16-bit X word: asked for X -64, it reads -64 as on Game Boy and Master System (#2297, #3522).
    [Fact]
    public void A_still_camera_over_packed_worlds_of_32_columns_keeps_its_signed_x()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Short = Scene.Load("stage1.tmj");
            SceneAsset Tall = Scene.Load("stage2.tmj");

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Short);
                Scene.RepeatHorizontally(Tall);
                Scene.BeginActivate(Tall);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                u8 frames = 0;
                i16 cameraX = -64;
                while (frames < 70) { Camera.SetPosition(cameraX, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 shownX = Camera.X();
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var directory = WriteTwoWorlds((32, 20, (column, row) => (column + row) % 5 == 0), (32, 30, (column, row) => (column * 3 + row) % 7 == 0), tilePixels: 8);
        try
        {
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            for (var frame = 1; frame <= 600 && cpu.Ram(Address("done")) != 1; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(1, cpu.Ram(Address("done")));
            Assert.Equal(-64, (short)Word(cpu, Address("shownX")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The active world is 4 cells of 16 pixels, 8 columns, and the widest 128 cells, 256 columns, whose camera keeps
    // its column in a word. The narrow world shows once, so a box past its edge, at column 25 or 8, finds nothing, as
    // the screen shows nothing there, and one on its first column finds it (#3522).
    [Fact]
    public void A_camera_box_past_a_narrow_active_worlds_edge_finds_nothing_when_the_widest_world_has_256_columns()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Wide = Scene.Load("stage1.tmj");
            SceneAsset Narrow = Scene.Load("stage2.tmj");

            void Main()
            {
                Video.Init();
                Camera.Init(256, 0, 30);
                Camera.SetPosition(0, 0);
                Video.WaitVBlank();
                Camera.Apply();
                Scene.BeginActivate(Narrow);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                u8 frames = 0;
                while (frames < 70) { Camera.SetPosition(0, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                u8 sx = 200;
                i16 far = Camera.AabbTiles(sx, 40, 2, 2, 4);
                sx = 64;
                i16 near = Camera.AabbTiles(sx, 40, 2, 2, 4);
                sx = 4;
                i16 first = Camera.AabbTiles(sx, 40, 2, 2, 4);
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var directory = WriteTwoWorlds((128, 15, (column, row) => (column + row) % 5 == 0), (4, 15, (column, _) => column == 0), tilePixels: 16);
        try
        {
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            for (var frame = 1; frame <= 600 && cpu.Ram(Address("done")) != 1; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(1, cpu.Ram(Address("done")));
            Assert.Equal(
                (0, 0, 1),
                (cpu.Ram(Address("far")), cpu.Ram(Address("near")), cpu.Ram(Address("first"))));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // What a streamed program cannot do yet, or a world past its own limits, stays a compile error that names the world
    // and says why, though the camera streams the worlds: the files of the program written by the key, the world it
    // names and the clause that tells the cause.
    private static readonly Dictionary<string, (Func<string> Directory, string World, string Clause, string Map, string Code)> RejectedStreamedPrograms = new()
    {
        ["background layer"] = (
            () => StreamedDirectory(stage1: map =>
            {
                var cells = (int)map["width"]! * (int)map["height"]!;
                map["layers"]!.AsArray().Insert(1, new JsonObject
                {
                    ["type"] = "tilelayer",
                    ["name"] = "background",
                    ["width"] = map["width"]!.DeepClone(),
                    ["height"] = map["height"]!.DeepClone(),
                    ["data"] = new JsonArray([.. Enumerable.Range(0, cells).Select(cell => (JsonNode)(cell == 0 ? 1 : 0))]),
                });
            }),
            "SceneAsset 'Stage1'", "has a background layer", "stage1.tmj", DiagnosticCodes.ResourceContentInvalid),
        ["stream row"] = (
            () => StreamedDirectory(stage2: map => map["properties"]![0]!["value"] = 1),
            "SceneAsset 'Stage2'", "start at one stream row", "stage2.tmj", DiagnosticCodes.ResourceContentInvalid),
        ["tile size"] = (
            () => StreamedDirectory(stage2: map =>
            {
                map["tilewidth"] = 8;
                map["tileheight"] = 8;
                var tileset = map["tilesets"]![0]!;
                tileset["tilewidth"] = 8;
                tileset["tileheight"] = 8;
                tileset["tilecount"] = 4;
                tileset["columns"] = 2;
            }),
            "SceneAsset 'Stage2'", "one tile size", "stage2.tmj", DiagnosticCodes.ResourceContentInvalid),
        ["rows below the stream row"] = (
            () => StreamedDirectory(tall: Tall with { Height = 31 }),
            "SceneAsset 'Stage2' is 96x62 tiles from row 0", "rows below its stream row", "stage2.tmj", DiagnosticCodes.ResourceLimitExceeded),
    };

    public static TheoryData<string> RejectedStreamedProgramNames => new([.. RejectedStreamedPrograms.Keys]);

    [Theory]
    [MemberData(nameof(RejectedStreamedProgramNames))]
    public void A_streamed_world_past_its_own_limits_is_rejected_by_name_and_cause(string program)
    {
        var (writeDirectory, world, clause, map, code) = RejectedStreamedPrograms[program];
        var directory = writeDirectory();
        try
        {
            var error = DiagnosticAssert.ThrowsAt(
                () => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(StreamedWorldsSource, directory), code, $"Scene.Load(\"{map}\")");

            Assert.Contains(world, error.Message, StringComparison.Ordinal);
            Assert.Contains(clause, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The streamed worlds' files, each map edited by the action given for it.
    private static string StreamedDirectory(
        Action<JsonObject>? stage1 = null,
        Action<JsonObject>? stage2 = null,
        (int Width, int Height, Func<int, int, bool> Cells)? tall = null)
    {
        var directory = WriteTwoWorlds(Wide, tall ?? Tall, tilePixels: 16);
        foreach (var (name, edit) in new[] { ("stage1.tmj", stage1), ("stage2.tmj", stage2) })
        {
            if (edit is null)
            {
                continue;
            }

            var path = Path.Combine(directory, name);
            var map = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            edit(map);
            File.WriteAllText(path, map.ToJsonString());
        }

        return directory;
    }

    // A program of several worlds, or that activates one, whose camera does not scroll them keeps each whole in the two
    // nametables: one past their surface, or of another shape than the first, is a compile error that names the world
    // and its size and says what to write instead. A camera that scrolls them streams them instead, whatever their
    // shapes (Worlds_of_different_shapes_switch_with_the_camera_on_the_player_and_the_active_world_shown_and_collided).
    [Theory]
    [InlineData(300, DiagnosticCodes.ResourceLimitExceeded, "each is at most 64 8x8 columns wide and 30 rows high; SceneAsset 'Stage2' is 300x1 tiles from row 0")]
    [InlineData(2, DiagnosticCodes.ResourceContentInvalid, "all of them share one width, height and stream row; SceneAsset 'Stage1' is 1x1 tiles from row 0 and SceneAsset 'Stage2' is 2x1 tiles from row 0")]
    public void A_world_the_nametables_cannot_hold_whole_is_rejected_by_name_and_size(int stage2Width, string code, string expected)
    {
        var directory = WriteTwoWorlds(stage2Width);
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");

                                  void Main()
                                  {
                                      Video.Init();
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      bool hit = Scene.AabbTiles(0, 0, 8, 8, 4);
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;

            var error = DiagnosticAssert.ThrowsAt(
                () => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory), code, "Scene.Load(\"stage2.tmj\")");

            Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The picture the scroll registers show: the camera whose x leaves the scout on screen, inside the world's width
    // unless it leaves the world, and whose y the scroll shows, inside its height, with each whole cell on screen
    // showing the world's tile where it has one and the backdrop elsewhere, outside the world included.
    private static void AssertShowsTheWorldAroundTheScout(
        NesTestCpu cpu,
        (int Width, int Height, Func<int, int, bool> Cells) world,
        int scoutX,
        int scoutY,
        string context,
        bool leavesTheWorld = false)
    {
        var shownX = (cpu.PpuControl & 1) * 256 + cpu.ScrollX;
        var cameraX = scoutX - ((scoutX - shownX) % 512 + 512) % 512;
        var cameraY = ((cpu.PpuControl >> 1) & 1) * 240 + cpu.ScrollY;
        Assert.True(
            scoutX - cameraX < 256 && scoutY - cameraY is >= 0 and < 240,
            $"{context}: the camera at {cameraX},{cameraY} does not show the scout at {scoutX},{scoutY}.");
        Assert.True(
            leavesTheWorld || (cameraX >= 0 && cameraX <= world.Width * 8 - 256 && cameraY <= world.Height * 8 - 240),
            $"{context}: the camera at {cameraX},{cameraY} leaves the {world.Width}x{world.Height} scene.");
        // A world's tile, unlike the empty one, has a pixel of another color than the backdrop.
        var backdrop = cpu.PpuVram(0x3F00);
        bool Filled(int x, int y) => Enumerable.Range(0, 64).Any(pixel => cpu.BackgroundColor(x + pixel % 8, y + pixel / 8) != backdrop);
        var wrong = (
            from y in Enumerable.Range(0, 30).Select(row => row * 8 + (8 - cameraY % 8) % 8).Where(y => y <= 232)
            from x in Enumerable.Range(0, 32).Select(column => column * 8 + (8 - cameraX % 8) % 8).Where(x => x <= 248)
            let column = (cameraX + x) / 8
            let row = (cameraY + y) / 8
            where (column >= 0 && column < world.Width && row < world.Height && world.Cells(column, row)) != Filled(x, y)
            select $"{column},{row}").ToArray();
        Assert.True(wrong.Length == 0, $"{context}: {wrong.Length} cells on screen do not show the scene's, first {string.Join(' ', wrong.Take(8))}.");
    }

    private static int Word(NesTestCpu cpu, ushort address) =>
        cpu.Ram(address) | cpu.Ram((ushort)(address + 1)) << 8;

    // stage1 a cell and stage2 a row of stage2Width cells; a camera that does not scroll shows a one-cell scene centred,
    // at screen X 128 (#3611).
    private static string WriteTwoWorlds(int stage2Width = 1) =>
        WriteTwoWorlds((1, 1, (_, _) => true), (stage2Width, 1, (_, _) => true), tilePixels: 8);

    // stage1 and stage2, each of its width and height in cells of tilePixels, 8 or 16, with its tile and its collision
    // flag on the cells its predicate names and the empty tile elsewhere.
    private static string WriteTwoWorlds(
        (int Width, int Height, Func<int, int, bool> Cells) stage1,
        (int Width, int Height, Func<int, int, bool> Cells) stage2,
        int tilePixels,
        bool kinds = false)
    {
        // A 16-pixel tile repeats the 8x8 one in each quarter.
        string[] Tile(params string[] rows) => tilePixels == 8 ? rows : [.. rows.Concat(rows).Select(row => row + row)];

        var stage1Palette = new[]
        {
            (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
            (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF, A: (byte)0xFF),
            (R: (byte)0xB8, G: (byte)0xB8, B: (byte)0xB8, A: (byte)0xFF),
            (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
        };
        var stage2Palette = new[]
        {
            (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
            (R: (byte)0xAB, G: (byte)0xE7, B: (byte)0xFF, A: (byte)0xFF),
            (R: (byte)0x83, G: (byte)0xD3, B: (byte)0x13, A: (byte)0xFF),
            (R: (byte)0xAB, G: (byte)0x00, B: (byte)0x13, A: (byte)0xFF),
        };
        var directory = NesTestAssets.WriteSpritePng(
            "stage1.png",
            tilePixels,
            tilePixels,
            stage1Palette,
            Tile("11111111", "12222221", "12333321", "12333321", "12333321", "12333321", "12222221", "11111111"));
        NesTestAssets.WriteSpritePngFile(
            directory,
            "stage2.png",
            tilePixels,
            tilePixels,
            stage2Palette,
            Tile("33333333", "33333333", "31111113", "31222213", "31222213", "31111113", "33333333", "33333333"));
        WriteMap(directory, "stage1", collision: 1, stage1.Width, stage1.Height, stage1.Cells, tilePixels, kinds);
        WriteMap(directory, "stage2", collision: 4, stage2.Width, stage2.Height, stage2.Cells, tilePixels, kinds);
        return directory;
    }

    // outside.tmj and cave.tmj: 11 tiles of 24x8, 33 8x8 cells, more than a vertical blank rewrites, so their
    // animations switch CHR pages. Tiles 0 and 8 alternate across the row and animate through 8 and 16 frames of a
    // mark one column further on each; the cave's art differs from the outside's by a line along its top.
    private static string WriteBankedAnimatedWorlds(int eightFramesMs, int sixteenFramesMs, int outsideTiles = 11, int caveTiles = 11, int caveRows = 1)
    {
        (byte R, byte G, byte B, byte A)[] palette = [(0, 0, 0, 0), (255, 255, 255, 255), (184, 184, 184, 255), (0, 0, 0, 255)];
        string[][] Frames(bool topLine) =>
        [
            .. Enumerable.Range(0, 24).Select(frame => Enumerable.Range(0, 8)
                .Select(y => new string([.. Enumerable.Range(0, 24).Select(x => x == frame ? '2' : topLine && y == 0 ? '3' : '1')]))
                .ToArray()),
        ];
        string Animation(int first, int frames, int milliseconds) =>
            string.Join(", ", Enumerable.Range(first, frames).Select(tile => $$"""{ "tileid": {{tile}}, "duration": {{milliseconds}} }"""));

        var directory = NesTestAssets.WriteSpritePng("outside.png", 24, 8, palette, Frames(topLine: false));
        NesTestAssets.WriteSpritePngFile(directory, "cave.png", 24, 8, palette, Frames(topLine: true));
        foreach (var (name, tiles, rows) in new[] { ("outside", outsideTiles, 1), ("cave", caveTiles, caveRows) })
        {
            File.WriteAllText(
                Path.Combine(directory, name + ".tmj"),
                $$"""
                  {
                    "type": "map", "orientation": "orthogonal", "infinite": false,
                    "width": {{tiles}}, "height": {{rows}}, "tilewidth": 24, "tileheight": 8,
                    "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                    "tilesets": [
                      {
                        "firstgid": 1, "name": "{{name}}", "tilewidth": 24, "tileheight": 8, "tilecount": 24, "columns": 24,
                        "image": "{{name}}.png", "imagewidth": 576, "imageheight": 8,
                        "tiles": [
                          { "id": 0, "animation": [{{Animation(0, 8, eightFramesMs)}}] },
                          { "id": 8, "animation": [{{Animation(8, 16, sixteenFramesMs)}}] }
                        ]
                      }
                    ],
                    "layers": [
                      { "type": "tilelayer", "name": "scene", "width": {{tiles}}, "height": {{rows}}, "data": [{{string.Join(',', Enumerable.Range(0, tiles * rows).Select(x => x % 2 == 0 ? 1 : 9))}}] }
                    ]
                  }
                  """);
        }

        return directory;
    }

    // outside.tmj (50x15 of 16x16 -> 100x30) and cave.tmj (40x20 of 16x16 -> 80x40): distinct 16x16 frame tiles so each
    // frame has its own CHR tile id. Cave animates three cells ((2,2), (33,2), (36,2)) over 3 frames; Outside animates
    // either two cells ((35,2), (38,2)) over 3 frames (smaller R6 table than Cave's) or 10 cells over 2 frames (CHR-banked).
    private static string WriteStreamedSparseAnimatedWorlds(bool outsideUsesChrBanks)
    {
        (byte R, byte G, byte B, byte A)[] palette = [(0, 0, 0, 0), (255, 255, 255, 255), (184, 184, 184, 255), (0, 0, 0, 255)];
        static string[][] Frames(char fill) =>
        [
            .. Enumerable.Range(0, 3).Select(frame => Enumerable.Range(0, 16)
                .Select(y => new string([.. Enumerable.Range(0, 16).Select(x => (x % 8) == frame + 1 && (y % 8) == frame + 1 ? '3' : fill)]))
                .ToArray()),
        ];

        var directory = NesTestAssets.WriteSpritePng("outside.png", 16, 16, palette, Frames('1'));
        NesTestAssets.WriteSpritePngFile(directory, "cave.png", 16, 16, palette, Frames('2'));

        void WriteAnimatedMap(string name, int width, int height, int frameCount, params (int X, int Y)[] placements)
        {
            var data = new int[width * height];
            foreach (var (x, y) in placements)
            {
                data[y * width + x] = 1;
            }

            var framesJson = string.Join(", ", Enumerable.Range(0, frameCount).Select(frame => $$"""{ "tileid": {{frame}}, "duration": 100 }"""));
            File.WriteAllText(
                Path.Combine(directory, name + ".tmj"),
                $$"""
                  {
                    "type": "map", "orientation": "orthogonal", "infinite": false,
                    "width": {{width}}, "height": {{height}}, "tilewidth": 16, "tileheight": 16,
                    "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                    "tilesets": [
                      {
                        "firstgid": 1, "name": "{{name}}", "tilewidth": 16, "tileheight": 16, "tilecount": 3, "columns": 3,
                        "image": "{{name}}.png", "imagewidth": 48, "imageheight": 16,
                        "tiles": [{ "id": 0, "animation": [{{framesJson}}] }]
                      }
                    ],
                    "layers": [
                      { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{string.Join(',', data)}}] }
                    ]
                  }
                  """);
        }

        if (outsideUsesChrBanks)
        {
            WriteAnimatedMap("outside", 50, 15, frameCount: 2, [.. Enumerable.Range(0, 10).Select(x => (x, 2))]);
        }
        else
        {
            WriteAnimatedMap("outside", 50, 15, frameCount: 3, (35, 2), (38, 2));
        }

        WriteAnimatedMap("cave", 40, 20, frameCount: 3, (2, 2), (33, 2), (36, 2));
        return directory;
    }

    // wide.tmj (48x15 of 16x16 -> 96x30, static) and loop.tmj (16x15 of 16x16 -> 32x30, 3-frame animation at (0,1) and
    // (15,1) so horizontal repeat aliases them into columns 32..33 and 62..63 of the 64-column ring).
    private static string WriteWideAndRepeatingAnimatedWorlds()
    {
        (byte R, byte G, byte B, byte A)[] palette = [(0, 0, 0, 0), (255, 255, 255, 255), (184, 184, 184, 255), (0, 0, 0, 255)];
        string[][] frames =
        [
            .. Enumerable.Range(0, 3).Select(frame => Enumerable.Range(0, 16)
                .Select(y => new string([.. Enumerable.Range(0, 16).Select(x => (x % 8) == frame + 1 && (y % 8) == frame + 1 ? '3' : '1')]))
                .ToArray()),
        ];

        var directory = NesTestAssets.WriteSpritePng("wide.png", 16, 16, palette, frames[0]);
        NesTestAssets.WriteSpritePngFile(directory, "loop.png", 16, 16, palette, frames);

        var wideData = new int[48 * 15];
        wideData[0] = 1;
        File.WriteAllText(
            Path.Combine(directory, "wide.tmj"),
            $$"""
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 48, "height": 15, "tilewidth": 16, "tileheight": 16,
                "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                "tilesets": [
                  { "firstgid": 1, "name": "wide", "tilewidth": 16, "tileheight": 16, "tilecount": 1, "columns": 1, "image": "wide.png", "imagewidth": 16, "imageheight": 16 }
                ],
                "layers": [
                  { "type": "tilelayer", "name": "scene", "width": 48, "height": 15, "data": [{{string.Join(',', wideData)}}] }
                ]
              }
              """);

        var loopData = new int[16 * 15];
        loopData[1 * 16 + 0] = 1;
        loopData[1 * 16 + 15] = 1;
        File.WriteAllText(
            Path.Combine(directory, "loop.tmj"),
            $$"""
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 16, "height": 15, "tilewidth": 16, "tileheight": 16,
                "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                "tilesets": [
                  {
                    "firstgid": 1, "name": "loop", "tilewidth": 16, "tileheight": 16, "tilecount": 3, "columns": 3,
                    "image": "loop.png", "imagewidth": 48, "imageheight": 16,
                    "tiles": [{ "id": 0, "animation": [{ "tileid": 0, "duration": 100 }, { "tileid": 1, "duration": 100 }, { "tileid": 2, "duration": 100 }] }]
                  }
                ],
                "layers": [
                  { "type": "tilelayer", "name": "scene", "width": 16, "height": 15, "data": [{{string.Join(',', loopData)}}] }
                ]
              }
              """);
        return directory;
    }

    private static void WriteMap(string directory, string name, int collision, int width, int height, Func<int, int, bool> cells, int tilePixels, bool kinds = false)
    {
        // The tile's kind, Mud, when the world is to answer Scene.TileKindAt.
        var tileKind = kinds ? """, "tiles": [{ "id": 0, "properties": [{ "name": "kind", "type": "string", "value": "Mud" }] }]""" : "";
        var filled = Enumerable.Range(0, width * height).Select(cell => cells(cell % width, cell / width)).ToArray();
        var world = string.Join(',', filled.Select(tile => tile ? 1 : 0));
        var collisions = string.Join(',', filled.Select(tile => tile ? collision : 0));
        var actorLayer = name == "stage1" ? "stage1Actors" : "stage2Actors";
        var actorType = name == "stage1" ? "Crawler" : "Bat";
        File.WriteAllText(
            Path.Combine(directory, name + ".tmj"),
            $$"""
              {
                "type": "map",
                "orientation": "orthogonal",
                "infinite": false,
                "width": {{width}},
                "height": {{height}},
                "tilewidth": {{tilePixels}},
                "tileheight": {{tilePixels}},
                "properties": [
                  { "name": "retrosharpStreamY", "type": "int", "value": 0 }
                ],
                "tilesets": [
                  {
                    "firstgid": 1,
                    "name": "{{name}}",
                    "tilewidth": {{tilePixels}},
                    "tileheight": {{tilePixels}},
                    "tilecount": 1,
                    "columns": 1,
                    "image": "{{name}}.png",
                    "imagewidth": {{tilePixels}},
                    "imageheight": {{tilePixels}}{{tileKind}}
                  }
                ],
                "layers": [
                  { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{world}}] },
                  { "type": "tilelayer", "name": "collision", "width": {{width}}, "height": {{height}}, "data": [{{collisions}}] },
                  {
                    "type": "objectgroup",
                    "name": "{{actorLayer}}",
                    "objects": [
                      { "id": 1, "type": "{{actorType}}", "x": 0, "y": 8 }
                    ]
                  }
                ]
              }
              """);
    }

    // 14 packed activation scenes (80x30 8x8 tiles each) must share the single pinned R7 bank (bank 1) rather than
    // cloning an 8 KiB bank per extra scene (#4572): each extra scene adds well under 2 KiB of fixed PRG overhead
    // beyond its own pack, R7 stays on bank 1 across every transition, and scenes 0, 6, and 13 show and collide
    // their own tiles.
    [Fact]
    public void Twelve_plus_packed_scenes_share_one_pinned_r7_bank_below_two_kib_overhead_per_scene()
    {
        const int baselineRooms = 2;
        const int scaledRooms = 14;
        const int extraRooms = scaledRooms - baselineRooms;
        var directory = WriteManyPackedRooms(scaledRooms, widthCells: 40, heightCells: 15, tilePixels: 16);
        try
        {
            var source2 = BuildManyRoomsSource(baselineRooms, visitIndices: [0, 1]);
            var source14 = BuildManyRoomsSource(scaledRooms, visitIndices: [0, 6, 13]);

            var plan14 = Assert.IsType<NesActivatedMaps>(ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source14,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram.RuntimeBackground.ActivatedMaps);
            Assert.True(plan14.PacksWorlds, "the 14-room program no longer uses packed activation worlds");
            Assert.Equal(scaledRooms, plan14.Worlds.Count);

            var build2 = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source2, directory);
            var build14 = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source14, directory);
            var capacity2 = NesCapacityReportProjection.Create(build2);
            var capacity14 = NesCapacityReportProjection.Create(build14);

            // Without 8 KiB R7 cloning per room, 14 small packed rooms fit easily in 256 KiB PRG (instead of 512 KiB).
            Assert.True(
                capacity14.PrgRomSizeBytes <= 256 * 1_024,
                $"14 packed rooms needed {capacity14.PrgRomSizeBytes} PRG bytes; expected <= 256 KiB once 8 KiB R7 clones are gone.");

            var tableSegments = build14.Report.Segments
                .Where(segment => segment.Owner.StartsWith("world-activation-tables:", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(scaledRooms, tableSegments.Length);
            // Room 13's tables segment must sit in a non-zero R6 bank so streaming Room 13 exercises ActiveTablesBank switching.
            Assert.NotEqual(0, tableSegments[scaledRooms - 1].PhysicalBank);

            var fixedDeltaPerExtraRoom = (capacity14.FixedRegion.UsedBytes - capacity2.FixedRegion.UsedBytes) / (double)extraRooms;
            var pinnedDeltaPerExtraRoom = (capacity14.Attribution.PinnedR7Bytes - capacity2.Attribution.PinnedR7Bytes) / (double)extraRooms;
            var maxTableSegmentBytes = tableSegments.Max(segment => segment.Length);
            var combinedOverheadPerExtraRoom = fixedDeltaPerExtraRoom + pinnedDeltaPerExtraRoom + maxTableSegmentBytes;
            Assert.True(
                combinedOverheadPerExtraRoom < 2_048,
                $"Combined overhead per extra room was {combinedOverheadPerExtraRoom:F1} B ({fixedDeltaPerExtraRoom:F1} B fixed + {pinnedDeltaPerExtraRoom:F1} B pinned R7 + {maxTableSegmentBytes} B R6 tables); expected < 2048 B.");

            var room13Runtime = NesWorldPackRuntimePlan.Create(plan14.Worlds[scaledRooms - 1].PackedWorld.SerializedBytes);
            var room13AttrCols = room13Runtime.Attributes.Columns;
            const int streamedAttrCol = 70 / 4; // hardware col 70..71 (metatile col 35), ring block 1 of nametable 0
            Assert.NotEqual(0, room13Runtime.Attributes.ColumnBytes[3 * room13AttrCols + streamedAttrCol]);

            var variables = build14.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
            var cpu = new NesTestCpu(build14.Rom);
            var done = variables["game.done"].Address;
            for (var frame = 1; frame <= 2000 && cpu.Ram(done) != 1; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(1, cpu.Ram(done));
            Assert.Equal(1, cpu.ResetCount);
            Assert.Equal([NesCartridgeLayout.BootR7Bank, NesCartridgeLayout.PinnedR7Bank], cpu.R7BankWrites);
            Assert.Equal(1, cpu.Ram(variables["game.hit0"].Address));
            Assert.Equal(1, cpu.Ram(variables["game.hit1"].Address));
            Assert.Equal(1, cpu.Ram(variables["game.hit2"].Address));
            Assert.Equal(0, cpu.Ram(variables["game.miss2"].Address));
            AssertShowsTheWorldAroundTheScout(
                cpu,
                Tiles((40, 15, (col, row) => col == 13 + 2 && row == 4 || col == 35 && row == 6)),
                Word(cpu, variables["game.scout.x"].Address),
                Word(cpu, variables["game.scout.y"].Address),
                "room 13 after scrolling",
                leavesTheWorld: true);
            for (var attrRow = 0; attrRow < 8; attrRow++)
            {
                var expectedAttr = room13Runtime.Attributes.ColumnBytes[attrRow * room13AttrCols + streamedAttrCol];
                var actualAttr = cpu.PpuVram((ushort)(0x23C0 + attrRow * 8 + 1));
                Assert.Equal(expectedAttr, actualAttr);
            }
            Assert.DoesNotContain(
                cpu.PpuWrites,
                write => cpu.IsUnsafe(write with { RenderingEnabled = write.RenderingEnabled || (write.Register == 0x2001 && (write.Value & 0x18) != 0) }));
            Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Two packed activation scenes whose uniform WorldPack exceeds 8 KiB so a visual plane straddles the bank
    // boundary: each scene reads its own straddling visual plane copy from its R6 tables bank via shared Bank 1
    // address tables, without cloning R7 or switching R7 away from bank 1 (#4572). Covers both <= 256 chunks
    // (EmitSelectChunk) and > 256 chunks (EmitChunkAddressSubroutine).
    [Theory]
    [InlineData(325, 24)]
    [InlineData(701, 24)]
    public void Straddling_visual_planes_stream_each_packed_scenes_own_tiles_from_shared_r7(int width, int height)
    {
        var directory = WriteStraddlingPackedWorlds(width, height);
        try
        {
            var probeSource = ScriptedGame.Source(
                """
                SceneAsset Stage1 = Scene.Load("stage1.tmj");
                SceneAsset Stage2 = Scene.Load("stage2.tmj");

                struct Scout : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    pure i16 X() => x;
                    pure i16 Y() => y;
                }
                """,
                "Scout scout; u8 phase;",
                "scout.x = 128; scout.y = 40; Camera.Follow(scout); Scene.Activate(Stage1);",
                "phase = 1; Scene.Activate(Stage2);");

            var plan = Assert.IsType<NesActivatedMaps>(ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                probeSource,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: null,
                sdkPluginRegistry: null).VideoProgram.RuntimeBackground.ActivatedMaps);
            Assert.True(plan.PacksWorlds, "the scenes no longer stream packed");
            var runtime0 = NesWorldPackRuntimePlan.Create(plan.Worlds[0].PackedWorld.SerializedBytes);
            Assert.Equal(width > 512, runtime0.Pack.Chunks.Count > 256);
            Assert.False(
                NesWorldPackRuntimeEmitter.SupportsDirectRawVisualRead(runtime0),
                "the uniform pack no longer has a straddling visual plane");
            Assert.True(
                NesWorldPackRuntimeEmitter.ColumnPlaneCopies(runtime0).Length > 0,
                "the uniform pack no longer requires straddling visual plane copies");

            // Find the hardware column range of the first straddling visual plane so we verify tiles streamed from it.
            var straddlingChunkIndex = runtime0.Planes
                .Where((_, index) => index % 2 == 0)
                .Select((plane, chunkIndex) => (plane, chunkIndex))
                .First(item => (item.plane.Offset & 0x1FFF) + item.plane.StoredBytes > 8 * 1_024)
                .chunkIndex;
            var chunkCols = runtime0.Pack.Descriptor.ChunkColumns;
            var straddleStartCol = (straddlingChunkIndex % chunkCols) * 8;
            var straddleStartRow = (straddlingChunkIndex / chunkCols) * 8;
            Assert.True(straddleStartCol >= 64 && straddleStartCol + 8 <= width,
                $"Straddling chunk column {straddleStartCol} is not in the streamed range [64, {width - 8}].");

            // Start close enough left of the straddling chunk so walking +2 px/frame streams straight across it.
            var startX = Math.Max(128, (straddleStartCol - 28) * 8);
            var endX = Math.Min((width - 16) * 8, (straddleStartCol + 20) * 8);
            var source = ScriptedGame.Source(
                """
                SceneAsset Stage1 = Scene.Load("stage1.tmj");
                SceneAsset Stage2 = Scene.Load("stage2.tmj");

                struct Scout : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    pure i16 X() => x;
                    pure i16 Y() => y;
                }
                """,
                "Scout scout; u8 phase;",
                $"scout.x = {startX}; scout.y = 40; Camera.Follow(scout); Scene.Activate(Stage1);",
                $"if (scout.x < {endX}) {{ scout.x += 2; return; }}",
                ScriptedGame.Wait(20),
                $"phase = 1; scout.x = {startX}; scout.y = 40; Scene.Activate(Stage2);",
                $"if (scout.x < {endX}) {{ scout.x += 2; return; }}",
                ScriptedGame.Wait(20),
                "phase = 2;");

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var phaseAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
            var scoutXAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.scout.x").Address;
            var cpu = new NesTestCpu(build.Rom);
            var checkedStage1 = false;
            var checkedStage2 = false;
            var maxVx = 0;
            for (var frame = 1; frame <= 3500 && cpu.Ram(phaseAddress) < 2; frame++)
            {
                cpu.RunFrames(frame);
                if (!cpu.RenderingEnabled)
                {
                    continue;
                }

                var vx = NesNameTableRing.ShownCameraX(cpu, build.Report);
                if (vx > maxVx) maxVx = vx;
                var active = cpu.Ram(build.RamAddress("world activation.ActiveWorld"));
                if (vx <= straddleStartCol * 8 && vx + 256 >= (straddleStartCol + 8) * 8)
                {
                    var expectedFilled = active == 0
                        ? (Func<int, int, bool>)((c, r) => (c + r) % 2 == 0)
                        : (c, r) => (c + r) % 2 == 1;
                    var ntRow = straddleStartRow - build.Report.ImageStartRow;
                    for (var col = straddleStartCol; col < straddleStartCol + 8; col++)
                    {
                        var actual = cpu.PpuVram(NameTableAddress(col, ntRow)) != 0;
                        Assert.Equal(expectedFilled(col, straddleStartRow), actual);
                    }

                    if (active == 0) checkedStage1 = true;
                    if (active == 1) checkedStage2 = true;
                }
            }

            Assert.Equal(2, cpu.Ram(phaseAddress));
            Assert.True(checkedStage1 && checkedStage2, $"Did not observe straddling columns {straddleStartCol}..{straddleStartCol + 7} (row {straddleStartRow}) on both stages (s1={checkedStage1}, s2={checkedStage2}, maxVx={maxVx}, x={Word(cpu, scoutXAddress)}).");
            Assert.Equal([NesCartridgeLayout.BootR7Bank, NesCartridgeLayout.PinnedR7Bank], cpu.R7BankWrites);
            Assert.Equal(1, cpu.ResetCount);
            Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Wrapped attributes (horizontally repeating packed scene whose width is not a multiple of 4) and BankedR7 music
    // both work cleanly across packed scene transitions while R7 stays pinned to bank 1 outside audio updates (#4572).
    [Fact]
    public void Banked_r7_audio_and_wrapped_attributes_preserve_shared_r7_across_packed_scene_transitions()
    {
        var directory = WriteWrappedAndBankedAudioWorlds();
        try
        {
            var source = ScriptedGame.Source(
                """
                SceneAsset WrapRoom = Scene.Load("wrap.tmj");
                SceneAsset WideRoom = Scene.Load("wide.tmj");
                MusicAsset Theme = Music.Asset("theme.vgm");

                struct Scout : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    pure i16 X() => x;
                    pure i16 Y() => y;
                }
                """,
                "Scout scout; u8 phase;",
                "Scene.RepeatHorizontally(WrapRoom); scout.x = 128; scout.y = 40; Camera.Follow(scout); Music.Play(Theme); Scene.Activate(WrapRoom);",
                "if (scout.x < 640) { scout.x += 2; return; }",
                ScriptedGame.Wait(20),
                "phase = 1; scout.x = 128; scout.y = 40; Scene.Activate(WideRoom);",
                "if (scout.x < 700) { scout.x += 2; return; }",
                ScriptedGame.Wait(20),
                "phase = 2; scout.x = 128; scout.y = 40; Scene.Activate(WrapRoom);",
                "if (scout.x < 600) { scout.x += 2; return; }",
                "phase = 3;");

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            Assert.NotNull(build.Report.R7Banks);
            var musicBanks = build.Report.R7Banks!.PhysicalBanks.ToHashSet();

            var phaseAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
            var cpu = new NesTestCpu(build.Rom);
            var apuWritesAtPhase1 = 0;
            var sawNonZeroWrapAttribute = false;
            var sawNonZeroWideAttribute = false;
            for (var frame = 1; frame <= 1500 && cpu.Ram(phaseAddress) < 3; frame++)
            {
                cpu.RunFrames(frame);
                if (!cpu.RenderingEnabled)
                {
                    continue;
                }

                var active = cpu.Ram(build.RamAddress("world activation.ActiveWorld"));
                var phase = cpu.Ram(phaseAddress);
                if (active == 1 && phase == 1 && apuWritesAtPhase1 == 0)
                {
                    apuWritesAtPhase1 = cpu.ApuWrites.Count;
                }

                // After scrolling across the 66-column wrap seam (ring columns 0..3 hold seam block), verify non-zero
                // merged split-half attributes were written from WrapRoom's R6 tables, and likewise for WideRoom
                // once both nametable attribute tables have been overwritten by streamed columns (vx >= 520).
                var vx = NesNameTableRing.ShownCameraX(cpu, build.Report);
                if (active == 0 && phase == 0 && vx >= 320)
                {
                    // Ring block 0 of nametable 0 ($23C0): row 0..3 attribute byte at ring col 0..3 (seam col 64..65 + 0..1).
                    var attr = cpu.PpuVram(0x23C0);
                    if ((attr & 0x33) != ((attr & 0xCC) >> 2))
                    {
                        sawNonZeroWrapAttribute = true;
                    }
                }
                else if (active == 1 && phase == 1 && vx >= 520)
                {
                    // WideRoom is 152 cols (38 attr blocks/row -> row 7 starts at offset 266 >= 256):
                    // top rows use palette for tile 2 and bottom rows use palette for tile 3, so streamed
                    // nametable attributes at row 7 (0x23F8..0x23FF / 0x27F8..0x27FF) must differ from row 0.
                    var top = cpu.PpuVram(0x23C0);
                    var bottom = cpu.PpuVram(0x23F8);
                    var topRight = cpu.PpuVram(0x27C0);
                    var bottomRight = cpu.PpuVram(0x27F8);
                    if ((top != 0 || bottom != 0) && top != bottom && (topRight != 0 || bottomRight != 0) && topRight != bottomRight)
                    {
                        sawNonZeroWideAttribute = true;
                    }
                }
            }

            Assert.Equal(3, cpu.Ram(phaseAddress));
            Assert.Equal(1, cpu.ResetCount);
            Assert.Equal(NesCartridgeLayout.PinnedR7Bank, cpu.CurrentR7Bank);
            Assert.Equal(NesCartridgeLayout.PinnedR7Bank, cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow));
            Assert.True(cpu.ApuWrites.Count > apuWritesAtPhase1, "BankedR7 music stopped writing APU registers after scene transition.");
            Assert.True(sawNonZeroWrapAttribute, "Wrapped split-half attributes at the 66-column wrap seam did not combine distinct left and right palettes.");
            Assert.True(sawNonZeroWideAttribute, "Direct attributes for WideRoom were not streamed from its R6 tables.");
            // Every R7 bank write must be boot (2), pinned (1), or a banked music bank — never a cloned scene R7 bank.
            var allowedR7Banks = musicBanks.Concat([NesCartridgeLayout.BootR7Bank, NesCartridgeLayout.PinnedR7Bank]).ToHashSet();
            Assert.All(cpu.R7BankWrites, bank => Assert.Contains(bank, allowedR7Banks));
            Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string WriteManyPackedRooms(int count, int widthCells, int heightCells, int tilePixels)
    {
        (byte R, byte G, byte B, byte A)[] palette =
        [
            (0, 0, 0, 0),
            (255, 255, 255, 255),
            (184, 184, 184, 255),
            (0, 0, 0, 255),
            (255, 64, 64, 255),
            (160, 0, 0, 255),
        ];
        string[] patternA = ["11111111", "12222221", "12333321", "12333321", "12333321", "12333321", "12222221", "11111111"];
        string[] patternB = ["44444444", "45555554", "45333354", "45333354", "45333354", "45333354", "45555554", "44444444"];
        string[] Scale(string[] pattern) => tilePixels == 8 ? pattern : pattern.Concat(pattern).Select(row => row + row).ToArray();
        var directory = NesTestAssets.WriteSpritePng(
            "shared.png",
            tilePixels,
            tilePixels,
            palette,
            [Scale(patternA), Scale(patternB)]);
        for (var index = 0; index < count; index++)
        {
            var markerCol = index + 2;
            var tiles = Enumerable.Range(0, widthCells * heightCells)
                .Select(cell =>
                {
                    var col = cell % widthCells;
                    var row = cell / widthCells;
                    if (col == 35 && row == 6)
                    {
                        return index == count - 1 ? 2 : 1;
                    }

                    return col == markerCol && row == 4 ? 1 : 0;
                })
                .ToArray();
            var world = string.Join(',', tiles);
            var collisions = string.Join(',', tiles.Select(tile => tile != 0 ? 1 : 0));
            File.WriteAllText(
                Path.Combine(directory, $"room{index}.tmj"),
                $$"""
                  {
                    "type": "map", "orientation": "orthogonal", "infinite": false,
                    "width": {{widthCells}}, "height": {{heightCells}}, "tilewidth": {{tilePixels}}, "tileheight": {{tilePixels}},
                    "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                    "tilesets": [
                      { "firstgid": 1, "name": "shared", "tilewidth": {{tilePixels}}, "tileheight": {{tilePixels}}, "tilecount": 2, "columns": 2, "image": "shared.png", "imagewidth": {{tilePixels * 2}}, "imageheight": {{tilePixels}} }
                    ],
                    "layers": [
                      { "type": "tilelayer", "name": "scene", "width": {{widthCells}}, "height": {{heightCells}}, "data": [{{world}}] },
                      { "type": "tilelayer", "name": "collision", "width": {{widthCells}}, "height": {{heightCells}}, "data": [{{collisions}}] }
                    ]
                  }
                  """);
        }

        return directory;
    }

    private static string BuildManyRoomsSource(int roomCount, int[] visitIndices)
    {
        var declarations = string.Join(
            "\n",
            Enumerable.Range(0, roomCount).Select(i => $"SceneAsset Room{i} = Scene.Load(\"room{i}.tmj\");"));
        // Keep every declared room reachable from Scene.Activate so none is pruned.
        var activateSwitch = string.Join(
            " else ",
            Enumerable.Range(0, roomCount).Select(i => $"if (target == {i}) {{ Scene.Activate(Room{i}); }}"));
        var start = $"scout.x = 64; scout.y = 40; Camera.Follow(scout); target = {visitIndices[0]}; {activateSwitch}";
        var steps = new List<string>
        {
            $"if (Scene.AabbTiles({(visitIndices[0] + 2) * 16 + 2}, 66, 2, 2, 1)) {{ hit0 = 1; }} target = {visitIndices[1]}; {activateSwitch}",
        };
        if (visitIndices.Length > 2)
        {
            steps.Add($"if (Scene.AabbTiles({(visitIndices[1] + 2) * 16 + 2}, 66, 2, 2, 1)) {{ hit1 = 1; }} target = {visitIndices[2]}; {activateSwitch}");
            steps.Add($"if (Scene.AabbTiles({(visitIndices[2] + 2) * 16 + 2}, 66, 2, 2, 1)) {{ hit2 = 1; }} if (Scene.AabbTiles({(visitIndices[0] + 2) * 16 + 2}, 66, 2, 2, 1)) {{ miss2 = 1; }}");
            steps.Add("if (scout.x < 560) { scout.x += 2; return; }");
            steps.Add(ScriptedGame.Wait(20));
        }

        steps.Add("done = 1;");
        return ScriptedGame.Source(
            $$"""
              {{declarations}}

              struct Scout : ICameraTarget
              {
                  i16 x;
                  i16 y;
                  pure i16 X() => x;
                  pure i16 Y() => y;
              }
              """,
            "Scout scout; u8 target; u8 done; u8 hit0; u8 hit1; u8 hit2; u8 miss2;",
            start,
            steps.ToArray());
    }

    private static string WriteStraddlingPackedWorlds(int width, int height)
    {
        var directory = NesTestAssets.WriteSpritePng(
            "tile.png",
            8,
            8,
            [(0, 0, 0, 0), (255, 255, 255, 255), (184, 184, 184, 255), (0, 0, 0, 255)],
            ["11111111", "12222221", "12333321", "12333321", "12333321", "12333321", "12222221", "11111111"]);

        void WriteRoom(string name, Func<int, int, bool> filled)
        {
            var data = string.Join(',', Enumerable.Range(0, width * height).Select(i => filled(i % width, i / width) ? 1 : 0));
            File.WriteAllText(
                Path.Combine(directory, name + ".tmj"),
                $$"""
                  {
                    "type": "map", "orientation": "orthogonal", "infinite": false,
                    "width": {{width}}, "height": {{height}}, "tilewidth": 8, "tileheight": 8,
                    "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                    "tilesets": [
                      { "firstgid": 1, "name": "tile", "tilewidth": 8, "tileheight": 8, "tilecount": 1, "columns": 1, "image": "tile.png", "imagewidth": 8, "imageheight": 8 }
                    ],
                    "layers": [
                      { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{data}}] }
                    ]
                  }
                  """);
        }

        WriteRoom("stage1", (c, r) => (c + r) % 2 == 0);
        WriteRoom("stage2", (c, r) => (c + r) % 2 == 1);
        return directory;
    }

    private static string WriteWrappedAndBankedAudioWorlds()
    {
        // Two 16x16 tiles using distinct palettes so the 66-column wrap seam merges two different palette halves.
        (byte R, byte G, byte B, byte A)[] palette =
        [
            (0, 0, 0, 0),
            (255, 255, 255, 255),
            (184, 184, 184, 255),
            (0, 0, 0, 255),
            (255, 64, 64, 255),
            (160, 0, 0, 255),
            (64, 255, 64, 255),
            (0, 160, 0, 255),
        ];
        string[] tileA = ["11111111", "12222221", "12333321", "12333321", "12333321", "12333321", "12222221", "11111111"];
        string[] tileB = ["44444444", "45555554", "45333354", "45333354", "45333354", "45333354", "45555554", "44444444"];
        string[] tileC = ["66666666", "67777776", "67333376", "67333376", "67333376", "67333376", "67777776", "66666666"];
        string[][] tiles =
        [
            tileA.Concat(tileA).Select(r => r + r).ToArray(),
            tileB.Concat(tileB).Select(r => r + r).ToArray(),
            tileC.Concat(tileC).Select(r => r + r).ToArray(),
        ];
        var directory = NesTestAssets.WriteSpritePng("tile.png", 16, 16, palette, tiles);

        void WriteRoom(string name, int widthCells, int heightCells, Func<int, int, int> tileAt)
        {
            var data = string.Join(',', Enumerable.Range(0, widthCells * heightCells).Select(i => tileAt(i % widthCells, i / widthCells)));
            File.WriteAllText(
                Path.Combine(directory, name + ".tmj"),
                $$"""
                  {
                    "type": "map", "orientation": "orthogonal", "infinite": false,
                    "width": {{widthCells}}, "height": {{heightCells}}, "tilewidth": 16, "tileheight": 16,
                    "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                    "tilesets": [
                      { "firstgid": 1, "name": "tile", "tilewidth": 16, "tileheight": 16, "tilecount": 3, "columns": 3, "image": "tile.png", "imagewidth": 48, "imageheight": 16 }
                    ],
                    "layers": [
                      { "type": "tilelayer", "name": "scene", "width": {{widthCells}}, "height": {{heightCells}}, "data": [{{data}}] }
                    ]
                  }
                  """);
        }

        // 76x15 of 16x16 = 152x30 8x8 tiles (38 attr blocks/row -> row 7 at offset 266 >= 256, crossing a page boundary):
        // top rows use tile 2 and bottom rows use tile 3 so page-stepped attribute reads produce distinct row-7 palettes.
        WriteRoom("wrap", 33, 15, (c, _) => c == 32 ? 2 : c == 0 ? 3 : 1);
        WriteRoom("wide", 76, 15, (_, r) => r < 12 ? 2 : 3);

        // Generate a NES VGM music asset > 8 KiB so automatic selection promotes audio to BankedR7.
        var vgm = new List<byte>();
        vgm.AddRange(new byte[0x100]);
        vgm[0] = (byte)'V'; vgm[1] = (byte)'g'; vgm[2] = (byte)'m'; vgm[3] = (byte)' ';
        void WriteU32(int offset, uint value)
        {
            var bytes = BitConverter.GetBytes(value);
            for (var i = 0; i < 4; i++) vgm[offset + i] = bytes[i];
        }
        WriteU32(0x08, 0x161);
        WriteU32(0x34, 0x100 - 0x34);
        WriteU32(0x84, 1_789_773); // NES APU clock
        vgm.AddRange([0xB4, 0x15, 0x01]); // enable pulse 1
        var loopOffset = vgm.Count;
        // ~1,800 distinct frame bodies -> > 9 KiB compiled sequence data, forcing BankedR7.
        for (var step = 0; step < 1_800; step++)
        {
            var lo = (byte)(0x40 + (step & 0x7F));
            var hi = (byte)(0x08 | ((step >> 7) & 0x07));
            var duty = (byte)(0x80 | ((step & 3) << 6) | 0x08 | (step & 0x07));
            vgm.AddRange([0xB4, 0x00, duty, 0xB4, 0x02, lo, 0xB4, 0x03, hi, 0x62]);
        }
        vgm.Add(0x66);
        WriteU32(0x04, (uint)(vgm.Count - 4));
        WriteU32(0x18, 1_800u * 735u);
        WriteU32(0x1C, (uint)(loopOffset - 0x1C));
        WriteU32(0x20, 1_800u * 735u);
        File.WriteAllBytes(Path.Combine(directory, "theme.vgm"), vgm.ToArray());

        return directory;
    }
}
