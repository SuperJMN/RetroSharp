namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Sprite effects on the Master System and the Game Gear: the cases every target shares come from
/// <see cref="SpriteEffectTests"/>. Their sprites share one palette, so a draw with Flash or Glow shows a copy of its
/// sprite's tiles in sprite palette entries no other sprite shows, whose colors the effect changes alone (#4637): the
/// other drawing of the same sprite keeps its colors.
/// </summary>
public abstract class MasterSystemFamilySpriteEffectTests : SpriteEffectTests
{
    [Fact]
    public void A_flashing_sprite_is_shown_white_while_another_drawing_of_its_sprite_keeps_its_colors()
    {
        var colors = Observe(Source("Effect.None"), 1).Frames[0].Steady;
        var source = Source("Effect.Flash");

        var (frames, white, _) = Observe(source, 40);

        Assert.NotEqual(new[] { white }, colors);
        Assert.All(frames, frame => Assert.Equal(new[] { white }, frame.Effect));
        Assert.All(frames, frame => Assert.Equal(colors, frame.Steady));
        Assert.DoesNotContain(Target.Build(source, Fixture).Warnings, warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
    }

    // The glow lightens the sprite's colors by 0, 1 and 2 levels, 4 frames each, so it shows its own colors among two
    // lighter tones, with or without a screen effect in the program, which then shows the colors it prepares.
    [Theory]
    [InlineData("")]
    [InlineData("Screen.Play(Effect.FadeIn, 1);")]
    public void A_glowing_sprite_cycles_through_lighter_tones_of_its_colors_while_another_drawing_of_its_sprite_keeps_them(string start)
    {
        var colors = Observe(Source("Effect.None", start: start), 1).Frames[0].Steady;

        var frames = Observe(Source("Effect.Glow", start: start), 48).Frames;

        Assert.All(frames, frame => Assert.Equal(colors, frame.Steady));
        Assert.Contains(frames, frame => frame.Effect.SequenceEqual(colors));
        Assert.Equal(3, frames.Select(frame => string.Join(",", frame.Effect)).Distinct().Count());
    }

    // The flash darkens as the white of the other drawing of the sprite does, at each level of the fade.
    [Fact]
    public void A_screen_fade_darkens_a_flashing_sprite_and_the_others_together()
    {
        var (frames, white, black) = Observe(Source("Effect.Flash", start: "Screen.Play(Effect.FadeOut, 40);"), 60);

        Assert.Contains(frames, frame => frame.Effect is [var effect] && effect != white && effect != black);
        Assert.All(frames, frame => Assert.Equal(frame.Steady.Max(), Assert.Single(frame.Effect)));
        Assert.Equal(new[] { black }, frames[^1].Effect);
        Assert.Equal(new[] { black }, frames[^1].Steady);
    }

    // Four declared sprite palettes fix all 16 entries, so none is left for the colors of the flashing sprite.
    [Fact]
    public void A_flash_blinks_and_the_warning_says_no_sprite_palette_entry_is_left_when_the_declared_palettes_take_them_all()
    {
        var build = Target.Build(Source("Effect.Flash", palettes: 4), Fixture);

        var warning = Assert.Single(build.Warnings, warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
        Assert.Contains("Flash and Glow change sprite palette entries no other sprite shows", warning, StringComparison.Ordinal);
    }

    // A sprite palette entry the program sets before its loop keeps its color: the flash takes other entries.
    [Fact]
    public void A_flash_keeps_off_a_sprite_palette_entry_the_program_sets()
    {
        var steady = Target.Run(Written("Effect.None", 31), Fixture);
        steady.RunFrames(20);

        var (frames, white, _) = Observe(Written("Effect.Flash", 31), 10, out var shown);

        Assert.All(frames, frame => Assert.Equal(new[] { white }, frame.Effect));
        Assert.Equal(steady.ShownColors[31], shown[31]);
    }

    // With the sprite palette's upper eight entries set by the program, the glow lightens entries among the lower eight,
    // and the background's entries keep their colors.
    [Fact]
    public void A_glow_in_the_lower_sprite_palette_entries_cycles_through_lighter_tones()
    {
        var upper = Enumerable.Range(24, 8).ToArray();
        var steady = Target.Run(Written("Effect.None", upper), Fixture);
        steady.RunFrames(20);
        var colors = Observe(Written("Effect.None", upper), 1).Frames[0].Steady;

        var frames = Observe(Written("Effect.Glow", upper), 48, out var shown).Frames;

        Assert.All(frames, frame => Assert.Equal(colors, frame.Steady));
        Assert.Equal(3, frames.Select(frame => string.Join(",", frame.Effect)).Distinct().Count());
        Assert.Equal(steady.ShownColors.Take(16), shown.Take(16));
    }

    // A game that draws its hero with effect, and again at the right without one, after setting entries.
    private static string Written(string effect, params int[] entries) => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);

        void Main()
        {
            Video.Init();
            {{string.Concat(entries.Select(entry => $"Palette.Set({entry}, 0x30);\n"))}}
            while (true)
            {
                Sprite.Draw(Hero, 24, 64, 0, effect: {{effect}});
                Sprite.Draw(Hero, 120, 64, 0);
                Video.WaitVBlank();
            }
        }
        """;

    private static string Fixture => ManagedGameFixture.DirectoryPath("transitions");

    // From frame 11, when the game draws: the colors the pixels of the sprite drawn with the effect show (none when it is
    // hidden) and those of the steady one, at the right, each ordered; and the target's white and black.
    private ((int[] Effect, int[] Steady)[] Frames, int White, int Black) Observe(string source, int count) => Observe(source, count, out _);

    // As above, with the colors the screen shows after the last frame.
    private ((int[] Effect, int[] Steady)[] Frames, int White, int Black) Observe(string source, int count, out IReadOnlyList<int> shown)
    {
        var run = Target.Run(source, Fixture);
        var frames = new List<(int[] Effect, int[] Steady)>();
        for (var frame = 1; frame <= count + 10; frame++)
        {
            run.RunFrames(frame);
            if (frame > 10)
            {
                int[] Colors(bool left) =>
                [
                    .. run.ShownSprites
                        .Where(cell => cell.X < 80 == left)
                        .SelectMany(cell => from y in Enumerable.Range(0, 8) from x in Enumerable.Range(0, 8) select run.SpritePixelColor(cell, x, y))
                        .Where(color => color >= 0)
                        .Distinct()
                        .Order(),
                ];
                frames.Add((Colors(left: true), Colors(left: false)));
            }
        }

        run.AssertVideoSafe();
        shown = run.ShownColors;
        return ([.. frames], run.White, run.Black);
    }
}

/// <summary>Sprite effects on the Master System.</summary>
public sealed class MasterSystemSpriteEffectTests : MasterSystemFamilySpriteEffectTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>Sprite effects on the Game Gear.</summary>
public sealed class GameGearSpriteEffectTests : MasterSystemFamilySpriteEffectTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
