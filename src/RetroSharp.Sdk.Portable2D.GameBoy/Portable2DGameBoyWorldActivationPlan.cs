namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// Plans Game Boy multi-scene layout and tile rebasing for Portable2D scene activation: every scene
/// numbers its own background tiles after the program's font glyphs, aligns its columns to 32 tiles,
/// and packs into a composite one-tile metatile <see cref="SerializedWorldPack"/>.
/// </summary>
internal static class Portable2DGameBoyWorldActivationPlan
{
    private const int WorldOriginAlignmentTiles = 32;

    internal static GameBoyMapLayout Layout(GameBoyMapLayoutRequest context)
    {
        var inputs = context.Inputs;
        if (inputs.Count == 0)
        {
            throw new InternalCompilerError("Game Boy scene activation requires at least one declared SceneAsset.");
        }

        if (inputs.Count > byte.MaxValue)
        {
            throw Diagnostics.Error(
                inputs[byte.MaxValue].Span,
                DiagnosticCodes.TargetCapacityExceeded,
                "Game Boy scene activation supports at most 255 declared scenes. Combine smaller scenes or remove unused declarations.");
        }

        var firstSceneTile = GameBoyBackgroundImage.FirstTile + context.Glyphs;
        var placedMaps = new List<GameBoyPlacedMapResult>(inputs.Count);
        var nextOrigin = 0;
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            var origin = Align(nextOrigin, WorldOriginAlignmentTiles);
            if (input.Width <= 0 || input.Height <= 0)
            {
                throw new InternalCompilerError($"Game Boy SceneAsset '{input.Name}' must contain at least one hardware tile.");
            }

            nextOrigin = checked(origin + input.Width);
            if (nextOrigin > ushort.MaxValue)
            {
                throw Diagnostics.Error(
                    input.Span,
                    DiagnosticCodes.TargetCapacityExceeded,
                    $"Game Boy multi-scene placement requires {nextOrigin} hardware columns, exceeding the 16-bit coordinate limit. Make the scenes narrower or remove unused declarations.");
            }

            placedMaps.Add(RebaseMap(
                index,
                input,
                origin,
                checked((byte)(index + 1)),
                context.CameraStreaming.RepeatsHorizontally(input.Symbol),
                GameBoyBackgroundImage.FirstTile,
                context.Glyphs,
                context.MapTileSlot));
        }

        // The last scene sets the right edge and the tallest scene sets the row count.
        var tallest = inputs.MaxBy(input => input.Height)!;
        var size = new GameBoyCompositeSize(nextOrigin, inputs[^1].Span, tallest.Height, tallest.Span);
        var compositeHeight = size.Height;
        var compositeWidth = size.Width;
        var tileIds = new int[checked(compositeWidth * compositeHeight)];
        var flags = new WorldTileFlags[tileIds.Length];
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            var placed = placedMaps[index];
            for (var y = 0; y < input.Height; y++)
            {
                for (var x = 0; x < input.Width; x++)
                {
                    var sourceIndex = y * input.Width + x;
                    var targetIndex = y * compositeWidth + placed.OriginTileX + x;
                    tileIds[targetIndex] = placed.WorldTileIds[sourceIndex];
                    flags[targetIndex] = input.WorldFlags[sourceIndex];
                }
            }
        }

        var tileOverflowSpan = placedMaps
            .Where(placed => placed.WorldTileIds.Any(id => id > byte.MaxValue))
            .Select(placed => inputs[placed.InputIndex].Span)
            .FirstOrDefault(inputs[0].Span);
        var serialized = BuildOneTileMetatilePack(compositeWidth, compositeHeight, tileIds, flags, tileOverflowSpan);
        var startupId = context.ActivationProgram.Catalog.StartupWorld is { } startup
            ? placedMaps[FindInputIndex(inputs, startup.Handle.Symbol)].RuntimeId
            : (byte)0;
        return new GameBoyMapLayout(firstSceneTile, startupId, placedMaps, serialized, size, tileIds, flags);
    }

    private static int FindInputIndex(IReadOnlyList<GameBoyDeclaredMapInput> inputs, string symbol)
    {
        for (var index = 0; index < inputs.Count; index++)
        {
            if (string.Equals(inputs[index].Symbol, symbol, StringComparison.Ordinal))
            {
                return index;
            }
        }

        throw new InternalCompilerError($"Unknown startup Game Boy SceneAsset '{symbol}'.");
    }

    // The scene's tiles, imported as slots from tile 1, as the background's numbers of the slots `glyphs` later.
    private static GameBoyPlacedMapResult RebaseMap(
        int inputIndex,
        GameBoyDeclaredMapInput input,
        int origin,
        byte runtimeId,
        bool repeatsHorizontally,
        int firstGeneratedBackgroundTile,
        int glyphs,
        Func<int, int> mapTileSlot)
    {
        byte Rebase(byte tileId) => checked((byte)RebaseInt(tileId));
        int RebaseInt(int tileId) => tileId < firstGeneratedBackgroundTile
            ? tileId
            : mapTileSlot(tileId + glyphs);

        var backgroundTileIds = input.BackgroundTileIds?.Select(Rebase).ToArray();
        var worldTileIds = input.WorldTileIds.Select(RebaseInt).ToArray();
        var sceneTiles = input.SceneTiles?.Select(Rebase).ToArray();
        var setTilePictures = input.SetTilePictures.ToDictionary(
            picture => picture.Key,
            picture => (IReadOnlyList<int>)picture.Value.Select(RebaseInt).ToArray());
        var animations = input.Animations
            .Select(animation => new GameBoyAnimationTileIds(
                animation.StableTileIds.Select(Rebase).ToArray(),
                animation.FrameSourceTileIds.Select(frame => frame.Select(Rebase).ToArray()).ToArray()))
            .ToArray();
        var tileMap = input.TileMap.Select(Rebase).ToArray();

        return new GameBoyPlacedMapResult(
            inputIndex,
            origin,
            runtimeId,
            repeatsHorizontally,
            tileMap,
            worldTileIds,
            backgroundTileIds,
            sceneTiles,
            setTilePictures,
            animations);
    }

    private static SerializedWorldPack BuildOneTileMetatilePack(
        int width,
        int height,
        IReadOnlyList<int> tileIds,
        IReadOnlyList<WorldTileFlags> flags,
        SourceSpan overflowSpan)
    {
        var maximumTileId = tileIds.Max();
        if (maximumTileId > byte.MaxValue)
        {
            throw Diagnostics.Error(
                overflowSpan,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Game Boy multi-scene tiles require tile id {maximumTileId}, exceeding the 8-bit background tile range. Reuse tiles or reduce the number of unique tiles in the scene.");
        }

        var visualCount = maximumTileId + 1;
        var expansions = Enumerable.Range(0, visualCount).Select(value => checked((byte)value)).ToArray();
        var orderedFlags = flags
            .Append(WorldTileFlags.Empty)
            .Distinct()
            .OrderBy(value => (byte)value)
            .ToArray();
        var collisionProfiles = orderedFlags
            .Select(value => new WorldPackCollisionProfile([value]))
            .ToArray();
        var collisionIds = orderedFlags
            .Select((value, index) => (value, index))
            .ToDictionary(item => item.value, item => checked((ushort)item.index));

        return WorldPackSerializer.Build(
            width,
            height,
            metatileWidth: 1,
            metatileHeight: 1,
            visualCount,
            tileIds.Select(id => checked((ushort)id)).ToArray(),
            collisionProfiles,
            flags.Select(value => collisionIds[value]).ToArray(),
            expansions,
            targetCellStride: 1,
            WorldPackRawPlanes.All);
    }

    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);
}

/// <summary>One declared map's raw imported tile arrays, which the activated maps' layout rebases.</summary>
internal sealed record GameBoyDeclaredMapInput(
    string Symbol,
    string Name,
    SourceSpan Span,
    int Width,
    int Height,
    int StreamY,
    int TileCount,
    byte[] TileMap,
    int[] WorldTileIds,
    WorldTileFlags[] WorldFlags,
    byte[]? BackgroundTileIds,
    byte[]? SceneTiles,
    IReadOnlyDictionary<uint, IReadOnlyList<int>> SetTilePictures,
    IReadOnlyList<GameBoyAnimationTileIds> Animations);

/// <summary>Rebased tile arrays and placement coordinates produced for one declared map.</summary>
internal sealed record GameBoyPlacedMapResult(
    int InputIndex,
    int OriginTileX,
    byte RuntimeId,
    bool RepeatsHorizontally,
    byte[] TileMap,
    int[] WorldTileIds,
    byte[]? BackgroundTileIds,
    byte[]? SceneTiles,
    IReadOnlyDictionary<uint, IReadOnlyList<int>> SetTilePictures,
    IReadOnlyList<GameBoyAnimationTileIds> Animations);

/// <summary>
/// What the layout of the activated maps reads: the scenes the program activates, the camera, the glyphs before every
/// scene's tiles (from <see cref="GameBoyBackgroundImage.FirstTile"/>), the background's number of each tile slot, and the declared maps.
/// </summary>
internal sealed record GameBoyMapLayoutRequest(
    SdkWorldActivationProgram ActivationProgram,
    SdkCameraStreamingFeatures CameraStreaming,
    int Glyphs,
    Func<int, int> MapTileSlot,
    IReadOnlyList<GameBoyDeclaredMapInput> Inputs);

/// <summary>The composite's dimensions and the declarations that set them.</summary>
internal sealed record GameBoyCompositeSize(int Width, SourceSpan WidthAt, int Height, SourceSpan HeightAt);

/// <summary>The activated maps laid out side by side: their first tile, the startup map's id, each map, and the composite.</summary>
internal sealed record GameBoyMapLayout(
    int FirstSceneTile,
    byte StartupId,
    IReadOnlyList<GameBoyPlacedMapResult> PlacedMaps,
    SerializedWorldPack CompositePack,
    GameBoyCompositeSize Size,
    int[] CompositeTileIds,
    WorldTileFlags[] CompositeFlags);
