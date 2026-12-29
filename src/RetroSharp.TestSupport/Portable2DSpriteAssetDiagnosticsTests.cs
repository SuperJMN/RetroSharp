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

    [Fact]
    public void Sprite_asset_with_a_missing_file_names_the_target_and_the_file()
    {
        var message = Rejection(
            "import RetroSharp.Portable2D; SpriteAsset NonExistent = Sprite.Asset(\"assets/does-not-exist.png\"); void Main() { Video.Init(); Sprite.Draw(NonExistent, 16, 24, 0); }",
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
            $"{Target.Name} sprite asset '{file}' must be an .aseprite or a .png file.",
            Rejection(Draw(file), DirectoryWith(file, content), DiagnosticCodes.PluginSourceError));

    [Theory]
    [InlineData(0, 8, "")]
    [InlineData(8, 0, "")]
    [InlineData(0, 8, ", 8, 8")]
    [InlineData(12, 8, ", 8, 8")]
    [InlineData(8, 8, ", 8, 4")]
    [InlineData(8, 8, ", 16, 8")]
    public void Plugin_sprite_asset_frames_must_tile_the_image(int width, int height, string frames) =>
        Assert.Equal(
            "PNG sprite asset 'marker.png' requires matching positive frame width and height; omit both for one full-image frame.",
            Rejection(Draw("marker.png", frames), DirectoryWith("marker.png", TestPng.EncodeRgba(width, height, new byte[width * height * 4])), DiagnosticCodes.PluginSourceError));

    // The game is wrong, so the error is at the declaration, on every target.
    [Theory]
    [InlineData("Animation.Clip(Pip, \"wlak\")", DiagnosticCodes.PluginSourceError, "Animation clip 'Walk': 'pip.aseprite' has no tag 'wlak'; its tags are 'walk', 'rest'.")]
    [InlineData("Animation.Clip(Other, \"walk\")", DiagnosticCodes.PluginSourceError, "Animation clip 'Walk': 'other.png' has no tags; name the animation 'walk' with a tag of an Aseprite file.")]
    [InlineData("Animation.Clip(Pip)", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(\"walk\")", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(\"walk\", Pip)", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(Pip, \"walk\", 6)", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
    [InlineData("Animation.Clip(Strip, \"walk\")", DiagnosticCodes.ResourceFactoryArguments, TagForm)]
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
                 AnimationClip Strip = Animation.Clip(0, 6, 6);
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
        string Source(string frame) =>
            $$"""
              import RetroSharp.Portable2D;
              SpriteAsset Pip = Sprite.Asset("pip.aseprite");
              AnimationClip Walk = Animation.Clip(Pip, "walk");
              AnimationClip Rest = Animation.Clip(0, 6, 6);
              AnimationClip Still = Animation.Clip(0, 6);
              u8 Pick(u8 number) { return Animation.Pose(Walk, number); }
              u8 PickRest(u8 number) { return Animation.Pose(Rest, number); }
              void Main() { Video.Init(); u8 tick = 0; while (true) { tick += 1; Sprite.Draw(Pip, 40, 40, {{frame}}); Video.WaitVBlank(); } }
              """;

        // Only what is posed needs as many: a tag may be animated with other drawings.
        Target.Compile(Source("Animation.Frame(Walk, tick)"), directory);
        Assert.Equal(message, DiagnosticAssert.ThrowsAt(() => Target.Compile(Source(pose), directory), code, at).Message);
    }

    // At run time a position the tag does not have is frame 255, which a file with more frames would show.
    [Fact]
    public void A_run_time_pose_needs_a_frame_number_the_file_does_not_use()
    {
        const string Rejected = "'Animation.Pose' argument 2 is computed at run time, and 'meter.aseprite' has 256 frames: with more than 255, no number is left for a position the tag does not have. Move some frames to another sprite, or use a constant.";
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
                  void Main() { u8 at = 0; u8 shown = 0; while (true) { at += 1; shown += Animation.Pose(Level, {{index}}); Video.WaitVBlank(); } }
                  """,
                DirectoryWith("meter.aseprite", art.Tag("level", 0, 1).Encode()));
        }
    }

    [Fact]
    public void An_aseprite_sprite_with_sizes_is_told_to_leave_them_out() =>
        Assert.Equal(
            "Sprite asset 'Marker' takes its sizes from 'pip.aseprite': leave them out here. The canvas is the box; mark a smaller one in Aseprite with a slice named 'box'.",
            Rejection(Draw("pip.aseprite", ", 16, 16"), TestRepository.Path("samples/named-animations/assets/sprites"), DiagnosticCodes.PluginSourceError));

    private const string TagForm =
        "Animation clip 'Walk' takes a SpriteAsset declared at top level and the name of a tag of its file: Animation.Clip(Hero, \"walk\").";

    private static string Draw(string file, string frames = "") =>
        $"import RetroSharp.Portable2D; SpriteAsset Marker = Sprite.Asset(\"{file}\"{frames}); void Main() {{ Video.Init(); Sprite.Draw(Marker, 0, 0, 0); }}";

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
