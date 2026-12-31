namespace RetroSharp.Art.Tests;

using System.Text.Json.Nodes;
using RetroSharp.Core.Imaging;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.TestSupport.TestAseprite;

/// <summary>What <c>retrosharp-art</c> answers about small art files, through its own entry point: output, exit code and pictures.</summary>
public sealed class ArtToolTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("retrosharp-art").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    // help

    [Fact]
    public void Help_lists_every_section_that_info_can_give_alone()
    {
        var (code, help, error) = Run("help");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("Sections: files, tags, layers, frames, drawings, colors, points, variants.", help);
    }

    // info

    [Fact]
    public void Info_gives_the_canvas_and_the_box_of_its_slice_or_else_the_canvas()
    {
        var marked = Info(Still(8, 6).Slice("box", (0, 1, 2, 5, 3)));
        Assert.Equal("""{"width":8,"height":6}""", Text(marked["canvas"]));
        Assert.Equal("""{"x":1,"y":2,"width":5,"height":3,"from":"slice"}""", Text(marked["box"]));

        Assert.Equal("""{"x":0,"y":0,"width":8,"height":6,"from":"canvas"}""", Text(Info(Still(8, 6))["box"]));
    }

    [Theory]
    [InlineData(0, 0, "forward", "loop", "[1,2,3]", 125, 8, "1@0+3 2@3+3 3@6+2")]
    [InlineData(1, 1, "reverse", "once", "[3,2,1]", 125, 8, "3@0+2 2@2+3 1@5+3")]
    [InlineData(2, 0, "pingPong", "pingPong", "[1,2,3]", 175, 11, "1@0+3 2@3+3 3@6+2 2@8+3")]
    [InlineData(3, 2, "pingPongReverse", "pingPongOnce", "[3,2,1]", 175, 12, "3@0+2 2@2+3 1@5+3 2@8+3")]
    public void Info_gives_how_a_tag_plays_in_milliseconds_and_in_the_ticks_of_the_game(
        int direction, int repeat, string written, string plays, string frames, int milliseconds, int ticks, string drawings)
    {
        var tag = Info(Frames(50, 50, 25).Tag("walk", 0, 2, direction, repeat))["tags"]![0]!;

        Assert.Equal(("walk", written, repeat, plays), ((string)tag["name"]!, (string)tag["direction"]!, (int)tag["repeatCount"]!, (string)tag["plays"]!));
        Assert.Equal((frames, milliseconds, ticks), (Text(tag["frames"]), (int)tag["milliseconds"]!, (int)tag["ticks"]!));
        Assert.Equal(drawings, string.Join(' ', tag["drawings"]!.AsArray().Select(step => $"{step!["frame"]}@{step["fromTick"]}+{step["ticks"]}")));
    }

    [Fact]
    public void Info_gives_the_tree_of_layers_and_why_one_does_not_show()
    {
        var info = Info(Parts());

        Assert.Equal("body: visible, sword: visible, sword/short: visible, sword/long: hidden, sword/long/blade: hidden by its group, sketch: ignored: a reference layer",
            string.Join(", ", Flat(info["layers"]!)));

        static IEnumerable<string> Flat(JsonNode layers) => layers.AsArray().SelectMany(layer =>
            new[] { $"{layer!["path"]}: {layer["state"]}" }.Concat(layer["layers"] is { } inside ? Flat(inside) : []));
    }

    [Fact]
    public void Info_gives_the_drawing_of_each_cel_and_tells_one_that_moves_or_flips_from_another()
    {
        var info = Info(new TestAseprite(8, 8)
            .Layer("body").Layer("hidden", layerFlags: 0)
            .Slice("box", (0, 2, 1, 4, 4))
            // The same corner, with an empty border, moved, flipped each way and changed.
            .Frame(100, Cel.Of(0, 2, 1, "11", "10"), Cel.Of(1, 0, 0, "2"))
            .Frame(100, Cel.Of(0, 3, 1, "000", "011", "010") with { Order = 1 })
            .Frame(100, Cel.Of(0, 2, 1, "11", "01"))
            .Frame(100, Cel.Of(0, 2, 1, "10", "11"))
            .Frame(100, Cel.Of(0, 2, 1, "01", "11"))
            .Frame(100, Cel.Of(0, 2, 1, "11", "20"))
            .Frame(100, Cel.Of(0, 2, 1, "00", "00")));

        Assert.Equal(
            [
                """{"layer":"body","drawing":1,"x":0,"y":0,"width":2,"height":2} {"layer":"hidden","drawing":2,"x":-2,"y":-1,"width":1,"height":1,"hidden":true}""",
                """{"layer":"body","drawing":1,"x":2,"y":1,"width":2,"height":2,"order":1}""",
                """{"layer":"body","drawing":1,"flip":"x","x":0,"y":0,"width":2,"height":2}""",
                """{"layer":"body","drawing":1,"flip":"y","x":0,"y":0,"width":2,"height":2}""",
                """{"layer":"body","drawing":1,"flip":"xy","x":0,"y":0,"width":2,"height":2}""",
                """{"layer":"body","drawing":3,"x":0,"y":0,"width":2,"height":2}""",
                "",
            ],
            info["frames"]!.AsArray().Select(frame => string.Join(' ', frame!["cels"]!.AsArray().Select(Text))));
        Assert.Equal("""{"drawing":1,"width":2,"height":2,"uses":[{"layer":"body","frames":[1,2,3,4,5]}]}""", Text(info["drawings"]![0]));
    }

    [Theory]
    [InlineData("", "#ffffff 5, #757575 3")]
    [InlineData("--frame 2", "#ffffff 2")]
    [InlineData("--tag blink", "#ffffff 2")]
    [InlineData("--layer front", "#757575 3")]
    public void Info_counts_the_colors_of_the_file_or_of_what_the_filters_choose(string filters, string colors)
    {
        Write("hero", new TestAseprite(4, 2).Layer("back").Layer("front")
            .Frame(100, Cel.Of(0, 0, 0, "111", "111"), Cel.Of(1, 0, 0, "222"))
            .Frame(100, Cel.Of(0, 0, 0, "11"))
            .Tag("blink", 1, 1));

        var info = Answer(0, $"info hero.aseprite {filters}");

        Assert.Equal(colors, string.Join(", ", info["colors"]!.AsArray().Select(color => $"{color!["color"]} {color["pixels"]}")));
    }

    [Fact]
    public void Info_gives_the_file_each_console_reads_and_what_each_file_holds()
    {
        Write("hero", Frames(100, 100).Tag("walk", 0, 1));
        Write("hero.sms", Frames(50, 50, 50, 50).Tag("walk", 0, 3));

        foreach (var named in new[] { "hero.aseprite", "hero.sms.aseprite" })
        {
            var files = Answer(0, $"info {named}")["files"]!.AsArray();
            Assert.Equal(
                ["""hero.aseprite ["gb","nes","md"] 2 [{"name":"walk","frames":2,"milliseconds":200}]""", """hero.sms.aseprite ["sms","gg"] 4 [{"name":"walk","frames":4,"milliseconds":200}]"""],
                files.Select(file => $"{file!["file"]} {Text(file["consoles"])} {file["frames"]} {Text(file["tags"])}"));
        }

        var console = Answer(0, "info hero.aseprite --console gg");
        Assert.Equal("hero.sms.aseprite", (string)console["file"]!);
        Assert.Contains("retrodebug", (string)console["consoleColors"]!);
    }

    [Fact]
    public void Info_gives_the_place_of_each_point_from_the_box_and_counts_none_as_a_drawing()
    {
        Write("hero", Points().Slice("box", (0, 2, 1, 4, 4)).Tag("walk", 1, 2));

        var info = Answer(0, "info hero.aseprite");

        Assert.Equal(
            [
                """{"name":"hand","frames":[{"frame":1,"x":3,"y":1},{"frame":2,"x":-2,"y":-1},{"frame":3,"x":0,"y":0}]}""",
                """{"name":"feet/left","frames":[{"frame":1,"x":0,"y":5},{"frame":2,"x":1,"y":5},{"frame":3,"x":1,"y":5}]}""",
            ],
            info["points"]!.AsArray().Select(Text));
        Assert.Equal("body: visible, points: never drawn: it marks points", string.Join(", ", info["layers"]!.AsArray().Select(layer => $"{layer!["path"]}: {layer["state"]}")));
        Assert.Equal(["body"], info["drawings"]!.AsArray().SelectMany(drawing => drawing!["uses"]!.AsArray()).Select(use => (string)use!["layer"]!).Distinct());
        Assert.Equal("""[{"name":"hand","frames":[{"frame":2,"x":-2,"y":-1},{"frame":3,"x":0,"y":0}]}]""",
            Text(Answer(0, "info hero.aseprite --tag walk --layer points/hand --only points")["points"]));
    }

    [Fact]
    public void Info_keeps_only_what_the_filters_and_sections_ask_for()
    {
        Write("hero", Parts().Tag("walk", 0, 1).Tag("rest", 2, 2));

        var info = Answer(0, "info hero.aseprite --tag walk --layer sword/long --only tags,layers,frames");

        Assert.Equal(["file", "canvas", "box", "frameCount", "tags", "layers", "frames"], info.Select(property => property.Key));
        Assert.Equal("walk", (string)Assert.Single(info["tags"]!.AsArray())!["name"]!);
        Assert.Equal("""["sword/long"]""", Text(new JsonArray([.. info["layers"]![0]!["layers"]!.AsArray().Select(layer => (JsonNode)(string)layer!["path"]!)])));
        Assert.Equal(["1 sword/long/blade", "2 "], info["frames"]!.AsArray().Select(frame => $"{frame!["frame"]} {string.Join(',', frame["cels"]!.AsArray().Select(cel => cel!["layer"]))}"));
    }

    [Fact]
    public void Info_gives_the_problems_of_a_hidden_layer_only_when_it_is_chosen()
    {
        Write("hero", new TestAseprite(4, 2, flags: 3).Layer("only").Layer("glow", layerFlags: 0, type: 1, blend: 3).Layer("inside", level: 1).Frame(100, Cel.Of(0, 0, 0, "1"), Cel.Of(2, 0, 0, "2")));

        Assert.Null(Answer(0, "info hero.aseprite")["problems"]);
        Assert.Equal("blend", (string)Assert.Single(Answer(0, "info hero.aseprite --layer glow/inside")["problems"]!.AsArray())!["rule"]!);
    }

    // check

    [Fact]
    public void Check_lists_every_problem_of_every_file_with_its_place_and_values()
    {
        Write("hero", new TestAseprite(8, 8).Layer("arm", type: 1).Layer("glow", level: 1, blend: 3, opacity: 80).Layer("only")
            .Slice("box", (0, 4, 0, 5, 8))
            .Frame(100, Cel.Of(2, 0, 0, "1")).Frame(5, Cel.Of(2, 0, 0, "1") with { Opacity = 90 })
            .Tag("walk", 0, 1).Tag("spin", 0, 0, repeat: 3).Tag("run", 0, 0));
        Write("hero.md", Frames(100, 6).Tag("walk", 0, 1).Tag("spin", 0, 0));
        File.WriteAllBytes(Path.Combine(directory, "hero.nes.aseprite"), [1, 2, 3]);

        var check = Answer(1, "check hero.aseprite");

        Assert.False((bool)check["ok"]!);
        Assert.Equal(
            [
                """{"rule":"broken-file","file":"hero.nes.aseprite"}""",
                """{"rule":"blend","file":"hero.aseprite","layer":"arm/glow","values":{"blend":3}}""",
                """{"rule":"opacity","file":"hero.aseprite","layer":"arm/glow","values":{"opacity":80}}""",
                """{"rule":"opacity","file":"hero.aseprite","frame":2,"layer":"only","values":{"opacity":90}}""",
                """{"rule":"box-outside","file":"hero.aseprite","values":{"x":4,"y":0,"width":5,"height":8}}""",
                """{"rule":"tag-repeat","file":"hero.aseprite","tag":"spin","values":{"repeats":3}}""",
                """{"rule":"frame-too-short","file":"hero.aseprite","tag":"walk","frame":2,"values":{"milliseconds":5}}""",
                """{"rule":"frame-too-short","file":"hero.md.aseprite","tag":"walk","frame":2,"values":{"milliseconds":6}}""",
                """{"rule":"tag-duration-differs","file":"hero.md.aseprite","tag":"walk","values":{"other":"hero.aseprite","milliseconds":106,"otherMilliseconds":105}}""",
                """{"rule":"tag-missing","file":"hero.md.aseprite","tag":"run","values":{"other":"hero.aseprite"}}""",
            ],
            check["problems"]!.AsArray().Select(problem =>
            {
                Assert.Contains((string)problem!["file"]!, (string)problem["message"]!);
                problem.AsObject().Remove("message");
                return Text(problem);
            }));
    }

    [Fact]
    public void Check_finds_each_frame_and_each_file_that_does_not_give_one_place_of_a_point()
    {
        Write("hero", new TestAseprite(8, 8).Layer("body").Layer("points", type: 1).Layer("hand", level: 1).Layer("foot", level: 1).Layer("foot", level: 1)
            .Frame(100, Cel.Of(2, 1, 1, "1"), Cel.Of(3, 1, 1, "1")).Frame(100, Cel.Of(2, 1, 1, "11"), Cel.Of(3, 1, 1, "1")).Frame(100, Cel.Of(2, 1, 1, "00"), Cel.Of(3, 1, 1, "1")));
        Write("hero.md", new TestAseprite(8, 8).Layer("points", type: 1).Layer("foot", level: 1).Frame(100, Cel.Of(1, 1, 1, "1")));

        Assert.Equal(
            [
                """{"rule":"point-size","file":"hero.aseprite","frame":2,"layer":"points/hand","values":{"pixels":2}} 'hero.aseprite': point 'hand' has 2 pixels in frame 2; leave only the one at its place in layer 'points/hand'.""",
                """{"rule":"point-missing","file":"hero.aseprite","frame":3,"layer":"points/hand"} 'hero.aseprite': point 'hand' is missing in frame 3; draw its pixel there in layer 'points/hand'.""",
                """{"rule":"point-only-in-other","file":"hero.md.aseprite","values":{"other":"hero.aseprite","point":"hand"}} 'hero.md.aseprite' and 'hero.aseprite' are files of one character, and point 'hand' is only in 'hero.aseprite': add layer 'points/hand' to 'hero.md.aseprite'.""",
                """{"rule":"point-repeated","file":"hero.aseprite","layer":"points/foot","values":{"count":2}} 'hero.aseprite': 2 layers are 'points/foot'; give each point a name of its own.""",
            ],
            Listed(Answer(1, "check hero.aseprite")["problems"]!));
        // The point still has its place where the file gives one.
        Assert.Equal("""[{"frame":1,"x":1,"y":1},{"frame":2},{"frame":3}]""", Text(Answer(0, "info hero.aseprite --only points")["points"]![0]!["frames"]));
    }

    [Fact]
    public void Check_passes_a_character_a_build_can_show_whatever_its_hints()
    {
        Write("hero", Frames(100, 100).Tag("walk", 0, 1));
        Write("hero.md", Frames(50, 50, 100).Tag("walk", 0, 2));

        var check = Answer(0, "check hero.md.aseprite");

        Assert.Equal(("true", """["hero.aseprite","hero.md.aseprite"]""", 0), (Text(check["ok"]), Text(check["files"]), check["problems"]!.AsArray().Count));
        Assert.Equal(["no-box", "no-box"], check["hints"]!.AsArray().Select(hint => (string)hint!["rule"]!));
    }

    // A tag of a drawing at each place, such as "0 0 5": its row, 'x' for another drawing or '-' for none.
    [Theory]
    [InlineData("0 0 - 0", 0, "drawing-missing 3")]
    [InlineData("0 0 - -", 0, "")]
    [InlineData("- 0 - -", 0, "drawing-alone 2")]
    [InlineData("- 0 0 -", 0, "")]
    // The first step follows the last one, but not in an animation that plays once.
    [InlineData("- 0 0 0", 0, "drawing-missing 1")]
    [InlineData("- 0 0 0", 1, "")]
    [InlineData("0 3 3", 1, "jump 2")]
    [InlineData("0 2 2", 1, "")]
    [InlineData("0 x 3", 1, "")]
    [InlineData("0 1 2", 0, "loop-step 1")]
    [InlineData("0 1 0 1", 0, "")]
    [InlineData("0 1 2", 1, "")]
    public void Check_hints_at_what_changes_oddly_within_an_animation(string steps, int repeat, string hints)
    {
        var places = steps.Split(' ');
        var art = places.Aggregate(new TestAseprite(8, 8).Layer("body").Slice("box", (0, 0, 0, 8, 8)), (file, place) => file.Frame(100, place switch
        {
            "-" => [],
            "x" => [Cel.Of(0, 0, 0, "12")],
            _ => [Cel.Of(0, 0, int.Parse(place), "11")],
        }));
        Write("hero", art.Tag("walk", 0, places.Length - 1, repeat: repeat));

        var found = Answer(0, "check hero.aseprite")["hints"]!.AsArray();

        Assert.Equal(hints, string.Join(", ", found.Select(hint => $"{hint!["rule"]} {hint["frame"]}")));
        Assert.All(found, hint => Assert.Equal(("walk", "body"), ((string)hint!["tag"]!, (string)hint["layer"]!)));
    }

    [Theory]
    [InlineData(2, 2, "")]
    [InlineData(1, 5, """outside-box {"frames":[2],"left":1,"top":0,"right":0,"bottom":1}""")]
    [InlineData(-1, 2, """outside-box {"frames":[2],"left":3,"top":0,"right":0,"bottom":0}, cut {"frames":[2],"left":1,"top":0,"right":0,"bottom":0}""")]
    public void Check_hints_at_art_outside_the_box_or_cut_by_the_canvas(int x, int y, string hints)
    {
        Write("hero", new TestAseprite(8, 8).Layer("body").Slice("box", (0, 2, 2, 4, 4)).Frame(100, Cel.Of(0, 2, 2, "1111")).Frame(100, Cel.Of(0, x, y, "11", "11")));

        Assert.Equal(hints, string.Join(", ", Answer(0, "check hero.aseprite")["hints"]!.AsArray().Select(hint => $"{hint!["rule"]} {Text(hint["values"])}")));
    }

    [Fact]
    public void An_animation_that_plays_over_another_names_its_parts_and_hints_at_what_would_go_wrong()
    {
        // The walk lowers the head and the arm by two pixels and leaves the belt still. The blink draws the head and the wave
        // the arm and the belt, which have no point; the head, with one, would leave the canvas in the second drawing.
        Write("hero", new TestAseprite(4, 4).Layer("body").Layer("head").Layer("arm").Layer("belt").Layer("points", type: 1).Layer("head", level: 1)
            .Frame(100, Cel.Of(0, 0, 3, "1"), Cel.Of(1, 0, 0, "1"), Cel.Of(2, 3, 0, "1"), Cel.Of(3, 1, 3, "1"), Cel.Of(5, 0, 0, "1"))
            .Frame(100, Cel.Of(0, 0, 3, "1"), Cel.Of(1, 0, 2, "1"), Cel.Of(2, 3, 2, "1"), Cel.Of(3, 1, 3, "1"), Cel.Of(5, 0, 2, "1"))
            .Frame(100, Cel.Of(1, 0, 0, "1", "1", "1"), Cel.Of(5, 0, 0, "1"))
            .Frame(100, Cel.Of(2, 3, 0, "1"), Cel.Of(3, 1, 3, "1"), Cel.Of(5, 0, 0, "1"))
            .Tag("walk", 0, 1).Tag("blink", 2, 2).Tag("wave", 3, 3));

        Assert.Equal("""walk ["body","head","arm","belt"], blink ["head"], wave ["arm","belt"]""",
            string.Join(", ", Answer(0, "info hero.aseprite --only tags")["tags"]!.AsArray().Select(tag => $"{tag!["name"]} {Text(tag["parts"])}")));
        Assert.Equal(
            [
                """{"rule":"part-cut","file":"hero.aseprite","tag":"blink","frame":3,"layer":"head"} 'hero.aseprite': tag 'blink' over 'walk' puts part 'head' past the canvas, frame 3 over frame 2; make the canvas larger.""",
                """{"rule":"part-unplaced","file":"hero.aseprite","tag":"wave","layer":"arm"} 'hero.aseprite': 'walk' moves part 'arm', which stays still when 'wave' plays over it; to keep it in place, mark it in each frame with a pixel in layer 'points/arm'.""",
            ],
            Listed(Answer(0, "check hero.aseprite")["hints"]!).Where(hint => hint.Contains("\"part-", StringComparison.Ordinal)));
    }

    // A sword of three variants: the long one has no drawing in frame 2 and nothing marks its tip there, and none has no layer.
    [Fact]
    public void The_variants_of_a_part_are_told_with_their_points_and_what_would_go_wrong_with_each()
    {
        TestAseprite Knight(int longFlags) => new TestAseprite(8, 4).Layer("body").Layer("sword", type: 1)
            .Layer("short", type: 1, level: 1).Layer("blade", level: 2).Layer("long", layerFlags: longFlags, type: 1, level: 1).Layer("blade", level: 2).Layer("none", layerFlags: 0, type: 1, level: 1)
            .Layer("points", type: 1).Layer("sword", type: 1, level: 1).Layer("tip", level: 2).Layer("long", type: 1, level: 2).Layer("tip", level: 3)
            .Slice("box", (0, 0, 0, 8, 4))
            .Frame(100, Cel.Of(0, 0, 0, "1"), Cel.Of(3, 1, 0, "2"), Cel.Of(5, 1, 0, "44"), Cel.Of(9, 1, 0, "1"), Cel.Of(11, 2, 0, "1"))
            .Frame(100, Cel.Of(0, 0, 0, "1"), Cel.Of(3, 1, 0, "2"), Cel.Of(9, 1, 0, "1"));
        Write("hero", Knight(0));

        var info = Answer(0, "info hero.aseprite");
        Assert.Equal(
            """[{"name":"sword/short","part":"sword","initial":true},{"name":"sword/long","part":"sword","initial":false},{"name":"sword/none","part":"sword","initial":false}]""",
            Text(info["variants"]));
        Assert.Equal(["sword/tip ", "sword/tip sword/long"], info["points"]!.AsArray().Select(point => $"{point!["name"]} {point["variant"]}"));

        var check = Answer(1, "check hero.aseprite");
        Assert.Equal(
            ["""{"rule":"point-missing","file":"hero.aseprite","frame":2,"layer":"points/sword/long/tip"} 'hero.aseprite': point 'sword/tip' is missing in frame 2; draw its pixel there in layer 'points/sword/long/tip'."""],
            Listed(check["problems"]!));
        Assert.Equal(
            ["""{"rule":"variant-missing","file":"hero.aseprite","layer":"sword/long","values":{"frames":[2]}} 'hero.aseprite': variant 'sword/long' has no drawing in 1 of 2 frames, where another of 'sword' has one."""],
            Listed(check["hints"]!));

        // Two that show at once are layers as any other, until a game asks for one.
        Write("hero", Knight(1));
        Assert.Equal("[]", Text(Answer(0, "info hero.aseprite")["variants"]));
        Assert.Equal(
            ["""{"rule":"variant-initial","file":"hero.aseprite","layer":"sword","values":{"visible":["sword/short","sword/long"]}} 'hero.aseprite': part 'sword' shows 2 of its variants, 'sword/short', 'sword/long'; leave visible only the one the character starts with."""],
            Listed(Answer(1, "check hero.aseprite")["hints"]!));
    }

    // Only the long sword draws in the hit, and over the walk it hangs lower than the canvas, which only a game that puts it on meets.
    [Fact]
    public void Check_hints_at_an_animation_over_another_that_a_hidden_variant_would_break()
    {
        Write("hero", new TestAseprite(4, 4).Layer("legs").Layer("sword", type: 1).Layer("short", type: 1, level: 1).Layer("blade", level: 2)
            .Layer("long", layerFlags: 0, type: 1, level: 1).Layer("blade", level: 2).Layer("points", type: 1).Layer("sword", level: 1)
            .Frame(100, Cel.Of(0, 0, 3, "1"), Cel.Of(3, 0, 1, "2"), Cel.Of(5, 0, 1, "2"), Cel.Of(7, 0, 1, "1"))
            .Frame(100, Cel.Of(5, 0, 0, "2", "2", "2", "2"), Cel.Of(7, 0, 0, "1"))
            .Tag("walk", 0, 0).Tag("hit", 1, 1));

        Assert.Equal(["sword"], Answer(0, "info hero.aseprite --tag hit --only tags")["tags"]![0]!["parts"]!.AsArray().Select(part => (string)part!));
        Assert.Equal(
            ["""{"rule":"part-cut","file":"hero.aseprite","tag":"hit","frame":2,"layer":"sword"} 'hero.aseprite': tag 'hit' over 'walk' puts part 'sword' past the canvas, frame 2 over frame 1; make the canvas larger."""],
            Listed(Answer(0, "check hero.aseprite")["hints"]!).Where(hint => hint.Contains("\"part-", StringComparison.Ordinal)));
    }

    [Fact]
    public void Two_layers_of_one_path_are_a_hint_and_each_counts_its_own_drawings()
    {
        Write("hero", new TestAseprite(8, 8).Layer("arm").Layer("arm").Slice("box", (0, 0, 0, 8, 8)).Frame(100, Cel.Of(0, 0, 0, "1"), Cel.Of(1, 2, 0, "1")));

        var hint = Assert.Single(Answer(0, "check hero.aseprite")["hints"]!.AsArray())!;
        Assert.Equal(("layer-repeated", "arm"), ((string)hint["rule"]!, (string)hint["layer"]!));
        Assert.Equal("""[{"layer":"arm","frames":[1]},{"layer":"arm","frames":[1]}]""", Text(Answer(0, "info hero.aseprite")["drawings"]![0]!["uses"]));
        Assert.Contains("more than one layer 'arm'", Refusal(2, "info hero.aseprite --layer arm"));
    }

    // compare

    [Fact]
    public void Compare_finds_no_difference_when_only_the_layers_or_the_canvas_around_the_box_change()
    {
        Write("hero", new TestAseprite(4, 2).Layer("all").Frame(100, Cel.Of(0, 0, 0, "1122", "1100")).Frame(100, Cel.Of(0, 1, 0, "3")));
        Write("parts", new TestAseprite(8, 8).Layer("front").Layer("group", type: 1).Layer("back", level: 1).Slice("box", (0, 2, 3, 4, 2))
            .Frame(100, Cel.Of(0, 4, 3, "22"), Cel.Of(2, 2, 3, "11", "11")).Frame(100, Cel.Of(2, 3, 3, "3")));

        var same = Answer(0, "compare hero.aseprite parts.aseprite");

        Assert.Equal(("true", 2, "[]"), (Text(same["same"]), (int)same["compared"]!, Text(same["frames"])));
    }

    [Fact]
    public void Compare_says_which_frames_differ_and_where()
    {
        Write("hero", new TestAseprite(8, 4).Layer("all").Frame(100, Cel.Of(0, 0, 0, "1")).Frame(100, Cel.Of(0, 1, 1, "111", "111")).Tag("hit", 1, 1));
        Write("other", new TestAseprite(8, 4).Layer("all").Frame(100, Cel.Of(0, 0, 0, "1")).Frame(100, Cel.Of(0, 1, 1, "121", "110")).Frame(100).Tag("hit", 0, 0));

        var whole = Answer(1, "compare hero.aseprite other.aseprite");
        Assert.Equal("""[{"frame":2,"pixels":2,"x":2,"y":1,"width":2,"height":2}]""", Text(whole["frames"]));
        Assert.Equal(("[]", "[3]"), (Text(whole["onlyInFirst"]), Text(whole["onlyInSecond"])));

        // The same tag, whichever frames it holds in each.
        var hit = Answer(1, "compare hero.aseprite other.aseprite --tag hit");
        Assert.Equal("""[{"frame":2,"otherFrame":1,"pixels":7,"x":0,"y":0,"width":4,"height":3}]""", Text(hit["frames"]));
    }

    [Fact]
    public void Compare_finds_a_box_of_another_size_a_difference_even_with_the_same_picture()
    {
        Write("hero", Still(8, 8).Slice("box", (0, 0, 0, 4, 4)));
        Write("wide", Still(8, 8).Slice("box", (0, 0, 0, 5, 4)));

        Assert.Equal("[]", Text(Answer(1, "compare hero.aseprite wide.aseprite")["frames"]));
    }

    // draw

    [Fact]
    public void A_sheet_shows_each_frame_of_a_tag_with_its_number_and_the_pixels_of_the_art()
    {
        Write("hero", new TestAseprite(4, 2).Layer("only")
            .Frame(100).Frame(100, Cel.Of(0, 0, 0, "1203", "0010")).Frame(100, Cel.Of(0, 0, 0, "4444", "2222")).Tag("walk", 1, 2, direction: 1));

        var drawn = Answer(0, "draw hero.aseprite --tag walk --scale 3 --background #010203 --out sheet.png");

        var sheet = Png("sheet.png");
        Assert.Equal((sheet.Width, sheet.Height), ((int)drawn["width"]!, (int)drawn["height"]!));
        var cells = drawn["frames"]!.AsArray();
        Assert.Equal([3, 2], cells.Select(cell => (int)cell!["frame"]!));
        Assert.Equal(["4444/2222", "12.3/..1."], cells.Select(cell => Art(sheet, 4, 2, 3, (int)cell!["x"]!, (int)cell["y"]!)));
        // The number over each cell, whose strokes are two pixels wide.
        Assert.Equal(["###/..#/###/..#/###", "###/..#/###/#../###"], cells.Select(cell => Digit(sheet, (int)cell!["x"]!, (int)cell["y"]! - 14)));
    }

    [Theory]
    [InlineData("", "12../....")]
    [InlineData("--layer sword/long", ".3../....")]
    [InlineData("--layer sword", ".2../....")]
    [InlineData("--layer body --layer sword/long", "13../....")]
    public void One_frame_alone_shows_the_layers_asked_for_even_when_they_are_hidden(string layers, string art)
    {
        Write("hero", Parts());

        Answer(0, $"draw hero.aseprite --frame 1 {layers} --scale 2 --background none --out one.png");

        var picture = Png("one.png");
        Assert.Equal((8, 4, art), (picture.Width, picture.Height, Art(picture, 4, 2, 2, 0, 0)));
        // The end of every PNG, with the checksum other readers ask for.
        Assert.Equal([0, 0, 0, 0, .. "IEND"u8, 0xAE, 0x42, 0x60, 0x82], File.ReadAllBytes(Path.Combine(directory, "one.png"))[^12..]);
    }

    [Fact]
    public void The_box_is_outlined_when_asked()
    {
        Write("hero", Still(4, 4).Slice("box", (0, 1, 1, 2, 3)));

        Answer(0, "draw hero.aseprite --frame 1 --box --background none --out box.png");

        var picture = Png("box.png");
        var outlined = Enumerable.Range(0, 16 * 16).Where(at => picture.RgbaPixels.AsSpan(at * 4, 4).SequenceEqual<byte>([255, 0, 255, 255])).Select(at => (X: at % 16, Y: at / 16)).ToArray();
        Assert.Equal(((4, 4), (11, 15), 36), (outlined[0], outlined[^1], outlined.Length));
    }

    [Fact]
    public void The_points_are_marked_when_asked_each_in_the_color_the_answer_gives()
    {
        Write("hero", Points().Slice("box", (0, 2, 1, 4, 4)));

        var plain = Answer(0, "draw hero.aseprite --frame 1 --scale 2 --background none --out plain.png");
        var drawn = Answer(0, "draw hero.aseprite --points --frame 1 --scale 2 --background none --out points.png");

        Assert.Null(plain["points"]);
        Assert.Equal("""[{"name":"hand","color":"#00ffff"},{"name":"feet/left","color":"#ff8000"}]""", Text(drawn["points"]));
        var (before, after) = (Png("plain.png"), Png("points.png"));
        Assert.Equal(
            [(4, 12, (255, 128, 0)), (5, 12, (255, 128, 0)), (4, 13, (255, 128, 0)), (5, 13, (255, 128, 0)), (10, 4, (0, 255, 255)), (11, 4, (0, 255, 255)), (10, 5, (0, 255, 255)), (11, 5, (0, 255, 255))],
            (from y in Enumerable.Range(0, 16) from x in Enumerable.Range(0, 16) where ColorAt(before, x, y) != ColorAt(after, x, y) select (x, y, ((byte, byte, byte)?)ColorAt(after, x, y)))
                .OrderBy(pixel => pixel.x / 2).ThenBy(pixel => pixel.y).ThenBy(pixel => pixel.x).Select(pixel => (pixel.x, pixel.y, ((int, int, int))pixel.Item3!.Value)));
    }

    [Theory]
    [InlineData("", true, "1:50 2:30 4:50")]
    [InlineData("--from-tick 4 --ticks 9", false, "2:20 4:50 1:50 2:30")]
    public void An_animation_plays_as_in_the_game_at_its_pace_from_any_tick(string stretch, bool loops, string shown)
    {
        // 3 ticks, 2 and 3: in hundredths of a second, 5, 3 and 5 of 13.
        Write("hero", new TestAseprite(3, 2).Layer("only")
            .Frame(50, Cel.Of(0, 0, 0, "1")).Frame(33, Cel.Of(0, 0, 0, "222", "333")).Frame(50, Cel.Of(0, 0, 0, "4")).Tag("walk", 0, 2));

        var drawn = Answer(0, $"draw hero.aseprite --tag walk --scale 2 --background none --out walk.gif {stretch}");

        var (repeats, frames) = TestGif.Read(File.ReadAllBytes(Path.Combine(directory, "walk.gif")));
        Assert.Equal((loops, loops), (repeats, (bool)drawn["loops"]!));
        Assert.Equal(shown, string.Join(' ', frames.Select(frame => $"{Art(frame.Picture, 3, 2, 2, 0, 0) switch { "1../..." => "1", "222/333" => "2", "4../..." => "4", var other => other }}:{frame.Milliseconds}")));
    }

    // Noise fills the table of codes of the format, which then starts again.
    [Fact]
    public void An_animation_keeps_every_pixel_of_a_large_picture()
    {
        var random = new Random(1);
        var pixels = Enumerable.Range(0, 200 * 200).Select(_ => (byte)random.Next(5)).ToArray();
        Write("noise", new TestAseprite(200, 200).Layer("only").Frame(100, new Cel(0, 0, 0, 200, 200, pixels)).Tag("all", 0, 0));

        Answer(0, "draw noise.aseprite --tag all --scale 1 --background none --out noise.gif");
        Answer(0, "draw noise.aseprite --frame 1 --scale 1 --background none --out noise.png");

        var frame = Assert.Single(TestGif.Read(File.ReadAllBytes(Path.Combine(directory, "noise.gif"))).Frames);
        Assert.True(frame.Tables > 1, "The noise no longer fills the table of codes: enlarge it.");
        Assert.Equal(Art(Png("noise.png"), 200, 200, 1, 0, 0), Art(frame.Picture, 200, 200, 1, 0, 0));
    }

    // Exit codes

    [Theory]
    [InlineData("draw hero.aseprite --frame 1 --out x.png")]
    [InlineData("draw hero.aseprite --tag rest --out x.gif")]
    [InlineData("compare hero.aseprite hero.aseprite --frame 1")]
    public void A_problem_in_a_frame_the_command_leaves_out_does_not_stop_it(string command)
    {
        Write("hero", Still(8, 8).Frame(100, Cel.Of(0, 0, 0, "1") with { Opacity = 90 }).Tag("rest", 0, 0));

        Answer(0, command);
        Assert.Contains("opacity of 90 in frame 2", Refusal(1, command.Replace("--frame 1", "--frame 2").Replace("--tag rest --out x.gif", "--out x.png")));
    }

    [Theory]
    [InlineData("draw glow.aseprite --out x.png", "layer 'glow' has a blend mode other than Normal")]
    [InlineData("compare glow.aseprite glow.aseprite", "layer 'glow' has a blend mode other than Normal")]
    [InlineData("draw long.aseprite --tag walk --out x.gif", "lasts 300 ticks")]
    [InlineData("draw long.aseprite --tag spin --out x.png", "repeats 3 times")]
    [InlineData("info broken.aseprite", "is not a whole Aseprite file")]
    public void A_command_stops_at_a_problem_that_makes_its_answer_wrong(string command, string message)
    {
        Write("glow", new TestAseprite(8, 8).Layer("glow", blend: 3).Frame(100));
        Write("long", Frames(5000).Tag("walk", 0, 0).Tag("spin", 0, 0, repeat: 3));
        File.WriteAllBytes(Path.Combine(directory, "broken.aseprite"), [1, 2, 3]);

        Assert.Contains(message, Refusal(1, command));
        Assert.Empty(Directory.GetFiles(directory, "x.*"));
    }

    [Theory]
    [InlineData("paint hero.aseprite", "no command 'paint'")]
    [InlineData("info", "takes 1 file")]
    [InlineData("info gone.aseprite", "no file")]
    [InlineData("info hero.png", "not an .aseprite file")]
    [InlineData("info hero.aseprite --out x.png", "no option '--out'")]
    [InlineData("info hero.aseprite --tag", "needs a value")]
    [InlineData("info hero.aseprite --tag a --tag b", "given twice")]
    [InlineData("info hero.aseprite --tag run", "its tags are 'walk'")]
    [InlineData("info hero.aseprite --frame 3", "frame 3 is not in")]
    [InlineData("info hero.aseprite --tag walk --frame 2", "frame 2 is not in tag 'walk'")]
    [InlineData("info hero.aseprite --layer head", "its layers are 'only'")]
    [InlineData("info hero.aseprite --console snes", "the consoles are gb, nes, sms, gg, md")]
    [InlineData("info hero.gb.aseprite --console nes", "no file of 'hero.gb.aseprite' is for the console 'nes'", "hero.gb")]
    [InlineData("info hero.aseprite --only sounds", "the sections are")]
    [InlineData("draw hero.aseprite", "needs --out")]
    [InlineData("draw hero.aseprite --out x.bmp", "neither a .png nor a .gif")]
    [InlineData("draw hero.aseprite --out x.gif", "name it with --tag")]
    [InlineData("draw hero.aseprite --out x.png --scale 0", "from 1 to 32")]
    [InlineData("draw hero.aseprite --tag walk --out x.gif --ticks 36001", "from 1 to 36000")]
    [InlineData("draw hero.aseprite --tag walk --out x.gif --from-tick 36001", "from 0 to 36000")]
    [InlineData("draw hero.aseprite --out x.png --background red", "#rrggbb, checker or none")]
    [InlineData("draw hero.aseprite --out gone/x.png", "gone")]
    public void A_command_that_cannot_run_says_what_it_takes(string command, string message, string file = "hero")
    {
        Write(file, Frames(100, 100).Tag("walk", 0, 0));

        Assert.Contains(message, Refusal(2, command));
    }

    private static TestAseprite Still(int width, int height) => new TestAseprite(width, height).Layer("only").Frame(100, Cel.Of(0, 0, 0, "1"));

    private static TestAseprite Frames(params int[] durations) =>
        durations.Aggregate(new TestAseprite(8, 8).Layer("only"), (art, milliseconds) => art.Frame(milliseconds, Cel.Of(0, 0, 0, "1")));

    // A body with a point that moves over three frames, past the box in one, and another inside a group of its own.
    private static TestAseprite Points() => new TestAseprite(8, 8)
        .Layer("body").Layer("points", type: 1).Layer("hand", level: 1).Layer("feet", layerFlags: 0, type: 1, level: 1).Layer("left", level: 2)
        .Frame(100, Cel.Of(0, 2, 1, "11"), Cel.Of(2, 5, 2, "1"), Cel.Of(4, 2, 6, "2"))
        .Frame(100, Cel.Of(0, 2, 1, "11"), Cel.Of(2, 0, 0, "1"), Cel.Of(4, 3, 6, "2"))
        .Frame(100, Cel.Of(0, 2, 1, "11"), Cel.Of(2, 0, 0, "000", "001"), Cel.Of(4, 3, 6, "2"));

    // A body and a sword with two variants, the long one hidden, over three frames.
    private static TestAseprite Parts() => new TestAseprite(4, 2)
        .Layer("body").Layer("sword", type: 1).Layer("short", level: 1).Layer("long", layerFlags: 0, type: 1, level: 1).Layer("blade", level: 2).Layer("sketch", layerFlags: 65)
        .Frame(100, Cel.Of(0, 0, 0, "1"), Cel.Of(2, 1, 0, "2"), Cel.Of(4, 1, 0, "3"), Cel.Of(5, 0, 0, "4444", "4444"))
        .Frame(100, Cel.Of(0, 0, 0, "1")).Frame(100, Cel.Of(0, 0, 0, "1"));

    private void Write(string name, TestAseprite art) => art.Write(directory, $"{name}.aseprite");

    private JsonObject Info(TestAseprite art)
    {
        Write("hero", art);
        return Answer(0, "info hero.aseprite");
    }

    private JsonObject Answer(int exitCode, string command)
    {
        var (code, output, error) = Run(command);
        Assert.Equal((exitCode, ""), (code, error));
        return JsonNode.Parse(output)!.AsObject();
    }

    private string Refusal(int exitCode, string command)
    {
        var (code, output, error) = Run(command);
        Assert.Equal((exitCode, ""), (code, output));
        return error;
    }

    // The words of a command, with its files in the test's directory.
    private (int Code, string Output, string Error) Run(string command)
    {
        using StringWriter output = new(), error = new();
        string[] files = [".aseprite", ".png", ".gif", ".bmp"];
        var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => files.Contains(Path.GetExtension(word)) ? Path.Combine(directory, word) : word);
        var code = Program.Run([.. words], output, error);
        return (code, output.ToString(), error.ToString());
    }

    // Each problem or hint as its data and then its message.
    private static IEnumerable<string> Listed(JsonNode problems) => problems.AsArray().Select(problem =>
    {
        var message = (string)problem!["message"]!;
        problem.AsObject().Remove("message");
        return $"{Text(problem)} {message}";
    });

    private static string Text(JsonNode? node) => node!.ToJsonString();

    private PngImage Png(string name) => PngImage.Read(Path.Combine(directory, name));

    // The art a picture shows at a place, as rows of the test palette's indices, '.' for what is no color of it. Every
    // pixel of a scaled one is the same.
    private static string Art(PngImage picture, int width, int height, int scale, int left, int top) =>
        string.Join('/', Enumerable.Range(0, height).Select(y => string.Concat(Enumerable.Range(0, width).Select(x =>
        {
            var colors = Enumerable.Range(0, scale * scale).Select(at => ColorAt(picture, left + (x * scale) + (at % scale), top + (y * scale) + (at / scale))).Distinct();
            var index = Array.IndexOf([.. Palette.Select(color => ((byte, byte, byte)?)(color.R, color.G, color.B))], Assert.Single(colors));
            return index < 0 ? "." : $"{index}";
        }))));

    private static string Digit(PngImage picture, int left, int top) =>
        string.Join('/', Enumerable.Range(0, 5).Select(y => string.Concat(Enumerable.Range(0, 3).Select(x => ColorAt(picture, left + (x * 2), top + (y * 2)) == (0, 0, 0) ? '#' : '.'))));

    private static (byte, byte, byte)? ColorAt(PngImage picture, int x, int y)
    {
        var pixel = picture.RgbaPixels.AsSpan(picture.PixelOffset(x, y), 4);
        return pixel[3] == 0 ? null : (pixel[0], pixel[1], pixel[2]);
    }
}
