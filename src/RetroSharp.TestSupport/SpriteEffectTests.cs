namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Sprite effects, the same on every target (#2400): a sprite drawn with Effect.Blink is shown 4 frames and hidden 4
/// while another sprite stays; the effect may be chosen at run time; Flash and Glow draw as Blink with a warning when no
/// sprite palette is left for them, as on every target whose draws use every sprite palette, for a draw whose effect can
/// be one of them; a constant FadeOut or FadeIn is an error that names Screen.Play; and a draw with Effect.None is the
/// draw without it.
/// Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class SpriteEffectTests
{
    private const int BlinkSide = 80;
    private const string Named = "Draw";
    private const string Transformed = "DrawTransformed";
    private const string World = "DrawWorld";

    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void A_blinking_sprite_is_shown_4_frames_and_hidden_4_while_another_stays()
    {
        var frames = Observe(Source("Effect.Blink", Transformed), 60);

        Assert.All(frames, frame => Assert.True(frame.Steady, "the sprite drawn without an effect stays"));
        Assert.Contains(frames, frame => frame.Blinking);
        Assert.Contains(frames, frame => !frame.Blinking);
        Assert.True(RunLengths([.. frames.Select(frame => frame.Blinking)]).Skip(1).SkipLast(1).Count() >= 4, "several full runs are observed");
        Assert.All(RunLengths([.. frames.Select(frame => frame.Blinking)]).Skip(1).SkipLast(1), length => Assert.Equal(4, length));
    }

    [Fact]
    public void An_effect_chosen_at_run_time_blinks_only_while_it_is_blink()
    {
        var frames = Observe(Source("mode > 0 ? Effect.Blink : Effect.None", World), 90);

        // The game sets its mode at update 30: before it the sprite is drawn as it is without an effect.
        Assert.All(frames.Take(15), frame => Assert.True(frame.Blinking));
        Assert.Contains(frames.Skip(40), frame => !frame.Blinking);
        Assert.Contains(frames.Skip(40), frame => frame.Blinking);
    }

    // An effect computed from a field, or read from an array at an index a field holds, reaches the draw too: mode
    // makes the first Flash and then Glow, the second Blink and then Flash.
    [Theory]
    [InlineData("Effect.Flash")]
    [InlineData("Effect.Glow")]
    [InlineData("(Effect)(mode + 2)")]
    [InlineData("effects[mode]")]
    public void Flash_and_glow_draw_as_blink_and_the_build_warns_when_the_draws_use_every_sprite_palette(string effect)
    {
        var fixture = ManagedGameFixture.DirectoryPath("transitions");
        var blink = Observe(Source("Effect.Blink", palettes: Target.SpritePaletteSlots), 40);
        var source = Source(effect, palettes: Target.SpritePaletteSlots, start: "effects[0] = Effect.Blink; effects[1] = Effect.Flash;");

        var build = Target.Build(source, fixture);
        var shown = Observe(source, 40);

        Assert.Equal(blink, shown);
        var warning = Assert.Single(build.Warnings, warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
        Assert.Contains("draws as Effect.Blink", warning, StringComparison.Ordinal);
        Assert.Contains("Screen.Play(Effect.Flash, frames)", warning, StringComparison.Ordinal);
        Assert.DoesNotContain(
            Target.Build(Source("Effect.Blink", palettes: Target.SpritePaletteSlots), fixture).Warnings,
            other => other.Contains("Sprite effects", StringComparison.Ordinal));
    }

    // A stored effect can hold any member, so its draw can ask for Flash or Glow; a choice between constants that are
    // neither cannot.
    [Theory]
    [InlineData("stored", true)]
    [InlineData("mode > 0 ? Effect.Blink : Effect.None", false)]
    public void A_draw_warns_when_its_effect_can_be_flash_or_glow_and_the_draws_use_every_sprite_palette(string effect, bool warns)
    {
        var build = Target.Build(Source(effect, palettes: Target.SpritePaletteSlots), ManagedGameFixture.DirectoryPath("transitions"));

        Assert.Equal(warns, build.Warnings.Any(warning => warning.Contains("Sprite effects", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_flash_draw_in_a_method_the_game_never_calls_builds_without_the_warning()
    {
        var unused = "void Unused() { Sprite.Draw(Hero, 24, 64, 0, effect: Effect.Flash); }";

        var build = Target.Build(Source("Effect.Blink", palettes: Target.SpritePaletteSlots, members: unused), ManagedGameFixture.DirectoryPath("transitions"));

        Assert.DoesNotContain(build.Warnings, warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
    }

    [Fact]
    public void A_draw_that_can_choose_a_stored_glow_or_a_number_converted_to_effect_builds_with_one_warning()
    {
        var fixture = ManagedGameFixture.DirectoryPath("transitions");

        var stored = Target.Build(Source("mode > 0 ? Effect.Blink : stored", World, "Effect.Glow", Target.SpritePaletteSlots), fixture);
        var converted = Target.Build(Source("(Effect)mode", World, palettes: Target.SpritePaletteSlots), fixture);

        Assert.Single(stored.Warnings, warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
        Assert.Single(converted.Warnings, warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Effect.FadeOut", Named, "FadeOut")]
    [InlineData("Effect.FadeIn", Named, "FadeIn")]
    [InlineData("Effect.FadeOut", Transformed, "FadeOut")]
    [InlineData("Effect.FadeIn", World, "FadeIn")]
    [InlineData("4", Named, "FadeOut")]
    public void A_constant_screen_effect_fails_pointing_to_Screen_Play(string written, string form, string effect)
    {
        var error = DiagnosticAssert.ThrowsCode(() =>
            Target.Compile(Source(written, form), ManagedGameFixture.DirectoryPath("transitions")), DiagnosticCodes.PluginSourceError);

        Assert.Contains($"Screen.Play(Effect.{effect}, frames)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_screen_effect_chosen_at_run_time_draws_the_sprite_as_it_is_without_an_effect()
    {
        var frames = Observe(Source("mode > 0 ? Effect.FadeOut : Effect.None"), 60);

        Assert.All(frames, frame => Assert.True(frame.Blinking && frame.Steady));
    }

    [Theory]
    [InlineData("void Paint(Effect mode = Effect.Blink) { Sprite.Draw(Hero, 24, 64, 0, effect: mode); }", "Paint();")]
    [InlineData("""
        interface IPaint { void Paint(Effect mode); }
        struct First : IPaint { void Paint(Effect mode) { Sprite.Draw(Hero, 24, 64, 0, effect: mode); } }
        struct Second : IPaint { void Paint(Effect mode) { Sprite.Draw(Hero, 36, 64, 0, effect: mode); } }
        union Brush(First, Second) : IPaint;
        """, "First first; Brush brush = first; brush.Paint(Effect.Blink);")]
    public void Only_blink_needs_a_clock_through_an_omitted_argument_or_a_union(string declaration, string call)
    {
        var source = Source("Effect.Blink")
            .Replace("struct BlinkingGame", declaration + "\nstruct BlinkingGame", StringComparison.Ordinal)
            .Replace(Call("Effect.Blink", Named), call, StringComparison.Ordinal);

        var frames = Observe(source, 30);
        var plain = Target.Build(source.Replace("Effect.Blink", "Effect.None", StringComparison.Ordinal), ManagedGameFixture.DirectoryPath("transitions"));

        Assert.All(frames, frame => Assert.True(frame.Steady));
        Assert.Contains(frames, frame => frame.Blinking);
        Assert.Contains(frames, frame => !frame.Blinking);
        Assert.DoesNotContain("__rs_clock::ticks", plain.Symbols, StringComparison.Ordinal);
    }


    [Fact]
    public void A_physical_wait_publishes_the_draw_without_advancing_the_blink_clock()
    {
        var source = Source("Effect.Blink")
            .Replace("void Main()", """[intrinsic("vblank_wait")] extern void Wait(); void Main()""", StringComparison.Ordinal)
            .Replace("Game.Run(ref game);", "Video.Init(); while (true) { game.Draw(); Wait(); game.Draw(); Video.WaitVBlank(); }", StringComparison.Ordinal);

        var frames = Observe(source, 72);

        Assert.All(frames, frame => Assert.True(frame.Steady));
        var runs = RunLengths([.. frames.Select(frame => frame.Blinking)]).Skip(1).SkipLast(1).ToArray();
        Assert.True(runs.Length >= 4);
        Assert.All(runs, length => Assert.Equal(8, length));
    }

    [Fact]
    public void Only_a_draw_that_uses_an_effect_needs_the_clock_byte()
    {
        var fixture = ManagedGameFixture.DirectoryPath("transitions");
        var plain = Target.Build(Source("Effect.None"), fixture);
        var blinking = Target.Build(Source("Effect.Blink"), fixture);

        // The build's debug symbols expose the byte's RAM cost even when the draw never blinks.
        Assert.DoesNotContain("__rs_clock::ticks", plain.Symbols, StringComparison.Ordinal);
        Assert.Contains("__rs_clock::ticks", blinking.Symbols, StringComparison.Ordinal);
    }

    [Fact]
    public void A_draw_with_effect_none_builds_the_rom_of_the_draw_without_an_effect()
    {
        var fixture = ManagedGameFixture.DirectoryPath("transitions");

        var without = Target.Compile(Source(null), fixture);
        var withNone = Target.Compile(Source("Effect.None"), fixture);

        Assert.Equal(without, withNone);
    }

    // Frame budget validation once followed every path through conditional draws in a row, so its time doubled with
    // each draw (#2405).
    [Fact]
    public void Forty_conditional_draws_in_a_row_compile_about_as_fast_as_four()
    {
        var directory = TestTemp.NewDirectory("RetroSharp.SpriteEffect").FullName;
        TestSprite.Write(Path.Combine(directory, "tiny.png"), 8, 8, 1, (_, _) => (145, 190, 132));
        var four = ConditionalDraws(4);
        var forty = ConditionalDraws(40);

        BuildTime.StaysInProportion(run => Target.Compile($"{four}// {run}", directory), run => Target.Compile($"{forty}// {run}", directory), "Forty conditional draws in a row");
    }

    private static string ConditionalDraws(int count) => TinyDrawsSource(string.Concat(Enumerable.Range(0, count).Select(i => i % 2 == 0
        ? $"if (updates > {i}) {{ Sprite.Draw(Tiny, 8, {i * 4}, 0); }}\n"
        : $"Sprite.Draw(Tiny, 8, {i * 4}, 0, effect: updates > {i} ? Effect.Blink : Effect.None);\n")));

    // A managed game whose Draw is the given statements, with 8x8 sprites.
    private static string TinyDrawsSource(string draws) => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Tiny = Sprite.Asset("tiny.png");
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        struct ManyDraws : IGame
        {
            u8 updates;

            void Start() { }

            void Update() { updates += 1; }

            void Draw()
            {
                {{draws}}
            }
        }

        void Main()
        {
            ManyDraws game;
            Game.Run(ref game);
        }
        """;

    private (bool Blinking, bool Steady)[] Observe(string source, int count)
    {
        var run = Target.Run(source, ManagedGameFixture.DirectoryPath("transitions"));
        var frames = new List<(bool Blinking, bool Steady)>();
        for (var frame = 1; frame <= count + 10; frame++)
        {
            run.RunFrames(frame);

            // The first frames draw nothing while the game starts.
            if (frame > 10)
            {
                var cells = run.ShownSprites;
                frames.Add((cells.Any(cell => cell.X < BlinkSide), cells.Any(cell => cell.X >= BlinkSide)));
            }
        }

        run.AssertVideoSafe();
        return [.. frames];
    }

    private static IEnumerable<int> RunLengths(bool[] values)
    {
        var length = 0;
        for (var i = 0; i < values.Length; i++)
        {
            length++;
            if (i + 1 == values.Length || values[i + 1] != values[i])
            {
                yield return length;
                length = 0;
            }
        }
    }

    // The draw of the sprite with the effect: the effect named on Draw, or by position on the other two calls.
    private static string Call(string? effect, string form) => (effect, form) switch
    {
        (null, _) => "Sprite.Draw(Hero, 24, 64, 0);",
        (_, Transformed) => $"Sprite.DrawTransformed(Hero, 24, 64, 0, false, false, 0, {effect});",
        (_, World) => $"Sprite.DrawWorld(Hero, 24, 64, 0, false, 0, {effect});",
        _ => $"Sprite.Draw(Hero, 24, 64, 0, effect: {effect});",
    };

    // A managed game that draws a sprite with the effect at the left and, at the right, one without it in each of the
    // first palettes sprite palettes, and has the given members and start; mode is 0 until update 30.
    protected static string Source(string? effect, string form = Named, string storedValue = "Effect.Blink", int palettes = 1, string members = "", string start = "") => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png");
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);
        {{string.Concat(Enumerable.Range(1, palettes - 1).Select(slot => $"SpritePalette Sprites{slot} = Palette.Sprite({slot}, 0, 1, 2, 3);\n"))}}

        struct BlinkingGame : IGame
        {
            u8 updates;
            u8 mode;
            Effect stored;
            Effect effects[2];

            void Start() { {{start}} }

            {{members}}

            void Update()
            {
                updates += 1;
                if (updates == 30) { mode = 1; stored = {{storedValue}}; }
            }

            void Draw()
            {
                {{Call(effect, form)}}
                Sprite.Draw(Hero, 120, 64, 0);
                {{string.Concat(Enumerable.Range(1, palettes - 1).Select(slot => $"Sprite.Draw(Hero, 120, {64 + (20 * slot)}, 0, false, {slot});\n"))}}
            }
        }

        void Main()
        {
            BlinkingGame game;
            Game.Run(ref game);
        }
        """;
}
