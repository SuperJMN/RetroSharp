using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// A console that moves bands of scanlines across its background. The rules here follow from what a band is, so every such
/// console shares them; what differs between consoles is a fact each one states, and <see cref="Take"/> has the limits
/// that are only its own: its time, its storage and its tile maps.
/// </summary>
public abstract class BandConsole : LayerConsole
{
    protected const string NoTime = "this console's frame has no time left to move another band";

    /// <summary>Whether a plane lies behind the one the scene is on.</summary>
    protected virtual bool HasPlane => false;

    /// <summary>The columns of a band that a frame can draw; null where the tile map holds every column a band shows.</summary>
    protected virtual int? BandColumnsAFrame => 2;

    /// <summary>Whether a band shows again each time the scene repeats down.</summary>
    protected virtual bool BandsRepeatDown => false;

    /// <summary>Whether the text of a page over some rows lies on a tile map of its own, which no band moves.</summary>
    protected virtual bool BoxesLieApart => false;

    public sealed override LayerAnswer Show(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view) =>
        (how == LayerShow.Band ? BandLimit(group, view) : HasPlane ? null : "this console has one background, with no plane behind it") is { } limit
            ? LayerAnswer.Refuses(limit)
            : Take(group, how, shown, view);

    /// <summary>The answer to a group that the rules of every console let through.</summary>
    protected abstract LayerAnswer Take(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view);

    private string? BandLimit(LayerGroup group, LayerView view) =>
        group.Y.Step != LayerMotion.WholeStep
            ? "a band of scanlines moves only across, and down with the scene"
        : BandColumnsAFrame is { } columns && Math.Abs(group.X.Step) > columns * LayerMotion.WholeStep
            ? "it moves more than twice as fast as the scene, and this console draws two columns of a band a frame"
        : !view.Moves.HasFlag(ScrollAxes.Horizontal)
            ? "the camera never moves across, so no band would move apart from the scene"
        : view.Repeats.HasFlag(ScrollAxes.Vertical) && !BandsRepeatDown
            ? "the scene repeats vertically, and a band has its rows once"
        : view.HasBoxes && !BoxesLieApart
            ? "the text of Scene.Cover's box lies in the scene's background here, where the bands under it would move it"
        : null;
}
