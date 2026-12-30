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

    public required int LogicalWidth { get; init; }

    public required int LogicalHeight { get; init; }

    public int FrameCount => Frames.Count;

    public required byte[] TileData { get; init; }

    public required IReadOnlyList<GameBoyCompiledSpriteFrame> Frames { get; init; }

    // Whether every frame shows its pieces at the same places, so that a paged asset lists them once.
    public bool SharesPlaces => Frames.All(frame => frame.Pieces.Select(Place).SequenceEqual(Frames[0].Pieces.Select(Place)));

    // What its pixels lose in each shade, which chooses the shades of the object palette it is drawn in (#4118).
    public required GameBoyObjectTones Tones { get; init; }

    // Non-null when promoted to DoubleBufferedSlot paging (#4586): BufferFirstTile is FirstTile, Buffer 1 starts at FirstTile + PagedSlotTiles.
    public int? PagedSlotTiles { get; init; }

    // The same sheet with every frame cut from its first row, for one with a frame cut from a lower one (#348).
    public Func<GameBoyCompiledSpriteAsset>? CutFromFirstRow { get; init; }

    // Where each tile of TileData lies in the pattern table, once SpriteTilePlan placed the asset: in buffer 0 for a paged one.
    private IReadOnlyList<PlacedSpriteTile> PlacedTiles { get; init; } = [];

    /// <summary>The pattern-table tile a piece shows, in buffer 0 for a paged asset.</summary>
    public int PlacedTile(GameBoyMetaspritePiece piece) => PlacedTiles[piece.TileOffset].TileIndex;

    private static (int X, int Y) Place(GameBoyMetaspritePiece piece) => (piece.XOffset, piece.YOffset);

    public int TileCount => TileData.Length / 16;

    /// <summary>
    /// Raw tile slice <c>[FirstTile .. FirstTile + TileCount)</c> belonging to each selectable frame in
    /// <see cref="TileData"/>, for <see cref="SpriteTilePlan"/> paging (#4586).
    /// </summary>
    public IReadOnlyList<SpriteTileFrameSlice> FrameTileSlices()
    {
        var slices = new SpriteTileFrameSlice[FrameCount];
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
            LogicalWidth = LogicalWidth,
            LogicalHeight = LogicalHeight,
            TileData = TileData,
            Frames = Frames,
            Tones = Tones,
            CutFromFirstRow = CutFromFirstRow,
            PagedSlotTiles = pagedSlotTiles,
            PlacedTiles = placed.Tiles,
        };
    }
}

public readonly record struct GameBoyMetaspritePiece(int XOffset, int YOffset, int TileOffset);

internal sealed record GameBoyCompiledSpriteFrame(IReadOnlyList<GameBoyMetaspritePiece> Pieces);

internal static class GameBoySpriteAssetCompiler
{
    // 8x16 hardware sprites, 40 of them.
    private static readonly SpriteCellGrid CellGrid = new(
        "Game Boy",
        CellHeight: 16,
        Portable2DGameBoySpritePatterns.SpriteTarget.HardwareSprites);

    /// <summary>The asset of a sheet, its tiles still to be placed (<see cref="GameBoyCompiledSpriteAsset.WithTilePlan"/>).</summary>
    public static GameBoyCompiledSpriteAsset Compile(SpriteSheet sheet, SpriteFrameCutting cutting = SpriteFrameCutting.Free)
    {
        var (frames, tones) = Shades(sheet);
        var layout = SpriteFrameCells.Of(
            CellGrid,
            sheet,
            [.. frames.Select(frame => new SpriteFramePixels([(x, y) => frame[y][x] - '0']))],
            cutting);
        var compiledFrames = new List<GameBoyCompiledSpriteFrame>(frames.Count);
        var tiles = new List<byte>();
        foreach (var (frame, laidOut) in frames.Zip(layout))
        {
            var pieces = new List<GameBoyMetaspritePiece>();
            foreach (var (_, cell) in laidOut.Cells)
            {
                pieces.Add(new GameBoyMetaspritePiece(cell.XOffset, cell.YOffset, tiles.Count / 16));
                WriteTile(frame, cell.SourceX, cell.SourceY, tiles);
                WriteTile(frame, cell.SourceX, cell.SourceY + 8, tiles);
            }

            compiledFrames.Add(new GameBoyCompiledSpriteFrame(pieces));
        }

        return new GameBoyCompiledSpriteAsset
        {
            Name = sheet.Name,
            SourcePath = sheet.SourcePath,
            FirstTile = 0,
            LogicalWidth = sheet.Box.Width,
            LogicalHeight = sheet.Box.Height,
            TileData = tiles.ToArray(),
            Frames = compiledFrames,
            Tones = tones,
            CutFromFirstRow = layout.Any(frame => frame.StartRow != 0) ? () => Compile(sheet, SpriteFrameCutting.FromFirstRow) : null,
        };
    }

    // The sheet's frames in the entries its colors take, planned over the whole sheet so a color keeps its entry in every
    // frame, and what its pixels lose in each shade an object palette may show them in.
    internal static (List<List<string>> Frames, GameBoyObjectTones Tones) Shades(SpriteSheet sheet)
    {
        var colors = PalettePlan.Create(GameBoyPalettePlan.Profile, [new PaletteColorSet(sheet.Symbol, PaletteKind.Sprite, sheet.ColorCounts)])
            .AssignmentFor(sheet.Symbol)
            .Colors;
        var tones = new GameBoyObjectTones();
        foreach (var (color, pixels) in sheet.ColorCounts)
        {
            tones.Add(colors[color].Entry, color, pixels);
        }

        return (sheet.Indexed(color => colors[color].Entry), tones);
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
