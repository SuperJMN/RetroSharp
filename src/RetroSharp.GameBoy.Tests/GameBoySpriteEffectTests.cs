namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Sprite effects on the Game Boy: the cases every target shares come from <see cref="SpriteEffectTests"/>. With an
/// object palette no draw uses (#2403), a sprite drawn with Flash or Glow is shown on every frame in that palette, whose
/// colors are the effect's, while the other sprites keep theirs, and a screen fade darkens both.
/// </summary>
public sealed class GameBoySpriteEffectTests : SpriteEffectTests
{
    private const int White = 0x00;
    private const int Black = 0xFF;
    private const int Hidden = -1;

    // OBP1: the object palette no draw of Source uses, so its Flash and Glow show there.
    private const ushort FreePalette = 0xFF49;

    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    // Camera.Follow settles the boot scene before showing it. Its waits with the LCD
    // off must leave the sprite effect at its first step for the first visible frame.
    [Fact]
    public void Settling_the_camera_with_the_lcd_off_does_not_step_the_blink_clock()
    {
        using var fixture = new CameraFollowFixture();
        TestPng.Write(Path.Combine(fixture.DirectoryPath, "dot.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
        var source = CameraFollowFixture.ManagedFollowRegression("", "")
            .Replace("struct Target", """SpriteAsset Dot = Sprite.Asset("dot.png", 8, 8); struct Target""", StringComparison.Ordinal)
            .Replace("void Draw() { }", "void Draw() { Sprite.Draw(Dot, 24, 24, 0, effect: Effect.Blink); }", StringComparison.Ordinal);
        var build = Target.Build(source, fixture.DirectoryPath);
        var clock = Assert.Single(SymbolFileProjection.ParseSymbols(build.Symbols), symbol => symbol.Key.EndsWith("__rs_clock::ticks", StringComparison.Ordinal)).Value.Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.TracedWramBytes.Add(checked((ushort)clock));
        cpu.RunFrames(40);

        var firstPicture = cpu.IoWrites.First(write => write.Register == 0xFF40 && (write.Value & 0x80) != 0);
        Assert.Contains(cpu.WramByteWrites, write => write.Cycles > firstPicture.Cycles && write.Value == 1);
        Assert.DoesNotContain(cpu.WramByteWrites, write => write.Cycles < firstPicture.Cycles && write.Value != 0);
    }

    // A Flash computed from a field, or read from an array at an index a field holds, shows the same.
    [Theory]
    [InlineData("Effect.Flash")]
    [InlineData("(Effect)(phase + 2)")]
    [InlineData("effects[phase]")]
    public void A_flashing_sprite_is_shown_white_on_every_frame_while_another_keeps_its_colors(string flash)
    {
        var colors = Observe(Source("Effect.None"), 1)[0].Steady;
        var source = Source(flash, start: "effects[0] = Effect.Flash;");

        var frames = Observe(source, 40);

        Assert.NotEqual(White, colors);
        Assert.All(frames, frame => Assert.Equal((White, colors), (frame.Effect, frame.Steady)));
        Assert.DoesNotContain(
            Target.Build(source, ManagedGameFixture.DirectoryPath("transitions")).Warnings,
            warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
    }

    [Fact]
    public void A_flash_drawn_in_one_frame_shows_white_in_that_frame()
    {
        var frames = Observe(Source("updates == 30 ? Effect.Flash : Effect.None"), 60);

        Assert.Contains(frames, frame => frame.Effect == White);
    }

    // A game with its own loop has no Game.Run: its frame waits step the effects all the same.
    [Fact]
    public void A_glow_drawn_in_a_loop_of_the_games_own_changes_tone()
    {
        var source = Source("Effect.Glow").Replace(
            "Game.Run(ref game);",
            "Video.Init();\n    while (true) { game.Draw(); Video.WaitVBlank(); }",
            StringComparison.Ordinal);

        var frames = Observe(source, 40);

        Assert.True(frames.Select(frame => frame.Effect).Distinct().Count() > 1);
    }

    // Video.Init is optional on the Game Boy: a loop of the game's own that never calls it glows in the same tones, and
    // its steady sprite keeps the same colors, as a game Game.Run runs (#4954).
    [Fact]
    public void A_glow_drawn_in_a_loop_of_the_games_own_without_Video_Init_keeps_the_scenes_colors()
    {
        var managed = Observe(Source("Effect.Glow"), 40);
        var source = Source("Effect.Glow").Replace(
            "Game.Run(ref game);",
            "while (true) { game.Draw(); Video.WaitVBlank(); }",
            StringComparison.Ordinal);
        Assert.DoesNotContain("Game.Run", source, StringComparison.Ordinal);

        var frames = Observe(source, 40);

        Assert.Equal(managed.Select(frame => frame.Steady).Distinct(), frames.Select(frame => frame.Steady).Distinct());
        Assert.Equal(managed.Select(frame => frame.Effect).Distinct().Order(), frames.Select(frame => frame.Effect).Distinct().Order());
    }

    // A Glow drawn only now and then costs nothing in the other frames (#4636): its palette is written only in the frames
    // that draw it and the one after, which gives the palette back the colors it glows from. The last frames flash, so
    // the palette shows white, never its colors, before that.
    [Fact]
    public void A_glow_drawn_only_in_some_frames_writes_its_palette_only_then_and_leaves_it_in_its_colors()
    {
        var build = Target.Build(Source("updates < 30 ? Effect.None : updates < 58 ? Effect.Glow : updates < 60 ? Effect.Flash : Effect.None"), ManagedGameFixture.DirectoryPath("transitions"));
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        var frames = new List<(bool Glows, bool Written)>();
        // The first frames draw nothing while the game starts.
        cpu.RunFrames(10);
        for (var frame = 11; frame <= 130; frame++)
        {
            var before = cpu.IoWrites.Count;
            cpu.RunFrames(frame);
            var glows = Pieces(cpu.OamDmaTransfers[^1].SourceSnapshot).Any(piece => piece.X < 80 && piece.Palette == FreePalette);
            frames.Add((glows, cpu.IoWrites.Skip(before).Any(write => write.Register == FreePalette && write.LcdEnabled)));
        }

        var first = frames.FindIndex(frame => frame.Glows);
        var last = frames.FindLastIndex(frame => frame.Glows);
        Assert.True(first > 5 && last - first >= 16 && last < 100, "the glow is drawn over a whole cycle of its tones, with frames before and after it");
        Assert.All(frames.Select((frame, index) => (frame.Written, index)).Where(frame => frame.Written), frame => Assert.InRange(frame.index, first - 1, last + 2));
        Assert.Equal(cpu.IoRegister(0xFF48), cpu.IoRegister(FreePalette));
    }

    [Fact]
    public void An_effect_chosen_at_run_time_blinks_while_it_is_blink_shows_white_while_it_is_flash_and_glows_after()
    {
        var colors = Observe(Source("Effect.None"), 1)[0].Steady;

        var frames = Observe(Source("updates < 40 ? Effect.Blink : updates < 70 ? Effect.Flash : Effect.Glow"), 100);

        Assert.Contains(frames.Take(20), frame => frame.Effect == Hidden);
        Assert.All(frames.Take(20), frame => Assert.Contains(frame.Effect, new[] { Hidden, colors }));
        Assert.All(frames.Skip(36).Take(20), frame => Assert.Equal((White, colors), (frame.Effect, frame.Steady)));
        Assert.Contains(frames.Skip(70), frame => frame.Effect == colors);
        Assert.All(frames.Skip(70), frame => Assert.DoesNotContain(frame.Effect, new[] { Hidden, White }));
    }

    [Fact]
    public void A_glowing_sprite_is_shown_on_every_frame_in_tones_that_cycle_every_16_frames()
    {
        var colors = Observe(Source("Effect.None"), 1)[0].Steady;

        var frames = Observe(Source("Effect.Glow"), 64);

        Assert.All(frames, frame => Assert.Equal(colors, frame.Steady));
        Assert.All(frames, frame => Assert.NotEqual(Hidden, frame.Effect));
        Assert.Contains(frames, frame => frame.Effect == colors);
        Assert.True(frames.Select(frame => frame.Effect).Distinct().Count() == 3, "the glow shows its colors lightened by 0, 1 and 2 shades");
        Assert.All(frames.Skip(16), (frame, index) => Assert.Equal(frames[index].Effect, frame.Effect));
    }

    [Fact]
    public void A_screen_fade_darkens_a_flashing_sprite_and_the_others_together()
    {
        var colors = Observe(Source("Effect.None"), 1)[0].Steady;

        var frames = Observe(Source("Effect.Flash", "if (updates == 20) { Screen.Play(Effect.FadeOut, 16); }"), 80);

        Assert.All(frames, frame => Assert.NotEqual(Hidden, frame.Effect));
        Assert.Equal((White, colors), (frames[0].Effect, frames[0].Steady));
        Assert.Contains(frames, frame => frame.Steady != colors && frame.Steady != Black && frame.Effect is not White and not Black && frame.Effect != frame.Steady);
        Assert.Equal((Black, Black), (frames[^1].Effect, frames[^1].Steady));
    }

    [Fact]
    public void A_sprite_whose_effect_is_a_field_of_an_array_element_flashes_while_another_element_keeps_its_colors()
    {
        var colors = Observe(Source("Effect.None"), 1)[0].Steady;
        var enemies = """
            enemies[0].x = 24; enemies[0].y = 64; enemies[0].fx = Effect.Flash;
            enemies[1].x = 120; enemies[1].y = 64; enemies[1].fx = Effect.None;
            """;

        var frames = Observe(Game("for (u8 i in 0..2) { Sprite.Draw(Hero, enemies[i].x, enemies[i].y, 0, effect: enemies[i].fx); }", start: enemies), 24);

        Assert.All(frames, frame => Assert.Equal((White, colors), (frame.Effect, frame.Steady)));
    }

    [Fact]
    public void A_glowing_sprite_glows_from_its_own_palette_when_a_flashing_one_names_another()
    {
        var draws = """
            Sprite.Draw(Hero, 24, 64, 0, false, 1, {0});
            Sprite.Draw(Hero, 120, 64, 0);
            if (updates > 200) { Sprite.Draw(Hero, 24, 100, 0, effect: Effect.Flash); }
            """;
        var own = Observe(Game(draws.Replace("{0}", "Effect.None", StringComparison.Ordinal)), 1)[0];

        var frames = Observe(Game(draws.Replace("{0}", "Effect.Glow", StringComparison.Ordinal)), 40);

        Assert.NotEqual(own.Steady, own.Effect);
        Assert.Contains(frames, frame => frame.Effect == own.Effect);
    }

    [Fact]
    public void With_both_object_palettes_drawn_a_flash_blinks_and_the_warning_says_to_leave_a_palette_slot_unused()
    {
        var draws = """
            Sprite.Draw(Hero, 24, 64, 0, effect: Effect.Flash);
            Sprite.Draw(Hero, 120, 64, 0);
            Sprite.Draw(Hero, 120, 100, 0, false, 1);
            """;

        var build = Target.Build(Game(draws), ManagedGameFixture.DirectoryPath("transitions"));

        var warning = Assert.Single(build.Warnings, warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
        Assert.Contains(
            "because the program's draws use every sprite palette, and Flash and Glow change the colors of a palette no draw uses. Leave one paletteSlot unused",
            warning,
            StringComparison.Ordinal);
    }

    // From frame 11, when the game draws: the colors of the object palette the sprite drawn with the effect shows in
    // (Hidden when no piece of it is shown) and those of the steady sprite's. Every write of an object palette is in a
    // vertical blank, and each palette has one writer: one write at most in each vertical blank.
    private (int Effect, int Steady)[] Observe(string source, int count)
    {
        var build = Target.Build(source, ManagedGameFixture.DirectoryPath("transitions"));
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        var frames = new List<(int Effect, int Steady)>();
        for (var frame = 1; frame <= count + 10; frame++)
        {
            cpu.RunFrames(frame);
            if (frame > 10)
            {
                var pieces = Pieces(cpu.OamDmaTransfers[^1].SourceSnapshot).ToArray();
                int Colors(bool left) => pieces.Where(piece => piece.X < 80 == left).Select(piece => (int)cpu.IoRegister(piece.Palette)).DefaultIfEmpty(Hidden).First();
                frames.Add((Colors(left: true), Colors(left: false)));
            }
        }

        var palettes = cpu.IoWrites.Where(write => write.Register is 0xFF48 or 0xFF49 && write.LcdEnabled).ToArray();
        Assert.DoesNotContain(palettes, write => write.Ly < 144);
        Assert.All(palettes.GroupBy(write => (write.Register, write.Cycles / GameBoyTestCpu.DmgCyclesPerFrame)), writes => Assert.Single(writes));
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        return [.. frames];
    }

    // The shown pieces of an OAM table: their screen x and the register of the object palette their attribute selects.
    private static IEnumerable<(int X, ushort Palette)> Pieces(byte[] oam) =>
        Enumerable.Range(0, 40)
            .Where(slot => oam[slot * 4] is > 0 and < 160 && oam[(slot * 4) + 1] is > 0 and < 168)
            .Select(slot => (oam[(slot * 4) + 1] - 8, (ushort)((oam[(slot * 4) + 3] & 0x10) != 0 ? 0xFF49 : 0xFF48)));

    // A managed game that draws a sprite with the effect at the left and one without it at the right, both in slot 0.
    private static string Source(string effect, string update = "", string start = "") =>
        Game($"Sprite.Draw(Hero, 24, 64, 0, effect: {effect});\nSprite.Draw(Hero, 120, 64, 0);", update, start);

    // A managed game with the given draws, its updates counted, and a second object palette, darker than the first.
    private static string Game(string draws, string update = "", string start = "") => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);
        SpritePalette Others = Palette.Sprite(1, 0, 3, 3, 3);

        struct Enemy { i16 x; i16 y; Effect fx; }

        struct EffectGame : IGame
        {
            u8 updates;
            u8 phase;
            Effect effects[2];
            Enemy enemies[2];

            void Start()
            {
                {{start}}
            }

            void Update()
            {
                updates += 1;
                {{update}}
            }

            void Draw()
            {
                {{draws}}
            }
        }

        void Main()
        {
            EffectGame game;
            Game.Run(ref game);
        }
        """;
}
