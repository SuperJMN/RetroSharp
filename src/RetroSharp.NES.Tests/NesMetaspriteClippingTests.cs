using RetroSharp.TestSupport;
using Xunit;

namespace RetroSharp.NES.Tests;

public sealed class NesMetaspriteClippingTests
{
    [Fact]
    public void Metasprite_safely_clips_pieces_on_both_left_and_right_edges_without_overflow()
    {
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "wide.png",
            32,
            8,
            new[]
            {
                (R: (byte)0, G: (byte)0, B: (byte)0, A: (byte)0),
                (R: (byte)255, G: (byte)255, B: (byte)255, A: (byte)255),
                (R: (byte)128, G: (byte)128, B: (byte)128, A: (byte)255),
                (R: (byte)64, G: (byte)64, B: (byte)64, A: (byte)255)
            },
            Enumerable.Repeat("11111111222222223333333311111111", 8).ToArray());

        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Wide = Sprite.Asset("wide.png", 32, 8, 1, 32, 8, 0, 0);
                              void Main() {
                                  Video.Init();
                                  i16 leftX = -10;
                                  i16 rightX = 250;
                                  i16 farY = 256;
                                  i16 castX = 356;
                                  i16 castY = 376;
                                  i16 negativeCastX = 200;
                                  u8 byteNegativeCastX = 200;
                                  i16 rightEdgeCastX = 506;
                                  while (true) {
                                      Video.WaitVBlank();
                                      portable2d_sprite_draw_world(Wide, leftX, 32, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, rightX, 64, 0, false, 0, Effect.None);
                                      Sprite.DrawTransformed(Wide, leftX, 96, 0, false, false);
                                      portable2d_sprite_draw_world(Wide, 32, farY, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (u8)castX, (u8)castY, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (i8)castX, 144, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (i8)negativeCastX, 160, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (i8)byteNegativeCastX, 176, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (u8)rightEdgeCastX, 192, 0, false, 0, Effect.None);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(6);

        var transfer = cpu.OamDmaTransfers.Last();

        var visiblePiecesTop = Enumerable.Range(0, 64)
            .Where(slot => transfer.SourceSnapshot[slot * 4] == 31)
            .Select(slot => transfer.SourceSnapshot[slot * 4 + 3])
            .Order()
            .ToArray();

        Assert.Equal(new byte[] { 6, 14 }, visiblePiecesTop);

        var visiblePiecesBottom = Enumerable.Range(0, 64)
            .Where(slot => transfer.SourceSnapshot[slot * 4] == 63)
            .Select(slot => transfer.SourceSnapshot[slot * 4 + 3])
            .Order()
            .ToArray();

        Assert.Equal(new byte[] { 250 }, visiblePiecesBottom);

        var inlinePieces = Enumerable.Range(0, 64)
            .Where(slot => transfer.SourceSnapshot[slot * 4] == 95)
            .Select(slot => transfer.SourceSnapshot[slot * 4 + 3])
            .Order()
            .ToArray();
        // A 16-bit screen x is signed, so the pieces left of the screen are hidden rather than
        // wrapped to its right edge (#1185).
        Assert.Equal(new byte[] { 6, 14 }, inlinePieces);
        Assert.All(Enumerable.Range(12, 4), slot => Assert.Equal((byte)255, transfer.SourceSnapshot[slot * 4]));

        var castPieces = Enumerable.Range(0, 64)
            .Where(slot => transfer.SourceSnapshot[slot * 4] == 119)
            .Select(slot => transfer.SourceSnapshot[slot * 4 + 3])
            .Order()
            .ToArray();
        Assert.Equal(new byte[] { 100, 108, 116, 124 }, castPieces);

        var signedCastPieces = Enumerable.Range(0, 64)
            .Where(slot => transfer.SourceSnapshot[slot * 4] == 143)
            .Select(slot => transfer.SourceSnapshot[slot * 4 + 3])
            .Order()
            .ToArray();
        Assert.Equal(new byte[] { 100, 108, 116, 124 }, signedCastPieces);
        Assert.All(Enumerable.Range(24, 4), slot => Assert.Equal((byte)255, transfer.SourceSnapshot[slot * 4]));
        Assert.All(Enumerable.Range(28, 4), slot => Assert.Equal((byte)255, transfer.SourceSnapshot[slot * 4]));
        Assert.Equal((byte)191, transfer.SourceSnapshot[32 * 4]);
        Assert.Equal((byte)250, transfer.SourceSnapshot[32 * 4 + 3]);
        Assert.All(Enumerable.Range(33, 3), slot => Assert.Equal((byte)255, transfer.SourceSnapshot[slot * 4]));

        Assert.Equal(0, NesVideoSafeObserver.Observe(rom, []).UnsafeOamWrites);
    }

    // #1540: an i8 variable, field, or element with a runtime index is a signed coordinate without a cast,
    // as an i16 one is, and so is a negative constant: a face a few pixels past the top or the left edge
    // shows the pieces on the screen and hides the others, instead of reading -7 as 249 and hiding all of
    // it, or -4 as 252 and showing its left column at the right edge. A u8 stays 0..255, so 200 is x 200,
    // and the constants at the ends of the i16 range hide the whole face. The NES shows no piece above
    // line 1, so a face at y -7 shows its lower row from line 1.
    [Fact]
    public void An_i8_variable_or_a_negative_constant_is_a_signed_coordinate()
    {
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "face.png",
            16,
            16,
            Enumerable.Repeat("1111111122222222", 16).ToArray());
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Face = Sprite.Asset("face.png", 16, 16);
                              struct P { i8 x; i8 y; }
                              void Main() {
                                  Video.Init();
                                  i8 x = -4;
                                  i8 y = -7;
                                  P p;
                                  p.x = -6;
                                  p.y = -2;
                                  u8 u = 200;
                                  i8 ys[2];
                                  ys[1] = -4;
                                  u8 i = 1;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Face, 40, y, 0);
                                      Sprite.Draw(Face, x, 80, 0);
                                      Sprite.DrawTransformed(Face, 120, p.y, 0, false, false);
                                      Sprite.DrawTransformed(Face, p.x, 120, 0, false, false);
                                      Sprite.Draw(Face, u, 150, 0);
                                      Sprite.Draw(Face, 160, -7, 0);
                                      Sprite.Draw(Face, -4, 100, 0);
                                      Sprite.Draw(Face, -32768, 60, 0);
                                      Sprite.Draw(Face, 60, 32767, 0);
                                      Sprite.Draw(Face, ys[i], 140, 0);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(6);
        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;

        // Each piece shown, as its x and first line (OAM Y + 1).
        var shown = Enumerable.Range(0, 64)
            .Where(slot => oam[slot * 4] < 0xEF)
            .Select(slot => (X: (int)oam[slot * 4 + 3], Y: oam[slot * 4] + 1))
            .Order()
            .ToArray();
        (int X, int Y)[] expected =
        [
            (40, 1), (48, 1), // y -7
            (4, 80), (4, 88), // x -4
            (120, 6), (128, 6), // field y -2
            (2, 120), (2, 128), // field x -6
            (200, 150), (208, 150), (200, 158), (208, 158), // u8 x 200
            (160, 1), (168, 1), // constant y -7
            (4, 100), (4, 108), // constant x -4
            (4, 140), (4, 148), // element x -4 at a runtime index
        ];
        Assert.Equal(expected.Order(), shown);
        Assert.Equal(0, NesVideoSafeObserver.Observe(rom, []).UnsafeOamWrites);
    }

    // #3394: under a HUD, a byte Y coordinate whose piece offset is +1 makes the NES OAM Y offset 0
    // (offset - 1 == 0), so no carry/borrow occurs and only the HUD bound compares OAM Y against
    // Viewport.Height - 1. Both the shown piece at Viewport.Height - 1 and the hidden piece at
    // Viewport.Height must be judged accurately regardless of the carry flag left by loading Y.
    [Fact]
    public void Byte_y_with_zero_oam_offset_hides_pieces_at_or_below_the_hud_boundary()
    {
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "offset.png",
            8,
            16,
            Enumerable.Repeat("00000000", 8).Concat(Enumerable.Repeat("11111111", 8)).ToArray());
        TestPng.Write(Path.Combine(baseDirectory, "font.png"), 8, 8, (_, _) => (255, 255, 255, 255));
        const string source = """
                              import RetroSharp.Portable2D;
                              FontAsset Ui = Font.Asset("font.png", "A");
                              // Lower 8x8 piece sits at pixel y=8 with logicalOriginY=7 -> YOffset = +1 -> OAM totalOffset = 0.
                              SpriteAsset Offset = Sprite.Asset("offset.png", 8, 16, 1, 8, 8, 0, 7);
                              void Main() {
                                  Video.Init();
                                  Hud.Print(Ui, 0, 0, "A");
                                  u8 shownY = Viewport.Height - 2;
                                  u8 hiddenY = Viewport.Height - 1;
                                  while (true) {
                                      Video.WaitVBlank();
                                      // Clears carry (222 < 250) right before the draw so a zero-offset path that
                                      // mistakenly branches on carry hides shownY.
                                      if (shownY < 250) { Sprite.Draw(Offset, 40, shownY, 0); }
                                      Sprite.Draw(Offset, 56, hiddenY, 0);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(6);
        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;

        // 1-row HUD + 1 cropped bottom row -> Viewport.Height = 224.
        var shown = Enumerable.Range(0, 64)
            .Where(slot => oam[slot * 4] < 0xEF)
            .Select(slot => (X: (int)oam[slot * 4 + 3], Y: oam[slot * 4] + 1))
            .ToArray();
        Assert.Equal([(40, 223)], shown.AsEnumerable());
        Assert.Equal(0, NesVideoSafeObserver.Observe(rom, []).UnsafeOamWrites);
    }

    // #2364: the NES PPU renders OAM entry Y on scanlines Y + 1 .. Y + 8 and cannot draw sprites on scanline 0.
    // A draw with a piece landing on physical scanline 0 (such as y = 0 for a 16x16 or 8x16 sprite, or y = -8 for
    // its lower row) shifts down by one line so all visible pieces appear contiguously (OAM Y = 0 and 8, never
    // hiding the top piece as 255 and never overlapping scanline 8 as 0 and 7), across constant, byte, word,
    // shared-subroutine, and banded draws, while leaving other Y coordinates unchanged.
    [Fact]
    public void A_sprite_drawn_at_y_zero_shows_all_rows_without_overlap_across_coordinate_forms()
    {
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "hero.png",
            16,
            16,
            Enumerable.Repeat("1111111122222222", 16).ToArray());
        TestPng.Write(Path.Combine(baseDirectory, "pillar.png"), 8, 16, (_, _) => (255, 255, 255, 255));

        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
                              SpriteAsset Pillar = Sprite.Asset("pillar.png", 8, 16);
                              void Main() {
                                  Video.Init();
                                  u8 byteZero = 0;
                                  u8 byteTwo = 2;
                                  u8 bx1 = 40;
                                  u8 bx2 = 56;
                                  i16 wordZero = 0;
                                  i16 wordNegEight = -8;
                                  i16 wordTwo = 2;
                                  i16 wx1 = 80;
                                  i16 wx2 = 96;
                                  i16 wx3 = 112;
                                  u8 bandYs[2];
                                  bandYs[0] = 0;
                                  bandYs[1] = 16;
                                  while (true) {
                                      Video.WaitVBlank();
                                      // 16x16 inline constant draw at y = 0 (issue #2364 exact shape).
                                      Sprite.Draw(Hero, 0, 0, 0);
                                      // Inline u8 variable and i16 variable draws at y = 0 and y = -8.
                                      Sprite.DrawTransformed(Pillar, 24, byteZero, 0, false, false);
                                      Sprite.DrawTransformed(Pillar, 32, wordZero, 0, false, false);
                                      Sprite.DrawTransformed(Pillar, 72, wordNegEight, 0, false, false);
                                      // Shared u8 subroutine draws at y = 0 (bumped) and y = 2 (unchanged).
                                      Sprite.Draw(Pillar, bx1, byteZero, 0);
                                      Sprite.Draw(Pillar, bx2, byteTwo, 0);
                                      // Shared i16 subroutine draws at y = 0, y = -8, and y = 2.
                                      Sprite.DrawWorld(Pillar, wx1, wordZero, 0);
                                      Sprite.DrawWorld(Pillar, wx2, wordNegEight, 0);
                                      Sprite.DrawWorld(Pillar, wx3, wordTwo, 0);
                                      // Banded loop draw at y = 0 and y = 16.
                                      for (u8 i in 0..2) {
                                          Sprite.Draw(Pillar, 128 + (i * 16), bandYs[i], 0);
                                      }
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(6);
        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;

        // Every visible OAM entry as (X, raw OAM Y).
        var shown = Enumerable.Range(0, 64)
            .Where(slot => oam[slot * 4] < 0xEF)
            .Select(slot => (X: (int)oam[slot * 4 + 3], OamY: (int)oam[slot * 4]))
            .Order()
            .ToArray();

        (int X, int OamY)[] expected =
        [
            (0, 0), (0, 8), (8, 0), (8, 8), // 16x16 constant at y = 0
            (24, 0), (24, 8),               // inline u8 at y = 0
            (32, 0), (32, 8),               // inline i16 at y = 0
            (40, 0), (40, 8),               // shared u8 at y = 0
            (56, 1), (56, 9),               // shared u8 at y = 2 (not shifted)
            (72, 0),                        // inline i16 at y = -8 (bottom row only)
            (80, 0), (80, 8),               // shared i16 at y = 0
            (96, 0),                        // shared i16 at y = -8 (bottom row only)
            (112, 1), (112, 9),             // shared i16 at y = 2 (not shifted)
            (128, 0), (128, 8),             // banded loop i = 0 at y = 0
            (144, 15), (144, 23),           // banded loop i = 1 at y = 16 (not shifted)
        ];
        Assert.Equal(expected.Order(), shown);
        Assert.Equal(0, NesVideoSafeObserver.Observe(rom, []).UnsafeOamWrites);
    }

    // #2364: frame-local composition, runtime FlipY with asymmetric vertical offsets, signed origin offsets
    // (including triggerY = -1 carrying from 0xFFFF to 0x0000 and negative YOffset triggering on u8 > 0), and
    // BottomOverscanInset all shift a draw off physical scanline 0 without altering other orientations or positions.
    [Fact]
    public void Frame_local_flipped_and_offset_origin_sprites_shift_off_scanline_zero_correctly()
    {
        // Asymmetric 8x24 sprite with two frames:
        // Frame 0: occupied rows at y=0 and y=8 (empty y=16) -> normal offsets {0, 8}, FlipY offsets {16, 8}.
        // Frame 1: occupied row at y=8 only (empty y=0, 16) -> normal offset {8}, FlipY offset {8}.
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "asym.png",
            8,
            24,
            Enumerable.Repeat("11111111", 16).Concat(Enumerable.Repeat("00000000", 8)).ToArray(),
            Enumerable.Repeat("00000000", 8).Concat(Enumerable.Repeat("11111111", 8)).Concat(Enumerable.Repeat("00000000", 8)).ToArray());
        // Explicit-origin sprite with lower piece at y=8, logicalOriginY=7 -> YOffset = +1 -> triggerY = -1 (0xFFFF).
        TestPng.Write(Path.Combine(baseDirectory, "plus_one.png"), 8, 16, (_, y) => y >= 8 ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0));
        // Explicit-origin 8x16 sprite with logicalOriginY=8 -> YOffsets = {-8, 0} -> u8 triggers at y = 8 and y = 0.
        TestPng.Write(Path.Combine(baseDirectory, "centered.png"), 8, 16, (_, _) => (255, 255, 255, 255));

        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Asym = Sprite.Asset("asym.png", 8, 24, 2, 8, 24, 0, 0);
                              SpriteAsset PlusOne = Sprite.Asset("plus_one.png", 8, 16, 1, 8, 8, 0, 7);
                              SpriteAsset Centered = Sprite.Asset("centered.png", 8, 16, 1, 8, 8, 0, 8);
                              void Main() {
                                  Video.Init();
                                  u8 frame0 = 0;
                                  u8 frame1 = 1;
                                  bool noFlip = false;
                                  bool doFlip = true;
                                  i16 zeroY = 0;
                                  i16 negOneY = -1;
                                  i16 negTwoY = -2;
                                  i16 negEightY = -8;
                                  i16 negSixteenY = -16;
                                  u8 eightY = 8;
                                  u8 zeroByteY = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      // Constant y = 0 with runtime FlipY on asymmetric frame-local sprite:
                                      // unflipped ({0, 8}) bumps to y=1 -> OAM Y 0, 8; flipped ({16, 8}) does not -> OAM Y 15, 7.
                                      Sprite.DrawTransformed(Asym, 8, 0, frame0, false, noFlip);
                                      Sprite.DrawTransformed(Asym, 16, 0, frame0, false, doFlip);
                                      // Variable y = 0 with runtime FlipY on asymmetric frame-local sprite.
                                      Sprite.DrawTransformed(Asym, 24, zeroY, frame0, false, noFlip);
                                      Sprite.DrawTransformed(Asym, 32, zeroY, frame0, false, doFlip);
                                      // Constant FlipY = true at y = -16: flipped offsets {16, 8} trigger at -16 -> OAM Y 0 (normal {0, 8} would not).
                                      Sprite.DrawTransformed(Asym, 48, negSixteenY, frame0, false, true);
                                      // Frame 1 (offset {8} only): at y = -8 bumps to -7 -> OAM Y 0.
                                      Sprite.DrawTransformed(Asym, 40, negEightY, frame1, false, noFlip);
                                      // YOffset = +1 (triggerY = -1 = 0xFFFF): y = -1 bumps with high-byte carry to 0 -> OAM Y 0;
                                      // y = -2 stays hidden.
                                      Sprite.Draw(PlusOne, 56, negOneY, 0);
                                      Sprite.Draw(PlusOne, 64, negTwoY, 0);
                                      // YOffsets = {-8, 0}: u8 y = 8 bumps to 9 -> OAM Y 0, 8; u8 y = 0 bumps to 1 -> OAM Y 0 (top hidden).
                                      Sprite.Draw(Centered, 80, eightY, 0);
                                      Sprite.Draw(Centered, 96, zeroByteY, 0);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(6);
        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;

        var shown = Enumerable.Range(0, 64)
            .Where(slot => oam[slot * 4] < 0xEF)
            .Select(slot => (X: (int)oam[slot * 4 + 3], OamY: (int)oam[slot * 4]))
            .Order()
            .ToArray();

        (int X, int OamY)[] expected =
        [
            (8, 0), (8, 8),     // Asym frame 0 constant y=0, FlipY=false
            (16, 7), (16, 15),  // Asym frame 0 constant y=0, FlipY=true (not bumped)
            (24, 0), (24, 8),   // Asym frame 0 variable y=0, FlipY=false
            (32, 7), (32, 15),  // Asym frame 0 variable y=0, FlipY=true (not bumped)
            (40, 0),            // Asym frame 1 variable y=-8 -> OAM Y 0
            (48, 0),            // Asym frame 0 constant FlipY=true variable y=-16 -> OAM Y 0
            (56, 0),            // PlusOne variable y=-1 (0xFFFF -> 0x0000 carry) -> OAM Y 0
            (80, 0), (80, 8),   // Centered u8 y=8 -> OAM Y 0, 8
            (96, 0),            // Centered u8 y=0 -> bottom piece OAM Y 0, top hidden
        ];
        Assert.Equal(expected.Order(), shown);
        Assert.Equal(0, NesVideoSafeObserver.Observe(rom, []).UnsafeOamWrites);
    }

    // #2364: under a 30-row camera scene whose BottomOverscanInset is 8, physical screen line 0 corresponds to
    // logical y = 8 for a sprite's top row and y = 0 for its second 8x8 row. Both shift by +1 so neither piece
    // vanishes while sprites elsewhere keep the 8-pixel overscan inset.
    [Fact]
    public void Bottom_overscan_inset_shifts_pieces_landing_on_physical_scanline_zero()
    {
        var minimalDir = TestRepository.Path("templates/RetroSharp.Templates/content/minimal");
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);
                              SceneAsset Level = Scene.Load("assets/maps/scene.tmx");
                              void Main() {
                                  Video.Init();
                                  Camera.SetPosition(0, 0);
                                  u8 eightY = 8;
                                  u8 zeroY = 0;
                                  u8 thirtyTwoY = 32;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 16, thirtyTwoY, 0);
                                      Sprite.Draw(Hero, 48, eightY, 0);
                                      Sprite.Draw(Hero, 80, zeroY, 0);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, minimalDir);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(6);
        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;

        var shown = Enumerable.Range(0, 64)
            .Where(slot => oam[slot * 4] < 0xEF)
            .Select(slot => (X: (int)oam[slot * 4 + 3], OamY: (int)oam[slot * 4]))
            .Order()
            .ToArray();

        // Setup precondition: y = 32 must appear at OAM Y = 23 (32 - 1 - 8), proving BottomOverscanInset == 8 is active.
        Assert.True(
            shown.Contains((16, 23)) && shown.Contains((16, 31)),
            $"Setup precondition failed: expected y=32 at OAM Y 23/31 (BottomOverscanInset=8), saw {string.Join(" ", shown)}.");

        (int X, int OamY)[] expected =
        [
            (16, 23), (16, 31), (24, 23), (24, 31), // y = 32 (not shifted: 32 - 1 - 8 = 23)
            (48, 0), (48, 8), (56, 0), (56, 8),     // y = 8 -> top at physical 0 -> shifted to OAM Y 0, 8
            (80, 0), (88, 0),                       // y = 0 -> top at -8 hidden, bottom at physical 0 -> OAM Y 0
        ];
        Assert.Equal(expected.Order(), shown);
        Assert.Equal(0, NesVideoSafeObserver.Observe(rom, []).UnsafeOamWrites);
    }
}
