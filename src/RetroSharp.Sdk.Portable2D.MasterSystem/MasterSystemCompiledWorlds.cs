namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Passive compiled scene entry populated during static setup and read by the camera, collision,
/// collectible, sprite, animation, and read-only data subsystems until Stages D.2b–D.4d move
/// those subsystems out of <c>RetroSharp.MasterSystem</c>.
/// </summary>
internal sealed record MasterSystemCompiledWorld(int Id, SdkResourceHandle Handle, MasterSystemTiledWorld Tiled, SourceSpan Declaration)
{
    internal string Symbol { get; } = Handle.Symbol;
    internal string Name => Handle.Name;

    internal byte[] NameTable { get; init; } = [];

    internal byte[] Colors { get; init; } = [];

    /// <summary>Deduplicated scene object pattern set index from <see cref="Portable2DMasterSystemSpritePatterns.SetOf"/>, or -1 if empty (#4570).</summary>
    internal int SpriteSetIndex { get; init; } = -1;

    /// <summary>Per-scene sprite pattern tiles uploaded to VRAM at <c>Scene.Activate</c> (#4570).</summary>
    internal byte[] SpriteTiles { get; init; } = [];

    /// <summary>First sprite pattern-table tile index (<c>$2000 + SpriteFirstTile * 32</c>) for <see cref="SpriteTiles"/>.</summary>
    internal int SpriteFirstTile { get; init; }
}

/// <summary>
/// The sizes of the compiled worlds in a multi-scene program, when they differ (#2271): the camera, collision and
/// tile-change code is built for the largest, and reads the active world's size from runtime RAM. Every world starts at
/// one stream row.
/// </summary>
internal static class MasterSystemWorldSizes
{
    /// <summary>The sizes of <paramref name="worlds"/>, or null when they share one, which the code then takes as constants.</summary>
    internal static MasterSystemWorldSizesSummary? Of(IReadOnlyList<MasterSystemCompiledWorld> worlds)
    {
        var sized = worlds.Select(world => world.Tiled.World).ToArray();
        var shape = SdkWorldSetShape.Of(sized.Select(world => (world.Width, world.Height)));
        return shape.SizeVaries
            ? new MasterSystemWorldSizesSummary(
                shape.Width,
                shape.Height,
                sized[0].StreamY,
                sized.Min(world => world.BandRows),
                sized.Any(world => MasterSystemLineTable.IsSplitFor(world.Width, world.Height)),
                new MasterSystemWorld(shape.Width, sized[0].StreamY, shape.Height, [], []),
                sized)
            : null;
    }
}

/// <summary>The sizes of the worlds a program activates, when they differ (#2271): the largest, which the shared code is built for, and each world.</summary>
internal sealed record MasterSystemWorldSizesSummary(
    int Width,
    int Height,
    int StreamY,
    int SmallestBandRows,
    bool TilesSplit,
    MasterSystemWorld Largest,
    IReadOnlyList<MasterSystemWorld> Worlds);

/// <summary>A map of the program as the library reads it: its runtime id, its name (null for the one map), its world, tile changes and items.</summary>
internal sealed record MasterSystemCompiledMapData(
    int Id,
    string? Name,
    MasterSystemWorld Map,
    WorldTileChanges? TileChanges,
    WorldCollectibles? Items);
