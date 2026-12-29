namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The pixels of one sprite frame, one reader per layer drawn with pieces of its own (the NES's palette overlay and
/// the Game Boy's fourth gray are second ones): the color its tiles hold at a column and a row, 0 where transparent.
/// </summary>
public sealed record SpriteFramePixels(IReadOnlyList<Func<int, int, int>> Layers);

/// <summary>
/// Where each frame of a sprite is cut into hardware cells (#348): the row its grid starts at, from 0 to the frame's
/// first opaque row and less than a cell, so that a drawing that lies lower in one frame than in another is cut into the
/// same tiles in both. Every target that cuts its frames with <see cref="SpriteCellGrid"/> takes the rows from here.
/// </summary>
/// <remarks>
/// The grid never moves sideways: a piece that starts left of the screen is hidden whole on the NES and the Master
/// System, so another column would change what a sprite shows there.
/// </remarks>
public static class SpriteFrameCuts
{
    // A flipped draw places a piece up to a cell and the rows its cut starts lower above the logical origin, however short
    // the logical box, and that offset takes a signed byte: 1 - 16 - (112 - 1) fits it for the tallest cell, 16 rows. A sprite
    // with one such offset reads all of them as signed, across as well as down, so the width takes the limit too.
    private const int LargestMovedFrame = 112;

    private sealed record Cut(int StartRow, int Pieces, int BusiestLine, string[] Tiles);

    /// <summary>
    /// The start row of each frame: all 0 unless other rows store fewer tiles. No frame takes more hardware sprites, nor
    /// more on its busiest line, than cut from row 0.
    /// </summary>
    /// <param name="grid">The target's cells.</param>
    /// <param name="frameWidth">The width of every frame.</param>
    /// <param name="frameHeight">The height of every frame.</param>
    /// <param name="frames">The frames' pixels, a mirrored copy the target stores counting as one more frame.</param>
    /// <param name="sharesFlippedTiles">Whether the target draws a tile from one that matches it flipped.</param>
    public static IReadOnlyList<int> StartRows(
        SpriteCellGrid grid,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<SpriteFramePixels> frames,
        bool sharesFlippedTiles = false)
    {
        var fromTop = new int[frames.Count];
        if (Math.Max(frameWidth, frameHeight) > LargestMovedFrame)
        {
            return fromTop;
        }

        var cuts = frames.Select(frame => Cuts(grid, frameWidth, frameHeight, frame, sharesFlippedTiles)).ToArray();
        var today = cuts.Select(options => options[0]).ToArray();
        // From two cuts, as each step moves one frame: the frames as they lie, and each with a cell that starts at its first
        // opaque row, where the frames of a drawing that only moves already match.
        var aligned = cuts.Zip(frames, (options, frame) =>
        {
            var firstRow = Enumerable.Range(0, frameHeight).FirstOrDefault(row => Opaque(frame, frameWidth, row));
            return options.FirstOrDefault(cut => cut.StartRow == firstRow % grid.CellHeight) ?? options[0];
        }).ToArray();
        var best = new[] { today, aligned }
            .Select(start => Improve(cuts, start))
            .MinBy(Cost)!;
        return Cost(best).Tiles < Cost(today).Tiles
            ? best.Select(cut => cut.StartRow).ToArray()
            : fromTop;
    }

    private static (int Tiles, int Pieces) Cost(IReadOnlyList<Cut> chosen) => (
        chosen.SelectMany(cut => cut.Tiles).Distinct(StringComparer.Ordinal).Count(),
        chosen.Sum(cut => cut.Pieces));

    // Moves one frame at a time to the cut that adds the fewest tiles to the other frames', then the fewest pieces, until
    // none improves.
    private static Cut[] Improve(IReadOnlyList<IReadOnlyList<Cut>> cuts, IReadOnlyList<Cut> start)
    {
        var chosen = start.ToArray();
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        void Count(Cut cut, int by)
        {
            foreach (var tile in cut.Tiles)
            {
                uses[tile] = uses.GetValueOrDefault(tile) + by;
            }
        }

        (int Tiles, int Pieces) Added(Cut cut) => (cut.Tiles.Count(tile => uses.GetValueOrDefault(tile) == 0), cut.Pieces);

        foreach (var cut in chosen)
        {
            Count(cut, 1);
        }

        for (var improved = true; improved;)
        {
            improved = false;
            for (var frame = 0; frame < chosen.Length; frame++)
            {
                Count(chosen[frame], -1);
                var better = cuts[frame].MinBy(Added)!;
                if (Added(better).CompareTo(Added(chosen[frame])) < 0)
                {
                    chosen[frame] = better;
                    improved = true;
                }

                Count(chosen[frame], 1);
            }
        }

        return chosen;
    }

    // The cuts a frame may take, from row 0 down: each leaves no pixel above its first row and takes no more pieces, in the
    // frame or on a line, than the first.
    private static IReadOnlyList<Cut> Cuts(SpriteCellGrid grid, int width, int height, SpriteFramePixels frame, bool sharesFlippedTiles)
    {
        var top = CutAt(grid, width, height, frame, 0, sharesFlippedTiles);
        var cuts = new List<Cut> { top };
        for (var row = 1; row < Math.Min(grid.CellHeight, height) && !Opaque(frame, width, row - 1); row++)
        {
            var cut = CutAt(grid, width, height, frame, row, sharesFlippedTiles);
            if (cut.Pieces <= top.Pieces && cut.BusiestLine <= top.BusiestLine)
            {
                cuts.Add(cut);
            }
        }

        return cuts;
    }

    private static bool Opaque(SpriteFramePixels frame, int width, int row) =>
        frame.Layers.Any(color => Enumerable.Range(0, width).Any(x => color(x, row) != 0));

    private static Cut CutAt(SpriteCellGrid grid, int width, int height, SpriteFramePixels frame, int startRow, bool sharesFlippedTiles)
    {
        var tiles = new List<string>();
        var perRow = new Dictionary<int, int>();
        foreach (var color in frame.Layers)
        {
            foreach (var cell in grid.OccupiedCells(width, height, 0, 0, (x, y) => color(x, y) != 0, startRow))
            {
                tiles.Add(Tile(grid, width, height, color, cell, sharesFlippedTiles));
                perRow[cell.SourceY] = perRow.GetValueOrDefault(cell.SourceY) + 1;
            }
        }

        return new Cut(startRow, tiles.Count, perRow.Values.DefaultIfEmpty().Max(), [.. tiles.Distinct(StringComparer.Ordinal)]);
    }

    // The cell's colors, one character each, the same for every tile the target can draw it from.
    private static string Tile(SpriteCellGrid grid, int width, int height, Func<int, int, int> color, SpriteFrameCell cell, bool sharesFlippedTiles)
    {
        string Read(bool flipX, bool flipY) => string.Create(SpriteCellGrid.CellWidth * grid.CellHeight, 0, (tile, _) =>
        {
            for (var i = 0; i < tile.Length; i++)
            {
                var column = i % SpriteCellGrid.CellWidth;
                var row = i / SpriteCellGrid.CellWidth;
                var x = cell.SourceX + (flipX ? SpriteCellGrid.CellWidth - 1 - column : column);
                var y = cell.SourceY + (flipY ? grid.CellHeight - 1 - row : row);
                tile[i] = x < width && y < height ? checked((char)color(x, y)) : '\0';
            }
        });

        return sharesFlippedTiles
            ? new[] { Read(false, false), Read(true, false), Read(false, true), Read(true, true) }.Min(StringComparer.Ordinal)!
            : Read(false, false);
    }
}
