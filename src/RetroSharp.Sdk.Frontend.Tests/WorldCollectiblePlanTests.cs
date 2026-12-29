namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;
using static WorldCollectiblesTests;

/// <summary>
/// The Scene.Collect plan every target emits from (#1620): each world's replacement tiles, read through the world's
/// tiles as the target stores them, and the refusals of what a target does not redraw, in one order.
/// </summary>
public sealed class WorldCollectiblePlanTests
{
    private static readonly SourceFile Source = new("test.rcs", "Scene.Collect(0, 0, 16, 16, TileKind.Coin); Scene.TileKindAt(0, 0);");
    private static readonly SourceSpan CollectSpan = new(Source, 0, "Scene.Collect(0, 0, 16, 16, TileKind.Coin)".Length);
    private static readonly SourceSpan TileKindSpan = new(Source, Source.Text.IndexOf("Scene.TileKindAt", StringComparison.Ordinal), "Scene.TileKindAt(0, 0)".Length);
    private static readonly SdkTileChangeOperation[] CollectOperations =
    [
        new SdkCollectWorldTilesCall("default", new SdkWordExpression.Constant(0), 0, new SdkWordExpression.Constant(0), 0, 16, 16, 1) { Span = CollectSpan },
    ];

    // Row 0: sky, Coin, sky, Gem; row 1: Coin, sky, sky, Coin; row 2: dust. Coin is collected into sky, Gem into dust.
    private static WorldCollectibles Collectibles => WorldCollectibles.Create(Map(16, Gids), "level.tmj", Kinds, CoinsAndGems)!;

    // The world's 8x8 tile at a column and row, a number that tells them apart.
    private static int TileAt(int column, int row) => column * 16 + row;

    private static WorldRedrawTarget Target => new("Test", QueueCapacity: 8, ColumnCollectedTiles: 4);

    private static WorldCollectiblePlan Plan(WorldRedrawTarget target, params WorldCollectibles[] worlds) =>
        WorldCollectiblePlan.Create(worlds.Select((collectibles, id) => new WorldCollectibleSource(id, collectibles, TileAt)), target, CollectOperations);

    [Fact]
    public void A_world_draws_each_kinds_replacement_as_it_first_places_it()
    {
        var plan = Plan(Target, Collectibles);

        var world = Assert.Single(plan.Worlds);
        // Coin into sky at authored (0, 0), Gem into dust at (0, 2), each 2x2 8x8 tiles row by row.
        Assert.Equal([0, 16, 1, 17, 4, 20, 5, 21], world.Replacements.Bytes);
        // A target that animates a collectible cell reads the tile of its kind's replacement it shows at an 8x8 cell of it.
        Assert.Equal((17, 20, 21), (world.Replacements.Tile(Collectibles, 0, 1, 1), world.Replacements.Tile(Collectibles, 1, 1, 0), world.Replacements.Tile(Collectibles, 1, 1, 1)));
        // Column 3 holds two collectibles of two tiles.
        Assert.Equal(4, plan.MaxColumnTiles);
        Assert.Equal(0, Plan(Target with { RepeatsVertically = true, ColumnCollectedTiles = 0 }).MaxColumnTiles);
    }

    // Collectibles count column by column, top to bottom: 0 the Coin at authored (0, 1), 1 at (1, 0), 2 the Gem at
    // (3, 0) and 3 the Coin at (3, 1).
    [Fact]
    public void A_world_cell_names_the_collectible_that_covers_it_its_bit_and_its_replacement_tile()
    {
        var world = Assert.Single(Plan(Target, Collectibles).Worlds);

        Assert.Equal(new WorldCollectibles.Cell(3, 17), world.Collectibles.CellAt(world.Replacements, 7, 3));
        Assert.Equal(new WorldCollectibles.Cell(2, 4), world.Collectibles.CellAt(world.Replacements, 6, 0));
        // Authored (0, 0) is sky, column 2 holds none, and column 4 lies past the world.
        Assert.Null(world.Collectibles.CellAt(world.Replacements, 1, 1));
        Assert.Null(world.Collectibles.CellAt(world.Replacements, 4, 0));
        Assert.Null(world.Collectibles.CellAt(world.Replacements, 8, 0));
        // A collectible's bit is bit Index % 8 of byte Index / 8.
        Assert.Equal((0, 8), (new WorldCollectibles.Cell(3, 0).StateByte, new WorldCollectibles.Cell(3, 0).Mask));
        Assert.Equal((1, 2), (new WorldCollectibles.Cell(9, 0).StateByte, new WorldCollectibles.Cell(9, 0).Mask));
    }

    [Fact]
    public void A_plan_refuses_a_world_that_repeats_vertically_before_a_crowded_column()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(Target with { RepeatsVertically = true, ColumnCollectedTiles = 0 }, Collectibles));

        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, CollectSpan);
        Assert.Equal(
            "Scene.Collect collects tiles of a scene that repeats vertically (Scene.RepeatVertically), where each collectible would show in every repeat; collect in a scene that does not repeat.",
            error.Message);
    }

    [Fact]
    public void A_plan_refuses_a_column_with_more_collected_tiles_than_a_streamed_column_redraws()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(Target with { ColumnCollectedTiles = 3, Row = new WorldRedrawRow(2) }, Collectibles));

        Assert.Equal(
            "Tiled map 'level.tmj' holds 2 collectibles of 2 tiles in column 3, 4 tiles a streamed column may redraw; a streamed Test column redraws at most 3 beside it in one vertical blank, so spread the collectibles over more columns.",
            error.Message);
    }

    // The world is 3 rows of 16x16 tall, 6 8x8 tiles.
    [Theory]
    [InlineData(null, "")]
    [InlineData(32, " or wider than 32 tiles")]
    public void A_plan_refuses_a_world_taller_than_the_camera_redraws(int? width, string wider)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(Target with { TallestWorld = 5, TallestWorldUpToWidth = width }, Collectibles));

        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, CollectSpan);
        Assert.Equal(
            $"Scene.Collect collects tiles of a scene 6 tiles tall; the Test camera redraws collected tiles in a scene at most 5 tiles tall{wider}, so make the scene at most 5 tiles tall{wider}.",
            error.Message);
        Assert.Single(Plan(Target with { TallestWorld = 6, TallestWorldUpToWidth = width }, Collectibles).Worlds);
    }

    // A collectible of 16x16 is 4 8x8 tiles, which a collect queues at once.
    [Fact]
    public void A_plan_refuses_a_collectible_with_more_tiles_than_the_queue_redraws()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(Target with { QueueCapacity = 3 }, Collectibles));

        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, CollectSpan);
        Assert.Equal(
            "Scene.Collect collects tiles of 16x16 pixels, 4 Test tiles to redraw in one vertical blank; it redraws at most 3, so draw the scene with tiles of at most 8x16 or 16x8 pixels.",
            error.Message);
        Assert.Single(Plan(Target with { QueueCapacity = 4 }, Collectibles).Worlds);
    }

    // Scene.TileKindAt keeps the box query's limit of 256 tiles per axis until a world is wider than that, whose
    // columns it reads as words; a taller world stops it under its own name.
    [Fact]
    public void A_tile_kind_read_has_no_column_limit_only_in_a_world_wider_than_256_tiles_and_refuses_a_taller_one()
    {
        var one = new SdkByteExpression.Constant(1);
        var operation = new SdkWorldTileKindScanCall("default", new SdkWordExpression.Constant(0), new SdkWordExpression.Constant(0), one, one) { Span = TileKindSpan };
        var target = new SdkAabbQueryTarget("gb", 160, _ => 8, WorldTileLimit: 256);

        Assert.Equal(256, WorldCollectiblePlan.TileKindPlan(operation, target, [new SdkCollisionWorld(null, 256, 30, WorldTileFlags.Solid)]).WorldTiles.Limit);
        Assert.Null(WorldCollectiblePlan.TileKindPlan(operation, target, [new SdkCollisionWorld(null, 320, 30, WorldTileFlags.Solid)]).WorldTiles.Limit);
        var error = Assert.Throws<CompilerDiagnosticException>(() => WorldCollectiblePlan.TileKindPlan(operation, target, [new SdkCollisionWorld("Tall", 320, 257, WorldTileFlags.Solid)]));
        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, TileKindSpan);
        Assert.Equal("Target 'gb' Scene.TileKindAt needs scenes no taller than 256 tiles; SceneAsset 'Tall' is 320x257 tiles.", error.Message);
    }

    [Fact]
    public void A_plan_refuses_worlds_that_collect_a_kind_into_replacements_of_different_kinds()
    {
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
        var sky = WorldCollectibles.Create(Map(16, Gids), "level.tmj", Kinds, Coins)!;

        Assert.Equal(2, Plan(Target, sky, sky).Worlds.Count);
        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(Target, sky, other));
        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, CollectSpan);
        Assert.Equal("The scenes collect tile kind Coin into replacement tiles of different kinds; give the replacement tiles one kind, or none, in every scene.", error.Message);
    }

    // The Game Boy's 32-column tilemap holding 21 columns, the NES's 64-column ring 33, each write stamped with the
    // camera's position.
    [Theory]
    [InlineData(32, 21, 10, 10)]
    [InlineData(64, 33, 30, 30)]
    public void A_queued_write_keeps_its_place_while_its_stamp_lies_where_the_ring_still_holds_its_cell(int cells, int resident, int before, int after)
    {
        var ring = new WorldRedrawRing(cells, resident);

        // A program that only changes tiles drains the same queue, so the rule holds without a collectible.
        var plan = Plan(Target with { ColumnRing = ring });

        Assert.Equal(new WorldRedrawStaleness(before, after), plan.ColumnStaleness);
        Assert.Equal(before + after + 1, plan.ColumnStaleness!.Span);
        Assert.Null(plan.RowStaleness);
        Assert.Equal(new WorldRedrawStaleness(before, after), Plan(Target with { RowRing = ring }, Collectibles).RowStaleness);
    }

    [Fact]
    public void A_call_collects_only_a_kind_the_program_collects()
    {
        WorldCollectiblePlan.RequireCollected(2, [1, 2]);
        var error = Assert.Throws<InternalCompilerError>(() => WorldCollectiblePlan.RequireCollected(3, [1, 2]));
        Assert.Equal("Scene.Collect collects tile kind code 3, which the program does not collect.", error.Message);
    }

    private static void AssertLocated(CompilerDiagnosticException error, string code, SourceSpan location)
    {
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(location, diagnostic.Location);
    }
}
