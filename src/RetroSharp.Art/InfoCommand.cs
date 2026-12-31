namespace RetroSharp.Art;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary><c>info</c>: every property the SDK reads or works out from a file.</summary>
internal static class InfoCommand
{
    private static readonly string[] Sections = ["files", "tags", "layers", "frames", "drawings", "colors", "points", "variants"];

    public static int Run(Arguments arguments, TextWriter output)
    {
        var only = arguments.One("--only")?.Split(',') ?? Sections;
        if (only.FirstOrDefault(section => !Sections.Contains(section)) is { } unknown)
        {
            throw new RefusedException($"there is no section '{unknown}'; the sections are {string.Join(", ", Sections)}");
        }

        var selection = Selection.Of(arguments, arguments.Files[0]);
        var file = selection.File;
        var frames = new Drawings(file).Frames;
        var problems = file.Problems.Union(file.PictureProblems(selection.Shows, selection.Frames)).ToArray();
        object? Section(string name, Func<object> read) => only.Contains(name) ? read() : null;
        Json.Write(output, new
        {
            File = Path.GetFileName(file.SourcePath),
            Canvas = Json.Canvas(file),
            Box = Json.Box(file),
            FrameCount = file.Frames.Count,
            Problems = problems.Length == 0 ? null : problems.Select(Json.Of),
            Files = Section("files", () => Files(file.SourcePath)),
            Tags = Section("tags", () => file.Tags
                .Where(tag => (selection.Tag ?? tag) == tag && tag.Animation.Poses.Intersect(selection.Frames).Any())
                .Select(tag => Tag(file, selection.Sheet, tag))),
            Layers = Section("layers", () => Layers(selection, null)),
            Frames = Section("frames", () => selection.Frames.Select(frame => new
            {
                Frame = frame + 1,
                file.Frames[frame].Milliseconds,
                Tags = file.Tags.Where(tag => tag.Animation.Poses.Contains(frame)).Select(tag => tag.Animation.Name),
                Cels = frames[frame].Where(cel => selection.Takes(cel.Cel.Layer)).Select(cel => new
                {
                    Layer = cel.Cel.Layer.Path,
                    Drawing = cel.Number,
                    Flip = Flip(cel),
                    cel.X,
                    cel.Y,
                    cel.Width,
                    cel.Height,
                    Order = cel.Cel.Order == 0 ? (int?)null : cel.Cel.Order,
                    Hidden = cel.Cel.Layer.Shown ? (bool?)null : true,
                }),
            })),
            Drawings = Section("drawings", () => selection.Frames.Order()
                .SelectMany(frame => frames[frame].Where(cel => selection.Takes(cel.Cel.Layer)).Select(cel => (Frame: frame, Cel: cel)))
                .GroupBy(use => use.Cel.Number)
                .OrderBy(uses => uses.Key)
                .Select(uses => new
                {
                    Drawing = uses.Key,
                    uses.First().Cel.Width,
                    uses.First().Cel.Height,
                    Uses = uses.GroupBy(use => use.Cel.Cel.Layer).Select(layer => new { Layer = layer.Key.Path, Frames = layer.Select(use => use.Frame + 1) }),
                })),
            Colors = Section("colors", () => Colors(selection.Sheet, selection.Frames)),
            Points = Section("points", () => file.Points.Where(point => selection.Takes(point.Layer)).Select(point => new
            {
                point.Name,
                Variant = point.Variant?.Path,
                Frames = selection.Frames.Select(frame => new { Frame = frame + 1, point.Places[frame]?.X, point.Places[frame]?.Y }),
                Problems = point.Problems.Count == 0 ? null : point.Problems.Select(Json.Of),
            })),
            Variants = Section("variants", () => file.Variants.Where(selection.Takes).Select(variant => new { Name = variant.Path, variant.Part, Initial = variant.Visible })),
            ConsoleColors = only.Contains("colors") ? Json.ConsoleColors(selection) : null,
        });
        return Program.Done;
    }

    private static string? Flip(Drawings.Placed cel) => (cel.FlipX, cel.FlipY) switch
    {
        (true, true) => "xy",
        (true, false) => "x",
        (false, true) => "y",
        _ => null,
    };

    private static object Tag(AsepriteFile file, SpriteSheet sheet, AsepriteTag tag)
    {
        var animation = tag.Animation;
        var (clip, problems) = SpriteAnimationClip.Of(animation.Name, sheet, animation);
        return new
        {
            animation.Name,
            tag.Direction,
            RepeatCount = tag.Repeats,
            Plays = animation.Repeat,
            Frames = animation.Poses.Select(frame => frame + 1),
            Parts = AsepriteOver.PartsOf(file, animation),
            animation.Milliseconds,
            Ticks = clip?.DurationTicks,
            // A clip that goes there and back once holds its first drawing a tick more.
            Drawings = animation.Drawings.Select((drawing, step) => new
            {
                Frame = drawing.Frame + 1,
                drawing.Milliseconds,
                FromTick = clip?.FrameStartTicks[step],
                Ticks = clip?.FrameDurations[step],
            }),
            Problems = problems.Count == 0 ? null : problems.Select(problem => problem.Message),
        };
    }

    private static IEnumerable<object> Layers(Selection selection, AsepriteLayer? parent) =>
        selection.File.Layers
            .Where(layer => layer.Parent == parent && (selection.Takes(layer) || selection.File.Layers.Any(inside => selection.Takes(inside) && IsInside(inside, layer))))
            .Select(layer => new
            {
                layer.Name,
                layer.Path,
                layer.Kind,
                State = layer switch
                {
                    { Shown: true } => "visible",
                    { IsPoint: true } => "never drawn: it marks points",
                    { IsReference: true } => "ignored: a reference layer",
                    { Visible: false } => "hidden",
                    _ => "hidden by its group",
                },
                Layers = layer.Kind == AsepriteLayerKind.Group ? Layers(selection, layer) : null,
            });

    private static bool IsInside(AsepriteLayer layer, AsepriteLayer group) => layer.Parent is { } parent && (parent == group || IsInside(parent, group));

    private static IEnumerable<object> Colors(SpriteSheet sheet, IReadOnlyList<int> frames) =>
        frames.SelectMany(frame => sheet.Frames[frame].Cast<PaletteRgb?>()).OfType<PaletteRgb>().CountBy(color => color)
            .OrderByDescending(color => color.Value)
            .Select(color => new { Color = Json.Color(color.Key), Pixels = color.Value });

    // The files of the character, with the consoles that read each and what may differ between them.
    private static IEnumerable<object> Files(string path)
    {
        var consoles = PlatformAssetPathResolver.Platforms.ToLookup(console => Selection.ConsoleFile(path, console));
        return SpriteArt.CharacterFiles(path).Select(AsepriteFile.Read).Select(file => new
        {
            File = Path.GetFileName(file.SourcePath),
            Consoles = consoles[file.SourcePath],
            Canvas = Json.Canvas(file),
            Box = Json.Box(file),
            Frames = file.Frames.Count,
            Colors = file.Sheet("", "").ColorCounts.Count,
            Tags = file.Tags.Select(tag => new { tag.Animation.Name, Frames = tag.Animation.Poses.Count, tag.Animation.Milliseconds }),
        });
    }
}
