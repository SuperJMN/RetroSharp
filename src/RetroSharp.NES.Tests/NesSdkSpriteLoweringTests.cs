namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.TestSupport;
using Xunit;
using static NesSdkOperationBoundaryTests;
using static NesTestAssets;

/// <summary>
/// Sprite draws on the NES: the cases every target shares come from <see cref="SdkSpriteLoweringTests"/>;
/// these are the NES's own sprite limits, tables and palettes.
/// </summary>
public sealed class NesSdkSpriteLoweringTests : SdkSpriteLoweringTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // The second table of the frames has 44 of 256 entries, and what follows them would show pieces that may be blank, so the
    // test reads the table of hardware sprites.
    [Fact]
    public void A_frame_past_the_last_of_300_hides_every_hardware_sprite()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-past").FullName;
        Enumerable.Range(0, 300)
            .Aggregate(new TestAseprite(8, 16).Layer("only"), (art, _) => art.Frame(100, TestAseprite.Cel.Of(0, 0, 5, "1", "1", "1", "1", "1", "1", "1", "1")))
            .Write(directory, "hero.aseprite");
        var run = Target.Run(Target.Build(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main() { Video.Init(); u8 at = 0; while (true) { Video.WaitVBlank(); Sprite.Draw(Hero, 40, 48, (u16)(at + 299)); } }
            """,
            directory));
        const int Shadow = 0x200, FirstHiddenLine = 0xEF;
        int[] Shown() => [.. Enumerable.Range(0, 64).Where(sprite => run.ByteAt(Shadow + (sprite * 4)) < FirstHiddenLine)];

        run.RunFrames(20);
        Assert.Equal(0, Assert.Single(Shown()));
        run.SetByteAt(run.Variables["at"].Address, 1);
        run.RunFrames(25);
        Assert.Empty(Shown());
    }

    // The tiles of a frame's two palettes hold the same tones, so what one stores serves the other. The second frame's first
    // two pieces are the first frame's a pixel lower, but its cut keeps the first row: the first frame's other palette
    // already stores them there, and from the next row the third piece would be one more tile. The third frame only makes the
    // first palette's colors the most used ones, which the sheet's first palette takes.
    [Fact]
    public void A_two_palette_drawing_keeps_its_cells_where_its_palettes_already_share_their_tiles()
    {
        string[] p = ["1231231", "1121223", "1112333", "1211213", "1321111", "1113222", "1222231"];
        string[] q = ["1112223", "1323231", "1112112", "1233333", "1212221", "1111132", "1331122"];
        string[] s = ["1313122", "1221113", "1222333", "1123121", "1111222", "1332131", "1213113"];
        const string blank = "00000000";
        string[] Piece(string[] rows, bool lower) => [.. lower ? [blank] : Array.Empty<string>(), .. rows.Select(row => row + "0"), .. lower ? [] : new[] { blank }];
        string[] OtherPalette(string[] rows) => [.. rows.Select(row => row.Replace('1', '4').Replace('2', '5').Replace('3', '6'))];
        string[] Beside(params string[][] pieces) => [.. Enumerable.Range(0, 8).Select(y => string.Concat(pieces.Select(piece => piece[y])))];
        string[] empty = [.. Enumerable.Repeat(blank, 8)];
        var directory = NesTestAssets.WriteSprite(
            "hero.aseprite",
            [(0, 0, 0, 0), (252, 252, 252, 255), (124, 124, 124, 255), (0, 0, 0, 255), (248, 184, 0, 255), (228, 0, 88, 255), (68, 40, 188, 255)],
            [
                Beside(Piece(p, false), Piece(q, false), OtherPalette(Piece(p, true)), OtherPalette(Piece(q, true)), OtherPalette(Piece(s, true))),
                Beside(Piece(p, true), Piece(q, true), OtherPalette(Piece(s, true)), empty, empty),
                Beside(Piece(p, false), Piece(q, false), Piece(p, false), Piece(q, false), Piece(p, false)),
            ]);

        var build = Target.Build(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, 40, 0);
                    Sprite.Draw(Hero, 40, 80, 1);
                }
            }
            """,
            directory);

        Assert.Equal(5, Assert.Single(build.ReportSections.Sprites().Assets).Tiles);
    }

    // Five colors take two palettes, whose pieces overlap: both layers of a frame start at the row its drawing moved to.
    [Fact]
    public void A_two_palette_drawing_that_moves_down_a_pixel_shares_the_tiles_of_both_its_layers()
    {
        string[] still = ["11111110", "12222210", "12333210", "12343210", "12353210", "12222410", "11111510", "00000000"];
        var directory = NesTestAssets.WriteSprite(
            "hero.aseprite",
            [(0, 0, 0, 0), (255, 255, 255, 255), (117, 117, 117, 255), (0, 0, 0, 255), (248, 56, 0, 255), (0, 120, 248, 255)],
            [still, ["00000000", .. still[..7]]]);
        var run = Target.Run(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, 40, 0);
                    Sprite.Draw(Hero, 80, 40, 1);
                }
            }
            """,
            directory);
        run.RunFrames(10);

        var cells = run.ShownSprites.Select(cell => (cell.X, cell.Y, cell.Tile, cell.FlipX, cell.FlipY)).ToArray();
        Assert.Equal(4, cells.Length);
        Assert.Equal(cells[..2].Select(cell => cell with { X = 80, Y = cell.Y + 1 }), cells[2..]);
    }

    // Every frame of the art starts at its fourth row, so all show one list cut from there. Near the top of the screen each
    // form of draw places the narrow frame alike, a line lower only where cells cut from its first row would start on the
    // line that the PPU draws no sprite on.
    [Fact]
    public void Every_form_of_draw_places_a_frame_cut_from_a_lower_row_alike_at_the_top_of_the_screen()
    {
        string[] Lower(string row) => [.. Enumerable.Range(0, 16).Select(y => y is >= 3 and < 11 ? row : new string('0', 16))];
        var run = Target.Run(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main() {
                Video.Init();
                i16 y = -3;
                u8 narrow = 1;
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, y, narrow);
                    Sprite.Draw(Hero, 80, y, narrow);
                    Sprite.DrawTransformed(Hero, 120, y, narrow, false, false);
                    Sprite.Draw(Hero, 160, y, 1);
                    y = y == 2 ? -2 : y + 1;
                }
            }
            """,
            NesTestAssets.WriteSprite("hero.aseprite", Tones, [Lower("1111111111111111"), Lower("1111111100000000")]));
        run.RunFrames(10);

        var shown = Enumerable.Range(11, 5).Select(frame =>
        {
            run.RunFrames(frame);
            return run.ShownSprites.Where(cell => cell.X % 40 == 0).Select(cell => (cell.X, cell.Y)).ToArray();
        }).ToArray();
        Assert.All(shown, cells => Assert.Equal([40, 80, 120, 160], cells.Where(cell => cell.Y == cells[0].Y).Select(cell => cell.X)));
        Assert.Equal([1, 2, 4, 4, 5], shown.Select(cells => cells[0].Y).Order());
    }

    [Fact]
    public void Two_draws_pay_for_each_extra_frame_only_once()
    {
        string[] WithoutCell(int cell) => [.. Enumerable.Range(0, 32).Select(y =>
            string.Concat(Enumerable.Range(0, 32).Select(x => (y / 8 * 4) + (x / 8) == cell % 16 ? '0' : '1')))];
        int Bytes(int frameCount) => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main() {
                Video.Init();
                i16 x = 40;
                u8 frame = 0;
                bool left = false;
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, x, 40, frame, left);
                    Sprite.Draw(Hero, x, 96, frame, left);
                    frame = (frame + 1) & 3;
                    left = !left;
                }
            }
            """,
            NesTestAssets.WriteSprite("hero.aseprite", Tones, [.. Enumerable.Range(0, frameCount).Select(WithoutCell)])).Report.CodeOwners.Sum(range => range.Length);

        // Twelve more frames of fifteen pieces, with room for five bytes per piece and five per frame.
        Assert.InRange(Bytes(16) - Bytes(4), 0, 12 * (15 * 5 + 5));
    }

    [Fact]
    public void An_empty_frame_hides_the_previous_pieces_and_keeps_the_next_draw()
    {
        var run = Target.Run(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Shot = Sprite.Asset("blink.aseprite");
            void Main() {
                Video.Init();
                u8 frame = 0;
                while (true) {
                    Sprite.Draw(Shot, 40, 48, frame);
                    Sprite.Draw(Shot, 80, 48, 0);
                    Video.WaitVBlank();
                    frame = frame == 2 ? 0 : frame + 1;
                }
            }
            """,
            NesTestAssets.WriteSprite("blink.aseprite", Tones,
                [Rows(16, 8, "1111111100000000"), Rows(16, 8, "0000000000000000"), Rows(16, 8, "0000000011111111")]));
        run.RunFrames(12);

        var frames = run.PublishedSprites.Select(cells => cells.Select(cell => cell.X).ToArray()).ToArray();
        Assert.Contains(frames, xs => xs.SequenceEqual([40, 80]));
        Assert.Contains(frames, xs => xs.SequenceEqual([80]));
        Assert.Contains(frames, xs => xs.SequenceEqual([48, 80]));
    }

    // A draw names a frame with a byte, so it shows the 256th and never those past it, whether all frames show the same
    // pieces or each lists its own.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sprite_may_have_more_frames_than_a_draw_can_name(bool listed)
    {
        var frames = Enumerable.Range(0, 257).Select(frame => Rows(16, 8, listed && frame % 2 != 0 ? "0000000011111111" : "1111111100000000")).ToArray();
        var run = Target.Run(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Shot = Sprite.Asset("many.aseprite", 1);
            void Main() {
                Video.Init();
                u8 frame = 255;
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Shot, 40, 48, frame);
                    Sprite.Draw(Shot, 40, 80, 255);
                }
            }
            """,
            NesTestAssets.WriteSprite("many.aseprite", Tones, frames));
        run.RunFrames(10);

        Assert.Equal([(listed ? 48 : 40, 48), (listed ? 48 : 40, 80)], run.ShownSprites.Select(cell => (cell.X, cell.Y)));
    }

    [Fact]
    public void Runtime_draw_checks_overlay_palette_requirements_in_every_frame()
    {
        var baseDirectory = WriteLateOverlaySprite();
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Shot = Sprite.Asset("late-overlay.aseprite");
                              void Main()
                              {
                                  u8 frame = 0;
                                  Sprite.Draw(Shot, 24, 40, frame, false, 3);
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory),
            DiagnosticCodes.SdkOperationTarget, "Sprite.Draw(Shot, 24, 40, frame, false, 3)");

        Assert.Equal(
            "NES sprite asset 'Shot' needs sprite palette slot 4 for an automatic PNG overlay, but target 'nes' supports slots 0..3. Choose a lower base slot or reduce the sprite to three opaque colors.",
            exception.Diagnostics[0].Message);
    }

    [Fact]
    public void Repeated_draws_of_a_sprite_that_lists_each_frame_keep_its_pieces()
    {
        var baseDirectory = WriteShot();
        const string source = $$"""
                              import RetroSharp.Portable2D;
                              {{Shot}}
                              void Main()
                              {
                                  Video.Init();
                                  u8 frame = 0;
                                  while (true)
                                  {
                                      Sprite.Draw(Shot, 24, 40, frame);
                                      Sprite.Draw(Shot, 80, 40, frame);
                                      Video.WaitVBlank();
                                      frame ^= 1;
                                  }
                              }
                              """;

        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory));
        cpu.RunFrames(8);
        var visibleX = cpu.OamDmaTransfers
            .Select(transfer => Enumerable.Range(0, 64)
                .Where(slot => transfer.SourceSnapshot[slot * 4] != 0xFF)
                .Select(slot => transfer.SourceSnapshot[slot * 4 + 3])
                .ToArray())
            .ToArray();

        Assert.Contains(visibleX, positions => positions.SequenceEqual(new byte[] { 24, 24, 80, 80 }));
        Assert.Contains(visibleX, positions => positions.SequenceEqual(new byte[] { 16, 24, 32, 72, 80, 88 }));
    }

    [Fact]
    public void A_sprite_shows_an_overlay_piece_only_where_its_colors_are()
    {
        var palette = new[]
        {
            (R: (byte)0, G: (byte)0, B: (byte)0, A: (byte)0),
            (R: (byte)255, G: (byte)255, B: (byte)255, A: (byte)255),
            (R: (byte)190, G: (byte)190, B: (byte)190, A: (byte)255),
            (R: (byte)120, G: (byte)120, B: (byte)120, A: (byte)255),
            (R: (byte)60, G: (byte)60, B: (byte)60, A: (byte)255),
            (R: (byte)20, G: (byte)20, B: (byte)20, A: (byte)255),
        };
        var row = "11111111" + "22222222" + "33333333" + "44445555";
        var baseDirectory = NesTestAssets.WriteSprite("overlay.aseprite", palette, [Enumerable.Repeat(row, 8).ToArray()]);
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Shot = Sprite.Asset("overlay.aseprite");
                              void Main() { Video.Init(); while (true) { Sprite.Draw(Shot, 24, 40, 0, false, 1); Video.WaitVBlank(); } }
                              """;

        var pieces = PublishedPieces(ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory));

        Assert.Equal(new[] { (X: (byte)24, Palette: (byte)1), (X: (byte)32, Palette: (byte)1), (X: (byte)40, Palette: (byte)1), (X: (byte)48, Palette: (byte)2) }, pieces);
    }

    [Fact]
    public void Compiles_logical_sprite_draw_to_nes_oam_and_chr_data()
    {
        var baseDirectory = WriteSpriteAsset(
            "hero.nes.png",
            """
            {
              "platforms": {
                "nes": {
                  "frames": [
                    [
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111",
                      "11111111"
                    ]
                  ]
                }
              }
            }
            """);

        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.nes.png");
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 24, 32, 0, 0, 2);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var chr = rom.Skip(16 + 32 * 1024).Take(8 * 1024).ToArray();
        // Mapper-0 CHR holds the background table ($0000) in bytes 0..4095 and the sprite table ($1000) in bytes 4096..8191.
        var spriteTile = chr.Skip((4 * 1024) + (6 * 16)).Take(16).ToArray();

        Assert.Equal(Enumerable.Repeat((byte)0xFF, 8).Concat(Enumerable.Repeat((byte)0x00, 8)), spriteTile);

        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(6);
        var transfer = cpu.OamDmaTransfers.Last();
        Assert.Equal((byte)0x02, transfer.SourcePage);
        Assert.Equal((byte)31, transfer.SourceSnapshot[0]);
        Assert.Equal((byte)6, transfer.SourceSnapshot[1]);
        Assert.Equal((byte)2, transfer.SourceSnapshot[2]);
        Assert.Equal((byte)24, transfer.SourceSnapshot[3]);
    }

    [Fact]
    public void Sprite_draw_transformed_lowers_vertical_flip_to_nes_oam()
    {
        var baseDirectory = WriteSpriteAsset(
            "hero.nes.png",
            """
            {
              "platforms": {
                "nes": {
                  "frames": [[
                    "11111111", "11111111", "11111111", "11111111",
                    "11111111", "11111111", "11111111", "11111111",
                    "11111111", "11111111", "11111111", "11111111",
                    "11111111", "11111111", "11111111", "11111111"
                  ]]
                }
              }
            }
            """);
        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.nes.png");
                              void Main() {
                                  Video.Init();
                                  Sprite.DrawTransformed(Hero, 24, 32, 0, false, true);
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA9, 0x80, 0x8D, 0x02, 0x02]), "sprite_draw_transformed should lower logical flipY to the NES OAM Y-flip bit.");
    }

    [Fact]
    public void Dynamic_multitile_sprite_draw_keeps_one_frame_selection_across_all_oam_pieces()
    {
        // Give all 8 cells (4 per frame across 2 frames) distinct asymmetric pixel patterns so flip-aware
        // deduplication keeps 8 unique tiles and the test verifies frame coherence across all 4 OAM pieces.
        static string[] DistinctFrame(int frameIndex)
        {
            var rows = new string[16];
            for (var y = 0; y < 16; y++)
            {
                var chars = new char[16];
                for (var x = 0; x < 16; x++)
                {
                    var cell = ((y / 8) * 2) + (x / 8);
                    var lx = x % 8;
                    var ly = y % 8;
                    var id = (frameIndex * 4) + cell + 1;
                    chars[x] = (lx, ly) switch
                    {
                        (0, 0) => '1',
                        (1, 0) => '2',
                        (_, 1) => ((id >> lx) & 1) != 0 ? '1' : '0',
                        _ => '0',
                    };
                }

                rows[y] = new string(chars);
            }

            return rows;
        }

        var baseDirectory = NesTestAssets.WriteSprite("hero.nes.aseprite", [(0, 0, 0, 0), (255, 255, 255, 255), (117, 117, 117, 255)], [DistinctFrame(0), DistinctFrame(1)]);
        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.nes.aseprite");
                              void Main() {
                                  Video.Init();
                                  u8 frame = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 24, 32, frame, false, 0);
                                      frame ^= 1;
                                  }
                              }
                              """;
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var cpu = new NesTestCpu(rom);

        cpu.RunFrames(8);

        var publishedTiles = cpu.OamDmaTransfers
            .Select(transfer => new[]
            {
                transfer.SourceSnapshot[1],
                transfer.SourceSnapshot[5],
                transfer.SourceSnapshot[9],
                transfer.SourceSnapshot[13],
            })
            .Where(tiles => tiles[0] != 0xFF)
            .ToArray();
        Assert.NotEmpty(publishedTiles);
        Assert.All(
            publishedTiles,
            tiles => Assert.Equal(
                Enumerable.Range(0, tiles.Length).Select(offset => (byte)(tiles[0] + offset)),
                tiles));
        var frameBases = publishedTiles.Select(tiles => tiles[0]).Distinct().Order().ToArray();
        Assert.Equal(2, frameBases.Length);
        Assert.Equal(4, frameBases[1] - frameBases[0]);
    }


    [Fact]
    public void Rejects_png_overlay_draw_when_base_palette_slot_has_no_overlay_slot()
    {
        var baseDirectory = WriteSpritePng(
            "hero.nes.png",
            8,
            8,
            [
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
                (R: (byte)0xFC, G: (byte)0xBC, B: (byte)0xB0, A: (byte)0xFF),
                (R: (byte)0xD8, G: (byte)0x28, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF, A: (byte)0xFF),
            ],
            Rows(
                8,
                8,
                "11111111",
                "11111111",
                "22222222",
                "22222222",
                "33333333",
                "33333333",
                "11114411",
                "11114411"));

        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.png");
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 24, 32, 0, false, 3);
                                  }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory),
            DiagnosticCodes.SdkOperationTarget, "Sprite.Draw(Hero, 24, 32, 0, false, 3)");

        Assert.Equal(
            "NES sprite asset 'Hero' needs sprite palette slot 4 for an automatic PNG overlay, but target 'nes' supports slots 0..3. Choose a lower base slot or reduce the sprite to three opaque colors.",
            exception.Diagnostics[0].Message);
    }


    [Fact]
    public void Rejects_logical_sprite_assets_that_exceed_nes_sprite_count()
    {
        var rows = Enumerable.Repeat(new string('1', 65 * 8), 8);
        var rowJson = string.Join(",", rows.Select(row => $"\"{row}\""));
        var baseDirectory = WriteSpriteAsset(
            "wide.nes.png",
            "{\"platforms\":{\"nes\":{\"frames\":[[" + rowJson + "]]}}}");

        const string source = """
                              SpriteAsset Wide = Sprite.Asset("wide.nes.png");
                              void Main() {
                                  while (true) {
                                      Sprite.Draw(Wide, 0, 0, 0);
                                  }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsInFile(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(baseDirectory, "wide.nes.png"));

        Assert.Contains("NES sprite asset 'wide.nes.png' frame 0 needs 65 hardware sprites, but the hardware limit is 64.", exception.Message);
    }

    // On NES, OAM keeps hardware sprites in call-site order (docs/Portable2DSprites.md, docs/NesTarget.md): inside a
    // counted loop, a smaller draw written before a larger one stays earlier in OAM so it appears in front (#4563).
    [Fact]
    public void Counted_loop_draws_of_different_sizes_keep_call_site_order_in_nes_oam()
    {
        var directory = WriteSpritePng("small.png", 8, 8, [.. Enumerable.Repeat("11111111", 8)]);
        TestPng.Write(Path.Combine(directory, "big.png"), 16, 16, (_, _) => (0xFF, 0xFF, 0xFF));

        const string source = """
            import RetroSharp.Portable2D;
            SpriteAsset Small = Sprite.Asset("small.png");
            SpriteAsset Big = Sprite.Asset("big.png");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    for (u8 i in 0..3)
                    {
                        u8 y = 16 + i * 24;
                        Sprite.Draw(Small, 44, y, 0);
                        Sprite.Draw(Big, 40, y, 0);
                    }
                    Video.WaitVBlank();
                }
            }
            """;

        var run = Target.Run(source, directory);
        run.RunFrames(10);

        // Small's 3-pass band precedes Big's 3-pass band in OAM: entries 0..2 are at x=44, entries 3..14 at x=40/48.
        var shownX = run.ShownSprites.Select(cell => cell.X).ToArray();
        Assert.Equal(15, shownX.Length);
        Assert.Equal(new[] { 44, 44, 44 }, shownX[..3]);
        Assert.All(shownX[3..], x => Assert.True(x is 40 or 48));
    }

    private static string WriteLateOverlaySprite()
    {
        var palette = OverlayPalette();
        var widestBaseRow = new string('1', 48) + "22222222" + "33333333";
        var lateOverlayRow = "12344555" + new string('0', 56);
        return NesTestAssets.WriteSprite(
            "late-overlay.aseprite",
            palette,
            [Enumerable.Repeat(widestBaseRow, 8).ToArray(), Enumerable.Repeat(lateOverlayRow, 8).ToArray()]);
    }

    private static (byte R, byte G, byte B, byte A)[] OverlayPalette() =>
    [
        (0, 0, 0, 0),
        (255, 255, 255, 255),
        (190, 190, 190, 255),
        (120, 120, 120, 255),
        (60, 60, 60, 255),
        (20, 20, 20, 255),
    ];

    private static (byte X, byte Palette)[] PublishedPieces(byte[] rom)
    {
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(8);
        return cpu.OamDmaTransfers
            .Select(transfer => Enumerable.Range(0, 64)
                .Where(slot => transfer.SourceSnapshot[slot * 4] != 0xFF)
                .Select(slot => (
                    X: transfer.SourceSnapshot[slot * 4 + 3],
                    Palette: (byte)(transfer.SourceSnapshot[slot * 4 + 2] & 0x03)))
                .ToArray())
            .First(pieces => pieces.Length > 0);
    }
}
