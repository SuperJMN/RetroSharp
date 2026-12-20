namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;
using Xunit.Abstractions;

// The frozen frost-arena copy (benchmarks/frost-arena) is a single-screen world whose collision
// probes share one Camera.Aabb* subroutine. That every step fits its frame, with no reset and no PPU
// or OAM write while rendering, is the copy's benchmark (FrozenBenchmarkTests), which walks both ways,
// jumps and shoots.
public sealed class FrostArenaCadenceTests(ITestOutputHelper output)
{
    private const int IdleFrames = 120;
    private const int ScenarioFrames = 300;

    // One shared Camera.Aabb* probe, all of its tile samples included. Through the WorldPack lookup
    // the worst probe measured ~3,900 cycles; the resident flag grid measured 588.
    private const int MaximumCyclesPerCollisionProbe = 800;

    private static readonly Lazy<NesRomBuildResult> Build = new(() =>
        NesSampleProjectBuilds.Build("benchmarks/frost-arena/frost-arena.retrosharp.json"));

    [Fact]
    public void Frost_arena_collision_probes_have_a_bounded_cycle_cost()
    {
        var build = Build.Value;
        Assert.Contains(build.Report.SharedSdkSubroutines, subroutine =>
            subroutine.Label.StartsWith("nes_sdk_shared_camera_aabb_", StringComparison.Ordinal));

        var walking = Observe(build, "right");
        var jumping = Observe(build, "left", "a");
        output.WriteLine($"walking peak {walking.PeakProbeCycles} over {walking.ProbeCount} probes");
        output.WriteLine($"jumping peak {jumping.PeakProbeCycles} over {jumping.ProbeCount} probes");

        Assert.True(walking.ProbeCount > 0 && jumping.ProbeCount > 0, "No shared collision probe ran.");
        Assert.InRange(walking.PeakProbeCycles, 1, MaximumCyclesPerCollisionProbe);
        Assert.InRange(jumping.PeakProbeCycles, 1, MaximumCyclesPerCollisionProbe);
    }

    private sealed record Observation(int PeakProbeCycles, int ProbeCount);

    private static Observation Observe(NesRomBuildResult build, params string[] held)
    {
        var probeEntries = build.Report.SharedSdkSubroutines
            .Where(subroutine => subroutine.Label.StartsWith("nes_sdk_shared_camera_aabb_", StringComparison.Ordinal))
            .Select(subroutine => subroutine.CpuAddress)
            .ToHashSet();
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(IdleFrames);
        cpu.Held.UnionWith(held);

        var probeCycles = new List<int>();
        var openProbes = new Stack<(byte StackPointer, long Cycle, int NmiCount)>();
        cpu.OnStep = step =>
        {
            while (openProbes.TryPeek(out var open) && step.StackPointer == (byte)(open.StackPointer + 2))
            {
                openProbes.Pop();
                // An NMI inside a probe is vblank work, not probe cost.
                if (cpu.NmiCount == open.NmiCount)
                {
                    probeCycles.Add((int)(step.Cycle - open.Cycle));
                }
            }

            if (probeEntries.Contains(step.ProgramCounter))
            {
                openProbes.Push((step.StackPointer, step.Cycle, cpu.NmiCount));
            }
        };

        cpu.RunFrames(cpu.PhysicalFrames + ScenarioFrames);
        cpu.OnStep = null;

        return new Observation(probeCycles.DefaultIfEmpty().Max(), probeCycles.Count);
    }
}
