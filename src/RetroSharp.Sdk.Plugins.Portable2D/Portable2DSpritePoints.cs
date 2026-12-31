namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The points of a sprite's art that the game reads with <c>Sprite.Point</c> (#349): the game analyzer finds the calls Main
/// reaches, takes the places of each point from the library's reading of the sprite's file for the console being built, and
/// implements the call with a branch for each sprite and name, which the call's constants select. A coordinate is a ROM table
/// by frame, or a literal when it is the same in all of them. A sprite chosen at run time may be any that has the point.
/// </summary>
internal static class Portable2DSpritePoints
{
    public static void Add(SdkPluginProgramAnalysis analysis, Portable2DSprites sprites)
    {
        var read = new List<(SdkPluginSymbol Sprite, Portable2DSprite Art, Portable2DSpritePoint Point)>();
        var reporter = sprites.EachNamed("Sprite.Point", "point", "hand", art => art.Points.Select(point => point.Name),
            name => $"A point is a layer of an Aseprite file inside its top-level group 'points', with one pixel in each frame: add 'points/{name}'.", Take);
        if (reporter.Reported || read.Count == 0) return;
        var columns = new Portable2DRomColumns(analysis.DeclareRomTable);
        var body = new StringBuilder();
        foreach (var (index, (sprite, art, point)) in read.Index())
        {
            body.AppendLine($"    if (sprite == {sprite.GlobalName} && name == {Portable2DRomColumns.Literal(point.Name)}) {{");
            Axis("x", point.X, "flipX", art.Width);
            Axis("y", point.Y, "flipY", art.Height);
            body.AppendLine("        return;").AppendLine("    }");

            void Axis(string axis, int[] places, string flip, int size)
            {
                var place = columns.Frames($"__rs_point_{index}_{axis}", places, signed: true, "frame", $"{axis}0", $"{axis}1");
                body.AppendLine($"        {place.Statements}if ({flip}) {{ point.{axis} = {size - 1} - {place.Expression}; }} else {{ point.{axis} = {place.Expression}; }}");
            }
        }

        analysis.AddSource("points", $"void __rs_sprite_Point(ref SpritePoint point, {Portable2DSprites.SpriteType} sprite, string name, SpriteFrame frame, bool flipX, bool flipY)\n{{\n{body}}}\n");

        void Take(SdkPluginSymbol sprite, Portable2DSprite art, int index, SdkPluginSourceSpan at)
        {
            var name = art.Points[index].Name;
            if (read.Any(each => each.Sprite == sprite && each.Point.Name == name)) return;
            var places = sprites.Places(sprite, art, name);
            if (places.Problem is { } problem) throw new Portable2DError(at, problem);
            read.Add((sprite, art, places));
        }
    }
}
