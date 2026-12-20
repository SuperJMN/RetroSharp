namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

internal sealed record Portable2DGameBoyImage : GameBoyBackgroundImage
{
    public override string PayloadName => "worldpack";
    public override string FlagPlaneName => "collision-plane";

    internal required Portable2DGameBoyMaps? Scenes { get; init; }
    internal required Portable2DGameBoyMapImage? Map { get; init; }
    internal IReadOnlyList<Portable2DGameBoyMapImage> Maps => Scenes?.Maps ?? (Map is { } map ? [map] : []);

    public override GameBoyActivatedMaps? Activations => Scenes?.Transfers;
    public override bool AnimatedTileSpans(int tile) => Maps.Any(map => map.Animations.Any(animation => animation.Spans(tile)));
    public override IReadOnlyList<GameBoyAnimationTileIds>? AnimationTilesOf(string resource) =>
        Maps.FirstOrDefault(map => map.Symbol == resource)?.Animations.Select(animation => animation.TileIds()).ToArray();

    internal bool MixesHorizontalRepeat { get; init; }
    internal int CameraWorldHeight => Activations is not null && FlagMapSize is { } size ? size.Height : Columns.Height;

    internal required Size2D? FlagMapSize { get; init; }
    internal required bool RepeatsVertically { get; init; }
    internal required bool ShowsMapOnce { get; init; }
    internal required bool RepeatsHorizontally { get; init; }

    internal GameBoyMultiMapDescriptor? MultiMap =>
        this is { Scenes: { } activations, FlagMapSize: { } composite }
            ? new GameBoyMultiMapDescriptor(
                activations.Maps,
                activations.StartupId,
                composite.Width,
                composite.Height)
            : null;
}

internal static class GameBoyVideoExtensions
{
    extension(GameBoyVideoServices services)
    {
        private Portable2DGameBoyImage LibraryImage => (Portable2DGameBoyImage)services.Image;
        internal GameBoyMultiMapDescriptor? MultiMap => services.LibraryImage.MultiMap;
        internal bool SubtractsSceneOrigin => services.LibraryImage.UsesOriginOffset;
        internal bool MixesHorizontalRepeat => services.LibraryImage.MixesHorizontalRepeat;
        internal bool RepeatsWorldVertically => services.LibraryImage.RepeatsVertically;
    }
}

/// <summary>The same placed maps as scene descriptors for the library and copy sources for the machine.</summary>
internal sealed record Portable2DGameBoyMaps(
    IReadOnlyList<Portable2DGameBoyMapImage> Maps,
    int FirstTile,
    byte StartupId,
    string? StartupSymbol)
{
    internal GameBoyActivatedMaps Transfers { get; } = new(Maps, FirstTile, StartupSymbol);
}

internal sealed record Portable2DGameBoyMapImage : GameBoyMapImage
{
    public required int OriginTileX { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>The background row the map's band starts at.</summary>
    public required int StreamY { get; init; }

    public required bool RepeatsHorizontally { get; init; }

    /// <summary>The tile of each cell, row by row.</summary>
    public required int[] TileIds { get; init; }

    /// <summary>The tiles of each tile <c>SetTile</c> draws in the map, by gid.</summary>
    public required IReadOnlyDictionary<uint, IReadOnlyList<int>> TilePictures { get; init; }

    /// <summary>The map's animated tiles.</summary>
    public required IReadOnlyList<GameBoyTileAnimation> Animations { get; init; }

    /// <summary>The BGP the map shows with, its backdrop tone's.</summary>
    public required byte Bgp { get; init; }

    public required byte Obp0 { get; init; }

    public required byte Obp1 { get; init; }
}

/// <summary>
/// An animated tile: its stable tiles, consecutive in video memory, and the frames whose source tiles the run time
/// copies into them.
/// </summary>
internal sealed record GameBoyTileAnimation(IReadOnlyList<byte> StableTileIds, IReadOnlyList<GameBoyTileAnimationFrame> Frames)
{
    /// <summary>Its tiles and each frame's source tiles, the tile numbers the upload uses.</summary>
    public GameBoyAnimationTileIds TileIds() => new(StableTileIds, [.. Frames.Select(frame => frame.SourceTileIds)]);

    /// <summary>Whether its stable tiles lie on both sides of <paramref name="tile"/>: one below it, one at it or past it.</summary>
    public bool Spans(int tile) => StableTileIds.Min() < tile && StableTileIds.Max() >= tile;
}

/// <summary>A frame of an animated tile: how long it shows and the tiles it copies.</summary>
internal sealed record GameBoyTileAnimationFrame(ushort DurationTicks, byte[] SourceTileIds);
