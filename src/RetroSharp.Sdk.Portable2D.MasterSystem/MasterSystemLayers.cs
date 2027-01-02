namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// What the Master System and the Game Gear show of a map's layers: bands across the one background, each with its own
/// value of register 8 from a line on (<see cref="Portable2DMasterSystemCamera"/>).
/// </summary>
internal sealed class MasterSystemLayers : LayerConsole
{
    internal const int WholeStep = 65536;

    // The Z80 cycles of a frame, and those a step of the camera takes of it in a scene without bands, when it moves 8 pixels
    // on each of its axes.
    private const int FrameCycles = 262 * 228, StepAcrossCycles = 16_300, StepBothCycles = 23_100;

    public override LayerAnswer Show(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view)
    {
        if (how != LayerShow.Band)
        {
            return LayerAnswer.Refuses("this console has one background, with no plane behind it");
        }

        if (group.Y.Step != WholeStep)
        {
            return LayerAnswer.Refuses("this console scrolls the whole screen down at once, so a band of scanlines moves only across");
        }

        if (Math.Abs(group.X.Step) > 2 * WholeStep)
        {
            return LayerAnswer.Refuses("it moves more than twice as fast as the scene, and this console draws two columns of a band a frame");
        }

        if (!view.Moves.HasFlag(ScrollAxes.Horizontal))
        {
            return LayerAnswer.Refuses("the camera never moves across, so no band would move apart from the scene");
        }

        if (view.Repeats.HasFlag(ScrollAxes.Vertical))
        {
            return LayerAnswer.Refuses("the scene repeats vertically, and a band has its rows once");
        }

        if (view.HasBoxes)
        {
            return LayerAnswer.Refuses("the text of Scene.Cover's box lies in the scene's background here, where the bands under it would move it");
        }

        var before = new BandWork([.. shown]);
        var after = new BandWork([.. shown, group]);
        return after.Cycles > FrameCycles - (view.Moves.HasFlag(ScrollAxes.Vertical) ? StepBothCycles : StepAcrossCycles)
            ? LayerAnswer.Refuses("this console's frame has no time left to move another band")
            : LayerAnswer.Takes(new(after.RamBytes - before.RamBytes, after.Cycles - before.Cycles));
    }
}

/// <summary>The most that the bands of a scene take: the lines where register 8 changes, and the cells of a frame.</summary>
internal sealed record BandWork(IReadOnlyList<LayerGroup> Bands)
{
    /// <summary>The name table's rows.</summary>
    internal const int Rows = 28;

    /// <summary>The columns of a band that a frame can bring into view: the scene takes one at most.</summary>
    internal static int Columns(LayerGroup band) => Math.Abs(band.X.Step) > MasterSystemLayers.WholeStep ? 2 : 1;

    /// <summary>
    /// Who moves each of the scene's first <paramref name="height"/> rows: 0 the scene, or a band by its place in the
    /// list, from 1.
    /// </summary>
    internal byte[] Movers(int height)
    {
        var movers = new byte[height];
        foreach (var (band, index) in Bands.Select((band, index) => (band, index)))
        {
            for (var row = Math.Max(0, band.SceneRows.First); row < Math.Min(height, band.SceneRows.End); row++)
            {
                movers[row] = (byte)(index + 1);
            }
        }

        return movers;
    }

    internal int Splits
    {
        get
        {
            // The rows past the last band are the scene's, and a band may lie whole above the scene.
            var movers = Movers(Math.Max(0, Bands.Select(band => band.SceneRows.End).DefaultIfEmpty().Max()) + 1);
            return movers.Zip(movers.Skip(1)).Count(rows => rows.First != rows.Second);
        }
    }

    /// <summary>A column of every row, and a second of the rows that a band faster than the scene can have on screen.</summary>
    internal int Cells => Bands.Count == 0 ? 0 : Rows + Math.Min(Rows, Bands.Where(band => Columns(band) > 1)
        .Sum(band => band.SceneRows.First <= 0 ? Rows : band.SceneRows.End - band.SceneRows.First));

    // The cells of every mover's column, listed and written one by one, and the walk down the screen's rows; placing a band;
    // register 8 at a line; a band's column read from the scene; and each cell of a second one.
    private const int WalkCycles = 11_300, PlaceCycles = 1_100, SplitCycles = 500, ColumnCycles = 3_000, CellCycles = 300;

    /// <summary>The Z80 cycles the bands take of the worst frame, where every one of them comes into all the columns it can.</summary>
    internal int Cycles => Bands.Count == 0 ? 0 : WalkCycles + (SplitCycles * Splits) + Bands.Sum(band => PlaceCycles + (
        band.X.Step == 0 ? 0
        : Columns(band) == 1 ? ColumnCycles
        : (2 * ColumnCycles) + (CellCycles * Math.Min(Rows, band.SceneRows.End - band.SceneRows.First))));

    /// <summary>The blocks the first band brings, or a further band makes larger, and the two schedules of the target.</summary>
    internal int RamBytes
    {
        get
        {
            if (Bands.Count == 0)
            {
                return 0;
            }

            var fields = new RamBlockFields(Portable2DMasterSystemRam.BandsBlock.Name);
            _ = new Portable2DMasterSystemRam.BandsBlock(fields, Bands.Count, Cells);
            var column = new RamBlockFields(Portable2DMasterSystemRam.StagedColumnBlock.Name);
            _ = new Portable2DMasterSystemRam.StagedColumnBlock(column, Rows, movers: true);
            return fields.Bytes + column.Bytes + RetroSharp.MasterSystem.Lowering.MasterSystemLoweringMemory.ScrollSplitBytes(Splits);
        }
    }
}
