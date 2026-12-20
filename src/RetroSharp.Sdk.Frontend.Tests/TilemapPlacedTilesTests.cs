namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;

/// <summary>
/// A scene's table for Tilemap.Set and Tilemap.Fill (#2368): a tile number is a tile of the scene's tilesets, from 0,
/// the tilesets counting on from each other; a number no tileset holds shows tile 0. A scene with no room for the tiles
/// the calls may place stops the build with a message that says why. A scene of larger tiles holds one target tile per
/// subtile (#2373).
/// </summary>
public sealed class TilemapPlacedTilesTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "retrosharp-placed-tiles-" + Guid.NewGuid().ToString("N"));

    private static readonly SourceFile Source = new("test.rcs", "Tilemap.Set(0, 0, 0); Tilemap.Set(1, 0, 2); Tilemap.Set(2, 0, t);");
    private static readonly SourceSpan FirstCall = SpanOf("Tilemap.Set(0, 0, 0)");
    private static readonly SourceSpan Tile2Call = SpanOf("Tilemap.Set(1, 0, 2)");
    private static readonly SourceSpan DynamicCall = SpanOf("Tilemap.Set(2, 0, t)");

    private static SourceSpan SpanOf(string text) => new(Source, Source.Text.IndexOf(text, StringComparison.Ordinal), text.Length);

    public TilemapPlacedTilesTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void A_number_is_a_tile_of_the_scene_tilesets_counting_on_from_each_other()
    {
        var table = TilemapPlacedTiles.Of(new Dictionary<int, SourceSpan> { [0] = FirstCall, [3] = FirstCall, [9] = FirstCall }, FirstCall)
            .TableFor(Map(tilePixels: 8), "level", "the room", gid => [100 + (int)gid])!;

        Assert.Equal([101, 0, 0, 104, 0], Enumerable.Range(0, 4).Append(9).Select(number => (int)table.Of(number)));
    }

    [Fact]
    public void A_scene_without_room_for_the_placed_tiles_names_them()
    {
        var dynamicError = Assert.Throws<CompilerDiagnosticException>(() =>
            TilemapPlacedTiles.All(FirstCall, DynamicCall).TableFor(Map(tilePixels: 8), "level", "the room", gid => gid <= 2 ? [(int)gid] : null));

        var dynamicDiagnostic = Assert.Single(dynamicError.Diagnostics);
        Assert.Equal(DiagnosticCodes.ResourceLimitExceeded, dynamicDiagnostic.Code);
        Assert.Equal(DynamicCall, dynamicDiagnostic.Location);
        Assert.Contains(dynamicDiagnostic.Notes, note => Path.GetFileName(note.Location.Document?.Path) == "level.tmj");
        Assert.Contains("Scene 'level' has no room for tiles 2, 3", dynamicError.Message, StringComparison.Ordinal);

        var constantError = Assert.Throws<CompilerDiagnosticException>(() =>
            TilemapPlacedTiles.Of(new Dictionary<int, SourceSpan> { [0] = FirstCall, [2] = Tile2Call }, FirstCall)
                .TableFor(Map(tilePixels: 8), "level", "the room", gid => gid <= 2 ? [(int)gid] : null));

        var constantDiagnostic = Assert.Single(constantError.Diagnostics);
        Assert.Equal(DiagnosticCodes.ResourceLimitExceeded, constantDiagnostic.Code);
        Assert.Equal(Tile2Call, constantDiagnostic.Location);
        Assert.Contains(constantDiagnostic.Notes, note => Path.GetFileName(note.Location.Document?.Path) == "level.tmj");
        Assert.Contains("Scene 'level' has no room for tiles 2", constantError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_scene_with_non_square_tiles_refuses_placed_tiles_at_the_first_call()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() =>
            TilemapPlacedTiles.All(FirstCall, DynamicCall).TableFor(Map(tileWidth: 8, tileHeight: 16), "level", "the room", gid => [(int)gid, (int)gid]));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.SdkOperationTarget, diagnostic.Code);
        Assert.Equal(FirstCall, diagnostic.Location);
        Assert.Contains(diagnostic.Notes, note => Path.GetFileName(note.Location.Document?.Path) == "level.tmj");
        Assert.Contains("Tilemap.Set or Tilemap.Fill places square tiles, and scene 'level' is drawn with 8x16-pixel tiles", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_scene_of_larger_tiles_holds_one_target_tile_per_subtile()
    {
        var table = TilemapPlacedTiles.Of(new Dictionary<int, SourceSpan> { [0] = FirstCall, [1] = FirstCall }, FirstCall)
            .TableFor(Map(tilePixels: 16), "level", "the room", gid => [10 * (int)gid, (10 * (int)gid) + 1, (10 * (int)gid) + 2, (10 * (int)gid) + 3])!;

        Assert.Equal(2, table.Scale);
        Assert.Equal([10, 11, 12, 13, 20, 21, 22, 23], Enumerable.Range(0, 2).SelectMany(number => Enumerable.Range(0, 4).Select(cell => (int)table.Of(number, cell))));
    }

    // A one-cell map over two tilesets of two tiles of tileWidth by tileHeight pixels each.
    private LogicalTiledMap Map(int tilePixels) => Map(tilePixels, tilePixels);

    private LogicalTiledMap Map(int tileWidth, int tileHeight)
    {
        string Tileset(int firstGid, string name) =>
            $$"""{ "firstgid": {{firstGid}}, "name": "{{name}}", "tilewidth": {{tileWidth}}, "tileheight": {{tileHeight}}, "tilecount": 2, "columns": 2 }""";
        var path = Path.Combine(directory, "level.tmj");
        File.WriteAllText(path, $$"""
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": 1,
              "height": 1,
              "tilewidth": {{tileWidth}},
              "tileheight": {{tileHeight}},
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [ {{Tileset(1, "first")}}, {{Tileset(3, "second")}} ],
              "layers": [ { "type": "tilelayer", "name": "scene", "width": 1, "height": 1, "data": [1] } ]
            }
            """);
        return LogicalTiledMapImporter.Load(path);
    }
}
