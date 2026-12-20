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

    public required SpriteAssetMetadata Metadata { get; init; }

    public required int TilesPerFrame { get; init; }

    public required byte[] TileData { get; init; }

    public required IReadOnlyList<GameBoyMetaspritePiece> Pieces { get; init; }

    public required IReadOnlyList<GameBoyCompiledSpriteFrame> Frames { get; init; }

    public required bool HasFrameLocalComposition { get; init; }

    // What its pixels lose in each shade, which chooses the shades of the object palette it is drawn in (#4118).
    public required GameBoyObjectTones Tones { get; init; }

    // Non-null when promoted to DoubleBufferedSlot paging (#4586): BufferFirstTile is FirstTile, Buffer 1 starts at FirstTile + PagedSlotTiles.
    public int? PagedSlotTiles { get; init; }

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

    public GameBoyCompiledSpriteAsset WithFirstTile(int firstTile, int? pagedSlotTiles = null)
    {
        return new GameBoyCompiledSpriteAsset
        {
            Name = Name,
            SourcePath = SourcePath,
            FirstTile = firstTile,
            Width = Width,
            Height = Height,
            LogicalWidth = LogicalWidth,
            LogicalHeight = LogicalHeight,
            FrameCount = FrameCount,
            Metadata = Metadata,
            TilesPerFrame = TilesPerFrame,
            TileData = TileData,
            Pieces = Pieces,
            Frames = Frames,
            HasFrameLocalComposition = HasFrameLocalComposition,
            Tones = Tones,
            PagedSlotTiles = pagedSlotTiles,
        };
    }
}

public readonly record struct GameBoyMetaspritePiece(int XOffset, int YOffset, int TileOffset);

internal sealed record GameBoyCompiledSpriteFrame(
    IReadOnlyList<GameBoyMetaspritePiece> Pieces,
    GameBoySpriteVisualExtent? VisualExtent);

internal readonly record struct GameBoySpriteVisualExtent(int Left, int Top, int Right, int Bottom);

internal static class GameBoySpriteAssetCompiler
{
    private static readonly SpriteFrameAssetContext FrameAssetContext = new(
        AssetDescription: "Sprite asset",
        ColorIndexDescription: "Game Boy color indexes");

    // 8x16 hardware sprites, 40 of them.
    private static readonly SpriteCellGrid CellGrid = new(
        "Game Boy",
        CellHeight: 16,
        Portable2DGameBoySpritePatterns.SpriteTarget.HardwareSprites);

    public static GameBoyCompiledSpriteAsset CompileFromFile(
        string name,
        string path,
        int firstTile,
        int? frameWidth = null,
        int? frameHeight = null,
        int? maxPaletteSlots = null,
        int? logicalWidth = null,
        int? logicalHeight = null,
        int? logicalOriginX = null,
        int? logicalOriginY = null)
    {
        if (!File.Exists(path))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"Game Boy sprite asset file '{path}' does not exist.");
        }

        if (maxPaletteSlots is < 1 or > 2)
        {
            throw new InternalCompilerError($"PNG sprite asset '{Path.GetFileName(path)}' reached the Game Boy compiler with {maxPaletteSlots} palette slots; the declaration check allows one or two.");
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
                    $"Game Boy sprite asset '{name}' explicit layout reached the compiler without source dimensions, logical dimensions, and logical origin together; the declaration binding requires them.");
            }

            if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            {
                throw ResourceFiles.Error(
                    path,
                    DiagnosticCodes.ResourceFileInvalid,
                    $"Game Boy sprite asset '{name}' explicit layout form requires a PNG source.");
            }

            return CompileFrameLocalPng(
                name,
                path,
                firstTile,
                frameWidth.Value,
                frameHeight.Value,
                logicalWidth.Value,
                logicalHeight.Value,
                logicalOriginX.Value,
                logicalOriginY.Value);
        }

        if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"Game Boy sprite asset '{path}' must be a .png file.");
        }

        var (frames, tones) = ReadPngFrames(path, frameWidth, frameHeight);

        var frameCount = frames.Count;
        var legacyLogicalWidth = frames[0][0].Length;
        var legacyLogicalHeight = frames[0].Count;

        frames = CellGrid.PadFrames(frames, path);
        var width = frames[0][0].Length;
        var height = frames[0].Count;
        var pieces = BuildPieces(width, height);
        var tilesPerFrame = pieces.Count * 2;
        var tileCount = frames.Count * tilesPerFrame;

        if ((firstTile & 1) != 0)
        {
            throw new InternalCompilerError($"Game Boy 8x16 sprite asset '{name}' was placed at odd tile index {firstTile}.");
        }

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
            Name = name,
            SourcePath = path,
            FirstTile = firstTile,
            Width = width,
            Height = height,
            LogicalWidth = legacyLogicalWidth,
            LogicalHeight = legacyLogicalHeight,
            FrameCount = frameCount,
            Metadata = SpriteAssetMetadata.Default(
                name,
                new Size2D(legacyLogicalWidth, legacyLogicalHeight),
                frameCount,
                paletteSlots: 1),
            TilesPerFrame = tilesPerFrame,
            TileData = tileData,
            Pieces = pieces,
            Frames = Enumerable.Range(0, frameCount)
                .Select(frameIndex => new GameBoyCompiledSpriteFrame(
                    pieces.Select(piece => piece with { TileOffset = frameIndex * tilesPerFrame + piece.TileOffset }).ToArray(),
                    VisualExtent: null))
                .ToArray(),
            HasFrameLocalComposition = false,
            Tones = tones,
        };
    }

    private static GameBoyCompiledSpriteAsset CompileFrameLocalPng(
        string name,
        string path,
        int firstTile,
        int sourceFrameWidth,
        int sourceFrameHeight,
        int logicalWidth,
        int logicalHeight,
        int logicalOriginX,
        int logicalOriginY)
    {
        var sheet = GameBoyPngSpriteSheet.ReadFrameLocal(path, sourceFrameWidth, sourceFrameHeight);
        var pngFrames = sheet.Frames;
        var compiledFrames = new List<GameBoyCompiledSpriteFrame>(pngFrames.Count);
        var tiles = new List<byte>();
        foreach (var (pngFrame, frameIndex) in pngFrames.Select((frame, index) => (frame, index)))
        {
            var pieces = new List<GameBoyMetaspritePiece>();
            var cells = CellGrid.OccupiedCells(sourceFrameWidth, sourceFrameHeight, logicalOriginX, logicalOriginY, pngFrame.IsOpaque);
            foreach (var cell in cells)
            {
                var tileOffset = tiles.Count / 16;
                WriteTile(pngFrame.Rows, cell.SourceX, cell.SourceY, tiles);
                WriteTile(pngFrame.Rows, cell.SourceX, cell.SourceY + 8, tiles);
                pieces.Add(new GameBoyMetaspritePiece(cell.XOffset, cell.YOffset, tileOffset));
            }

            CellGrid.RequireFrameFits(path, frameIndex, pieces.Count);

            compiledFrames.Add(new GameBoyCompiledSpriteFrame(
                pieces,
                FrameVisualExtent(pngFrame, logicalOriginX, logicalOriginY)));
        }

        if ((firstTile & 1) != 0)
        {
            throw new InternalCompilerError($"Game Boy 8x16 sprite asset '{name}' was placed at odd tile index {firstTile}.");
        }

        var tileData = tiles.ToArray();

        var widestFrame = compiledFrames
            .OrderByDescending(frame => frame.Pieces.Count)
            .First();
        return new GameBoyCompiledSpriteAsset
        {
            Name = name,
            SourcePath = path,
            FirstTile = firstTile,
            Width = sourceFrameWidth,
            Height = sourceFrameHeight,
            LogicalWidth = logicalWidth,
            LogicalHeight = logicalHeight,
            FrameCount = compiledFrames.Count,
            Metadata = SpriteAssetMetadata.Default(
                name,
                new Size2D(logicalWidth, logicalHeight),
                compiledFrames.Count,
                paletteSlots: 1),
            TilesPerFrame = 0,
            TileData = tileData,
            Pieces = widestFrame.Pieces,
            Frames = compiledFrames,
            HasFrameLocalComposition = true,
            Tones = sheet.Tones,
        };
    }

    private static GameBoySpriteVisualExtent? FrameVisualExtent(
        GameBoyPngSpriteFrame frame,
        int logicalOriginX,
        int logicalOriginY)
    {
        var left = frame.Width;
        var top = frame.Height;
        var right = 0;
        var bottom = 0;
        for (var y = 0; y < frame.Height; y++)
        {
            for (var x = 0; x < frame.Width; x++)
            {
                if (!frame.IsOpaque(x, y))
                {
                    continue;
                }

                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x + 1);
                bottom = Math.Max(bottom, y + 1);
            }
        }

        return right == 0 || bottom == 0
            ? null
            : new GameBoySpriteVisualExtent(
                left - logicalOriginX,
                top - logicalOriginY,
                right - logicalOriginX,
                bottom - logicalOriginY);
    }

    private static (List<List<string>> Frames, GameBoyObjectTones Tones) ReadPngFrames(string path, int? frameWidth, int? frameHeight)
    {
        SpriteSheetFrames.RequireBothDimensionsOrNeither(path, frameWidth, frameHeight);
        var dimensions = GameBoyPngSpriteSheet.Dimensions(path);
        frameWidth ??= dimensions.Width;
        frameHeight ??= dimensions.Height;

        var sheet = GameBoyPngSpriteSheet.ReadSheet(path, frameWidth.Value, frameHeight.Value);
        return (
            SpriteFrameAsset.ValidateFrames(sheet.Frames.Select(frame => frame.Rows).ToList(), path, FrameAssetContext),
            sheet.Tones);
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
