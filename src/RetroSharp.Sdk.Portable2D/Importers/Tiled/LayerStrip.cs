namespace RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// Rows of a scene that move together, from <paramref name="First"/> to the one before <paramref name="End"/>, by a
/// <paramref name="Band"/> of its plan or by the scene itself.
/// </summary>
/// <param name="Mover">0 for the scene, or the band's place among the plan's (<see cref="LayerPlan.Bands"/>), from 1.</param>
public readonly record struct LayerStrip(int First, int End, int Mover, LayerGroup? Band)
{
    /// <summary>Past any scene, and far enough from a word's end to take a camera away from it.</summary>
    public const int Last = 0x4000;

    /// <summary>
    /// The strips of a scene with some bands, downwards. The rows no band holds are the scene's, as are those below it; the
    /// first strip has every row above it too, which a camera above the scene shows: a band that starts at
    /// <paramref name="top"/>, the first row the picture has, or above it.
    /// </summary>
    public static IReadOnlyList<LayerStrip> Of(IEnumerable<LayerGroup> bands, int top = 0)
    {
        var strips = new List<LayerStrip>();
        foreach (var (band, mover) in bands.Select((band, index) => (band, index + 1))
                     .OrderBy(item => item.band.SceneRows.First))
        {
            var (first, end) = band.SceneRows;
            if (first > (strips.Count == 0 ? top : strips[^1].End)) Add(first, 0, null);
            Add(end, mover, band);
        }

        Add(Last, 0, null);
        return strips;

        void Add(int end, int mover, LayerGroup? band) => strips.Add(new(strips.Count == 0 ? -Last : strips[^1].End, end, mover, band));
    }

    /// <summary>The strip a row of the scene is in.</summary>
    public static LayerStrip At(IReadOnlyList<LayerStrip> strips, int row) => strips.First(strip => row < strip.End);
}
