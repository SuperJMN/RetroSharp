namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;

// Where a Tiled layer lies for a camera position, against positions worked out by hand from
// camera + (factor - 1) * (camera + view / 2 - origin) - offset, in pixels of the map.
public sealed class ParallaxMotionTests
{
    [Theory]
    // The layers of samples/parallax/landscape at both ends of its pan, 160 pixels wide (Game Gear) and 256.
    [InlineData(0, 0, 128, 160, 576, 48, 48)]
    [InlineData(0, 0, 128, 160, 576, 148, 48)]
    [InlineData(0.15, 0, 128, 160, 576, 148, 63)]
    [InlineData(0.3, 0, 128, 160, 576, 148, 78)]
    [InlineData(0.6, 0, 128, 160, 576, 148, 108)]
    [InlineData(1, 0, 128, 160, 576, 148, 148)]
    [InlineData(1.4, 0, 128, 160, 576, 148, 188)]
    [InlineData(0, 0, 128, 256, 576, 148, 0)]
    [InlineData(0.15, 0, 128, 256, 576, 48, 7)] // 7.2
    [InlineData(0.6, 0, 128, 256, 576, 48, 29)] // 28.8
    [InlineData(1.4, 0, 128, 256, 576, 48, 67)] // 67.2
    // Left of the layer's first pixel.
    [InlineData(1.4, 0, 128, 160, 576, 0, -19)] // -19.2
    [InlineData(0.5, 24, 0, 160, 576, 100, -14)]
    // Halves go right.
    [InlineData(1, -2.5, 0, 160, 576, 10, 13)]
    [InlineData(0.5, 0, 0, 160, 576, 1, -39)] // -39.5
    [InlineData(0.15, 0, 128, 160, 576, 38, 47)] // 46.5
    // A scene of 96 pixels shown centred.
    [InlineData(0.5, 0, 48, 160, 96, -32, -32)]
    [InlineData(0.5, 0, 0, 160, 96, -32, -56)]
    [InlineData(0.15, 0, 38, 160, 96, -32, -40)] // -40.5
    // The last camera of the longest scene.
    [InlineData(0.6, 24, 0, 256, 32760, 32504, 19427)] // 19427.2
    public void A_position_is_the_pixel_nearest_Tileds(
        double factor, double offset, double origin, int view, int scene, int camera, int expected) =>
        Assert.Equal(expected, LayerMotion.Create(factor, offset, origin, view, 0, scene)!.Value.At(camera));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.15, 15)]
    [InlineData(0.3, 30)]
    [InlineData(0.6, 60)]
    [InlineData(1, 100)]
    [InlineData(1.4, 140)]
    public void A_pan_of_100_pixels_moves_a_layer_its_factor_from_any_start(double factor, int moved)
    {
        foreach (var view in new[] { 160, 256 })
        {
            var motion = LayerMotion.Create(factor, 0, 128, view, 0, 576)!.Value;
            Assert.All(Enumerable.Range(0, 576 - view - 100 + 1), start => Assert.Equal(moved, motion.At(start + 100) - motion.At(start)));
        }
    }

    [Fact]
    public void A_layer_moves_on_each_axis_by_its_groups_and_its_map_and_from_the_row_the_scene_starts_at()
    {
        // A layer of factor (0.3, 1.5) and offset (16, 0) in a group of factor (0.5, 0.5) and offset (8, -16).
        var hills = new LogicalTileLayer(1, "hills", Full) { ParallaxX = 0.5 * 0.3, ParallaxY = 0.5 * 1.5, OffsetX = 24, OffsetY = -16 };
        var (x, y) = Map(hills).Motion(hills, (160, 144));

        Assert.Equal(-7, x.At(0)); // 0 - 0.85 * (80 - 100) - 24
        Assert.Equal(-1, x.At(40)); // 40 - 0.85 * (120 - 100) - 24
        Assert.Equal(56, y.At(0)); // 64 - 0.25 * (64 + 72 - 40) + 16
        Assert.Equal(92, y.At(48)); // 112 - 0.25 * (112 + 72 - 40) + 16
    }

    [Fact]
    public void A_layer_shows_nothing_past_its_edges()
    {
        var front = new LogicalTileLayer(1, "front", Full) { ParallaxX = 1.4, OffsetX = 8 };
        var map = Map(front);
        var x = map.Motion(front, (160, 144)).X;
        uint[] Shown(int camera) => [.. Enumerable.Range(0, 20).Select(column => map.OwnGidAt(front, (int)(x.At(camera) >> 3) + column, 0))];

        Assert.Equal(-16, x.At(0)); // 0 + 0.4 * (80 - 100) - 8
        Assert.Equal(Enumerable.Repeat(0u, 2).Concat(Enumerable.Repeat(1u, 18)), Shown(0));
        Assert.Equal(118, x.At(96)); // 96 + 0.4 * (176 - 100) - 8 = 118.4, in column 14 of 32
        Assert.Equal(Enumerable.Repeat(1u, 18).Concat(Enumerable.Repeat(0u, 2)), Shown(96));
        Assert.Equal(new uint[] { 0, 1, 1, 0 }, new[] { -1, 0, 31, 32 }.Select(row => map.OwnGidAt(front, 0, row)));
    }

    [Theory]
    [InlineData(500, 1, 0)]
    [InlineData(1, -1e300, 0)]
    [InlineData(1, 1, 40000)]
    public void A_layer_that_leaves_word_coordinates_is_an_error_at_that_layer(double factorX, double factorY, double offsetY)
    {
        var at = SourceSpan.WholeFile(new SourceFile("level.tmj", "{}"));
        var far = new LogicalTileLayer(1, "far", Full) { ParallaxX = factorX, ParallaxY = factorY, OffsetY = offsetY, At = at };

        var error = Assert.Throws<CompilerDiagnosticException>(() => Map(far).Motion(far, (160, 144)));

        Assert.Contains("layer 'far' has parallax factor (", error.Message, StringComparison.Ordinal);
        Assert.Equal(at, error.Diagnostics[0].Location);
    }

    [Fact]
    public void A_layer_that_leaves_word_coordinates_only_where_the_scene_starts_has_no_motion() =>
        Assert.Null(LayerMotion.Create(10, 32760, 100, 160, 0, 256)); // -32940 at camera 0 and -31980 at 96

    // The cells of a layer with a tile in each.
    private static uint[] Full => [.. Enumerable.Repeat(1u, 32 * 32)];

    // A map of 32x32 tiles of 8 pixels with its parallax origin at (100, 40), whose scene is the rows from the eighth on.
    private static LogicalTiledMap Map(LogicalTileLayer layer) => new(
        [new LogicalTileset(1, "tiles", 8, 8, 1, 1, null, new Dictionary<int, WorldTileFlags>())],
        [layer, new LogicalTileLayer(2, "scene", Full)],
        scene: 1,
        new WorldTileFlags[32 * 24],
        new LogicalTiledMapGeometry(32, 32, 1, 1, worldY: 8, worldHeight: 24, streamY: 0, width: 32, height: 24, expandedWorldY: 8))
    {
        ParallaxOrigin = (100, 40),
    };
}
