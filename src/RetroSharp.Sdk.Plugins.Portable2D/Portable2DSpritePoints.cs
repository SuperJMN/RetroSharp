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
    public static void Add(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main, Portable2DSprites sprites)
    {
        var edges = walk.Edges(main, live: true);
        var calls = edges.Where(edge => sdk.Find("Sprite.Point").Contains(edge.Callee.Function)).ToArray();
        if (calls.Length == 0) return;

        var reporter = new Portable2DReporter(analysis, "Sprite.Point");
        var read = new List<(SdkPluginSymbol Sprite, Portable2DSprite Art, Portable2DSpritePoint Point)>();
        foreach (var arguments in calls.SelectMany(edge => walk.ResolveTogether(edge, 3, edges))
            .DistinctBy(arguments => (arguments[0].Symbol, arguments[1].Constant, arguments[1].Span, arguments[2].Span)))
        {
            reporter.Guard(() => Call(arguments[0], arguments[1], arguments[2]));
        }

        if (reporter.Reported || read.Count == 0) return;
        var columns = new Portable2DRomColumns(analysis.DeclareRomTable);
        var body = new StringBuilder();
        foreach (var (index, (sprite, art, point)) in read.Index())
        {
            body.AppendLine($"    if (sprite == {sprite.GlobalName} && name == {Portable2DRomColumns.Literal(point.Name)}) {{");
            var after = sprites.PointsAfter(sprite, point.Name).ToArray();
            Axis("x", [.. point.X, .. after.SelectMany(pair => pair.X)], "flipX", art.Width);
            Axis("y", [.. point.Y, .. after.SelectMany(pair => pair.Y)], "flipY", art.Height);
            body.AppendLine("        return;").AppendLine("    }");

            void Axis(string axis, int[] places, string flip, int size)
            {
                var place = columns.Word($"__rs_point_{index}_{axis}", places[..Math.Min(places.Length, Portable2DSprites.MostFrames)], signed: true, "(u8)frame", $"{axis}0", $"{axis}1", declare: true);
                body.AppendLine($"        {place.Statements}if ({flip}) {{ point.{axis} = {size - 1} - {place.Expression}; }} else {{ point.{axis} = {place.Expression}; }}");
            }
        }

        analysis.AddSource("points", $"void __rs_sprite_Point(ref SpritePoint point, {Portable2DSprites.SpriteType} sprite, string name, SpriteFrame frame, bool flipX, bool flipY)\n{{\n{body}}}\n");

        void Call(SdkPluginArgument sprite, SdkPluginArgument named, SdkPluginArgument frame)
        {
            if (named.Constant is not string name)
                throw new Portable2DError(named.Span, "the name of a point is a constant string, such as \"hand\"; to choose between points while the game runs, choose between calls.");
            if (sprite.Symbol is { Kind: SdkPluginSymbolKind.Global } declared)
            {
                if (sprites.Read(declared) is not { } art) return;
                if (art.Points.FirstOrDefault(point => point.Name == name) is not { } point)
                {
                    throw new Portable2DError(named.Span, art.Points.Count == 0
                        ? $"'{art.File}' has no point '{name}', nor any other. A point is a layer of an Aseprite file inside its top-level group 'points', with one pixel in each frame: add 'points/{name}'."
                        : $"'{art.File}' has no point '{name}'; it has {string.Join(", ", art.Points.Select(each => $"'{each.Name}'"))}.");
                }

                if (frame.Constant is { } constant && Convert.ToInt64(constant, System.Globalization.CultureInfo.InvariantCulture) is var at && (at < 0 || at >= art.Frames))
                    throw new Portable2DError(frame.Span, $"'{art.File}' has no frame {at}; {(art.Frames == 1 ? "it has only frame 0." : $"its frames are 0 to {art.Frames - 1}.")}");
                Take(declared, art, point);
                return;
            }

            var declarations = sprites.Declared(Portable2DSprites.SpriteType).ToArray();
            var having = declarations
                .SelectMany(symbol => sprites.Read(symbol) is { } art && art.Points.FirstOrDefault(point => point.Name == name) is { } point ? new[] { (symbol, art, point) } : [])
                .ToArray();
            if (having.Length == 0 && declarations.All(symbol => sprites.Read(symbol) is not null))
                throw new Portable2DError(named.Span, $"no sprite declared at top level has a point '{name}'.");
            foreach (var (symbol, art, point) in having) Take(symbol, art, point);

            void Take(SdkPluginSymbol symbol, Portable2DSprite art, Portable2DSpritePoint point)
            {
                if (point.Problem is { } problem) throw new Portable2DError(named.Span, problem);
                if (!read.Any(each => each.Sprite == symbol && each.Point == point)) read.Add((symbol, art, point));
            }
        }
    }
}
