using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D;

namespace RetroSharp.Sdk.Portable2D.NES;

internal sealed class NesCompiledSpriteAsset
{
    public required string Name { get; init; }

    // The resource file the asset was compiled from, to place a limit its use crosses after placement.
    public required string SourcePath { get; init; }

    public required int FirstTile { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    public required int LogicalWidth { get; init; }

    public required int LogicalHeight { get; init; }

    public required int FrameCount { get; init; }

    public required int TilesPerFrame { get; init; }

    public required byte[] TileData { get; init; }

    public required IReadOnlyList<NesMetaspritePiece> Pieces { get; init; }

    public required IReadOnlyList<NesCompiledSpriteFrame> Frames { get; init; }

    public required bool HasFrameLocalComposition { get; init; }

    public required IReadOnlyList<byte[]?> SuggestedPalettes { get; init; }

    public required IReadOnlyList<byte> UsedPaletteToneMasks { get; init; }

    /// <summary>
    /// Whether this non-frame-local asset's placed tiles remain strictly contiguous (<c>FirstTile + frame * TilesPerFrame + piece</c>)
    /// with no per-piece hardware flips, allowing the arithmetic draw path with zero lookup tables.
    /// </summary>
    public bool UsesContiguousArithmeticTiles { get; init; } = true;

    public byte[]? SuggestedPalette => SuggestedPalettes.Count > 0 ? SuggestedPalettes[0] : null;

    public int TileCount => TileData.Length / 16;

    public int MaxPieceCount => HasFrameLocalComposition
        ? Frames.Max(frame => frame.Pieces.Count)
        : Pieces.Count;

    public IReadOnlyList<SpriteTileFrameSlice> FrameTileSlices()
    {
        var slices = new SpriteTileFrameSlice[Frames.Count];
        for (var f = 0; f < Frames.Count; f++)
        {
            var pieces = Frames[f].Pieces;
            if (pieces.Count == 0)
            {
                slices[f] = new SpriteTileFrameSlice(0, 0);
                continue;
            }

            var min = pieces[0].TileOffset;
            var max = min;
            for (var p = 1; p < pieces.Count; p++)
            {
                var tile = pieces[p].TileOffset;
                if (tile < min)
                {
                    min = tile;
                }

                if (tile > max)
                {
                    max = tile;
                }
            }

            var count = max - min + 1;
            if (count != pieces.Count)
            {
                throw new InternalCompilerError(
                    $"NES sprite asset '{Name}' frame {f} has non-contiguous raw tile offsets [{min}..{max}] for {pieces.Count} pieces.");
            }

            slices[f] = new SpriteTileFrameSlice(min, count);
        }

        return slices;
    }

    public NesCompiledSpriteAsset WithTilePlan(PlannedSpriteTileAsset placed)
    {
        var remappedFrames = Frames
            .Select(frame => frame with
            {
                Pieces = frame.Pieces
                    .Select(piece =>
                    {
                        var tile = placed.Tiles[piece.TileOffset];
                        return piece with { TileOffset = tile.TileIndex, TileFlip = tile.Flip };
                    })
                    .ToArray(),
            })
            .ToArray();

        var contiguous = placed.Residency != SpriteResidency.Paged
            && !HasFrameLocalComposition
            && IsContiguousUnflipped(remappedFrames, placed.FirstTile, TilesPerFrame);
        return new NesCompiledSpriteAsset
        {
            Name = Name,
            SourcePath = SourcePath,
            FirstTile = placed.FirstTile,
            Width = Width,
            Height = Height,
            LogicalWidth = LogicalWidth,
            LogicalHeight = LogicalHeight,
            FrameCount = FrameCount,
            TilesPerFrame = TilesPerFrame,
            TileData = TileData,
            Pieces = Pieces,
            Frames = remappedFrames,
            HasFrameLocalComposition = HasFrameLocalComposition,
            UsesContiguousArithmeticTiles = contiguous,
            SuggestedPalettes = SuggestedPalettes,
            UsedPaletteToneMasks = UsedPaletteToneMasks,
        };
    }

    private static bool IsContiguousUnflipped(IReadOnlyList<NesCompiledSpriteFrame> frames, int firstTile, int tilesPerFrame)
    {
        for (var f = 0; f < frames.Count; f++)
        {
            var pieces = frames[f].Pieces;
            for (var p = 0; p < pieces.Count; p++)
            {
                var piece = pieces[p];
                if (piece.TileFlip != SpriteTransform.None || piece.TileOffset != firstTile + (f * tilesPerFrame) + p)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Moves each pixel of the tiles of layer <c>n</c> from entry <c>e</c> to entry <c>entryMaps[n][e]</c>: the entries
    /// the layer's colors took in the physical palette it shares (PaletteSlotSharing). A null map leaves its layer as it is.
    /// </summary>
    public void MoveLayerEntries(IReadOnlyList<IReadOnlyList<int>?> entryMaps) =>
        ApplyLayerEntryMaps(TileData, entryMaps);

    /// <summary>
    /// Returns a copy of <see cref="TileData"/> with each layer's pixels remapped according to <paramref name="entryMaps"/>
    /// without mutating <see cref="TileData"/> (used for multi-scene sprite assets whose entry map may vary per scene, #4570).
    /// </summary>
    public byte[] TileDataWithMovedLayerEntries(IReadOnlyList<IReadOnlyList<int>?> entryMaps)
    {
        var copy = TileData.ToArray();
        ApplyLayerEntryMaps(copy, entryMaps);
        return copy;
    }

    private void ApplyLayerEntryMaps(byte[] data, IReadOnlyList<IReadOnlyList<int>?> entryMaps)
    {
        for (var layer = 0; layer < entryMaps.Count; layer++)
        {
            if (entryMaps[layer] is not { } map || map.Select((entry, index) => entry == index).All(same => same))
            {
                continue;
            }

            var tiles = Frames.SelectMany(frame => frame.Pieces)
                .Where(piece => piece.LayerIndex == layer)
                .Select(piece => piece.TileOffset)
                .Distinct();
            foreach (var tile in tiles)
            {
                for (var row = 0; row < 8; row++)
                {
                    var plane0 = tile * 16 + row;
                    var plane1 = plane0 + 8;
                    var moved0 = 0;
                    var moved1 = 0;
                    for (var bit = 0; bit < 8; bit++)
                    {
                        var entry = map[((data[plane0] >> bit) & 1) | (((data[plane1] >> bit) & 1) << 1)];
                        moved0 |= (entry & 1) << bit;
                        moved1 |= ((entry >> 1) & 1) << bit;
                    }

                    data[plane0] = (byte)moved0;
                    data[plane1] = (byte)moved1;
                }
            }
        }
    }

    public int MaxPaletteSlotOffset => Frames
        .SelectMany(frame => frame.Pieces)
        .Select(piece => piece.PaletteSlotOffset)
        .DefaultIfEmpty(0)
        .Max();
}

/// <summary>
/// One 8x8 hardware sprite of a compiled sprite: its offset in the logical sprite, its tile from the frame's first, the
/// palette slot it adds to the draw's, whether it may be left out, its layer and the flip its tile is drawn with.
/// </summary>
internal readonly record struct NesMetaspritePiece(
    int XOffset,
    int YOffset,
    int TileOffset,
    int PaletteSlotOffset = 0,
    bool Optional = false,
    int LayerIndex = 0,
    SpriteTransform TileFlip = SpriteTransform.None);

/// <summary>The pieces of one frame of a compiled sprite, cut from its row <paramref name="StartRow"/> (<see cref="SpriteFrameCuts"/>).</summary>
internal sealed record NesCompiledSpriteFrame(IReadOnlyList<NesMetaspritePiece> Pieces, int StartRow = 0);

internal static class NesSpriteAssetCompiler
{
    private static readonly SpriteFrameAssetContext FrameAssetContext = new(
        AssetDescription: "NES sprite asset",
        ColorIndexDescription: "NES color indexes");

    // 8x8 hardware sprites, 64 of them.
    private static readonly SpriteCellGrid CellGrid = new("NES", CellHeight: 8, NesTarget.Capabilities.SpriteCount);

    /// <param name="keepsCells">
    /// Whether the program numbers the sheet's tiles as background (ADR 0012), so every frame is cut from its first row.
    /// </param>
    public static NesCompiledSpriteAsset CompileFromFile(
        string name,
        string path,
        int firstTile,
        int? frameWidth = null,
        int? frameHeight = null,
        int? maxPaletteSlots = null,
        int? logicalWidth = null,
        int? logicalHeight = null,
        int? logicalOriginX = null,
        int? logicalOriginY = null,
        bool keepsCells = false)
    {
        if (!File.Exists(path))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"NES sprite asset file '{path}' does not exist.");
        }

        if (logicalWidth.HasValue)
        {
            if (frameWidth is null
                || frameHeight is null
                || logicalHeight is null
                || logicalOriginX is null
                || logicalOriginY is null)
            {
                throw new InternalCompilerError(
                    $"NES sprite asset '{name}' explicit layout reached the compiler without source dimensions, logical dimensions, and logical origin together; the declaration binding requires them.");
            }

            if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            {
                throw ResourceFiles.Error(
                    path,
                    DiagnosticCodes.ResourceFileInvalid,
                    $"NES sprite asset '{name}' explicit layout form requires a PNG source.");
            }

            return CompileFrameLocalPng(
                name,
                path,
                firstTile,
                frameWidth.Value,
                frameHeight.Value,
                maxPaletteSlots ?? 2,
                logicalWidth.Value,
                logicalHeight.Value,
                logicalOriginX.Value,
                logicalOriginY.Value,
                keepsCells);
        }

        if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"NES sprite asset '{path}' must be a .png file.");
        }

        var sprite = ReadPngFrames(path, frameWidth, frameHeight, maxPaletteSlots ?? 2);

        var sourceFrames = sprite.Layers[0].Frames;
        var frameCount = sourceFrames.Count;
        var legacyLogicalWidth = sourceFrames[0][0].Length;
        var legacyLogicalHeight = sourceFrames[0].Count;

        var layers = sprite.Layers
            .Select(layer => layer with { Frames = CellGrid.PadFrames(layer.Frames, path) })
            .ToList();
        var frames = layers[0].Frames;
        var width = frames[0][0].Length;
        var height = frames[0].Count;
        ValidateLayerGeometry(layers, frameCount, width, height);

        var pieces = BuildPieces(layers, width, height);
        var tilesPerFrame = pieces.Count;
        var tileCount = frames.Count * tilesPerFrame;

        var tileData = new byte[tileCount * 16];
        for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
        {
            for (var pieceIndex = 0; pieceIndex < pieces.Count; pieceIndex++)
            {
                var piece = pieces[pieceIndex];
                var frame = layers[piece.LayerIndex].Frames[frameIndex];
                var tile = frameIndex * tilesPerFrame + pieceIndex;
                WriteTile(frame, piece.XOffset, piece.YOffset, tileData, tile);
            }
        }

        return new NesCompiledSpriteAsset
        {
            Name = name,
            SourcePath = path,
            FirstTile = firstTile,
            Width = width,
            Height = height,
            LogicalWidth = legacyLogicalWidth,
            LogicalHeight = legacyLogicalHeight,
            FrameCount = frameCount,
            TilesPerFrame = tilesPerFrame,
            TileData = tileData,
            Pieces = pieces,
            Frames = Enumerable.Range(0, frameCount)
                .Select(frameIndex => new NesCompiledSpriteFrame(
                    pieces.Select(piece => piece with
                    {
                        TileOffset = frameIndex * tilesPerFrame + piece.TileOffset,
                    }).ToArray()))
                .ToArray(),
            HasFrameLocalComposition = false,
            SuggestedPalettes = layers.Select(layer => layer.SuggestedPalette).ToArray(),
            UsedPaletteToneMasks = layers.Select(layer => UsedToneMask(layer.Frames)).ToArray(),
        };
    }

    private static NesCompiledSpriteAsset CompileFrameLocalPng(
        string name,
        string path,
        int firstTile,
        int sourceFrameWidth,
        int sourceFrameHeight,
        int maxPaletteSlots,
        int logicalWidth,
        int logicalHeight,
        int logicalOriginX,
        int logicalOriginY,
        bool keepsCells)
    {
        SpriteSheetFrames.RequirePositiveFrameSize(sourceFrameWidth, sourceFrameHeight);
        if (maxPaletteSlots is < 1 or > 2)
        {
            throw new InternalCompilerError($"PNG sprite asset '{Path.GetFileName(path)}' reached the NES compiler with {maxPaletteSlots} palette slots; the declaration check allows one or two.");
        }

        if (logicalWidth <= 0 || logicalHeight <= 0 || logicalOriginX < 0 || logicalOriginY < 0
            || (long)logicalOriginX + logicalWidth > sourceFrameWidth
            || (long)logicalOriginY + logicalHeight > sourceFrameHeight)
        {
            throw new InternalCompilerError(
                $"NES sprite asset '{name}' logical rectangle at ({logicalOriginX}, {logicalOriginY}) with size {logicalWidth}x{logicalHeight} must fit inside source frame {sourceFrameWidth}x{sourceFrameHeight}; the declaration binding checks it.");
        }

        var image = PngImage.Read(path);
        var frameCount = SpriteSheetFrames.Count(path, image.Width, image.Height, sourceFrameWidth, sourceFrameHeight);

        const int explicitAlphaThreshold = 1;
        var colorMap = BuildPngColorMap(image, path, maxPaletteSlots, explicitAlphaThreshold);
        var layers = new List<SpriteLayerSource>
        {
            new(
                ReadPngFrames(
                    path,
                    image,
                    sourceFrameWidth,
                    sourceFrameHeight,
                    colorMap?.BaseColorIndexes,
                    explicitAlphaThreshold),
                colorMap?.BaseSuggestedPalette,
                PaletteSlotOffset: 0,
                Optional: false,
                IncludeAllHardwareCells: false),
        };
        if (colorMap?.OverlayColorIndexes.Count > 0)
        {
            layers.Add(
                new SpriteLayerSource(
                    ReadPngFrames(
                        path,
                        image,
                        sourceFrameWidth,
                        sourceFrameHeight,
                        colorMap.OverlayColorIndexes,
                        explicitAlphaThreshold),
                    colorMap.OverlaySuggestedPalette,
                    PaletteSlotOffset: 1,
                    Optional: true,
                    IncludeAllHardwareCells: false));
        }

        // Each frame's draw places its own pieces, so its cells may start at a row of its own.
        IReadOnlyList<int> startRows = keepsCells
            ? new int[frameCount]
            : SpriteFrameCuts.StartRows(
                CellGrid,
                sourceFrameWidth,
                sourceFrameHeight,
                [.. Enumerable.Range(0, frameCount).Select(frame => new SpriteFramePixels(
                    [.. layers.Select((layer, index) => (Func<int, int, int>)((x, y) => layer.Frames[frame][y][x] is not '0' and var tone ? (index * 4) + tone - '0' : 0))]))],
                sharesFlippedTiles: true);
        var frames = new List<NesCompiledSpriteFrame>(frameCount);
        var tileData = new List<byte>();
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var pieces = new List<NesMetaspritePiece>();
            for (var layerIndex = 0; layerIndex < layers.Count; layerIndex++)
            {
                var layer = layers[layerIndex];
                var frame = layer.Frames[frameIndex];
                var cells = CellGrid.OccupiedCells(
                    sourceFrameWidth,
                    sourceFrameHeight,
                    logicalOriginX,
                    logicalOriginY,
                    (x, y) => frame[y][x] != '0',
                    startRows[frameIndex]);
                foreach (var cell in cells)
                {
                    var tileOffset = tileData.Count / 16;
                    WriteTile(frame, cell.SourceX, cell.SourceY, tileData);
                    pieces.Add(new NesMetaspritePiece(
                        cell.XOffset,
                        cell.YOffset,
                        tileOffset,
                        layer.PaletteSlotOffset,
                        layer.Optional,
                        layerIndex));
                }
            }

            CellGrid.RequireFrameFits(path, frameIndex, pieces.Count);
            frames.Add(new NesCompiledSpriteFrame(pieces, startRows[frameIndex]));
        }

        var compactTileData = tileData.ToArray();

        var widestFrame = frames.OrderByDescending(frame => frame.Pieces.Count).First();
        return new NesCompiledSpriteAsset
        {
            Name = name,
            SourcePath = path,
            FirstTile = firstTile,
            Width = sourceFrameWidth,
            Height = sourceFrameHeight,
            LogicalWidth = logicalWidth,
            LogicalHeight = logicalHeight,
            FrameCount = frameCount,
            TilesPerFrame = 0,
            TileData = compactTileData,
            Pieces = widestFrame.Pieces,
            Frames = frames,
            HasFrameLocalComposition = true,
            SuggestedPalettes = layers.Select(layer => layer.SuggestedPalette).ToArray(),
            UsedPaletteToneMasks = layers.Select(layer => UsedToneMask(layer.Frames)).ToArray(),
        };
    }

    private static byte UsedToneMask(IEnumerable<IReadOnlyList<string>> frames)
    {
        var mask = 0;
        foreach (var row in frames.SelectMany(frame => frame))
        {
            foreach (var tone in row)
            {
                if (tone is >= '1' and <= '3') mask |= 1 << (tone - '0');
            }
        }
        return (byte)mask;
    }

    private static SpriteSource ReadPngFrames(string path, int? frameWidth, int? frameHeight, int maxPaletteSlots)
    {
        SpriteSheetFrames.RequireBothDimensionsOrNeither(path, frameWidth, frameHeight);
        var image = PngImage.Read(path);
        frameWidth ??= image.Width;
        frameHeight ??= image.Height;

        SpriteSheetFrames.RequirePositiveFrameSize(frameWidth.Value, frameHeight.Value);
        if (maxPaletteSlots is < 1 or > 2)
        {
            throw new InternalCompilerError($"PNG sprite asset '{Path.GetFileName(path)}' reached the NES compiler with {maxPaletteSlots} palette slots; the declaration check allows one or two.");
        }

        _ = SpriteSheetFrames.Count(path, image.Width, image.Height, frameWidth.Value, frameHeight.Value);
        const int legacyAlphaThreshold = 128;
        var colorMap = BuildPngColorMap(image, path, maxPaletteSlots, legacyAlphaThreshold);
        var layers = new List<SpriteLayerSource>
        {
            new(
                ReadPngFrames(path, image, frameWidth.Value, frameHeight.Value, colorMap?.BaseColorIndexes, legacyAlphaThreshold),
                colorMap?.BaseSuggestedPalette,
                PaletteSlotOffset: 0,
                Optional: false,
                IncludeAllHardwareCells: true),
        };

        if (colorMap?.OverlayColorIndexes.Count > 0)
        {
            layers.Add(
                new SpriteLayerSource(
                    ReadPngFrames(path, image, frameWidth.Value, frameHeight.Value, colorMap.OverlayColorIndexes, legacyAlphaThreshold),
                    colorMap.OverlaySuggestedPalette,
                    PaletteSlotOffset: 1,
                    Optional: true,
                    IncludeAllHardwareCells: false));
        }

        return new SpriteSource(layers);
    }

    private static List<List<string>> ReadPngFrames(
        string path,
        PngImage image,
        int frameWidth,
        int frameHeight,
        IReadOnlyDictionary<int, int>? colorIndexes,
        int alphaThreshold)
    {
        var frameCount = image.Width / frameWidth;
        var frames = new List<List<string>>();
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var frame = new List<string>();
            for (var y = 0; y < frameHeight; y++)
            {
                var row = new char[frameWidth];
                for (var x = 0; x < frameWidth; x++)
                {
                    row[x] = (char)('0' + SpriteTone(image, frameIndex * frameWidth + x, y, colorIndexes, alphaThreshold));
                }

                frame.Add(new string(row));
            }

            frames.Add(frame);
        }

        return SpriteFrameAsset.ValidateFrames(frames, path, FrameAssetContext);
    }

    // NES projection of the neutral palette plan (ADR 0005): a sprite asset spreads over its palette
    // by relative luminance, or splits into a base and an overlay palette of three colors each.
    // Hardware color selection and ramp preservation use the shared perceptual rule in PalettePlan.
    private static readonly PalettePlanProfile SpritePaletteProfile = PalettePlanProfile.From(
        NesTarget.Capabilities.Color,
        NesPalette.HardwarePalette) with
    {
        SpriteLayout = PaletteEntryLayout.RelativeRamp,
        SingleColorRampEntry = PaletteSingleColorRamp.Thresholds(192, 96),
    };

    private const string SpriteSetId = "sprite";

    private static PngColorMap? BuildPngColorMap(PngImage image, string path, int maxPaletteSlots, int alphaThreshold)
    {
        var colorCounts = new Dictionary<PaletteRgb, int>();
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                if (SpriteSheet.Pixel(image, x, y, alphaThreshold) is not { } color) continue;
                colorCounts[color] = colorCounts.TryGetValue(color, out var count) ? count + 1 : 1;
            }
        }

        if (colorCounts.Count == 0)
        {
            return null;
        }

        var plan = PalettePlan.Create(
            SpritePaletteProfile,
            [new PaletteColorSet(SpriteSetId, PaletteKind.Sprite, colorCounts, MaxPalettes: maxPaletteSlots)]);
        if (plan.Diagnostics.Any(diagnostic => diagnostic.Kind == PalettePlanDiagnosticKind.SetColorsQuantized))
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceLimitExceeded,
                $"NES sprite asset '{path}' has {colorCounts.Count} opaque PNG colors, exceeding six colors across two physical object palette slots. Reduce colors or supply a .nes.png variant.");
        }

        var assignment = plan.AssignmentFor(SpriteSetId);
        var overlay = assignment.Palettes.Count > 1;
        return new PngColorMap(
            ColorIndexes(assignment, assignment.Palettes[0]),
            SuggestedPalette(assignment.OwnPalettes[0]),
            overlay ? ColorIndexes(assignment, assignment.Palettes[1]) : new Dictionary<int, int>(),
            overlay ? SuggestedPalette(assignment.OwnPalettes[1]) : null);
    }

    private static Dictionary<int, int> ColorIndexes(PaletteSetAssignment assignment, int palette) =>
        assignment.Colors
            .Where(pair => pair.Value.Palette == palette)
            .ToDictionary(pair => pair.Key.Key, pair => pair.Value.Entry);

    // Each represented entry takes the hardware color chosen by PalettePlan; the others keep the default sprite palette.
    private static byte[] SuggestedPalette(PlannedPalette palette)
    {
        var suggestedPalette = new byte[] { 0x0F, 0x30, 0x10, 0x0F };
        var hardware = palette.HardwareColors!;
        for (var entry = 0; entry < suggestedPalette.Length; entry++)
        {
            if (hardware[entry] is { } color)
            {
                suggestedPalette[entry] = checked((byte)color.Id);
            }
        }

        return suggestedPalette;
    }

    private static int SpriteTone(
        PngImage image,
        int x,
        int y,
        IReadOnlyDictionary<int, int>? colorIndexes,
        int alphaThreshold)
    {
        return SpriteSheet.Pixel(image, x, y, alphaThreshold) is { } color &&
            colorIndexes is not null && colorIndexes.TryGetValue(color.Key, out var index) ? index : 0;
    }

    private static void ValidateLayerGeometry(
        IReadOnlyList<SpriteLayerSource> layers,
        int frameCount,
        int width,
        int height)
    {
        foreach (var layer in layers)
        {
            if (layer.Frames.Count != frameCount ||
                layer.Frames[0].Count != height ||
                layer.Frames[0][0].Length != width)
            {
                throw new InternalCompilerError("NES PNG sprite layers reached the geometry check with different frame geometry; layers are cut from one image and padded to one grid.");
            }
        }
    }

    private static IReadOnlyList<NesMetaspritePiece> BuildPieces(
        IReadOnlyList<SpriteLayerSource> layers,
        int width,
        int height)
    {
        var pieces = new List<NesMetaspritePiece>();
        for (var layerIndex = 0; layerIndex < layers.Count; layerIndex++)
        {
            var layer = layers[layerIndex];
            foreach (var cell in CellGrid.Cells(width, height))
            {
                if (!layer.IncludeAllHardwareCells && !CellGrid.AnyFrameHoldsPixel(layer.Frames, cell))
                {
                    continue;
                }

                pieces.Add(
                    new NesMetaspritePiece(
                        cell.X,
                        cell.Y,
                        pieces.Count,
                        layer.PaletteSlotOffset,
                        layer.Optional,
                        layerIndex));
            }
        }

        return pieces;
    }

    private static void WriteTile(IReadOnlyList<string> frame, int sourceX, int sourceY, byte[] tileData, int tile)
    {
        for (var row = 0; row < 8; row++)
        {
            var plane0 = 0;
            var plane1 = 0;
            for (var col = 0; col < 8; col++)
            {
                var color = frame[sourceY + row][sourceX + col] - '0';
                var bit = 7 - col;
                if ((color & 1) != 0) plane0 |= 1 << bit;
                if ((color & 2) != 0) plane1 |= 1 << bit;
            }

            var offset = tile * 16;
            tileData[offset + row] = (byte)plane0;
            tileData[offset + 8 + row] = (byte)plane1;
        }
    }

    private static void WriteTile(IReadOnlyList<string> frame, int sourceX, int sourceY, List<byte> tileData)
    {
        var plane0Rows = new byte[8];
        var plane1Rows = new byte[8];
        for (var row = 0; row < 8; row++)
        {
            var plane0 = 0;
            var plane1 = 0;
            for (var col = 0; col < 8; col++)
            {
                var y = sourceY + row;
                var x = sourceX + col;
                var color = y < frame.Count && x < frame[y].Length ? frame[y][x] - '0' : 0;
                var bit = 7 - col;
                if ((color & 1) != 0) plane0 |= 1 << bit;
                if ((color & 2) != 0) plane1 |= 1 << bit;
            }

            plane0Rows[row] = (byte)plane0;
            plane1Rows[row] = (byte)plane1;
        }

        tileData.AddRange(plane0Rows);
        tileData.AddRange(plane1Rows);
    }

    /// <summary>Applies horizontal and/or vertical hardware flip to a 16-byte 2bpp planar NES 8x8 tile.</summary>
    internal static byte[] FlipTile(ReadOnlySpan<byte> tile, SpriteTransform transform)
    {
        var result = new byte[16];
        var flipX = transform.HasFlag(SpriteTransform.FlipX);
        var flipY = transform.HasFlag(SpriteTransform.FlipY);
        for (var row = 0; row < 8; row++)
        {
            var srcRow = flipY ? 7 - row : row;
            var plane0 = tile[srcRow];
            var plane1 = tile[8 + srcRow];
            result[row] = flipX ? ReverseByte(plane0) : plane0;
            result[8 + row] = flipX ? ReverseByte(plane1) : plane1;
        }

        return result;
    }

    private static byte ReverseByte(byte value)
    {
        byte reversed = 0;
        for (var bit = 0; bit < 8; bit++)
        {
            reversed = (byte)((reversed << 1) | ((value >> bit) & 1));
        }

        return reversed;
    }

    private sealed record SpriteSource(IReadOnlyList<SpriteLayerSource> Layers);

    private sealed record SpriteLayerSource(
        List<List<string>> Frames,
        byte[]? SuggestedPalette,
        int PaletteSlotOffset,
        bool Optional,
        bool IncludeAllHardwareCells);

    private sealed record PngColorMap(
        IReadOnlyDictionary<int, int> BaseColorIndexes,
        byte[] BaseSuggestedPalette,
        IReadOnlyDictionary<int, int> OverlayColorIndexes,
        byte[]? OverlaySuggestedPalette);
}
