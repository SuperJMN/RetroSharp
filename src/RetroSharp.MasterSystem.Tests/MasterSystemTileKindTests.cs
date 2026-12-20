namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Game-defined tile kinds on the Master System as on every other target (<see cref="TileKindPrograms"/>).
/// </summary>
public sealed class MasterSystemTileKindTests
{
    public static TheoryData<string> Cases => TileKindPrograms.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_tile_kind_program_leaves_its_values(string name) =>
        TileKindPrograms.Assert(TileKindPrograms.Named(name), (source, directory) => MasterSystemCodegenRun.Run(Compile(source, directory)));

    [Fact]
    public void A_tall_world_keeps_its_kinds()
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            TileKindPrograms.TallWorldGame,
            TileKindPrograms.TallWorldDirectory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = MasterSystemManagedGame.NewMachine(compiled);
        for (var frame = 0; frame < 30; frame++)
        {
            MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
        }

        TileKindPrograms.AssertWorldValues("Master System", name => MasterSystemSampleObservation.SignedWord(machine, variables[name]));
    }

    private static MasterSystemCompileResult Compile(string source, string directory) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            "import RetroSharp.Portable2D;\n" + source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
