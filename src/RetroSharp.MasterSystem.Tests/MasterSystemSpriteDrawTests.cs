namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

[LongRunning]
public sealed class MasterSystemSpriteDrawTests
{
    private const string Sample = "samples/sprite-draw/sprite.rcs";
    private const int BootFrames = 12;
    private const ushort SatY = 0x3F00;
    private const ushort SatXN = 0x3F80;

    [Fact]
    public void Sample_draws_its_three_faces_through_the_sprite_attribute_table()
    {
        var machine = new MasterSystemTestMachine(CompileSample());
        machine.RunFrames(BootFrames);

        // Each 16x16 face is four 8x8 pieces: the walking face at (40, 80), then two at y 40.
        var y = machine.Vram(SatY, 13);
        var xn = machine.Vram(SatXN, 24);
        Assert.Equal([79, 79, 87, 87, 39, 39, 47, 47, 39, 39, 47, 47], y[..12]);
        Assert.Equal(0xD0, y[12]);
        Assert.Equal([40, 48, 40, 48, 120, 128, 120, 128, 160, 168, 160, 168], Enumerable.Range(0, 12).Select(slot => (int)xn[slot * 2]));

        // Skin pixels where the faces are, backdrop elsewhere.
        var pixels = machine.ScreenPixels();
        var width = machine.Vdp.Width;
        Assert.NotEqual(pixels[0], pixels[(87 * width) + 47]);
        Assert.NotEqual(pixels[0], pixels[(47 * width) + 127]);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Holding_right_walks_the_face_one_pixel_per_frame()
    {
        var sample = CompileSampleWithReport();
        var machine = new MasterSystemTestMachine(sample.Rom);
        machine.RunFrames(BootFrames);
        var before = machine.Vram(SatXN, 1)[0];

        machine.Held.Add("right");
        machine.RunFrames(10);
        machine.Held.Clear();
        machine.RunFrames(1);

        Assert.Equal(before + 10, machine.Vram(SatXN, 1)[0]);
        Assert.Equal(50, machine.Peek(Address(sample, "x")));
    }

    [Fact]
    public void Sprite_tables_are_written_only_in_vblank_or_with_the_display_off()
    {
        var machine = new MasterSystemTestMachine(CompileSample());
        var uploads = 0;
        for (var frame = 0; frame < BootFrames + 30; frame++)
        {
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            foreach (var write in machine.LastFrameVramWrites)
            {
                Assert.True(!displayOnAtStart || !MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline), $"VRAM ${write.Address:X4} written on line {write.Scanline} of frame {frame}");
                if (write.Address >= SatY)
                {
                    uploads++;
                }
            }
        }

        // The twelve reserved sprites and the end of the list: 13 Y bytes, then 24 X and tile bytes.
        Assert.True(uploads >= 30 * (13 + 24));
    }

    // #4516: the frame end copies the sprites the draws took since the last one, in whole runs of eight bytes, so
    // each count must come out right: 4, 8, 12 and all 64 sprites, 4 for each draw of a 16x16 face, in rows of four
    // faces so no line shows more than eight sprites. Once the draws stop, a frame end writes the end of the list at
    // the table's first entry, in one run of eight Y bytes, and nothing else.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    public void Draws_left_out_of_a_frame_leave_the_table_which_ends_at_its_first_entry(int draws)
    {
        var drawLines = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, draws).Select(draw => $"            Sprite.Draw(Hero, {draw % 4 * 20}, {40 + (draw / 4 * 40)}, 0);"));
        var machine = new MasterSystemTestMachine(Compile($$"""
                                                            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

                                                            void Main()
                                                            {
                                                                Video.Init();
                                                                u8 frames = 0;
                                                                while (true)
                                                                {
                                                                    Video.WaitVBlank();
                                                                    if (frames < 20)
                                                                    {
                                                                        frames += 1;
                                                            {{drawLines}}
                                                                    }
                                                                }
                                                            }
                                                            """));
        var sprites = draws * 4;
        machine.RunFrames(BootFrames);
        var drawn = machine.Vram(SatY, 64);
        Assert.Equal(
            Enumerable.Range(0, draws).SelectMany(draw => new[] { 39, 39, 47, 47 }.Select(y => y + (draw / 4 * 40))),
            drawn.Take(sprites).Select(y => (int)y));
        if (sprites < 64)
        {
            Assert.Equal(0xD0, drawn[sprites]);
        }

        Assert.Equal(
            Enumerable.Range(0, draws).SelectMany(draw => new[] { 0, 8, 0, 8 }.Select(x => x + (draw % 4 * 20))),
            machine.Vram(SatXN, sprites * 2).Where((_, index) => index % 2 == 0).Select(x => (int)x));

        machine.RunFrames(30);

        Assert.Equal(0xD0, machine.Vram(SatY, 1)[0]);
        Assert.Equal(Enumerable.Range(SatY, 8), machine.LastFrameVramWrites.Select(write => (int)write.Address).Where(address => address >= SatY));
    }

    // #4516: a site that draws nothing costs the frame end nothing. The idle site comes first in the source, with
    // four faces of four sprites: the frame end writes the 4 Ys of the face that draws and the end of the list, in
    // one run of eight bytes, and its 8 X and tile bytes, from the start of the table, as it does for the program
    // without the idle site.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_site_that_never_draws_adds_no_write_to_the_frame_end(bool gameGear)
    {
        const string IdleSite = """
                                if (frames == 255)
                                {
                                    Sprite.Draw(Hero, 40, 24, 0);
                                    Sprite.Draw(Hero, 40, 48, 0);
                                    Sprite.Draw(Hero, 40, 96, 0);
                                    Sprite.Draw(Hero, 40, 120, 0);
                                }
                                """;
        int[] expected = [.. Enumerable.Range(SatY, 8), .. Enumerable.Range(SatXN, 8)];

        Assert.Equal(expected, SpriteTableWrites(""));
        Assert.Equal(expected, SpriteTableWrites(IdleSite));

        int[] SpriteTableWrites(string idleSite)
        {
            var machine = new MasterSystemTestMachine(Compile($$"""
                SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

                void Main()
                {
                    Video.Init();
                    u8 frames = 0;
                    while (true)
                    {
                        Video.WaitVBlank();
                        if (frames < 200) { frames += 1; }
                        {{idleSite}}
                        Sprite.Draw(Hero, 80, 72, 0);
                    }
                }
                """, gameGear), gameGear);
            machine.RunFrames(BootFrames);
            machine.RunFrame();
            Assert.Equal(4, MasterSystemSampleObservation.ShownPositions(machine).Count);
            return [.. machine.LastFrameVramWrites.Select(write => (int)write.Address).Where(address => address >= SatY)];
        }
    }

    [Fact]
    public void Pieces_past_the_screen_edges_stay_hidden()
    {
        var machine = new MasterSystemTestMachine(Compile("""
                                                          SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

                                                          void Main()
                                                          {
                                                              Video.Init();
                                                              while (true)
                                                              {
                                                                  Video.WaitVBlank();
                                                                  Sprite.Draw(Hero, 250, 186, 0);
                                                              }
                                                          }
                                                          """));
        machine.RunFrames(BootFrames);

        // Only the top-left piece is on screen: x 250 and y 186. Its right and bottom neighbours
        // fall past x 255 or line 191 and stay hidden ($E0).
        var y = machine.Vram(SatY, 5);
        Assert.Equal([185, 0xE0, 0xE0, 0xE0, 0xD0], y);
        Assert.Equal(250, machine.Vram(SatXN, 1)[0]);
    }

    // A face entirely on screen takes the draw's fast path, up to each edge; one piece past an edge
    // takes the clipping path; a face from line 192 down draws nothing. Hidden pieces keep $E0.
    [Theory]
    [InlineData(0, 0, new[] { 0xFF, 0xFF, 7, 7 }, new[] { 0, 8, 0, 8 })]
    [InlineData(240, 176, new[] { 175, 175, 183, 183 }, new[] { 240, 248, 240, 248 })]
    [InlineData(248, 176, new[] { 175, 0xE0, 183, 0xE0 }, new[] { 248, -1, 248, -1 })]
    [InlineData(240, 184, new[] { 183, 183, 0xE0, 0xE0 }, new[] { 240, 248, -1, -1 })]
    [InlineData(40, 192, new[] { 0xE0, 0xE0, 0xE0, 0xE0 }, new[] { -1, -1, -1, -1 })]
    [InlineData(40, 255, new[] { 0xE0, 0xE0, 0xE0, 0xE0 }, new[] { -1, -1, -1, -1 })]
    public void A_face_at_the_screen_edges_shows_the_pieces_on_screen(int x, int y, int[] satY, int[] satX)
    {
        var machine = new MasterSystemTestMachine(Compile($$"""
                                                            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

                                                            void Main()
                                                            {
                                                                Video.Init();
                                                                while (true)
                                                                {
                                                                    Video.WaitVBlank();
                                                                    Sprite.Draw(Hero, {{x}}, {{y}}, 0);
                                                                }
                                                            }
                                                            """));
        machine.RunFrames(BootFrames);

        Assert.Equal(satY, machine.Vram(SatY, 4).Select(value => (int)value));
        var xn = machine.Vram(SatXN, 8);
        Assert.Equal(satX, Enumerable.Range(0, 4).Select(slot => satY[slot] == 0xE0 ? -1 : xn[slot * 2]));
    }

    [Fact]
    public void More_than_eight_sprites_on_a_line_fail_with_a_diagnostic()
    {
        var draws = string.Join("\n", Enumerable.Range(0, 5).Select(index => $"        Sprite.Draw(Hero, {index * 20}, 40, 0);"));
        var exception = DiagnosticAssert.ThrowsCode(() => Compile($$"""
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
            {{draws}}
                }
            }
            """), DiagnosticCodes.SdkOperationTarget);

        Assert.Contains("Target 'sms' supports 8 hardware sprites per scanline, but 10 are required", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void More_than_sixty_four_sprites_in_a_frame_fail_with_a_diagnostic()
    {
        // Seventeen faces in separate rows: 68 hardware sprites, at most 8 on any line.
        var draws = string.Join("\n", Enumerable.Range(0, 17).Select(index => $"        Sprite.Draw(Hero, 0, {index * 11}, 0);"));
        var exception = DiagnosticAssert.ThrowsCode(() => Compile($$"""
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
            {{draws}}
                }
            }
            """), DiagnosticCodes.SdkOperationTarget);

        Assert.Contains("Target 'sms' supports 64 hardware sprites per frame, but 68 are required", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Flipped_draws_show_the_face_mirrored_in_its_own_box()
    {
        // The same runtime frame drawn plain, flipped in X, in Y and in both through runtime flags,
        // then a constant flip and runtime flags that are false.
        var machine = new MasterSystemTestMachine(Compile("""
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

            void Main()
            {
                Video.Init();
                bool on = true;
                bool off = false;
                u8 frame = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.DrawTransformed(Hero, 40, 40, frame, false, false);
                    Sprite.DrawTransformed(Hero, 80, 40, frame, on, false);
                    Sprite.DrawTransformed(Hero, 120, 40, frame, false, on);
                    Sprite.DrawTransformed(Hero, 160, 40, frame, on, on);
                    Sprite.Draw(Hero, 40, 100, 0, true);
                    Sprite.DrawTransformed(Hero, 80, 100, frame, off, off);
                }
            }
            """));
        machine.RunFrames(BootFrames);

        var pixels = machine.ScreenPixels();
        var width = machine.Vdp.Width;
        uint Pixel(int x, int y) => pixels[(y * width) + x];
        var drawn = 0;
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var plain = Pixel(40 + x, 40 + y);
                drawn += plain != Pixel(0, 0) ? 1 : 0;
                Assert.Equal(plain, Pixel(80 + 15 - x, 40 + y));
                Assert.Equal(plain, Pixel(120 + x, 40 + 15 - y));
                Assert.Equal(plain, Pixel(160 + 15 - x, 40 + 15 - y));
                Assert.Equal(plain, Pixel(40 + 15 - x, 100 + y));
                Assert.Equal(plain, Pixel(80 + x, 100 + y));
            }
        }

        Assert.True(drawn > 64, $"the face covers only {drawn} pixels");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void The_walking_face_blinks_through_its_runtime_frame()
    {
        var machine = new MasterSystemTestMachine(CompileSample());
        machine.RunFrames(BootFrames);
        var tiles = new HashSet<byte>();

        for (var frame = 0; frame < 20; frame++)
        {
            machine.RunFrame();
            tiles.Add(machine.Vram(SatXN + 1, 1)[0]);
        }

        // Its top-left piece shows the tile of frame 0 and of frame 1 in turn.
        Assert.Equal(2, tiles.Count);
    }

    // #1686: a loop that `continue`s draws twice before the frame end, first the face at x 40, then at
    // the second position. Only the second run shows: a draw writes every sprite it reserves, a piece
    // off the screen hidden, so nothing of the first run stays. A draw in a counted loop does so for
    // each pass's band; its second pass is 32 px right of the first and moved down to the second
    // position. SdkSpriteLoweringTests checks a second run with a frame past the last (#2005).
    [Theory]
    [InlineData("sms", "site", 100, "100,64 100,72 108,64 108,72")]
    [InlineData("sms", "site", 456, "")]
    [InlineData("sms", "band", 100, "100,64 100,72 108,64 108,72 72,100 72,108 80,100 80,108")]
    [InlineData("sms", "band", 456, "")]
    [InlineData("gg", "site", 456, "")]
    [InlineData("gg", "band", 100, "100,64 100,72 108,64 108,72 72,100 72,108 80,100 80,108")]
    public void A_draw_that_runs_again_before_the_frame_ends_shows_only_its_second_run(string target, string shape, int second, string expected)
    {
        var draw = shape == "site"
            ? "Sprite.Draw(Hero, ps[0].x, 64, 0);"
            : "for (u8 i in 0..2) { Sprite.Draw(Hero, ps[i].x, ps[i].y, 0); }";
        ITargetUnderTest targetUnderTest = target == "gg" ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;
        var run = targetUnderTest.Run($$"""
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");
            struct P { i16 x; i16 y; }

            void Main()
            {
                Video.Init();
                P ps[2];
                u8 again = 0;
                ps[0].x = 40; ps[0].y = 64; ps[1].x = 72; ps[1].y = 64;
                while (true)
                {
                    {{draw}}
                    if (again == 0)
                    {
                        again = 1;
                        ps[0].x = {{second}}; ps[1].y = {{second}};
                        continue;
                    }

                    again = 0;
                    ps[0].x = 40; ps[1].y = 64;
                    Video.WaitVBlank();
                }
            }
            """, Path.GetDirectoryName(TestRepository.Path(Sample)));
        run.RunFrames(BootFrames);

        var visible = run.ShownSprites
            .Select(cell => $"{cell.X},{cell.Y}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected, string.Join(" ", visible));
    }

    // #4516: draws that share reserved sprites, the arms of an if/else inside a continuing non-waiting pass, join
    // to 64 sprites in the frame budget, so the program builds. On the first pass the 16 faces take all 64 entries;
    // on the second pass the whole sheet (eight sprites, a pass of its own because it takes more than the face that
    // starts at sprite 0) finds no entry left, forgets its take and draws nothing, so the frame shows the 64 face cells.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_draw_that_finds_the_table_full_draws_nothing(bool gameGear)
    {
        var faces = Enumerable.Range(0, 16).Select(face => (X: face % 4 * 20, Y: face / 4 * 32)).ToArray();
        var run = Target(gameGear).Run($$"""
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");
            SpriteAsset Sheet = Sprite.Asset("{{SheetArt()}}");

            void Main()
            {
                Video.Init();
                u8 step = 0;
                while (true)
                {
                    if (step < 2)
                    {
                        if (step == 0)
                        {
                            {{string.Join(" ", faces.Select(face => $"Sprite.Draw(Hero, {face.X}, {face.Y}, 0);"))}}
                        }
                        else
                        {
                            Sprite.Draw(Sheet, 100, 128, 0);
                        }

                        step = step + 1;
                        continue;
                    }

                    step = 0;
                    Video.WaitVBlank();
                }
            }
            """, Path.GetDirectoryName(TestRepository.Path(Sample)));
        run.RunFrames(BootFrames);

        Assert.Equal(
            faces.SelectMany(face => FaceCells(face.X, face.Y)).Order(),
            run.ShownSprites.Select(cell => (cell.X, cell.Y)).Order());
    }

    // A picture of eight sprites.
    private static string SheetArt() =>
        Path.Combine(MasterSystemSpriteAssetTests.WritePng("sheet.png", 32, 16, (_, _) => ((byte)255, (byte)0, (byte)0)), "sheet.png");

    private static ITargetUnderTest Target(bool gameGear) => gameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;

    private static (int X, int Y)[] FaceCells(int x, int y) => [(x, y), (x, y + 8), (x + 8, y), (x + 8, y + 8)];

    // #4589: a loop that `continue`s before its frame wait runs the continuing arm and the waiting arm in the same
    // displayed frame. Sixteen 16x16 faces (64 sprites) on the continuing arm plus an 8-sprite sheet on the waiting
    // arm require 72 hardware sprites in one frame, which the unified frame-region summary rejects at compile time (RS1700).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_loop_that_continues_across_both_arms_past_the_sprite_limit_is_rejected(bool gameGear)
    {
        var faces = Enumerable.Range(0, 16).Select(face => (X: face % 4 * 20, Y: face / 4 * 32)).ToArray();
        var exception = DiagnosticAssert.ThrowsCode(
            () => Compile($$"""
                import RetroSharp.Portable2D;
                SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");
                SpriteAsset Sheet = Sprite.Asset("{{SheetArt()}}");

                void Main()
                {
                    Video.Init();
                    u8 arm = 0;
                    while (true)
                    {
                        if (arm == 0)
                        {
                            {{string.Join(" ", faces.Select(face => $"Sprite.Draw(Hero, {face.X}, {face.Y}, 0);"))}}
                            arm = 1;
                            continue;
                        }
                        else
                        {
                            Sprite.Draw(Sheet, 100, 128, 0);
                        }

                        arm = 0;
                        Video.WaitVBlank();
                    }
                }
                """, gameGear),
            DiagnosticCodes.SdkOperationTarget);
        Assert.Contains("72 are required", exception.Message);
    }

    [Fact]
    public void A_counted_loop_that_waits_for_frames_keeps_one_reservation()
    {
        var machine = new MasterSystemTestMachine(Compile("""
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

            void Main()
            {
                Video.Init();
                for (u8 i in 0..200)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, 40, 0);
                }

                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """));
        machine.RunFrames(BootFrames);

        // Each pass is a frame of its own, so the draw keeps the first four sprites.
        Assert.Equal([39, 39, 47, 47, 0xD0], machine.Vram(SatY, 5));
    }

    [Fact]
    public void Pieces_slide_off_the_top_edge_and_vanish_past_the_left_one()
    {
        var machine = new MasterSystemTestMachine(Compile("""
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

            void Main()
            {
                Video.Init();
                i16 x = -4;
                i16 y = -4;
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, y, 0);
                    Sprite.Draw(Hero, x, 80, 0);
                }
            }
            """));
        machine.RunFrames(BootFrames);

        var y = machine.Vram(SatY, 8);
        // Top face at y = -4: its upper pieces show their lower rows (SAT Y $FB), the lower ones
        // sit at line 4.
        Assert.Equal([0xFB, 0xFB, 3, 3], y[..4]);
        // Left face at x = -4: the left pieces are hidden, the right ones show at x 4.
        Assert.Equal([0xE0, 79, 0xE0, 87], y[4..8]);
        Assert.Equal(4, machine.Vram(SatXN + 10, 1)[0]);
    }

    // #1540: an i8 variable, field, or element with a runtime index is a signed coordinate without a
    // cast, as an i16 one is, and so is a negative constant: a face a few pixels past the top or the
    // left edge shows the pieces on the screen and hides the others, instead of reading -12 as 244
    // and hiding all of it. A u8 stays
    // 0..255, so 200 is x 200, the constants at the ends of the i16 range hide the whole face, and a
    // constant keeps its value through an (i16) cast. The Game Gear places each piece 48 px right and
    // 24 px down in the VDP image, whose LCD window shows lines 0-3 of the lower row of the face at y -12.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_i8_variable_or_a_negative_constant_is_a_signed_coordinate(bool gameGear)
    {
        var rom = Compile(
            """
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");
            struct P { i8 x; i8 y; }

            void Main()
            {
                Video.Init();
                i8 x = -4;
                i8 y = -12;
                P p;
                p.x = -6;
                p.y = -4;
                u8 u = 200;
                i8 ys[2];
                ys[1] = -12;
                u8 i = 1;
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, y, 0);
                    Sprite.Draw(Hero, x, 80, 0);
                    Sprite.DrawTransformed(Hero, 120, p.y, 0, false, false);
                    Sprite.DrawTransformed(Hero, p.x, 120, 0, false, false);
                    Sprite.Draw(Hero, u, 40, 0);
                    Sprite.Draw(Hero, 160, -12, 0);
                    Sprite.Draw(Hero, -4, 100, 0);
                    Sprite.Draw(Hero, -32768, 60, 0);
                    Sprite.Draw(Hero, 60, 32767, 0);
                    Sprite.Draw(Hero, (i16)(-4), 130, 0);
                    Sprite.Draw(Hero, 80, ys[i], 0);
                }
            }
            """,
            gameGear);
        var machine = new MasterSystemTestMachine(rom, gameGear);
        machine.RunFrames(BootFrames);

        // SAT Y is the line less one, $E0 for a hidden piece; each face's pieces in the order upper
        // left, upper right, lower left, lower right; then the X of each piece shown.
        int[] satY = gameGear
            ? [
                0x0B, 0x0B, 0x13, 0x13, // y -12
                0x67, 0x67, 0x6F, 0x6F, // x -4
                0x13, 0x13, 0x1B, 0x1B, // field y -4
                0x8F, 0x8F, 0x97, 0x97, // field x -6
                0x3F, 0xE0, 0x47, 0xE0, // u8 x 200: the right column is past the VDP image
                0x0B, 0x0B, 0x13, 0x13, // constant y -12
                0x7B, 0x7B, 0x83, 0x83, // constant x -4
                0xE0, 0xE0, 0xE0, 0xE0, // constant x -32768
                0xE0, 0xE0, 0xE0, 0xE0, // constant y 32767
                153, 153, 161, 161, // (i16) cast of constant x -4
                0x0B, 0x0B, 0x13, 0x13, // element y -12 at a runtime index
            ]
            : [
                0xE0, 0xE0, 0xFB, 0xFB, // y -12: the upper row is above the screen, the lower one shows lines 0-3
                0xE0, 79, 0xE0, 87, // x -4: the left column is hidden
                0xFB, 0xFB, 3, 3, // field y -4
                0xE0, 119, 0xE0, 127, // field x -6
                39, 39, 47, 47, // u8 x 200
                0xE0, 0xE0, 0xFB, 0xFB, // constant y -12
                0xE0, 99, 0xE0, 107, // constant x -4
                0xE0, 0xE0, 0xE0, 0xE0, // constant x -32768
                0xE0, 0xE0, 0xE0, 0xE0, // constant y 32767
                0xE0, 129, 0xE0, 137, // (i16) cast of constant x -4
                0xE0, 0xE0, 0xFB, 0xFB, // element y -12 at a runtime index
            ];
        int[] shownX = gameGear
            ? [88, 96, 88, 96, 44, 52, 44, 52, 168, 176, 168, 176, 42, 50, 42, 50, 248, 248, 208, 216, 208, 216, 44, 52, 44, 52, 44, 52, 44, 52, 128, 136, 128, 136]
            : [40, 48, 4, 4, 120, 128, 120, 128, 2, 2, 200, 208, 200, 208, 160, 168, 4, 4, 4, 4, 80, 88];
        var y = machine.Vram(SatY, satY.Length);
        Assert.Equal(satY, y.Select(value => (int)value));
        var xn = machine.Vram(SatXN, satY.Length * 2);
        Assert.Equal(shownX, Enumerable.Range(0, satY.Length).Where(slot => y[slot] != 0xE0).Select(slot => (int)xn[slot * 2]));
    }

    // #1540: Camera.SetPosition reads an i8 local as signed too, as every operation that takes an i16
    // and reads its operand in place does: the camera goes to x -16, as an i16 -16 would take it, not to
    // x 240.
    [Fact]
    public void Camera_set_position_reads_an_i8_local_as_signed()
    {
        var compiled = CompileWithReport("""
            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2, 3, 4);
                Scene.Map(40, 10, 4);
                Camera.Init(40, 10, 4);
                i8 cameraX = 48;
                u8 frames = 0;
                while (true)
                {
                    Camera.SetPosition(cameraX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (frames < 60) { frames += 1; } else { cameraX = -16; }
                }
            }
            """);
        var machine = new MasterSystemTestMachine(compiled.Rom);

        machine.RunFrames(50);
        Assert.True(
            MasterSystemCameraTests.AppliedCamera(machine, compiled) == (48, 0),
            $"The camera is at {MasterSystemCameraTests.AppliedCamera(machine, compiled)}, not (48, 0), before the move: the test no longer moves it back.");
        machine.RunFrames(60);
        var (x, y) = MasterSystemCameraTests.ShownCamera(machine, compiled, "after the move");
        Assert.Equal((-16, 0), ((short)x, y));
    }

    [Fact]
    public void A_transformed_draw_without_flips_draws_like_a_plain_one()
    {
        var machine = new MasterSystemTestMachine(Compile("""
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.DrawTransformed(Hero, 40, 40, 0, false, false);
                }
            }
            """));
        machine.RunFrames(BootFrames);

        Assert.Equal([39, 39, 47, 47, 0xD0], machine.Vram(SatY, 5));
    }

    [Fact]
    public void A_flipped_draw_in_an_arm_a_constant_condition_removes_needs_no_copies()
    {
        var machine = new MasterSystemTestMachine(Compile("""
            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    if (false)
                    {
                        Sprite.Draw(Hero, 40, 40, 0, true);
                    }
                    else
                    {
                        Sprite.Draw(Hero, 80, 40, 0);
                    }
                }
            }
            """));
        machine.RunFrames(BootFrames);

        Assert.Equal(80, machine.Vram(SatXN, 1)[0]);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Sample_passes_the_shared_sprite_scenario()
    {
        var sample = CompileSampleWithReport();
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path("validation/scenarios/sprite-draw.sms.json"));
        var adapter = new MasterSystemFunctionalRomAdapter(
            new MasterSystemFunctionalRomMachineFactory(Address(sample, "ticks"), new Dictionary<string, ushort> { ["x"] = Address(sample, "x") }),
            new FunctionalAdapterCapabilities(GameplayTicks: true, InputTimeline: true));

        var report = FunctionalScenarioRunner.Run(scenario, new FunctionalRomArtifact("samples/sprite-draw/sprite.sms", sample.Rom), adapter);

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }
    }

    // #4591: benchmarks/emberwick and samples/emberwick-ai on Master System and Game Gear see Hero as single-owner
    // (MaxConcurrentInstances == 1) from the prepared frame-region summary and sprite residency plan.
    [Theory]
    [InlineData("benchmarks/emberwick", false, false)]
    [InlineData("benchmarks/emberwick", false, true)]
    [InlineData("samples/emberwick-ai", true, false)]
    [InlineData("samples/emberwick-ai", true, true)]
    public void Emberwick_keeps_hero_single_owner_on_master_system_and_game_gear(string projectDir, bool usesAi, bool gameGear)
    {
        var dir = TestRepository.Directory(projectDir);
        var mainPath = Path.Combine(dir, "src", "main.rcs");
        var sources = SdkProjectSources.Plain([
            new PhysicalNamespaceSourceFile(mainPath, File.ReadAllText(mainPath)),
        ]);
        var libraryDirs = usesAi
            ? new[] { TestRepository.Directory("sdk/RetroSharp.Portable2D"), TestRepository.Directory("sdk/RetroSharp.AI") }
            : new[] { TestRepository.Directory("sdk/RetroSharp.Portable2D") };
        var libraries = SdkLibraryRegistry.FromDirectories(libraryDirs);
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var prepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            sources,
            profile.Intrinsics,
            profile.Capabilities)
        {
            BaseDirectory = dir,
            BaseLibraryRegistry = libraries,
            LibraryImports = usesAi ? ["RetroSharp.Portable2D", "RetroSharp.AI"] : ["RetroSharp.Portable2D"],
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

        var heroHandle = prepared.ResourceHandles.Single(handle => handle.Name == "Hero");
        Assert.Equal(1, prepared.SpriteResidency.Assets[heroHandle.Symbol].MaxConcurrentInstances);
        Assert.Equal(1, prepared.FrameRegions.EvaluateSpriteConcurrency()[heroHandle.Symbol].Count);
    }

    // #4787: Master System and Game Gear keep on-screen piece coordinates and shadow pointers in registers
    // across the piece loop, hiding spare sprites when a frame uses fewer pieces than reserved, keeping
    // clipped draws accurate, and staying within the register-loop cycle budget.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void On_screen_multi_piece_draws_hide_spares_and_stay_within_register_loop_budget(bool gameGear)
    {
        var directory = CreateTempDirectory();
        try
        {
            // Frame 0: 4 distinct 8x8 pieces. Frame 1: only TL (0, 0) and BR (8, 8) pieces -> 2 spare sprites.
            TestSprite.Write(Path.Combine(directory, "shape.aseprite"), 16, 16, 2, (x, y) =>
            {
                if (x < 16)
                {
                    var qx = x / 8;
                    var qy = y / 8;
                    var lx = x % 8;
                    var ly = y % 8;
                    return (lx == qx + 1 && ly == qy + 1) ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)85, (byte)170, (byte)255, (byte)255);
                }

                var fx = x - 16;
                var inTl = fx < 8 && y < 8;
                var inBr = fx >= 8 && y >= 8;
                if (!inTl && !inBr)
                {
                    return (0, 0, 0, 0);
                }

                var lfx = fx % 8;
                var lfy = y % 8;
                return (lfx == (inBr ? 2 : 1) && lfy == (inBr ? 2 : 1))
                    ? ((byte)255, (byte)255, (byte)255, (byte)255)
                    : ((byte)85, (byte)170, (byte)255, (byte)255);
            });

            var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
            var clippedX = 248 - profile.WindowX;
            var leftShownX = -8 - profile.WindowX;
            var leftHiddenX = (gameGear ? -10 : -9) - profile.WindowX;
            var topClippedY = -12 - profile.WindowY;
            var bottomClippedY = profile.Capabilities.ScreenPixels.Height - 8;
            var source = $$"""
                import RetroSharp.Portable2D;
                SpriteAsset Shape = Sprite.Asset("shape.aseprite");

                void Main()
                {
                    Video.Init();
                    u8 mark = 0;
                    u8 done = 0;
                    u8 phase = 0;
                    u8 spareFrame = 0;
                    while (true)
                    {
                        Video.WaitVBlank();
                        if (phase == 1)
                        {
                            mark = 1;
                        }
                        Sprite.Draw(Shape, 16, 8, 0);
                        Sprite.Draw(Shape, 40, 8, 0);
                        Sprite.Draw(Shape, 64, 8, 0);
                        Sprite.Draw(Shape, 16, 32, 0);
                        Sprite.Draw(Shape, 40, 32, 0);
                        Sprite.Draw(Shape, 64, 32, 0);
                        Sprite.Draw(Shape, 16, 56, 0);
                        Sprite.Draw(Shape, 40, 56, 0);
                        if (phase == 1)
                        {
                            mark = 2;
                        }
                        Sprite.Draw(Shape, 16, 80, spareFrame);
                        if (phase == 1)
                        {
                            mark = 3;
                        }
                        Sprite.Draw(Shape, {{clippedX}}, 104, spareFrame);
                        Sprite.Draw(Shape, {{leftShownX}}, 104, 0);
                        Sprite.Draw(Shape, {{leftHiddenX}}, 80, 0);
                        Sprite.Draw(Shape, 88, {{topClippedY}}, 0);
                        if (phase == 1)
                        {
                            mark = 4;
                        }
                        Sprite.Draw(Shape, {{leftShownX}}, {{topClippedY}}, 0);
                        Sprite.Draw(Shape, {{clippedX}}, {{bottomClippedY}}, spareFrame);
                        if (phase == 0)
                        {
                            spareFrame = 1;
                            phase = 1;
                        }
                        else if (phase == 1)
                        {
                            phase = 2;
                        }
                        else if (phase == 2)
                        {
                            done = 1;
                        }
                    }
                }
                """;

            var compiled = CompileInDirectory(source, directory, profile);
            var run = MasterSystemCodegenRun.Run(compiled, maxFrames: 20, gameGear: gameGear);
            // 8 on-screen 4-piece draws (32 pieces): generic loop costs ~9,775-9,999 T-states; register loop sits under 7,300 T-states.
            run.AssertSpanWithin(gameGear ? 7950 : 7900, $"8 on-screen 4-piece draws on {profile.DisplayName}");
            // 4 single-axis clipped / off-screen draws: generic clipped loop costs ~5,100-5,600+ T-states; register path sits under 4,200 (SMS) / 4,400 (GG).
            run.AssertSpanWithin(gameGear ? 4600 : 4300, $"4 clipped/off-screen draws on {profile.DisplayName}", from: 3);

            var satY = run.Machine.Vram(SatY, 61);
            var satXn = run.Machine.Vram(SatXN, 120);
            var wx = profile.WindowX;
            var wy = profile.WindowY;

            // First draw (entries 0..3) at (16, 8): 4 pieces with window bias applied.
            Assert.Equal([8 + wy - 1, 8 + wy - 1, 16 + wy - 1, 16 + wy - 1], satY[..4].Select(v => (int)v));
            Assert.Equal([16 + wx, 24 + wx, 16 + wx, 24 + wx], Enumerable.Range(0, 4).Select(slot => (int)satXn[slot * 2]));
            Assert.Equal([0, 1, 2, 3], Enumerable.Range(0, 4).Select(slot => (int)satXn[(slot * 2) + 1]));

            // Eighth draw (entries 28..31) at (40, 56): shadow pointers advanced cleanly across all 32 entries.
            Assert.Equal([56 + wy - 1, 56 + wy - 1, 64 + wy - 1, 64 + wy - 1], satY[28..32].Select(v => (int)v));
            Assert.Equal([40 + wx, 48 + wx, 40 + wx, 48 + wx], Enumerable.Range(28, 4).Select(slot => (int)satXn[slot * 2]));
            Assert.Equal([0, 1, 2, 3], Enumerable.Range(28, 4).Select(slot => (int)satXn[(slot * 2) + 1]));

            // Ninth draw (entries 32..35) at (16, 80) frame 1: TL (0,0) and BR (8,8) shown, 2 spare entries hidden ($E0).
            Assert.Equal([80 + wy - 1, 88 + wy - 1, 0xE0, 0xE0], satY[32..36].Select(v => (int)v));
            Assert.Equal<int>([16 + wx, 24 + wx], [(int)satXn[32 * 2], (int)satXn[33 * 2]]);
            Assert.Equal<int>([0, 3], [(int)satXn[(32 * 2) + 1], (int)satXn[(33 * 2) + 1]]);

            // Tenth draw (entries 36..39) X-only-clipped at right edge, frame 1: TL shown at 248, BR clipped ($E0), 2 spares hidden ($E0).
            Assert.Equal([104 + wy - 1, 0xE0, 0xE0, 0xE0], satY[36..40].Select(v => (int)v));
            Assert.Equal(248, (int)satXn[36 * 2]);
            Assert.Equal(0, (int)satXn[(36 * 2) + 1]);

            // Eleventh draw (entries 40..43) X-only-clipped at shifted X = -8 (exact left-edge boundary): right column shown at X = 0, left column hidden ($E0).
            Assert.Equal([0xE0, 104 + wy - 1, 0xE0, 112 + wy - 1], satY[40..44].Select(v => (int)v));
            Assert.Equal<int>([0, 0], [(int)satXn[41 * 2], (int)satXn[43 * 2]]);
            Assert.Equal<int>([1, 3], [(int)satXn[(41 * 2) + 1], (int)satXn[(43 * 2) + 1]]);

            // Twelfth draw (entries 44..47) past left-edge rejection boundary: all 4 pieces hidden ($E0).
            Assert.Equal([0xE0, 0xE0, 0xE0, 0xE0], satY[44..48].Select(v => (int)v));

            // Thirteenth draw (entries 48..51) at shifted Y = -5 (X on-screen, Y top-clipped with carry): upper row hidden, lower row at $FB.
            Assert.Equal([0xE0, 0xE0, 0xFB, 0xFB], satY[48..52].Select(v => (int)v));
            Assert.Equal<int>([88 + wx, 96 + wx], [(int)satXn[50 * 2], (int)satXn[51 * 2]]);
            Assert.Equal<int>([2, 3], [(int)satXn[(50 * 2) + 1], (int)satXn[(51 * 2) + 1]]);

            // Fourteenth draw (entries 52..55) 2D corner-clipped at (shifted X = -8, shifted Y = -5): only BR piece (8, 8) shown at (0, $FB).
            Assert.Equal([0xE0, 0xE0, 0xE0, 0xFB], satY[52..56].Select(v => (int)v));
            Assert.Equal(0, (int)satXn[55 * 2]);
            Assert.Equal(3, (int)satXn[(55 * 2) + 1]);

            // Fifteenth draw (entries 56..59) 2D corner-clipped at bottom-right with 2 spares (frame 1): TL shown, BR and spares hidden ($E0).
            Assert.Equal([bottomClippedY + wy - 1, 0xE0, 0xE0, 0xE0], satY[56..60].Select(v => (int)v));
            Assert.Equal(248, (int)satXn[56 * 2]);
            Assert.Equal(0, (int)satXn[(56 * 2) + 1]);

            Assert.Equal(0xD0, satY[60]);
            Assert.Equal(0, run.Machine.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // #4787: When paged sprites are present (Paged.HasAssets == true), on-screen paged draws add DrawTileBase
    // from a register, static draws in the same program keep DrawTileBase == 0, spare sprites are hidden on
    // smaller paged frames, and clipped paged draws still apply DrawTileBase.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paged_and_static_multi_piece_draws_write_expected_on_screen_and_clipped_entries(bool gameGear)
    {
        var directory = CreateTempDirectory();
        try
        {
            const int pagedFrames = 65; // 65 * 4 = 260 distinct tiles (> 256) -> promoted to paged
            TestSprite.Write(Path.Combine(directory, "paged.aseprite"), 16, 16, pagedFrames, (x, y) =>
            {
                var frame = x / 16;
                var fx = x % 16;
                if (frame == 1)
                {
                    var inTl = fx < 8 && y < 8;
                    var inBr = fx >= 8 && y >= 8;
                    if (!inTl && !inBr)
                    {
                        return (0, 0, 0, 0);
                    }
                }

                var qx = fx / 8;
                var qy = y / 8;
                var lx = fx % 8;
                var ly = y % 8;
                var code = (frame * 4) + (qy * 2) + qx + 1;
                var bit = (ly * 8) + lx;
                return (bit < 12 && ((code >> bit) & 1) != 0)
                    ? ((byte)255, (byte)255, (byte)255, (byte)255)
                    : ((byte)170, (byte)85, (byte)0, (byte)255);
            });
            TestPng.Write(Path.Combine(directory, "static_box.png"), 16, 16, (x, y) =>
            {
                var qx = x / 8;
                var qy = y / 8;
                var lx = x % 8;
                var ly = y % 8;
                return (lx == qx && ly == qy)
                    ? ((byte)0, (byte)255, (byte)255, (byte)255)
                    : ((byte)0, (byte)85, (byte)170, (byte)255);
            });

            var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
            var clippedX = 248 - profile.WindowX;
            var leftShownX = -8 - profile.WindowX;
            var topClippedY = -12 - profile.WindowY;
            var source = $$"""
                import RetroSharp.Portable2D;
                SpriteAsset PagedHero = Sprite.Asset("paged.aseprite");
                SpriteAsset StaticBox = Sprite.Asset("static_box.png");

                void Main()
                {
                    Video.Init();
                    u8 mark = 0;
                    u8 done = 0;
                    u8 step = 0;
                    u8 heroFrame = 0;
                    while (true)
                    {
                        Video.WaitVBlank();
                        if (step == 10)
                        {
                            mark = 1;
                        }
                        Sprite.Draw(PagedHero, 16, 8, 0);
                        Sprite.Draw(PagedHero, 40, 8, 0);
                        Sprite.Draw(PagedHero, 64, 8, 0);
                        Sprite.Draw(StaticBox, 16, 32, 0);
                        Sprite.Draw(StaticBox, 40, 32, 0);
                        Sprite.Draw(StaticBox, 64, 32, 0);
                        if (step == 10)
                        {
                            mark = 2;
                        }
                        Sprite.Draw(PagedHero, 16, 56, heroFrame);
                        Sprite.Draw(PagedHero, {{clippedX}}, 80, 0);
                        Sprite.Draw(PagedHero, 88, {{topClippedY}}, 0);
                        Sprite.Draw(PagedHero, {{leftShownX}}, {{topClippedY}}, 0);
                        step += 1;
                        if (step == 12)
                        {
                            heroFrame = 1;
                        }
                        else if (step == 20)
                        {
                            done = 1;
                        }
                    }
                }
                """;

            var compiled = CompileInDirectory(source, directory, profile);
            Assert.Equal("paged", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "PagedHero").Residency);
            Assert.Equal("resident", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "StaticBox").Residency);
            var residentTiles = compiled.ExtensionSections.Sprites().ResidentTiles;
            Assert.True(residentTiles >= 4, $"Expected at least 4 resident tiles so paged DrawTileBase is non-zero, got {residentTiles}.");

            var run = MasterSystemCodegenRun.Run(compiled, maxFrames: 40, gameGear: gameGear);
            // 3 paged + 3 static 4-piece on-screen draws (24 pieces): generic loop costs ~10,135-10,303 T-states; register loop sits under 8,300 T-states.
            run.AssertSpanWithin(9000, $"6 on-screen 4-piece draws with paged sprites on {profile.DisplayName}");

            var satY = run.Machine.Vram(SatY, 41);
            var satXn = run.Machine.Vram(SatXN, 80);
            var wx = profile.WindowX;
            var wy = profile.WindowY;

            // Entry 0..3: PagedHero on-screen at (16, 8), frame 0 -> tiles shifted by non-zero DrawTileBase (>= residentTiles).
            Assert.Equal([8 + wy - 1, 8 + wy - 1, 16 + wy - 1, 16 + wy - 1], satY[..4].Select(v => (int)v));
            Assert.Equal([16 + wx, 24 + wx, 16 + wx, 24 + wx], Enumerable.Range(0, 4).Select(slot => (int)satXn[slot * 2]));
            var pagedBase = (int)satXn[1];
            Assert.True(pagedBase >= residentTiles, $"Expected paged on-screen tile base >= {residentTiles}, got {pagedBase}.");
            Assert.Equal([pagedBase, pagedBase + 1, pagedBase + 2, pagedBase + 3], Enumerable.Range(0, 4).Select(slot => (int)satXn[(slot * 2) + 1]));

            // Entry 12..15: StaticBox on-screen at (16, 32) -> DrawTileBase == 0, uses resident tiles 0..3.
            Assert.Equal([32 + wy - 1, 32 + wy - 1, 40 + wy - 1, 40 + wy - 1], satY[12..16].Select(v => (int)v));
            Assert.Equal([16 + wx, 24 + wx, 16 + wx, 24 + wx], Enumerable.Range(12, 4).Select(slot => (int)satXn[slot * 2]));
            Assert.Equal([0, 1, 2, 3], Enumerable.Range(12, 4).Select(slot => (int)satXn[(slot * 2) + 1]));

            // Entry 24..27: PagedHero on-screen at (16, 56), frame 1 -> 2 shown pieces with non-zero DrawTileBase, 2 spare hidden ($E0).
            Assert.Equal([56 + wy - 1, 64 + wy - 1, 0xE0, 0xE0], satY[24..28].Select(v => (int)v));
            Assert.Equal<int>([16 + wx, 24 + wx], [(int)satXn[24 * 2], (int)satXn[25 * 2]]);
            var sparePagedBase = (int)satXn[(24 * 2) + 1];
            Assert.True(sparePagedBase >= residentTiles, $"Expected paged spare-frame tile base >= {residentTiles}, got {sparePagedBase}.");
            Assert.Equal(sparePagedBase + 1, (int)satXn[(25 * 2) + 1]);

            // Entry 28..31: PagedHero X-only-clipped at right edge (248, 80), frame 0 -> left column shown with non-zero DrawTileBase, right column hidden ($E0).
            Assert.Equal([80 + wy - 1, 0xE0, 88 + wy - 1, 0xE0], satY[28..32].Select(v => (int)v));
            Assert.Equal<int>([248, 248], [(int)satXn[28 * 2], (int)satXn[30 * 2]]);
            var clippedBase = (int)satXn[(28 * 2) + 1];
            Assert.True(clippedBase >= residentTiles, $"Expected paged clipped tile base >= {residentTiles}, got {clippedBase}.");
            Assert.Equal(clippedBase + 2, (int)satXn[(30 * 2) + 1]);

            // Entry 32..35: PagedHero Y-only-clipped at top edge (X on-screen, shifted Y = -5), frame 0 -> lower row shown with non-zero DrawTileBase.
            Assert.Equal([0xE0, 0xE0, 0xFB, 0xFB], satY[32..36].Select(v => (int)v));
            Assert.Equal<int>([88 + wx, 96 + wx], [(int)satXn[34 * 2], (int)satXn[35 * 2]]);
            var yClippedBase = (int)satXn[(34 * 2) + 1];
            Assert.True(yClippedBase >= residentTiles + 2, $"Expected paged Y-clipped lower-row tile >= {residentTiles + 2}, got {yClippedBase}.");
            Assert.Equal(yClippedBase + 1, (int)satXn[(35 * 2) + 1]);

            // Entry 36..39: PagedHero 2D corner-clipped at (shifted X = -8, shifted Y = -5), frame 0 -> BR piece shown at (0, $FB) with non-zero DrawTileBase.
            Assert.Equal([0xE0, 0xE0, 0xE0, 0xFB], satY[36..40].Select(v => (int)v));
            Assert.Equal(0, (int)satXn[39 * 2]);
            var cornerClippedTile = (int)satXn[(39 * 2) + 1];
            Assert.True(cornerClippedTile >= residentTiles + 3, $"Expected paged 2D corner-clipped BR tile >= {residentTiles + 3}, got {cornerClippedTile}.");

            Assert.Equal(0xD0, satY[40]);
            Assert.Equal(0, run.Machine.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-sprite-draw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static MasterSystemCompileResult CompileInDirectory(string source, string directory, MasterSystemProfile profile) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

    private static byte[] CompileSample() => Compile(File.ReadAllText(TestRepository.Path(Sample)));

    private static MasterSystemCompileResult CompileSampleWithReport() =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(TestRepository.Path(Sample)),
            Path.GetDirectoryName(TestRepository.Path(Sample)),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

    private static ushort Address(MasterSystemCompileResult result, string name) =>
        result.UserVariables.Single(variable => variable.Name == name).Address;

    private static byte[] Compile(string source, bool gameGear = false) => CompileWithReport(source, gameGear).Rom;

    private static MasterSystemCompileResult CompileWithReport(string source, bool gameGear = false) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source.StartsWith("import", StringComparison.Ordinal) ? source : "import RetroSharp.Portable2D;\n" + source,
            Path.GetDirectoryName(TestRepository.Path(Sample)),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
}
