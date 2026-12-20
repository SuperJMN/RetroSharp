namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The sprite budget counts on the Master System and the Game Gear as on every other target
/// (<see cref="SpriteBudgetConformanceCases"/>).
/// </summary>
[LongRunning]
public sealed class MasterSystemSpriteBudgetConformanceTests
{
    public static TheoryData<string, bool> Cases
    {
        get
        {
            var cases = new TheoryData<string, bool>();
            foreach (var conformanceCase in SpriteBudgetConformanceCases.All)
            {
                cases.Add(conformanceCase.Name, false);
                cases.Add(conformanceCase.Name, true);
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_sprite_budget_program_has_its_conformant_outcome(string name, bool gameGear) =>
        SpriteBudgetConformanceCases.Assert(
            SpriteBudgetConformanceCases.Named(name),
            gameGear ? "Game Gear" : "Master System",
            (source, directory) => MasterSystemRomCompiler.CompileSource(
                source,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem));
}
