namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkWorldStripTests
{
    // A corridor drawn 208 pixels wide: 26 tile columns, 16-pixel walls and an 8-pixel floor.
    private const int CorridorWidth = 208;

    // Every target lays the left wall, the floor across the middle and the left wall mirrored over
    // the columns it shows; a column under the Master System's blank repeats the wall's outer column.
    [Theory]
    [InlineData("gb", 20, 0, 16)]
    [InlineData("nes", 32, 0, 28)]
    [InlineData("sms", 32, 1, 27)]
    public void Corridor_spans_the_visible_columns_between_its_walls(string target, int columns, int firstColumn, int floors)
    {
        var layout = SdkWorldStrip.Layout(target, "/assets/bg.png", CorridorWidth, border: 16, fill: 8, end: 0, columns, firstColumn, OperationSpan.At);

        Assert.Equal(columns, layout.Count);
        Assert.All(layout.Take(firstColumn), column => Assert.Equal(new SdkWorldStripColumn(0, Mirrored: false, Border: true), column));
        Assert.Equal(
            [new SdkWorldStripColumn(0, false, true), new SdkWorldStripColumn(1, false, true)],
            layout.Skip(firstColumn).Take(2));
        Assert.Equal(
            Enumerable.Repeat(new SdkWorldStripColumn(2, false, false), floors),
            layout.Skip(firstColumn + 2).Take(floors));
        // The mirrored image holds the left wall's column 1 at 24 and its column 0 at 25.
        Assert.Equal(
            [new SdkWorldStripColumn(24, true, true), new SdkWorldStripColumn(25, true, true)],
            layout.Skip(firstColumn + 2 + floors));
    }

    // A three-column floor over 20 columns between one-column walls: six whole copies in the middle,
    // and the two leftover columns split between both sides.
    [Fact]
    public void Floor_that_does_not_divide_the_middle_is_centred()
    {
        var layout = SdkWorldStrip.Layout("gb", "/assets/bg.png", imageWidth: 48, border: 8, fill: 24, end: 0, columns: 22, firstColumn: 0, OperationSpan.At);

        var middle = layout.Skip(1).Take(20).Select(column => column.SourceColumn).ToArray();
        int[] expected = [3, .. Enumerable.Repeat(new[] { 1, 2, 3 }, 6).SelectMany(copy => copy), 1];
        Assert.Equal(expected, middle);
        Assert.All(layout.Skip(1).Take(20), column => Assert.False(column.Border));
    }

    // An explicit end border is the image's own right columns, not mirrored.
    [Fact]
    public void Explicit_end_border_takes_the_image_right_columns()
    {
        var layout = SdkWorldStrip.Layout("gb", "/assets/bg.png", CorridorWidth, border: 16, fill: 8, end: 8, columns: 20, firstColumn: 0, OperationSpan.At);

        Assert.Equal(new SdkWorldStripColumn(25, Mirrored: false, Border: true), layout[^1]);
        Assert.Equal(new SdkWorldStripColumn(2, Mirrored: false, Border: false), layout[^2]);
    }

    [Theory]
    [InlineData(12, 8, 0, CorridorWidth, 20, DiagnosticCodes.SdkArgumentOutOfRange, false, "Scene.Strip border of 'bg.png' must be a multiple of 8 pixels, not 12.")]
    [InlineData(16, 0, 0, CorridorWidth, 20, DiagnosticCodes.SdkArgumentOutOfRange, false, "Scene.Strip fill of 'bg.png' must be a positive multiple of 8 pixels, not 0.")]
    [InlineData(16, 8, -8, CorridorWidth, 20, DiagnosticCodes.SdkArgumentOutOfRange, false, "Scene.Strip end of 'bg.png' must be a multiple of 8 pixels, not -8.")]
    [InlineData(16, 8, 0, 210, 20, DiagnosticCodes.ResourceContentInvalid, true, "Scene.Strip image 'bg.png' must be a multiple of 8 pixels wide, not 210.")]
    [InlineData(16, 8, 200, CorridorWidth, 20, DiagnosticCodes.SdkArgumentOutOfRange, true, "Scene.Strip slices of 'bg.png' take 224 pixels, but the image is 208 pixels wide.")]
    [InlineData(80, 8, 0, CorridorWidth, 20, DiagnosticCodes.SdkOperationTarget, false, "Target 'gb' shows 20 columns, too few for the Scene.Strip borders of 'bg.png' and one fill (21 columns).")]
    public void Strip_reports_what_it_cannot_lay_out(int border, int fill, int end, int imageWidth, int columns, string code, bool hasImageNote, string diagnostic)
    {
        var error = OperationSpan.Located(
            code,
            () => SdkWorldStrip.Layout("gb", "/assets/bg.png", imageWidth, border, fill, end, columns, firstColumn: 0, OperationSpan.At));
        Assert.Equal(diagnostic, error.Message);
        if (hasImageNote)
        {
            var note = Assert.Single(error.Diagnostics[0].Notes);
            Assert.True(note.Location.IsWholeFile);
            Assert.Equal(Path.GetFullPath("/assets/bg.png"), note.Location.Document!.Path);
        }
        else
        {
            Assert.Empty(error.Diagnostics[0].Notes);
        }
    }

    // The composed map cuts the image as one tileset and its mirror as a second, and its walls are solid.
    [Fact]
    public void Composed_map_uses_the_image_and_its_mirror_with_solid_walls()
    {
        var map = SdkWorldStrip.Compose("gb", "/assets/bg.png", CorridorWidth, imageHeight: 80, border: 16, fill: 8, end: 0, columns: 20, firstColumn: 0, OperationSpan.At);

        Assert.Equal((20, 10, 0), (map.Geometry.Width, map.Geometry.Height, map.Geometry.StreamY));
        Assert.Equal(OperationSpan.At, map.MapAt);
        Assert.Equal(OperationSpan.At, map.WorldLayerAt);
        Assert.Equal(2, map.Tilesets.Count);
        Assert.False(map.Tilesets[0].MirrorsImageX);
        Assert.True(map.Tilesets[1].MirrorsImageX);
        Assert.All(map.Tilesets, tileset => Assert.Equal("/assets/bg.png", tileset.ImagePath));
        Assert.Equal(1 + 26 * 10, map.Tilesets[1].FirstGid);

        // Row 3: the left wall, the floor, and the mirrored wall.
        var row = map.WorldGids.Skip(3 * 20).Take(20).ToArray();
        Assert.Equal(1u + 3 * 26 + 0, row[0]);
        Assert.Equal(1u + 3 * 26 + 2, row[10]);
        Assert.Equal(1u + 260 + 3 * 26 + 25, row[19]);
        var flags = map.WorldFlags.Skip(3 * 20).Take(20).ToArray();
        Assert.Equal(WorldTileFlags.Solid, flags[1]);
        Assert.Equal(WorldTileFlags.Empty, flags[2]);
        Assert.Equal(WorldTileFlags.Solid, flags[18]);
    }

    [Theory]
    [InlineData(84, DiagnosticCodes.ResourceContentInvalid, "Scene.Strip image 'bg.png' must be a positive multiple of 8 pixels tall, not 84.")]
    [InlineData(0, DiagnosticCodes.ResourceContentInvalid, "Scene.Strip image 'bg.png' must be a positive multiple of 8 pixels tall, not 0.")]
    [InlineData(256 * 8, DiagnosticCodes.ResourceLimitExceeded, "Scene.Strip image 'bg.png' is 256 rows tall; a scene repeats vertically only up to 255 rows.")]
    public void Strip_reports_an_image_height_it_cannot_repeat(int imageHeight, string code, string diagnostic)
    {
        var error = OperationSpan.Located(
            code,
            () => SdkWorldStrip.Compose("gb", "/assets/bg.png", CorridorWidth, imageHeight, border: 16, fill: 8, end: 0, columns: 20, firstColumn: 0, OperationSpan.At));
        Assert.Equal(diagnostic, error.Message);
        var note = Assert.Single(error.Diagnostics[0].Notes);
        Assert.True(note.Location.IsWholeFile);
        Assert.Equal(Path.GetFullPath("/assets/bg.png"), note.Location.Document!.Path);
    }
}
