namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class DiagonalScrollCadenceTests
{
    [Fact]
    public void Frozen_runner_lift_rightward_scroll_presents_each_gameplay_step_without_camera_bursts()
    {
        var result = CompileFixture(RunnerLiftFixtureDirectory());
        var cpu = new NesTestCpu(result.Rom);
        // Read at the start of each vertical blank, where the game waits for its next frame: the
        // gameplay tick and the poll that counts it run right after the blank's work, so a
        // reading at the frame's start would land among them and depend on how long that work runs.
        cpu.RunFrames(120);
        cpu.RunUntilScanline(VblankScanline);
        cpu.Held.Add("right");

        var previousGameplayTick = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
        var previousCameraX = NesNameTableRing.VisibleCameraX(cpu, 0);
        var observedScroll = false;
        var droppedGameplayTicks = 0;
        var maximumCameraDelta = 0;

        for (var frame = 0; frame < 600; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(VblankScanline);

            var gameplayTick = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
            var cameraX = NesNameTableRing.VisibleCameraX(cpu, previousCameraX);
            if (cameraX > 0 || previousCameraX > 0)
            {
                observedScroll = true;
                var gameplayTickDelta = (gameplayTick - previousGameplayTick + 0x100) & 0xFF;
                var cameraDelta = cameraX - previousCameraX;
                droppedGameplayTicks += gameplayTickDelta == 0 ? 1 : 0;
                maximumCameraDelta = Math.Max(maximumCameraDelta, cameraDelta);
            }

            previousGameplayTick = gameplayTick;
            previousCameraX = cameraX;
        }

        // Measured under Game.Run (Nov 2026), as in the fixture's former own loop: no frame without a gameplay
        // tick, and visible camera jumps of at most 2 pixels.
        Assert.True(observedScroll, "Holding Right never moved the visible camera.");
        Assert.True(
            droppedGameplayTicks == 0 && maximumCameraDelta <= 2,
            $"Observed {droppedGameplayTicks} physical frames without a gameplay tick and a maximum " +
            $"visible-camera jump of {maximumCameraDelta} pixels while holding Right.");
        AssertSafeVideoWrites(cpu);
    }

    // The jump's phase against column streaming depends on boot length and input timing, so
    // several start offsets are exercised instead of trusting one absolute frame.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Frozen_runner_lift_running_jump_presents_every_source_tick(int startOffset)
    {
        var directory = RunnerLiftFixtureDirectory();
        var result = CompileFixture(directory);
        var cpu = new NesTestCpu(result.Rom);
        cpu.RunFrames(60 + startOffset);
        cpu.Held.Add("right");
        cpu.RunFrames(150 + startOffset);
        cpu.Held.UnionWith(["a", "b"]);
        var gameplayTick = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
        var previousX = HardwareX();
        var deltas = new List<int>();
        var gameplayDeltas = new List<int>();
        var previousGameplayTick = gameplayTick;
        for (var frame = 151 + startOffset; frame <= 185 + startOffset; frame++)
        {
            cpu.RunFrames(frame);
            var x = HardwareX();
            deltas.Add((x - previousX + 512) % 512);
            var currentGameplayTick = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
            gameplayDeltas.Add((currentGameplayTick - previousGameplayTick + 256) % 256);
            previousGameplayTick = currentGameplayTick;
            previousX = x;
        }

        // Measured under Game.Run (Nov 2026) at each start offset, as in the fixture's former own loop: the scroll
        // moves 1 or 2 pixels and gameplay one tick on every frame.
        Assert.All(deltas, delta => Assert.InRange(delta, 1, 2));
        Assert.All(gameplayDeltas, delta => Assert.Equal(1, delta));
        AssertSafeVideoWrites(cpu);

        int HardwareX() => cpu.ScrollX + ((cpu.PpuControl & 1) != 0 ? 256 : 0);
    }

    [Fact]
    public void Running_jump_presents_continuous_horizontal_movement()
    {
        var directory = FixtureDirectory();
        var result = CompileFixture(directory);
        var cpu = new NesTestCpu(result.Rom);
        cpu.RunFrames(104);
        cpu.Held.UnionWith(["right", "b"]);
        cpu.RunFrames(194);
        cpu.Held.Add("a");
        cpu.RunFrames(294);
        cpu.Held.Remove("a");
        cpu.RunFrames(295);
        cpu.Held.Add("a");
        cpu.RunFrames(356);
        cpu.Held.Remove("a");
        cpu.RunFrames(357);
        cpu.Held.Add("a");
        cpu.RunFrames(383);
        var previousX = HardwareX();
        var deltas = new List<int>();
        for (var frame = 384; frame <= 400; frame++)
        {
            cpu.RunFrames(frame);
            var x = HardwareX();
            deltas.Add((x - previousX + 512) % 512);
            previousX = x;
        }

        // Measured under Game.Run (Nov 2026), as in the fixture's former own loop: 2 pixels on each of the 17 frames.
        Assert.All(deltas, delta => Assert.InRange(delta, 1, 2));

        AssertSafeVideoWrites(cpu);

        int HardwareX() => cpu.ScrollX + ((cpu.PpuControl & 1) != 0 ? 256 : 0);
    }

    private static string FixtureDirectory() =>
        TestRepository.Directory("validation/fixtures/diagonal-scroll-v1");

    private const int VblankScanline = 241;

    private static string RunnerLiftFixtureDirectory() =>
        TestRepository.Directory("validation/fixtures/runner-lift-v1");

    private static NesRomBuildResult CompileFixture(string directory)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "game.retrosharp.json")));
        var files = manifest.RootElement.GetProperty("sources").EnumerateArray().Select(item =>
        {
            var path = Path.Combine(directory, item.GetString()!);
            return new PhysicalNamespaceSourceFile(path, File.ReadAllText(path));
        }).ToArray();
        var rootNamespace = manifest.RootElement.GetProperty("rootNamespace").GetString()!;
        var source = SdkProjectSources.InNamespaces(files, rootNamespace, Path.Combine(directory, "src"));
        return ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
    }

    private static void AssertSafeVideoWrites(NesTestCpu cpu)
    {
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        Assert.Equal(1, cpu.ResetCount);
    }
}
