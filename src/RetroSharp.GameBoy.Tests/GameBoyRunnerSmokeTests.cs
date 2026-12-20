namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using RetroSharp.Z80Family.Sdk;
using Xunit;

public sealed class GameBoyRunnerSmokeTests
{
    // A machine that runs a runner game (sharing GameBoyGameplayPerceptionTests' build cache) with LY timed to the cycle
    // and unsafe video writes dropped.
    private static (GameBoyRomBuildResult Build, GameBoyTestCpu Cpu) RunnerWithBuild(string sample)
    {
        var build = GameBoyGameplayPerceptionTests.Compile(PerceptionGame.Get(sample));
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            Marks = build.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        return (build, cpu);
    }

    private static GameBoyTestCpu Runner(string sample) => RunnerWithBuild(sample).Cpu;

    [Theory]
    [InlineData("runner")]
    [InlineData("runner-lift")]
    public void Animated_runner_keeps_camera_scroll_writes_inside_vblank(string sample)
    {
        var cpu = Runner(sample);
        for (var frame = 1; frame <= 900 && cpu.VBlankWaitCompletions == 0; frame++)
        {
            cpu.RunFrames(frame);
        }

        var writesBefore = cpu.IoWrites.Count;
        for (var frame = 0; frame < 480; frame++)
        {
            cpu.Held.Clear();
            cpu.Held.Add("right");
            cpu.Held.Add("b");
            if (frame % 60 < 12)
            {
                cpu.Held.Add("a");
            }

            cpu.RunAdditionalFrames(1);
        }

        // The camera publishes its scroll before streaming an edge, so even a tile animation upload
        // leaves at least one scanline of the vertical blank after the scroll write.
        const byte lastScrollScanline = 152;
        var unsafeScrollWrites = cpu.IoWrites
            .Skip(writesBefore)
            .Where(write => write.Register is 0xFF42 or 0xFF43)
            .Where(write => write.LcdEnabled && write.Ly is < 144 or > lastScrollScanline)
            .Take(8)
            .ToArray();
        Assert.True(
            unsafeScrollWrites.Length == 0,
            "Animated runner wrote camera scroll outside the VBlank margin: "
            + string.Join(", ", unsafeScrollWrites.Select(write =>
                $"0x{write.Register:X4}=0x{write.Value:X2} LY={write.Ly} cycles={write.Cycles}")));
    }

    [Fact]
    public void Runner_coin_animation_refreshes_patterns_from_nonzero_power_on_wram()
    {
        var (build, cpu) = RunnerWithBuild("runner");
        cpu.SetWram(build.RamAddress("camera.PendingStreamKind"), 0xBF);

        for (var frame = 1; frame <= 900 && !HasStartedRendering(cpu); frame++)
        {
            cpu.RunFrames(frame);
        }

        Assert.True(HasStartedRendering(cpu), "Runner did not enable rendering and complete Video.WaitVBlank within 900 frames.");
        var writesBefore = cpu.VramWrites.Count;

        cpu.RunAdditionalFrames(180);

        var animationPatternWrites = cpu.VramWrites
            .Skip(writesBefore)
            .Count(write => write.Address < 0x9800 && write.Applied);
        Assert.True(animationPatternWrites > 0, "Runner did not refresh animated coin patterns after booting from non-zero WRAM.");
        Assert.Equal(0, cpu.ResetCount);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    [Fact]
    public void Runner_lift_grass_animation_runs_and_select_freezes_its_timeline()
    {
        var map = GameBoyTiledMapImporter.CompileWorldPack(
            TestRepository.File("benchmarks/runner-lift/assets/maps/Part2.tmx"),
            GameBoyBackgroundImage.FirstTile);
        Assert.Equal(3, map.Animations.Definitions.Count);
        foreach (var placement in map.Animations.Placements)
        {
            for (var subY = 0; subY < map.Animations.MetatileHeight; subY++)
            for (var subX = 0; subX < map.Animations.MetatileWidth; subX++)
            {
                var subcell = subY * map.Animations.MetatileWidth + subX;
                var tile = map.LoweredMap.WorldTileIds[
                    (placement.SourceY * map.Animations.MetatileHeight + subY) * map.LoweredMap.Width
                    + placement.SourceX * map.Animations.MetatileWidth + subX];
                Assert.Equal(map.Animations.Definitions[placement.AnimationId].StableTileIds[subcell], tile);
            }
        }
        var grass = map.Animations.Definitions[0];
        var waterfall = map.Animations.Definitions.Skip(1).ToArray();
        var stableTile = grass.StableTileIds[2]; // Authored (5,12), lower-left 8x8 subcell.
        var grassPattern = checked((ushort)(0x8000 + stableTile * 16));
        var (build, cpu) = RunnerWithBuild("runner-lift");
        for (var frame = 1; frame <= 900 && !HasStartedRendering(cpu); frame++)
        {
            cpu.RunFrames(frame);
        }

        Assert.True(HasStartedRendering(cpu));
        var grassMapAddress = (ushort)(0x9800 + 25 * 32 + 10);
        Assert.Equal((byte)stableTile, cpu.Vram(grassMapAddress));
        var initialPattern = Enumerable.Range(0, 16)
            .Select(offset => cpu.Vram((ushort)(grassPattern + offset))).ToArray();
        var observedPatterns = new HashSet<string> { Convert.ToHexString(initialPattern) };
        var waterPatterns = waterfall.Select(definition => new HashSet<string>
        {
            ReadStablePattern(definition.StableTileIds[2]),
        }).ToArray();
        var writesBefore = cpu.VramWrites.Count;
        for (var frame = 0; frame < 100; frame++)
        {
            cpu.RunAdditionalFrames(1);
            observedPatterns.Add(Pattern());
            for (var index = 0; index < waterfall.Length; index++)
            {
                waterPatterns[index].Add(ReadStablePattern(waterfall[index].StableTileIds[2]));
            }
        }

        Assert.True(observedPatterns.Count >= 2, "The visible grass pattern never changed frame.");
        Assert.All(waterPatterns, patterns => Assert.True(patterns.Count >= 2,
            "An authored waterfall pattern never changed frame."));
        Assert.Contains(cpu.VramWrites.Skip(writesBefore),
            write => write.Address >= grassPattern && write.Address < grassPattern + 16 && write.Applied);

        cpu.Held.Add("select");
        cpu.RunAdditionalFrames(2);
        cpu.Held.Remove("select");
        var frozenPattern = Pattern();
        var frozenWater = waterfall.Select(definition => ReadStablePattern(definition.StableTileIds[2])).ToArray();
        cpu.RunAdditionalFrames(45);
        Assert.Equal(frozenPattern, Pattern());
        Assert.Equal(frozenWater,
            waterfall.Select(definition => ReadStablePattern(definition.StableTileIds[2])));
        Assert.DoesNotContain(cpu.VramWrites,
            write => write.Unsafe);

        cpu.Held.Add("select");
        cpu.RunAdditionalFrames(2);
        cpu.Held.Remove("select");
        var resumedPatterns = new HashSet<string> { Pattern() };
        for (var frame = 0; frame < 100; frame++)
        {
            cpu.RunAdditionalFrames(1);
            resumedPatterns.Add(Pattern());
        }

        Assert.True(resumedPatterns.Count >= 2, "Visible grass did not resume after Select.");

        cpu.Held.Add("right");
        for (var frame = 0; frame < 600 && CameraX() <= 96; frame++)
        {
            cpu.RunAdditionalFrames(1);
        }

        Assert.True(CameraX() > 96, "The grass never left the Game Boy viewport.");
        cpu.Held.Remove("right");
        cpu.Held.Add("left");
        for (var frame = 0; frame < 700 && CameraX() != 0; frame++)
        {
            cpu.RunAdditionalFrames(1);
        }

        cpu.Held.Remove("left");
        Assert.Equal(0, CameraX());
        var returnedPatterns = new HashSet<string> { Pattern() };
        for (var frame = 0; frame < 100; frame++)
        {
            cpu.RunAdditionalFrames(1);
            returnedPatterns.Add(Pattern());
        }

        Assert.True(returnedPatterns.Count >= 2, "Returned grass did not continue animating.");
        Assert.Equal(0, cpu.ResetCount);
        Assert.Equal((byte)stableTile, cpu.Vram(grassMapAddress));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);

        int CameraX() => GameBoyShownCamera.Read(cpu, build, "runner-lift grass").X;

        string Pattern() => Convert.ToHexString(Enumerable.Range(0, 16)
            .Select(offset => cpu.Vram((ushort)(grassPattern + offset))).ToArray());

        string ReadStablePattern(byte tileId) => Convert.ToHexString(Enumerable.Range(0, 16)
            .Select(offset => cpu.Vram((ushort)(0x8000 + tileId * 16 + offset))).ToArray());
    }

    private static bool HasStartedRendering(GameBoyTestCpu cpu) =>
        (cpu.IoRegister(0xFF40) & 0x80) != 0 && cpu.VBlankWaitCompletions > 0;
}
