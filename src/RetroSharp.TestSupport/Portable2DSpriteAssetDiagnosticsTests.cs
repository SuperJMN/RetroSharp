namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// The diagnostics of a sprite asset declaration, the same on every target, with the target's name where a
/// message names it (<see cref="ITargetUnderTest.Name"/>). Each target project derives a sealed class
/// that names its <see cref="ITargetUnderTest"/> and adds what is its own: how its OAM holds a drawn asset.
/// </summary>
public abstract class Portable2DSpriteAssetDiagnosticsTests
{
    internal abstract ITargetUnderTest Target { get; }

    private static string Fixture => TestRepository.Path("validation/fixtures/portable2d-sprite-asset-v1");

    [Theory]
    [InlineData(
        "MusicAsset Song = Music.Asset(\"assets/song.vgz\"); void Main() { Video.Init(); Sprite.Draw(Song, 16, 24, 0); }",
        "Unknown SpriteAsset resource 'Song'.")]
    [InlineData(
        "SpriteAsset marker = Sprite.Asset(\"assets/marker.png\"); void Main() { Video.Init(); }",
        "Resource symbol 'marker' must use PascalCase and contain no underscores.")]
    [InlineData(
        "void Helper() { SpriteAsset Local = Sprite.Asset(\"assets/marker.png\"); } void Main() { Video.Init(); }",
        "Sprite.Asset may only initialize a top-level SpriteAsset resource declaration or a straight-line block-local SpriteAsset in Main.")]
    public void Explicit_portable2d_sprite_asset_rejects_invalid_declarations_with_deterministic_diagnostics(string body, string message) =>
        Assert.Equal(string.Format(message, Target.Name), Rejection("import RetroSharp.Portable2D; " + body, Fixture));

    [Theory]
    [InlineData("Sprite.Draw(NonExistent, 16, 24, 0);")]
    [InlineData("SpritePoint hand = Sprite.Point(NonExistent, \"hand\", 0); Sprite.Draw(NonExistent, hand.x, 24, 0);")]
    public void Sprite_asset_with_a_missing_file_names_the_target_and_the_file(string use)
    {
        var message = Rejection(
            $"import RetroSharp.Portable2D; SpriteAsset NonExistent = Sprite.Asset(\"assets/does-not-exist.png\"); void Main() {{ Video.Init(); {use} }}",
            Fixture,
            DiagnosticCodes.PluginSourceError);
        Assert.Contains("does not exist", message);
        Assert.Contains($"{Target.Name} sprite asset file", message);
    }

    [Fact]
    public void A_sprite_file_that_is_no_png_is_reported_in_the_file()
    {
        var directory = DirectoryWith("marker.png", "not a PNG");

        var error = DiagnosticAssert.ThrowsInFile(
            () => Target.Compile(Draw("marker.png"), directory),
            DiagnosticCodes.ResourceFileInvalid,
            Path.Combine(directory, "marker.png"));

        Assert.Equal("PNG image 'marker.png' is not a PNG file.", error.Diagnostics[0].Message);
    }

    [Theory]
    [InlineData("marker.json", "{}")]
    [InlineData("marker.txt", "{")]
    public void Plugin_sprite_asset_interpretation_rejects_json_and_other_extensions(string file, string content) =>
        Assert.Equal(
            $"{Target.Name} sprite asset '{file}' must be an .aseprite file, or a .png file for one still picture.",
            Rejection(Draw(file), DirectoryWith(file, content), DiagnosticCodes.PluginSourceError));

    // A PNG is one picture, so a strip of frames in one is told where its frames go, on every target.
    [Theory]
    [InlineData("still.png", "Use frame 0, or draw the others in an Aseprite file: 'still.png' is one still picture.")]
    [InlineData("still.aseprite", "Use frame 0, or draw the others in 'still.aseprite'.")]
    public void A_draw_of_another_frame_of_one_picture_says_where_to_draw_it(string file, string advice)
    {
        var directory = DirectoryWith("still.png", TestPng.EncodeRgba(32, 8, new byte[32 * 8 * 4]));
        TestSprite.Write(Path.Combine(directory, "still.aseprite"), 8, 8, 1, (_, _) => (255, 255, 255));

        var error = DiagnosticAssert.ThrowsAt(
            () => Target.Compile($"import RetroSharp.Portable2D; SpriteAsset Hero = Sprite.Asset(\"{file}\"); void Main() {{ Video.Init(); Sprite.Draw(Hero, 0, 0, 3); }}", directory),
            DiagnosticCodes.SdkArgumentOutOfRange,
            "3");

        Assert.Equal($"'Sprite.Draw' argument 4 asks for frame 3 of sprite 'Hero', which has 1 frame on {Target.Name}. {advice}", error.Message);
    }

    // The game is wrong, so the error is at the declaration, on every target.
    [Theory]
    [InlineData("Animation.Clip(Pip, \"wlak\")", DiagnosticCodes.PluginSourceError, "Animation clip 'Walk': 'pip.aseprite' has no tag 'wlak'; its tags are 'walk', 'rest'.")]
    [InlineData("Animation.Clip(Other, \"walk\")", DiagnosticCodes.PluginSourceError, "Animation clip 'Walk': 'other.png' has no tags; name the animation 'walk' with a tag of an Aseprite file.")]
    [InlineData("Animation.Clip(Pip)", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(\"walk\")", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(\"walk\", Pip)", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(Pip, \"walk\", 6)", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(Rest, \"walk\")", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(0, 6, 6)", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    public void An_animation_that_names_no_tag_of_a_sprites_file_is_reported_at_its_declaration(string clip, string code, string message)
    {
        var directory = PipDirectory();

        var error = DiagnosticAssert.ThrowsAt(
            () => Target.Compile(
                $$"""
                 import RetroSharp.Portable2D;
                 AnimationClip Walk = {{clip}};
                 SpriteAsset Pip = Sprite.Asset("pip.aseprite");
                 SpriteAsset Other = Sprite.Asset("other.png");
                 AnimationClip Rest = Animation.Clip(Pip, "rest");
                 void Main() { Video.Init(); Sprite.Draw(Pip, 0, 0, Animation.Frame(Walk, 0)); }
                 """,
                directory),
            code,
            clip);

        Assert.Equal(message, error.Message);
    }

    // Pip walks in 4 drawings in the shared file and in 8 in Mega Drive's, whichever target is built.
    [Theory]
    [InlineData("Animation.Pose(Rest, 2)", "2", DiagnosticCodes.SdkArgumentOutOfRange, "'Animation.Pose' argument 2 asks for drawing 2 of animation clip 'Rest', which has 2 drawings. Choose one from 0 to 1.")]
    [InlineData("Animation.Pose(Rest, -1)", "-1", DiagnosticCodes.SdkArgumentOutOfRange, "'Animation.Pose' argument 2 asks for drawing -1 of animation clip 'Rest', which has 2 drawings. Choose one from 0 to 1.")]
    [InlineData("Animation.Pose(Still, 256)", "256", DiagnosticCodes.SdkArgumentOutOfRange, "'Animation.Pose' argument 2 asks for drawing 256 of animation clip 'Still', which has 1 drawing. Choose drawing 0.")]
    [InlineData("PickRest(7)", "7", DiagnosticCodes.SdkArgumentOutOfRange, "'Animation.Pose' argument 2 asks for drawing 7 of animation clip 'Rest', which has 2 drawings. Choose one from 0 to 1.")]
    [InlineData("Animation.Pose(Walk, tick)", "Walk", DiagnosticCodes.ResourceContentInvalid, "'Animation.Pose' argument 1 needs a tag with as many drawings in every file of the character, and tag 'walk' has 4 in 'pip.aseprite' and 8 in 'pip.md.aseprite'. Give them the same number.")]
    [InlineData("Pick(tick)", "Walk", DiagnosticCodes.ResourceContentInvalid, "'Animation.Pose' argument 1 needs a tag with as many drawings in every file of the character, and tag 'walk' has 4 in 'pip.aseprite' and 8 in 'pip.md.aseprite'. Give them the same number.")]
    public void A_pose_the_tag_does_not_have_in_every_file_is_reported_where_the_game_asks_for_it(string pose, string at, string code, string message)
    {
        var directory = PipDirectory();
        File.Copy(TestRepository.Path("samples/named-animations/assets/sprites/pip.md.aseprite"), Path.Combine(directory, "pip.md.aseprite"));
        TestAseprite.OfTicks(6, 6).Tag("rest", 0, 1).Tag("still", 0, 0).Write(directory, "lamp.aseprite");
        string Source(string frame) =>
            $$"""
              import RetroSharp.Portable2D;
              SpriteAsset Pip = Sprite.Asset("pip.aseprite");
              AnimationClip Walk = Animation.Clip(Pip, "walk");
              SpriteAsset Lamp = Sprite.Asset("lamp.aseprite");
              AnimationClip Rest = Animation.Clip(Lamp, "rest");
              AnimationClip Still = Animation.Clip(Lamp, "still");
              SpriteFrame Pick(u8 number) { return Animation.Pose(Walk, number); }
              SpriteFrame PickRest(u8 number) { return Animation.Pose(Rest, number); }
              void Main() { Video.Init(); u8 tick = 0; while (true) { tick += 1; Sprite.Draw(Pip, 40, 40, {{frame}}); Video.WaitVBlank(); } }
              """;

        // Only what is posed needs as many: a tag may be animated with other drawings.
        Target.Compile(Source("Animation.Frame(Walk, tick)"), directory);
        Assert.Equal(message, DiagnosticAssert.ThrowsAt(() => Target.Compile(Source(pose), directory), code, at).Message);
    }

    // A frame names itself (#429): every call that gives one gives a SpriteFrame, and every one that shows it takes a number of
    // the file too, but the frame is no number to compute with.
    [Theory]
    [InlineData("shown = Animation.Frame(Rest, tick) + 1;", "Animation.Frame(Rest, tick)", DiagnosticCodes.AggregateOperand)]
    [InlineData("shown = Animation.Pose(Rest, tick) + 1;", "Animation.Pose(Rest, tick)", DiagnosticCodes.AggregateOperand)]
    [InlineData("tick = Animation.Frame(Rest, tick);", "Animation.Frame(Rest, tick)", DiagnosticCodes.StructCopyMismatch)]
    [InlineData("tick = Animation.Over(Head, 0, Rest, tick);", "Animation.Over(Head, 0, Rest, tick)", DiagnosticCodes.StructCopyMismatch)]
    [InlineData("Sprite.Draw(Lamp, 40, 40, far);", "far", DiagnosticCodes.ValueMayNotFit)]
    [InlineData("Sprite.DrawWorld(Lamp, 40, 40, far);", "far", DiagnosticCodes.ValueMayNotFit)]
    [InlineData("Sprite.DrawTransformed(Lamp, 40, 40, far, false, true);", "far", DiagnosticCodes.ValueMayNotFit)]
    [InlineData("Sprite.Point(Lamp, \"hand\", far);", "far", DiagnosticCodes.ValueMayNotFit)]
    public void A_frame_is_drawn_and_kept_but_is_no_number(string use, string at, string code)
    {
        TestAseprite.Cel Cel(int layer, int pixel) => TestAseprite.Cel.Of(layer, pixel, 1, "1");
        var directory = DirectoryWith("lamp.aseprite", new TestAseprite(8, 8).Layer("body").Layer("head").Layer("points", type: 1).Layer("hand", level: 1)
            .Frame(100, Cel(0, 1), Cel(1, 2), Cel(3, 3)).Frame(100, Cel(0, 2), Cel(1, 3), Cel(3, 3)).Frame(100, Cel(1, 4), Cel(3, 3))
            .Tag("rest", 0, 1).Tag("head", 2, 2).Encode());
        string Source(string statement) =>
            $$"""
              import RetroSharp.Portable2D;
              SpriteAsset Lamp = Sprite.Asset("lamp.aseprite");
              AnimationClip Rest = Animation.Clip(Lamp, "rest");
              AnimationClip Head = Animation.Clip(Lamp, "head");
              void Main() {
                  Video.Init();
                  u8 tick = 0; i16 far = 0; SpriteFrame shown = 1;
                  while (true) { tick += 1; far += 300; {{statement}} Sprite.Draw(Lamp, 8, 8, shown); Video.WaitVBlank(); }
              }
              """;

        Target.Compile(Source("shown = tick > 9 ? 2 : Animation.Frame(Rest, tick); if (shown == 2) { shown = Animation.Over(Head, 0, Rest, tick); } Sprite.Draw(Lamp, 40, 40, tick); shown = (SpriteFrame)((u8)shown + 1);"), directory);
        DiagnosticAssert.ThrowsAt(() => Target.Compile(Source(use), directory), code, at);
    }

    // At run time a position the tag does not have is frame 255, which a file with more frames would show.
    [Fact]
    public void A_run_time_pose_needs_a_frame_number_the_file_does_not_use()
    {
        const string Rejected = "'Animation.Pose' argument 2 is computed at run time, and 'meter.aseprite' has 256 frames, any of Animation.Over included: with more than 255, no number is left for a position the tag does not have. Move some frames to another sprite, or use a constant.";
        Compile(255, "at");
        Compile(256, "1");
        Assert.Equal(Rejected, DiagnosticAssert.ThrowsAt(() => Compile(256, "at"), DiagnosticCodes.SdkArgumentOutOfRange, "at").Message);

        object Compile(int frames, string index)
        {
            var art = Enumerable.Repeat(TestAseprite.Cel.Of(0, 0, 0, "1"), frames).Aggregate(new TestAseprite(8, 8).Layer("only"), (file, cel) => file.Frame(100, cel));
            return Target.Compile(
                $$"""
                  import RetroSharp.Portable2D;
                  SpriteAsset Meter = Sprite.Asset("meter.aseprite");
                  AnimationClip Level = Animation.Clip(Meter, "level");
                  void Main() { u8 at = 0; SpriteFrame shown = 0; while (true) { at += 1; shown = Animation.Pose(Level, {{index}}); Sprite.Draw(Meter, 40, 40, shown); Video.WaitVBlank(); } }
                  """,
                DirectoryWith("meter.aseprite", art.Tag("level", 0, 1).Encode()));
        }
    }

    // Hero's file has the point hand in both frames, foot in the first only and tail in the shared file but not in Mega
    // Drive's: what keeps a point from being read is reported whichever target is built, and only where the game reads it.
    [Theory]
    [InlineData("Sprite.Point(Hero, \"hat\", frame)", "\"hat\"", "'hero.aseprite' has no point 'hat'; it has 'hand', 'foot', 'tail'.")]
    [InlineData("Read(Hero, \"hat\")", "\"hat\"", "'hero.aseprite' has no point 'hat'; it has 'hand', 'foot', 'tail'.")]
    [InlineData("Last(Hero, \"hat\", 5)", "\"hat\"", "'hero.aseprite' has no point 'hat'; it has 'hand', 'foot', 'tail'.")]
    [InlineData("Default(Hero)", "Default(Hero)", "'hero.aseprite' has no point 'hat'; it has 'hand', 'foot', 'tail'.")]
    [InlineData("Sprite.Point(Other, \"hat\", frame)", "\"hat\"", "'other.png' has no point 'hat', nor any other. A point is a layer of an Aseprite file inside its top-level group 'points', with one pixel in each frame: add 'points/hat'.")]
    [InlineData("Sprite.Point(frame == 0 ? Hero : Other, \"hat\", frame)", "\"hat\"", "no sprite declared at top level has a point 'hat'.")]
    [InlineData("Sprite.Point(Hero, \"foot\", 0)", "\"foot\"", "'hero.aseprite': point 'foot' is missing in frame 2; draw its pixel there in layer 'points/foot'.")]
    [InlineData("Sprite.Point(frame == 0 ? Hero : Other, \"foot\", 0)", "\"foot\"", "'hero.aseprite': point 'foot' is missing in frame 2; draw its pixel there in layer 'points/foot'.")]
    [InlineData("Sprite.Point(Hero, \"tail\", frame)", "\"tail\"", "'hero.md.aseprite' and 'hero.aseprite' are files of one character, and point 'tail' is only in 'hero.aseprite': add layer 'points/tail' to 'hero.md.aseprite'.")]
    [InlineData("Sprite.Point(Hero, \"hand\", 2)", "2", "'hero.aseprite' has no frame 2; its frames are 0 to 1.")]
    [InlineData("Sprite.Point(Hero, frame == 0 ? \"hand\" : \"foot\", frame)", "frame == 0 ? \"hand\" : \"foot\"", "the name of a point is a constant string, such as \"hand\"; to choose between points while the game runs, choose between calls.")]
    public void A_point_the_art_does_not_give_in_every_frame_is_reported_where_the_game_reads_it(string point, string at, string message)
    {
        var directory = DirectoryWith("other.png", TestPng.EncodeRgba(8, 8, new byte[8 * 8 * 4]));
        TestAseprite Points(params string[] names) => names.Aggregate(new TestAseprite(8, 8).Layer("body").Layer("points", type: 1), (art, name) => art.Layer(name, level: 1));
        TestAseprite.Cel Mark(int layer) => TestAseprite.Cel.Of(layer, 1, 1, "1");
        Points("hand", "foot", "tail").Frame(100, Mark(2), Mark(3), Mark(4)).Frame(100, Mark(2), Mark(4)).Write(directory, "hero.aseprite");
        // Without a tag, the files of a character may have any number of frames.
        Points("hand", "foot").Frame(100, Mark(2), Mark(3)).Write(directory, "hero.md.aseprite");
        string Source(string read) =>
            $$"""
              import RetroSharp.Portable2D;
              SpriteAsset Hero = Sprite.Asset("hero.aseprite");
              SpriteAsset Other = Sprite.Asset("other.png");
              SpritePoint Read(SpriteAsset who, string name) { return Sprite.Point(who, name, 0); }
              SpritePoint Last(SpriteAsset who, string name, u8 at) { if (at > 1) { at = 1; } return Sprite.Point(who, name, at); }
              SpritePoint Default(SpriteAsset who, string name = "hat", u8 at = 0) { return Sprite.Point(who, name, at); }
              void Main() { Video.Init(); u8 frame = 0; while (true) { SpritePoint point = {{read}}; Sprite.Draw(Hero, point.x, point.y, frame); Video.WaitVBlank(); } }
              """;

        Target.Compile(Source("Sprite.Point(Hero, \"hand\", 0)"), directory);
        Assert.Equal("Sprite.Point: " + message, DiagnosticAssert.ThrowsAt(() => Target.Compile(Source(point), directory), DiagnosticCodes.PluginSourceError, at).Message);
    }

    // The frame a call names is a byte, so the places past the 256th are never read.
    [Fact]
    public void A_point_is_read_from_a_file_with_more_frames_than_a_call_can_name()
    {
        var art = Enumerable.Range(0, 257).Aggregate(
            new TestAseprite(8, 8).Layer("body").Layer("points", type: 1).Layer("hand", level: 1),
            (file, frame) => file.Frame(100, TestAseprite.Cel.Of(0, 0, 0, "1"), TestAseprite.Cel.Of(2, frame % 8, 0, "1")));

        Assert.NotEmpty(Target.Compile(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main() { Video.Init(); u8 frame = 0; while (true) { frame += 1; SpritePoint hand = Sprite.Point(Hero, "hand", frame); Sprite.Draw(Hero, hand.x, 40, 0); Video.WaitVBlank(); } }
            """,
            DirectoryWith("hero.aseprite", art.Encode())));
    }

    // Hero walks in 30 drawings and creeps in 90; blink and high draw only the head, and the head of high, as tall as the
    // canvas, does not fit where the walk has it, a pixel lower.
    [Theory]
    [InlineData("Animation.Over(Blink, 0, Cat, 0)", "Cat", "Blink is an animation of Hero and Cat of Other; an animation plays over another of its own sprite.")]
    [InlineData("Play(Cat)", "Cat", "Blink is an animation of Hero and Cat of Other; an animation plays over another of its own sprite.")]
    [InlineData("Animation.Over(High, 0, Walk, 0)", "High", "'hero.aseprite': tag 'high' over 'walk' puts part 'head' past the canvas, frame 123 over frame 1; make the canvas larger.")]
    [InlineData("Animation.Over(at == 0 ? High : Blink, 0, Walk, 0)", "at == 0 ? High : Blink",
        "'hero.aseprite': tag 'high' over 'walk' puts part 'head' past the canvas, frame 123 over frame 1; make the canvas larger. A clip chosen while the game runs may be any of its sprite's; name both in each call to keep to those the game plays together.")]
    [InlineData("at == 0 ? Animation.Over(Blink, 0, Walk, 0) : Animation.Over(Blink, at, Creep, 0)", "Blink",
        "Hero would have 363 frames, and a sprite has at most 256: 123 of 'hero.aseprite' and 60 of 'blink' over 'walk', 180 of 'blink' over 'creep'. Give the animations fewer drawings.")]
    public void What_an_animation_cannot_play_over_is_reported_where_the_game_plays_it(string over, string at, string message) =>
        Assert.Equal("Animation.Over: " + message, DiagnosticAssert.ThrowsAt(() => Target.Compile(Over(over), Bodies()), DiagnosticCodes.PluginSourceError, at).Message);

    [Fact]
    public void An_animation_chosen_at_run_time_among_none_cannot_play_over_another() =>
        Assert.Equal(
            "Animation.Over: no animation is declared at top level, as in AnimationClip Walk = Animation.Clip(Hero, \"walk\").",
            DiagnosticAssert.ThrowsAt(
                () => Target.Compile(
                    """
                    import RetroSharp.Portable2D;
                    SpriteFrame Play(AnimationClip over, AnimationClip under) { return Animation.Over(over, 0, under, 0); }
                    void Main() { AnimationClip none; SpriteFrame frame = 0; while (true) { frame = Play(none, none); Video.WaitVBlank(); } }
                    """,
                    Bodies()),
                DiagnosticCodes.PluginSourceError, "none").Message);

    [Fact]
    public void An_animation_that_draws_every_part_of_the_one_below_warns_that_nothing_of_it_shows()
    {
        Assert.Equal(
            ["Animation.Over: tag 'walk' draws every part that 'blink' does, so nothing of Blink shows; draw in it only the parts it moves, or use Animation.Frame(Walk, tick)."],
            Target.Build(Over("Animation.Over(Walk, at, Blink, 0)"), Bodies()).Warnings.Select(warning => warning[warning.IndexOf("Animation.Over", StringComparison.Ordinal)..]));
        Assert.Empty(Target.Build(Over("Animation.Over(Blink, at, Walk, at)"), Bodies()).Warnings);
    }

    private static string Over(string over) =>
        $$"""
          import RetroSharp.Portable2D;
          SpriteAsset Hero = Sprite.Asset("hero.aseprite");
          SpriteAsset Other = Sprite.Asset("other.aseprite");
          AnimationClip Walk = Animation.Clip(Hero, "walk");
          AnimationClip Creep = Animation.Clip(Hero, "creep");
          AnimationClip Blink = Animation.Clip(Hero, "blink");
          AnimationClip High = Animation.Clip(Hero, "high");
          AnimationClip Cat = Animation.Clip(Other, "walk");
          SpriteFrame Play(AnimationClip below) { return Animation.Over(Blink, 0, below, 0); }
          void Main() { Video.Init(); u8 at = 0; while (true) { at += 1; SpriteFrame frame = {{over}}; Sprite.Draw(Hero, 40, 40, frame); Video.WaitVBlank(); } }
          """;

    private static string Bodies()
    {
        TestAseprite Body() => new TestAseprite(8, 8).Layer("body").Layer("head").Layer("points", type: 1).Layer("head", level: 1);
        TestAseprite.Cel Point(int y) => TestAseprite.Cel.Of(3, 1, y, "1");
        var walk = Enumerable.Range(0, 120).Aggregate(Body(), (art, frame) => art.Frame(40, TestAseprite.Cel.Of(0, frame % 8, 7, "1"), TestAseprite.Cel.Of(1, 1, 1, "1"), Point(1)));
        var directory = DirectoryWith("hero.aseprite", walk
            .Frame(100, TestAseprite.Cel.Of(1, 1, 1, "2"), Point(1)).Frame(100, TestAseprite.Cel.Of(1, 1, 1, "4"), Point(1))
            .Frame(100, TestAseprite.Cel.Of(1, 1, 0, "1", "1", "1", "1", "1", "1", "1", "1"), Point(0))
            .Tag("walk", 0, 29).Tag("creep", 30, 119).Tag("blink", 120, 121).Tag("high", 122, 122).Encode());
        Body().Frame(100, TestAseprite.Cel.Of(0, 0, 0, "1"), Point(0)).Tag("walk", 0, 0).Write(directory, "other.aseprite");
        return directory;
    }

    private const string TagForm =
        "Animation clip 'Walk' takes a SpriteAsset declared at top level and the name of a tag of its file: Animation.Clip(Hero, \"walk\").";

    private static string Draw(string file) =>
        $"import RetroSharp.Portable2D; SpriteAsset Marker = Sprite.Asset(\"{file}\"); void Main() {{ Video.Init(); Sprite.Draw(Marker, 0, 0, 0); }}";

    // A strip drawn with a counter shows frame 0 and then nothing, which the build cannot refuse: the counter may stay at 0.
    [Fact]
    public void A_picture_drawn_with_a_frame_computed_at_run_time_warns_that_it_has_only_one()
    {
        var directory = DirectoryWith("strip.png", TestPng.EncodeRgba(32, 8, new byte[32 * 8 * 4]));
        TestSprite.Write(Path.Combine(directory, "hero.aseprite"), 8, 8, 1, (_, _) => (255, 255, 255));
        IEnumerable<string> Warnings(string draw) =>
            Target.Build($"import RetroSharp.Portable2D; SpriteAsset Strip = Sprite.Asset(\"strip.png\"); SpriteAsset Hero = Sprite.Asset(\"hero.aseprite\"); void Actor(SpriteAsset art, u8 frame) {{ Sprite.Draw(art, 0, 0, frame); }} void Main() {{ Video.Init(); u8 at = 0; while (true) {{ at = (at + 1) & 1; {draw} Video.WaitVBlank(); }} }}", directory)
                .Warnings.Where(warning => warning.Contains("Sprite.Draw", StringComparison.Ordinal)).Select(warning => warning[warning.IndexOf("'Sprite.Draw'", StringComparison.Ordinal)..]);

        Assert.Equal(
            ["'Sprite.Draw' argument 4 is a frame computed at run time of sprite 'Strip', of which only frame 0 shows. Use frame 0, or draw the others in an Aseprite file: 'strip.png' is one still picture."],
            Warnings("Sprite.Draw(Strip, 0, 0, at);"));
        Assert.Empty(Warnings("Sprite.Draw(Strip, 0, 0, 0);"));
        Assert.Empty(Warnings("Sprite.Draw(Hero, 0, 0, at);"));
        // One call that draws either: the frame is the other sprite's.
        Assert.Empty(Warnings("Actor(Strip, 0); Actor(Hero, at);"));
        Assert.Empty(Warnings("Sprite.Draw(at == 0 ? Strip : Hero, 0, 0, at);"));
    }

    // The shared file of Pip and a picture without tags.
    private static string PipDirectory()
    {
        var directory = DirectoryWith("other.png", TestPng.EncodeRgba(8, 8, new byte[8 * 8 * 4]));
        File.Copy(TestRepository.Path("samples/named-animations/assets/sprites/pip.aseprite"), Path.Combine(directory, "pip.aseprite"));
        return directory;
    }

    private static string DirectoryWith(string file, string content) => DirectoryWith(file, System.Text.Encoding.UTF8.GetBytes(content));

    private static string DirectoryWith(string file, byte[] content)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.SpriteAssetDiagnostics", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, file), content);
        return directory;
    }

    private string Rejection(string source, string directory, string? code = null) =>
        code is null
            ? Assert.ThrowsAny<InvalidOperationException>(() => Target.Compile(source, directory)).Message
            : DiagnosticAssert.ThrowsCode(() => Target.Compile(source, directory), code).Message;
}
