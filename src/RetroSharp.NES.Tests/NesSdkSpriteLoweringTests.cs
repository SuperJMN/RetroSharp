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

    protected override bool CutsSheetFramesFromTheirOwnRows => false;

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
        var directory = Directory.CreateTempSubdirectory("RetroSharp.NES.Tests-").FullName;
        TestPng.WriteFrames(
            Path.Combine(directory, "hero.png"),
            40,
            8,
            [(0, 0, 0, 0), (252, 252, 252, 255), (124, 124, 124, 255), (0, 0, 0, 255), (248, 184, 0, 255), (228, 0, 88, 255), (68, 40, 188, 255)],
            Beside(Piece(p, false), Piece(q, false), OtherPalette(Piece(p, true)), OtherPalette(Piece(q, true)), OtherPalette(Piece(s, true))),
            Beside(Piece(p, true), Piece(q, true), OtherPalette(Piece(s, true)), empty, empty),
            Beside(Piece(p, false), Piece(q, false), Piece(p, false), Piece(q, false), Piece(p, false)));

        var build = Target.Build(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.png", 40, 8, 2, 40, 8, 0, 0);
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
        var directory = Directory.CreateTempSubdirectory("RetroSharp.NES.Tests-").FullName;
        TestPng.WriteFrames(
            Path.Combine(directory, "hero.png"),
            8,
            8,
            [(0, 0, 0, 0), (255, 255, 255, 255), (117, 117, 117, 255), (0, 0, 0, 255), (248, 56, 0, 255), (0, 120, 248, 255)],
            still,
            ["00000000", .. still[..7]]);
        var run = Target.Run(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.png", 8, 8, 2, 8, 8, 0, 0);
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

    [Fact]
    public void Explicit_png_layout_accepts_256_frames_and_rejects_257_before_lowering()
    {
        var frames = Enumerable.Range(0, 257).Select(_ => Rows(8, 8)).ToArray();
        var baseDirectory = WriteSpritePng("many.png", 8, 8, frames);
        const string accepted = """
                                import RetroSharp.Portable2D;
                                SpriteAsset Shot = Sprite.Asset("many.png", 8, 8, 1, 8, 8, 0, 0);
                                void Main() { }
                                """;

        var acceptedDirectory = WriteSpritePng("many.png", 8, 8, frames.Take(256).ToArray());
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(accepted, acceptedDirectory));

        var exception = DiagnosticAssert.ThrowsInFile(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(accepted, baseDirectory),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(baseDirectory, "many.png"));
        Assert.Equal(
            "NES sprite asset 'Shot' has 257 frames, but explicit layouts support at most 256.",
            exception.Diagnostics[0].Message);
        Assert.Equal("resource 'Shot' declared here", Assert.Single(exception.Diagnostics[0].Notes).Message);
    }

    [Fact]
    public void Runtime_draw_checks_overlay_palette_requirements_in_every_frame()
    {
        var baseDirectory = WriteLateOverlaySpritePng();
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Shot = Sprite.Asset("late-overlay.png", 64, 8, 2, 8, 8, 0, 0);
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
    public void Repeated_explicit_draws_keep_frame_local_compositions_when_sdk_draw_sharing_is_enabled()
    {
        var baseDirectory = WriteShotPng();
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
    public void Explicit_png_layout_preserves_overlay_palette_order_and_nonzero_alpha_without_changing_legacy_threshold()
    {
        var palette = new[]
        {
            (R: (byte)0, G: (byte)0, B: (byte)0, A: (byte)0),
            (R: (byte)255, G: (byte)255, B: (byte)255, A: (byte)1),
            (R: (byte)190, G: (byte)190, B: (byte)190, A: (byte)1),
            (R: (byte)120, G: (byte)120, B: (byte)120, A: (byte)1),
            (R: (byte)60, G: (byte)60, B: (byte)60, A: (byte)1),
            (R: (byte)20, G: (byte)20, B: (byte)20, A: (byte)1),
        };
        var row = "11111111" + "22222222" + "33333333" + "44445555";
        var baseDirectory = WriteSpritePng("alpha.png", 32, 8, palette, Enumerable.Repeat(row, 8).ToArray());
        const string explicitSource = """
                                      import RetroSharp.Portable2D;
                                      SpriteAsset Shot = Sprite.Asset("alpha.png", 32, 8, 2, 8, 8, 0, 0);
                                      void Main() { Video.Init(); while (true) { Sprite.Draw(Shot, 24, 40, 0, false, 1); Video.WaitVBlank(); } }
                                      """;
        const string shortSource = """
                                    SpriteAsset Shot = Sprite.Asset("alpha.png", 32, 8, 2); void Main() { Video.Init(); while (true) { Sprite.Draw(Shot, 24, 40, 0, false, 1); Video.WaitVBlank(); } }
                                    """;

        var explicitPieces = PublishedPieces(ExplicitPortable2DTestHost.Nes.CompileSource(explicitSource, baseDirectory));
        var shortPieces = PublishedPieces(ExplicitPortable2DTestHost.Nes.CompileSource(shortSource, baseDirectory));

        Assert.Equal(new[] { (X: (byte)24, Palette: (byte)1), (X: (byte)32, Palette: (byte)1), (X: (byte)40, Palette: (byte)1), (X: (byte)48, Palette: (byte)2) }, explicitPieces);
        Assert.Equal(new[] { (X: (byte)24, Palette: (byte)1), (X: (byte)32, Palette: (byte)1), (X: (byte)40, Palette: (byte)1), (X: (byte)48, Palette: (byte)1) }, shortPieces);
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

        var frame0 = string.Join(",", DistinctFrame(0).Select(row => $"\"{row}\""));
        var frame1 = string.Join(",", DistinctFrame(1).Select(row => $"\"{row}\""));
        var baseDirectory = WriteSpriteAsset(
            "hero.nes.png",
            "{\"platforms\":{\"nes\":{\"frames\":[[" + frame0 + "],[" + frame1 + "]]}}}");
        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.nes.png", 16, 16);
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
                              SpriteAsset Hero = Sprite.Asset("hero.png", 8, 8);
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

        Assert.Contains("NES sprite asset needs 65 hardware sprites, but the hardware limit is 64.", exception.Message);
    }

    // On NES, OAM keeps hardware sprites in call-site order (docs/Portable2DSdk.md, docs/NesTarget.md): inside a
    // counted loop, a smaller draw written before a larger one stays earlier in OAM so it appears in front (#4563).
    [Fact]
    public void Counted_loop_draws_of_different_sizes_keep_call_site_order_in_nes_oam()
    {
        var directory = WriteSpritePng("small.png", 8, 8, [.. Enumerable.Repeat("11111111", 8)]);
        TestPng.WriteFrames(
            Path.Combine(directory, "big.png"),
            16,
            16,
            [(0, 0, 0, 0), (0xFF, 0xFF, 0xFF, 0xFF)],
            [[.. Enumerable.Repeat(new string('1', 16), 16)]]);

        const string source = """
            import RetroSharp.Portable2D;
            SpriteAsset Small = Sprite.Asset("small.png", 8, 8);
            SpriteAsset Big = Sprite.Asset("big.png", 16, 16);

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

    private static string WriteLateOverlaySpritePng()
    {
        var palette = OverlayPalette();
        var widestBaseRow = new string('1', 48) + "22222222" + "33333333";
        var lateOverlayRow = "12344555" + new string('0', 56);
        return WriteSpritePng(
            "late-overlay.png",
            64,
            8,
            palette,
            Enumerable.Repeat(widestBaseRow, 8).ToArray(),
            Enumerable.Repeat(lateOverlayRow, 8).ToArray());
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
