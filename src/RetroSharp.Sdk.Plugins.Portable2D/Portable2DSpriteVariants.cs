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
    public static void Add(SdkPluginProgramAnalysis analysis, Portable2DSprites sprites)
    {
        var chosen = new List<(SdkPluginSymbol Sprite, Portable2DSprite Art, int Variant, SdkPluginSourceSpan At)>();
        var reporter = sprites.EachNamed("Sprite.Variant", "variant", "sword/long", art => art.Variants.Select(variant => variant.Name),
            name => $"A part has variants when its top-level group in an Aseprite file holds several groups, one visible and the others hidden: add '{name}', or the others beside it.", Take);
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

        void Take(SdkPluginSymbol sprite, Portable2DSprite art, int variant, SdkPluginSourceSpan at)
        {
            var problem = art.Variants[variant].Look.Problem ?? sprites.PlayedOf(sprite).Select(pair => pair.Variants[variant].Problem).FirstOrDefault(each => each is not null);
            if (problem is not null) throw new Portable2DError(at, problem);
            if (!chosen.Any(each => each.Sprite == sprite && each.Variant == variant)) chosen.Add((sprite, art, variant, at));
        }
    }
}
