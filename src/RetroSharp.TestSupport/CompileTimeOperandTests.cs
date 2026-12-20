namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A compile-time operand of an SDK call or a resource declaration takes any constant expression of the language
/// (#3564), on every target: a named constant of the top level or of a class, a constant expression, an enum member
/// under a cast and a <c>const string</c> build the ROM their literal builds. Each case is one reader of such operands,
/// written into a sample's file in place of the literal it reads, with the declarations it names, and built from the
/// sample's directory, where its paths start.
/// </summary>
public abstract class CompileTimeOperandTests
{
    internal abstract ITargetUnderTest Target { get; }

    public static TheoryData<string, string, string, string, string> Readers => new()
    {
        // The resource binder's integers and strings: a sprite's path and frame, a palette's slot and tones, a scene's path.
        {
            "samples/managed-world", "src/main.rcs",
            """
            SpriteAsset Hero = Sprite.Asset("../shared/managed-world/hero.png", 16, 16);
            BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
            SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

            SceneAsset Room = Scene.Load("../shared/managed-world/room.tmx");
            """,
            """
            const string HeroArt = "../shared/managed-world/hero.png";
            const u8 Frame = 16;
            static class Tones { const u8 Light = 1; const string Room = "../shared/managed-world/room.tmx"; }
            SpriteAsset Hero = Sprite.Asset(HeroArt, Frame, 8 + 8);
            BackgroundPalette Background = Palette.Background(Frame - 16, 0, Tones.Light, 2, 3);
            SpritePalette Sprites = Palette.Sprite(0, 0, 0, Tones.Light, 1 + 2);

            SceneAsset Room = Scene.Load(Tones.Room);
            """,
            ""
        },
        // An animation clip's frame and duration.
        {
            "samples/actor-framework", "actors.rcs",
            "AnimationClip ActorWalk = Animation.Clip(0, 16);",
            "static class Walk { const u8 First = 0; const u8 Ticks = 8; } AnimationClip ActorWalk = Animation.Clip(Walk.First, Walk.Ticks * 2);",
            ""
        },
        // The tile name of Scene.SetTile.
        {
            "samples/tile-switches", "gate.rcs",
            "Scene.SetTile(Gate.X, Gate.Y, \"sky\");",
            "Scene.SetTile(Gate.X, Gate.Y, Tiles.Open);",
            "static class Tiles { const string Open = \"sky\"; }"
        },
        // The path of Scene.Strip, read after the fold.
        {
            "samples/world-strip", "strip.rcs",
            "Scene.Strip(\"assets/backgrounds/corridor.png\",",
            "Scene.Strip(CorridorArt,",
            "const string CorridorArt = \"assets/backgrounds/corridor.png\";"
        },
        // A target intrinsic's folded operand: the kind Scene.Collect takes, an enum member under a cast.
        {
            "samples/collectibles", "coins.rcs",
            "Scene.Collect(runner.x, runner.y, 16, 16, TileKind.Coin);",
            "Scene.Collect(runner.x, runner.y, 16, 16, (i16)TileKind.Coin);",
            ""
        },
    };

    [Theory]
    [MemberData(nameof(Readers))]
    public void A_constant_expression_builds_the_rom_its_literal_builds(string sample, string file, string literal, string constant, string declarations)
    {
        var directory = TestRepository.Path(sample);
        var source = File.ReadAllText(Path.Combine(directory, file));
        Assert.True(source.Contains(literal, StringComparison.Ordinal), $"{sample}/{file} no longer writes '{literal}', so this case no longer reads the operand it names.");

        Assert.Equal(Target.Compile(source, directory), Target.Compile(source.Replace(literal, constant, StringComparison.Ordinal) + "\n" + declarations, directory));
    }
}
