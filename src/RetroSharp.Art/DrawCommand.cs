namespace RetroSharp.Art;

using System.Globalization;
using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.Portable2D;

/// <summary><c>draw</c>: frames as a numbered sheet, one alone, or an animation as it plays.</summary>
internal static class DrawCommand
{
    private const int Gap = 4;
    private const int SheetWidth = 1200;
    private const long MostPixels = 100_000_000;

    // Ten minutes, which a GIF can hold even in one frame.
    private const int MostTicks = 36_000;
    private static readonly PaletteRgb Outline = new(255, 0, 255);
    private static readonly PaletteRgb White = new(255, 255, 255);

    // The marks of the points, in the order of the file, again from the first when there are more.
    private static readonly PaletteRgb[] Marks = [new(0, 255, 255), new(255, 128, 0), new(0, 255, 0), new(255, 255, 0), new(0, 0, 255)];

    // Digits of 3x5 pixels, a row in each three bits, drawn twice their size.
    private static readonly int[] Digits = [0b111_101_101_101_111, 0b010_110_010_010_111, 0b111_001_111_100_111, 0b111_001_111_001_111, 0b101_101_111_001_001, 0b111_100_111_001_111, 0b111_100_111_101_111, 0b111_001_001_001_001, 0b111_101_111_101_111, 0b111_101_111_001_111];
    private const int DigitWidth = 8;
    private const int DigitHeight = 10;

    public static int Run(Arguments arguments, TextWriter output)
    {
        var path = arguments.One("--out") ?? throw new RefusedException("draw needs --out <picture.png|animation.gif>");
        var animated = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".gif" => true,
            ".png" => false,
            _ => throw new RefusedException($"'{path}' is neither a .png nor a .gif file"),
        };
        var selection = Selection.Of(arguments, arguments.Files[0]);
        RequireFaithful(selection);
        var scale = arguments.Number("--scale", 1, 32) ?? 4;
        var background = Background(arguments.One("--background") ?? "checker");
        var played = arguments.Has("--from-tick") || arguments.Has("--ticks");
        if ((animated || played) && (selection.Tag is null || arguments.Has("--frame")))
        {
            throw new RefusedException("an animation is a tag: name it with --tag, without --frame");
        }

        var steps = animated || played
            ? Play(selection, arguments.Number("--from-tick", 0, MostTicks) ?? 0, arguments.Number("--ticks", 1, MostTicks))
            : [.. selection.Frames.Select(frame => new Step(frame, null, null))];
        var box = arguments.Has("--box") ? selection.Sheet.Box : (SpriteSheetBox?)null;
        var points = arguments.Has("--points") ? selection.File.ShownPoints : [];
        var (width, height) = (selection.Sheet.FrameWidth * scale, selection.Sheet.FrameHeight * scale);
        var alone = arguments.Has("--frame");
        var cellWidth = Math.Max(width, DigitWidth * steps.Max(step => step.Frame + 1).ToString(CultureInfo.InvariantCulture).Length);
        var (cellHeight, columns) = (DigitHeight + Gap + height, Math.Clamp((SheetWidth - Gap) / (cellWidth + Gap), 1, steps.Count));
        var rows = (steps.Count + columns - 1) / columns;
        if ((long)(cellWidth + Gap) * (cellHeight + Gap) * steps.Count > MostPixels)
        {
            throw new RefusedException("the picture would be too large; lower --scale or --ticks, or draw fewer frames");
        }

        Picture Frame(int frame)
        {
            var picture = new Picture(width, height);
            Draw(picture, 0, 0, selection.Sheet, frame, scale, background, box, points);
            return picture;
        }

        Picture? still = null;
        var places = new List<(int X, int Y)>();
        // Each frame's drawing once, however often it plays.
        if (animated)
        {
            var pictures = steps.Select(step => step.Frame).Distinct().ToDictionary(frame => frame, frame => Frame(frame).Image);
            File.WriteAllBytes(path, Gif.Encode([.. steps.Select(step => (pictures[step.Frame], Hundredths(step.Tick!.Value + step.Ticks!.Value) - Hundredths(step.Tick.Value)))], Loops()));
        }
        else if (alone)
        {
            still = Frame(steps[0].Frame);
            places.Add((0, 0));
        }
        else
        {
            still = new Picture(Gap + (columns * (cellWidth + Gap)), Gap + (rows * (cellHeight + Gap)));
            still.Fill(0, 0, still.Image.Width, still.Image.Height, White);
            foreach (var (index, step) in steps.Index())
            {
                var (x, y) = (Gap + (index % columns * (cellWidth + Gap)), Gap + (index / columns * (cellHeight + Gap)));
                Number(still, x, y, step.Frame + 1);
                y += DigitHeight + Gap;
                Draw(still, x, y, selection.Sheet, step.Frame, scale, background, box, points);
                places.Add((x, y));
            }
        }

        if (still is not null) File.WriteAllBytes(path, still.Image.Encode());

        Json.Write(output, new
        {
            Out = path,
            File = Path.GetFileName(selection.File.SourcePath),
            Width = still?.Image.Width ?? width,
            Height = still?.Image.Height ?? height,
            Scale = scale,
            Points = points.Count == 0 ? null : points.Select((point, index) => new { point.Name, Color = Json.Color(Marks[index % Marks.Length]) }),
            Loops = animated ? Loops() : (bool?)null,
            Frames = steps.Select((step, index) => new
            {
                Frame = step.Frame + 1,
                X = still is null ? (int?)null : places[index].X,
                Y = still is null ? (int?)null : places[index].Y,
                FromTick = step.Tick,
                step.Ticks,
            }),
            ConsoleColors = Json.ConsoleColors(selection),
        });
        return Program.Done;

        // A chosen stretch plays once: its end need not meet its start.
        bool Loops() => !played && SdkPluginAnimationTimeline.Loops(selection.Tag!.Animation.Repeat);
    }

    /// <summary>Stops at what a picture of the selection would not show as Aseprite does.</summary>
    public static void RequireFaithful(Selection selection)
    {
        if (selection.File.PictureProblems(selection.Shows, selection.Frames).FirstOrDefault() is { } problem) throw problem.Error();
    }

    // What the tag shows over the ticks, as the game's clip does, a step for each time the frame changes.
    private static List<Step> Play(Selection selection, int from, int? ticks)
    {
        var tag = selection.Tag!.Animation;
        var (clip, problems) = SpriteAnimationClip.Of(tag.Name, selection.Sheet, tag);
        if (clip is null) throw problems[0].Error();
        var steps = new List<Step>();
        for (var tick = 0; tick < (ticks ?? clip.DurationTicks); tick++)
        {
            var frame = clip.FrameAtTick(from + tick);
            if (steps.Count > 0 && steps[^1].Frame == frame) steps[^1] = steps[^1] with { Ticks = steps[^1].Ticks + 1 };
            else steps.Add(new Step(frame, tick, 1));
        }

        return steps;
    }

    // Rounded from the start of the animation, so that rounding never adds up.
    private static int Hundredths(int tick) => (int)(((tick * 100L) + 30) / 60);

    private static Func<int, int, PaletteRgb?> Background(string name)
    {
        if (name == "none") return (_, _) => null;
        if (name == "checker") return (x, y) => ((x / 8) + (y / 8)) % 2 == 0 ? new PaletteRgb(224, 224, 224) : new PaletteRgb(192, 192, 192);
        if (name.Length == 7 && name[0] == '#' && int.TryParse(name.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
        {
            var color = new PaletteRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return (_, _) => color;
        }

        throw new RefusedException($"option --background takes #rrggbb, checker or none, not '{name}'");
    }

    private static void Draw(Picture picture, int left, int top, SpriteSheet sheet, int frame, int scale, Func<int, int, PaletteRgb?> background, SpriteSheetBox? box, IReadOnlyList<AsepritePoint> points)
    {
        for (var y = 0; y < sheet.FrameHeight * scale; y++)
        {
            for (var x = 0; x < sheet.FrameWidth * scale; x++)
            {
                picture.Set(left + x, top + y, sheet.Frames[frame][y / scale, x / scale] ?? background(x, y));
            }
        }

        // A place is given from the corner of the box.
        foreach (var (index, point) in points.Index())
        {
            if (point.Places[frame] is not var (x, y)) continue;
            var (column, row) = (sheet.Box.OriginX + x, sheet.Box.OriginY + y);
            if (column >= 0 && column < sheet.FrameWidth && row >= 0 && row < sheet.FrameHeight)
            {
                picture.Fill(left + (column * scale), top + (row * scale), scale, scale, Marks[index % Marks.Length]);
            }
        }

        if (box is not { } marked) return;
        var (boxLeft, boxTop) = (left + (marked.OriginX * scale), top + (marked.OriginY * scale));
        var (boxWidth, boxHeight) = (marked.Width * scale, marked.Height * scale);
        picture.Fill(boxLeft, boxTop, boxWidth, 1, Outline);
        picture.Fill(boxLeft, boxTop + boxHeight - 1, boxWidth, 1, Outline);
        picture.Fill(boxLeft, boxTop, 1, boxHeight, Outline);
        picture.Fill(boxLeft + boxWidth - 1, boxTop, 1, boxHeight, Outline);
    }

    private static void Number(Picture picture, int left, int top, int number)
    {
        foreach (var (place, digit) in number.ToString(CultureInfo.InvariantCulture).Index())
        {
            for (var pixel = 0; pixel < 15; pixel++)
            {
                if ((Digits[digit - '0'] >> (14 - pixel) & 1) != 0)
                {
                    picture.Fill(left + (place * DigitWidth) + (pixel % 3 * 2), top + (pixel / 3 * 2), 2, 2, default);
                }
            }
        }
    }

    // A frame, counted from 0, and, when it plays, its tick from the start of what is drawn and how long it lasts.
    private sealed record Step(int Frame, int? Tick, int? Ticks);

    private sealed class Picture(int width, int height)
    {
        public PngImage Image { get; } = new() { Width = width, Height = height, RgbaPixels = new byte[width * height * 4] };

        public void Set(int x, int y, PaletteRgb? color)
        {
            var at = Image.PixelOffset(x, y);
            var (r, g, b) = color ?? default;
            (Image.RgbaPixels[at], Image.RgbaPixels[at + 1], Image.RgbaPixels[at + 2], Image.RgbaPixels[at + 3]) = (r, g, b, color is null ? (byte)0 : (byte)255);
        }

        public void Fill(int left, int top, int columns, int rows, PaletteRgb color)
        {
            for (var y = top; y < top + rows; y++)
            {
                for (var x = left; x < left + columns; x++) Set(x, y, color);
            }
        }
    }
}
