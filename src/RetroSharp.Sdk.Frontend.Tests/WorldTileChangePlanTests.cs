namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;
using static WorldCollectiblesTests;

/// <summary>
/// The Scene.SetTile plan every target emits from (#1620): each world's table, read through the tiles the target loads
/// for each named tile, whether the map places it or not (#3332), the changed cell's size, and the refusals of what a
/// target does not redraw, in one order.
/// </summary>
public sealed class WorldTileChangePlanTests
{
    private static readonly SourceFile Source = new("test.rcs", """Scene.SetTile(0, 0, "sky"); Scene.SetTile(0, 0, "dust"); Scene.SetTile(0, 0, "rock");""");
    private static readonly SourceSpan CallSpan = SpanOf("""Scene.SetTile(0, 0, "sky")""");
    private static readonly SourceSpan SkySpan = SpanOf("\"sky\"");
    private static readonly SourceSpan DustSpan = SpanOf("\"dust\"");
    private static readonly SourceSpan RockSpan = SpanOf("\"rock\"");
    private static readonly SdkTileChangeOperation[] SetTileOperations =
    [
        new SdkSetWorldTileCall("default", new SdkWordExpression.Constant(0), 0, new SdkWordExpression.Constant(0), 0, 0) { Span = CallSpan },
    ];

    private static SourceSpan SpanOf(string text) => new(Source, Source.Text.IndexOf(text, StringComparison.Ordinal), text.Length);

    // Row 0: sky, Coin, sky, Gem; row 1: Coin, sky, sky, Coin; row 2: dust. "rock" names no tile of the world.
    private static readonly WorldSetTileName[] Names = [new("sky", SkySpan), new("dust", DustSpan), new("rock", RockSpan)];

    private static WorldTileChanges Changes(int size) => WorldTileChanges.Create(Map(size, Gids), "level.tmj", Names, Kinds)!;

    // The target's tiles of each named tile of a world of tiles of 'size' pixels, by gid: numbers that tell them apart.
    private static IReadOnlyDictionary<uint, IReadOnlyList<int>> Pictures(int size, uint[] gids, IReadOnlyList<WorldSetTileName> names) =>
        WorldTileChanges.Pictures(Map(size, gids), "level.tmj", names, "the room", gid => Enumerable.Range(0, size / 8 * (size / 8)).Select(cell => (int)gid * 100 + cell).ToArray());

    private static WorldRedrawTarget Target => new("Test", QueueCapacity: 8, ColumnCollectedTiles: 8);

    private static WorldTileChangePlan Plan(int size, WorldRedrawTarget target) =>
        WorldTileChangePlan.Create([new WorldTileChangeSource(3, Changes(size), Pictures(size, Gids, Names))], target, SetTileOperations, Names);

    [Fact]
    public void A_world_table_says_which_tiles_it_has_then_draws_each_as_the_target_loads_its_tileset_tile()
    {
        var plan = Plan(16, Target);

        var world = Assert.Single(plan.Worlds);
        Assert.Equal(3, world.Id);
        // sky (gid 1) and dust (gid 2), each 2x2 8x8 tiles row by row; no rock.
        Assert.Equal([1, 1, 0, 100, 101, 102, 103, 200, 201, 202, 203, 0, 0, 0, 0], world.Table.Bytes);
        Assert.Equal((2, 2, 1, 1, 4), (plan.CellWidth, plan.CellHeight, plan.ShiftX, plan.ShiftY, plan.Cells));
    }

    // A tile the target has no room for stops the build, naming the tile and the scene (#3332).
    [Fact]
    public void A_named_tile_the_target_has_no_room_for_names_the_tile_and_the_scene()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() =>
            WorldTileChanges.Pictures(Map(8, Gids), "level.tmj", Names, "the 255 tiles of the test", gid => gid == 2 ? null : [(int)gid]));

        AssertLocated(error, DiagnosticCodes.ResourceLimitExceeded, DustSpan);
        Assert.Equal(
            "Scene 'level.tmj' has no room for tile 1 ('dust') of tileset 't', which Scene.SetTile draws: with the tiles its map draws it passes the 255 tiles of the test.",
            error.Message);
    }

    // A room error a scene's tiles raise names the tiles Scene.SetTile loads there, and adds nothing when it loads none.
    [Fact]
    public void A_room_error_names_the_tiles_the_program_draws_in_the_scene()
    {
        Assert.Equal(
            " Tiles 'sky', 'dust', which Scene.SetTile draws, load in each scene whose tilesets name them, beside the tiles its map draws. Draw fewer tiles with Scene.SetTile, or draw the scenes with fewer tiles.",
            WorldTileChanges.Cost(Map(8, Gids), "level.tmj", Names));
        Assert.Empty(WorldTileChanges.Cost(Map(8, Gids), "level.tmj", []));
    }

    [Fact]
    public void A_program_without_changed_worlds_changes_8x8_cells_and_refuses_nothing()
    {
        var target = new WorldRedrawTarget("Test", 0, 0) { RepeatsVertically = true, ColumnChangedTiles = 0, Row = new WorldRedrawRow(0), TallestWorld = 0 };
        foreach (var plan in new[] { WorldTileChangePlan.Create([], target, SetTileOperations, Names), WorldTileChangePlan.Empty })
        {
            Assert.Empty(plan.Worlds);
            Assert.Equal((1, 1, 0, 0, 1), (plan.CellWidth, plan.CellHeight, plan.ShiftX, plan.ShiftY, plan.Cells));
        }
    }

    [Fact]
    public void A_plan_refuses_a_world_that_repeats_vertically_before_a_cell_it_does_not_redraw()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(32, Target with { RepeatsVertically = true, ColumnChangedTiles = 1 }));

        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, CallSpan);
        Assert.Equal(
            "Scene.SetTile changes tiles of a scene that repeats vertically (Scene.RepeatVertically), where each change would show in every repeat; change tiles in a scene that does not repeat.",
            error.Message);
    }

    [Theory]
    [InlineData(32, 8, "Scene.SetTile draws tiles of 32x32 pixels, 16 Test tiles to redraw in one vertical blank; it redraws at most 8, so draw the scene with tiles of at most 16x32 or 32x16 pixels.")]
    [InlineData(32, 4, "Scene.SetTile draws tiles of 32x32 pixels, 16 Test tiles to redraw in one vertical blank; it redraws at most 4, so draw the scene with tiles of at most 16x16 pixels.")]
    [InlineData(16, 3, "Scene.SetTile draws tiles of 16x16 pixels, 4 Test tiles to redraw in one vertical blank; it redraws at most 3, so draw the scene with tiles of at most 8x16 or 16x8 pixels.")]
    [InlineData(16, 1, "Scene.SetTile draws tiles of 16x16 pixels, 4 Test tiles to redraw in one vertical blank; it redraws at most 1, so draw the scene with tiles of at most 8x8 pixels.")]
    public void A_plan_refuses_a_cell_the_queue_does_not_hold_and_names_the_largest_that_fits(int size, int queue, string message)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(size, Target with { QueueCapacity = queue }));

        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, CallSpan);
        Assert.Equal(message, error.Message);
    }

    // A world 64 pixels wide whose columns a screen of 21 shows 3 times, as the Game Boy's (#2129): 12 redraws of a
    // 16x16 cell, whose queue of 8 holds 16x8 cells.
    [Theory]
    [InlineData(8, 3, 8, 21, "Scene.SetTile draws tiles of 16x16 pixels in a scene 64 pixels wide, which the Test screen shows up to 3 times: 12 tiles to redraw in one vertical blank; it redraws at most 8, so make every scene at least 96 pixels wide, or draw the scene with tiles of at most 8x16 or 16x8 pixels.")]
    public void A_plan_refuses_a_cell_the_queue_does_not_hold_at_every_place_and_names_a_world_wide_enough_or_smaller_cells_that_fit(
        int queue, int places, int worldTiles, int screenTiles, string message)
    {
        var target = Target with { QueueCapacity = queue, ColumnCopies = new WorldRedrawCopies(places, worldTiles, screenTiles) };

        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(16, target));

        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, CallSpan);
        Assert.Equal(message, error.Message);
    }

    // The world's sky remembered (#3329): in Gids, row 0 holds it at columns 0 and 2, row 1 at columns 1 and 2.
    private static WorldTileChangePlan RememberedPlan(uint[] gids) =>
        WorldTileChangePlan.Create(
            [new WorldTileChangeSource(3, WorldTileChanges.Create(Map(16, gids, new HashSet<int> { 0 }), "level.tmj", [new("sky", SkySpan)], Kinds)!, Pictures(16, gids, [new("sky", SkySpan)]))],
            Target,
            SetTileOperations,
            [new("sky", SkySpan)]);

    [Fact]
    public void A_world_that_remembers_more_cells_than_the_change_list_holds_stops_the_build()
    {
        // 4x7 cells, all sky but the last ones, which the dust takes.
        static uint[] Sky(int dust) => [.. Enumerable.Range(0, 28).Select(cell => cell < 28 - dust ? 1u : 2u)];
        var error = Assert.Throws<CompilerDiagnosticException>(() => RememberedPlan(Sky(dust: 2)));

        Assert.Equal(
            "Scene.SetTile puts a scene's remembered cells back into its change list, which holds 25 changes; Tiled map 'level.tmj' marks 26; mark at most 25 remembered cells in a scene.",
            error.Message);
        Assert.Equal(25, RememberedPlan(Sky(dust: 3)).Worlds[0].Changes.Remembered.Count);
    }

    [Fact]
    public void A_plan_refuses_a_cell_taller_than_a_streamed_column_or_wider_than_a_streamed_row_redraws()
    {
        var column = Assert.Throws<CompilerDiagnosticException>(() => Plan(16, Target with { ColumnChangedTiles = 1, Row = new WorldRedrawRow(1) }));
        var row = Assert.Throws<CompilerDiagnosticException>(() => Plan(16, Target with { ColumnChangedTiles = 2, Row = new WorldRedrawRow(1) }));

        AssertLocated(column, DiagnosticCodes.SdkOperationTarget, CallSpan);
        AssertLocated(row, DiagnosticCodes.SdkOperationTarget, CallSpan);
        Assert.Equal(
            "Scene.SetTile draws tiles 16 pixels tall; a streamed Test column redraws at most 1 changed tile in its vertical blank, so draw the scene with tiles of at most 8 pixels tall.",
            column.Message);
        Assert.Equal(
            "Scene.SetTile draws tiles 16 pixels wide; a streamed Test row redraws at most 1 changed tile in its vertical blank, so draw the scene with tiles of at most 8 pixels wide.",
            row.Message);
        Assert.Single(Plan(16, Target with { ColumnChangedTiles = 2, Row = new WorldRedrawRow(2) }).Worlds);
    }

    // The world is 3 rows of 16x16 tall, 6 8x8 tiles.
    [Theory]
    [InlineData(null, "")]
    [InlineData(32, " or wider than 32 tiles")]
    public void A_plan_refuses_a_world_taller_than_the_camera_redraws(int? width, string wider)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Plan(16, Target with { TallestWorld = 5, TallestWorldUpToWidth = width }));

        AssertLocated(error, DiagnosticCodes.SdkOperationTarget, CallSpan);
        Assert.Equal(
            $"Scene.SetTile changes tiles of a scene 6 tiles tall; the Test camera redraws changed tiles in a scene at most 5 tiles tall{wider}, so make the scene at most 5 tiles tall{wider}.",
            error.Message);
        Assert.Single(Plan(16, Target with { TallestWorld = 6, TallestWorldUpToWidth = width }).Worlds);
    }

    [Fact]
    public void A_call_draws_only_a_tile_the_program_names()
    {
        WorldTileChangePlan.RequireNamedTile(2, 3);
        foreach (var tile in new[] { -1, 3 })
        {
            var error = Assert.Throws<InternalCompilerError>(() => WorldTileChangePlan.RequireNamedTile(tile, 3));
            Assert.Equal($"Scene.SetTile draws tile number {tile}, which the program does not name.", error.Message);
        }
    }

    private static void AssertLocated(CompilerDiagnosticException error, string code, SourceSpan location)
    {
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(location, diagnostic.Location);
    }
}
