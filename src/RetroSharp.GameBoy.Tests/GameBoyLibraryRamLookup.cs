namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;

/// <summary>
/// Resolves library-reserved RAM symbols and blocks from a finished <see cref="GameBoyRomBuildResult"/>
/// so Game Boy tests read dynamic library addresses rather than hardcoded target layout constants.
/// </summary>
internal static class GameBoyLibraryRamLookup
{
    private static readonly HashSet<string> WorldActivationResetBlockNames = new(StringComparer.Ordinal)
    {
        "camera",
        "camera_streaming",
        "camera_extended_streaming",
        "packed_camera",
        "world_pack_state",
        "collision_query",
    };

    internal static ushort RamAddress(this GameBoyRomBuildResult build, string symbolName) =>
        LibraryRamLookup.Address(build.Report.LibraryRamSymbols, symbolName);

    internal static bool TryRamAddress(this GameBoyRomBuildResult build, string symbolName, out ushort address) =>
        LibraryRamLookup.TryAddress(build.Report.LibraryRamSymbols, symbolName, out address);

    /// <summary>Where the audio library of <paramref name="build"/> keeps whether the music plays, or null when it plays no audio.</summary>
    internal static ushort? AudioUpdateAddress(this GameBoyRomBuildResult build) =>
        build.TryRamAddress("audio.MusicActive", out var address) ? address : null;

    internal static ReservedRamBlock RamBlock(this GameBoyRomBuildResult build, string blockName) =>
        LibraryRamLookup.Block(build.Report.LibraryRam, blockName);

    internal static IReadOnlyList<ReservedRamBlock> WorldActivationResetBlocks(this GameBoyRomBuildResult build) =>
        [.. build.Report.LibraryRam.Where(block => WorldActivationResetBlockNames.Contains(block.Name))];
}
