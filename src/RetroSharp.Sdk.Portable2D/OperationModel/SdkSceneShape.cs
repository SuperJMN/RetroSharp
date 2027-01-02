namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// A scene as the camera's description reads it (<see cref="SdkCameraStreamingFeatures.From"/>): its size in cells, the
/// background row its band starts at, whether it repeats vertically (Scene.RepeatVertically), whether it repeats
/// horizontally (Scene.RepeatHorizontally), and for a declared SceneAsset its handle symbol and display name.
/// </summary>
/// <param name="Cells">The scene's columns and rows.</param>
/// <param name="StreamRow">The background row its first row shows at: the stream row Scene.Map or retrosharpStreamY names.</param>
/// <param name="RepeatsVertically">The scene repeats every <see cref="Size2D.Height"/> rows.</param>
/// <param name="RepeatsHorizontally">The scene repeats every <see cref="Size2D.Width"/> columns.</param>
/// <param name="Symbol">The handle symbol of a declared SceneAsset, or null for an unnamed scene.</param>
/// <param name="Name">The author's name of a declared SceneAsset, or null for an unnamed scene.</param>
public readonly record struct SdkSceneShape(
    Size2D Cells,
    int StreamRow = 0,
    bool RepeatsVertically = false,
    bool RepeatsHorizontally = false,
    string? Symbol = null,
    string? Name = null)
{
    /// <summary>The Scene.Map call or Tiled layer that supplies the scene's dimensions.</summary>
    public SourceSpan Location { get; init; }

    /// <summary>The map of a Tiled scene that has layers besides its scene layer, with the scene's name and the map's file; else null.</summary>
    internal (string Name, string Path, Tiled.LogicalTiledMap Map)? LayeredMap { get; init; }

    /// <summary>How the layers of a Tiled scene that has others besides its scene layer are shown, with the scene's name; else null.</summary>
    public (string Name, Tiled.LayerPlan Plan)? Layers { get; init; }

    /// <summary>
    /// The row the camera starts at over the scene, on a playfield of <paramref name="playfieldRows"/> rows
    /// (<see cref="SdkCameraStreamPlan.StartRow"/>, #3635): above a scene that shows once from the playfield's top and is
    /// shorter than it, so the scene shows centred; else 0. A scene that repeats vertically fills the playfield with its
    /// rows, and one whose band starts at another row keeps the place the program gives it, where a camera placed at Y 0
    /// still stands at its start. The start is a multiple of <paramref name="cells"/>
    /// (<see cref="Target2DCapabilities.CentredStartCells"/>).
    /// </summary>
    public int StartRow(int playfieldRows, int cells) =>
        StreamRow == 0 && !RepeatsVertically ? SdkCameraStreamPlan.StartRow(Cells.Height, playfieldRows, cells) : 0;
}
