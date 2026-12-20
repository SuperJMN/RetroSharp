namespace RetroSharp.GameBoy.Tests;

using System.Text.Json;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// The frozen frost-arena copy (<c>benchmarks/frost-arena</c>) on the Game Boy: a running jump lifts
/// the hero and scrolls the stage, and the camera writes the scroll registers within the vertical blank's
/// margin. That a step fits its frame, with no reset and no VRAM or OAM write while the LCD draws, is the
/// copy's benchmark (<c>FrozenBenchmarkTests</c>).
/// </summary>
public sealed class FrostArenaJumpScrollTests
{
    // The camera publishes its scroll before streaming an edge, so the scroll never waits for the
    // edge copy and keeps at least one scanline of the vertical blank in hand.
    private const byte LastScrollScanline = 152;

    [Fact]
    public void Jumping_right_lifts_the_hero_and_scrolls_within_the_vertical_blank_margin()
    {
        var runtime = CreateRuntime();
        var cpu = runtime.Cpu;
        ReplayThroughFrame150(cpu);
        var initialHeroY = Word(cpu, runtime.HeroYAddress);
        var initialScrollX = cpu.IoRegister(0xFF43);
        var minimumHeroY = initialHeroY;

        cpu.Held.Add("a");
        for (var frame = 151; frame <= 180; frame++)
        {
            cpu.RunPhysicalFrame();
            minimumHeroY = Math.Min(minimumHeroY, Word(cpu, runtime.HeroYAddress));
        }

        Assert.True(minimumHeroY < initialHeroY, $"Expected a jump from y={initialHeroY}, but minimum y was {minimumHeroY}.");
        Assert.NotEqual(initialScrollX, cpu.IoRegister(0xFF43));
        var lateScrollWrites = cpu.IoWrites
            .Where(write => write.Register is 0xFF42 or 0xFF43)
            .Where(write => write.LcdEnabled && write.Ly is < 144 or > LastScrollScanline)
            .Take(8)
            .Select(write => $"0x{write.Register:X4} LY={write.Ly}")
            .ToArray();
        Assert.True(lateScrollWrites.Length == 0, "Frost Arena wrote the scroll outside the VBlank margin: " + string.Join(", ", lateScrollWrites));
    }

    private static FrostArenaRuntime CreateRuntime()
    {
        var build = CompileGameBoy();
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        return new FrostArenaRuntime(
            new GameBoyTestCpu(build.Rom)
            {
                CycleAccurateLy = true,
                EnforceVblankVramWrites = true,
                EnforceProgramBankCoherence = true,
            },
            (variables.TryGetValue("hero.motion.y", out var heroY) ? heroY : variables["game.hero.motion.y"]).Address);
    }

    // Runs into the scrolling right-run phase, past the frames where enemies off the screen's left edge, which the frozen
    // benchmark asks about with Camera.Aabb* at a negative screen X, keep to their floor (#4030).
    private static void ReplayThroughFrame150(GameBoyTestCpu cpu)
    {
        Advance(cpu, 5);
        cpu.Held.UnionWith(["right", "a"]);
        Advance(cpu, 30);
        cpu.Held.Remove("a");
        Advance(cpu, 115);
    }

    private static void Advance(GameBoyTestCpu cpu, int frames)
    {
        for (var frame = 0; frame < frames; frame++) cpu.RunPhysicalFrame();
    }

    private static ushort Word(GameBoyTestCpu cpu, ushort lowAddress) =>
        (ushort)(cpu.Wram(lowAddress) | cpu.Wram((ushort)(lowAddress + 1)) << 8);

    private static GameBoyRomBuildResult CompileGameBoy()
    {
        var sample = TestRepository.Directory("benchmarks/frost-arena");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(sample, "frost-arena.retrosharp.json")));
        var source = string.Concat(manifest.RootElement.GetProperty("sources").EnumerateArray().Select(item =>
        {
            var path = Path.Combine(sample, item.GetString()!);
            var contents = File.ReadAllText(path);
            return contents.EndsWith('\n') ? contents : contents + Environment.NewLine;
        }));
        return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            sample,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([
                TestRepository.Directory("sdk/RetroSharp.Portable2D"),
                TestRepository.Directory("sdk/RetroSharp.Kinematics")]));
    }

    private sealed record FrostArenaRuntime(GameBoyTestCpu Cpu, ushort HeroYAddress);
}
