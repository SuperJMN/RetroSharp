namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

public sealed partial class Portable2DMegaDriveLowering
{
    /// <summary>
    /// What the Mega Drive shows of a map's layers: bands across plane A, where the scene is, and one group on plane B,
    /// behind it.
    /// </summary>
    private sealed class MegaDriveLayers : LayerConsole
    {
        public const int WholeStep = 65536;

        // 68000 cycles of the worst frame: the second scroll, a position on an axis, and reading and writing a cell.
        private const int ScrollCycles = 90, PlaceCycles = 2700, CellCycles = 195;

        // The same of each column of a strip of rows, and of cutting the strips, which takes longer into lines.
        private const int StripCycles = 400, RowsCycles = 750, LinesCycles = 2000;

        // A change of the HUD goes on in the next frame, but not a cell or two at a time.
        private const int LeastText = 8;

        public override LayerAnswer Show(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view)
        {
            LayerGroup[] all = [.. shown, group with { Show = how }];
            LayerGroup[] bands = [.. all.Where(other => other.Show == LayerShow.Band)];
            var hasBack = all.Length != bands.Length;
            var cells = Capabilities.ScreenTiles;
            BandWork? Work(IReadOnlyList<LayerGroup> some, bool back) =>
                some.Count == 0 ? null : BandWork.Of([some], view.Moves.HasFlag(ScrollAxes.Vertical), back ? 2 : 1);
            if (how == LayerShow.Band)
            {
                // A plane scrolls down as a whole.
                if (group.Y.Step != WholeStep)
                    return LayerAnswer.Refuses("the Mega Drive moves a band of scanlines only across, and down with the scene");
                if (Math.Abs(group.X.Step) > 2 * WholeStep)
                    return LayerAnswer.Refuses("it moves more than twice as fast as the scene, and the Mega Drive draws two columns of a band a frame");
            }
            else
            {
                if (view.HasPages)
                    return LayerAnswer.Refuses("Scene.Cover's page would show the Mega Drive's plane B through its blank cells");
                if (shown.FirstOrDefault(other => other.Show == LayerShow.Plane) is { } taken)
                    return LayerAnswer.Refuses($"the Mega Drive's plane B already shows layer '{taken.Layers[0].Name}'");
                // The camera can enter a column and a row of plane A in a frame, and plane B takes as many.
                if (!group.Resident && (Math.Abs(group.X.Step) > WholeStep || Math.Abs(group.Y.Step) > WholeStep))
                    return LayerAnswer.Refuses("it moves faster than the scene and does not fit the Mega Drive's plane B, which takes one column and one row a frame");
            }

            var work = Work(bands, hasBack);
            if (BlankClocks(work, hasBack) > Vdp.SpareClocks)
                return LayerAnswer.Refuses("the Mega Drive's vertical blank has no room left for another layer at a speed of its own");
            return LayerAnswer.Takes(how == LayerShow.Plane ? Plane() : Band());

            LayerCost Plane()
            {
                var ram = new RamBlockFields("back");
                _ = new BackRam(ram, activates: true);
                int lines = work == null ? 0 : work.ScrollClocks - Work(bands, false)!.ScrollClocks;
                return new(ram.Bytes + 2 * ScrollBytes + (work?.ListBytes - Work(bands, false)?.ListBytes ?? 0),
                    ScrollCycles + lines + Axis(group.X, cells.Height + 1) + Axis(group.Y, cells.Width + 1));
            }

            int Axis(LayerMotion motion, int edge) => motion.Step == 0 ? 0 : PlaceCycles + (group.Resident ? 0 : CellCycles * edge);

            // The first band brings the scroll table, and a band faster than the scene a second column.
            LayerCost Band()
            {
                var before = Work(bands[..^1], hasBack);
                int ram = Ram(work!, bands.Length) - (before == null ? 0 : Ram(before, bands.Length - 1));
                int second = Strip.ColumnsOf(group) - 1;
                int cycles = (group.X.Step == 0 ? 0 : PlaceCycles) + StripCycles * (work!.Strips - (before?.Strips ?? 0))
                    + work.ScrollClocks - (before?.ScrollClocks ?? (work.LinesAnEntry == 1 ? -LinesCycles : -RowsCycles))
                    + second * (StripCycles + CellCycles * Math.Min(group.Rows, cells.Height + 1));
                return new(ram, cycles);
            }

            static int Ram(BandWork work, int bands)
            {
                var ram = new RamBlockFields("bands");
                _ = new BandRam(ram, bands, work.ListBytes, activates: true);
                return ram.Bytes + RunBytes(work.Runs - EdgeRuns, work.Cells - EdgeCells);
            }
        }

        // The layers' share of the fullest blank: the animation and the edits at their most, and some of the HUD.
        private static int BlankClocks(BandWork? work, bool hasBack) =>
            MegaDriveAnimations.Clocks + Vdp.CellClocks(LeastText) + PlaneScrollClocks(hasBack ? 2 : 1) + (work?.ScrollClocks ?? 0)
            + Vdp.RunClocks((work?.Runs ?? EdgeRuns) + MegaDriveRoom.ChangeCapacity, (work?.Cells ?? EdgeCells) + MegaDriveRoom.ChangeCapacity)
            + (hasBack ? Vdp.RunClocks(EdgeRuns, EdgeCells) : 0);
    }

    private static int PlaneScrollClocks(int planes) => 150 + 50 * planes;
}
