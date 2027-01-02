using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>How a group of layers is shown.</summary>
public enum LayerShow
{
    /// <summary>In the scene's picture, at the scene's motion.</summary>
    Merged,

    /// <summary>On a plane of its own behind the scene's, at its own motion.</summary>
    Plane,

    /// <summary>On scanlines of the scene's plane that are its own, at its own motion.</summary>
    Band,
}

/// <summary>What showing a group takes of a console: fixed storage and the work of its worst frame.</summary>
public readonly record struct LayerCost(int RamBytes, int FrameCycles);

/// <summary>A console's answer to showing a group in a form: its cost, or the resource that does not allow it.</summary>
public readonly record struct LayerAnswer(LayerCost? Cost, string? Limit)
{
    public static LayerAnswer Takes(LayerCost cost) => new(cost, null);

    public static LayerAnswer Refuses(string limit) => new(null, limit);
}

/// <summary>What a program shows its scenes through: facts of the console and of the program, equal for all its layers.</summary>
/// <param name="Screen">The screen's pixels.</param>
/// <param name="PlayfieldHeight">The pixels of the screen above the HUD.</param>
/// <param name="Buffer">The cells of the console's tile map, which wraps on both axes.</param>
public readonly record struct LayerView((int Width, int Height) Screen, int PlayfieldHeight, Size2D Buffer)
{
    /// <summary>The axes the scene repeats on.</summary>
    public ScrollAxes Repeats { get; init; }

    /// <summary>The axes the camera moves on: on the others it stays where it starts, at a whole cell.</summary>
    public ScrollAxes Moves { get; init; }

    /// <summary>The axes some call places the camera on without keeping it within the scene.</summary>
    public ScrollAxes Free { get; init; }

    /// <summary>Whether the program covers the scene with a page.</summary>
    public bool HasPages { get; init; }

    /// <summary>Whether one of those pages is a box over some rows, with the scene above it.</summary>
    public bool HasBoxes { get; init; }
}

/// <summary>What a console can show of a map's layers besides the scene's own picture.</summary>
public abstract class LayerConsole
{
    /// <summary>A console with no way to show a layer at a speed of its own.</summary>
    public static LayerConsole None { get; } = new Refusing();

    /// <summary>
    /// Whether the console shows <paramref name="group"/> as <paramref name="how"/>, a plane or a band, beside the groups
    /// it already took, <paramref name="shown"/>, each with its form, in a program that shows its scenes through
    /// <paramref name="view"/>.
    /// </summary>
    public abstract LayerAnswer Show(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view);

    private sealed class Refusing : LayerConsole
    {
        public override LayerAnswer Show(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view) =>
            LayerAnswer.Refuses("this target shows no layer at a speed of its own yet");
    }
}

/// <summary>
/// Layers of a map that are one picture: neighbours in painter order, from the back, whose motion is equal on both axes,
/// so that drawing them together changes neither where each lies nor what covers what.
/// </summary>
/// <param name="FirstRow">The first row of the layers' own art that holds a tile, in 8x8 cells.</param>
/// <param name="Rows">How many rows there are from that one to the last that holds a tile.</param>
/// <param name="DrawnFrom">
/// The cell of the group's own art that a tile map drawn once starts at, when one holds all the camera can show of the
/// group wherever it goes; null when it cannot, and the group takes its columns and rows from the target's streamer. It
/// is a fact of a group shown in a form of its own: a merged one is part of the scene's picture, which the scene's camera
/// streams or not.
/// </param>
public sealed record LayerGroup(
    IReadOnlyList<LogicalTileLayer> Layers, LayerMotion X, LayerMotion Y, int FirstRow, int Rows, (int Column, int Row)? DrawnFrom)
{
    public bool Resident => DrawnFrom is not null;

    /// <summary>The rows of the scene, from the first to the one past the last, that the art of a group which moves down as the scene does lies on.</summary>
    public (int First, int End) SceneRows { get; init; }

    public LayerShow Show { get; init; }

    /// <summary>What the console takes to show the group as <see cref="Show"/>; nothing for a merged one.</summary>
    public LayerCost Cost { get; init; }

    /// <summary>Why the group has no form of its own, one reason for each form; none for a group that has one or moves as the scene.</summary>
    public IReadOnlyList<string> Limits { get; init; } = [];
}

/// <summary>
/// How a map's visible layers are shown: its groups from the back to the front, each with its form. It is decided once,
/// from facts that hold wherever the camera is in the range the scene gives it, on each axis by itself, and the console's
/// answers. A group that no form takes is merged into the scene's picture, and <see cref="Warnings"/> says so.
/// </summary>
public sealed class LayerPlan
{
    private readonly LogicalTiledMap map;

    private LayerPlan(LogicalTiledMap map, IReadOnlyList<LayerGroup> groups, LayerGroup scene)
    {
        this.map = map;
        Groups = groups;
        Scene = scene;
    }

    public IReadOnlyList<LayerGroup> Groups { get; }

    /// <summary>The group the scene layer is in, which every merged group moves with.</summary>
    public LayerGroup Scene { get; }

    /// <summary>
    /// The plan of <paramref name="map"/> in a program that shows it through <paramref name="view"/>.
    /// </summary>
    public static LayerPlan Create(LogicalTiledMap map, LayerView view, LayerConsole console)
    {
        var geometry = map.Geometry;
        var acrossRange = Range(geometry.Width * 8, view.Screen.Width);
        var downRange = Range(geometry.Height * 8, view.PlayfieldHeight);
        var facts = new List<(LayerGroup Group, Cover Cover)>();
        foreach (var layer in map.VisibleLayers)
        {
            // A layer with no tile shows nothing: it takes no form, no warning and no place between its neighbours.
            if (!ReferenceEquals(layer, map.Scene) && Cover.Of(map, [layer]).Rows.Count == 0)
            {
                continue;
            }

            var (x, y) = map.Motion(layer, view.Screen);
            if (facts.Count > 0 && facts[^1].Group is var last && last.X == x && last.Y == y)
            {
                facts[^1] = Fact([.. last.Layers, layer], x, y);
            }
            else
            {
                facts.Add(Fact([layer], x, y));
            }
        }

        var scene = facts.Single(fact => fact.Group.Layers.Contains(map.Scene));
        var shown = new List<LayerGroup>();
        var groups = new List<LayerGroup>();
        for (var index = 0; index < facts.Count; index++)
        {
            var (group, cover) = facts[index];
            var (across, down) = (group.X.Step != scene.Group.X.Step, group.Y.Step != scene.Group.Y.Step);
            if (!across && !down)
            {
                groups.Add(group);
                continue;
            }

            var limits = new List<string>();
            LayerGroup? taken = null;
            var wraps = (view.Repeats.HasFlag(ScrollAxes.Horizontal) && across ? "horizontally" : null)
                ?? (view.Repeats.HasFlag(ScrollAxes.Vertical) && down ? "vertically" : null);
            if (wraps is not null)
            {
                limits.Add($"the scene repeats {wraps}, where a layer at another speed would jump");
            }

            foreach (var how in wraps is null ? new[] { LayerShow.Band, LayerShow.Plane } : [])
            {
                // A band has the scanlines of the scene's plane to itself, and shares them with a plane behind it.
                var others = how == LayerShow.Band
                    ? facts.Where((_, other) => other != index && groups.ElementAtOrDefault(other)?.Show != LayerShow.Plane)
                    : facts.Take(index);
                if (others.Select(other => Meets(group, cover, other, how)).FirstOrDefault(name => name is not null) is { } met)
                {
                    limits.Add(how == LayerShow.Band
                        ? $"a band cannot hold it, as it shares scanlines with layer '{met}' somewhere in the camera's range"
                        : $"a plane behind the scene's cannot hold it, as it covers layer '{met}' somewhere in the camera's range");
                    continue;
                }

                var answer = console.Show(group, how, shown, view);
                if (answer.Cost is { } cost)
                {
                    taken = group with { Show = how, Cost = cost };
                    shown.Add(taken);
                    break;
                }

                limits.Add(answer.Limit!);
            }

            groups.Add(taken ?? group with { Limits = [.. limits.Distinct()] });
        }

        return new LayerPlan(map, groups, scene.Group);

        (LayerGroup Group, Cover Cover) Fact(IReadOnlyList<LogicalTileLayer> layers, LayerMotion x, LayerMotion y)
        {
            var cover = Cover.Of(map, layers);
            var column = FirstCell(x, acrossRange, view.Free.HasFlag(ScrollAxes.Horizontal), view.Screen.Width, cover.Columns, view.Buffer.Width);
            var row = FirstCell(y, downRange, view.Free.HasFlag(ScrollAxes.Vertical), view.Screen.Height, cover.Lines, view.Buffer.Height);
            var from = column is { } first && row is { } top ? (first, top) : ((int, int)?)null;
            var (own, rows) = (cover.Lines.First / 8, (cover.Lines.End - cover.Lines.First) / 8);

            // The camera's start shows the scene from its stream row on.
            var sceneRow = own - (int)(y.At(0) >> 3) - geometry.StreamY;
            return (new LayerGroup(layers, x, y, own, rows, from) { SceneRows = (sceneRow, sceneRow + rows) }, cover);
        }

        // The name of a layer of the other group that the group meets in the form: for a band on a scanline, for a plane
        // on a pixel. The other group lies at its own motion, or, when it is merged, in the scene's picture, which moves
        // as the scene and holds each layer by its offset in whole tiles (LogicalTiledMap.GidAt); both are tried.
        string? Meets(LayerGroup group, Cover cover, (LayerGroup Group, Cover Cover) other, LayerShow how)
        {
            var (tileWidth, tileHeight) = (geometry.TileScaleX * 8, geometry.TileScaleY * 8);
            var (layer, sceneLayer) = (other.Group.Layers[0], map.Scene);
            var shiftX = ((int)layer.OffsetX / tileWidth - (int)sceneLayer.OffsetX / tileWidth) * tileWidth;
            var shiftY = ((int)layer.OffsetY / tileHeight - (int)sceneLayer.OffsetY / tileHeight) * tileHeight;
            foreach (var (x, y, right, below) in new[] { (other.Group.X, other.Group.Y, 0, 0), (scene.Group.X, scene.Group.Y, shiftX, shiftY) })
            {
                var down = Distance(group.Y, y, downRange, below);
                var across = Distance(group.X, x, acrossRange, right);
                var meets = how == LayerShow.Band
                    ? Overlap(cover.Lines, other.Cover.Lines, down)
                    : cover.Rows.Any(row => other.Cover.Rows.Any(behind =>
                        Overlap(row.Lines, behind.Lines, down) && Overlap(row.Columns, behind.Columns, across)));
                if (meets)
                {
                    return other.Group.Layers[0].Name;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// A warning for each layer that is drawn with the scene and does not move as it, at the layer in the map file: its
    /// factor, the one it shows at, and why it has no form of its own.
    /// </summary>
    public IEnumerable<Diagnostic> Warnings =>
        from @group in Groups
        where @group.Show == LayerShow.Merged && @group.Limits.Count > 0
        from layer in @group.Layers
        select Diagnostics.Warning(layer.At, DiagnosticCodes.AssetLimitation, FormattableString.Invariant(
            $"Tiled layer '{layer.Name}' is drawn with the scene and moves as it does: its parallax factor ({layer.ParallaxX}, {layer.ParallaxY}) shows as ({map.Scene.ParallaxX}, {map.Scene.ParallaxY}), because {string.Join(", and ", @group.Limits)}. The build report's 'layers' section lists how every layer is shown."));

    /// <summary>
    /// The global id, without flip flags, of every tile of the layers shown in a form of their own, in ascending order:
    /// what lies in front of one where the map is at rest may not once it moves.
    /// </summary>
    public IReadOnlyList<uint> GidsApart =>
        [.. Apart.SelectMany(layer => layer.Gids).Select(LogicalTileset.CleanTiledGid).Where(gid => gid != 0).Distinct().Order()];

    private IEnumerable<LogicalTileLayer> Apart => Groups.Where(group => group.Show != LayerShow.Merged).SelectMany(group => group.Layers);

    /// <summary>
    /// What each 8x8 cell of the world slice shows of the layers drawn with the scene, looked up in tiles as
    /// <see cref="LogicalTiledMap.Compose"/> does, and, on the rows of a band that moves down as the scene does, the
    /// band's own art from its first column on.
    /// </summary>
    public T[] ScenePicture<T>(IReadOnlyDictionary<uint, T[]> tiles) where T : struct
    {
        var picture = map.Compose(tiles, without: Apart.ToHashSet<LogicalTileLayer>(ReferenceEqualityComparer.Instance));
        var width = map.Geometry.Width;
        foreach (var band in Bands)
        {
            var art = Picture(band, tiles);
            var (first, end) = band.SceneRows;
            for (var row = Math.Max(first, 0); row < Math.Min(end, map.Geometry.Height); row++)
            {
                Array.Copy(art, (row - first + band.FirstRow) * width, picture, row * width, width);
            }
        }

        return picture;
    }

    /// <summary>The groups shown as bands, from the back.</summary>
    public IEnumerable<LayerGroup> Bands => Groups.Where(group => group.Show == LayerShow.Band);

    /// <summary>
    /// What each 8x8 cell of a group's own art shows, over the whole map and wherever the group lies, looked up in tiles
    /// as <see cref="LogicalTiledMap.Compose"/> does.
    /// </summary>
    public T[] Picture<T>(LayerGroup group, IReadOnlyDictionary<uint, T[]> tiles) where T : struct
    {
        var g = map.Geometry;
        return [.. from row in Enumerable.Range(0, g.MapHeight) from column in Enumerable.Range(0, g.Width) select At(column, row)];

        T At(int column, int row)
        {
            var part = (row % g.TileScaleY) * g.TileScaleX + column % g.TileScaleX;
            return group.Layers.Reverse()
                .Select(layer => map.OwnGidAt(layer, column / g.TileScaleX, row / g.TileScaleY))
                .Select(gid => gid == 0 ? default : tiles[gid][part])
                .FirstOrDefault(tile => !EqualityComparer<T>.Default.Equals(tile, default));
        }
    }

    /// <summary>The plan as the build report shows it, for the scene of the given name.</summary>
    public BuildReportLayerScene Report(string name) => new(name,
    [
        .. Groups.Select(group => new BuildReportLayerGroup(
            [.. group.Layers.Select(layer => layer.Name)],
            Factor(group.Layers[0]),
            group.Show.ToString().ToLowerInvariant(),
            Factor(group.Show == LayerShow.Merged ? map.Scene : group.Layers[0]),
            group.FirstRow,
            group.Rows,
            group.Show == LayerShow.Merged ? null : group.Resident,
            group.Cost.RamBytes,
            group.Cost.FrameCycles,
            group.Limits)),
    ]);

    private static double[] Factor(LogicalTileLayer layer) => [layer.ParallaxX, layer.ParallaxY];

    // The camera's first and last position over a scene on a screen, both in pixels (LayerMotion.Create).
    private static (int First, int Last) Range(int scene, int view) => (Math.Min(0, scene - view), Math.Max(0, scene - view));

    // The least and the most that a layer's position is ahead of another's over the camera's range, when the other's art
    // is drawn some pixels further on.
    private static (long Least, long Most) Distance(LayerMotion one, LayerMotion other, (int First, int Last) range, int further)
    {
        var (least, most) = (long.MaxValue, long.MinValue);
        for (var camera = range.First; camera <= range.Last; camera++)
        {
            var apart = one.At(camera) - other.At(camera) + further;
            (least, most) = (Math.Min(least, apart), Math.Max(most, apart));
        }

        return (least, most);
    }

    // Whether a span of one layer's own pixels and a span of another's show at the same place for some camera position.
    private static bool Overlap((int First, int End) one, (int First, int End) other, (long Least, long Most) apart) =>
        one.First - other.End < apart.Most && apart.Least < one.End - other.First;

    // The first cell the camera shows of a layer, when a tile map of some cells drawn once from there is right wherever
    // the camera goes: the map wraps, so no cell of the art may share its place with another the camera shows. Null when
    // one does, or when nothing bounds a camera the layer moves with.
    private static int? FirstCell(LayerMotion motion, (int First, int Last) range, bool free, int view, (int First, int End) art, int cells)
    {
        if (free && motion.Step != 0)
        {
            return null;
        }

        var (one, other) = (motion.At(range.First), motion.At(range.Last));
        var (first, last) = (Cell(Math.Min(one, other)), Cell(Math.Max(one, other) + view - 1));
        var (firstArt, lastArt) = (Math.Max(first, Cell(art.First)), Math.Min(last, Cell(art.End - 1)));
        return lastArt < firstArt || (lastArt - first < cells && last - firstArt < cells) ? first : null;

        static int Cell(long pixel) => (int)(pixel >> 3);
    }

    // Where the layers of a group hold tiles, in pixels of their own art: each row of tiles with its columns from the
    // first tile to the last, and the span of them all. A tile counts whole, whatever its pixels, and a hole between two
    // tiles of a row as covered.
    private sealed record Cover(IReadOnlyList<((int First, int End) Lines, (int First, int End) Columns)> Rows)
    {
        public (int First, int End) Lines => Rows.Count == 0 ? (0, 0) : (Rows[0].Lines.First, Rows[^1].Lines.End);

        public (int First, int End) Columns => Rows.Count == 0 ? (0, 0) : (Rows.Min(row => row.Columns.First), Rows.Max(row => row.Columns.End));

        public static Cover Of(LogicalTiledMap map, IReadOnlyList<LogicalTileLayer> layers)
        {
            var g = map.Geometry;
            var (width, height) = (g.TileScaleX * 8, g.TileScaleY * 8);
            var rows = new List<((int First, int End), (int First, int End))>();
            for (var y = 0; y < g.SourceHeight; y++)
            {
                var columns = (
                    from layer in layers
                    where !ReferenceEquals(layer, map.Scene) || (y >= g.WorldY && y < g.WorldY + g.WorldHeight)
                    from x in Enumerable.Range(0, g.SourceWidth)
                    where map.OwnGidAt(layer, x, y) != 0
                    select x).ToArray();
                if (columns.Length > 0)
                {
                    rows.Add(((y * height, (y + 1) * height), (columns.Min() * width, (columns.Max() + 1) * width)));
                }
            }

            return new Cover(rows);
        }
    }
}

/// <summary>How a scene's layers are shown, in the build report's <c>layers</c> section.</summary>
public sealed record BuildReportLayerScene(string Scene, IReadOnlyList<BuildReportLayerGroup> Groups);

/// <summary>
/// A group of layers in the build report: its layers from the back, the parallax factor the map gives them on each axis,
/// the form they are shown in (<c>merged</c>, <c>plane</c> or <c>band</c>), the factor they show at, the rows of their
/// art in 8x8 cells, whether the tile map holds all a group with a form of its own can show (nothing for a merged one,
/// which is in the scene's picture), what the form costs and why another was not taken.
/// </summary>
public sealed record BuildReportLayerGroup(
    IReadOnlyList<string> Layers,
    IReadOnlyList<double> Factor,
    string Shown,
    IReadOnlyList<double> EffectiveFactor,
    int FirstRow,
    int Rows,
    bool? Resident,
    int RamBytes,
    int FrameCycles,
    IReadOnlyList<string> Limits);
