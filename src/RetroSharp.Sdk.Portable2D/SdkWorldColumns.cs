namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The scene Scene.Column, Scene.Flags and Scene.Map declare, composed the same way for every target: the columns of
/// tiles and of collision flags by index, then the first <c>width</c> columns of them as the scene, empty where no
/// column is declared. Each target writes the scene it is handed (#1833).
/// </summary>
internal sealed class SdkWorldColumns(string targetName)
{
    private const int MaxColumns = 4096;

    private readonly Dictionary<int, byte[]> columns = [];
    private readonly Dictionary<int, WorldTileFlags[]> flagColumns = [];
    private int columnHeight;
    private int flagHeight;

    internal void Add(SdkStaticSetupStep.WorldColumn step)
    {
        var index = Checked(step.Index, 0, MaxColumns - 1, $"{step.InvocationName} argument 1", step.Span);
        var tiles = step.Tiles
            .Select((tile, i) => (byte)Checked(tile, 0, 255, $"{step.InvocationName} argument {i + 2}", step.Span))
            .ToArray();
        if (columnHeight == 0)
        {
            columnHeight = tiles.Length;
        }
        else if (tiles.Length != columnHeight)
        {
            throw Diagnostics.Error(step.Span, DiagnosticCodes.SdkArgumentForm, $"{step.InvocationName} on {targetName} needs {columnHeight} tile{(columnHeight == 1 ? "" : "s")} per column. Match the first column's height.");
        }

        columns[index] = tiles;
    }

    internal void Add(SdkStaticSetupStep.WorldFlags step)
    {
        var index = Checked(step.Index, 0, MaxColumns - 1, $"{step.InvocationName} argument 1", step.Span);
        var allowed = (int)(WorldTileFlags.Solid | WorldTileFlags.Hazard | WorldTileFlags.Platform);
        var flags = step.Flags
            .Select((flag, i) => (WorldTileFlags)Checked(flag, 0, allowed, $"{step.InvocationName} argument {i + 2}", step.Span))
            .ToArray();
        if (flagHeight == 0)
        {
            flagHeight = flags.Length;
        }
        else if (flags.Length != flagHeight)
        {
            throw Diagnostics.Error(step.Span, DiagnosticCodes.SdkArgumentForm, $"{step.InvocationName} on {targetName} needs {flagHeight} flag{(flagHeight == 1 ? "" : "s")} per column. Match the first flag column's height.");
        }

        flagColumns[index] = flags;
    }

    /// <summary>The scene of the declared columns, shown from row <c>streamY</c> of a tilemap of <paramref name="tilemap"/> cells.</summary>
    internal (WorldMap2D Map, WorldTileGrid Tiles, int StreamY) Map(SdkStaticSetupStep.WorldMap step, Size2D tilemap)
    {
        if (columnHeight == 0)
        {
            throw Diagnostics.Error(
                step.Span,
                DiagnosticCodes.SdkArgumentForm,
                $"{step.InvocationName} composes the scene from the columns Scene.Column declares, and the program declares none; "
                + "declare them with Scene.Column.");
        }

        var width = Checked(step.Width, 1, MaxColumns, $"{step.InvocationName} argument 1", step.Span);
        var streamY = Checked(step.StreamY, 0, tilemap.Height - 1, $"{step.InvocationName} argument 2", step.Span);
        var height = Checked(step.Height, 1, columnHeight, $"{step.InvocationName} argument 3", step.Span);
        if (flagHeight is not 0 && flagHeight < height)
        {
            throw Diagnostics.Error(
                step.Span,
                DiagnosticCodes.SdkArgumentForm,
                $"{step.InvocationName} argument 3 on {targetName} exceeds the {flagHeight} row{(flagHeight == 1 ? "" : "s")} of declared flags. Add flags or reduce the height to {flagHeight}.");
        }

        var tileIds = new int[width * height];
        var tileFlags = new WorldTileFlags[width * height];
        for (var x = 0; x < width; x++)
        {
            columns.TryGetValue(x, out var column);
            flagColumns.TryGetValue(x, out var flagColumn);
            for (var y = 0; y < height; y++)
            {
                tileIds[y * width + x] = column is null ? 0 : column[y];
                tileFlags[y * width + x] = flagColumn is null ? WorldTileFlags.Empty : flagColumn[y];
            }
        }

        return (new WorldMap2D(width, height, tileFlags), new WorldTileGrid(width, height, tileIds), streamY);
    }

    private int Checked(int value, int min, int max, string context, SourceSpan at) =>
        SdkArgumentRange.Checked(value, min, max, context, at, targetName);
}
