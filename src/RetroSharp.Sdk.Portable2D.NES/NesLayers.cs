namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// What the NES shows of a map's layers: bands across the one background, each from its first line on by an interrupt of
/// the MMC3 (<see cref="NesScrollSchedule"/>), in scenes the name tables hold whole.
/// </summary>
internal sealed class NesLayers : LayerConsole
{
    internal const int WholeStep = 65536;

    // The CPU cycles of a frame, and those the step of a camera over scenes the name tables hold whole takes of it.
    private const int FrameCycles = 29_780, StepCycles = 1_800;

    // The schedule's own and the list's, one event in it besides its interrupt, and placing a moving band.
    private const int ScheduleCycles = 330, EntryCycles = 60, PlaceCycles = 1_430;

    public override LayerAnswer Show(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view)
    {
        if (how != LayerShow.Band)
        {
            return LayerAnswer.Refuses("this console has one background, with no plane behind it");
        }

        if (group.Y.Step != WholeStep)
        {
            return LayerAnswer.Refuses("a band of scanlines of this console moves only across");
        }

        if (!view.Moves.HasFlag(ScrollAxes.Horizontal))
        {
            return LayerAnswer.Refuses("the camera never moves across, so no band would move apart from the scene");
        }

        if (view.Moves.HasFlag(ScrollAxes.Vertical))
        {
            return LayerAnswer.Refuses("the camera moves vertically, and the bands of this console keep their scanlines");
        }

        if (view.Repeats.HasFlag(ScrollAxes.Vertical))
        {
            return LayerAnswer.Refuses("the scene repeats vertically, and a band has its rows once");
        }

        if (view.HasBoxes)
        {
            return LayerAnswer.Refuses("the text of Scene.Cover's box lies in the scene's background here, where the bands under it would move it");
        }

        if (view.WidestScene > view.Buffer.Width)
        {
            return LayerAnswer.Refuses($"the name tables hold {view.Buffer.Width} columns, and a scene of the program has {view.WidestScene}, whose bands would each need columns of their own");
        }

        // The name tables go round: from any other position the screen shows both ends of the band.
        var (least, most) = ((view.SceneWidth - view.Buffer.Width) * 8, (view.Buffer.Width * 8) - view.Screen.Width);
        var (first, last) = view.Free.HasFlag(ScrollAxes.Horizontal)
            ? (least, most)
            : (Math.Min(0, (view.SceneWidth * 8) - view.Screen.Width), Math.Max(0, (view.SceneWidth * 8) - view.Screen.Width));
        if (new[] { group.X.At(first), group.X.At(last) }.Any(position => position < least || position > most))
        {
            return LayerAnswer.Refuses($"it goes past the {view.Buffer.Width} columns of the name tables somewhere in the camera's range, where its other end would show");
        }

        var before = Work(shown, view);
        var after = Work([.. shown, group], view);
        return after.FrameCycles > FrameCycles - StepCycles
            ? LayerAnswer.Refuses("this console's frame has no time left to move another band")
            : LayerAnswer.Takes(new(after.RamBytes - before.RamBytes, after.FrameCycles - before.FrameCycles));
    }

    private static LayerCost Work(IReadOnlyList<LayerGroup> bands, LayerView view)
    {
        if (bands.Count == 0)
        {
            return default;
        }

        var events = LayerStrip.Of(bands).Count - 1;
        var split = view.PlayfieldHeight < view.Screen.Height ? new NesScrollSplit(view.PlayfieldHeight, 0, 0) : null;
        var moving = bands.Count(band => band.X.Step != 0);
        var table = new RamBlockFields(NesScrollTable.Name);
        _ = new NesScrollTable(table, new NesScrollSchedule(split, events));
        var state = new RamBlockFields(Portable2DNesRam.BandsBlock.Name);
        _ = new Portable2DNesRam.BandsBlock(state, bands.Count);
        return new(
            table.Bytes + state.Bytes,
            ScheduleCycles + (moving * PlaceCycles) + (events * (EntryCycles + NesScrollSchedule.BandEventCycles)) + (split is null ? 0 : EntryCycles));
    }
}
