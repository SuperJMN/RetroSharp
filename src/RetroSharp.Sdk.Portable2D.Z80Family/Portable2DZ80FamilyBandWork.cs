namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// The most that the bands of a scene take of a frame, in a tile map that a streamed column writes
/// <paramref name="Rows"/> rows of: the lines where the scroll changes, and the cells of the columns. The scene's column
/// may reach <paramref name="EarlyRows"/> others, where the camera moved down since it was prepared.
/// </summary>
public record Portable2DZ80FamilyBandWork(IReadOnlyList<LayerGroup> Bands, Portable2DZ80FamilyBandCosts Costs, int Rows, int EarlyRows = 0)
{
    /// <summary>The CPU cycles the bands take of the worst frame, where every one of them comes into all the columns it can.</summary>
    public int Cycles => Splits == 0 ? 0 : Costs.Walk + (Costs.Split * Splits) + Bands.Sum(band => Costs.Place + (
        band.X.Step == 0 ? 0
        : Columns(band) == 1 ? Costs.Column
        : (2 * Costs.Column) + (Costs.Cell * Math.Min(Rows, band.SceneRows.End - band.SceneRows.First))));

    /// <summary>The columns of a band that a frame can bring into view: the scene takes one at most.</summary>
    public static int Columns(LayerGroup band) => Math.Abs(band.X.Step) > LayerMotion.WholeStep ? 2 : 1;

    /// <summary>Who moves each of the scene's rows.</summary>
    public IReadOnlyList<LayerStrip> Strips { get; } = LayerStrip.Of(Bands);

    // A band may lie whole above the scene, where the screen shows nothing of it.
    public int Splits => Strips.Count(strip => strip.End > 0) - 1;

    /// <summary>The rows that the bands faster than the scene can have on screen, whose cells a frame can write twice.</summary>
    public int FastRows => Math.Min(Rows, Bands.Where(band => Columns(band) > 1)
        .Sum(band => band.SceneRows.First <= 0 ? Rows : band.SceneRows.End - band.SceneRows.First));

    /// <summary>A column of every row.</summary>
    public int ColumnCells => Bands.Count == 0 ? 0 : Rows + EarlyRows;

    /// <summary>The same, and a second of the fast ones.</summary>
    public int Cells => ColumnCells + FastRows;
}

/// <summary>The CPU cycles that the work of a frame's bands takes on a console.</summary>
/// <param name="Walk">The cells of every mover's column, listed and written one by one, and the walk down the screen's rows.</param>
/// <param name="Place">Placing a band.</param>
/// <param name="Split">The scroll that changes at a line.</param>
/// <param name="Column">A band's column read from the scene.</param>
/// <param name="Cell">Each cell of a second one.</param>
public readonly record struct Portable2DZ80FamilyBandCosts(int Walk, int Place, int Split, int Column, int Cell);
