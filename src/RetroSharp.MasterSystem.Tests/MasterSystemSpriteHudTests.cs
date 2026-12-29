namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

/// <summary>
/// The HUD under a camera that scrolls the map on the Master System and the Game Gear (#3241): their background scrolls
/// whole, so the HUD is drawn with sprites, the first of the sprite table, at most 8 a row, since a line shows 8. Its
/// glyphs show on every frame while the camera scrolls 4 pixels a frame, a full line drops an actor, never a glyph, and
/// a row of more glyphs rotates which it shows. The build report says so.
/// </summary>
[LongRunning]
public sealed class MasterSystemSpriteHudTests
{
    private const string Sample = "samples/scrolling-hud";

    // The red of every glyph of the test fonts, which fills its 8x8 cell, and the blue of the test actors.
    private const uint Red = 0xFF0000;
    private const uint Blue = 0x0000FF;

    // samples/scrolling-hud with a tune, from its 8th step for 150 frames, the camera's way to the end of its path and
    // back, both turns and several count changes: each displayed frame runs one game step and serves the music, the camera moves 4 pixels on
    // each axis, no video write lands while the picture is drawn, and from the fifth frame, on every frame the count has
    // not changed in for three, the HUD's row shows the face and the count in the font's black.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_sample_shows_its_hud_on_every_frame_while_the_camera_scrolls_4_pixels_a_frame(bool gameGear)
    {
        var source = RuntimeTilemapSetCases.WithTune(File.ReadAllText(TestRepository.Path($"{Sample}/scrolling-hud.rcs")));
        var compiled = Compile(source, gameGear);
        var variables = Variables(compiled);
        var machine = NewMachine(compiled, gameGear);
        int Byte(string name) => machine.Peek(variables[name]);
        for (var frame = 0; Byte("ticks") < 8; frame++)
        {
            Assert.True(frame < 60, "the sample took more than 60 frames to reach its 8th step.");
            AssertSafe(Step(machine, QuietLine), $"boot frame {frame}");
        }

        // The sample's glyphs, and its face as '@'.
        var font = Font(TestRepository.Path($"{Sample}/assets/fonts/font.png"), "0123456789LINES").Concat(Font(TestRepository.Path($"{Sample}/assets/icons/face.png"), "@"))
            .ToDictionary(glyph => glyph.Key, glyph => glyph.Value);
        var bottom = Rows(gameGear) - 1;
        var ticks = Byte("ticks");
        var (x, y) = MasterSystemCameraTests.ShownCamera(machine, compiled);
        for (var frame = 0; frame < 150; frame++)
        {
            var step = Step(machine, QuietLine);
            AssertSafe(step, $"frame {frame}");
            Assert.True(step.MusicServices >= 1, $"frame {frame} served no music tick.");
            var (nextX, nextY) = MasterSystemCameraTests.ShownCamera(machine, compiled);
            Assert.True(Byte("ticks") == ((ticks + 1) & 0xFF), $"frame {frame} ran {(Byte("ticks") - ticks) & 0xFF} game steps, not one.");
            Assert.True((Math.Abs(nextX - x), Math.Abs(nextY - y)) == (4, 4), $"frame {frame} shows the camera moved from {x},{y} to {nextX},{nextY}, not 4 pixels on each axis.");
            (ticks, x, y) = (Byte("ticks"), nextX, nextY);
            if (frame >= 5 && Byte("frames") >= 3)
            {
                var mismatch = GlyphMismatch(machine, font, 1, bottom, $"@ {Byte("count"):D3}", gameGear);
                Assert.True(mismatch is null, $"frame {frame}, camera at {x},{y}: {mismatch}");
            }
        }
    }

    // A HUD row of 5 glyphs and 8 actors of a pool straddling the playfield's last line onto the HUD's top lines,
    // under a camera that scrolls vertically: on every frame the 5 glyphs show, since the HUD's sprites come first in
    // the table, and the 3 sprites the line has left go to the actors in turn, so each shows within 8 frames.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_full_line_drops_an_actor_by_rotation_and_never_a_glyph(bool gameGear)
    {
        var machine = Run(
            $$"""
            SpriteAsset Box = Sprite.Asset("{{BoxFile()}}", 8, 8);

            struct Crate : IActor
            {
                i16 x;
                pure bool IsActive() => true;
                pure i16 X() => x;
                pure i16 Y() => Viewport.Height - 1;
                void Draw(i16 screenX, i16 screenY) { Sprite.Draw(Box, screenX, screenY, 0); }
            }
            """,
            "ABCDE",
            "ActorSlots<Crate, 8> crates; for (u8 slot in 0..8) { crates.slots[slot].x = 64 + (i16)slot * 8; }",
            "crates.Draw(0, 0);",
            gameGear);
        var font = SolidFont("ABCDE");
        var bottom = Rows(gameGear) - 1;
        var shown = new HashSet<int>();
        for (var frame = 0; frame < 16; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            var mismatch = GlyphMismatch(machine, font, 1, bottom, "ABCDE", gameGear);
            Assert.True(mismatch is null, $"frame {frame}: {mismatch}");
            shown.UnionWith(Enumerable.Range(0, 8).Where(slot => FillsBox(machine, (8 + slot) * 8, (bottom * 8) - 1, Blue, gameGear)));
        }

        Assert.Equal(Enumerable.Range(0, 8), shown.Order());
    }

    // The HUD's row takes 8 of the 64 hardware sprites, so a program whose draws need 57 in a frame does not compile, and
    // the error says the HUD takes 8.
    [Fact]
    public void A_frame_of_draws_has_the_sprites_the_hud_leaves()
    {
        var source = Program(Crates, "ABC", "ActorSlots<Crate, 57> crates;", "crates.Draw(0, 0);");

        var exception = DiagnosticAssert.ThrowsCode(() => Compile(source, gameGear: false), DiagnosticCodes.SdkOperationTarget);

        Assert.StartsWith("Target 'sms' supports 64 hardware sprites per frame, of which the HUD drawn with sprites takes 8, but 57 are required", exception.Message, StringComparison.Ordinal);
    }

    // Each draw in the program keeps its own sprites after the HUD's 8, so two draws of a 32-sprite art, each in a loop of
    // its own, do not compile though each frame needs only 32, and the error says the HUD takes 8.
    [Fact]
    public void The_draws_of_the_program_have_the_sprites_the_hud_leaves()
    {
        var art = Path.Combine(Directory.CreateTempSubdirectory("retrosharp-sprite-hud-big-").FullName, "big.png");
        TestPng.Write(art, 64, 32, (_, _) => ((byte R, byte G, byte B)?)(0, 0, 255));
        var source = $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{SolidFontFile("A")}}", "A");
            SpriteAsset Big = Sprite.Asset("{{art}}", 64, 32);

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                u8 y = 0;
                Hud.Print(Ui, 1, 0, "A");
                while (y < 40)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                    y += 4;
                    Sprite.Draw(Big, 40, 40, 0);
                }

                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Big, 40, 80, 0);
                }
            }
            """;

        var exception = DiagnosticAssert.ThrowsCode(() => Compile(source, gameGear: false), DiagnosticCodes.SdkOperationTarget);

        Assert.StartsWith("Sprite.Draw of sprite 'Big' brings the program's draws to 72 Master System hardware sprites, more than the 64 it has, of which the HUD drawn with sprites takes 8: ", exception.Message, StringComparison.Ordinal);
    }

    // Under a camera that does not scroll the map the HUD stays the screen's last background rows, as the build report
    // says, and takes no sprite: a frame of draws has all 64.
    [Fact]
    public void A_hud_under_a_still_camera_stays_background_rows_and_takes_no_sprite()
    {
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{SolidFontFile("ABC")}}", "ABC");
            {{Crates}}

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                ActorSlots<Crate, 64> crates;
                Hud.Print(Ui, 1, 0, "ABC");
                while (true)
                {
                    Video.WaitVBlank();
                    crates.Draw(0, 0);
                }
            }
            """,
            gameGear: false);

        Assert.Equal("background rows 23 to 23", compiled.ExtensionSections.Hud().Shown);
    }

    // Each of the 8 sprites a row of 8 takes is a hardware sprite, so a HUD of 8 rows takes the 64 and compiles, and one of
    // 9 does not, and the error says why.
    [Fact]
    public void A_hud_of_more_rows_than_the_sprites_hold_does_not_compile()
    {
        Compile(Program(string.Empty, "A", "Hud.Print(Ui, 1, 7, \"A\");", string.Empty), gameGear: false);

        var exception = DiagnosticAssert.ThrowsCode(
            () => Compile(Program(string.Empty, "A", "Hud.Print(Ui, 1, 8, \"A\");", string.Empty), gameGear: false),
            DiagnosticCodes.ResourceLimitExceeded);

        Assert.StartsWith("'Hud.Print' at row 8 makes a HUD of 9 rows, and under a camera that scrolls the map the Master System draws the HUD with sprites, 8 a row, of which its 64 hold 8 rows; print in fewer HUD rows.", exception.Message, StringComparison.Ordinal);
    }

    // Sprite assets of 189 tiles, kept loaded among the 192 the sprite pattern table holds: the HUD's 3 glyphs take the
    // last 3, after the art's, and both show without paging; when static unpageable sprite assets (120 tiles drawn in an
    // uncounted loop) leave only 72 tiles for 73 HUD glyphs, the HUD font error names the art's end (120).
    [Fact]
    public void The_hud_glyphs_take_the_sprite_tiles_after_the_art()
    {
        var staticFit = Compile(Program($"SpriteAsset Many = Sprite.Asset(\"{ArtFile(189)}\", 8, 8);", "ABC", string.Empty, "Sprite.Draw(Many, 40, 40, 128);"), gameGear: false);
        Assert.Equal("resident", staticFit.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Many").Residency);
        Assert.Contains("sprite tiles 189 to 191", staticFit.ExtensionSections.Hud().Why, StringComparison.Ordinal);

        var machine = Start(staticFit, gameGear: false).Machine;
        AssertSafe(Step(machine, QuietLine), "frame 0");
        var mismatch = GlyphMismatch(machine, SolidFont("ABC"), 1, Rows(false) - 1, "ABC", gameGear: false);
        Assert.True(mismatch is null, mismatch);
        var screen = machine.ScreenPixels();
        Assert.True(Enumerable.Range(40, 8).All(x => screen[(47 * Width(false)) + x] == Blue), "frame 128 of the art does not show its last line, blue.");

        var hudOverflow = DiagnosticAssert.ThrowsCode(
            () => Compile(ManyHudGlyphsProgram(120, 73, unpageable: true), gameGear: false),
            DiagnosticCodes.ResourceLimitExceeded);
        Assert.StartsWith("Font 'Ui' loads 73 glyphs from sprite tile 120, past the 192 sprite tiles the Master System numbers", hudOverflow.Message, StringComparison.Ordinal);
    }

    // Static unpageable sprite assets of 130 tiles leave 62 of the 192 for the HUD's 65 constant glyphs: the error says
    // to print fewer different characters, and not to trim the font, whose dynamic u8[N] only the covered playfield
    // prints, so its ASCII glyphs take no sprite tile (#4248).
    [Fact]
    public void A_hud_glyph_with_no_sprite_tile_left_says_to_print_fewer_characters_for_a_dynamic_buffer_only_the_playfield_prints()
    {
        var exception = DiagnosticAssert.ThrowsCode(
            () => Compile(
                ManyHudGlyphsProgram(
                    130,
                    65,
                    extraSetup: "u8 talk[4]; talk[0] = 65;",
                    extraStep: "Scene.Cover(rows: 1); if (Scene.IsCovered()) { Text.Print(Ui, 2, Viewport.Height / 8 - 1, $\"{talk}\"); }",
                    unpageable: true),
                gameGear: false),
            DiagnosticCodes.ResourceLimitExceeded);
        Assert.StartsWith("Font 'Ui' loads 65 glyphs from sprite tile 130, past the 192 sprite tiles the Master System numbers; print fewer different characters, or use fewer sprite tiles.", exception.Message, StringComparison.Ordinal);
    }

    // Sprite assets of 190 tiles leave 2 of the 192 for the HUD's glyphs: the HUD prints 'A' and 'B', and a box that
    // covers the HUD's rows too prints a u8[8] of the font's 8 glyphs, 8 cells, at a HUD row (#4284). That Text.Print
    // writes the page, in the name table, never the HUD's sprites, so its glyphs take no sprite tile and the program
    // builds, and its cells are no glyphs of the HUD's row, which shows 2, so the build does not warn that it flickers.
    [Fact]
    public void A_dynamic_buffer_a_page_over_the_hud_prints_at_a_hud_row_takes_no_sprite_tile_and_no_sprite()
    {
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{SolidFontFile("ABCDEFGH")}}", "ABCDEFGH");
            SpriteAsset Many = Sprite.Asset("{{ArtFile(190)}}", 8, 8);

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                u8 talk[8];
                talk[0] = 72;
                Hud.Print(Ui, 1, 0, "AB");
                u8 y = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                    y += 1;
                    Sprite.Draw(Many, 40, 40, 0);
                    Scene.Cover(rows: 1, hud: true);
                    if (Scene.IsCovered()) { Text.Print(Ui, 2, Viewport.Height / 8, $"{talk}"); }
                }
            }
            """,
            gameGear: false);

        Assert.True(
            compiled.ExtensionSections.Sprites().PagedBufferTiles == 0,
            "The test no longer exercises the 192-tile static sprite limit: sprite paging activated.");
        Assert.True(
            compiled.ExtensionSections.Hud().Why.Contains("sprite tiles 190 to 191", StringComparison.Ordinal),
            $"The test no longer exercises the 192-tile static sprite limit: expected HUD glyphs at sprite tiles 190 to 191, got '{compiled.ExtensionSections.Hud().Why}'.");
        Assert.DoesNotContain(compiled.Warnings, warning => warning.Code == Portable2DDiagnosticCodes.HudRowFlickers);
    }

    // A program with a box that covers the HUD's rows (hud: true) also prints 10 cells at the HUD's row over the uncovered
    // scene, or under a box that leaves the HUD (#4284): that Text.Print writes the HUD, so its cells are the HUD row's,
    // 12 with the HUD's 2, past the 8 sprites a line, and the build warns that the row flickers.
    [Theory]
    [InlineData("if (!Scene.IsCovered())")]
    [InlineData("Scene.Cover(rows: 1); if (Scene.IsCovered())")]
    public void A_text_print_at_a_hud_row_where_no_box_covers_the_hud_counts_for_the_huds_sprites(string where)
    {
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{SolidFontFile("ABCDEFGH")}}", "ABCDEFGH");

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                Hud.Print(Ui, 1, 0, "AB");
                u8 y = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                    y += 1;
                    if (y == 200) { Scene.Cover(rows: 1, hud: true); Scene.Uncover(); }
                    {{where}} { Text.Print(Ui, 2, Viewport.Height / 8, "ABCDEFGHAB"); }
                }
            }
            """,
            gameGear: false);

        Assert.Contains(compiled.Warnings, warning => warning.Code == Portable2DDiagnosticCodes.HudRowFlickers);
    }

    // Sprite assets of 190 tiles leave 2 of the 192 for the HUD's glyphs (#4248): of a font of 5 glyphs and two icons,
    // each its own red line, the HUD prints only 'E' and the second icon, and a covered playfield the others, and a
    // font declared before it only the playfield prints, so only those 2 take sprite tiles: the program builds, the
    // HUD shows them and the playfield the glyphs of both fonts, which the build report lists in each font's order, its
    // icons in declaration order. The camera goes down a cell a frame and stops, so the covered rows lie on the
    // screen's cells.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_hud_copies_into_sprite_tiles_only_the_glyphs_it_can_show(bool gameGear)
    {
        var (font, words, ring, star) = (LinedFontFile("ABCDE"), LinedFontFile("ABCD"), LinedFontFile("@", 5), LinedFontFile("*", 6));
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Words = Font.Asset("{{words}}", "ABCD");
            FontAsset Ui = Font.Asset("{{font}}", "ABCDE");
            IconAsset Ring = Icon.Asset("{{ring}}");
            IconAsset Star = Icon.Asset("{{star}}");
            SpriteAsset Many = Sprite.Asset("{{ArtFile(190)}}", 8, 8);

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                u8 y = 0;
                u8 ticks = 0;
                Hud.Print(Ui, 1, 0, $"E{Star}");
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                    if (ticks < 255) { ticks += 1; }
                    if (ticks >= 20)
                    {
                        Scene.Cover(rows: 2);
                        if (Scene.IsCovered()) { Text.Print(Words, 2, Viewport.Height / 8 - 2, "DCBA"); Text.Print(Ui, 2, Viewport.Height / 8 - 1, $"ABCD{Ring}"); }
                    }
                    if (ticks < 20) { y += 8; }
                    Sprite.Draw(Many, 40, 40, 0);
                }
            }
            """,
            gameGear);
        Assert.True(
            compiled.ExtensionSections.Sprites().PagedBufferTiles == 0,
            "The test no longer exercises the 192-tile static sprite limit: sprite paging activated.");
        Assert.True(
            compiled.ExtensionSections.Hud().Why.Contains("sprite tiles 190 to 191", StringComparison.Ordinal),
            $"The test no longer exercises the 192-tile static sprite limit: expected HUD glyphs at sprite tiles 190 to 191, got '{compiled.ExtensionSections.Hud().Why}'.");
        Assert.Equal(new[] { "ABCD", "ABCDE" }, compiled.Fonts.Select(loaded => loaded.Glyphs).Order());
        Assert.Equal(new[] { "Ring", "Star" }, compiled.Fonts.Single(loaded => loaded.Name == "Ui").Icons);
        var variables = Variables(compiled);
        var machine = NewMachine(compiled, gameGear);
        var glyphs = Font(font, "ABCDE").Concat(Font(ring, "@")).Concat(Font(star, "*")).ToDictionary();
        var wordGlyphs = Font(words, "ABCD");
        for (var frame = 0; machine.Peek(variables["ticks"]) < 40; frame++)
        {
            Assert.True(frame < 120, "the program took more than 120 frames to reach its 40th step.");
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
        }

        for (var frame = 0; frame < 4; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            var mismatch = GlyphMismatch(machine, glyphs, 1, Rows(gameGear) - 1, "E*", gameGear)
                ?? GlyphMismatch(machine, glyphs, 2, Rows(gameGear) - 2, "ABCD@", gameGear)
                ?? GlyphMismatch(machine, wordGlyphs, 2, Rows(gameGear) - 3, "DCBA", gameGear);
            Assert.True(mismatch is null, $"frame {frame}: {mismatch}");
        }
    }

    // The glyphs' red takes a sprite palette entry that neither the art's blue nor the green the program sets at entry 2
    // takes, so the glyphs, the art and the program's color all show.
    [Fact]
    public void The_hud_glyphs_keep_the_sprite_palette_entries_the_art_and_the_program_take()
    {
        var machine = Run($"SpriteAsset Box = Sprite.Asset(\"{BoxFile()}\", 8, 8);", "ABC", "Palette.Set(18, 0x0C);", "Sprite.Draw(Box, 40, 40, 0);", gameGear: false);
        AssertSafe(Step(machine, QuietLine), "frame 0");

        var mismatch = GlyphMismatch(machine, SolidFont("ABC"), 1, Rows(false) - 1, "ABC", gameGear: false);
        Assert.True(mismatch is null, mismatch);
        Assert.True(Fills(machine, 5, 5, Blue, gameGear: false), "the art's box does not show blue.");
        Assert.Equal(0x0C, machine.Cram(18, 1)[0]);
    }

    // Sprite art of 15 colors takes every entry of the sprite palette but the transparent one, so the glyphs' red has
    // none, and the build warns, naming the sprite palette.
    [Fact]
    public void A_glyph_color_the_sprite_palette_has_no_room_for_warns()
    {
        var levels = new byte[] { 0, 85, 170, 255 };
        var colors = levels.SelectMany(r => levels.SelectMany(g => levels.Select(b => (R: r, G: g, B: b)))).Where(color => color != (255, 0, 0)).Take(15).ToArray();
        var art = Path.Combine(Directory.CreateTempSubdirectory("retrosharp-sprite-hud-colors-").FullName, "colors.png");
        TestPng.Write(art, 8, 8, (x, y) => ((byte R, byte G, byte B)?)colors[((y * 8) + x) % 15]);

        var compiled = Compile(Program($"SpriteAsset Colors = Sprite.Asset(\"{art}\", 8, 8);", "ABC", string.Empty, "Sprite.Draw(Colors, 40, 40, 0);"), gameGear: false);

        Assert.Contains(compiled.Warnings, warning => warning.Message.StartsWith("Font 'Ui' has 1 color the Master System sprite palette has no room for", StringComparison.Ordinal));
    }

    // A HUD of two rows of 9 glyphs, the second a column to the right: a line shows 8 sprites, so 8 glyphs of each row show on each frame, and each glyph
    // within 9 frames, and the map that scrolls behind them shows none.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hud_row_of_9_glyphs_shows_8_a_frame_and_all_9_by_rotation(bool gameGear)
    {
        var machine = Run(string.Empty, "ABCDEFGHI", "Hud.Print(Ui, 2, 1, \"ABCDEFGHI\");", string.Empty, gameGear, hudRows: 2);
        var top = Rows(gameGear) - 2;
        var seen = new HashSet<(int Row, int Glyph)>();
        for (var frame = 0; frame < 9; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            var shown = Enumerable.Range(0, 2).SelectMany(row => Enumerable.Range(0, 9).Where(glyph => Fills(machine, 1 + row + glyph, top + row, Red, gameGear)).Select(glyph => (row, glyph))).ToArray();
            Assert.True(shown.Count(glyph => glyph.row == 0) == 8 && shown.Count(glyph => glyph.row == 1) == 8, $"frame {frame} shows glyphs {string.Join(", ", shown)}, not 8 of each row.");
            var red = RedLineAbove(machine, top, gameGear);
            Assert.True(red is null, $"frame {frame} shows a glyph's red on line {red}, above the HUD's rows.");
            seen.UnionWith(shown);
        }

        Assert.Equal(18, seen.Count);
    }

    // A HUD row of 3 glyphs whose last one a print turns blank at the program's 30th step, in a program that prints
    // nothing else after its setup: the row shows all 3 until then, and from the frames the next frame wait publishes
    // on the first 2 and nothing where the blank one was, the sprite it took hidden though no later print draws the row
    // again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hud_glyph_a_print_turns_blank_shows_no_more(bool gameGear)
    {
        var (machine, ticks) = Start(string.Empty, "ABC", string.Empty, "if (ticks == 30) { Hud.Print(Ui, 1, 0, \"AB \"); }", gameGear);
        var bottom = Rows(gameGear) - 1;
        bool[] Shown() => [.. Enumerable.Range(1, 3).Select(column => Fills(machine, column, bottom, Red, gameGear))];

        // A frame shows the table the frame wait before it published: the one after the 30th step's is the first that
        // may show the print, and the frames of the 32nd step on show it.
        var after = 0;
        for (var frame = 0; after < 8; frame++)
        {
            Assert.True(frame < 60, "the program took more than 60 frames to show 8 frames past its 32nd step.");
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            var step = machine.Peek(ticks);
            if (step < 30)
            {
                Assert.True(Shown().All(shown => shown), $"step {step}, before the print, shows glyphs {string.Join(", ", Shown())} of ABC.");
            }
            else if (step >= 32)
            {
                Assert.True(Shown().SequenceEqual([true, true, false]), $"step {step}, after the print of AB, shows glyphs {string.Join(", ", Shown())} of ABC.");
                after++;
            }
        }
    }

    // A playfield print in the row above the HUD's, at the program's 30th step, the program's only print outside the
    // HUD, so its last cell is the last kept before the HUD's: under a camera that stays at the scene's top-left corner,
    // which the program could move, the print's glyphs do not show before it and show from the 32nd step on, as the
    // HUD's glyphs do on every frame (#4517).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_print_in_the_row_above_the_hud_shows_in_the_playfield(bool gameGear)
    {
        var compiled = Compile(BesideTheHudsFirstCell("if (ticks == 30) { Text.Print(Ui, 1, Viewport.Height / 8 - 1, \"ABC\"); }"), gameGear);
        Assert.StartsWith("sprites", compiled.ExtensionSections.Hud().Shown, StringComparison.Ordinal);
        var ticks = Variables(compiled)["ticks"];
        var machine = NewMachine(compiled, gameGear);
        var (font, bottom) = (SolidFont("ABC"), Rows(gameGear) - 1);
        bool[] Shown() => [.. Enumerable.Range(1, 3).Select(column => Fills(machine, column, bottom - 1, Red, gameGear))];

        var after = 0;
        for (var frame = 0; after < 4; frame++)
        {
            Assert.True(frame < 60, "the program took more than 60 frames to show 4 frames past its 32nd step.");
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            var step = machine.Peek(ticks);
            if (step is >= 5 and < 30)
            {
                Assert.True(Shown().All(shown => !shown), $"step {step}, before the print, shows glyphs {string.Join(", ", Shown())} of ABC above the HUD.");
            }
            else if (step >= 32)
            {
                Assert.True(Shown().All(shown => shown), $"step {step}, after the print, shows glyphs {string.Join(", ", Shown())} of ABC above the HUD.");
                var mismatch = GlyphMismatch(machine, font, 1, bottom, "ABC", gameGear);
                Assert.True(mismatch is null, $"step {step}: {mismatch}");
                after++;
            }
        }
    }

    // A HUD print of one glyph at the HUD's column 0, at the program's 30th step, whose only cell is the HUD's first kept
    // cell, on the Game Gear, whose screen shows that column (the Master System's scrolling camera hides its column 0):
    // the glyph does not show before the print and shows from the 32nd step on, beside the HUD's other glyphs (#4517).
    [Fact]
    public void A_one_glyph_print_at_the_huds_first_cell_shows_on_the_game_gear()
    {
        var compiled = Compile(BesideTheHudsFirstCell("if (ticks == 30) { Hud.Print(Ui, 0, 0, \"A\"); }"), gameGear: true);
        Assert.StartsWith("sprites", compiled.ExtensionSections.Hud().Shown, StringComparison.Ordinal);
        var ticks = Variables(compiled)["ticks"];
        var machine = NewMachine(compiled, gameGear: true);
        var bottom = Rows(gameGear: true) - 1;

        var after = 0;
        for (var frame = 0; after < 4; frame++)
        {
            Assert.True(frame < 60, "the program took more than 60 frames to show 4 frames past its 32nd step.");
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            var step = machine.Peek(ticks);
            if (step is >= 5 and < 30)
            {
                Assert.False(Fills(machine, 0, bottom, Red, gameGear: true), $"step {step}, before the print, shows a glyph at the HUD's column 0.");
            }
            else if (step >= 32)
            {
                var mismatch = GlyphMismatch(machine, SolidFont("ABC"), 0, bottom, "AABC", gameGear: true);
                Assert.True(mismatch is null, $"step {step}, after the print: {mismatch}");
                after++;
            }
        }
    }

    // A program whose HUD, drawn with sprites under a camera that could scroll vertically and stays at the scene's
    // top-left corner, holds ABC from its column 1, and that makes the print given in its loop.
    private static string BesideTheHudsFirstCell(string print) =>
        $$"""
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("{{SolidFontFile("ABC")}}", "ABC");

        void Main()
        {
            Video.Init();
            Scene.Load("assets/maps/scrolling-hud.tmj");
            i16 y = 0;
            u8 ticks = 0;
            Hud.Print(Ui, 1, 0, "ABC");
            while (true)
            {
                Video.WaitVBlank();
                Camera.SetPosition(0, y);
                Camera.Apply();
                ticks += 1;
                if (ticks == 200) { y = 8; }
                {{print}}
            }
        }
        """;

    // A HUD over two scenes the program activates in turn, under a camera that scrolls vertically: its glyphs show over
    // the first scene and, once the activation that replaces the screen completes, over the second.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_hud_shows_over_each_scene_an_activation_brings(bool gameGear)
    {
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{SolidFontFile("ABC")}}", "ABC");
            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");

            void Main()
            {
                Video.Init();
                u8 ticks = 0;
                u8 stage = 0;
                Scene.BeginActivate(One);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Hud.Print(Ui, 1, 0, "ABC");
                while (true)
                {
                    Video.WaitVBlank();
                    ticks += 1;
                    Camera.SetPosition(0, (ticks & 7) * 4);
                    Camera.Apply();
                    if (ticks == 10) { stage = 1; }
                    if (ticks == 20)
                    {
                        Scene.BeginActivate(Two);
                        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    }

                    if (ticks == 30) { stage = 2; }
                }
            }
            """,
            gameGear,
            RuntimeTilemapSetCases.Directory(RuntimeTilemapSetCases.ScrollingHudScenesCase));
        var variables = Variables(compiled);
        var machine = NewMachine(compiled, gameGear);
        var frames = 0;
        foreach (var stage in new[] { 1, 2 })
        {
            while (machine.Peek(variables["stage"]) < stage)
            {
                // Unchecked for safety: an activation turns the display off within a frame, which the observation,
                // reading the display at the frame's start, counts as on (MasterSystemWorldActivationTests owns it).
                Assert.True(frames < 300, $"the program took more than 300 frames to reach stage {stage}.");
                Step(machine, QuietLine);
                frames++;
            }

            for (var frame = 0; frame < 3; frame++)
            {
                AssertSafe(Step(machine, QuietLine), $"stage {stage}, frame {frame}");
                var mismatch = GlyphMismatch(machine, SolidFont("ABC"), 1, Rows(gameGear) - 1, "ABC", gameGear);
                Assert.True(mismatch is null, $"stage {stage}, frame {frame}: {mismatch}");
            }
        }
    }

    // samples/scrolling-hud's scene of 40 rows under a camera that goes down to its lowest position, where the scene's last
    // row rests above the HUD, and then right along the bottom, 4 pixels a frame (#3374): on every frame the rows past the
    // scene's last, behind the HUD's sprites, show the blank tile, those a step down writes and those of the columns a step
    // right writes alike, and no video write lands while the picture is drawn.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_rows_past_the_scene_show_the_blank_tile_behind_the_hud(bool gameGear) =>
        AssertScreenShowsTheScene(
            "Scene.Load(\"assets/maps/scrolling-hud.tmj\");",
            "if (y < 320 - Viewport.Height) { y += 4; } else if (x < 320 - Viewport.Width) { x += 4; }",
            TestRepository.Path(Sample),
            "assets/maps/scrolling-hud.tmj",
            [(320 - Width(gameGear), 320 - ((Rows(gameGear) - 1) * 8))],
            gameGear);

    // A scene of 30 rows in which the program changes to a coin a tile on its first row, one past the screen's right
    // edge, one on its last rows in a column to the left and one on the rows a step up from the lowest position brings
    // into view, then one on the row the bottom strip brings in, under a camera that goes down
    // to 12 pixels below the scene, where the program changes a tile of its last rows on screen, back up, right until the
    // coins' columns leave the name table and back left, so that it writes those columns again, then 12 pixels above the
    // scene, where the program changes a tile of its first row on screen, and right and left again: the rows outside the
    // scene, which its row cursors wrap to the changed rows, show the blank tile and not the coin, and every coin shows
    // where the program put it (#3374, #3387).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cell_the_program_changes_shows_in_its_row_and_not_in_the_blank_rows_past_the_scene(bool gameGear)
    {
        var (width, height) = (Width(gameGear), Rows(gameGear) * 8);
        var below = 252 - height;
        AssertScreenShowsTheScene(
            $"Scene.Load(\"settile.tmj\");\n    Scene.SetTile(32, 0, \"coin\");\n    Scene.SetTile({width + 32}, 0, \"coin\");\n    Scene.SetTile(16, 224, \"coin\");\n    Scene.SetTile(16, {(gameGear ? 96 : 48)}, \"coin\");\n    u8 made = 4;\n    u8 phase = 0;",
            $"if (phase == 0) {{ if (y == 16) {{ bool bottom = Scene.SetTile(16, {16 + height}, \"coin\"); made += 1; }} y += 4; if (y == {below}) {{ bool low = Scene.SetTile(64, 224, \"coin\"); made += 1; phase = 1; }} }}\n" +
            "        else if (phase == 1) { y -= 4; if (y == 0) { phase = 2; } }\n" +
            "        else if (phase == 2) { x += 4; if (x == 64) { phase = 3; } }\n" +
            "        else if (phase == 3) { x -= 4; if (x == 0) { phase = 4; } }\n" +
            "        else if (phase == 4) { y -= 4; if (y == -12) { bool high = Scene.SetTile(80, 0, \"coin\"); made += 1; phase = 5; } }\n" +
            "        else if (phase == 5) { x += 4; if (x == 64) { phase = 6; } }\n" +
            "        else if (x > 0) { x -= 4; }",
            SetTilePrograms.RowWorldDirectory,
            SetTilePrograms.MapFileName,
            [(0, below), (0, 0), (64, 0), (0, 0), (0, -12), (64, -12), (0, -12)],
            gameGear,
            changed: [(4, 0), ((width / 8) + 4, 0), (2, 28), (2, gameGear ? 12 : 6), (2, (16 + height) / 8), (8, 28), (10, 0)]);
    }

    // The same scene of 30 rows, with a coin the program put past the screen's right edge, under a camera that goes down,
    // up, right and left: on the frame the camera queues the strip that brings a cell into view, at the bottom, the top,
    // the right and the left edge, the program changes that cell, and from the next frame the strip shows it, as the right
    // edge shows the coin put at the start (#3385, #3386).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cell_the_program_changes_on_the_frame_its_strip_is_queued_shows_on_every_edge(bool gameGear)
    {
        var (width, height) = (Width(gameGear), Rows(gameGear) * 8);
        var left = gameGear ? 12 : 20;
        AssertScreenShowsTheScene(
            $"Scene.Load(\"settile.tmj\");\n    Scene.SetTile(32, 0, \"coin\");\n    u8 made = 1;\n    u8 phase = 0;",
            $"if (phase == 0) {{ if (y == 16) {{ bool bottom = Scene.SetTile(16, {16 + height}, \"coin\"); made += 1; }} y += 4; if (y == 32) {{ phase = 1; }} }}\n" +
            "        else if (phase == 1) { if (y == 12) { bool top = Scene.SetTile(48, 8, \"coin\"); made += 1; } y -= 4; if (y == 0) { phase = 2; } }\n" +
            $"        else if (phase == 2) {{ if (x == 48) {{ bool right = Scene.SetTile({48 + width}, 64, \"coin\"); made += 1; }} x += 4; if (x == 64) {{ phase = 3; }} }}\n" +
            $"        else if (x > 0) {{ if (x == 12) {{ bool left = Scene.SetTile({left}, 64, \"coin\"); made += 1; }} x -= 4; }}",
            SetTilePrograms.RowWorldDirectory,
            SetTilePrograms.MapFileName,
            [(0, 32), (0, 0), (64, 0), (0, 0)],
            gameGear,
            changed: [(4, 0), (2, (16 + height) / 8), (6, 0), ((48 + width) / 16 * 2, 8), (left / 16 * 2, 8)]);
    }

    // A scene of 18 rows, no taller than the screen, whose camera streams its rows only: the program changes a cell, the
    // camera goes 24 pixels down, past the scene, and 12 above it, where the program changes another cell on screen, then
    // down again, and a second Camera.Init starts it over at (0, 0), where both coins show (#3383).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cell_the_program_changes_shows_after_a_restart_over_a_scene_no_taller_than_the_screen(bool gameGear) =>
        AssertScreenShowsTheScene(
            "Scene.Load(\"settile.tmj\");\n    Camera.Init(32, 0, 18);\n    Scene.SetTile(32, 0, \"coin\");\n    u8 made = 1;\n    u8 phase = 0;",
            "if (phase == 0) { y += 4; if (y == 24) { phase = 1; } }\n" +
            "        else if (phase == 1) { y -= 4; if (y == -12) { bool high = Scene.SetTile(80, 0, \"coin\"); made += 1; phase = 2; } }\n" +
            "        else if (phase == 2) { y += 4; if (y == 16) { phase = 3; } }\n" +
            "        else if (phase == 3) { phase = 4; }\n" +
            "        else if (phase == 4) { Camera.Init(32, 0, 18); y = 0; phase = 5; }\n" +
            "        else if (y < 8) { y += 4; }",
            SetTilePrograms.ShortRowWorldDirectory,
            SetTilePrograms.MapFileName,
            [(0, 24), (0, -12), (0, 16), (0, 0), (0, 8)],
            gameGear,
            changed: [(4, 0), (10, 0)],
            position: "0, y");

    // The same scene of 30 rows, under a camera that goes right and down 8 pixels a frame, so that every frame commits a
    // column and a row and the queue's drain waits (MasterSystemVBlankBudget): at (64, 64) the program changes a tile of
    // the camera's top rows and one of its left columns, and the camera goes on until a column and a row come into the
    // name-table places of those cells; from (88, 88) it changes a cell in the middle of the screen once the queue has
    // room, which on Master System is while the camera takes other places. The camera stops there until each change is
    // due, so that no restart redraws what the queue lost. Then it changes a cell of
    // row 28, which shares row 0's place, and a second Camera.Init starts the camera over at (0, 0). None of them shows
    // anywhere but in its own cell, and each shows there (#3389).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cell_the_program_changes_shows_nowhere_else_when_its_place_takes_another_cell_before_the_queue_drains(bool gameGear) =>
        AssertScreenShowsTheScene(
            "Scene.Load(\"settile.tmj\");\n    Camera.Init(96, 0, 30);\n    Scene.SetTile(32, 0, \"coin\");\n    u8 made = 1;\n    u8 phase = 0;\n    bool middle = false;",
            "if (x >= 88 && !middle) { middle = Scene.SetTile(160, 160, \"coin\"); if (middle) { made += 1; } }\n" +
            "        if (phase == 0) { if (x == 64) { bool top = Scene.SetTile(128, 64, \"coin\"); bool left = Scene.SetTile(64, 128, \"coin\"); made += 2; } x += 8; y += 8; if (x == 104) { phase = 1; } }\n" +
            "        else if (phase < 14) { phase += 1; }\n" +
            "        else if (phase == 14) { bool low = Scene.SetTile(208, 224, \"coin\"); made += 1; Camera.Init(96, 0, 30); x = 0; y = 0; phase = 15; }\n" +
            "        else if (x < 8) { x += 4; }",
            SetTilePrograms.RowWorldDirectory,
            SetTilePrograms.MapFileName,
            [(104, 104), (0, 0), (8, 0)],
            gameGear,
            changed: [(4, 0), (8, 16), (16, 8), (20, 20), (26, 28)],
            wait: 8);

    // The same scene of 30 rows, under a camera that goes right and down to (40, 40) and stops while the queue drains,
    // then goes back left and up 8 pixels a frame, so that the drain waits, to (0, 0). At (32, 32), whose rows are 4 to
    // 27 on screen and 28 below it, the program changes a cell of rows 28 and 29; at (0, 0) row 0 takes the place of row
    // 28 while its write waits, and the camera stops until it is due: the cell shows nowhere else (#3389).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cell_the_program_changes_shows_nowhere_else_when_a_camera_going_up_takes_its_place_before_the_queue_drains(bool gameGear) =>
        AssertScreenShowsTheScene(
            "Scene.Load(\"settile.tmj\");\n    Camera.Init(96, 0, 30);\n    Scene.SetTile(32, 0, \"coin\");\n    u8 made = 1;\n    u8 phase = 0;",
            "if (phase == 0) { x += 8; y += 8; if (x == 40) { phase = 1; } }\n" +
            "        else if (phase < 6) { phase += 1; }\n" +
            "        else if (phase == 6) { if (x == 32) { bool deep = Scene.SetTile(160, 224, \"coin\"); made += 1; } x -= 8; y -= 8; if (x == 0) { phase = 7; } }\n" +
            "        else if (phase < 17) { phase += 1; }\n" +
            "        else if (x < 8) { x += 4; }",
            SetTilePrograms.RowWorldDirectory,
            SetTilePrograms.MapFileName,
            [(40, 40), (0, 0), (8, 0)],
            gameGear,
            changed: [(4, 0), (20, 28)],
            wait: 8);

    // A scene of 48 rows, under a camera that goes down to its last rows, writing them into the name-table places of rows
    // 24 to 27 and 0 to 19, its ground rows into those of rows 18 and 19; a second Camera.Init starts it over at (0, 0),
    // where every row shows the scene again, also the rows of sky the boot's picture leaves out (#3389).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_restart_shows_the_scene_in_every_name_table_row_the_camera_wrote_before_it(bool gameGear) =>
        AssertScreenShowsTheScene(
            "Scene.Load(\"settile.tmj\");\n    Camera.Init(96, 0, 48);\n    Scene.SetTile(32, 0, \"coin\");\n    u8 made = 1;\n    u8 phase = 0;",
            "if (phase == 0) { y += 8; if (y == 192) { phase = 1; } }\n" +
            "        else if (phase == 1) { phase = 2; }\n" +
            "        else if (phase == 2) { Camera.Init(96, 0, 48); y = 0; phase = 3; }\n" +
            "        else if (x < 8) { x += 4; }",
            SetTilePrograms.DeepRowWorldDirectory,
            SetTilePrograms.MapFileName,
            [(0, 192), (0, 0), (8, 0)],
            gameGear,
            changed: [(4, 0)]);

    // The same scene of 30 rows, taller than the screen, repeating vertically, under a camera that goes down past its last
    // row, up above its first, right and back left: it shows its first rows again past its last and its last rows above
    // its first (#3374).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_repeating_scene_taller_than_the_screen_shows_its_rows_again_past_its_last_and_above_its_first(bool gameGear) =>
        AssertScreenShowsTheScene(
            "Scene.Load(\"settile.tmj\");\n    Scene.RepeatVertically();\n    u8 phase = 0;",
            "if (phase == 0) { y += 4; if (y == 256) { phase = 1; } }\n" +
            "        else if (phase == 1) { y -= 4; if (y == -16) { phase = 2; } }\n" +
            "        else if (phase == 2) { x += 4; if (x == 64) { phase = 3; } }\n" +
            "        else if (x > 0) { x -= 4; }",
            SetTilePrograms.RowWorldDirectory,
            SetTilePrograms.MapFileName,
            [(0, 256), (0, -16), (64, -16), (0, -16)],
            gameGear,
            repeats: true);

    // A program with a one-row HUD whose camera starts at (0, 0) and moves by step on every frame through stops, in order:
    // on every frame from the first step the screen shows the scene of map in directory, with the 16x16 tiles changed at
    // the cells of changed showing what boot drew for the first, and above its first row and past its last the blank tile
    // or, when it repeats, its rows again, with no unsafe video write and the tile patterns as the boot left them. A
    // program that counts the changes it has made in
    // `made`, in the order of changed, shows each within wait frames after the frame that follows the step that made it,
    // either tile until then; a frame that leaves the display off, as a restart does, shows nothing to check.
    private static void AssertScreenShowsTheScene(string load, string step, string directory, string map, (int X, int Y)[] stops, bool gameGear, (int X, int Y)[]? changed = null, bool repeats = false, string position = "x, y", int wait = 1)
    {
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{SolidFontFile("ABC")}}", "ABC");

            void Main()
            {
                Video.Init();
                {{load}}
                i16 x = 0;
                i16 y = 0;
                u8 ticks = 0;
                Hud.Print(Ui, 1, 0, "ABC");
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition({{position}});
                    Camera.Apply();
                    ticks += 1;
                    {{step}}
                }
            }
            """,
            gameGear,
            directory);
        var scene = MasterSystemTiledWorldImporter.Import(gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem, Path.Combine(directory, map)).World;
        // The scene's tiles follow the font's glyphs (#3291).
        var font = Assert.Single(compiled.Fonts);
        int SceneTile(int column, int row) => scene.TileAt(column % scene.Width, row) is var tile && tile >= font.FirstTile ? tile + font.Glyphs.Length : tile;
        var variables = Variables(compiled);
        var ticks = variables["ticks"];
        var machine = NewMachine(compiled, gameGear);
        for (var frame = 0; machine.Peek(ticks) == 0; frame++)
        {
            Assert.True(frame < 60, "the program took more than 60 frames to reach its first step.");
            AssertSafe(Step(machine, QuietLine), $"boot frame {frame}");
        }

        // The first changed tile's cells as boot drew them, with the camera at (0, 0), where the name table holds the
        // scene's rows and columns, and every changed tile's alike.
        var cells = Enumerable.Range(0, 4).Select(cell => (X: cell % 2, Y: cell / 2)).ToArray();
        var first = changed?[0] ?? default;
        var coin = cells.Select(cell => (int)machine.Vram(NameTable + ((((first.Y + cell.Y) * 32) + first.X + cell.X) * 2), 1)[0]).ToArray();
        // These programs upload no tile at run time, so the patterns below the name table stay as the boot left them.
        var patterns = machine.Vram(0, NameTable);
        var changes = (changed ?? []).Select(tile => cells.Select((cell, index) => (Cell: (X: tile.X + cell.X, Y: tile.Y + cell.Y), Tile: coin[index])).ToArray()).ToArray();
        Assert.All(changes.SelectMany(change => change), change => Assert.NotEqual(SceneTile(change.Cell.X, change.Cell.Y), change.Tile));
        // The frame from which each change shows: the load's from the first, a step's from the second frame after it,
        // since a busy vertical blank holds the queue's drain back one frame (MasterSystemVBlankBudget), in which its
        // cells may show either tile; a program whose every frame is busy holds it back for as long (wait).
        int Made() => variables.TryGetValue("made", out var made) ? machine.Peek(made) : changes.Length;
        var due = changes.Select((_, index) => index < Made() ? 0 : int.MaxValue).ToArray();
        Dictionary<(int X, int Y), int> Due(Func<int, bool> when) => changes
            .Where((_, index) => when(due[index]))
            .SelectMany(change => change)
            .ToDictionary(change => change.Cell, change => change.Tile);
        var reached = 0;
        for (var frame = 0; reached < stops.Length; frame++)
        {
            Assert.True(frame < 240, $"the camera took more than 240 frames to reach {stops[reached]}.");
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            Assert.True(machine.Vram(0, NameTable).SequenceEqual(patterns), $"frame {frame}: the tile patterns are not those the boot uploaded.");
            if (machine.DisplayEnabled)
            {
                var shown = Due(from => from <= frame);
                var settling = Due(from => from > frame && from <= frame + wait);
                var camera = MasterSystemCameraTests.AssertScreenShowsWorld(
                    machine,
                    compiled,
                    (x, y) => (repeats ? ((y % scene.Height) + scene.Height) % scene.Height : y) is var row && (row < 0 || row >= scene.Height)
                        ? 0
                        : shown.TryGetValue((x, row), out var tile) ? tile : SceneTile(x, row),
                    $"frame {frame}",
                    (x, y) => settling.TryGetValue((x, y), out var tile) ? tile : null);
                reached += camera == stops[reached] ? 1 : 0;
            }

            for (var change = 0; change < Made(); change++)
            {
                due[change] = Math.Min(due[change], frame + 1 + wait);
            }
        }
    }

    // The build report says the HUD is sprites, where and why, with the RAM its cells, two bytes each, its row's
    // cursor and the byte that says it is drawn take (#4515), and the sprite tiles of the glyphs it can show: the
    // sample's 10 digits and its face (#4248).
    [Theory]
    [InlineData(false, "sprites, at screen rows 23 to 23", 66)]
    [InlineData(true, "sprites, at screen rows 17 to 17", 42)]
    public void The_build_report_says_the_hud_is_sprites(bool gameGear, string shown, int bytes)
    {
        var compiled = Compile(File.ReadAllText(TestRepository.Path($"{Sample}/scrolling-hud.rcs")), gameGear);
        Assert.Equal(shown, compiled.ExtensionSections.Hud().Shown);
        Assert.Contains("background scrolls whole", compiled.ExtensionSections.Hud().Why, StringComparison.Ordinal);
        Assert.EndsWith($"the HUD is the first 8 sprites of the sprite table, 8 a row, which a line shows first, and its cells and their rotation take {bytes} bytes of RAM, and the 11 glyphs its prints can show take sprite tiles 0 to 10", compiled.ExtensionSections.Hud().Why, StringComparison.Ordinal);
    }

    // Over a scene narrower than the screen, the camera starts centred, left of the scene's column 0, so a call that sets
    // its X to 0 moves it (#3609): the HUD is drawn with sprites, as under any camera that scrolls the map (#3620).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hud_over_a_narrow_scene_is_sprites_under_a_camera_a_call_sets_to_x_0(bool gameGear)
    {
        var font = SolidFontFile("ABC");
        var directory = CollectiblePrograms.Worlds(font, 8, 8, 10, ("map.tmj", Enumerable.Repeat(2, 8 * 10).ToArray(), null));

        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{Path.GetFileName(font)}}", "ABC");

            void Main()
            {
                Video.Init();
                Scene.Load("map.tmj");
                Hud.Print(Ui, 1, 0, "ABC");
                while (true) { Video.WaitVBlank(); Camera.SetPosition(0, 0); Camera.Apply(); }
            }
            """,
            gameGear,
            directory);

        Assert.StartsWith("sprites", compiled.ExtensionSections.Hud().Shown, StringComparison.Ordinal);
    }

    // A program whose sprite assets' 200 tiles pass the sprite pattern table's 192 promotes the large sheet to VBlank
    // double-buffered paging (#4587), leaving room for the HUD's glyphs after resident tiles without RS2010, and the
    // HUD glyphs stay loaded beside the paged frames and show cleanly.
    [Fact]
    public void The_hud_shows_in_a_program_whose_sprite_tiles_page()
    {
        var machine = Run(
            $"SpriteAsset Many = Sprite.Asset(\"{ArtFile(200)}\", 8, 8);",
            "ABC",
            "u8 shownFrame = 0;",
            "shownFrame += 1; if (shownFrame == 200) { shownFrame = 0; } Sprite.Draw(Many, 40, 40, shownFrame);",
            gameGear: false);
        for (var frame = 0; frame < 4; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            var mismatch = GlyphMismatch(machine, SolidFont("ABC"), 1, Rows(false) - 1, "ABC", gameGear: false);
            Assert.True(mismatch is null, $"frame {frame}: {mismatch}");
        }
    }

    // Sprite assets + sprite-HUD glyphs crossing 192 (181 sprite tiles + 16 HUD glyphs = 197 > 192, #4557, #4587)
    // automatically promote the large sprite asset to double-buffered VBlank paging (with no RS2010), place the HUD
    // glyphs at 0..15 and the paged double buffer at 16..17, and render both HUD glyphs and paged sprite cleanly on
    // Master System and Game Gear without overlap.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sprite_tiles_and_hud_glyphs_crossing_the_pattern_table_page_cleanly(bool gameGear)
    {
        const string row0 = "ABCDEFGH";
        const string row1 = "IJKLMNOP";
        const string allGlyphs = row0 + row1;
        var source = Program(
            $"SpriteAsset Many = Sprite.Asset(\"{ArtFile(181)}\", 8, 8);",
            allGlyphs,
            string.Empty,
            "Sprite.Draw(Many, 40, 40, 180);",
            hudPrints: $"Hud.Print(Ui, 1, 0, \"{row0}\"); Hud.Print(Ui, 1, 1, \"{row1}\");");

        var compiled = Compile(source, gameGear);
        Assert.Equal("paged", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Many").Residency);
        Assert.Equal(2, compiled.ExtensionSections.Sprites().PagedBufferTiles);
        Assert.Contains("sprite tiles 0 to 15", compiled.ExtensionSections.Hud().Why, StringComparison.Ordinal);

        // When resident tiles + paged double buffers + HUD glyphs exceed 192 (120 unpageable + 2 paged buffer + 71
        // HUD glyphs = 193 > 192), the build must refuse with RS3302 instead of silently overlapping HUD glyphs with
        // the paged double buffer even though resident (120) + glyphs (71) <= 192.
        const string alphabet71 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz!@#$%^&*(";
        var hudPrints = string.Join(
            " ",
            Enumerable.Range(0, (alphabet71.Length + 6) / 7)
                .Select(i => $"Hud.Print(Ui, 1, 0, \"{alphabet71.Substring(i * 7, Math.Min(7, alphabet71.Length - (i * 7)))}\");"));
        var overlapSource = Program(
            $"SpriteAsset Fixed = Sprite.Asset(\"{ArtFile(120)}\", 8, 8); SpriteAsset Hero = Sprite.Asset(\"{ArtFile(100, firstPattern: 121)}\", 8, 8);",
            alphabet71,
            "u8 n = 0; u8 f = 0;",
            "u8 k = 0; while (k < n) { Sprite.Draw(Fixed, 16, 16, k); k += 1; } f += 1; if (f == 100) { f = 0; } Sprite.Draw(Hero, 40, 40, f);",
            hudPrints: hudPrints);
        var overlapError = DiagnosticAssert.ThrowsCode(() => Compile(overlapSource, gameGear), DiagnosticCodes.ResourceLimitExceeded);
        Assert.StartsWith("Font 'Ui' loads 71 glyphs from sprite tile 122, past the 192 sprite tiles", overlapError.Message, StringComparison.Ordinal);

        var machine = Start(compiled, gameGear, hudRows: 2).Machine;

        // Frame 180 encodes bit pattern 181 (0b10110101): lines 0, 2, 4, 5, 7 are blue and 1, 3, 6 are not.
        var font = SolidFont(allGlyphs);
        for (var frame = 0; frame < 4; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            var mismatch = GlyphMismatch(machine, font, 1, Rows(gameGear) - 2, row0, gameGear)
                ?? GlyphMismatch(machine, font, 1, Rows(gameGear) - 1, row1, gameGear);
            Assert.True(mismatch is null, $"frame {frame}: {mismatch}");
            var screen = machine.ScreenPixels();
            for (var line = 0; line < 8; line++)
            {
                var expectBlue = (((180 + 1) >> line) & 1) == 1;
                var allBlue = Enumerable.Range(40, 8).All(x => screen[((40 + line) * Width(gameGear)) + x] == Blue);
                Assert.True(allBlue == expectBlue, $"frame {frame}: paged sprite frame 180 line {line} expected blue={expectBlue}.");
            }
        }
    }

    // The exact static-vs-paged threshold with HUD sprite glyphs (#4557, #4587): 176 + 16 = 192 and 128 + 64 = 192 stay
    // static, while 177 + 16 = 193, 129 + 64 = 193, and 192 + 1 = 193 promote the large asset to paged and keep HUD
    // glyphs right after resident tiles (from tile 0).
    [Fact]
    public void The_sprite_tile_paging_threshold_counts_hud_glyphs_at_the_exact_boundaries()
    {
        var static176 = Compile(ManyHudGlyphsProgram(176, 16), gameGear: false);
        Assert.Equal(0, static176.ExtensionSections.Sprites().PagedBufferTiles);
        Assert.Contains("sprite tiles 176 to 191", static176.ExtensionSections.Hud().Why, StringComparison.Ordinal);

        var paged177 = Compile(ManyHudGlyphsProgram(177, 16), gameGear: false);
        Assert.Equal(2, paged177.ExtensionSections.Sprites().PagedBufferTiles);
        Assert.Equal("paged", paged177.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Many").Residency);
        Assert.Contains("sprite tiles 0 to 15", paged177.ExtensionSections.Hud().Why, StringComparison.Ordinal);

        var static128 = Compile(ManyHudGlyphsProgram(128, 64), gameGear: false);
        Assert.Equal(0, static128.ExtensionSections.Sprites().PagedBufferTiles);
        Assert.Contains("sprite tiles 128 to 191", static128.ExtensionSections.Hud().Why, StringComparison.Ordinal);

        var paged129 = Compile(ManyHudGlyphsProgram(129, 64), gameGear: false);
        Assert.Equal(2, paged129.ExtensionSections.Sprites().PagedBufferTiles);
        Assert.Equal("paged", paged129.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Many").Residency);
        Assert.Contains("sprite tiles 0 to 63", paged129.ExtensionSections.Hud().Why, StringComparison.Ordinal);

        var paged192 = Compile(ManyHudGlyphsProgram(192, 1), gameGear: false);
        Assert.Equal(2, paged192.ExtensionSections.Sprites().PagedBufferTiles);
        Assert.Equal("paged", paged192.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Many").Residency);
        Assert.Contains("sprite tiles 0 to 0", paged192.ExtensionSections.Hud().Why, StringComparison.Ordinal);
    }

    private const string SafeHudAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789!#%&()*+,-./:;<=>?@^_|~";

    // A scrolling sprite-HUD program with spriteTiles sprite asset tiles and hudGlyphs distinct HUD glyphs printed on row 0.
    private static string ManyHudGlyphsProgram(int spriteTiles, int hudGlyphs, string extraSetup = "", string extraStep = "", bool unpageable = false)
    {
        var glyphs = SafeHudAlphabet[..hudGlyphs];
        var prints = string.Join(
            "\n                ",
            Enumerable.Range(0, (hudGlyphs + 23) / 24)
                .Select(chunk => $"Hud.Print(Ui, 1, 0, \"{glyphs.Substring(chunk * 24, Math.Min(24, hudGlyphs - (chunk * 24)))}\");"));
        var draw = unpageable
            ? "u8 n = 0; while (n < 1) { Sprite.Draw(Many, 40, 40, 0); n += 1; }"
            : "Sprite.Draw(Many, 40, 40, 0);";
        return Program(
            $"SpriteAsset Many = Sprite.Asset(\"{ArtFile(spriteTiles)}\", 8, 8);",
            glyphs,
            extraSetup,
            $"{draw} {extraStep}",
            hudPrints: prints);
    }

    // samples/scrolling-hud's scene under a camera that goes down it and back up, 4 pixels a frame, with one HUD row that
    // prints glyphs from its column 1, in a font whose glyphs fill their cells with red; past the boot, at its 20th step.
    private static MasterSystemTestMachine Run(string declarations, string glyphs, string setup, string step, bool gameGear, int hudRows = 1) =>
        Start(declarations, glyphs, setup, step, gameGear, hudRows).Machine;

    // Run, with the address of the program's step count, ticks.
    private static (MasterSystemTestMachine Machine, ushort Ticks) Start(string declarations, string glyphs, string setup, string step, bool gameGear, int hudRows = 1) =>
        Start(Compile(Program(declarations, glyphs, setup, step), gameGear), gameGear, hudRows);

    private static (MasterSystemTestMachine Machine, ushort Ticks) Start(MasterSystemCompileResult compiled, bool gameGear, int hudRows = 1)
    {
        var variables = Variables(compiled);
        var machine = NewMachine(compiled, gameGear);
        for (var frame = 0; machine.Peek(variables["ticks"]) < 20; frame++)
        {
            Assert.True(frame < 80, "the program took more than 80 frames to reach its 20th step.");
            AssertSafe(Step(machine, QuietLine), $"boot frame {frame}");
            var red = RedLineAbove(machine, Rows(gameGear) - hudRows, gameGear);
            Assert.True(red is null, $"boot frame {frame} shows a glyph's red on line {red}, above the HUD's rows.");
        }

        return (machine, variables["ticks"]);
    }

    // The program Run runs.
    private static string Program(string declarations, string glyphs, string setup, string step, string? hudPrints = null) =>
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{SolidFontFile(glyphs)}}", "{{glyphs}}");
            {{declarations}}

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                u8 y = 0;
                bool down = true;
                u8 ticks = 0;
                {{setup}}
                {{hudPrints ?? $"Hud.Print(Ui, 1, 0, \"{glyphs}\");"}}
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                    ticks += 1;
                    if (down) { y += 4; down = y < 320 - Viewport.Height; } else { y -= 4; down = y == 0; }
                    {{step}}
                }
            }
            """;

    // A pool of actors, each a blue 8x8 box at the top left of the screen.
    private static string Crates =>
        $$"""
        SpriteAsset Box = Sprite.Asset("{{BoxFile()}}", 8, 8);

        struct Crate : IActor
        {
            pure bool IsActive() => true;
            pure i16 X() => 0;
            pure i16 Y() => 0;
            void Draw(i16 screenX, i16 screenY) { Sprite.Draw(Box, screenX, screenY, 0); }
        }
        """;

    // A sprite image of one frame, an 8x8 box filled with blue.
    private static string BoxFile()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("retrosharp-sprite-hud-box-").FullName, "box.png");
        TestPng.Write(path, 8, 8, (_, _) => ((byte R, byte G, byte B)?)(0, 0, 255));
        return path;
    }

    // A sprite image of 8x8 frames, each a different tile: frame n's line y is blue where bit y of firstPattern + n is set,
    // and its first pixel always is, so no frame is another one moved.
    private static string ArtFile(int frames, int firstPattern = 1)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("retrosharp-sprite-hud-art-").FullName, "many.png");
        TestPng.Write(path, 8 * frames, 8, (x, y) => (x % 8, y) == (0, 0) || (((x / 8) + firstPattern) >> y & 1) == 1 ? ((byte R, byte G, byte B)?)(0, 0, 255) : null);
        return path;
    }

    // A font or icon image of the glyphs, the nth a red line across its cell's row first + n, so each shows apart from
    // the others.
    private static string LinedFontFile(string glyphs, int first = 0)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("retrosharp-sprite-hud-font-").FullName, "font.png");
        TestPng.Write(path, 8 * glyphs.Length, 8, (x, y) => y == first + (x / 8) ? ((byte R, byte G, byte B)?)(255, 0, 0) : null);
        return path;
    }

    // A font image of the glyphs, each a cell filled with red.
    private static string SolidFontFile(string glyphs)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("retrosharp-sprite-hud-font-").FullName, "font.png");
        TestPng.Write(path, 8 * glyphs.Length, 8, (_, _) => ((byte R, byte G, byte B)?)(255, 0, 0));
        return path;
    }

    private static MasterSystemCompileResult Compile(string source, bool gameGear, string? directory = null) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory ?? TestRepository.Path(Sample),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);

    private static int Rows(bool gameGear) => gameGear ? 18 : 24;

    private static int Width(bool gameGear) => gameGear ? 160 : 256;

    // The glyphs of a font of characters drawn in an image, by character: each pixel's color, or null where transparent.
    private static IReadOnlyDictionary<char, uint?[]> Font(string image, string characters)
    {
        var png = PngImage.Read(image);
        return characters.Select((character, glyph) => (character, pixels: Enumerable.Range(0, 64).Select(pixel =>
        {
            var offset = (((pixel / 8) * png.Width) + (glyph * 8) + (pixel % 8)) * 4;
            return png.RgbaPixels[offset + 3] == 0 ? null : (uint?)((uint)png.RgbaPixels[offset] << 16 | (uint)png.RgbaPixels[offset + 1] << 8 | png.RgbaPixels[offset + 2]);
        }).ToArray())).ToDictionary(glyph => glyph.character, glyph => glyph.pixels);
    }

    // A font of the characters whose glyphs fill their cells with red.
    private static IReadOnlyDictionary<char, uint?[]> SolidFont(string characters) =>
        characters.ToDictionary(character => character, _ => Enumerable.Repeat((uint?)Red, 64).ToArray());

    // The first opaque pixel of the text's glyphs, from column, row of the screen, that does not show its color; a space
    // is not drawn. Null when every one does.
    private static string? GlyphMismatch(MasterSystemTestMachine machine, IReadOnlyDictionary<char, uint?[]> font, int column, int row, string text, bool gameGear)
    {
        var screen = machine.ScreenPixels();
        foreach (var (character, index) in text.Select((character, index) => (character, index)).Where(glyph => glyph.character != ' '))
        {
            for (var pixel = 0; pixel < 64; pixel++)
            {
                var (x, y) = (((column + index) * 8) + (pixel % 8), (row * 8) + (pixel / 8));
                if (font[character][pixel] is { } color && screen[(y * Width(gameGear)) + x] != color)
                {
                    return $"cell {column + index},{row} shows {screen[(y * Width(gameGear)) + x]:X6} at its pixel {pixel % 8},{pixel / 8}, where glyph '{character}' has {color:X6}.";
                }
            }
        }

        return null;
    }

    // The first screen line above row that shows the red of the test fonts' glyphs, which the scene has not; null when none.
    private static int? RedLineAbove(MasterSystemTestMachine machine, int row, bool gameGear)
    {
        var screen = machine.ScreenPixels();
        return Enumerable.Range(0, row * 8).Cast<int?>().FirstOrDefault(line => Enumerable.Range(0, Width(gameGear)).Any(x => screen[(line!.Value * Width(gameGear)) + x] == Red));
    }

    // Whether the screen's cell at column, row shows color on every pixel.
    private static bool Fills(MasterSystemTestMachine machine, int column, int row, uint color, bool gameGear) =>
        FillsBox(machine, column * 8, row * 8, color, gameGear);

    // Whether the screen's 8x8 box at pixel (left, top) shows color on every pixel.
    private static bool FillsBox(MasterSystemTestMachine machine, int left, int top, uint color, bool gameGear)
    {
        var screen = machine.ScreenPixels();
        return Enumerable.Range(0, 64).All(pixel => screen[((top + (pixel / 8)) * Width(gameGear)) + left + (pixel % 8)] == color);
    }
}
