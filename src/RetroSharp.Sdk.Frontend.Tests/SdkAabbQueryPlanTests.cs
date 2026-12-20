namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkAabbQueryPlanTests
{
    private static readonly SdkWordExpression Zero = new SdkWordExpression.Constant(0);

    private static readonly SdkAabbQueryTarget Limited = new("gb", 160, SpriteWidth, WorldTileLimit: 256);

    private static readonly SdkAabbQueryTarget Unlimited = new("sms", 256, SpriteWidth);

    private static readonly SdkCollisionWorld SolidWorld = new(null, 32, 16, WorldTileFlags.Solid);

    private static int SpriteWidth(string sprite) => sprite == "Hero" ? 16 : throw new InvalidOperationException($"no sprite '{sprite}'");

    private static SdkCollisionOperation WorldBox(int width, int height, WorldTileFlags flags, string worldId = SdkAabbQuery.DefaultWorldId) =>
        new SdkWorldAabbCall(worldId, Zero, 0, Zero, 0, new SdkAabbExtent.Constant(width), height, flags, HitTop: false) { Span = OperationSpan.At };

    private static SdkCollisionOperation CameraBox(int screenX, SdkAabbExtent width, WorldTileFlags flags, int height = 8) =>
        new SdkCameraAabbCall(SdkAabbQuery.DefaultWorldId, new SdkWordExpression.Constant(screenX), Zero, 0, width, height, flags, HitTop: true) { Span = OperationSpan.At };

    // A refusal of the query, placed on the author's call.
    private static CompilerDiagnosticException Refused(Action create) => OperationSpan.Located(DiagnosticCodes.SdkOperationTarget, create);

    [Fact]
    public void A_box_over_a_world_with_its_flags_probes_every_tile_it_covers()
    {
        var plan = SdkAabbQueryPlan.Create(WorldBox(16, 8, WorldTileFlags.Solid), Limited, [SolidWorld]);

        Assert.False(plan.AlwaysMisses);
        Assert.Equal("Scene.Aabb", plan.Query.Call);
        Assert.Equal([new SdkAabbProbe(0, 0), new SdkAabbProbe(8, 0), new SdkAabbProbe(15, 0), new SdkAabbProbe(0, 7), new SdkAabbProbe(8, 7), new SdkAabbProbe(15, 7)], plan.Probes.Probes);
    }

    // A box without probes, a query for no flag, and a flag no world carries all answer "no hit"
    // whatever the box's position, so a target emits its constant miss instead of a probe loop.
    [Theory]
    [InlineData(16, 0, WorldTileFlags.Solid)]
    [InlineData(0, 8, WorldTileFlags.Solid)]
    [InlineData(16, 8, WorldTileFlags.Empty)]
    [InlineData(16, 8, WorldTileFlags.Hazard)]
    public void A_query_that_cannot_hit_always_misses(int width, int height, WorldTileFlags flags) =>
        Assert.True(SdkAabbQueryPlan.Create(WorldBox(width, height, flags), Limited, [SolidWorld]).AlwaysMisses);

    // A program that activates worlds reads whichever is active: a flag only one of them carries can hit.
    [Fact]
    public void A_flag_only_one_activatable_world_carries_can_hit()
    {
        var worlds = new[] { new SdkCollisionWorld("Stage1", 32, 16, WorldTileFlags.Empty), new SdkCollisionWorld("Stage2", 32, 16, WorldTileFlags.Platform) };

        Assert.False(SdkAabbQueryPlan.Create(WorldBox(8, 8, WorldTileFlags.Platform), Limited, worlds).AlwaysMisses);
        Assert.True(SdkAabbQueryPlan.Create(WorldBox(8, 8, WorldTileFlags.Hazard), Limited, worlds).AlwaysMisses);
    }

    // The world limit holds for every world a Scene.Aabb query may read, before the miss is decided:
    // even a query that cannot hit names the world past it.
    [Fact]
    public void A_world_past_the_targets_limit_is_rejected_and_named()
    {
        var worlds = new[] { new SdkCollisionWorld("Stage1", 32, 16, WorldTileFlags.Solid), new SdkCollisionWorld("Stage2", 300, 2, WorldTileFlags.Empty) };

        var error = Refused(() => SdkAabbQueryPlan.Create(WorldBox(8, 0, WorldTileFlags.Solid), Limited, worlds));

        Assert.Equal(
            "Target 'gb' Scene.Aabb needs every activatable scene to be no larger than 256 tiles per axis; SceneAsset 'Stage2' is 300x2 tiles.",
            error.Message);
        Assert.Contains(
            "needs a scene no larger than 256 tiles per axis; the scene is 300x2 tiles.",
            Refused(() => SdkAabbQueryPlan.Create(WorldBox(8, 8, WorldTileFlags.Solid), Limited, [new SdkCollisionWorld(null, 300, 2, WorldTileFlags.Solid)])).Message,
            StringComparison.Ordinal);
    }

    // Scene.TileFlagsAt reads byte pixels, so it reaches no tile past 31: a world past a limit above that is no
    // refusal, while a limit it can reach still holds.
    [Fact]
    public void A_query_whose_byte_pixels_cannot_reach_the_limit_reads_a_larger_world()
    {
        var flags = new SdkWorldTileFlagsCall(SdkAabbQuery.DefaultWorldId, 0, 0) { Span = OperationSpan.At };
        var wide = new SdkCollisionWorld(null, 312, 40, WorldTileFlags.Solid);

        Assert.Equal(31, SdkAabbQuery.Of(flags).FarthestTile);
        Assert.False(SdkAabbQueryPlan.Create(flags, Limited, [wide]).AlwaysMisses);
        Assert.Contains(
            "Scene.TileFlagsAt needs a scene no larger than 31 tiles per axis; the scene is 32x16 tiles.",
            Refused(() => SdkAabbQueryPlan.Create(flags, Limited with { WorldTileLimit = 31 }, [SolidWorld])).Message,
            StringComparison.Ordinal);
    }

    // The limit is the target's, and a camera query, which counts its columns from the camera's, holds only a
    // world's height to it.
    [Fact]
    public void A_target_without_a_world_limit_reads_any_world()
    {
        var wide = new SdkCollisionWorld(null, 600, 28, WorldTileFlags.Solid);

        Assert.False(SdkAabbQueryPlan.Create(WorldBox(8, 8, WorldTileFlags.Solid), Unlimited, [wide]).AlwaysMisses);
        Assert.False(SdkAabbQueryPlan.Create(CameraBox(0, new SdkAabbExtent.Constant(8), WorldTileFlags.Solid), Limited, [wide]).AlwaysMisses);
    }

    // A sprite-wide box at a constant screen X must fit the visible width, checked before the miss:
    // a query for a flag no world carries is rejected the same.
    [Theory]
    [InlineData(WorldTileFlags.Solid)]
    [InlineData(WorldTileFlags.Hazard)]
    public void A_camera_box_past_the_visible_width_is_rejected_before_the_miss(WorldTileFlags flags)
    {
        var hero = new SdkAabbExtent.SpriteWidth("Hero");

        Assert.False(SdkAabbQueryPlan.Create(CameraBox(144, hero, WorldTileFlags.Solid), Limited, [SolidWorld]).AlwaysMisses);
        var error = Refused(() => SdkAabbQueryPlan.Create(CameraBox(145, hero, flags), Limited, [SolidWorld]));
        Assert.Equal("Target 'gb' Camera.Aabb screen span must fit within the visible width of 160 pixels.", error.Message);
    }

    [Fact]
    public void A_query_needs_the_default_world_and_a_world_to_read()
    {
        Assert.Equal(
            "Target 'gb' Scene.Aabb reads the default scene only, not scene 'Other'.",
            Refused(() => SdkAabbQueryPlan.Create(WorldBox(8, 8, WorldTileFlags.Solid, "Other"), Limited, [SolidWorld])).Message);
        Assert.Contains(
            "needs a scene with collision flags",
            Refused(() => SdkAabbQueryPlan.Create(WorldBox(8, 8, WorldTileFlags.Solid), Limited, [])).Message,
            StringComparison.Ordinal);
    }

    // A query that may hit fits the target's probes: a box no larger than its largest. One that always misses reads
    // no tile, so the limit does not hold it.
    [Theory]
    [InlineData(8, WorldTileFlags.Solid)]
    [InlineData(300, WorldTileFlags.Platform)]
    public void A_query_that_may_hit_fits_the_targets_probes(int height, WorldTileFlags flags) =>
        SdkAabbQueryPlan.Create(CameraBox(0, new SdkAabbExtent.Constant(8), flags, height), ProbeLimited, [SolidWorld]);

    [Fact]
    public void A_query_that_may_hit_past_the_targets_probes_is_refused()
    {
        var error = Refused(() => SdkAabbQueryPlan.Create(CameraBox(0, new SdkAabbExtent.Constant(8), WorldTileFlags.Solid, 300), ProbeLimited, [SolidWorld]));

        Assert.Equal("Target 'gb' Camera.Aabb probes boxes at most 256 pixels wide and tall, not 8x300; use a smaller box.", error.Message);
    }

    private static readonly SdkAabbQueryTarget ProbeLimited = Limited with { MaxBoxPixels = 256 };

    [Fact]
    public void Every_box_query_operation_reads_as_its_call_family_origin_and_answer()
    {
        var width = new SdkAabbExtent.Constant(8);
        var queries = new SdkCollisionOperation[]
        {
            new SdkWorldAabbCall("default", Zero, 0, Zero, 0, width, 8, WorldTileFlags.Solid, HitTop: false),
            new SdkWorldAabbCall("default", Zero, 0, Zero, 0, width, 8, WorldTileFlags.Solid, HitTop: true),
            new SdkCameraAabbCall("default", Zero, Zero, 0, width, 8, WorldTileFlags.Solid, HitTop: false),
            new SdkCameraAabbCall("default", Zero, Zero, 0, width, 8, WorldTileFlags.Solid, HitTop: true),
        }.Select(SdkAabbQuery.Of).Select(query => (query.Call, query.Origin, query.Answer, query.NoHit, HasScreenX: query.ConstantScreenX is not null));

        Assert.Equal(
            [
                ("Scene.Aabb", SdkAabbQueryOrigin.World, SdkAabbAnswer.Hit, 0, false),
                ("Scene.Aabb", SdkAabbQueryOrigin.World, SdkAabbAnswer.WorldTop, 0xFFFF, false),
                ("Camera.Aabb", SdkAabbQueryOrigin.Camera, SdkAabbAnswer.Hit, 0, true),
                ("Camera.Aabb", SdkAabbQueryOrigin.Camera, SdkAabbAnswer.WorldTop, 0xFFFF, true),
            ],
            queries);
    }

    // A world box reads world columns and rows. A camera box counts its column from the camera's, and reads the world
    // row under its world Y, counted from the camera's row in a world that repeats vertically.
    [Theory]
    [InlineData(SdkAabbQueryOrigin.World, false, SdkAabbColumns.World, SdkAabbRows.World)]
    [InlineData(SdkAabbQueryOrigin.World, true, SdkAabbColumns.World, SdkAabbRows.World)]
    [InlineData(SdkAabbQueryOrigin.Camera, false, SdkAabbColumns.Camera, SdkAabbRows.World)]
    [InlineData(SdkAabbQueryOrigin.Camera, true, SdkAabbColumns.Camera, SdkAabbRows.Camera)]
    public void A_query_finds_its_columns_and_rows_by_its_origin_and_the_world(
        SdkAabbQueryOrigin origin,
        bool repeatsVertically,
        SdkAabbColumns columns,
        SdkAabbRows rows)
    {
        var target = Limited with { RepeatsVertically = repeatsVertically };

        var plan = SdkAabbQueryPlan.Create(BoxFrom(origin), target, [SolidWorld]);

        Assert.Equal((columns, rows), (plan.Query.Columns, plan.Rows));
    }

    // A pixel's tile is the pixel shifted right by three, read as an unsigned word: a pixel left of or above the
    // world, or past its last tile or the target's limit, has none, the same on every target.
    [Theory]
    [InlineData(false, 16, 7, 0)]
    [InlineData(false, 16, 8, 1)]
    [InlineData(false, 16, 127, 15)]
    [InlineData(false, 16, 128, null)]
    [InlineData(false, 16, -1, null)]
    [InlineData(false, 16, -2048, null)]
    [InlineData(false, 8192, -1, 8191)]
    [InlineData(false, 300, 2080, 260)]
    [InlineData(true, 300, 2047, 255)]
    [InlineData(true, 300, 2080, null)]
    public void A_world_pixel_has_the_tile_under_it_or_none(bool limited, int worldTiles, int pixel, int? tile)
    {
        var tiles = SdkAabbQueryPlan.Create(BoxFrom(SdkAabbQueryOrigin.Camera), limited ? Limited : Unlimited, [SolidWorld]).WorldTiles;

        Assert.Equal(tile, tiles.TileAt(pixel, worldTiles));
    }

    // A target compares a tile with the world's end only in a world that ends before its limit: a world of the
    // limit's tiles ends where the limit does, so a target that compared it with its end would compare with
    // a tile it cannot hold. A target without a limit always compares.
    [Fact]
    public void Only_a_world_that_ends_before_the_targets_limit_is_compared_with_its_end()
    {
        var limited = SdkAabbQueryPlan.Create(BoxFrom(SdkAabbQueryOrigin.World), Limited, [SolidWorld]).WorldTiles;
        var unlimited = SdkAabbQueryPlan.Create(BoxFrom(SdkAabbQueryOrigin.World), Unlimited, [SolidWorld]).WorldTiles;

        Assert.Equal((true, false, true), (limited.EndsBeforeLimit(255), limited.EndsBeforeLimit(256), unlimited.EndsBeforeLimit(600)));
    }

    // A query reads whichever world is active: no tile lies past the largest size an active world has, and where the
    // worlds differ in size the target bounds a tile by the active world's own.
    [Fact]
    public void A_query_bounds_its_tiles_by_the_active_world()
    {
        SdkAabbActiveWorld Of(params SdkCollisionWorld[] worlds) => SdkAabbQueryPlan.Create(BoxFrom(SdkAabbQueryOrigin.Camera), Limited, worlds).ActiveWorld;
        var shared = Of(SolidWorld, SolidWorld with { Name = "Other" });
        var differ = Of(new SdkCollisionWorld("Small", 16, 20, WorldTileFlags.Solid), new SdkCollisionWorld("Large", 24, 10, WorldTileFlags.Solid));
        var oneWidth = Of(new SdkCollisionWorld("Short", 24, 10, WorldTileFlags.Solid), new SdkCollisionWorld("Tall", 24, 20, WorldTileFlags.Solid));

        Assert.Equal((32, 16, false), (shared.Width, shared.Height, shared.SizeVaries));
        Assert.Equal((24, 20, true), (differ.Width, differ.Height, differ.SizeVaries));
        Assert.Equal((24, 20, true), (oneWidth.Width, oneWidth.Height, oneWidth.SizeVaries));
    }

    // A camera query over a world that repeats vertically counts its row from the camera's top row, which counts round
    // the world's height or the rows the target's background repeats it down; a world that does not repeat has none.
    [Theory]
    [InlineData(false, 60, null, null, null)]
    [InlineData(true, null, 10, 10, 4095 + 9 + 4100)]
    [InlineData(true, 60, 10, 60, 4095 + 59 + 4100)]
    public void A_repeating_world_counts_its_rows_round_the_camera_rows(bool repeats, int? cameraRowCycle, int? height, int? cameraRows, int? maximum)
    {
        var target = Limited with { RepeatsVertically = repeats, CameraRowCycle = cameraRowCycle };

        var rows = SdkAabbQueryPlan.Create(BoxFrom(SdkAabbQueryOrigin.Camera), target, [SolidWorld with { Height = 10 }]).ActiveWorld.RepeatingRows;

        Assert.Equal((height, cameraRows, maximum), (rows?.Height, rows?.CameraRows, rows?.Maximum));
    }

    private static SdkCollisionOperation BoxFrom(SdkAabbQueryOrigin origin) => origin == SdkAabbQueryOrigin.World
        ? WorldBox(8, 8, WorldTileFlags.Solid)
        : CameraBox(0, new SdkAabbExtent.Constant(8), WorldTileFlags.Solid);

    // Every query and its SetTile guard read one box coordinate description: origin, horizontal wrap mode, and rows.
    [Theory]
    [InlineData(SdkAabbQueryOrigin.World, SdkAabbHorizontalRepeat.ShowOnce, false, SdkAabbColumnWrap.Bounded, SdkAabbRows.World)]
    [InlineData(SdkAabbQueryOrigin.World, SdkAabbHorizontalRepeat.Repeat, true, SdkAabbColumnWrap.Bounded, SdkAabbRows.World)]
    [InlineData(SdkAabbQueryOrigin.World, SdkAabbHorizontalRepeat.PerActiveScene, false, SdkAabbColumnWrap.Bounded, SdkAabbRows.World)]
    [InlineData(SdkAabbQueryOrigin.Camera, SdkAabbHorizontalRepeat.ShowOnce, false, SdkAabbColumnWrap.Bounded, SdkAabbRows.World)]
    [InlineData(SdkAabbQueryOrigin.Camera, SdkAabbHorizontalRepeat.Repeat, false, SdkAabbColumnWrap.CountedRound, SdkAabbRows.World)]
    [InlineData(SdkAabbQueryOrigin.Camera, SdkAabbHorizontalRepeat.PerActiveScene, true, SdkAabbColumnWrap.PerActiveScene, SdkAabbRows.Camera)]
    public void A_query_plan_builds_one_box_coordinate_description_for_both_queries_and_settile_guards(
        SdkAabbQueryOrigin origin,
        SdkAabbHorizontalRepeat horizontalRepeat,
        bool repeatsVertically,
        SdkAabbColumnWrap expectedWrap,
        SdkAabbRows expectedRows)
    {
        var target = Limited with { HorizontalRepeat = horizontalRepeat, RepeatsVertically = repeatsVertically };

        var coordinates = SdkAabbQueryPlan.Create(BoxFrom(origin), target, [SolidWorld]).Coordinates;

        Assert.Equal(new SdkAabbBoxCoordinates(origin, expectedWrap, expectedRows), coordinates);
        Assert.Equal(origin == SdkAabbQueryOrigin.Camera, coordinates.IsCameraRelative);
        Assert.Equal(expectedWrap != SdkAabbColumnWrap.Bounded, coordinates.CountsColumnsRound);
        Assert.Equal(expectedWrap == SdkAabbColumnWrap.PerActiveScene, coordinates.MixesColumnWrap);
    }

    [Theory]
    [InlineData(false, false, SdkAabbHorizontalRepeat.ShowOnce)]
    [InlineData(false, true, SdkAabbHorizontalRepeat.Repeat)]
    [InlineData(true, false, SdkAabbHorizontalRepeat.PerActiveScene)]
    [InlineData(true, true, SdkAabbHorizontalRepeat.PerActiveScene)]
    public void Horizontal_repeat_mode_is_derived_once_from_camera_repeat_flags(
        bool mixesHorizontalRepeat,
        bool repeatsAnySceneHorizontally,
        SdkAabbHorizontalRepeat expected)
    {
        Assert.Equal(expected, SdkAabbQueryPlan.HorizontalRepeatOf(mixesHorizontalRepeat, repeatsAnySceneHorizontally));
    }

    [Fact]
    public void A_world_map_offers_every_flag_its_tiles_carry()
    {
        var map = new WorldMap2D(3, 1, [WorldTileFlags.Empty, WorldTileFlags.Solid, WorldTileFlags.Platform]);

        Assert.Equal(new SdkCollisionWorld("Stage", 3, 1, WorldTileFlags.Solid | WorldTileFlags.Platform), SdkCollisionWorld.Of(map, "Stage"));
    }
}
