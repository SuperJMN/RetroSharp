namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The RetroSharp.Kinematics tile pieces on the Game Boy follow their rules one by one, over the level of
/// samples/tile-pieces, and each call costs at most its budget in T-cycles (<see cref="TilePieceRulesProgram"/>).
/// </summary>
public sealed class TilePieceRulesTests(ITestOutputHelper output)
{
    // Upper bounds with about half again over what each call measured when the pieces were written. A climbing
    // pixel is mostly its Scene.AabbTiles probe, whose cost grows with the world row on this target.
    private static readonly Dictionary<string, long> Budgets = new()
    {
        ["ClimbPiece.Touch"] = 1700,
        ["ClimbPiece.Step, climbing a pixel"] = 11000,
        // Which bank a helper lands in moves with the fixed bank's size; a call that crosses banks adds two trampolines.
        ["ClimbPiece.Step, off the vine"] = 800,
        ["SpikesPiece.Touch, hurting"] = 1800,
        ["SpikesPiece.Step"] = 200,
        ["SpringPiece.Launch, launching"] = 1800,
    };

    [Fact]
    public void Climb_spring_and_spikes_pieces_follow_their_rules_within_their_cost()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            TilePieceRulesProgram.Source,
            TilePieceRulesProgram.WorldDirectory,
            sdkLibraryRegistry: TilePieceRulesProgram.Registry(TestRepository.Directory));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var mark = variables[TilePieceRulesProgram.Mark];
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        cpu.TracedWramBytes.Add(mark);

        cpu.RunFrames(240);

        TilePieceRulesProgram.AssertPassed(cpu.Wram(variables["game.done"]), cpu.Wram(variables["game.failures"]), cpu.Wram(variables["game.lastFailure"]));
        var writes = cpu.WramByteWrites.Where(write => write.Address == mark).Select(write => ((int)write.Value, write.Cycles)).ToList();
        output.WriteLine(TilePieceRulesProgram.AssertCostsWithin(TilePieceRulesProgram.Costs(writes), Budgets));
    }
}
