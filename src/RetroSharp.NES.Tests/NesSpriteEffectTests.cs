namespace RetroSharp.NES.Tests;

using RetroSharp.NES.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Sprite effects on the NES: the cases every target shares come from <see cref="SpriteEffectTests"/>. With a sprite
/// palette the placed draws leave unused (#2404), a sprite drawn with Flash or Glow is shown on every frame in that
/// palette, whose colors are the effect's, while the other sprites keep theirs, and a screen fade darkens both.
/// </summary>
public sealed class NesSpriteEffectTests : SpriteEffectTests
{
    private const int White = 0x303030;
    private const int Black = 0x0F0F0F;
    private const int Hidden = -1;
    private const string DeclaredPalettes = "SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);\nSpritePalette Others = Palette.Sprite(1, 0, 3, 3, 3);";

    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // A Flash read from an array at an index a field holds shows the same.
    [Theory]
    [InlineData("Effect.Flash")]
    [InlineData("effects[phase]")]
    public void A_flashing_sprite_is_shown_white_on_every_frame_while_another_keeps_its_colors(string flash)
    {
        var colors = Observe(Source("Effect.None"), 1).Frames[0].Steady;
        var source = Source(flash, start: "effects[0] = Effect.Flash;");

        var (frames, writes) = Observe(source, 40);

        Assert.NotEqual(White, colors);
        Assert.All(frames, frame => Assert.Equal((White, colors), (frame.Effect, frame.Steady)));

        // The palette's colors are written only when they change: white, in one frame boundary.
        Assert.Single(writes.GroupBy(write => write.Cycle * 3 / (341 * 262)));
        Assert.DoesNotContain(
            Target.Build(source, ManagedGameFixture.DirectoryPath("transitions")).Warnings,
            warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
    }

    [Fact]
    public void A_flash_drawn_in_one_frame_shows_white_in_that_frame()
    {
        var frames = Observe(Source("updates == 30 ? Effect.Flash : Effect.None"), 60).Frames;

        Assert.Contains(frames, frame => frame.Effect == White);
    }

    [Fact]
    public void A_glowing_sprite_lightens_its_colors_by_0_1_2_and_1_rows_4_frames_each()
    {
        var colors = Observe(Source("Effect.None"), 1).Frames[0].Steady;

        // 64 frames hold four whole cycles of 16, whatever frame the first starts at.
        var frames = Observe(Source("Effect.Glow"), 64).Frames;

        Assert.All(frames, frame => Assert.Equal(colors, frame.Steady));
        Assert.All(RunLengths([.. frames.Select(frame => frame.Effect)]).Skip(1).SkipLast(1), length => Assert.Equal(4, length));
        var shown = frames.GroupBy(frame => frame.Effect).ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(16, shown[colors]);
        Assert.Equal([16, 16, 32], shown.Values.Order());
        Assert.DoesNotContain(Hidden, shown.Keys);
    }

    // A Glow lightens each color by whole luminance rows, at most to the lightest row: a color it lightens past that
    // row would show dark, the PPU keeping six bits of it.
    [Fact]
    public void A_glow_never_darkens_a_color()
    {
        var colors = Bytes(Observe(Source("Effect.None"), 1).Frames[0].Steady);

        var frames = Observe(Source("Effect.Glow"), 40).Frames;

        Assert.Contains(colors, color => color >> 4 >= 2);
        Assert.All(frames, frame => Assert.All(
            Bytes(frame.Effect).Zip(colors),
            pair => Assert.True(pair.First < 0x40 && pair.First >> 4 >= pair.Second >> 4, $"a glow shows ${pair.First:X2} for ${pair.Second:X2}")));
    }

    private static int[] Bytes(int packed) => [(packed >> 16) & 0xFF, (packed >> 8) & 0xFF, packed & 0xFF];

    // At boot the free palette holds the colors declared in its slot (Others); the first level a Glow shows writes its
    // row over them, whichever level it is, so the glowing sprite shows only the glow's rows from the first frame it is
    // drawn in.
    [Fact]
    public void A_glow_shows_only_its_rows_from_the_first_frame()
    {
        var frames = Observe(Source("Effect.Glow"), 74, from: 1).Frames;
        var rows = frames.Skip(10).Select(frame => frame.Effect).ToHashSet();

        Assert.Equal(3, rows.Count);
        Assert.Contains(frames, frame => frame.Effect != Hidden);
        Assert.All(frames.Where(frame => frame.Effect != Hidden), frame => Assert.Contains(frame.Effect, rows));
    }

    // A Glow drawn only now and then costs nothing in the other frames (#4636): the free palette (1, which no draw of
    // Source takes) is written only in the frames that draw it and the one after, which gives it back the colors of the
    // palette it glows from, and the frames after it work no more than those before it. The last frames flash, so the
    // palette shows white, never its colors, before that.
    [Fact]
    public void A_glow_drawn_only_in_some_frames_writes_its_palette_only_then_and_leaves_it_in_its_colors()
    {
        var build = NesUnderTest.Instance.Build(Source("updates < 30 ? Effect.None : updates < 58 ? Effect.Glow : updates < 60 ? Effect.Flash : Effect.None"), ManagedGameFixture.DirectoryPath("transitions"));
        var cpu = new NesTestCpu(build.Rom) { TracedRamReadBytes = new HashSet<ushort> { NesRuntimeMemoryLayout.Interrupts.FramePending } };
        var frames = new List<(bool Glows, bool Written, int Polls)>();
        // The first frames draw nothing while the game starts.
        cpu.RunFrames(10);
        for (var frame = 11; frame <= 130; frame++)
        {
            var (writes, reads, statusReads) = (cpu.PpuWrites.Count, cpu.RamByteReads.Count, cpu.PpuStatusReadCycles.Count);
            cpu.RunFrames(frame);
            var glows = Pieces(cpu.OamDmaTransfers[^1].SourceSnapshot).Any(piece => piece.X < 80 && piece.Palette == 1);
            var written = cpu.PpuWrites.Skip(writes).Any(write => write.Register == 0x2007 && write.RenderingEnabled && write.VramAddress is >= 0x3F15 and < 0x3F18);
            frames.Add((glows, written, cpu.RamByteReads.Count - reads + cpu.PpuStatusReadCycles.Count - statusReads));
        }

        var first = frames.FindIndex(frame => frame.Glows);
        var last = frames.FindLastIndex(frame => frame.Glows);
        Assert.True(first > 5 && last - first >= 16 && last < 100, "the glow is drawn over a whole cycle of its tones, with frames before and after it");
        Assert.All(frames.Select((frame, index) => (frame.Written, index)).Where(frame => frame.Written), frame => Assert.InRange(frame.index, first - 1, last + 2));
        Assert.Equal(SpriteColors(cpu, 0), SpriteColors(cpu, 1));

        // Nor do the frames after it work more than those before it: the frame waits, which poll the frame signal for
        // the time the frame's work leaves, poll as often (a step of the effect would take dozens of polls).
        var idleBefore = frames.Take(first - 1).Average(frame => frame.Polls);
        var idleAfter = frames.Skip(last + 3).Average(frame => frame.Polls);
        Assert.True(idleBefore > 100, $"the frame waits poll the frame signal ({idleBefore} polls a frame)");
        Assert.InRange(idleAfter, idleBefore - 3, idleBefore + 3);
    }

    // The Flash is drawn first: the Glow drawn after it does not take the frame back.
    [Fact]
    public void A_flash_drawn_in_a_frame_makes_a_glowing_sprite_white_too()
    {
        var colors = Observe(Source("Effect.None"), 1).Frames[0].Steady;

        var frames = Observe(Game("Sprite.Draw(Hero, 40, 100, 0, effect: Effect.Flash);\nSprite.Draw(Hero, 24, 64, 0, effect: Effect.Glow);\nSprite.Draw(Hero, 120, 64, 0);"), 24).Frames;

        Assert.All(frames, frame => Assert.Equal((White, colors), (frame.Effect, frame.Steady)));
    }

    [Fact]
    public void An_effect_chosen_at_run_time_blinks_while_it_is_blink_shows_white_while_it_is_flash_and_glows_after()
    {
        var colors = Observe(Source("Effect.None"), 1).Frames[0].Steady;

        var frames = Observe(Source("updates < 40 ? Effect.Blink : updates < 70 ? Effect.Flash : Effect.Glow"), 100).Frames;

        Assert.Contains(frames.Take(20), frame => frame.Effect == Hidden);
        Assert.All(frames.Take(20), frame => Assert.Contains(frame.Effect, new[] { Hidden, colors }));
        Assert.All(frames.Skip(36).Take(20), frame => Assert.Equal((White, colors), (frame.Effect, frame.Steady)));
        Assert.Contains(frames.Skip(70), frame => frame.Effect == colors);
        Assert.Contains(frames.Skip(70), frame => frame.Effect != colors);
        Assert.All(frames.Skip(70), frame => Assert.DoesNotContain(frame.Effect, new[] { Hidden, White }));
    }

    // The frame boundary writes the palette's colors in the vertical blank, so the video-safe window the build prices
    // holds their write, which a draw's Glow adds; a screen effect writes the palette too, and its Glow adds nothing.
    [Fact]
    public void The_video_safe_window_prices_the_free_palettes_colors_unless_a_screen_effect_writes_them()
    {
        const string fade = "if (updates == 20) { Screen.Play(Effect.FadeOut, 16); }";

        var added = VideoSafeUpper(Source("Effect.Glow")) - VideoSafeUpper(Source("Effect.None"));
        var addedUnderFade = VideoSafeUpper(Source("Effect.Glow", fade)) - VideoSafeUpper(Source("Effect.None", fade));

        Assert.Equal((NesSdkOperationLowerer.PaletteUploadJobCycles, 0L), (added, addedUnderFade));
    }

    // Where no sprite palette is left, Flash and Glow blink: the program writes no colors of its own, so the window prices
    // no palette upload, which beside a camera's tall column would not fit (Emberwick).
    [Fact]
    public void A_glow_that_blinks_for_want_of_a_free_palette_prices_no_palette_upload()
    {
        var directory = ShipDirectory();
        string Draws(string effect) => $"""
            Sprite.Draw(Hero, 24, 64, 0, effect: {effect});
            Sprite.Draw(Hero, 120, 64, 0);
            Sprite.Draw(Hero, 120, 100, 0, false, 1);
            Sprite.Draw(Ship, 160, 140, 0, false, 2);
            """;

        var added = VideoSafeUpper(Game(Draws("updates > 30 ? Effect.Glow : Effect.None"), assets: Ship("ship.png")), directory)
                    - VideoSafeUpper(Game(Draws("updates > 30 ? Effect.Blink : Effect.None"), assets: Ship("ship.png")), directory);

        Assert.Equal(0L, added);
    }

    [Fact]
    public void A_screen_fade_darkens_a_flashing_sprite_and_the_others_together()
    {
        var colors = Observe(Source("Effect.None"), 1).Frames[0].Steady;

        var frames = Observe(Source("Effect.Flash", "if (updates == 20) { Screen.Play(Effect.FadeOut, 16); }"), 80).Frames;

        Assert.All(frames, frame => Assert.NotEqual(Hidden, frame.Effect));
        Assert.Equal((White, colors), (frames[0].Effect, frames[0].Steady));
        Assert.Contains(frames, frame => frame.Steady != colors && frame.Steady != Black && frame.Effect is not White and not Black && frame.Effect != frame.Steady);
        Assert.Equal((Black, Black), (frames[^1].Effect, frames[^1].Steady));
    }

    // A sprite whose PNG needs two palettes shows its base layer in the lower and its overlay in the one above
    // (PaletteSlotRequest). Glow lightens the base layer's colors, so only those pieces take the free palette; the
    // overlay keeps its palette and colors, and so does every piece of the other sprite. The draw is plain, a call of
    // the routine two draws of one shape share, a pass of a counted loop (its pieces indexed by the pass's band), or
    // of a sprite composed frame by frame. The patch shares the ship's base palette only: the free palette is not the
    // overlay's, which a piece that stays shows in.
    [Theory]
    [InlineData("Sprite.Draw(Ship, 24, 64, 0, effect: EFFECT);\nSprite.Draw(Hero, 120, 64, 0);", "ship.png")]
    [InlineData("Sprite.Draw(Ship, 24, 64, 0, effect: EFFECT);\nSprite.Draw(Patch, 120, 64, 0);", "ship.png")]
    [InlineData("Sprite.Draw(Ship, 24, 64, 0, effect: EFFECT);\nSprite.Draw(Ship, 120, 64, 0);", "ship.png")]
    [InlineData("for (u8 i in 0..2) { Sprite.Draw(Ship, 24, 64 + (i * 16), 0, effect: EFFECT); }\nSprite.Draw(Hero, 120, 64, 0);", "ship.png")]
    [InlineData("Sprite.Draw(Ship, 24, 64, 0, effect: EFFECT);\nSprite.Draw(Hero, 120, 64, 0);", "ship.aseprite")]
    [InlineData("for (u8 i in 0..2) { Sprite.Draw(Ship, 24, 64 + (i * 16), i, effect: EFFECT); }\nSprite.Draw(Hero, 120, 64, 0);", "ship.aseprite")]
    public void A_glowing_two_palette_sprite_lightens_its_base_layer_and_its_overlay_keeps_its_colors(string draws, string ship)
    {
        var directory = ShipDirectory();
        string Ships(string effect) => Game(draws.Replace("EFFECT", effect), assets: Ship(ship) + Patch, palettes: "");
        var reference = ObservePieces(Ships("Effect.None"), 1, directory).Frames[0].ToDictionary(Key);
        var shipPalettes = reference.Values.Where(piece => piece.X < 80).Select(piece => piece.Palette).Distinct().Order().ToArray();
        Assert.True(shipPalettes.Length == 2, "The ship no longer shows in two palettes: the test no longer has an overlay.");
        bool IsBase(Shown piece) => piece.X < 80 && reference[Key(piece)].Palette == shipPalettes[0];
        var baseColors = reference.Values.First(IsBase).Colors;

        var frames = ObservePieces(Ships("Effect.Glow"), 64, directory).Frames;

        Assert.All(frames, frame => Assert.Equal(reference.Count, frame.Length));
        Assert.All(frames.SelectMany(frame => frame).Where(piece => !IsBase(piece)), piece => Assert.Equal(reference[Key(piece)], piece));
        var glows = frames.Select(frame => frame.Where(IsBase).Select(piece => piece.Colors).Distinct().Single()).ToArray();
        Assert.Equal(16, glows.Count(colors => colors == baseColors));
        Assert.Equal(3, glows.Distinct().Count());
    }

    [Fact]
    public void A_flashing_two_palette_sprite_is_white_in_every_piece()
    {
        var directory = ShipDirectory();
        string Ships(string effect) => Game($"Sprite.Draw(Ship, 24, 64, 0, effect: {effect});\nSprite.Draw(Hero, 120, 64, 0);", assets: Ship("ship.png"), palettes: "");
        var reference = ObservePieces(Ships("Effect.None"), 1, directory).Frames[0].ToDictionary(Key);

        var frames = ObservePieces(Ships("Effect.Flash"), 24, directory).Frames;

        Assert.All(frames.SelectMany(frame => frame), piece =>
        {
            if (piece.X < 80)
            {
                Assert.Equal(White, piece.Colors);
            }
            else
            {
                Assert.Equal(reference[Key(piece)], piece);
            }
        });
    }

    // Sprites drawn in palettes 1 and 0 glow alike: both in the free palette, in the colors of the lower, while the
    // sprites drawn without the effect keep their own. Those take palettes 1 to 3, so the free palette is 0, which only
    // a piece that glows shows in.
    [Fact]
    public void Glowing_sprites_of_two_palettes_glow_together_in_the_colors_of_the_lower_and_steady_ones_keep_their_own()
    {
        var draws = """
            Sprite.Draw(Hero, 24, 64, 0, false, 1, effect: EFFECT);
            Sprite.Draw(Hero, 120, 64, 0, effect: EFFECT);
            Sprite.Draw(Hero, 200, 64, 0, false, 1);
            Sprite.Draw(Hero, 160, 100, 0, false, 2);
            Sprite.Draw(Hero, 200, 100, 0, false, 3);
            """;
        string Draws(string effect) => Game(draws.Replace("EFFECT", effect, StringComparison.Ordinal));
        var reference = ObservePieces(Draws("Effect.None"), 1).Frames[0].ToDictionary(Key);
        var lower = reference.Values.First(piece => piece.X == 120).Colors;

        var frames = ObservePieces(Draws("Effect.Glow"), 64).Frames;

        Assert.All(frames, frame => Assert.Equal(reference.Count, frame.Length));
        Assert.All(frames.SelectMany(frame => frame).Where(piece => piece.X >= 160), piece => Assert.Equal(reference[Key(piece)], piece));
        var glows = frames.Select(frame => frame.Where(piece => piece.X < 160).Select(piece => (piece.Palette, piece.Colors)).Distinct().Single()).ToArray();
        Assert.Equal(16, glows.Count(glow => glow.Colors == lower));
        Assert.Equal(3, glows.Select(glow => glow.Colors).Distinct().Count());
    }

    // The flashing patch takes the last of the 64 hardware sprites, so the slot after its pieces is the first, which
    // the steady patch drew before: it keeps its palette and colors. The others go eight to a row.
    [Fact]
    public void A_flash_in_the_last_hardware_sprites_recolors_no_other()
    {
        var directory = ShipDirectory();
        string Draws(string effect) => Game($"Sprite.Draw(Patch, 120, 64, 0);\nfor (u8 i in 0..62) {{ Sprite.Draw(Patch, 100 + ((i & 7) * 8), 80 + ((i >> 3) * 9), 0); }}\nSprite.Draw(Patch, 24, 64, 0, effect: {effect});", assets: Patch);
        var reference = ObservePieces(Draws("Effect.None"), 1, directory).Frames[0].ToDictionary(Key);

        var frames = ObservePieces(Draws("Effect.Flash"), 8, directory).Frames;

        Assert.Equal(64, reference.Count);
        Assert.All(frames.SelectMany(frame => frame).Where(piece => piece.X >= 80), piece => Assert.Equal(reference[Key(piece)], piece));
    }

    // The sprite whose PNG needs two palettes takes slot 2 and the slot after it: no palette is left, though no draw
    // names slot 3.
    [Fact]
    public void With_a_two_palette_sprite_taking_the_last_free_palette_a_flash_blinks_and_the_warning_says_to_leave_a_palette_slot_unused()
    {
        var directory = ShipDirectory();
        var draws = """
            Sprite.Draw(Hero, 24, 64, 0, effect: Effect.Flash);
            Sprite.Draw(Hero, 120, 64, 0);
            Sprite.Draw(Hero, 120, 100, 0, false, 1);
            Sprite.Draw(Ship, 160, 140, 0, false, 2);
            """;
        var source = Game(draws, assets: Ship("ship.png"));

        var build = Target.Build(source, directory);
        var frames = Observe(source, 24, directory).Frames;

        var warning = Assert.Single(build.Warnings, warning => warning.Contains("Sprite effects", StringComparison.Ordinal));
        Assert.Contains("Leave one paletteSlot unused", warning, StringComparison.Ordinal);
        Assert.Contains(frames, frame => frame.Effect == Hidden);
        Assert.Contains(frames, frame => frame.Effect != Hidden);
    }

    // From frame 11, when the game draws: the colors (entries 1 to 3) of the sprite palette the sprite drawn with the
    // effect shows in (Hidden when no piece of it is shown) and those of the steady sprite's; and the writes of the
    // sprite palettes while the picture is shown.
    private static ((int Effect, int Steady)[] Frames, NesPpuWrite[] Writes) Observe(string source, int count, string? directory = null, int from = 11)
    {
        var (frames, writes) = ObservePieces(source, count, directory, from);
        static int Colors(Shown[] pieces, bool left) =>
            pieces.Where(piece => piece.X < 80 == left).Select(piece => piece.Colors).DefaultIfEmpty(Hidden).First();
        return ([.. frames.Select(pieces => (Colors(pieces, left: true), Colors(pieces, left: false)))], writes);
    }

    // From frame 11 (or from), the shown pieces of each frame, and the writes of the sprite palettes while the picture
    // is shown. Each is in a vertical blank, and no entry is written twice in one.
    private static (Shown[][] Frames, NesPpuWrite[] Writes) ObservePieces(string source, int count, string? directory = null, int from = 11)
    {
        var build = NesUnderTest.Instance.Build(source, directory ?? ManagedGameFixture.DirectoryPath("transitions"));
        var cpu = new NesTestCpu(build.Rom);
        var frames = new List<Shown[]>();
        for (var frame = 1; frame < count + from; frame++)
        {
            cpu.RunFrames(frame);
            if (frame >= from)
            {
                // Before the first publication no sprite is shown.
                frames.Add(cpu.OamDmaTransfers.Count == 0 ? [] : [.. Pieces(cpu.OamDmaTransfers[^1].SourceSnapshot).Select(piece => piece with { Colors = SpriteColors(cpu, piece.Palette) })]);
            }
        }

        var writes = cpu.PpuWrites.Where(write => write.Register == 0x2007 && write.RenderingEnabled && write.VramAddress is >= 0x3F10 and < 0x3F20).ToArray();
        Assert.All(writes, write => Assert.Equal("vblank", cpu.PpuTiming(write.Cycle, true).Phase));
        Assert.All(writes.GroupBy(write => (write.VramAddress, write.Cycle * 3 / (341 * 262))), group => Assert.Single(group));
        return ([.. frames], writes);
    }

    // The colors (entries 1 to 3) of a sprite palette.
    private static int SpriteColors(NesTestCpu cpu, int palette) =>
        Enumerable.Range(1, 3).Aggregate(0, (colors, entry) => (colors << 8) | (cpu.PpuVram((ushort)(0x3F10 + (palette * 4) + entry)) & 0x3F));

    // The shown pieces of an OAM table: their screen position, tile and the sprite palette their attribute selects.
    private static IEnumerable<Shown> Pieces(byte[] oam) =>
        Enumerable.Range(0, 64)
            .Where(slot => oam[slot * 4] < 0xEF)
            .Select(slot => new Shown(oam[(slot * 4) + 3], oam[slot * 4], oam[(slot * 4) + 1], oam[(slot * 4) + 2] & 0x03, 0));

    private static (int X, int Y, int Tile) Key(Shown piece) => (piece.X, piece.Y, piece.Tile);

    // A copy of the managed game's hero beside an 8x8 ship whose four colors need two palettes,
    // and the ship again in two frames that lie at different cells, so each lists its own pieces.
    private static string ShipDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("RetroSharp.NES.Tests.").FullName;
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        File.Copy(Path.Combine(ManagedGameFixture.DirectoryPath("transitions"), "assets", "hero.png"), Path.Combine(directory, "assets", "hero.png"));
        (byte, byte, byte, byte)[] shipColors = [(0x00, 0x00, 0x00, 0x00), (0xFC, 0xBC, 0xB0, 0xFF), (0xD8, 0x28, 0x00, 0xFF), (0x00, 0x00, 0x00, 0xFF), (0xFF, 0xFF, 0xFF, 0xFF)];
        string[][] ship = [NesTestAssets.Rows(8, 8, "11111111", "22222222", "33333333", "11114411")];
        TestSprite.Write(Path.Combine(directory, "assets", "ship.png"), shipColors, ship);
        string[][] moving = [[.. ship[0].Select(row => row + "00000000")], [.. ship[0].Select(row => "00000000" + row)]];
        TestSprite.Write(Path.Combine(directory, "assets", "ship.aseprite"), shipColors, moving);
        NesTestAssets.WriteSpritePngFile(
            directory,
            Path.Combine("assets", "patch.png"),
            8,
            8,
            [(0x00, 0x00, 0x00, 0x00), (0xFC, 0xBC, 0xB0, 0xFF), (0xD8, 0x28, 0x00, 0xFF), (0x00, 0x00, 0x00, 0xFF)],
            NesTestAssets.Rows(8, 8, "12312312", "31231231", "23123123"));
        return directory;
    }

    private static string Ship(string fileName) => $"SpriteAsset Ship = Sprite.Asset(\"assets/{fileName}\");";

    // An 8x8 patch in the colors of the ship's base layer, one piece in one palette.
    private const string Patch = "\nSpriteAsset Patch = Sprite.Asset(\"assets/patch.png\");";

    private static IEnumerable<int> RunLengths(int[] values)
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

    private static long VideoSafeUpper(string source, string? directory = null)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory ?? ManagedGameFixture.DirectoryPath("transitions"));
        var window = Assert.Single(build.Report.CpuWork.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        return Assert.IsType<long>(window.KnownUpper);
    }

    // A managed game that draws a sprite with the effect at the left and one without it at the right, both in slot 0.
    private static string Source(string effect, string update = "", string start = "") =>
        Game($"Sprite.Draw(Hero, 24, 64, 0, effect: {effect});\nSprite.Draw(Hero, 120, 64, 0);", update, start);

    // A managed game with the given assets and draws, its updates counted, and by default two declared sprite palettes.
    private static string Game(string draws, string update = "", string start = "", string assets = "", string palettes = DeclaredPalettes) => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png");
        {{assets}}
        {{palettes}}

        struct EffectGame : IGame
        {
            u8 updates;
            u8 phase;
            Effect effects[2];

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

    private readonly record struct Shown(int X, int Y, int Tile, int Palette, int Colors);
}
