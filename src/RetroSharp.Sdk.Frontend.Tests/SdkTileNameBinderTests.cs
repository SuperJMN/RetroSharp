namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkTileNameBinderTests
{
    // A [tile_name] argument names a tile by a string: the program numbers the names in the order the source first
    // writes them, wherever the functions that write them stand (the parser lists a struct's methods first), and each
    // call takes its name's number.
    [Fact]
    public void Tile_names_are_numbered_in_the_order_the_source_first_writes_them()
    {
        var text = """
            static class Scene { static bool SetTile(i16 x, i16 y, [tile_name] i16 tile) => true; }
            void Later() { Scene.SetTile(0, 0, "sky"); }
            void Main() { Scene.SetTile(0, 0, "wall"); Scene.SetTile(8, 0, "sky"); Scene.SetTile(0, 8, "wall"); }
            static class Doors { static void Open() { Scene.SetTile(0, 0, "door"); } }
            """;
        var binding = LanguageFrontend.Bind(new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value);

        var bound = SdkTileNameBinder.Bind(LanguageFrontend.LowerAggregates(binding), binding);

        Assert.Equal(["sky", "wall", "door"], bound.Names.Select(name => name.Name));
        Assert.Equal(
            [text.IndexOf("\"sky\"", StringComparison.Ordinal), text.IndexOf("\"wall\"", StringComparison.Ordinal), text.IndexOf("\"door\"", StringComparison.Ordinal)],
            bound.Names.Select(name => name.Use.Start));
        Assert.Equal(["0"], TileArguments(bound.Program, "Later"));
        Assert.Equal(["1", "0", "1"], TileArguments(bound.Program, "Main"));
        Assert.Equal(["2"], TileArguments(bound.Program, "Doors::Open"));
    }

    // The composed source follows the manifest's sources, not the files' names: the names of "z_main.rcs", composed
    // first, are numbered before those of "a_extra.rcs".
    [Fact]
    public void Tile_names_are_numbered_in_the_order_the_project_composes_its_files()
    {
        var main = new SourceFile("z_main.rcs", "// the offset of \"sky\" in its file is the greater\nvoid Main() { Scene.SetTile(0, 0, \"sky\"); }\n");
        var extra = new SourceFile("a_extra.rcs", "void Extra() { Scene.SetTile(0, 0, \"switch-on\"); }\n");
        var composed = "static class Scene { static bool SetTile(i16 x, i16 y, [tile_name] i16 tile) => true; }\n" + main.Text + extra.Text;
        var mainStart = composed.IndexOf(main.Text, StringComparison.Ordinal);
        var extraStart = composed.IndexOf(extra.Text, StringComparison.Ordinal);
        var program = new RetroSharpParser().Parse(
            new SourceFile("", composed) { IsVirtual = true },
            (start, length) => start >= extraStart ? new SourceSpan(extra, start - extraStart, length)
                : start >= mainStart ? new SourceSpan(main, start - mainStart, length)
                : default).Value;
        var binding = LanguageFrontend.Bind(program);

        var bound = SdkTileNameBinder.Bind(LanguageFrontend.LowerAggregates(binding), binding, [main, extra]);

        Assert.Equal(["sky", "switch-on"], bound.Names.Select(name => name.Name));
        Assert.Equal(["0"], TileArguments(bound.Program, "Main"));
        Assert.Equal(["1"], TileArguments(bound.Program, "Extra"));
    }

    // A named argument names its tile as a positional one does, and keeps its name.
    [Fact]
    public void A_named_tile_argument_takes_its_name_s_number()
    {
        var text = """
            static class Scene { static bool SetTile(i16 x, i16 y, [tile_name] i16 tile) => true; }
            void Main() { Scene.SetTile(0, 0, tile: "sky"); }
            """;
        var binding = LanguageFrontend.Bind(new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value);

        var bound = SdkTileNameBinder.Bind(LanguageFrontend.LowerAggregates(binding), binding);

        var call = (FunctionCall)((ExpressionStatementSyntax)bound.Program.Functions.Single(function => function.Name == "Main").Block.Statements[0]).Expression;
        var named = Assert.IsType<NamedArgumentSyntax>(call.Parameters.ElementAt(2));
        Assert.Equal("tile", named.Name);
        Assert.Equal("0", Convert.ToString(Assert.IsType<ConstantSyntax>(named.Expression).Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    private static IEnumerable<string?> TileArguments(ProgramSyntax program, string function) =>
        program.Functions.Single(candidate => candidate.Name == function).Block.Statements
            .OfType<ExpressionStatementSyntax>()
            .Select(statement => Convert.ToString(Assert.IsType<ConstantSyntax>(((FunctionCall)statement.Expression).Parameters.ElementAt(2)).Value, System.Globalization.CultureInfo.InvariantCulture));
}
