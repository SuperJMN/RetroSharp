namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The box queries answer on the Master System as on every other target (<see cref="AabbQueryConformanceCases"/>).
/// </summary>
public sealed class MasterSystemAabbQueryConformanceTests
{
    public static TheoryData<string> Cases => AabbQueryConformanceCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_box_query_program_has_its_conformant_outcome(string name) =>
        AabbQueryConformanceCases.Named(name).Assert("Master System", (source, worlds) =>
            MasterSystemCodegenRun.Run(Compile(source, worlds), maxFrames: worlds is null ? 12 : 1200));

    // The Game Gear shows less of the world, but a box past the active world's edges answers as on the Master System.
    [Theory]
    [InlineData("a box past the active scene's edges finds no tile, though another activatable scene has one there")]
    [InlineData("a box past the active scene's right edge counts round to that scene unless it is narrower than the screen")]
    [InlineData("camera boxes read negative signed screen X with and without changed cells")]
    [InlineData("repeating camera boxes keep the carry past the signed pixel limit")]
    [InlineData("repeating camera boxes split changed cells across the wrap seam")]
    [InlineData("mixed repeating and shown-once scenes switch changed-cell wrapping on activation")]
    public void A_box_past_the_active_world_of_a_game_gear_program_has_its_conformant_outcome(string name) =>
        AabbQueryConformanceCases.Named(name).Assert("Master System", (source, worlds) =>
            MasterSystemCodegenRun.Run(Compile(source, worlds, MasterSystemProfile.GameGear), maxFrames: 1200, gameGear: true));

    private static MasterSystemCompileResult Compile(string source, string? worlds, MasterSystemProfile? profile = null) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            "import RetroSharp.Portable2D;\n" + source,
            worlds,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
}
