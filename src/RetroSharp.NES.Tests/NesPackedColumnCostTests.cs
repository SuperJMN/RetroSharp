namespace RetroSharp.NES.Tests;

using RetroSharp.NES.Testing;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// What the patch of taken collectibles into the NES packed camera's prepared columns costs, measured on
/// <see cref="NesTestCpu"/> by <see cref="NesPackedColumnCostProbe"/> over runner-lift's level with coins. The
/// columns' own writes are bounded where the picture is checked: each vertical blank of the 16-pixel walk over
/// runner's world in <see cref="NesColumnLeadTests"/> ends its writes within the window and the frame plan's model.
/// </summary>
public sealed class NesPackedColumnCostTests(ITestOutputHelper output)
{
    // The patch of the edge lists into the prepared columns of runner-lift's level with coins
    // (#1504), on a frame that writes a coin's two cells into a column; runner-lift itself collects
    // and sets no tiles, so it has no patch.
    private const long PatchWorst = 231;

    // Each bound is today's value and this margin, so that a placement change elsewhere (a branch
    // that crosses a page) does not fail it; anything dearer is a regression.
    private const int MarginPercent = 2;

    /// <summary>
    /// runner-lift's level with three coins past column 255 (<see cref="CollectibleTests"/>): once the
    /// camera reaches the runner, he takes the coins, walks left until their columns leave the name
    /// tables, and back right, so the packed camera prepares those columns again and the frame
    /// boundary patches the taken coins into them before the commit (#1504).
    /// </summary>
    [Fact]
    public void The_patch_of_taken_coins_into_prepared_columns_costs_no_more_than_today()
    {
        const int startX = 2200;
        const int leftX = 1600;
        const int rightX = 2336;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            CollectibleTests.CoinRunnerGame("Part2.tmx", startX, leftX, rightX),
            CollectibleTests.RunnerLiftCoinDirectory(),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new NesTestCpu(build.Rom);
        var probe = new NesPackedColumnCostProbe(cpu, build);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var runnerX = variables["game.runner.x"];
        int RunnerX() => (short)(cpu.Ram(runnerX) | cpu.Ram((ushort)(runnerX + 1)) << 8);
        void Run(int frames, Func<bool> until)
        {
            for (var frame = 0; frame < frames && !until(); frame++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }
        }

        void Walk(string button, Func<int, bool> until)
        {
            cpu.Held.Add(button);
            Run(900, () => until(RunnerX()));
            cpu.Held.Remove(button);
            Assert.True(until(RunnerX()), $"Walking {button} did not get the runner there: he is at x {RunnerX()}.");
        }

        Run(1500, () => NesNameTableRing.ShownCameraX(cpu, build.Report) >= startX - 128);
        Assert.True(NesNameTableRing.ShownCameraX(cpu, build.Report) >= startX - 128, $"The camera stopped at x {NesNameTableRing.ShownCameraX(cpu, build.Report)}, short of the runner.");
        Walk("right", x => x >= rightX);
        Walk("left", x => x <= leftX);
        Walk("right", x => x >= rightX);

        var patched = probe.Patches.Where(call => call.Patched).Select(call => call.Cycles).ToArray();
        output.WriteLine("runner-lift's level with coins on the NES (CPU cycles):");
        output.WriteLine($"  edge-list patch, every call: {Stat(probe.Patches.Select(call => call.Cycles))}");
        output.WriteLine($"  edge-list patch, calls that patched a column: {Stat(patched)}");
        Assert.True(cpu.Ram(variables["game.coins"]) == 3, $"The runner took {cpu.Ram(variables["game.coins"])} coins, not 3; the walk no longer collects them.");
        Assert.True(patched.Length > 0, "No patch wrote a taken coin into a prepared column; the walk back no longer prepares the coins' columns again.");
        var exceeded = Exceeds("the worst edge-list patch", probe.Patches.Max(call => call.Cycles), PatchWorst);
        Assert.True(exceeded is null, exceeded);
    }

    private static string? Exceeds(string what, long measured, long today)
    {
        var bound = today + (today * MarginPercent + 99) / 100;
        return measured <= bound ? null : $"{what} costs {measured} cycles, above its bound {bound} (today's {today} and {MarginPercent}%).";
    }

    private static string Stat(IEnumerable<long> values)
    {
        var all = values.ToArray();
        return all.Length == 0 ? "none" : $"n={all.Length} mean={all.Average():F0} min={all.Min()} max={all.Max()}";
    }
}
