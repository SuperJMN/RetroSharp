namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// RetroSharp.Kinematics on the Game Boy (<see cref="KinematicControllerTests"/>), and the cost of the
/// controller's frame phases in DMG cycles.
/// </summary>
public sealed class GameBoyKinematicControllerTests(ITestOutputHelper output) : KinematicControllerTests(output)
{
    private readonly ITestOutputHelper output = output;

    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void Complete_scene_has_bounded_step_draw_and_frame_intervals()
    {
        var kinematics = KinematicFixture.Sdk;
        var source = kinematics.Source
            .Replace("i16 ticks;", "i16 ticks; u8 phase;", StringComparison.Ordinal)
            .Replace("body.Step(rules", "phase = 1; body.Step(rules", StringComparison.Ordinal)
            .Replace("if (body.hitCeiling)", "phase = 2; if (body.hitCeiling)", StringComparison.Ordinal)
            .Replace("Sprite.DrawWorld(Hero, body.x, body.y, 0);", "phase = 3; Sprite.DrawWorld(Hero, body.x, body.y, 0); phase = 4;", StringComparison.Ordinal);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, kinematics.Directory, sdkLibraryRegistry: kinematics.Registry);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.TracedWramBytes.Add(build.Report.UserVariables.Single(v => v.Name == "game.phase").Address);
        cpu.RunFrames(150);
        cpu.Held.UnionWith(["right", "b"]);
        cpu.RunFrames(270);
        var writes = cpu.WramByteWrites.Where(w => w.Cycles >= 150 * GameBoyTestCpu.DmgCyclesPerFrame).ToArray();
        for (var frame = 151; frame < 269; frame++)
            Assert.Single(writes.Where(w => w.Value == 2 && w.Cycles / GameBoyTestCpu.DmgCyclesPerFrame == frame));
        for (int phase = 1; phase <= 4; phase++)
        {
            var costs = writes.Zip(writes.Skip(1)).Where(w => w.First.Value == phase).Select(w => w.Second.Cycles - w.First.Cycles).Order().ToArray();
            var budget = phase switch { 1 => 20_000, 2 => 70_224, 3 => 3_000, _ => 2_000 };
            Assert.True(costs.Max() <= budget, $"phase {phase}: maximum {costs.Max()} exceeds {budget} DMG cycles");
            output.WriteLine($"phase {phase}: maximum <= {budget} DMG cycles");
        }
    }
}
