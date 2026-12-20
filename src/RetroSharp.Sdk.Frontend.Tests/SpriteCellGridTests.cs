namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>Every target cuts its sprite frames into hardware cells with one grid (#1393).</summary>
public sealed class SpriteCellGridTests
{
    private static readonly SpriteCellGrid Tall = new("Game Boy", CellHeight: 16, HardwareSpriteLimit: 40);
    private static readonly SpriteCellGrid Square = new("NES", CellHeight: 8, HardwareSpriteLimit: 64);

    [Fact]
    public void Cells_cover_a_frame_row_by_row_with_cells_of_the_target_height()
    {
        Assert.Equal(
            [new SpriteCell(0, 0), new SpriteCell(8, 0), new SpriteCell(0, 16), new SpriteCell(8, 16)],
            Tall.Cells(12, 20));
        Assert.Equal(
            [new SpriteCell(0, 0), new SpriteCell(8, 0), new SpriteCell(0, 8), new SpriteCell(8, 8), new SpriteCell(0, 16), new SpriteCell(8, 16)],
            Square.Cells(12, 20));
    }

    [Fact]
    public void Padding_fills_frames_with_transparent_pixels_to_whole_cells()
    {
        List<List<string>> frames = [["1", "2"]];

        Assert.Equal(["10000000", "20000000", .. Enumerable.Repeat(new string('0', 8), 14)], Tall.PadFrames(frames, "/art/hero.png")[0]);
        Assert.Equal(["10000000", "20000000", .. Enumerable.Repeat(new string('0', 8), 6)], Square.PadFrames(frames, "/art/hero.png")[0]);
    }

    [Fact]
    public void Padding_rejects_a_frame_that_needs_more_cells_than_the_target_has_sprites()
    {
        // Six cells across, seven 16-pixel rows down once padded: 42 sprites.
        List<List<string>> frames = [[new string('1', 48), .. Enumerable.Repeat(new string('0', 48), 99)]];

        var error = DiagnosticAssert.ThrowsInFile(() => Tall.PadFrames(frames, "/art/hero.png"), DiagnosticCodes.ResourceLimitExceeded, "/art/hero.png");

        Assert.Equal("Game Boy sprite asset needs 42 hardware sprites, but the hardware limit is 40.", error.Diagnostics[0].Message);
    }

    [Fact]
    public void Occupied_cells_skip_empty_ones_and_take_offsets_from_the_logical_origin()
    {
        string[] frame = ["00000000" + "00000000", "00000000" + "00000001", .. Enumerable.Repeat(new string('0', 16), 6), "10000000" + "00000000"];
        var cells = Square.OccupiedCells(16, 9, originX: 4, originY: 1, (x, y) => frame[y][x] != '0');

        Assert.Equal([new SpriteFrameCell(8, 0, 4, -1), new SpriteFrameCell(0, 8, -4, 7)], cells);
        Assert.Equal([new SpriteFrameCell(0, 0, -4, -1), new SpriteFrameCell(8, 0, 4, -1)], Tall.OccupiedCells(16, 9, originX: 4, originY: 1, (x, y) => frame[y][x] != '0'));
    }

    [Fact]
    public void A_frame_with_more_pieces_than_the_target_has_sprites_is_rejected()
    {
        Square.RequireFrameFits("/art/hero.png", 1, 64);

        var error = DiagnosticAssert.ThrowsInFile(() => Square.RequireFrameFits("/art/hero.png", 1, 65), DiagnosticCodes.ResourceLimitExceeded, "/art/hero.png");

        Assert.Equal("NES sprite asset 'hero.png' frame 1 needs 65 hardware sprites, but the hardware limit is 64.", error.Diagnostics[0].Message);
    }

    [Theory]
    [InlineData(30, 8, 8, 8, "width must be a multiple of the frame width")]
    [InlineData(32, 16, 8, 8, "height must match the frame height")]
    public void A_sheet_that_does_not_split_into_frames_is_rejected(int imageWidth, int imageHeight, int frameWidth, int frameHeight, string message)
    {
        var error = DiagnosticAssert.ThrowsInFile(
            () => SpriteSheetFrames.Count("/art/sheet.png", imageWidth, imageHeight, frameWidth, frameHeight),
            DiagnosticCodes.ResourceContentInvalid,
            "/art/sheet.png");

        Assert.Equal($"PNG sprite sheet 'sheet.png' {message}.", error.Diagnostics[0].Message);
        Assert.Equal(4, SpriteSheetFrames.Count("/art/sheet.png", 32, 8, 8, 8));
    }
}
