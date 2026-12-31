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

    public required int LogicalWidth { get; init; }

    public required int LogicalHeight { get; init; }

    /// <summary>The frames one byte tells apart, and so those a table read by one has.</summary>
    public const int ByteFrames = byte.MaxValue + 1;

    public int FrameCount => Frames.Count;

    /// <summary>How many tiles a frame takes when all of them show the same pieces.</summary>
    public int TilesPerFrame => Pieces.Count;

    public required byte[] TileData { get; init; }

    /// <summary>The pieces of the frame with most: those of every frame, their tiles counted from its first, unless each lists its own.</summary>
    public required IReadOnlyList<NesMetaspritePiece> Pieces { get; init; }

    public required IReadOnlyList<NesCompiledSpriteFrame> Frames { get; init; }

    /// <summary>
    /// Whether each frame lists pieces of its own, instead of all showing <see cref="Pieces"/>. Separate lists
    /// save hardware sprites in the frame with most, as they do when frames start at
    /// different rows (<see cref="SpriteFrameCuts"/>), whose cells are never the same. A sprite of more frames than
    /// a byte tells apart always has them, as the shared list is read by tables of a frame's byte.
    /// </summary>
    public required bool ListsEachFrame { get; init; }

    /// <summary>The row <see cref="Pieces"/> are cut from, the same for every frame that shows some of them when all share the list.</summary>
    public int StartRow => Frames.MaxBy(frame => frame.OwnPieces.Count)!.StartRow;

    /// <summary>Whether a draw of <paramref name="frame"/> writes that frame's own pieces: always when each lists its own, and for a constant frame with blank ones.</summary>
    public bool DrawsOwnPieces(SdkWordExpression frame) =>
        ListsEachFrame || (frame is SdkWordExpression.Constant { Value: var index } && Frames[index].Pieces.Any(piece => piece.Blank));

    public required IReadOnlyList<byte[]?> SuggestedPalettes { get; init; }

    public required IReadOnlyList<byte> UsedPaletteToneMasks { get; init; }

    /// <summary>
    /// Whether this non-frame-local asset's placed tiles remain strictly contiguous (<c>FirstTile + frame * TilesPerFrame + piece</c>)
    /// with no per-piece hardware flips, allowing the arithmetic draw path with zero lookup tables.
    /// </summary>
    public bool UsesContiguousArithmeticTiles { get; init; } = true;

    public byte[]? SuggestedPalette => SuggestedPalettes.Count > 0 ? SuggestedPalettes[0] : null;

    public int TileCount => TileData.Length / 16;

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
            && !ListsEachFrame
            && IsContiguousUnflipped(remappedFrames, placed.FirstTile, TilesPerFrame);
        return new NesCompiledSpriteAsset
        {
            Name = Name,
            SourcePath = SourcePath,
            FirstTile = placed.FirstTile,
            LogicalWidth = LogicalWidth,
            LogicalHeight = LogicalHeight,
            TileData = TileData,
            Pieces = Pieces,
            Frames = remappedFrames,
            ListsEachFrame = ListsEachFrame,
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
/// palette slot it adds to the draw's, whether it may be left out, its layer, the flip its tile is drawn with, and whether
/// it is there only because another frame of the sheet shows a pixel in it.
/// </summary>
internal readonly record struct NesMetaspritePiece(
    int XOffset,
    int YOffset,
    int TileOffset,
    int PaletteSlotOffset = 0,
    bool Optional = false,
    int LayerIndex = 0,
    SpriteTransform TileFlip = SpriteTransform.None,
    bool Blank = false);

/// <summary>The pieces of one frame of a compiled sprite, cut from its row <paramref name="StartRow"/> (<see cref="SpriteFrameCuts"/>).</summary>
internal sealed record NesCompiledSpriteFrame(IReadOnlyList<NesMetaspritePiece> Pieces, int StartRow = 0)
{
    /// <summary>The pieces that show something.</summary>
    public IReadOnlyList<NesMetaspritePiece> OwnPieces => [.. Pieces.Where(piece => !piece.Blank)];
}

internal static class NesSpriteAssetCompiler
{
    // 8x8 hardware sprites, 64 of them.
    private static readonly SpriteCellGrid CellGrid = new("NES", CellHeight: 8, NesTarget.Capabilities.SpriteCount);

    /// <summary>The asset of a sheet, its tiles still to be placed (<see cref="NesCompiledSpriteAsset.WithTilePlan"/>).</summary>
    public static NesCompiledSpriteAsset Compile(SpriteSheet sheet, int maxPaletteSlots = 2, SpriteFrameCutting cutting = SpriteFrameCutting.Free)
    {
        if (maxPaletteSlots is < 1 or > 2)
        {
            throw new InternalCompilerError($"Sprite asset '{sheet.Name}' reached the NES compiler with {maxPaletteSlots} palette slots; the declaration check allows one or two.");
        }

        var layers = Layers(sheet, maxPaletteSlots);
        var layout = SpriteFrameCells.Of(
            CellGrid,
            sheet,
            [.. Enumerable.Range(0, sheet.Frames.Count).Select(frame => new SpriteFramePixels(
                [.. layers.Select(layer => (Func<int, int, int>)((x, y) => layer.Frames[frame][y][x] - '0'))]))],
            cutting,
            sharesFlippedTiles: true);
        var shared = layout.SelectMany(frame => frame.Cells).Distinct().OrderBy(cell => (cell.Layer, cell.Cell.SourceY, cell.Cell.SourceX)).ToArray();
        var listsEachFrame = layout.Max(frame => frame.Cells.Count) < shared.Length || layout.Count > NesCompiledSpriteAsset.ByteFrames;
        var frames = new List<NesCompiledSpriteFrame>(layout.Count);
        var tileData = new List<byte>();
        foreach (var (laidOut, frameIndex) in layout.Select((frame, index) => (frame, index)))
        {
            var pieces = new List<NesMetaspritePiece>();
            foreach (var (layerIndex, cell) in listsEachFrame ? laidOut.Cells : shared)
            {
                var layer = layers[layerIndex];
                pieces.Add(new NesMetaspritePiece(
                    cell.XOffset,
                    cell.YOffset,
                    tileData.Count / 16,
                    layer.PaletteSlotOffset,
                    layer.Optional,
                    layerIndex,
                    Blank: !laidOut.Cells.Contains((layerIndex, cell))));
                WriteTile(layer.Frames[frameIndex], cell.SourceX, cell.SourceY, tileData);
            }

            frames.Add(new NesCompiledSpriteFrame(pieces, laidOut.StartRow));
        }

        return new NesCompiledSpriteAsset
        {
            Name = sheet.Name,
            SourcePath = sheet.SourcePath,
            FirstTile = 0,
            LogicalWidth = sheet.Box.Width,
            LogicalHeight = sheet.Box.Height,
            TileData = tileData.ToArray(),
            Pieces = frames.MaxBy(frame => frame.Pieces.Count)!.Pieces,
            Frames = frames,
            ListsEachFrame = listsEachFrame,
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
                $"NES sprite asset '{sheet.SourcePath}' has {sheet.ColorCounts.Count} opaque colors, exceeding six colors across two physical object palette slots. Reduce colors or supply a .nes.png variant.");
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
