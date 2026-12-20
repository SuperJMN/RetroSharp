namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The RetroSharp.Kinematics tile pieces on the NES follow their rules one by one, over the level of
/// samples/tile-pieces, and each call costs at most its budget in CPU cycles (<see cref="TilePieceRulesProgram"/>).
/// </summary>
public sealed class TilePieceRulesTests(ITestOutputHelper output)
{
    // Upper bounds with about half again over what each call measured when the pieces were written. A climbing
    // pixel is mostly its Scene.AabbTiles probe, whose cost grows with the world row on this target.
    private static readonly Dictionary<string, long> Budgets = new()
    {
        ["ClimbPiece.Touch"] = 500,
        ["ClimbPiece.Step, climbing a pixel"] = 10000,
        ["ClimbPiece.Step, off the vine"] = 250,
        ["SpikesPiece.Touch, hurting"] = 500,
        ["SpikesPiece.Step"] = 60,
        ["SpringPiece.Launch, launching"] = 500,
    };

    [Fact]
    public void Climb_spring_and_spikes_pieces_follow_their_rules_within_their_cost()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            TilePieceRulesProgram.Source,
            TilePieceRulesProgram.WorldDirectory,
            sdkLibraryRegistry: TilePieceRulesProgram.Registry(TestRepository.Directory));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var mark = variables[TilePieceRulesProgram.Mark];
        var cpu = new NesTestCpu(build.Rom);
        cpu.TracedRamBytes.Add((ushort)(mark & 0x07FF));

        cpu.RunFrames(240);

        TilePieceRulesProgram.AssertPassed(cpu.Ram(variables["game.done"]), cpu.Ram(variables["game.failures"]), cpu.Ram(variables["game.lastFailure"]));
        var writes = cpu.RamByteWrites.Where(write => write.Address == (mark & 0x07FF)).Select(write => ((int)write.Value, write.Cycle)).ToList();
        output.WriteLine(TilePieceRulesProgram.AssertCostsWithin(TilePieceRulesProgram.Costs(writes), Budgets));
    }
}
