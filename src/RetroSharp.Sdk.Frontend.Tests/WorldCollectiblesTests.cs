namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;

/// <summary>
/// The tables every target reads collectibles from (#1444): a world numbers the cells of the kinds the game
/// collects column by column, top to bottom, one bit each, with each column's first index, each collectible's
/// row and kind, and each kind's replacement as the world first places it; a world without them has none.
/// </summary>
public sealed class WorldCollectiblesTests
{
    internal static readonly string[] Kinds = ["None", "Coin", "Gem"];

    internal static readonly Dictionary<int, SourceSpan> Coins = new() { [1] = OperationSpan.At };
    internal static readonly Dictionary<int, SourceSpan> CoinsAndGems = new() { [1] = OperationSpan.At, [2] = OperationSpan.At };

    // Tile 0 sky ("sky"), 1 dust ("dust"), 2 Coin collected into sky, 3 Gem collected into dust; the remembered tiles
    // those 'remembered' names (#3329).
    private static LogicalTileset Tileset(int size, IReadOnlySet<int>? remembered = null) => new(
        firstGid: 1,
        name: "t",
        tileWidth: size,
        tileHeight: size,
        tileCount: 4,
        columns: 4,
        imagePath: null,
        tileFlags: new Dictionary<int, WorldTileFlags>(),
        tileKinds: new Dictionary<int, string> { [2] = "Coin", [3] = "Gem" },
        tileNames: new Dictionary<int, string> { [0] = "sky", [1] = "dust" },
        collectedTiles: new Dictionary<int, string> { [2] = "sky", [3] = "dust" },
        rememberedTiles: remembered);

    // A world of authored tiles of 'size' pixels, 4 across and as many rows as the gids fill: 4x3 for Gids.
    internal static LogicalTiledMap Map(int size, uint[] gids, IReadOnlySet<int>? remembered = null)
    {
        var scale = size / 8;
        var rows = gids.Length / 4;
        var geometry = new LogicalTiledMapGeometry(4, rows, scale, scale, 0, rows, 0, 4 * scale, rows * scale, 0, 4 * scale, rows * scale, 0);
        return new LogicalTiledMap([Tileset(size, remembered)], null, gids, new WorldTileFlags[4 * scale * rows * scale], geometry);
    }

    // Row 0: sky, Coin, sky, Gem; row 1: Coin, sky, sky, Coin; row 2: dust.
    internal static readonly uint[] Gids = [1, 3, 1, 4, 3, 1, 1, 3, 2, 2, 2, 2];

    [Fact]
    public void A_world_numbers_its_collectibles_column_by_column_top_to_bottom()
    {
        var collectibles = WorldCollectibles.Create(Map(16, Gids), "level.tmj", Kinds, CoinsAndGems)!;

        Assert.Equal((2, 2, 1, 1), (collectibles.CellWidth, collectibles.CellHeight, collectibles.ShiftX, collectibles.ShiftY));
        Assert.Equal([0, 1, 2, 2, 4], collectibles.ColumnStarts);
        Assert.Equal([1, 0, 0, 1], collectibles.Rows);
        Assert.Equal([0, 0, 1, 0], collectibles.KindIndexes);
        Assert.Equal(
            [new WorldCollectibleKind(1, "Coin", 1, "sky", 0, 0, 0), new WorldCollectibleKind(2, "Gem", 2, "dust", 0, 0, 2)],
            collectibles.Kinds);
        Assert.Equal((4, 1, 2, 3), (collectibles.Count, collectibles.StateBytes, collectibles.MaxPerColumn, collectibles.ColumnOf(3)));
    }

    // A camera that streams rows walks each row's collectibles from the left (#1503).
    [Fact]
    public void A_world_lists_each_rows_collectibles_from_the_left()
    {
        var collectibles = WorldCollectibles.Create(Map(16, Gids), "level.tmj", Kinds, CoinsAndGems)!;

        Assert.Equal(3, collectibles.AuthoredRows);
        Assert.Equal([0, 2, 4, 4], collectibles.RowStarts);
        Assert.Equal([1, 2, 0, 3], collectibles.RowOrder);
        Assert.Equal([1, 3, 0, 3], collectibles.RowColumns);

        var coins = WorldCollectibles.Create(Map(8, Gids), "level.tmj", Kinds, Coins)!;
        Assert.Equal([0, 1, 3, 3], coins.RowStarts);
        Assert.Equal([1, 0, 2], coins.RowOrder);
        Assert.Equal([1, 0, 3], coins.RowColumns);
    }

    [Fact]
    public void A_world_has_no_tables_for_kinds_the_game_does_not_collect()
    {
        Assert.Null(WorldCollectibles.Create(Map(16, Gids), "level.tmj", Kinds, new Dictionary<int, SourceSpan>()));
        Assert.Null(WorldCollectibles.Create(Map(16, [1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2]), "level.tmj", Kinds, CoinsAndGems));
        var coins = WorldCollectibles.Create(Map(16, Gids), "level.tmj", Kinds, Coins)!;
        Assert.Equal([1, 0, 1], coins.Rows);
        Assert.Equal(1, WorldCollectibles.StateBytesOf([coins, null]));
        Assert.Equal(0, WorldCollectibles.StateBytesOf([null]));
    }

    [Theory]
    [InlineData(24)]
    [InlineData(64)]
    public void Collectibles_take_tiles_of_8_16_or_32_pixels(int size)
    {
        var error = OperationSpan.Located(DiagnosticCodes.ResourceLimitExceeded, () => WorldCollectibles.Create(Map(size, Gids), "level.tmj", Kinds, Coins));

        Assert.Equal($"Tiled map 'level.tmj' has collectibles on {size}x{size} tiles; Scene.Collect takes tiles of 8, 16 or 32 pixels each way.", error.Message);
        Assert.NotNull(WorldCollectibles.Create(Map(32, Gids), "level.tmj", Kinds, Coins));
    }

    // A collected cell reads as its replacement's kind whatever world is active, so every world collects a kind
    // into a replacement of one kind.
    [Fact]
    public void Worlds_collect_a_kind_into_replacements_of_one_kind()
    {
        var sky = WorldCollectibles.Create(Map(16, Gids), "level.tmj", Kinds, Coins)!;
        var gem = new LogicalTileset(
            firstGid: 1,
            name: "t",
            tileWidth: 16,
            tileHeight: 16,
            tileCount: 4,
            columns: 4,
            imagePath: null,
            tileFlags: new Dictionary<int, WorldTileFlags>(),
            tileKinds: new Dictionary<int, string> { [1] = "Gem", [2] = "Coin" },
            tileNames: new Dictionary<int, string> { [1] = "gem" },
            collectedTiles: new Dictionary<int, string> { [2] = "gem" });
        var geometry = new LogicalTiledMapGeometry(4, 3, 2, 2, 0, 3, 0, 8, 6, 0, 8, 6, 0);
        var other = WorldCollectibles.Create(new LogicalTiledMap([gem], null, Gids, new WorldTileFlags[48], geometry), "other.tmj", Kinds, Coins)!;

        var source = new SourceFile("test.rcs", "Scene.Collect(0, 0, 16, 16, TileKind.Coin);");
        var at = new SourceSpan(source, 0, "Scene.Collect(0, 0, 16, 16, TileKind.Coin)".Length);
        WorldCollectibles.RequireOneReplacementKind([sky, sky], at);
        var error = Assert.Throws<CompilerDiagnosticException>(() => WorldCollectibles.RequireOneReplacementKind([sky, other], at));
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.SdkOperationTarget, diagnostic.Code);
        Assert.Equal(at, diagnostic.Location);
        Assert.Equal("The scenes collect tile kind Coin into replacement tiles of different kinds; give the replacement tiles one kind, or none, in every scene.", error.Message);
    }
}
