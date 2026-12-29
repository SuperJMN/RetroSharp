namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.Portable2D;
using Xunit;

// Where each frame's cells start (#348). A frame is its rows of colors, '0' transparent, and blank below them.
public sealed class SpriteFrameCutsTests
{
    private static readonly SpriteCellGrid Cells8 = new("Test", CellHeight: 8, HardwareSpriteLimit: 64);
    private static readonly SpriteCellGrid Cells16 = new("Test", CellHeight: 16, HardwareSpriteLimit: 40);

    private static readonly string[] Drawing = ["12000000", "11200000", "01120000", "00112000", "00011200", "00001120", "00000112", "00000011"];

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void A_drawing_that_moves_down_is_cut_from_the_row_it_moved_to(int cellHeight)
    {
        var grid = cellHeight == 8 ? Cells8 : Cells16;

        Assert.Equal([0, 1, 3], StartRows(grid, 8, 24, [Drawing, Lower(Drawing, 1), Lower(Drawing, 3)]));
    }

    [Fact]
    public void Frames_that_share_no_more_tiles_from_another_row_keep_their_cells()
    {
        string[] other = ["10000001", "02000020", "00100100", "00011000", "00011000", "00100100", "02000020", "10000001"];

        Assert.Equal([0, 0], StartRows(Cells16, 8, 32, [Drawing, Lower(other, 1)]));
    }

    // Two heads over one body, whose first line differs too: from row 1 both frames share the whole body, and one of them
    // alone would share none of it.
    [Fact]
    public void Frames_that_only_match_together_move_together()
    {
        string[] body = [.. Drawing, "12121212", "21212121", "11221122", "22112211", "12211221", "21122112", "33333333"];
        string[] first = ["", "00300000", "03330000", "03330000", "03330000", "03330000", "03330000", "33333000", "33330000", .. body];
        string[] second = ["", "00000300", "00003330", "00003330", "00003330", "00003330", "00003330", "00033333", "00003333", .. body];

        Assert.Equal([1, 1], StartRows(Cells8, 8, 24, [first, second]));
    }

    // The first two frames share the body below their hats, which cells that start at each hat would not cut alike: only
    // the third one, the first a row lower, moves.
    [Fact]
    public void Frames_that_share_a_part_from_the_top_keep_it_when_another_moves()
    {
        string[] first = ["", "", "", "00300000", "00330000", "03330000", "33333000", "33333300", .. Drawing];
        string[] second = ["", "", "", "", "", "00000300", "00003330", "00033333", .. Drawing];

        Assert.Equal([0, 0, 1], StartRows(Cells8, 8, 24, [first, second, Lower(first, 1)]));
    }

    // From row 1 the second frame would match the first one's tiles, with one more hardware sprite.
    [Fact]
    public void No_frame_takes_more_hardware_sprites()
    {
        string[] rows = [.. Rows(17, (0, "10000000"), (15, "02000000"), (16, "00300000"))];

        Assert.Equal([0, 0], StartRows(Cells8, 8, 24, [rows, Lower(rows, 1)]));
    }

    // From row 1 the second frame would match the first one's tiles, with both its sprites on one line.
    [Fact]
    public void No_frame_takes_more_hardware_sprites_on_a_line()
    {
        string[] rows = [.. Rows(8, (0, "1000000000000000"), (7, "0000000002000000"))];

        Assert.Equal([0, 0], StartRows(Cells8, 16, 16, [rows, Lower(rows, 1)]));
    }

    // From row 4 the drawing, whose lower half mirrors its upper one, would take one sprite instead of two, of the one tile
    // both cuts store.
    [Fact]
    public void A_frame_keeps_its_cells_where_another_row_only_saves_hardware_sprites()
    {
        string[] half = [.. Drawing.Take(4)];

        Assert.Equal([0], StartRows(Cells8, 8, 16, [Lower([.. half, .. half.Reverse()], 4)], sharesFlippedTiles: true));
    }

    // Six rows, so that either frame takes one tile from any row: only where the target flips tiles does one of them move.
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void A_drawing_that_turns_as_it_moves_shares_its_tiles_where_the_target_flips_them(bool sharesFlippedTiles, int moved)
    {
        string[] once = Lower([.. Drawing.Take(6)], 2);
        string[] turned = Lower([.. Drawing.Take(6).Reverse()], 2);

        Assert.Equal(moved, StartRows(Cells8, 8, 8, [once, turned], sharesFlippedTiles).Count(row => row != 0));
    }

    [Theory]
    [InlineData(8, 112, new[] { 0, 1 })]
    [InlineData(8, 120, new[] { 0, 0 })] // Its flipped pieces' offsets would not fit a signed byte.
    [InlineData(112, 16, new[] { 0, 1 })]
    [InlineData(120, 16, new[] { 0, 0 })] // Nor would its last column's, which a piece above the origin makes signed.
    public void A_frame_larger_than_a_signed_offset_reaches_keeps_its_cells(int width, int height, int[] expected)
    {
        Assert.Equal(expected, StartRows(Cells8, width, height, [Drawing, Lower(Drawing, 1)]));
    }

    [Fact]
    public void Every_layer_of_a_frame_starts_at_the_same_row()
    {
        SpriteFramePixels Layered(int top) => new([Reader(Lower(["1000", "0100"], top)), Reader(Lower(["0002", "0000", "2000"], top))]);

        Assert.Equal([0, 6], SpriteFrameCuts.StartRows(Cells8, 8, 16, [Layered(0), Layered(6)]));
    }

    // From row 1 the second frame's first layer would match the first frame's, and its second layer would take one more
    // hardware sprite.
    [Fact]
    public void No_layer_moves_where_the_frame_would_take_more_hardware_sprites()
    {
        string[] first = [.. Drawing.Take(7)];
        SpriteFramePixels still = new([Reader(first), Reader([])]);
        SpriteFramePixels moved = new([Reader(Lower(first, 1)), Reader(Lower(["10000000", "20000000"], 8))]);

        Assert.Equal([0, 0], SpriteFrameCuts.StartRows(Cells8, 8, 24, [still, moved]));
    }

    private static IReadOnlyList<int> StartRows(SpriteCellGrid grid, int width, int height, string[][] frames, bool sharesFlippedTiles = false) =>
        SpriteFrameCuts.StartRows(grid, width, height, [.. frames.Select(rows => new SpriteFramePixels([Reader(rows)]))], sharesFlippedTiles);

    private static Func<int, int, int> Reader(string[] rows) => (x, y) => y < rows.Length && x < rows[y].Length ? rows[y][x] - '0' : 0;

    private static string[] Lower(string[] rows, int by) => [.. Enumerable.Repeat(string.Empty, by), .. rows];

    private static IEnumerable<string> Rows(int count, params (int Row, string Pixels)[] drawn) =>
        Enumerable.Range(0, count).Select(row => drawn.FirstOrDefault(line => line.Row == row).Pixels ?? string.Empty);
}
