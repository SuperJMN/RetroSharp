using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

using RetroSharp.GameBoy;

namespace RetroSharp.Sdk.Portable2D.GameBoy;

internal sealed class GameBoyCompiledSpriteAsset
{
    public required string Name { get; init; }

    // The resource file the asset was compiled from, to place a limit its tiles cross after placement.
    public required string SourcePath { get; init; }

    public required int FirstTile { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    public required int LogicalWidth { get; init; }

    public required int LogicalHeight { get; init; }

    public required int FrameCount { get; init; }

    public required int TilesPerFrame { get; init; }

    public required byte[] TileData { get; init; }

    public required IReadOnlyList<GameBoyMetaspritePiece> Pieces { get; init; }

    public required IReadOnlyList<GameBoyCompiledSpriteFrame> Frames { get; init; }

    public required bool HasFrameLocalComposition { get; init; }

    // What the pixels of each layer lose in each shade, which chooses the shades of the object palette the layer shows in
    // (#4118). A second one holds the gray the first leaves out (#371).
    public required IReadOnlyList<GameBoyObjectTones> LayerTones { get; init; }

    // Non-null when promoted to DoubleBufferedSlot paging (#4586): BufferFirstTile is FirstTile, Buffer 1 starts at FirstTile + PagedSlotTiles.
    public int? PagedSlotTiles { get; init; }

    // The same sheet with every frame cut from its first row, for one that lists the pieces of each frame only because some
    // frame is cut from a lower one (#348).
    public Func<GameBoyCompiledSpriteAsset>? CutFromFirstRow { get; init; }

    // Where each tile of TileData lies in the pattern table, once SpriteTilePlan placed the asset: in buffer 0 for a paged one.
    private IReadOnlyList<PlacedSpriteTile> PlacedTiles { get; init; } = [];

    /// <summary>The pattern-table tile a piece shows, in buffer 0 for a paged asset.</summary>
    public int PlacedTile(GameBoyMetaspritePiece piece) => PlacedTiles[piece.TileOffset].TileIndex;

    public int MaxPieceCount => HasFrameLocalComposition
        ? Frames.Max(frame => frame.Pieces.Count)
        : Pieces.Count;

    public int TileCount => TileData.Length / 16;

    /// <summary>
    /// Raw tile slice <c>[FirstTile .. FirstTile + TileCount)</c> belonging to each selectable frame in
    /// <see cref="TileData"/>, for <see cref="SpriteTilePlan"/> paging (#4586).
    /// </summary>
    public IReadOnlyList<SpriteTileFrameSlice> FrameTileSlices()
    {
        var slices = new SpriteTileFrameSlice[FrameCount];
        if (!HasFrameLocalComposition)
        {
            for (var f = 0; f < FrameCount; f++)
            {
                slices[f] = new SpriteTileFrameSlice(f * TilesPerFrame, TilesPerFrame);
            }

            return slices;
        }

        for (var f = 0; f < FrameCount; f++)
        {
            var pieces = Frames[f].Pieces;
            if (pieces.Count == 0)
            {
                slices[f] = new SpriteTileFrameSlice(0, 0);
                continue;
            }

            var first = pieces[0].TileOffset;
            for (var p = 0; p < pieces.Count; p++)
            {
                if (pieces[p].TileOffset != first + p * 2)
                {
                    throw new InternalCompilerError(
                        $"Game Boy frame-local sprite asset '{Name}' frame {f} tiles are not contiguous.");
                }
            }

            slices[f] = new SpriteTileFrameSlice(first, pieces.Count * 2);
        }

        return slices;
    }

    public GameBoyCompiledSpriteAsset WithTilePlan(PlannedSpriteTileAsset placed, int? pagedSlotTiles)
    {
        return new GameBoyCompiledSpriteAsset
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
            Frames = Frames,
            HasFrameLocalComposition = HasFrameLocalComposition,
            LayerTones = LayerTones,
            CutFromFirstRow = CutFromFirstRow,
            PagedSlotTiles = pagedSlotTiles,
            PlacedTiles = placed.Tiles,
        };
    }
}

/// <param name="Layer">The place in <see cref="GameBoyCompiledSpriteAsset.LayerTones"/> of the layer whose pixels it holds.</param>
public readonly record struct GameBoyMetaspritePiece(int XOffset, int YOffset, int TileOffset, int Layer = 0);

internal sealed record GameBoyCompiledSpriteFrame(IReadOnlyList<GameBoyMetaspritePiece> Pieces);

/// <summary>The frames of a sheet's pixels that one object palette shows, as rows of its entries, and what they lose in each shade.</summary>
internal sealed record GameBoySpriteLayer(List<List<string>> Frames, GameBoyObjectTones Tones);

internal static class GameBoySpriteAssetCompiler
{
    // 8x16 hardware sprites, 40 of them.
    private static readonly SpriteCellGrid CellGrid = new(
        "Game Boy",
        CellHeight: 16,
        Portable2DGameBoySpritePatterns.SpriteTarget.HardwareSprites);

    /// <summary>The asset of a sheet, its tiles still to be placed (<see cref="GameBoyCompiledSpriteAsset.WithTilePlan"/>).</summary>
    /// <param name="keepsCells">
    /// Whether every frame is cut from its first row: the program numbers the sheet's tiles as background (ADR 0012), or
    /// the sheet is paged.
    /// </param>
    /// <param name="separateGray">The gray a sheet drawn in the four grays shows in a second layer of pieces (<see cref="Shades"/>).</param>
    public static GameBoyCompiledSpriteAsset Compile(SpriteSheet sheet, bool keepsCells = false, int? separateGray = null)
    {
        var layers = Shades(sheet, separateGray);
        if (sheet.HasExplicitLayout)
        {
            var rows = StartRows(layers, sheet.FrameWidth, sheet.FrameHeight, keepsCells);
            return FrameLocalAsset(sheet, sheet.FrameWidth, sheet.FrameHeight, layers, rows);
        }

        layers = [.. layers.Select(layer => layer with { Frames = CellGrid.PadFrames(layer.Frames, sheet.SourcePath) })];
        var frames = layers[0].Frames;
        var width = frames[0][0].Length;
        var height = frames[0].Count;
        var startRows = StartRows(layers, width, height, keepsCells);
        if (layers.Count > 1 || startRows.Any(row => row != 0))
        {
            return FrameLocalAsset(sheet, width, height, layers, startRows,
                startRows.Any(row => row != 0) ? () => Compile(sheet, keepsCells: true, separateGray) : null);
        }

        var pieces = BuildPieces(width, height);
        var tilesPerFrame = pieces.Count * 2;
        var tileCount = frames.Count * tilesPerFrame;

        var tileData = new byte[tileCount * 16];
        for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
        {
            var frame = frames[frameIndex];
            for (var pieceIndex = 0; pieceIndex < pieces.Count; pieceIndex++)
            {
                var piece = pieces[pieceIndex];
                var tile = frameIndex * tilesPerFrame + pieceIndex * 2;
                WriteTile(frame, piece.XOffset, piece.YOffset, tileData, tile);
                WriteTile(frame, piece.XOffset, piece.YOffset + 8, tileData, tile + 1);
            }
        }

        return new GameBoyCompiledSpriteAsset
        {
            Name = sheet.Name,
            SourcePath = sheet.SourcePath,
            FirstTile = 0,
            Width = width,
            Height = height,
            LogicalWidth = sheet.Box.Width,
            LogicalHeight = sheet.Box.Height,
            FrameCount = frames.Count,
            TilesPerFrame = tilesPerFrame,
            TileData = tileData,
            Pieces = pieces,
            Frames = Enumerable.Range(0, frames.Count)
                .Select(frameIndex => new GameBoyCompiledSpriteFrame(
                    pieces.Select(piece => piece with { TileOffset = frameIndex * tilesPerFrame + piece.TileOffset }).ToArray()))
                .ToArray(),
            HasFrameLocalComposition = false,
            LayerTones = [layers[0].Tones],
        };
    }

    /// <summary>
    /// The sheet's frames in the entries its colors take, planned over the whole sheet so a color keeps its entry in every
    /// frame, and what its pixels lose in each shade an object palette may show them in. An object palette shows three
    /// shades, so a sheet drawn in the four grays (<see cref="UsesFourGrays"/>) may take two layers: <paramref name="separateGray"/>,
    /// shade 1 or 2, alone in the second, whose pieces show in the other object palette over the holes it leaves in the
    /// first (#371).
    /// </summary>
    internal static IReadOnlyList<GameBoySpriteLayer> Shades(SpriteSheet sheet, int? separateGray = null)
    {
        if (separateGray is { } separate)
        {
            return
            [
                Layer(sheet, new Dictionary<PaletteRgb, int> { [Gray(0)] = 1, [Gray(3 - separate)] = 2, [Gray(3)] = 3 }),
                Layer(sheet, new Dictionary<PaletteRgb, int> { [Gray(separate)] = 2 }),
            ];
        }

        var colors = PalettePlan.Create(GameBoyPalettePlan.Profile, [new PaletteColorSet(sheet.Symbol, PaletteKind.Sprite, sheet.ColorCounts)])
            .AssignmentFor(sheet.Symbol)
            .Colors;
        return [Layer(sheet, colors.ToDictionary(color => color.Key, color => color.Value.Entry))];
    }

    /// <summary>Whether the sheet's opaque pixels are exactly the Game Boy's four grays, all of them.</summary>
    internal static bool UsesFourGrays(SpriteSheet sheet) =>
        sheet.ColorCounts.Count == 4 && Enumerable.Range(0, 4).All(shade => sheet.ColorCounts.ContainsKey(Gray(shade)));

    private static PaletteRgb Gray(int shade) => TargetColorPalette.Grayscale4.Colors.Single(gray => gray.Id == shade).Color;

    // The sheet's pixels of these colors in their entries, the others transparent.
    private static GameBoySpriteLayer Layer(SpriteSheet sheet, IReadOnlyDictionary<PaletteRgb, int> entries)
    {
        var tones = new GameBoyObjectTones();
        foreach (var (color, entry) in entries)
        {
            tones.Add(entry, color, sheet.ColorCounts[color]);
        }

        return new GameBoySpriteLayer(sheet.Indexed(color => entries.GetValueOrDefault(color)), tones);
    }

    // The row each frame is cut from, by the shades its pixels show.
    private static IReadOnlyList<int> StartRows(IReadOnlyList<GameBoySpriteLayer> layers, int width, int height, bool keepsCells)
    {
        var frameCount = layers[0].Frames.Count;
        return keepsCells
            ? new int[frameCount]
            : SpriteFrameCuts.StartRows(
                CellGrid,
                width,
                height,
                [.. Enumerable.Range(0, frameCount).Select(frame => new SpriteFramePixels(
                    [.. layers.Select(layer => (Func<int, int, int>)((x, y) => layer.Frames[frame][y][x] - '0'))]))]);
    }

    // An asset each of whose frames lists the pieces that hold its pixels.
    private static GameBoyCompiledSpriteAsset FrameLocalAsset(
        SpriteSheet sheet,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<GameBoySpriteLayer> layers,
        IReadOnlyList<int> startRows,
        Func<GameBoyCompiledSpriteAsset>? cutFromFirstRow = null)
    {
        var frameCount = layers[0].Frames.Count;
        var compiledFrames = new List<GameBoyCompiledSpriteFrame>(frameCount);
        var tiles = new List<byte>();
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var pieces = new List<GameBoyMetaspritePiece>();
            for (var layer = 0; layer < layers.Count; layer++)
            {
                var frame = layers[layer].Frames[frameIndex];
                foreach (var cell in CellGrid.OccupiedCells(frameWidth, frameHeight, sheet.Box.OriginX, sheet.Box.OriginY, (x, y) => frame[y][x] != '0', startRows[frameIndex]))
                {
                    var tileOffset = tiles.Count / 16;
                    WriteTile(frame, cell.SourceX, cell.SourceY, tiles);
                    WriteTile(frame, cell.SourceX, cell.SourceY + 8, tiles);
                    pieces.Add(new GameBoyMetaspritePiece(cell.XOffset, cell.YOffset, tileOffset, layer));
                }
            }

            CellGrid.RequireFrameFits(sheet.SourcePath, frameIndex, pieces.Count);
            compiledFrames.Add(new GameBoyCompiledSpriteFrame(pieces));
        }

        var widestFrame = compiledFrames
            .OrderByDescending(frame => frame.Pieces.Count)
            .First();
        return new GameBoyCompiledSpriteAsset
        {
            Name = sheet.Name,
            SourcePath = sheet.SourcePath,
            FirstTile = 0,
            Width = frameWidth,
            Height = frameHeight,
            LogicalWidth = sheet.Box.Width,
            LogicalHeight = sheet.Box.Height,
            FrameCount = compiledFrames.Count,
            TilesPerFrame = 0,
            TileData = tiles.ToArray(),
            Pieces = widestFrame.Pieces,
            Frames = compiledFrames,
            HasFrameLocalComposition = true,
            LayerTones = [.. layers.Select(layer => layer.Tones)],
            CutFromFirstRow = cutFromFirstRow,
        };
    }

    private static IReadOnlyList<GameBoyMetaspritePiece> BuildPieces(int width, int height)
    {
        // Each 8x16 piece takes two tiles.
        return CellGrid.Cells(width, height)
            .Select((cell, index) => new GameBoyMetaspritePiece(cell.X, cell.Y, index * 2))
            .ToArray();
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

            var offset = tile * 16 + row * 2;
            tileData[offset] = (byte)plane0;
            tileData[offset + 1] = (byte)plane1;
        }
    }

    private static void WriteTile(IReadOnlyList<string> frame, int sourceX, int sourceY, List<byte> tileData)
    {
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

            tileData.Add((byte)plane0);
            tileData.Add((byte)plane1);
        }
    }
}
