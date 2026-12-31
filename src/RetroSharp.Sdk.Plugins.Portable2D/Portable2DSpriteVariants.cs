namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The variants the game puts on a character with <c>Sprite.Variant</c> (#353): the game analyzer finds the calls Main
/// reaches, numbers the frames that look different with the variants they name (<see cref="Portable2DSpriteLooks"/>),
/// declares them for the library to draw, and implements the call with a branch for each sprite and name, which the call's
/// constants select: a ROM table from each frame to the one that wears the variant. A sprite chosen at run time may be any
/// that has the variant.
/// </summary>
internal static class Portable2DSpriteVariants
{
    public static void Add(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main, Portable2DSprites sprites)
    {
        var edges = walk.Edges(main, live: true);
        var calls = edges.Where(edge => sdk.Find("Sprite.Variant").Contains(edge.Callee.Function)).ToArray();
        if (calls.Length == 0) return;

        var reporter = new Portable2DReporter(analysis, "Sprite.Variant");
        var chosen = new List<(SdkPluginSymbol Sprite, Portable2DSprite Art, int Variant, SdkPluginSourceSpan At)>();
        foreach (var arguments in calls.SelectMany(edge => walk.ResolveTogether(edge, 3, edges))
            .DistinctBy(arguments => (arguments[0].Symbol, arguments[1].Constant, arguments[1].Span, arguments[2].Span)))
        {
            reporter.Guard(() => Call(arguments[0], arguments[1], arguments[2]));
        }

        if (reporter.Reported || chosen.Count == 0) return;
        foreach (var sprite in chosen.GroupBy(each => each.Sprite))
        {
            reporter.Guard(() => Wear(sprite.Key, sprite.First().Art, sprite.Last().At, sprite.Select(each => each.Variant)));
        }

        if (reporter.Reported) return;
        var wide = sprites.Wide() is not null;
        var columns = new Portable2DRomColumns(analysis.DeclareRomTable);
        var body = new StringBuilder();
        foreach (var (index, (sprite, art, variant, _)) in chosen.Index())
        {
            body.AppendLine($"    if (sprite == {sprite.GlobalName} && name == {Portable2DRomColumns.Literal(art.Variants[variant].Name)}) {{");
            var frames = sprites.Looks[sprite].Wearing(variant);
            if (!frames.SequenceEqual(Enumerable.Range(0, frames.Length)))
            {
                // A frame past the last, which a draw does not show, stays as it is.
                if (wide || frames.Length < Portable2DSprites.ByteFrames) body.AppendLine($"        if (({(wide ? "u16" : "u8")})frame >= {frames.Length}) {{ return frame; }}");
                var row = frames.Length > Portable2DSprites.ByteFrames
                    ? columns.Frames($"__rs_variant_{index}", frames, signed: false, "frame", "low", "high")
                    : columns.Byte($"__rs_variant_{index}", frames, "(u8)frame", "row", declare: true);
                body.AppendLine($"        {row.Statements}return {row.Expression};");
            }

            body.AppendLine("    }");
        }

        analysis.AddSource("variants", $"SpriteFrame __rs_sprite_Variant({Portable2DSprites.SpriteType} sprite, string name, SpriteFrame frame)\n{{\n{body}    return frame;\n}}\n");

        void Wear(SdkPluginSymbol sprite, Portable2DSprite art, SdkPluginSourceSpan at, IEnumerable<int> variants)
        {
            var looks = sprites.Looks[sprite] = new Portable2DSpriteLooks(at, sprite, art, sprites.PlayedOf(sprite), variants);
            foreach (var (frame, worn) in looks.Added)
            {
                analysis.DeclareFact(Portable2DPlugin.SpriteLookFactId, frame, at, [sprite]);
                foreach (var variant in worn) analysis.DeclareFact(Portable2DPlugin.SpriteWornFactId, variant, at, [sprite]);
            }
        }

        void Call(SdkPluginArgument sprite, SdkPluginArgument named, SdkPluginArgument frame)
        {
            if (named.Constant is not string name)
                throw new Portable2DError(named.Span, "the name of a variant is a constant string, such as \"sword/long\"; to choose between variants while the game runs, choose between calls.");
            if (sprite.Symbol is { Kind: SdkPluginSymbolKind.Global } declared)
            {
                if (sprites.Read(declared) is not { } art) return;
                if (Find(art, name) is not { } variant)
                {
                    throw new Portable2DError(named.Span, art.Variants.Count == 0
                        ? $"'{art.File}' has no variant '{name}', nor any other. A part has variants when its top-level group in an Aseprite file holds several groups, one visible and the others hidden: add '{name}', or the others beside it."
                        : $"'{art.File}' has no variant '{name}'; it has {string.Join(", ", art.Variants.Select(each => $"'{each.Name}'"))}.");
                }

                Portable2DSprites.RequireFrame(art, frame);
                Take(declared, art, variant);
                return;
            }

            var declarations = sprites.Declared(Portable2DSprites.SpriteType).ToArray();
            var having = declarations
                .SelectMany(symbol => sprites.Read(symbol) is { } art && Find(art, name) is { } variant ? new[] { (symbol, art, variant) } : [])
                .ToArray();
            if (having.Length == 0 && declarations.All(symbol => sprites.Read(symbol) is not null))
                throw new Portable2DError(named.Span, $"no sprite declared at top level has a variant '{name}'.");
            foreach (var (symbol, art, variant) in having) Take(symbol, art, variant);

            void Take(SdkPluginSymbol symbol, Portable2DSprite art, int variant)
            {
                var problem = art.Variants[variant].Look.Problem ?? sprites.PlayedOf(symbol).Select(pair => pair.Variants[variant].Problem).FirstOrDefault(each => each is not null);
                if (problem is not null) throw new Portable2DError(named.Span, problem);
                if (!chosen.Any(each => each.Sprite == symbol && each.Variant == variant)) chosen.Add((symbol, art, variant, named.Span));
            }
        }

        static int? Find(Portable2DSprite art, string name) =>
            art.Variants.Index().Where(variant => variant.Item.Name == name).Select(variant => (int?)variant.Index).FirstOrDefault();
    }
}
