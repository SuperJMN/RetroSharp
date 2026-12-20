namespace RetroSharp.NES.Tests;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// What Portable2D keeps of a NES program's static setup (#4986, #4991): the maps, tiles, starts and Tiled worlds of its
/// scenes that the machine's background does not hold, for the tests that check the screen or the camera's commit
/// against them.
/// </summary>
internal static class NesLibraryStaticSetup
{
    extension(NesVideoProgram program)
    {
        public NesRuntimeBackground RuntimeBackground => Of(program).Image.Runtime;
    }

    public static Portable2DNesBackgroundSetup Of(NesVideoProgram program) =>
        program.MachineExtensions.Extensions.OfType<Portable2DNesExtension>().Single().Background;

    /// <summary>The one scene of <paramref name="program"/> as the library keeps it, or null without one or with activated scenes.</summary>
    public static NesTiledWorldPack? LibraryMap(this NesVideoProgram program) => Of(program).Scenes.PackedMap;

    /// <summary>The activated scene <paramref name="index"/> of <paramref name="program"/> as the library keeps it.</summary>
    public static NesTiledWorldPack LibraryScene(this NesVideoProgram program, int index) => Of(program).Scenes.Activated![index].Packed;

    /// <summary>The music and sound effects of <paramref name="program"/> as the library compiles them.</summary>
    public static Portable2DNesAudioAssets LibraryAudio(this NesVideoProgram program) => Of(program).Audio;

    public static NesRawColumnCommit RawColumnCommit(NesCameraConfig config, NesVideoProgram program) =>
        NesRawColumnCommit.For(config, Portable2DNesExtension.BuildCameraSetupContext(Of(program).Image, null), Of(program));
}
