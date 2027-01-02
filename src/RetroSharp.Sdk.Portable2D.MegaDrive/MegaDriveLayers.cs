namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

public sealed partial class Portable2DMegaDriveLowering
{
    /// <summary>What the Mega Drive shows of a map's layers: one group of them on plane B, behind the scene on plane A.</summary>
    private sealed class MegaDriveLayers : LayerConsole
    {
        private const int WholeStep = 65536;

        // 68000 cycles of the worst frame: the second scroll, a position on an axis, and reading and writing a cell.
        private const int ScrollCycles = 90, PlaceCycles = 2700, CellCycles = 195;

        public override LayerAnswer Show(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view)
        {
            if (how != LayerShow.Plane)
                return LayerAnswer.Refuses("the Mega Drive shows no band of scanlines at a speed of its own yet");
            if (view.HasPages)
                return LayerAnswer.Refuses("Scene.Cover's page would show the Mega Drive's plane B through its blank cells");
            if (shown.FirstOrDefault(other => other.Show == LayerShow.Plane) is { } taken)
                return LayerAnswer.Refuses($"the Mega Drive's plane B already shows layer '{taken.Layers[0].Name}'");
            // The camera can enter a column and a row of plane A in a frame, and plane B takes as many.
            if (!group.Resident && (Math.Abs(group.X.Step) > WholeStep || Math.Abs(group.Y.Step) > WholeStep))
                return LayerAnswer.Refuses("it moves faster than the scene and does not fit the Mega Drive's plane B, which takes one column and one row a frame");
            var ram = new RamBlockFields("back");
            _ = new BackRam(ram, activates: true);
            var cells = Capabilities.ScreenTiles;
            return LayerAnswer.Takes(new(ram.Bytes + 2 * ScrollBytes,
                ScrollCycles + Axis(group.X, cells.Height + 1) + Axis(group.Y, cells.Width + 1)));

            int Axis(LayerMotion motion, int edge) => motion.Step == 0 ? 0 : PlaceCycles + (group.Resident ? 0 : CellCycles * edge);
        }
    }
}
