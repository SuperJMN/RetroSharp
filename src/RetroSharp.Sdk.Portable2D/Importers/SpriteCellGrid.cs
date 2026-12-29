using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>A hardware cell of a sprite frame: its top-left pixel in the frame.</summary>
public readonly record struct SpriteCell(int X, int Y);

/// <summary>
/// A cell of a frame that holds a pixel: where it sits in the source frame, and its
/// offset from the sprite's logical origin, which a draw adds to its position.
/// </summary>
public readonly record struct SpriteFrameCell(int SourceX, int SourceY, int XOffset, int YOffset);

/// <summary>
/// How a target cuts sprite frames into hardware sprites: cells 8 pixels wide and
/// <see cref="CellHeight"/> tall (8, or 16 for the Game Boy's 8x16 sprites), at most
/// <see cref="HardwareSpriteLimit"/> of them in a frame. Every target cuts its frames with this one
/// grid; only how a cell's pixels become tile bytes stays with the target.
/// <see cref="TargetName"/> names the target in diagnostics.
/// </summary>
public sealed record SpriteCellGrid(string TargetName, int CellHeight, int HardwareSpriteLimit)
{
    public const int CellWidth = 8;

    /// <summary>
    /// The cells that cover a frame of this size from <paramref name="startRow"/> down (<see cref="SpriteFrameCuts"/>), row
    /// by row, the last ones cut by its edges.
    /// </summary>
    public IReadOnlyList<SpriteCell> Cells(int frameWidth, int frameHeight, int startRow = 0)
    {
        var cells = new List<SpriteCell>();
        for (var y = startRow; y < frameHeight; y += CellHeight)
        {
            for (var x = 0; x < frameWidth; x += CellWidth)
            {
                cells.Add(new SpriteCell(x, y));
            }
        }

        return cells;
    }

    /// <summary>
    /// Frames of color indexes ('0' transparent) padded with transparent pixels to whole cells, so
    /// every cell of the grid holds a whole tile. A frame that needs more cells than the target has
    /// hardware sprites is an error in the image file at <paramref name="path"/>.
    /// </summary>
    public List<List<string>> PadFrames(List<List<string>> frames, string path)
    {
        var width = frames[0][0].Length;
        var height = frames[0].Count;
        var paddedWidth = RoundUp(width, CellWidth);
        var paddedHeight = RoundUp(height, CellHeight);
        var pieceCount = paddedWidth / CellWidth * (paddedHeight / CellHeight);
        if (pieceCount > HardwareSpriteLimit)
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceLimitExceeded,
                $"{TargetName} sprite asset needs {pieceCount} hardware sprites, but the hardware limit is {HardwareSpriteLimit}.");
        }

        if (paddedWidth == width && paddedHeight == height)
        {
            return frames;
        }

        return frames
            .Select(frame =>
            {
                var padded = frame
                    .Select(row => row.PadRight(paddedWidth, '0'))
                    .ToList();

                while (padded.Count < paddedHeight)
                {
                    padded.Add(new string('0', paddedWidth));
                }

                return padded;
            })
            .ToList();
    }

    /// <summary>Whether any of these frames of color indexes has a non-transparent pixel in the cell.</summary>
    public bool AnyFrameHoldsPixel(IEnumerable<IReadOnlyList<string>> frames, SpriteCell cell) =>
        frames.Any(frame => HoldsPixel(
            cell,
            frame[0].Length,
            frame.Count,
            (x, y) => frame[y][x] != '0'));

    /// <summary>
    /// The cells of one frame cut from <paramref name="startRow"/> that hold a pixel, row by row, with their offsets from
    /// the logical origin at <paramref name="originX"/>, <paramref name="originY"/> in the frame. The draw plan checks
    /// those offsets as it checks every sprite's (<see cref="SpriteDrawPlan.PieceOffsetsAreSigned"/>).
    /// </summary>
    public IReadOnlyList<SpriteFrameCell> OccupiedCells(
        int frameWidth,
        int frameHeight,
        int originX,
        int originY,
        Func<int, int, bool> holdsPixel,
        int startRow = 0)
    {
        var cells = new List<SpriteFrameCell>();
        foreach (var cell in Cells(frameWidth, frameHeight, startRow))
        {
            if (!HoldsPixel(cell, frameWidth, frameHeight, holdsPixel))
            {
                continue;
            }

            cells.Add(new SpriteFrameCell(cell.X, cell.Y, cell.X - originX, cell.Y - originY));
        }

        return cells;
    }

    /// <summary>Rejects an explicit-layout frame whose pieces need more hardware sprites than the target has.</summary>
    public void RequireFrameFits(string path, int frameIndex, int pieces)
    {
        if (pieces > HardwareSpriteLimit)
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceLimitExceeded,
                $"{TargetName} sprite asset '{Path.GetFileName(path)}' frame {frameIndex} needs {pieces} hardware sprites, but the hardware limit is {HardwareSpriteLimit}.");
        }
    }

    private static int RoundUp(int value, int unit) => (value + unit - 1) / unit * unit;

    private bool HoldsPixel(SpriteCell cell, int frameWidth, int frameHeight, Func<int, int, bool> holdsPixel)
    {
        for (var y = cell.Y; y < Math.Min(cell.Y + CellHeight, frameHeight); y++)
        {
            for (var x = cell.X; x < Math.Min(cell.X + CellWidth, frameWidth); x++)
            {
                if (holdsPixel(x, y))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
