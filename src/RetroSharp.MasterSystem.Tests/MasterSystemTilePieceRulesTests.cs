namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

/// <summary>
/// The RetroSharp.Kinematics tile pieces on the Master System follow their rules one by one, over the level
/// of samples/tile-pieces, and each call costs at most its budget in T-states (<see cref="TilePieceRulesProgram"/>).
/// </summary>
public sealed class MasterSystemTilePieceRulesTests(ITestOutputHelper output)
{
    // Upper bounds with about half again over what each call measured when the pieces were written. A climbing
    // pixel is mostly its Scene.AabbTiles probe.
    private static readonly Dictionary<string, long> Budgets = new()
    {
        ["ClimbPiece.Touch"] = 1400,
        ["ClimbPiece.Step, climbing a pixel"] = 4200,
        ["ClimbPiece.Step, off the vine"] = 450,
        ["SpikesPiece.Touch, hurting"] = 1500,
        ["SpikesPiece.Step"] = 150,
        ["SpringPiece.Launch, launching"] = 1500,
    };

    [Fact]
    public void Climb_spring_and_spikes_pieces_follow_their_rules_within_their_cost()
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            TilePieceRulesProgram.Source,
            TilePieceRulesProgram.WorldDirectory,
            sdkLibraryRegistry: TilePieceRulesProgram.Registry(TestRepository.Path),
            sdkLibraryImports: ["RetroSharp.Portable2D", "RetroSharp.Kinematics"],
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = Variables(compiled);
        var mark = variables[TilePieceRulesProgram.Mark];
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.TraceWritesTo(mark);
        var writes = new List<(int Value, long Cycle)>();

        for (var frame = 0; frame < 240; frame++)
        {
            machine.RunFrame();
            writes.AddRange(machine.LastFrameTracedWrites.Where(write => write.Address == mark).Select(write => ((int)write.Value, (long)write.Cycle)));
        }

        TilePieceRulesProgram.AssertPassed(machine.Peek(variables["game.done"]), machine.Peek(variables["game.failures"]), machine.Peek(variables["game.lastFailure"]));
        output.WriteLine(TilePieceRulesProgram.AssertCostsWithin(TilePieceRulesProgram.Costs(writes), Budgets));
    }
}
