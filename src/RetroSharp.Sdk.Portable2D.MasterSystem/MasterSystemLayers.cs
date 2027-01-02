namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Sdk.Portable2D.Z80Family;

/// <summary>
/// What the Master System and the Game Gear show of a map's layers: bands across the one background, each with its own
/// value of register 8 from a line on (<see cref="Portable2DMasterSystemCamera"/>).
/// </summary>
internal sealed class MasterSystemLayers : BandConsole
{
    // The Z80 cycles of a frame, and those a step of the camera takes of it in a scene without bands, when it moves 8 pixels
    // on each of its axes.
    private const int FrameCycles = 262 * 228, StepAcrossCycles = 16_300, StepBothCycles = 23_100;

    protected override LayerAnswer Take(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view)
    {
        var before = new BandWork([.. shown]);
        var after = new BandWork([.. shown, group]);
        return after.Cycles > FrameCycles - (view.Moves.HasFlag(ScrollAxes.Vertical) ? StepBothCycles : StepAcrossCycles)
            ? LayerAnswer.Refuses(NoTime)
            : LayerAnswer.Takes(new(after.RamBytes - before.RamBytes, after.Cycles - before.Cycles));
    }
}

/// <summary>What the bands of a scene take of the Z80's frame and of RAM.</summary>
internal sealed record BandWork(IReadOnlyList<LayerGroup> Bands) : Portable2DZ80FamilyBandWork(
    Bands, new(Walk: 11_300, Place: 1_100, Split: 500, Column: 3_000, Cell: 300), NameTableRows)
{
    private const int NameTableRows = 28;

    /// <summary>The blocks the first band brings, or a further band makes larger, and the two schedules of the target.</summary>
    internal int RamBytes
    {
        get
        {
            if (Splits == 0)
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
