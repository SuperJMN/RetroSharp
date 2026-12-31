namespace RetroSharp.Sdk.Portable2D;

/// <summary>What keeps a sprite's frames from being cut where they store the fewest tiles.</summary>
public enum SpriteFrameCutting
{
    /// <summary>Nothing: each frame may start at a row of its own (<see cref="SpriteFrameCuts"/>).</summary>
    Free,

    /// <summary>Its tiles are stored frame by frame, so cutting one lower saves none: every frame starts at its first row.</summary>
    FromFirstRow,

    /// <summary>The program numbers its tiles as background (ADR 0012): every frame has every cell, empty ones included.</summary>
    EveryCell,
}

/// <summary>The hardware sprites of one frame, its cells layer by layer, and the row the frame is cut from.</summary>
public sealed record SpriteFrameCells(int StartRow, IReadOnlyList<(int Layer, SpriteFrameCell Cell)> Cells)
{
    /// <summary>
    /// The hardware sprites that draw each frame of <paramref name="sheet"/>, chosen from its art: the cells that hold a
    /// pixel of the frame. <paramref name="frames"/> are its pixels in the target's colors, and then those of any mirrored
    /// copies the target stores, in the same order.
    /// </summary>
    /// <param name="sharesFlippedTiles">Whether the target draws a tile from one that matches it flipped.</param>
    public static IReadOnlyList<SpriteFrameCells> Of(
        SpriteCellGrid grid,
        SpriteSheet sheet,
        IReadOnlyList<SpriteFramePixels> frames,
        SpriteFrameCutting cutting,
        bool sharesFlippedTiles = false)
    {
        var startRows = cutting == SpriteFrameCutting.Free
            ? SpriteFrameCuts.StartRows(grid, sheet.FrameWidth, sheet.FrameHeight, frames, sharesFlippedTiles)
            : new int[frames.Count];
        return [.. frames.Select((frame, index) =>
        {
            var cells = frame.Layers.SelectMany((pixel, layer) => grid
                .OccupiedCells(
                    sheet.FrameWidth, sheet.FrameHeight, sheet.Box.OriginX, sheet.Box.OriginY,
                    (x, y) => pixel(x, y) != 0 || (cutting == SpriteFrameCutting.EveryCell && layer == 0),
                    startRows[index])
                .Select(cell => (layer, cell))).ToArray();
            grid.RequireFrameFits(sheet.SourcePath, index % sheet.Frames.Count, cells.Length);
            return new SpriteFrameCells(startRows[index], cells);
        })];
    }
}
