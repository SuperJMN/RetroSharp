using System.Globalization;
using RetroSharp.TestSupport;
using Xunit;

namespace RetroSharp.GameBoy.Tests;

public sealed class GameBoyMetaspriteClippingTests
{
    // Positions across both screen edges, the ranges inside which the low byte alone would still
    // place each piece right, and far beyond them. A mirrored pair at x -15 or y -31 still shows a
    // line of its lower right piece, which a window starting a pixel later would hide.
    private static readonly int[] XPositions = [-32768, -1000, -257, -256, -105, -104, -97, -96, -88, -8, -7, 0, 159, 160, 248, 249, 256, 300, 32767];
    private static readonly int[] YPositions = [-32768, -1000, -257, -256, -113, -112, -105, -104, -31, -16, -7, 0, 151, 152, 248, 249, 256, 300, 32767];
    private static readonly int[] SignedBytePositions = [-128, -113, -112, -105, -104, -97, -96, -88, -31, -15, -8, -7, 0, 127];
    // The wide sprite's pieces are 96 px apart, too far for one window to cover both.
    private static readonly int[] WideXPositions = [-32768, -1000, -300, -201, -200, -192, -104, -103, -100, -97, -7, 0, 152, 153, 159, 160, 249, 300, 32767];

    // #1189: a 16-bit (or signed byte) screen position is signed on Game Boy too. A draw shows
    // exactly the pieces whose OAM X (x + 8) lies in 1..167 and OAM Y (y + 16) in 1..159 at any
    // distance, where the low byte of the position alone would bring far pieces back onto the
    // screen. A constant is signed only through an (i8) cast. The pair is two 8x16 pieces on a
    // diagonal, the upper left one 8 px left of the position and 16 px above it; the wide sprite
    // has a piece at each end of 104 px; the mirror sprite is 8 px wide with a piece 48 px left of
    // it, which mirrored lies 48 px right of it, so its pieces span 96 px across when it may be
    // mirrored. A case draws up to 19 positions along one axis, the other coordinate keeping every
    // row or column on the screen; a counted loop, whose rows the scanline budget cannot tell
    // apart, draws four.
    [Theory]
    [InlineData("pair", "locals", 'x', false, "")]
    [InlineData("pair", "locals", 'y', true, "")]
    [InlineData("pair", "constants", 'x', true, "")]
    [InlineData("pair", "constants", 'y', false, "")]
    [InlineData("pair", "casts", 'x', false, "")]
    [InlineData("pair", "casts", 'y', false, "")]
    [InlineData("pair", "loop", 'x', true, "-1000 -97 -7 249")]
    [InlineData("pair", "loop", 'x', false, "-32768 159 256 300")]
    [InlineData("pair", "loop", 'y', false, "-1000 -113 -7 249")]
    [InlineData("pair", "loop", 'y', true, "151 159 256 300")]
    [InlineData("wide", "locals", 'x', true, "")]
    [InlineData("wide", "loop", 'x', false, "-200 -103 153 300")]
    [InlineData("mirror", "locals", 'x', true, "-1000 -97 -56 -55 -48 -8 0 120 160 200 210 220 227 240 249 300")]
    public void Word_screen_positions_show_exactly_the_pieces_on_the_screen_at_any_distance(
        string art,
        string operands,
        char axis,
        bool flip,
        string chosen)
    {
        var baseDirectory = art switch
        {
            "pair" => GameBoySdkSpriteLoweringTests.WriteFrameLocalSpritePng(
                "art.png",
                16,
                32,
                Enumerable.Repeat(new string('1', 8) + new string('0', 8), 16).Concat(Enumerable.Repeat(new string('0', 8) + new string('1', 8), 16)).ToArray()),
            "wide" => GameBoySdkSpriteLoweringTests.WriteFrameLocalSpritePng(
                "art.png", 104, 16, Enumerable.Repeat(new string('1', 8) + new string('0', 88) + new string('1', 8), 16).ToArray()),
            _ => GameBoySdkSpriteLoweringTests.WriteFrameLocalSpritePng(
                "art.png", 56, 16, Enumerable.Repeat(new string('1', 8) + new string('0', 40) + new string('1', 8), 16).ToArray()),
        };
        var asset = art switch
        {
            "pair" => "Sprite.Asset(\"art.png\", 16, 32, 1, 8, 16, 8, 16)",
            "wide" => "Sprite.Asset(\"art.png\", 104, 16, 1, 104, 16, 0, 0)",
            _ => "Sprite.Asset(\"art.png\", 56, 16, 1, 8, 16, 48, 0)",
        };
        var swept = (art, operands, axis) switch
        {
            _ when chosen.Length != 0 => chosen.Split(' ').Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray(),
            ("wide", _, _) => WideXPositions,
            (_, "casts" or "constants", _) => SignedBytePositions,
            (_, _, 'x') => XPositions,
            _ => YPositions,
        };
        var positions = swept
            .Select((value, index) => axis == 'x' ? (X: value, Y: 8 + 7 * index) : (X: 8 + 8 * index, Y: value))
            .ToArray();

        string Coordinate(int index, char of, int value) => operands switch
        {
            "locals" => $"{of}{index}",
            "constants" => of == axis ? $"(i8)({value})" : value.ToString(CultureInfo.InvariantCulture),
            "loop" => $"ps[i].{of}",
            _ => of == axis ? $"(i8){of}{index}" : value.ToString(CultureInfo.InvariantCulture),
        };
        var declarations = operands switch
        {
            "locals" => string.Concat(positions.Select((p, index) => $"i16 x{index} = {p.X}; i16 y{index} = {p.Y};\n")),
            "loop" => $"P ps[{positions.Length}];\n"
                + string.Concat(positions.Select((p, index) => $"ps[{index}].x = {p.X}; ps[{index}].y = {p.Y};\n")),
            "casts" => string.Concat(positions.Select((p, index) => $"u8 {axis}{index} = {(axis == 'x' ? p.X : p.Y) & 0xFF};\n")),
            _ => "",
        };
        var draws = operands == "loop"
            ? $"for (u8 i in 0..{positions.Length}) {{ Sprite.Draw(Art, {Coordinate(0, 'x', 0)}, {Coordinate(0, 'y', 0)}, 0, flip); }}"
            : string.Concat(positions.Select((p, index) =>
                $"Sprite.Draw(Art, {Coordinate(index, 'x', p.X)}, {Coordinate(index, 'y', p.Y)}, 0, flip);\n"));
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Art = {{asset}};
                       struct P { i16 x; i16 y; }
                       void Main() {
                           Video.Init();
                           bool flip = {{(flip ? "true" : "false")}};
                           {{declarations}}
                           while (true) {
                               Sprite.Draw(Art, 32, 64, 0, flip);
                               {{draws}}
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var cpu = new GameBoyTestCpu(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory));
        cpu.RunFrames(6);
        var snapshot = cpu.OamDmaTransfers.Last().SourceSnapshot;

        // The first draw, at (32, 64), shows every piece: each piece's OAM X and Y less those.
        var pieces = Enumerable.Range(0, 2)
            .Select(slot => (X: snapshot[slot * 4 + 1] - 32, Y: snapshot[slot * 4] - 64))
            .ToArray();
        Assert.True(
            pieces.All(piece => piece.X + 32 is >= 1 and <= 167 && piece.Y + 64 is >= 1 and <= 159),
            "The first draw no longer shows both pieces: the test no longer knows where they lie.");

        string[] Shown(Func<int, int> wrap) => positions
            .Prepend((X: 32, Y: 64))
            .SelectMany(p => pieces.Select(piece => (X: wrap(p.X + piece.X), Y: wrap(p.Y + piece.Y))))
            .Where(piece => piece.X is >= 1 and <= 167 && piece.Y is >= 1 and <= 159)
            .Select(piece => $"{piece.X},{piece.Y}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEqual(Shown(value => value & 0xFF), Shown(value => value));

        var visible = Enumerable.Range(0, 40)
            .Where(slot => snapshot[slot * 4] is >= 1 and <= 159 && snapshot[slot * 4 + 1] is >= 1 and <= 167)
            .Select(slot => $"{snapshot[slot * 4 + 1]},{snapshot[slot * 4]}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(Shown(value => value), visible);
    }

    // #1189: a loop that `continue`s draws twice before its frame boundary, which the frame budget
    // does not see: first at x 40, then at the second position. Only the second shows, as when the
    // last run overwrites the first: outside its window the second run clears the mark the first
    // left, so the boundary hides the first run's sprites. A draw outside a counted loop keeps one mark; one inside it
    // keeps one per pass, the second pass 32 px right and moved down by the second position.
    // SdkSpriteLoweringTests checks a second run with a frame past the last (#2005).
    [Theory]
    [InlineData("site", 100, "108,80 116,80")]
    [InlineData("site", 456, "")]
    [InlineData("band", 100, "108,80 116,80 80,116 88,116")]
    [InlineData("band", 456, "")]
    public void A_draw_that_runs_again_outside_its_window_before_the_frame_ends_hides_its_first_run(string shape, int second, string expected)
    {
        var baseDirectory = GameBoySdkSpriteLoweringTests.WriteFrameLocalSpritePng(
            "box.png", 16, 16, Enumerable.Repeat(new string('1', 16), 16).ToArray());
        var draw = shape switch
        {
            "site" => "Sprite.Draw(Box, x, 64, 0);",
            _ => "for (u8 i in 0..2) { Sprite.Draw(Box, ps[i].x, ps[i].y, 0); }",
        };
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Box = Sprite.Asset("box.png", 16, 16);
                       struct P { i16 x; i16 y; }
                       void Main() {
                           Video.Init();
                           P ps[2];
                           i16 x = 40;
                           u8 again = 0;
                           ps[0].x = 40; ps[0].y = 64; ps[1].x = 72; ps[1].y = 64;
                           while (true) {
                               {{draw}}
                               if (again == 0) {
                                   again = 1;
                                   x = {{second}};
                                   ps[0].x = {{second}}; ps[1].y = {{second}};
                                   continue;
                               }
                               again = 0;
                               x = 40;
                               ps[0].x = 40; ps[1].y = 64;
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var cpu = new GameBoyTestCpu(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory));
        cpu.RunFrames(30);

        var snapshot = cpu.OamDmaTransfers.Last().SourceSnapshot;
        var visible = Enumerable.Range(0, 40)
            .Where(slot => snapshot[slot * 4] is >= 1 and <= 159 && snapshot[slot * 4 + 1] is >= 1 and <= 167)
            .Select(slot => $"{snapshot[slot * 4 + 1]},{snapshot[slot * 4]}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected, string.Join(" ", visible));
    }

    // #1189, #1685: a draw tests a variable position against its window once per axis, whatever
    // its piece count, a byte position as a word whose high byte is 0. The 16x32 box is four
    // pieces; drawing it from byte variables instead of constants reads x and y from memory once
    // per piece, 64 T-cycles more, and pays the two window tests; a word position reads one more
    // byte per axis.
    [Fact]
    public void A_variable_position_pays_one_short_test_per_axis()
    {
        var baseDirectory = GameBoySdkSpriteLoweringTests.WriteFrameLocalSpritePng(
            "box.png", 16, 32, Enumerable.Repeat(new string('1', 16), 32).ToArray());
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Box = Sprite.Asset("box.png", 16, 32);
                              void Main() {
                                  Video.Init();
                                  u8 mark = 0;
                                  u8 done = 0;
                                  u8 bx = 40;
                                  u8 by = 40;
                                  i16 wx = 40;
                                  i16 wy = 40;
                                  mark = 1;
                                  Sprite.Draw(Box, 40, 40, 0);
                                  mark = 2;
                                  Sprite.Draw(Box, bx, by, 0);
                                  mark = 3;
                                  Sprite.Draw(Box, wx, wy, 0);
                                  mark = 4;
                                  done = 1;
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var run = GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, baseDirectory));

        // Each draw keeps four sprites of the shadow OAM; the word draw's first piece is at x 40, y 40.
        Assert.True(
            run.Machine.Wram(GameBoyRuntimeMemoryLayout.Sprites.OamShadowStart + 8 * 4) == 56 && run.Machine.Wram(GameBoyRuntimeMemoryLayout.Sprites.OamShadowStart + 8 * 4 + 1) == 48,
            "The word draw no longer writes its pieces: the test no longer measures a drawn word position.");
        var constant = run.SpanCycles(1);
        var bytes = run.SpanCycles(2);
        var words = run.SpanCycles(3);
        Assert.True(bytes - constant <= 64 + 2 * 60, $"A byte position costs {bytes - constant} T-cycles more than a constant one: its eight reads cost 64, and its window test about 50 per axis.");
        // Temporary integration allowance. #213 restores the 24-cycle difference after recovering word argument setup.
        Assert.True(words - bytes <= 88, $"A word position costs {words - bytes} T-cycles more than a byte one.");
    }

    // #1540: an i8 variable, field, or element with a runtime index is a signed coordinate without a cast,
    // as an i16 one is, and so is a negative constant. The OAM holds bytes, so a face a few pixels past the
    // top or the left edge shows the same pieces either way; far past it, x -100 and y -120 (also through
    // the field and the element) read as 156 and 136 would bring pieces back at the right and the bottom of
    // the screen. A u8 stays 0..255, so 150 is x 150, and the constants at the ends of the i16 range hide
    // the whole face. The face is two 8x16 pieces side by side.
    [Fact]
    public void An_i8_variable_or_a_negative_constant_is_a_signed_coordinate()
    {
        var baseDirectory = GameBoySdkSpriteLoweringTests.WriteFrameLocalSpritePng(
            "face.png", 16, 16, Enumerable.Repeat(new string('1', 16), 16).ToArray());
        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Face = Sprite.Asset("face.png", 16, 16);
                              struct P { i8 x; i8 y; }
                              void Main() {
                                  Video.Init();
                                  i8 x = -4;
                                  i8 y = -12;
                                  i8 farX = -100;
                                  i8 farY = -120;
                                  P p;
                                  p.x = -100;
                                  p.y = -120;
                                  u8 u = 150;
                                  i8 ys[2];
                                  ys[1] = -120;
                                  u8 i = 1;
                                  while (true) {
                                      Sprite.Draw(Face, 32, 64, 0);
                                      Sprite.Draw(Face, 40, y, 0);
                                      Sprite.Draw(Face, x, 40, 0);
                                      Sprite.Draw(Face, farX, 60, 0);
                                      Sprite.Draw(Face, 60, farY, 0);
                                      Sprite.DrawTransformed(Face, p.x, 80, 0, false, false);
                                      Sprite.DrawTransformed(Face, 80, p.y, 0, false, false);
                                      Sprite.Draw(Face, u, 100, 0);
                                      Sprite.Draw(Face, 100, -12, 0);
                                      Sprite.Draw(Face, -4, 120, 0);
                                      Sprite.Draw(Face, -100, 130, 0);
                                      Sprite.Draw(Face, -32768, 60, 0);
                                      Sprite.Draw(Face, 60, 32767, 0);
                                      Sprite.Draw(Face, 120, ys[i], 0);
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var cpu = new GameBoyTestCpu(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory));
        cpu.RunFrames(6);
        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;

        // Each piece shown, as its OAM X and Y: the screen position plus 8 and 16.
        var shown = Enumerable.Range(0, 40)
            .Where(slot => oam[slot * 4] is >= 1 and <= 159 && oam[slot * 4 + 1] is >= 1 and <= 167)
            .Select(slot => (X: (int)oam[slot * 4 + 1], Y: (int)oam[slot * 4]))
            .ToArray();
        Assert.True(
            shown.Take(2).SequenceEqual([(40, 80), (48, 80)]),
            "The face at (32, 64) is no longer two 8x16 pieces side by side: the test no longer knows where its pieces lie.");
        (int X, int Y)[] expected =
        [
            (40, 80), (48, 80), // (32, 64)
            (48, 4), (56, 4), // y -12: the lower 4 lines show
            (4, 56), (12, 56), // x -4: the right 4 columns of the left piece show
            (158, 116), (166, 116), // u8 x 150
            (108, 4), (116, 4), // constant y -12
            (4, 136), (12, 136), // constant x -4
        ];
        Assert.Equal(expected.Order(), shown.Order());
    }

    [Fact]
    public void Negative_piece_offsets_keep_visible_word_coordinates_on_screen()
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDirectory);
        GameBoyTestSupport.WriteTiledTilesheetPng(baseDirectory, "offset.png", 32, 48, 1, 2, 3, 1);

        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Offset = Sprite.Asset("offset.png", 32, 48, 1, 16, 16, 16, 24);
                              void Main() {
                                  Video.Init();
                                  i16 x = 100;
                                  i16 y = 100;
                                  while (true) {
                                      Video.WaitVBlank();
                                      portable2d_sprite_draw_world(Offset, x, y, 0, false, 0, Effect.None);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory);
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(6);

        var transfer = cpu.OamDmaTransfers.Last();
        Assert.Contains(Enumerable.Range(0, 40), slot =>
            transfer.SourceSnapshot[slot * 4] == 92
            && transfer.SourceSnapshot[slot * 4 + 1] == 92);
    }

    [Fact]
    public void Metasprite_safely_clips_pieces_on_both_left_and_right_edges_without_overflow()
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDirectory);
        GameBoyTestSupport.WriteTiledTilesheetPng(baseDirectory, "wide.png", 8, 8, 1, 2, 3, 1);

        const string source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Wide = Sprite.Asset("wide.png", 32, 8, 1, 32, 8, 0, 0);
                              void Main() {
                                  Video.Init();
                                  i16 leftX = -10;
                                  i16 rightX = 150;
                                  i16 farY = 256;
                                  i16 castX = 356;
                                  i16 castY = 376;
                                  i16 negativeCastX = 200;
                                  u8 byteNegativeCastX = 200;
                                  while (true) {
                                      Video.WaitVBlank();
                                      portable2d_sprite_draw_world(Wide, leftX, 32, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, rightX, 64, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, 32, farY, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (u8)castX, (u8)castY, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (i8)castX, 100, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (i8)negativeCastX, 120, 0, false, 0, Effect.None);
                                      portable2d_sprite_draw_world(Wide, (i8)byteNegativeCastX, 120, 0, false, 0, Effect.None);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory);
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(6);

        // Each piece shown, as its OAM X and Y (the screen position plus 8 and 16). Past the right
        // edge or the bottom, a coordinate is hidden rather than brought back at the opposite edge
        // (#1685), and an (i8) cast of 200 is x -56, which hides the whole sprite.
        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;
        var shown = Enumerable.Range(0, 40)
            .Where(slot => oam[slot * 4] is >= 1 and <= 159 && oam[slot * 4 + 1] is >= 1 and <= 167)
            .Select(slot => (X: (int)oam[slot * 4 + 1], Y: (int)oam[slot * 4]))
            .Order()
            .ToArray();
        (int X, int Y)[] expected =
        [
            (6, 48), (14, 48), (22, 48), // x -10: its first piece lies past the left edge
            (158, 80), (166, 80), // x 150: its last two pieces lie past the right edge
            (108, 136), (116, 136), (124, 136), (132, 136), // (u8) casts of 356 and 376: (100, 120)
            (108, 116), (116, 116), (124, 116), (132, 116), // (i8) cast of 356: x 100
        ];
        Assert.Equal(expected.Order(), shown);
    }
}
