namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.TestSupport.TestAseprite;

/// <summary>What a target receives of a sprite asset and of the clips of its tags when its file comes from Aseprite.</summary>
public sealed class SpriteArtTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("retrosharp-sprite-art").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    // Reading a file

    [Fact]
    public void A_frame_shows_its_visible_layers_from_back_to_front_with_the_drawings_cut_at_the_canvas()
    {
        var sheet = Sheet(new TestAseprite(4, 2)
            .Layer("back").Layer("front")
            .Frame(100, Cel.Of(0, 0, 0, "1111", "1111"), Cel.Of(1, 2, -1, "333", "202"))
            .Frame(100, Cel.Of(1, -1, 1, "22")));

        Assert.Equal(["1121/1111", "..../2..."], Pictures(sheet));
        Assert.Equal(new SpriteSheetBox(4, 2, 0, 0), sheet.Box);
        Assert.Equal((7, 2), (sheet.ColorCounts[Color(1)], sheet.ColorCounts[Color(2)]));
    }

    [Fact]
    public void Hidden_and_reference_layers_and_what_a_hidden_group_holds_are_left_out_whatever_they_use()
    {
        var sheet = Sheet(new TestAseprite(4, 1)
            .Layer("shown")
            .Layer("hidden", layerFlags: 0, blend: 1)
            .Layer("sketch", layerFlags: 65, opacity: 90)
            .Layer("hidden group", layerFlags: 0, type: 1)
            .Layer("inside", type: 2, level: 1)
            .Layer("deeper group", type: 1, level: 1)
            .Layer("deep", level: 2)
            .Layer("group", type: 1)
            .Layer("grouped", level: 1)
            .Frame(100, [Cel.Of(0, 0, 0, "1111"), .. new[] { 1, 2, 4, 6 }.Select(layer => Cel.Of(layer, 0, 0, "333")), Cel.Of(8, 3, 0, "2")]));

        Assert.Equal(["1112"], Pictures(sheet));
    }

    [Fact]
    public void Linked_and_uncompressed_drawings_show_as_any_other_each_at_its_own_place()
    {
        var sheet = Sheet(new TestAseprite(3, 1)
            .Layer("only")
            .Frame(100, Cel.Of(0, 0, 0, "12") with { Compressed = false })
            .Frame(100, Cel.Of(0, 1, 0, "0") with { LinkedFrame = 0 })
            .Frame(100, Cel.Of(0, 0, 0, "0") with { LinkedFrame = 1 }));

        Assert.Equal(["12.", ".12", "12."], Pictures(sheet));
    }

    // Aseprite counts hidden layers when it moves a drawing past others.
    [Theory]
    [InlineData(0, "3")]
    [InlineData(1, "3")]
    [InlineData(2, "1")]
    public void A_drawing_with_an_order_of_its_own_moves_past_that_many_layers(int order, string shown)
    {
        var sheet = Sheet(new TestAseprite(1, 1)
            .Layer("moved").Layer("hidden", layerFlags: 0).Layer("front")
            .Frame(100, Cel.Of(0, 0, 0, "1") with { Order = order }, Cel.Of(2, 0, 0, "3")));

        Assert.Equal([shown], Pictures(sheet));
    }

    [Fact]
    public void The_transparent_index_is_a_color_in_the_background_layer()
    {
        var sheet = Sheet(new TestAseprite(2, 1)
            .Layer("Background", layerFlags: 9).Layer("front")
            .Frame(100, Cel.Of(0, 0, 0, "00"), Cel.Of(1, 0, 0, "01")));

        Assert.Equal(["01"], Pictures(sheet));
    }

    [Fact]
    public void Partly_transparent_pixels_mix_with_what_is_below_and_show_from_half_opaque()
    {
        byte[] below = [200, 100, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] above = [0, 0, 255, 128, 10, 20, 30, 128, 10, 20, 30, 127];
        var sheet = Sheet(new TestAseprite(3, 1, depth: 32)
            .Layer("below").Layer("above")
            .Frame(100, new Cel(0, 0, 0, 3, 1, below), new Cel(1, 0, 0, 3, 1, above)));

        Assert.Equal([new PaletteRgb(100, 50, 128), new PaletteRgb(10, 20, 30), null], sheet.Frames[0].Cast<PaletteRgb?>());
    }

    [Theory]
    [InlineData(0x0004)]
    [InlineData(0x0011)]
    [InlineData(0x2019)]
    public void An_indexed_file_takes_each_frames_colors_from_each_kind_of_palette(int chunk)
    {
        var art = new TestAseprite(4, 1) { PaletteChunk = chunk, LaterPalette = [Palette[0], Palette[2], Palette[1], Palette[4], Palette[3]] };

        var sheet = Sheet(art.Layer("only").Frame(100, Cel.Of(0, 0, 0, "1234")).Frame(100, Cel.Of(0, 0, 0, "1234")));

        Assert.Equal(["1234", "2143"], Pictures(sheet));
    }

    [Fact]
    public void A_grayscale_file_gives_its_grays()
    {
        var sheet = Sheet(new TestAseprite(2, 1, depth: 16).Layer("only").Frame(100, new Cel(0, 0, 0, 2, 1, [70, 255, 90, 0])));

        Assert.Equal([new PaletteRgb(70, 70, 70), null], sheet.Frames[0].Cast<PaletteRgb?>());
    }

    [Fact]
    public void A_slice_named_box_marks_the_box_and_other_slices_do_not()
    {
        var sheet = Sheet(Still(8, 8).Slice("hand", (0, 0, 0, 2, 2)).Slice("box", (0, 1, 2, 6, 5), (3, 1, 2, 6, 5)));

        Assert.Equal(new SpriteSheetBox(6, 5, 1, 2), sheet.Box);
    }

    public static TheoryData<string, string> Unsupported => new()
    {
        { "tilemap", "layer 'ground' is a tilemap; convert it to a normal layer, or hide it." },
        { "blend", "layer 'glow' has a blend mode other than Normal; set it to Normal, or merge the layer down." },
        { "opacity", "layer 'ghost' has an opacity of 128; set it to 255, or merge the layer down." },
        { "group", "layer 'parts' has an opacity of 128; set it to 255, or merge the layer down." },
        { "cel", "layer 'only' has an opacity of 100 in frame 2; set that cel's opacity to 255." },
        { "boxes", "slice 'box' is not the same in every frame; a character has one box, so keep one slice of that name, with one place and size." },
        { "outside", "slice 'box' at (4, 0) with size 5x8 does not fit in the 8x8 canvas; move it inside, or enlarge the canvas." },
        { "twice", "2 tags are named 'walk'; give each animation a name of its own." },
        { "past", "tag 'walk' names frames the file does not have; set its first and last frame again." },
        { "three", "tag 'walk' repeats 3 times; an animation goes on without end (no repeat count) or plays once (1 time)." },
        { "three-ping-pong", "tag 'walk' repeats 3 times; an animation goes on without end (no repeat count) or plays once (1 time in one direction, 2 there and back)." },
    };

    [Theory]
    [MemberData(nameof(Unsupported))]
    public void What_a_sprite_cannot_show_is_an_error_in_the_file_that_says_what_to_do(string kind, string message)
    {
        var art = kind switch
        {
            "tilemap" => new TestAseprite(8, 8).Layer("ground", type: 2).Frame(100),
            "blend" => new TestAseprite(8, 8).Layer("glow", blend: 1).Frame(100),
            "opacity" => new TestAseprite(8, 8).Layer("ghost", opacity: 128).Frame(100),
            "group" => new TestAseprite(8, 8, flags: 3).Layer("parts", type: 1, opacity: 128).Frame(100),
            "cel" => Still(8, 8).Frame(100, Cel.Of(0, 0, 0, "1") with { Opacity = 100 }),
            "boxes" => Still(8, 8).Slice("box", (0, 0, 0, 8, 8), (1, 0, 0, 8, 7)),
            "outside" => Still(8, 8).Slice("box", (0, 4, 0, 5, 8)),
            "twice" => Still(8, 8).Tag("walk", 0, 0).Tag("walk", 0, 0),
            "past" => Still(8, 8).Tag("walk", 0, 1),
            "three" => Still(8, 8).Tag("walk", 0, 0, repeat: 3),
            _ => Still(8, 8).Tag("walk", 0, 0, direction: 2, repeat: 3),
        };

        var error = InFile(art, DiagnosticCodes.ResourceContentInvalid);

        Assert.Equal($"'hero.aseprite': {message}", error.Diagnostics[0].Message);
    }

    // Old files give no group its own opacity, and some give no layer one: what they hold there means nothing.
    [Fact]
    public void An_opacity_the_file_does_not_say_it_uses_is_ignored()
    {
        var sheet = Sheet(new TestAseprite(1, 1, flags: 0)
            .Layer("parts", type: 1, blend: 3, opacity: 0).Layer("only", level: 1, opacity: 0)
            .Frame(100, Cel.Of(1, 0, 0, "1")));

        Assert.Equal(["1"], Pictures(sheet));
    }

    [Fact]
    public void A_file_cut_short_or_of_another_kind_is_an_error_in_the_file()
    {
        var whole = Still(8, 8).Encode();
        foreach (var length in new[] { 0, 3, 100, 140, whole.Length - 1 })
        {
            File.WriteAllBytes(Path.Combine(directory, "hero.aseprite"), whole[..length]);
            Assert.Equal("'hero.aseprite' is not a whole Aseprite file: save it again from Aseprite.", InFile(DiagnosticCodes.ResourceFileInvalid).Diagnostics[0].Message);
        }

        TestPng.Write(Path.Combine(directory, "hero.aseprite"), 8, 8, (_, _) => (1, 2, 3));
        InFile(DiagnosticCodes.ResourceFileInvalid);
    }

    // The height of the canvas after its width, and the size of the first frame and of its first chunk.
    [Theory]
    [InlineData(8, 0xFFFFFFFF)]
    [InlineData(128, 0xFFFFFFFF)]
    [InlineData(128, 3)]
    [InlineData(144, 0xFFFFFFFF)]
    [InlineData(144, 0)]
    public void A_file_with_an_impossible_size_is_an_error_in_the_file(int at, uint size)
    {
        var file = Still(8, 8).Encode();
        BitConverter.TryWriteBytes(file.AsSpan(at), size);
        File.WriteAllBytes(Path.Combine(directory, "hero.aseprite"), file);

        InFile(DiagnosticCodes.ResourceFileInvalid);
    }

    // Clips of a tag

    // Direction, repeat count, the frames shown over ticks and the length of a tag of three drawings of 2, 1 and 1 ticks.
    [Theory]
    [InlineData(0, 0, "11231123", 4)]
    [InlineData(1, 0, "32113211", 4)]
    [InlineData(2, 0, "11232112", 5)]
    [InlineData(3, 0, "32112321", 5)]
    [InlineData(0, 1, "11233333", 4)]
    [InlineData(1, 1, "32111111", 4)]
    [InlineData(2, 1, "11233333", 4)]
    [InlineData(2, 2, "11232111", 6)]
    [InlineData(3, 2, "32112333", 6)]
    public void A_clip_plays_its_tag_in_its_direction_and_repeats_as_it_says(int direction, int repeat, string shown, int ticks)
    {
        var clip = Clip(Frames(100, 33, 17, 17).Tag("walk", 1, 3, direction, repeat));

        Assert.Equal(shown, string.Concat(Enumerable.Range(0, shown.Length).Select(clip.FrameAtTick)));
        Assert.Equal(ticks, clip.DurationTicks);
    }

    // 50 ms are 3 ticks; 25 ms, 1.5. Rounded one by one, four of 25 ms would last 8 ticks instead of 6.
    [Fact]
    public void Rounding_a_drawing_to_ticks_never_changes_how_long_its_tag_lasts()
    {
        Assert.Equal([2, 1, 2, 1], Clip(Frames(25, 25, 25, 25).Tag("walk", 0, 3)).FrameDurations);
        Assert.Equal(60, Clip(Frames([.. Enumerable.Repeat(40, 25)]).Tag("walk", 0, 24)).DurationTicks);
    }

    [Fact]
    public void A_clip_of_255_ticks_is_the_longest()
    {
        Assert.Equal(255, Clip(Frames(4250).Tag("walk", 0, 0)).DurationTicks);

        Assert.Equal(
            "Animation clip 'HeroWalk': tag 'walk' of 'hero.aseprite' lasts 256 ticks of 60 Hz (4267 ms), and a clip lasts 255 at most; shorten its frames, or split it into two tags.",
            ClipError(Frames(4267).Tag("walk", 0, 0)));
        Assert.Equal(
            "Animation clip 'HeroWalk': tag 'walk' of 'hero.aseprite' lasts 360 ticks of 60 Hz (6000 ms), the way back included, and a clip lasts 255 at most; shorten its frames, or split it into two tags.",
            ClipError(Frames(1000, 2000, 1000).Tag("walk", 0, 2, direction: 2)));
    }

    [Fact]
    public void What_a_clip_cannot_play_of_its_tag_is_an_error_at_the_clip()
    {
        Assert.Equal("Animation clip 'HeroWalk': 'hero.aseprite' has no tag 'walk'; its tags are 'run', 'Walk'.", ClipError(Still(8, 8).Tag("run", 0, 0).Tag("Walk", 0, 0)));
        Assert.Equal("Animation clip 'HeroWalk': 'hero.aseprite' has no tags; name the animation 'walk' with a tag of an Aseprite file.", ClipError(Still(8, 8)));
        Assert.Equal(
            "Animation clip 'HeroWalk': frame 2 of 'hero.aseprite', in tag 'walk', shows for 5 ms, which gives it no tick of 60 Hz; make it last 17 ms or more, or take it out of the tag.",
            ClipError(Frames(100, 5).Tag("walk", 0, 1)));
        Assert.Equal(
            "Animation clip 'HeroWalk': tag 'walk' of 'hero.aseprite' reaches frame 257, and a clip shows the first 256; move the tag forward, or give the character a second file.",
            ClipError(Frames([.. Enumerable.Repeat(100, 257)]).Tag("walk", 255, 256)));
    }

    // A file per console

    [Fact]
    public void A_console_reads_its_own_file_and_its_clip_lasts_the_same()
    {
        Frames(200, 200).Tag("walk", 0, 1).Write(directory, "hero.aseprite");
        Frames(100, 150, 90, 60).Tag("walk", 0, 3).Write(directory, "hero.sms.aseprite");

        var clips = new[] { "nes", "sms", "gg" }.Select(platform => Read(platform).ClipsOf(NoPoses).Values.Single()).ToArray();

        Assert.Equal([2, 4, 4], clips.Select(clip => clip.FrameCount));
        Assert.All(clips, clip => Assert.Equal(24, clip.DurationTicks));
    }

    // A PNG loads under these names too.
    [Theory]
    [InlineData("hero.Nes.aseprite")]
    [InlineData("hero.gameboy.aseprite")]
    public void A_declared_file_with_a_suffix_of_its_own_is_read_and_compared(string declared)
    {
        Frames(100, 100).Tag("walk", 0, 1).Write(directory, declared);
        Assert.Equal(12, Read("md", file: declared).ClipsOf(NoPoses).Values.Single().DurationTicks);

        Frames(100).Tag("walk", 0, 0).Write(directory, "hero.gb.aseprite");
        DiagnosticAssert.ThrowsInFile(() => Read("md", file: declared), DiagnosticCodes.ResourceContentInvalid, Path.Combine(directory, declared));
    }

    // The way back of a ping-pong tag skips its ends, so the same forward time with other drawings lasts another total.
    [Theory]
    [InlineData(new[] { 100, 100 }, 0, 0, null)]
    [InlineData(new[] { 100, 101 }, 0, 0, "tag 'walk' lasts 201 ms in the first and 200 ms in the second: change the durations of its frames until both last the same")]
    [InlineData(new[] { 200 }, 0, 1, "tag 'walk' does not repeat alike in both: give it the same direction and repeat count")]
    [InlineData(new[] { 50, 100, 50 }, 2, 2, "tag 'walk' lasts 300 ms in the first and 200 ms in the second, the way back included: change the durations of its frames until both last the same")]
    public void The_files_of_a_character_agree_on_how_each_tag_repeats_and_how_long_it_lasts(int[] durations, int direction, int repeat, string? disagreement)
    {
        Frames(100, 100).Tag("walk", 0, 1, direction, direction == 0 ? 0 : repeat).Write(directory, "hero.aseprite");
        Frames(durations).Tag("walk", 0, durations.Length - 1, direction, repeat).Write(directory, "hero.nes.aseprite");

        AssertDisagreement(disagreement);
    }

    [Theory]
    [InlineData("walk,run", "run,walk", null)]
    [InlineData("walk,run", "walk", "tag 'run' is only in 'hero.aseprite': add it to 'hero.nes.aseprite'")]
    [InlineData("walk", "walk,run", "tag 'run' is only in 'hero.nes.aseprite': add it to 'hero.aseprite', or remove it")]
    public void The_files_of_a_character_have_the_same_tags(string first, string second, string? disagreement)
    {
        Write(first, "hero.aseprite");
        Write(second, "hero.nes.aseprite");

        AssertDisagreement(disagreement);

        void Write(string tags, string file) => tags.Split(',').Aggregate(Still(8, 8), (art, tag) => art.Tag(tag, 0, 0)).Write(directory, file);
    }

    // Reported on the build of a target that loads neither file at fault.
    private void AssertDisagreement(string? disagreement)
    {
        if (disagreement is null)
        {
            Assert.Single(Read("gb").Sprites);
            return;
        }

        var error = DiagnosticAssert.ThrowsInFile(() => Read("gb"), DiagnosticCodes.ResourceContentInvalid, Path.Combine(directory, "hero.nes.aseprite"));
        Assert.Equal($"'hero.nes.aseprite' and 'hero.aseprite' are files of one character, and {disagreement}.", error.Diagnostics[0].Message);
    }

    // An animation over another

    // walk bobs the head and takes the shield behind, blink closes the eyes in a drawing one pixel to the right and then
    // hides the head, and raise draws only the shield.
    private static TestAseprite Walker() => new TestAseprite(4, 3)
        .Layer("legs").Layer("head", type: 1).Layer("hair", level: 1).Layer("face", level: 1).Layer("shield")
        .Layer("points", type: 1).Layer("head", level: 1).Layer("shield", type: 1, level: 1).Layer("tip", level: 2).Layer("foot", level: 1)
        .Frame(100, [Cel.Of(0, 0, 2, "11"), Cel.Of(2, 0, 0, "22"), Cel.Of(3, 0, 1, "3"), Cel.Of(4, 1, 1, "44"), .. Points(0, 1, tip: 1, foot: 0)])
        .Frame(100, [Cel.Of(0, 1, 2, "11"), Cel.Of(2, 0, 1, "22"), Cel.Of(3, 0, 2, "3"), Cel.Of(4, 1, 2, "44") with { Order = -4 }, .. Points(0, 2, tip: 2, foot: 1)])
        .Frame(50, [Cel.Of(2, 1, 0, "22"), Cel.Of(3, 1, 1, "4"), .. Points(1, 1, tip: 3, foot: 3)])
        .Frame(50, Points(1, 1, tip: 3, foot: 3))
        .Frame(50, [Cel.Of(4, 1, 0, "4", "4"), .. Points(0, 1, tip: 0, foot: 2)])
        .Tag("walk", 0, 1).Tag("blink", 2, 3).Tag("raise", 4, 4);

    private static Cel[] Points(int headX, int headY, int tip, int foot) => [Cel.Of(6, headX, headY, "4"), Cel.Of(8, tip, 0, "4"), Cel.Of(9, foot, 2, "4")];

    [Fact]
    public void An_animation_over_another_moves_the_parts_it_draws_each_placed_by_its_point_and_in_the_order_of_the_one_below()
    {
        // Each drawing of the blink over each of the walk: the head goes where the walk has it, and is hidden in the second.
        Assert.Equal(["22../444./11..", "..../22../411.", "..../.44./11..", "..../..../.11."], Combined(Walker(), "blink", "walk"));
        // The shield has no point of its own, so it stays where raise draws it, behind the rest where the walk has it so.
        Assert.Equal(["24../34../11..", ".4../22../311."], Combined(Walker(), "raise", "walk"));
        // A part the one below does not draw comes in where the file orders it.
        Assert.Equal([".42./.4../....", ".4../.4../...."], Combined(Walker(), "raise", "blink"));
        Assert.Equal(["24../44../....", ".4../.4../...."], Combined(Walker(), "blink", "raise"));
        // Two parts the one below does not draw keep the order of the one on top, with its shield behind the head.
        Assert.Equal(["12../...."], Combined(new TestAseprite(4, 2).Layer("legs").Layer("head").Layer("shield")
            .Frame(100, Cel.Of(0, 0, 0, "1")).Frame(100, Cel.Of(1, 1, 0, "2"), Cel.Of(2, 1, 0, "4") with { Order = -1 })
            .Tag("walk", 0, 0).Tag("raise", 1, 1), "raise", "walk"));
        // The walk moves every part there is, so nothing of the one below shows.
        Assert.Empty(Combined(Walker(), "walk", "raise"));
    }

    [Fact]
    public void The_points_of_a_combined_frame_are_those_of_the_animation_below_and_a_moved_parts_own_go_with_it()
    {
        var file = AsepriteFile.Read(Walker().Write(directory, "hero.aseprite"));

        // raise moves the shield, whose tip it has at 0, and leaves the feet where the walk has them.
        Assert.Equal(["(0, 1) (0, 2)", "(0, 0) (0, 0)", "(0, 2) (1, 2)"],
            file.With([new("raise", "walk", 5)], []).Points.Select(point => string.Join(' ', point.Places.Skip(5))));
    }

    [Fact]
    public void What_keeps_an_animation_from_playing_over_another_says_what_to_do_in_the_file()
    {
        Assert.Empty(Problems(Walker()));
        Assert.Equal(
            ["'hero.aseprite': tag 'blink' over 'walk' puts part 'head' past the canvas, frame 3 over frame 2; make the canvas larger."],
            Problems(Tall()));

        // The shield between the hair and the face of the head, only in the frame of the walk that says so.
        Assert.Equal(
            ["'hero.aseprite': part 'head' has 'shield' between its layers in frame 1, so no animation moves it alone; keep its layers together, or make them two parts."],
            Problems(new TestAseprite(4, 3).Layer("head", type: 1).Layer("hair", level: 1).Layer("face", level: 1).Layer("shield")
                .Frame(100, Cel.Of(1, 0, 0, "1"), Cel.Of(2, 0, 1, "1"), Cel.Of(3, 0, 2, "1") with { Order = -1 })
                .Frame(100, Cel.Of(1, 0, 0, "1"), Cel.Of(2, 0, 1, "1"))
                .Tag("walk", 0, 0).Tag("blink", 1, 1)));

        // The blink draws the head from the row above the one the walk leaves it, with room only in a taller canvas.
        static TestAseprite Tall() => new TestAseprite(4, 3).Layer("legs").Layer("head").Layer("points", type: 1).Layer("head", level: 1)
            .Frame(100, Cel.Of(0, 0, 2, "1"), Cel.Of(1, 0, 0, "1"), Cel.Of(3, 0, 1, "1"))
            .Frame(100, Cel.Of(0, 0, 2, "1"), Cel.Of(1, 0, 1, "1"), Cel.Of(3, 0, 2, "1"))
            .Frame(100, Cel.Of(1, 0, 0, "1", "1"), Cel.Of(3, 0, 0, "1"))
            .Tag("walk", 0, 1).Tag("blink", 2, 2);
    }

    [Fact]
    public void The_files_of_a_character_agree_on_the_parts_and_the_points_of_an_animation_that_plays_over_another()
    {
        Two("head", point: true).Write(directory, "hero.aseprite");
        Two("body", point: true).Write(directory, "hero.nes.aseprite");
        Assert.Equal(
            ["'hero.nes.aseprite' and 'hero.aseprite' are files of one character, and tag 'blink' draws 'body' in the first and 'head' in the second: draw the same parts in both."],
            Problems());

        Two("head", point: false).Write(directory, "hero.nes.aseprite");
        Assert.Equal(
            ["'hero.nes.aseprite' and 'hero.aseprite' are files of one character, and point 'head' is only in 'hero.aseprite': add layer 'points/head' to 'hero.nes.aseprite'."],
            Problems());

        static TestAseprite Two(string blinks, bool point) => new TestAseprite(4, 3).Layer("body").Layer("head").Layer("points", type: 1).Layer(point ? "head" : "hand", level: 1)
            .Frame(100, Cel.Of(0, 0, 0, "1"), Cel.Of(1, 0, 0, "1"), Cel.Of(3, 0, 0, "1"))
            .Frame(100, Cel.Of(blinks == "head" ? 1 : 0, 0, 0, "1"), Cel.Of(3, 0, 0, "1"))
            .Tag("walk", 0, 0).Tag("blink", 1, 1);
    }

    // Variants

    // Of three swords, b is as a in the first frame only: then it moves, passes over the arm, or holds its tip elsewhere. c is
    // as b where b moves, and as a in the others. The point of the shield, which differs in the two, is of no sword.
    [Fact]
    public void A_frame_with_a_variant_is_the_one_of_the_first_of_its_part_that_looks_the_same_and_has_the_same_points()
    {
        Cel[] Frame(Cel b, int tip, int c = 0) =>
        [
            Cel.Of(2, 0, 0, "22"), b, Cel.Of(6, c, 0, "22"), Cel.Of(7, 0, 0, "1"), Cel.Of(10, 0, 1, "4"), Cel.Of(12, 1, 1, "4"),
            Cel.Of(15, 0, 0, "4"), Cel.Of(17, tip, 0, "4"), Cel.Of(19, 2, 1, "4"), Cel.Of(21, 3, 1, "4"),
        ];
        var hero = new TestAseprite(4, 2);
        Part("sword", "a", "b", "c").Layer("arm");
        Part("shield", "round", "tall").Layer("points", type: 1).Layer("sword", type: 1, level: 1).Layer("tip", level: 2).Layer("b", type: 1, level: 2).Layer("tip", level: 3)
            .Layer("shield", type: 1, level: 1).Layer("rim", level: 2).Layer("tall", type: 1, level: 2).Layer("rim", level: 3)
            .Frame(100, Frame(Cel.Of(4, 0, 0, "22"), tip: 0))
            .Frame(100, Frame(Cel.Of(4, 1, 0, "22"), tip: 0, c: 1))
            .Frame(100, Frame(Cel.Of(4, 0, 0, "22") with { Order = 4 }, tip: 0))
            .Frame(100, Frame(Cel.Of(4, 0, 0, "22"), tip: 1))
            .Write(directory, "hero.aseprite");

        var read = SpriteArt.ReadForGame(Path.Combine(directory, "hero.aseprite"), "gb")!;

        Assert.Equal(
            ["sword/a 0,0,0,0", "sword/b 0,1,1,1", "sword/c 0,1,0,0", "shield/round 3,3,3,3", "shield/tall 4,4,4,4"],
            read.Variants.Select(variant => $"{variant.Name} {string.Join(',', variant.Look.Alike)}"));
        Assert.Equal(["sword/a", "shield/round"], read.Variants.Where(variant => variant.Initial).Select(variant => variant.Name));

        TestAseprite Part(string part, params string[] variants) => variants.Index().Aggregate(hero.Layer(part, type: 1), (art, variant) =>
            art.Layer(variant.Item, layerFlags: variant.Index == 0 ? 1 : 0, type: 1, level: 1).Layer("only", level: 2));
    }

    [Theory]
    [InlineData("repeated", "'hero.aseprite': 2 groups are 'sword/b'; give each variant a name of its own.")]
    [InlineData("hidden", "'hero.aseprite': part 'sword' is hidden, so none of its variants shows; make it visible.")]
    [InlineData("none", "'hero.aseprite': part 'sword' shows none of its variants; leave visible only the one the character starts with, or an empty group such as 'sword/none'.")]
    [InlineData("initial repeated", "'hero.aseprite': 2 groups are 'sword/a'; give each variant a name of its own.")]
    [InlineData("two parts", "'hero.aseprite': 2 top-level groups are 'sword'; put its variants inside one.")]
    [InlineData("blend", "'hero.aseprite': layer 'blade' has a blend mode other than Normal; set it to Normal, or merge the layer down.")]
    public void What_keeps_a_variant_from_being_put_on_says_what_to_do_in_the_file(string wrong, string message)
    {
        new TestAseprite(4, 2).Layer("sword", layerFlags: wrong == "hidden" ? 0 : 1, type: 1)
            .Layer("a", layerFlags: wrong == "none" ? 0 : 1, type: 1, level: 1).Layer("blade", level: 2)
            .Layer("b", layerFlags: 0, type: 1, level: 1).Layer("blade", level: 2, blend: wrong == "blend" ? 1 : 0)
            .Layer(wrong == "two parts" ? "sword" : "notes", type: wrong == "two parts" ? 1 : 0, level: wrong == "two parts" ? 0 : 1)
            .Layer(wrong switch { "repeated" => "b", "initial repeated" => "a", _ => "c" }, layerFlags: 0, type: 1, level: 1)
            .Frame(100, Cel.Of(2, 0, 0, "1"), Cel.Of(4, 0, 0, "2")).Write(directory, "hero.aseprite");

        var read = SpriteArt.ReadForGame(Path.Combine(directory, "hero.aseprite"), "gb")!;

        Assert.Equal(message, read.Variants.First(variant => variant.Name == "sword/b").Look.Problem);
    }

    // The groups b/c of a and c of a/b.
    [Fact]
    public void Groups_of_two_parts_that_a_slash_gives_one_path_are_variants_of_neither()
    {
        new TestAseprite(4, 2).Layer("a", type: 1).Layer("b/c", type: 1, level: 1).Layer("d", layerFlags: 0, type: 1, level: 1)
            .Layer("a/b", type: 1).Layer("c", type: 1, level: 1).Layer("d", layerFlags: 0, type: 1, level: 1)
            .Frame(100).Write(directory, "hero.aseprite");

        var read = SpriteArt.ReadForGame(Path.Combine(directory, "hero.aseprite"), "gb")!;

        Assert.Equal(["a/b/c", "a/d", "a/b/d"], read.Variants.Select(variant => variant.Name));
        Assert.Equal("'hero.aseprite': 2 groups are 'a/b/c'; give each variant a name of its own.", Assert.Single(read.Variants.Select(variant => variant.Look.Problem).Distinct()));
    }

    // The only group of a part is no variant, as nothing can take its place, and its points keep their name.
    [Fact]
    public void A_part_whose_only_group_shows_has_no_variants()
    {
        new TestAseprite(4, 2).Layer("body", type: 1).Layer("arm", type: 1, level: 1).Layer("only", level: 2)
            .Layer("points", type: 1).Layer("body", type: 1, level: 1).Layer("arm", type: 1, level: 2).Layer("hand", level: 3)
            .Frame(100, Cel.Of(2, 0, 0, "1"), Cel.Of(6, 1, 1, "4")).Write(directory, "hero.aseprite");

        var read = SpriteArt.ReadForGame(Path.Combine(directory, "hero.aseprite"), "gb")!;

        Assert.Empty(read.Variants);
        Assert.Equal("body/arm/hand", Assert.Single(read.Points).Name);
    }

    // In the frame of the hit the sword b, which the file hides, is drawn between the two layers of the cape b, hidden too:
    // the game may put both on.
    [Fact]
    public void A_part_that_another_variant_would_split_does_not_move_alone()
    {
        TestAseprite Dressed(int swordOrder) => new TestAseprite(4, 2).Layer("legs")
            .Layer("cape", type: 1).Layer("a", type: 1, level: 1).Layer("b", layerFlags: 0, type: 1, level: 1).Layer("back", level: 2).Layer("front", level: 2)
            .Layer("sword", type: 1).Layer("a", type: 1, level: 1).Layer("b", layerFlags: 0, type: 1, level: 1).Layer("blade", level: 2)
            .Frame(100, Cel.Of(0, 0, 0, "1")).Frame(100, Cel.Of(4, 0, 0, "1"), Cel.Of(5, 1, 0, "1"), Cel.Of(9, 2, 0, "1") with { Order = swordOrder })
            .Tag("walk", 0, 0).Tag("hit", 1, 1);
        IReadOnlyList<string> WithCape(int swordOrder) =>
            [.. SpriteArt.Overs([AsepriteFile.Read(Dressed(swordOrder).Write(directory, "hero.aseprite")).Wearing("cape/b")]).SelectMany(pair => pair.Problems).Select(problem => problem.Message)];

        Assert.Equal(["'hero.aseprite': part 'cape' has 'sword' between its layers in frame 2, so no animation moves it alone; keep its layers together, or make them two parts."], WithCape(-4));
        Assert.Empty(WithCape(0));
    }

    private IReadOnlyList<string> Problems(TestAseprite art)
    {
        art.Write(directory, "hero.aseprite");
        return Problems();
    }

    private IReadOnlyList<string> Problems() =>
        [.. SpriteArt.Overs([.. SpriteArt.CharacterFiles(Path.Combine(directory, "hero.aseprite")).Select(AsepriteFile.Read)]).SelectMany(pair => pair.Problems).Select(problem => problem.Message)];

    private IReadOnlyList<string> Combined(TestAseprite art, string over, string under)
    {
        art.Write(directory, "hero.aseprite");
        var first = AsepriteFile.Read(Path.Combine(directory, "hero.aseprite")).Frames.Count;
        var pictures = Pictures(Read("gb", over: (over, under, first)).Sprites.Single().Sheet);
        return [.. pictures.Skip(first)];
    }

    private static TestAseprite Still(int width, int height) => new TestAseprite(width, height).Layer("only").Frame(100, Cel.Of(0, 0, 0, "1"));

    private static TestAseprite Frames(params int[] durations) =>
        durations.Aggregate(new TestAseprite(8, 8).Layer("only"), (art, milliseconds) => art.Frame(milliseconds, Cel.Of(0, 0, 0, "1")));

    private static PaletteRgb Color(int index) => new(Palette[index].R, Palette[index].G, Palette[index].B);

    // Each frame as its rows, a pixel by its index in the test's palette and '.' where it is transparent.
    private static IReadOnlyList<string> Pictures(SpriteSheet sheet) =>
        [.. sheet.Frames.Select(frame => string.Join('/', Enumerable.Range(0, sheet.FrameHeight).Select(y => string.Concat(
            Enumerable.Range(0, sheet.FrameWidth).Select(x => frame[y, x] is { } color ? Array.FindIndex(Palette, entry => (entry.R, entry.G, entry.B) == (color.R, color.G, color.B)).ToString() : ".")))))];

    private SpriteSheet Sheet(TestAseprite art)
    {
        art.Write(directory, "hero.aseprite");
        return Read("gb", clip: false).Sprites.Single().Sheet;
    }

    private SpriteAnimationClip Clip(TestAseprite art)
    {
        art.Write(directory, "hero.aseprite");
        return Read("gb").ClipsOf(NoPoses).Values.Single();
    }

    private string ClipError(TestAseprite art)
    {
        art.Write(directory, "hero.aseprite");
        return DiagnosticAssert.ThrowsCode(() => Read("gb"), DiagnosticCodes.PluginSourceError).Diagnostics[0].Message;
    }

    private CompilerDiagnosticException InFile(TestAseprite art, string code)
    {
        art.Write(directory, "hero.aseprite");
        return InFile(code);
    }

    private CompilerDiagnosticException InFile(string code) =>
        DiagnosticAssert.ThrowsInFile(() => Read("gb", clip: false), code, Path.Combine(directory, "hero.aseprite"));

    private static readonly Sdk2DProgram NoPoses = new([], new Dictionary<string, IReadOnlyList<SpriteStreamItem>>());

    // The asset Hero, and the clip HeroWalk of its tag walk.
    private SpriteArt Read(string platform, bool clip = true, string file = "hero.aseprite", (string Over, string Under, int First)? over = null)
    {
        var hero = new SdkResourceHandle("Hero", Portable2DIds.SpriteAssetResourceId, "SpriteAsset");
        var walk = new SdkResourceHandle("HeroWalk", Portable2DIds.AnimationClipResourceId, "AnimationClip");
        SdkPluginAnimationClipResourceDeclaration Clip(string name) =>
            new(new SdkResourceHandle(name, Portable2DIds.AnimationClipResourceId, "AnimationClip"), hero, name, default);
        SdkTypedResourceDeclaration[] declarations =
        [
            new SdkPluginAnimationClipResourceDeclaration(walk, hero, "walk", default),
            new SdkPluginSpriteAssetResourceDeclaration(hero, new SdkPluginSpriteAssetDescriptor(hero.Symbol, "Hero", file, 2), default),
        ];
        var setup = new SdkStaticSetupPlan([.. over is var (top, below, _) ? [Clip(top), Clip(below), declarations[1]] : clip ? declarations : declarations[1..]], [])
        {
            AnimationOvers = over is var (played, under, first) ? [new(Clip(played).Handle.Symbol, Clip(under).Handle.Symbol, first)] : [],
        };
        return SpriteArt.Read(setup, "Target", platform, directory);
    }
}
