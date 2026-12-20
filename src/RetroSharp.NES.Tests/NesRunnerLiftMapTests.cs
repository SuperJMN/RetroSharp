namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D.NES;
using Xunit;

public sealed class NesRunnerLiftMapTests
{
    [Fact]
    public void Runner_lift_part2_map_uses_its_authored_nes_backdrop_and_blank_tile_zero()
    {
        var mapPath = TestRepository.File("benchmarks/runner-lift/assets/maps/Part2.tmx");

        var packed = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
        var expectedBackdrop = (byte)NesPalette.HardwarePalette.Identity(new(0x46, 0xBC, 0xFC));

        Assert.Equal(0x21, expectedBackdrop);
        Assert.All(new[] { 0, 4, 8, 12 }, offset => Assert.Equal(expectedBackdrop, packed.BackgroundPalette[offset]));
        Assert.All(
            new[] { 0, 1, packed.LoweredWorld.Width, packed.LoweredWorld.Width + 1 },
            index => Assert.Equal(0, packed.LoweredWorld.WorldTileIds[index]));
        Assert.NotEmpty(packed.GeneratedTileData);
        Assert.Contains(packed.LoweredWorld.WorldTileIds, tileId => tileId != 0);
        Assert.Equal(3, packed.Animations.Definitions.Count);
        var grass = packed.Animations.Definitions[0];
        Assert.Equal([30, 12, 12, 12], grass.Frames.Select(frame => (int)frame.DurationTicks));
        Assert.Equal([4, 8, 4], packed.Animations.Definitions.Select(definition => definition.Frames.Count));
        Assert.Equal(218, packed.AnimationPlacements.Count);
        Assert.True(packed.Animations.MaximumVisibleTileWrites > 32);
        Assert.True(packed.Animations.UsesChrBanks);
        Assert.True(
            192 + 64 + Portable2DNesFrames.MaximumCommitCycles(packed.Animations, true)
            + NesFramePlan.OamDmaCycles <= 2_273,
            "The authored grass, waterfall, and retained sprites must fit one NES VBlank.");
    }

    [Fact]
    public void Runner_lift_159_column_map_keeps_rightward_gameplay_and_camera_continuous()
    {
        var map = NesTiledWorldImporter.CompileWorldPack(
            TestRepository.File("validation/fixtures/runner-lift-partial-width-v1/Part2.tmx"),
            NesVideoProgram.FirstSpriteTile);
        Assert.Equal(318, map.Pack.Descriptor.HardwareWidth);
        Assert.True(NesWorldPackRuntimePlan.Create(map.SerializedBytes).UsesFastLookup);

        var build = BuildPartialWidthRunner();
        var cpu = new NesTestCpu(build.Rom);
        // Read at the start of each vertical blank, where the game waits for its next frame: the
        // gameplay tick and the poll that counts it run right after the blank's work, so a
        // reading at the frame's start would land among them and depend on how long that work runs.
        cpu.RunFrames(120);
        cpu.RunUntilScanline(VblankScanline);
        cpu.Held.Add("right");
        var previousTick = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
        var previousCameraX = VisibleCameraX();
        var irregularTicks = 0;
        var minimumCameraDelta = int.MaxValue;
        var maximumCameraDelta = 0;
        var movingFrames = 0;
        var resetCount = cpu.ResetCount;
        var ppuWritesBefore = cpu.PpuWrites.Count;
        var oamWritesBefore = cpu.OamWrites.Count;

        for (var frame = 0; frame < 600; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(VblankScanline);
            var tick = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
            var cameraX = VisibleCameraX();
            if (cameraX > 0 || previousCameraX > 0)
            {
                movingFrames++;
                if (((tick - previousTick + 256) & 0xFF) != 1) irregularTicks++;
                minimumCameraDelta = Math.Min(minimumCameraDelta, cameraX - previousCameraX);
                maximumCameraDelta = Math.Max(maximumCameraDelta, cameraX - previousCameraX);
            }

            previousTick = tick;
            previousCameraX = cameraX;
        }

        Assert.True(movingFrames > 0, "Holding Right never moved the visible camera.");
        Assert.True(irregularTicks == 0 && minimumCameraDelta >= 0 && maximumCameraDelta <= 2,
            $"Observed {irregularTicks} frames without exactly one gameplay tick and camera deltas " +
            $"from {minimumCameraDelta} to {maximumCameraDelta} pixels.");
        Assert.Equal(resetCount, cpu.ResetCount);
        Assert.DoesNotContain(cpu.PpuWrites.Skip(ppuWritesBefore),
            cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites.Skip(oamWritesBefore),
            cpu.IsUnsafe);

        int VisibleCameraX() => NesNameTableRing.ShownCameraX(cpu, build.Report);
    }

    private const int VblankScanline = 241;

    private static NesRomBuildResult BuildPartialWidthRunner()
    {
        var gameDirectory = Path.GetDirectoryName(TestRepository.File("benchmarks/runner-lift/runner-lift.retrosharp.json"))!;
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(gameDirectory, "runner-lift.retrosharp.json")));
        var files = manifest.RootElement.GetProperty("sources").EnumerateArray().Select(item =>
        {
            var relativePath = item.GetString()!;
            var path = Path.Combine(gameDirectory, relativePath);
            var source = File.ReadAllText(path);
            if (relativePath == "src/main.rcs")
            {
                Assert.Contains("assets/maps/Part2.tmx", source);
                source = source.Replace(
                    "assets/maps/Part2.tmx",
                    "../../validation/fixtures/runner-lift-partial-width-v1/Part2.tmx",
                    StringComparison.Ordinal);
            }
            else if (relativePath == "src/level/constants.rcs")
            {
                Assert.Contains("const i16 PixelWidth = 2560;", source);
                source = source.Replace("const i16 PixelWidth = 2560;", "const i16 PixelWidth = 2544;", StringComparison.Ordinal);
            }

            return new PhysicalNamespaceSourceFile(path, source);
        }).ToArray();
        var sourceText = SdkProjectSources.InNamespaces(files, "RunnerLift", Path.Combine(gameDirectory, "src"));
        return ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            sourceText, gameDirectory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([
                Path.GetFullPath("../../sdk/RetroSharp.Portable2D", gameDirectory),
                Path.GetFullPath("../../sdk/RetroSharp.Kinematics", gameDirectory)]),
            sdkLibraryImports: [Portable2DTestLibrary.Import, "RetroSharp.Kinematics"]);
    }
}
