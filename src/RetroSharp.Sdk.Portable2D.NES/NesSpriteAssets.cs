using RetroSharp.Core;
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
    // 8x8 hardware sprites, 64 of them.
    private static readonly SpriteCellGrid CellGrid = new("NES", CellHeight: 8, NesTarget.Capabilities.SpriteCount);

    /// <summary>The asset of a sheet, its tiles still to be placed (<see cref="NesCompiledSpriteAsset.WithTilePlan"/>).</summary>
    /// <param name="keepsCells">
    /// Whether the program numbers the sheet's tiles as background (ADR 0012), so every frame is cut from its first row.
    /// </param>
    public static NesCompiledSpriteAsset Compile(SpriteSheet sheet, int maxPaletteSlots = 2, bool keepsCells = false)
    {
        if (maxPaletteSlots is < 1 or > 2)
        {
            throw new InternalCompilerError($"Sprite asset '{sheet.Name}' reached the NES compiler with {maxPaletteSlots} palette slots; the declaration check allows one or two.");
        }

        var layers = Layers(sheet, maxPaletteSlots);
        return sheet.HasExplicitLayout
            ? FrameLocalAsset(sheet, layers, keepsCells)
            : RectangularAsset(sheet, layers.Select(layer => layer with { Frames = CellGrid.PadFrames(layer.Frames, sheet.SourcePath) }).ToList());
    }

    // An asset whose frames all show the same cells: every one for the base layer, those some frame uses for the overlay.
    private static NesCompiledSpriteAsset RectangularAsset(SpriteSheet sheet, IReadOnlyList<SpriteLayerSource> layers)
    {
        var frames = layers[0].Frames;
        var frameCount = frames.Count;
        var width = frames[0][0].Length;
        var height = frames[0].Count;

        var pieces = BuildPieces(layers, width, height);
        var tilesPerFrame = pieces.Count;
        var tileCount = frameCount * tilesPerFrame;

        var tileData = new byte[tileCount * 16];
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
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
            Name = sheet.Name,
            SourcePath = sheet.SourcePath,
            FirstTile = 0,
            Width = width,
            Height = height,
            LogicalWidth = sheet.Box.Width,
            LogicalHeight = sheet.Box.Height,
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

    // An asset each of whose frames lists the pieces that hold its pixels.
    private static NesCompiledSpriteAsset FrameLocalAsset(SpriteSheet sheet, IReadOnlyList<SpriteLayerSource> layers, bool keepsCells)
    {
        var frameCount = sheet.Frames.Count;

        // Each frame's draw places its own pieces, so its cells may start at a row of its own.
        IReadOnlyList<int> startRows = keepsCells
            ? new int[frameCount]
            : SpriteFrameCuts.StartRows(
                CellGrid,
                sheet.FrameWidth,
                sheet.FrameHeight,
                [.. Enumerable.Range(0, frameCount).Select(frame => new SpriteFramePixels(
                    [.. layers.Select(layer => (Func<int, int, int>)((x, y) => layer.Frames[frame][y][x] - '0'))]))],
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
                    sheet.FrameWidth,
                    sheet.FrameHeight,
                    sheet.Box.OriginX,
                    sheet.Box.OriginY,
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

            CellGrid.RequireFrameFits(sheet.SourcePath, frameIndex, pieces.Count);
            frames.Add(new NesCompiledSpriteFrame(pieces, startRows[frameIndex]));
        }

        var widestFrame = frames.OrderByDescending(frame => frame.Pieces.Count).First();
        return new NesCompiledSpriteAsset
        {
            Name = sheet.Name,
            SourcePath = sheet.SourcePath,
            FirstTile = 0,
            Width = sheet.FrameWidth,
            Height = sheet.FrameHeight,
            LogicalWidth = sheet.Box.Width,
            LogicalHeight = sheet.Box.Height,
            FrameCount = frameCount,
            TilesPerFrame = 0,
            TileData = tileData.ToArray(),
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

    // The sheet's frames in the entries its colors take: a base layer and, for the colors past its palette, an overlay
    // of optional pieces in a second one.
    private static IReadOnlyList<SpriteLayerSource> Layers(SpriteSheet sheet, int maxPaletteSlots)
    {
        if (sheet.ColorCounts.Count == 0)
        {
            return [new(sheet.Indexed(_ => 0), SuggestedPalette: null, PaletteSlotOffset: 0, Optional: false)];
        }

        var plan = PalettePlan.Create(
            SpritePaletteProfile,
            [new PaletteColorSet(sheet.Symbol, PaletteKind.Sprite, sheet.ColorCounts, MaxPalettes: maxPaletteSlots)]);
        if (plan.Diagnostics.Any(diagnostic => diagnostic.Kind == PalettePlanDiagnosticKind.SetColorsQuantized))
        {
            throw ResourceFiles.Error(
                sheet.SourcePath,
                DiagnosticCodes.ResourceLimitExceeded,
                $"NES sprite asset '{sheet.SourcePath}' has {sheet.ColorCounts.Count} opaque PNG colors, exceeding six colors across two physical object palette slots. Reduce colors or supply a .nes.png variant.");
        }

        var assignment = plan.AssignmentFor(sheet.Symbol);
        return [.. assignment.Palettes.Take(2).Select((palette, layer) => new SpriteLayerSource(
            sheet.Indexed(color => assignment.Colors[color] is var shown && shown.Palette == palette ? shown.Entry : 0),
            SuggestedPalette(assignment.OwnPalettes[layer]),
            PaletteSlotOffset: layer,
            Optional: layer > 0))];
    }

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
                if (layer.Optional && !CellGrid.AnyFrameHoldsPixel(layer.Frames, cell))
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

    // The frames of one palette of the sheet: the base, or the overlay whose pieces may be left out.
    private sealed record SpriteLayerSource(
        List<List<string>> Frames,
        byte[]? SuggestedPalette,
        int PaletteSlotOffset,
        bool Optional);
}
