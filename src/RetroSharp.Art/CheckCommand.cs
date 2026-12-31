namespace RetroSharp.Art;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;

/// <summary><c>check</c>: what stops a build in the files of a character, and hints of what deserves a look.</summary>
internal static class CheckCommand
{
    /// <summary>How far the same drawing moves between two steps before it deserves a look: a walk bobs a pixel or two.</summary>
    private const int Jump = 3;

    public static int Run(Arguments arguments, TextWriter output)
    {
        var problems = new List<SpriteArtProblem>();
        var files = new List<AsepriteFile>();
        var paths = SpriteArt.CharacterFiles(Selection.CharacterPath(arguments.Files[0]));
        foreach (var path in paths)
        {
            try
            {
                files.Add(AsepriteFile.Read(path));
            }
            catch (CompilerDiagnosticException broken)
            {
                problems.Add(new SpriteArtProblem("broken-file", path, broken.Diagnostics[0].Message));
            }
        }

        foreach (var file in files)
        {
            var sheet = file.Sheet("", "");
            problems.AddRange(file.Problems);
            problems.AddRange(file.Tags.SelectMany(tag => SpriteAnimationClip.Of(tag.Animation.Name, sheet, tag.Animation).Problems));
        }

        problems.AddRange(SpriteArt.Disagreements(files));
        var worn = Worn(files);
        problems.AddRange(worn.SelectMany(SpriteArt.Points).SelectMany(point => point.Problems).DistinctBy(problem => problem.Message));
        Json.Write(output, new
        {
            Ok = problems.Count == 0,
            Files = paths.Select(Path.GetFileName),
            Problems = problems.Select(Json.Of),
            Hints = SpriteArt.Variants(files).SelectMany(variant => variant.Problems).DistinctBy(problem => problem.Message).ExceptBy(problems.Select(problem => problem.Message), problem => problem.Message)
                .Concat(files.SelectMany(Hints))
                .Concat(problems.Count == 0 ? worn.SelectMany(Over).DistinctBy(hint => (hint.Rule, hint.SourcePath, hint.Tag, hint.Layer)) : []).Select(Json.Of),
        });
        return problems.Count == 0 ? Program.Done : Program.Found;
    }

    // The files as they are, and with each variant that they hide.
    private static IReadOnlyList<IReadOnlyList<AsepriteFile>> Worn(IReadOnlyList<AsepriteFile> files) =>
        [files, .. files.SelectMany(file => file.Variants).Where(variant => !variant.Visible).Select(variant => variant.Path).Distinct()
            .Select(variant => (IReadOnlyList<AsepriteFile>)[.. files.Select(file => file.Wearing(variant))])];

    // What a game finds if it plays one of these animations over another, which most do with a few pairs only. The files
    // have no problem of their own, so they have the same tags and every point is in all its frames.
    private static IEnumerable<SpriteArtProblem> Over(IReadOnlyList<AsepriteFile> files)
    {
        var pairs = SpriteArt.Overs(files).ToArray();
        return pairs.SelectMany(pair => pair.Problems)
            .Concat(pairs.SelectMany(pair => pair.Files.Where(file => file.Over.Frames.Count > 0).SelectMany(file => file.Over.Parts.SelectMany(part => Unplaced(file.File, part, pair.Over, pair.Under)))));

        static IEnumerable<SpriteArtProblem> Unplaced(AsepriteFile file, string part, string over, string under)
        {
            var places = file.Tags.Single(tag => tag.Animation.Name == under).Animation.Poses.SelectMany(frame => file.Frames[frame].Cels)
                .Where(cel => cel.Layer.Shown && cel.Layer.Part == part).Select(cel => (cel.Layer, cel.X, cel.Y)).Distinct();
            if (file.ShownPoints.Any(point => point.Name == part) || !places.CountBy(cel => cel.Layer).Any(layer => layer.Value > 1)) yield break;
            yield return new SpriteArtProblem(
                "part-unplaced", file.SourcePath,
                $"'{Path.GetFileName(file.SourcePath)}': '{under}' moves part '{part}', which stays still when '{over}' plays over it; to keep it in place, mark it in each frame with a pixel in layer 'points/{part}'.") { Tag = over, Layer = part };
        }
    }

    private static IEnumerable<SpriteArtProblem> Hints(AsepriteFile file)
    {
        var drawings = new Drawings(file).Frames;
        var (variants, shown) = (file.Variants, file.ShownWithSomeVariant);
        var layers = file.Layers.Where(layer => layer.Kind == AsepriteLayerKind.Image && shown.Contains(layer.Index)).ToArray();
        var name = Path.GetFileName(file.SourcePath);
        SpriteArtProblem Hint(string rule, string what, params (string Name, object Value)[] values) => new(rule, file.SourcePath, $"'{name}': {what}.", values);

        if (file.Box is null && !file.Problems.Any(problem => problem.Rule is "box-changes" or "box-outside"))
        {
            yield return Hint("no-box", $"no slice named 'box' marks the character's box, so it is the whole {file.Width}x{file.Height} canvas");
        }

        foreach (var repeated in file.Layers.GroupBy(layer => layer.Path).Where(named => named.Count() > 1))
        {
            yield return Hint("layer-repeated", $"{repeated.Count()} layers are '{repeated.Key}', which nothing here tells apart; give each a name of its own", ("count", repeated.Count())) with { Layer = repeated.Key };
        }

        // One that never draws is a choice: a part the character does without.
        foreach (var variant in variants.Where(variant => Drawn(variant).Count > 0))
        {
            var empty = variants.Where(other => other.Part == variant.Part).SelectMany(Drawn).Except(Drawn(variant)).Order().ToArray();
            if (empty.Length > 0)
            {
                yield return Hint("variant-missing", $"variant '{variant.Path}' has no drawing in {empty.Length} of {drawings.Count} frames, where another of '{variant.Part}' has one", ("frames", empty)) with { Layer = variant.Path };
            }
        }

        foreach (var hint in layers.SelectMany(Outside)) yield return hint;
        foreach (var hint in file.Tags.SelectMany(tag => layers.SelectMany(layer => InTag(tag.Animation, layer)))) yield return hint;

        HashSet<int> Drawn(AsepriteLayer variant) =>
            [.. Enumerable.Range(0, drawings.Count).Where(frame => drawings[frame].Any(cel => layers.Contains(cel.Cel.Layer) && cel.Cel.Layer.IsInside(variant))).Select(frame => frame + 1)];

        Drawings.Placed? At(int frame, AsepriteLayer layer) => drawings[frame].FirstOrDefault(cel => cel.Cel.Layer == layer);

        IEnumerable<SpriteArtProblem> Outside(AsepriteLayer layer)
        {
            var box = file.Box ?? new SpriteSheetBox(file.Width, file.Height, 0, 0);
            if (file.Box is not null && Past("outside-box", "reaches past the box", new SpriteSheetBox(box.Width, box.Height, 0, 0)) is { } outside) yield return outside;
            if (Past("cut", "is cut by the canvas", new SpriteSheetBox(file.Width, file.Height, -box.OriginX, -box.OriginY)) is { } cut) yield return cut;

            // The area's corner is given from the box's, as the drawings' are.
            SpriteArtProblem? Past(string rule, string what, SpriteSheetBox area)
            {
                var past = Enumerable.Range(0, drawings.Count)
                    .Select(frame => (Frame: frame + 1, Cel: At(frame, layer)))
                    .Where(at => at.Cel is not null)
                    .Select(at => (at.Frame, Left: area.OriginX - at.Cel!.X, Top: area.OriginY - at.Cel.Y,
                        Right: at.Cel.X + at.Cel.Width - area.OriginX - area.Width, Bottom: at.Cel.Y + at.Cel.Height - area.OriginY - area.Height))
                    .Where(at => Math.Max(Math.Max(at.Left, at.Top), Math.Max(at.Right, at.Bottom)) > 0)
                    .ToArray();
                if (past.Length == 0) return null;
                int Most(Func<(int Frame, int Left, int Top, int Right, int Bottom), int> side) => Math.Max(0, past.Max(side));
                return Hint(
                    rule, $"layer '{layer.Path}' {what} in {past.Length} of {drawings.Count} frames",
                    ("frames", past.Select(at => at.Frame).ToArray()),
                    ("left", Most(at => at.Left)), ("top", Most(at => at.Top)), ("right", Most(at => at.Right)), ("bottom", Most(at => at.Bottom))) with { Layer = layer.Path };
            }
        }

        IEnumerable<SpriteArtProblem> InTag(SpriteTag tag, AsepriteLayer layer)
        {
            SpriteArtProblem InFrame(int frame, string rule, string what, params (string Name, object Value)[] values) =>
                Hint(rule, $"in frame {frame + 1}, tag '{tag.Name}', layer '{layer.Path}' {what}", values) with { Tag = tag.Name, Frame = frame + 1, Layer = layer.Path };

            // The way back of a ping-pong tag passes each frame again.
            var seen = new HashSet<int>();
            var steps = tag.Drawings.Select(drawing => drawing.Frame).ToArray();
            var loops = SdkPluginAnimationTimeline.Loops(tag.Repeat);
            for (var step = loops ? 0 : 1; steps.Length >= 3 && step < steps.Length - (loops ? 0 : 1); step++)
            {
                var shows = At(steps[step], layer) is not null;
                var before = At(steps[(step + steps.Length - 1) % steps.Length], layer) is not null;
                var after = At(steps[(step + 1) % steps.Length], layer) is not null;
                if (shows == before || shows == after || !seen.Add(steps[step])) continue;
                yield return shows
                    ? InFrame(steps[step], "drawing-alone", "has a drawing, and none in the frames before and after")
                    : InFrame(steps[step], "drawing-missing", "has no drawing, and one in the frames before and after");
            }

            var moves = tag.Poses.Zip(tag.Poses.Skip(1), (from, to) => Move(from, to)).ToArray();
            foreach (var move in moves.Where(move => move.Far >= Jump))
            {
                yield return InFrame(move.To, "jump", $"moves the same drawing by ({move.X}, {move.Y}) from frame {move.From + 1}", ("x", move.X), ("y", move.Y), ("fromFrame", move.From + 1));
            }

            if (tag.Repeat == SdkPluginAnimationRepeat.Loop && Move(tag.Poses[^1], tag.Poses[0]) is var start && start.Far > moves.Select(move => move.Far).DefaultIfEmpty().Max())
            {
                yield return InFrame(start.To, "loop-step", $"moves the same drawing by ({start.X}, {start.Y}) when the loop starts again after frame {start.From + 1}, more than anywhere inside it",
                    ("x", start.X), ("y", start.Y), ("fromFrame", start.From + 1));
            }

            // How far a drawing goes from one frame to another; nowhere when they show different ones.
            (int From, int To, int X, int Y, int Far) Move(int from, int to) =>
                (At(from, layer), At(to, layer)) is ({ } a, { } b) && (a.Number, a.FlipX, a.FlipY) == (b.Number, b.FlipX, b.FlipY)
                    ? (from, to, b.X - a.X, b.Y - a.Y, Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)))
                    : (from, to, 0, 0, 0);
        }
    }
}
