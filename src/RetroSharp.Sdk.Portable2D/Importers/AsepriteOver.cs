namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// An animation of a character played over another (Animation.Over). The parts of a character are its top-level layers and
/// groups: the one on top moves those that any of its frames draws, hiding them in a frame that does not, and the one below
/// keeps the rest. A part is drawn where its point, the one with its name, is in the frame below, or as the one on top draws
/// it without one, and in the order the frame below gives it, or the one on top for the parts that frame does not draw.
/// </summary>
/// <param name="Parts">The parts the animation on top moves, from the back.</param>
/// <param name="Frames">Each frame on top with each of those below, both in the file's order; none when the one on top moves every part there is.</param>
/// <param name="Problems">What keeps a game from playing the two so.</param>
public sealed record AsepriteOver(IReadOnlyList<string> Parts, IReadOnlyList<AsepriteFrame> Frames, IReadOnlyList<SpriteArtProblem> Problems)
{
    /// <summary>The parts any frame of <paramref name="tag"/> draws, with whichever of their variants, from the back.</summary>
    public static IReadOnlyList<string> PartsOf(AsepriteFile file, SpriteTag tag)
    {
        var shown = file.ShownWithSomeVariant;
        return [.. tag.Poses.SelectMany(frame => file.Frames[frame].Cels).Where(cel => shown.Contains(cel.Layer.Index) && HasPixels(cel))
            .OrderBy(cel => cel.Layer.Index).Select(cel => cel.Layer.Part!).Distinct()];
    }

    /// <summary><paramref name="over"/> on top of <paramref name="under"/>, two tags of <paramref name="file"/>, whose points are <paramref name="points"/>.</summary>
    public static AsepriteOver Of(AsepriteFile file, IReadOnlyList<AsepritePoint> points, SpriteTag over, SpriteTag under)
    {
        var parts = PartsOf(file, over);
        if (!PartsOf(file, under).Except(parts).Any()) return new AsepriteOver(parts, [], []);
        var name = Path.GetFileName(file.SourcePath);
        var shown = file.ShownWithSomeVariant;
        var problems = new List<SpriteArtProblem>();
        var places = parts.ToDictionary(part => part, part => points.FirstOrDefault(point => point.Name == part)?.Places);
        foreach (var (tag, frame) in new[] { over, under }.SelectMany(tag => tag.Poses.Order().Select(frame => (tag, frame))))
        {
            foreach (var part in parts)
            {
                // Whichever variants the others wear, as each is put on by itself.
                var drawn = file.Frames[frame].Cels.Where(cel => HasPixels(cel) && (cel.Layer.Part == part ? cel.Layer.Shown : shown.Contains(cel.Layer.Index))).Select(cel => cel.Layer.Part!).ToArray();
                if (drawn.SkipWhile(each => each != part).Reverse().SkipWhile(each => each != part).FirstOrDefault(each => each != part) is not { } between) continue;
                Problem("part-split", part, tag, frame, $"part '{part}' has '{between}' between its layers in frame {frame + 1}, so no animation moves it alone; keep its layers together, or make them two parts");
            }
        }

        var frames = over.Poses.Order().SelectMany(top => under.Poses.Order().Select(below => Combined(top, below))).ToArray();
        return new AsepriteOver(parts, frames, problems);

        // The first of each kind for a part: the others say the same of another frame.
        void Problem(string rule, string part, SpriteTag tag, int frame, string what)
        {
            if (problems.Any(problem => problem.Rule == rule && problem.Layer == part)) return;
            problems.Add(new SpriteArtProblem(rule, file.SourcePath, $"'{name}': {what}.") { Tag = tag.Name, Frame = frame + 1, Layer = part });
        }

        AsepriteFrame Combined(int top, int below)
        {
            var (above, kept) = (file.Frames[top].Cels, file.Frames[below].Cels);
            // The frame below keeps even places, so that a part it does not draw comes in between two of them.
            var cels = kept.Index().Where(cel => !parts.Contains(cel.Item.Layer.Part)).Select(cel => (Place: 2 * cel.Index, Cel: cel.Item)).ToList();
            var moves = parts.ToDictionary(part => part, part => (Shift: Shift(part), Place: Place(part)));
            // In the order of the frame on top, which two parts that come in at one place keep.
            foreach (var cel in above.Where(cel => cel.Layer.Part is { } part && moves.ContainsKey(part)))
            {
                var part = cel.Layer.Part!;
                var ((x, y), place) = moves[part];
                var moved = cel with { X = cel.X + x, Y = cel.Y + y };
                cels.Add((place, moved));
                if ((x, y) != (0, 0) && cel.Layer.Shown && Outside(moved) > Outside(cel))
                {
                    Problem("part-cut", part, over, top, $"tag '{over.Name}' over '{under.Name}' puts part '{part}' past the canvas, frame {top + 1} over frame {below + 1}; make the canvas larger");
                }
            }

            return new AsepriteFrame(file.Frames[below].Milliseconds, [.. cels.OrderBy(cel => cel.Place).Select(cel => cel.Cel)]);

            (int X, int Y) Shift(string part) =>
                places[part] is { } at && at[top] is var (fromX, fromY) && at[below] is var (toX, toY) ? (toX - fromX, toY - fromY) : (0, 0);

            int Place(string part)
            {
                bool OfPart(AsepriteCel cel) => cel.Layer.Part == part && Draws(cel);
                if (kept.Index().FirstOrDefault(cel => OfPart(cel.Item)) is { Item: not null } same) return 2 * same.Index;
                return above.FirstOrDefault(OfPart) is { } first ? (2 * kept.Count(cel => cel.Depth.CompareTo(first.Depth) < 0)) - 1 : 0;
            }
        }

        // How many of a drawing's pixels are past the canvas.
        int Outside(AsepriteCel cel) => Enumerable.Range(0, cel.Pixels.Count).Count(at =>
            cel.Pixels[at].A > 0 && !(cel.X + (at % cel.Width) is var column && column >= 0 && column < file.Width
                && cel.Y + (at / cel.Width) is var row && row >= 0 && row < file.Height));
    }

    /// <summary>Whether a frame that holds <paramref name="cel"/> shows something of it.</summary>
    internal static bool Draws(AsepriteCel cel) => cel.Layer.Shown && HasPixels(cel);

    private static bool HasPixels(AsepriteCel cel) => cel.Pixels.Any(pixel => pixel.A > 0);
}
