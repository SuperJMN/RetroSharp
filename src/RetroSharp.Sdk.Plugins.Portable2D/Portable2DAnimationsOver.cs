namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The animations the game plays over another with <c>Animation.Over</c> (#346): the game analyzer finds the calls Main
/// reaches, numbers the frames that each pair of clips makes, after those of the sprite's file, declares each pair for the
/// library to draw them, and implements the call with a branch for each, which the call's constants select. A clip chosen
/// at run time may be any that names a tag of the sprite.
/// </summary>
internal static class Portable2DAnimationsOver
{
    private sealed record Clip(SdkPluginSymbol Symbol, SdkPluginSymbol Sprite, Portable2DSprite File, Portable2DSpriteTag Tag);

    public static void Add(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main, Portable2DSprites sprites)
    {
        var edges = walk.Edges(main, live: true);
        var calls = edges.Where(edge => sdk.Find("Animation.Over").Contains(edge.Callee.Function)).ToArray();
        if (calls.Length == 0) return;

        var reporter = new Portable2DReporter(analysis, "Animation.Over");
        var clips = sprites.Declared("AnimationClip").Select(Read).OfType<Clip>().ToArray();
        var firsts = new Dictionary<Portable2DSpriteOver, int>();
        var pairs = new List<(Clip Over, Clip Under)>();
        foreach (var arguments in calls.SelectMany(edge => walk.ResolveTogether(edge, 3, edges))
            .DistinctBy(arguments => (arguments[0].Symbol, arguments[0].Span, arguments[2].Symbol, arguments[2].Span)))
        {
            reporter.Guard(() => Call(arguments[0], arguments[2]));
        }

        if (reporter.Reported || pairs.Count == 0) return;
        var columns = new Portable2DRomColumns(analysis.DeclareRomTable);
        var body = new StringBuilder();
        foreach (var (index, (over, under)) in pairs.Index())
        {
            string Frame(Clip clip, string tick) => $"Animation.Frame({clip.Symbol.GlobalName}, {tick})";
            body.AppendLine($"    if (over == {over.Symbol.GlobalName} && under == {under.Symbol.GlobalName}) {{");
            if (Pair(over, under) is { } pair)
            {
                // The number each frame on top adds to those of the animation below, as a byte adds it.
                var row = columns.Byte(
                    $"__rs_over_{index}", [.. Enumerable.Range(0, over.Tag.Count).Select(top => (firsts[pair] + (top * under.Tag.Count) - under.Tag.First) & 0xFF)],
                    $"(u8)({Frame(over, "overTick")} - {over.Tag.First})", "row", declare: true);
                body.AppendLine($"        {row.Statements}return (u8)({row.Expression} + {Frame(under, "tick")});");
            }
            else
            {
                body.AppendLine($"        return {Frame(over, "overTick")};");
            }

            body.AppendLine("    }");
        }

        analysis.AddSource("animations_over", $"u8 __rs_animation_Over(AnimationClip over, i16 overTick, AnimationClip under, i16 tick)\n{{\n{body}    return 0;\n}}\n");

        // The clip of a tag, unless the build refuses it, or its sprite, at its declaration.
        Clip? Read(SdkPluginSymbol symbol) =>
            symbol.Arguments.FirstOrDefault(argument => argument.Symbol?.Type?.Name == Portable2DSprites.SpriteType)?.Symbol is { } sprite
            && symbol.Arguments.Select(argument => argument.Constant).OfType<string>().FirstOrDefault() is { } name
            && sprites.Read(sprite) is { } file && file.Tags.FirstOrDefault(tag => tag.Name == name) is { } tag
                ? new Clip(symbol, sprite, file, tag) : null;

        // How the two play together: null when the one on top moves every part of the one below.
        static Portable2DSpriteOver? Pair(Clip over, Clip under) =>
            over.File.Overs.FirstOrDefault(pair => pair.Over == over.Tag.Name && pair.Under == under.Tag.Name);

        void Call(SdkPluginArgument over, SdkPluginArgument under)
        {
            var known = over.Symbol is not null && under.Symbol is not null;
            var (above, below) = (Named(over), Named(under));
            if (above.Length == 0 || below.Length == 0) return;
            if (known && above[0].Sprite != below[0].Sprite)
                throw new Portable2DError(under.Span, $"{above[0].Symbol.Name} is an animation of {above[0].Sprite.Name} and {below[0].Symbol.Name} of {below[0].Sprite.Name}; an animation plays over another of its own sprite.");
            foreach (var (top, bottom) in from top in above from bottom in below where top.Sprite == bottom.Sprite select (top, bottom)) Play(top, bottom, over.Span, known);
        }

        // The clip an argument names, or each one it may hold.
        Clip[] Named(SdkPluginArgument argument)
        {
            static bool NamesTag(SdkPluginSymbol clip) => clip.Arguments.Any(each => each.Constant is string);
            if (argument.Symbol is not { Kind: SdkPluginSymbolKind.Global } symbol)
            {
                return sprites.Declared("AnimationClip").Any(NamesTag) ? clips
                    : throw new Portable2DError(argument.Span, "no animation declared at top level names a tag of an Aseprite file, which says the parts it moves, as in Animation.Clip(Hero, \"walk\").");
            }

            if (!NamesTag(symbol))
                throw new Portable2DError(argument.Span, $"{symbol.Name} lists the durations of its frames, which says nothing of the parts it moves; name a tag of an Aseprite file, as in Animation.Clip(Hero, \"walk\").");
            return [.. clips.Where(clip => clip.Symbol == symbol)];
        }

        void Play(Clip over, Clip under, SdkPluginSourceSpan at, bool known)
        {
            if (pairs.Contains((over, under))) return;
            pairs.Add((over, under));
            var hint = known ? "" : " A clip chosen while the game runs may be any of its sprite's; name both in each call to keep to those the game plays together.";
            if (Pair(over, under) is not { } pair)
            {
                if (known) analysis.Warn(at, $"Animation.Over: tag '{over.Tag.Name}' draws every part that '{under.Tag.Name}' does, so nothing of {under.Symbol.Name} shows; draw in it only the parts it moves, or use Animation.Frame({over.Symbol.Name}, tick).");
                return;
            }

            if (pair.Problem is { } problem) throw new Portable2DError(at, problem + hint);
            if (firsts.ContainsKey(pair)) return;
            var counts = sprites.Played.Where(each => each.Sprite == over.Sprite).Select(each => each.Over).Append(pair)
                .Select(each => (each.Over, each.Under, Count: Count(each.Over) * Count(each.Under))).ToArray();
            var total = over.File.Frames + counts.Sum(each => each.Count);
            if (total > Portable2DSprites.MostFrames)
            {
                throw new Portable2DError(at, $"{over.Sprite.Name} would have {total} frames, and a sprite has at most {Portable2DSprites.MostFrames}: {over.File.Frames} of '{over.File.File}' and "
                    + $"{string.Join(", ", counts.Select(each => $"{each.Count} of '{each.Over}' over '{each.Under}'"))}. Give the animations fewer drawings.{hint}");
            }

            firsts[pair] = total - counts[^1].Count;
            sprites.Played.Add((over.Sprite, pair));
            analysis.DeclareFact(Portable2DPlugin.AnimationOverFactId, firsts[pair], at, [over.Symbol, under.Symbol]);

            int Count(string tag) => over.File.Tags.Single(each => each.Name == tag).Count;
        }
    }
}
