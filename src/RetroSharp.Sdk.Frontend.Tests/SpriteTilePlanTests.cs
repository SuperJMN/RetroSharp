namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

// Unified Portable2D sprite tile and residency plan (#4568, roadmap #4565): classifies drawn assets as
// resident/scene/paged (all resident in #4568), places tiles under each target's hardware window and deduplication
// mode (None, Exact, FlipAware), and reports overflow through one ResourceLimitExceeded diagnostic.
public sealed class SpriteTilePlanTests
{
    [Fact]
    public void None_deduplication_preserves_order_and_splits_game_boy_window_past_256()
    {
        var tileA = Solid2bpp(0x80, 0x00);
        var tileB = Solid2bpp(0x80, 0x00); // identical bytes, kept distinct under None
        var target = new SpriteTileTarget(
            Name: "Game Boy",
            TileBytes: 16,
            FirstTile: 7, // odd: aligned up to 8
            MaxTiles: 256,
            Deduplication: SpriteTileDeduplication.None,
            TileAlignment: 2,
            PreferredSplitEnd: 128);

        var plan = SpriteTilePlan.Create(target, [
            new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, Concat(tileA, tileB)),
            new SpriteTileAssetInput("Coin", "Coin", "/art/coin.png", SpriteResidency.Resident, Concat(tileA, tileB)),
        ]);

        Assert.False(plan.UsesSplitWindow);
        Assert.Equal(8, plan.FirstTile);
        Assert.Equal(4, plan.PeakTileCount);
        Assert.Equal(64, plan.ResidentTileData.Length);
        Assert.Equal(new[] { 8, 9 }, plan.Asset("Hero").Tiles.Select(tile => tile.TileIndex).ToArray());
        Assert.Equal(new[] { 10, 11 }, plan.Asset("Coin").Tiles.Select(tile => tile.TileIndex).ToArray());
        Assert.Equal(SpriteResidency.Resident, plan.Asset("Hero").Residency);

        // Rebasing past 256 switches to the split window ending at PreferredSplitEnd (128): 4 tiles -> 124..127.
        var split = plan.Rebase(254);
        Assert.True(split.UsesSplitWindow);
        Assert.Equal(124, split.FirstTile);
        Assert.Equal(new[] { 124, 125 }, split.Asset("Hero").Tiles.Select(tile => tile.TileIndex).ToArray());
        Assert.Equal(new[] { 126, 127 }, split.Asset("Coin").Tiles.Select(tile => tile.TileIndex).ToArray());

        // More than 128 tiles under a split starts at tile 0.
        var large = SpriteTilePlan.Create(target with { FirstTile = 120 }, [
            new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, new byte[150 * 16]),
        ]);
        Assert.True(large.UsesSplitWindow);
        Assert.Equal(0, large.FirstTile);
        Assert.Equal(150, large.PeakTileCount);
    }

    // An 8x16 piece shows a pair of tiles, so a target aligned to two shares whole pairs: neither half alone, nor the
    // same tiles the other way round.
    [Fact]
    public void Exact_deduplication_shares_as_many_tiles_together_as_the_target_aligns()
    {
        var a = Solid2bpp(0x80, 0x00);
        var b = Solid2bpp(0x40, 0x00);
        var c = Solid2bpp(0x20, 0x00);
        var target = new SpriteTileTarget("Game Boy", TileBytes: 16, FirstTile: 6, MaxTiles: 256, SpriteTileDeduplication.Exact, TileAlignment: 2);

        var plan = SpriteTilePlan.Create(
            target,
            [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, Concat(a, b, b, a, a, b)),
                new SpriteTileAssetInput("Foe", "Foe", "/art/foe.png", SpriteResidency.Scene, Concat(c, a, b, a, c, b), ["A"]),
                new SpriteTileAssetInput("Bat", "Bat", "/art/bat.png", SpriteResidency.Scene, Concat(c, b), ["A", "B"]),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["A", "B"]);

        Assert.Equal([6, 7, 8, 9, 6, 7], plan.Asset("Hero").Tiles.Select(tile => tile.TileIndex));
        Assert.Equal([12, 13, 8, 9, 10, 11], plan.Asset("Foe").Tiles.Select(tile => tile.TileIndex));
        Assert.Equal([10, 11], plan.Asset("Bat").Tiles.Select(tile => tile.TileIndex));
        Assert.Equal(Concat(a, b, b, a), plan.ResidentTileData);
        Assert.Equal(Concat(c, b, c, a), plan.Scenes["A"].TileData);
        Assert.Equal(Concat(c, b), plan.Scenes["B"].TileData);
        Assert.Equal((4, 2, 2), (plan.Asset("Hero").UniqueTilesAdded, plan.Asset("Foe").UniqueTilesAdded, plan.Asset("Bat").UniqueTilesAdded));
        Assert.Equal(8, plan.PeakTileCount);
    }

    [Fact]
    public void Exact_deduplication_shares_identical_tiles_across_assets()
    {
        var tileA = Tile4bpp(0x11);
        var tileB = Tile4bpp(0x22);
        var tileC = Tile4bpp(0x33);
        var target = new SpriteTileTarget(
            Name: "sms",
            TileBytes: 32,
            FirstTile: 0,
            MaxTiles: 512,
            Deduplication: SpriteTileDeduplication.Exact);

        var plan = SpriteTilePlan.Create(target, [
            new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, Concat(tileA, tileB)),
            new SpriteTileAssetInput("Clone", "Clone", "/art/clone.png", SpriteResidency.Resident, Concat(tileB, tileC, tileA)),
        ]);

        Assert.Equal(0, plan.FirstTile);
        Assert.Equal(3, plan.PeakTileCount);
        Assert.Equal(3 * 32, plan.ResidentTileData.Length);
        Assert.Equal(2, plan.Asset("Hero").UniqueTilesAdded);
        Assert.Equal(1, plan.Asset("Clone").UniqueTilesAdded);
        Assert.Equal(new[] { 0, 1 }, plan.Asset("Hero").Tiles.Select(tile => tile.TileIndex).ToArray());
        Assert.Equal(new[] { 1, 2, 0 }, plan.Asset("Clone").Tiles.Select(tile => tile.TileIndex).ToArray());
        Assert.All(plan.Asset("Clone").Tiles, tile => Assert.Equal(SpriteTransform.None, tile.Flip));
    }

    [Fact]
    public void Flip_aware_deduplication_shares_exact_and_mirrored_tiles_across_assets_with_correct_flips()
    {
        // Asymmetric 8x8 tile: single pixel at (col=0, row=0) in plane 0 (0x80) and (col=1, row=1) in plane 1 (0x40).
        var baseTile = new byte[16];
        baseTile[0] = 0x80;
        baseTile[8 + 1] = 0x40;
        var flipX = FlipNes2bpp(baseTile, SpriteTransform.FlipX);
        var flipY = FlipNes2bpp(baseTile, SpriteTransform.FlipY);
        var flipXY = FlipNes2bpp(baseTile, SpriteTransform.FlipX | SpriteTransform.FlipY);
        var symmetric = new byte[16];
        symmetric[0] = 0x81;
        symmetric[7] = 0x81;

        var target = new SpriteTileTarget(
            Name: "NES",
            TileBytes: 16,
            FirstTile: 6,
            MaxTiles: 256,
            Deduplication: SpriteTileDeduplication.FlipAware,
            TransformTile: FlipNes2bpp);

        var plan = SpriteTilePlan.Create(target, [
            new SpriteTileAssetInput("Left", "Left", "/art/left.png", SpriteResidency.Resident, Concat(baseTile, symmetric)),
            new SpriteTileAssetInput("Right", "Right", "/art/right.png", SpriteResidency.Resident, Concat(flipX, flipY, flipXY, symmetric)),
        ]);

        Assert.Equal(6, plan.FirstTile);
        Assert.Equal(2, plan.PeakTileCount);
        Assert.Equal(2, plan.Asset("Left").UniqueTilesAdded);
        Assert.Equal(0, plan.Asset("Right").UniqueTilesAdded);
        Assert.Equal(
            [new PlacedSpriteTile(6, SpriteTransform.None), new PlacedSpriteTile(7, SpriteTransform.None)],
            plan.Asset("Left").Tiles);
        Assert.Equal(
            [
                new PlacedSpriteTile(6, SpriteTransform.FlipX),
                new PlacedSpriteTile(6, SpriteTransform.FlipY),
                new PlacedSpriteTile(6, SpriteTransform.FlipX | SpriteTransform.FlipY),
                new PlacedSpriteTile(7, SpriteTransform.None),
            ],
            plan.Asset("Right").Tiles);
    }

    [Fact]
    public void Overflow_throws_resource_limit_diagnostic_naming_target_limit_and_assets()
    {
        var tilesA = Distinct2bppTiles(seed: 0, count: 140);
        var tilesB = Distinct2bppTiles(seed: 140, count: 120);
        var target = new SpriteTileTarget(
            Name: "NES",
            TileBytes: 16,
            FirstTile: 6,
            MaxTiles: 256,
            Deduplication: SpriteTileDeduplication.FlipAware,
            TransformTile: FlipNes2bpp,
            WindowDescription: "the 256-tile sprite pattern table");

        var exception = DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(target, [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, tilesA),
                new SpriteTileAssetInput("Boss", "Boss", "/art/boss.png", SpriteResidency.Resident, tilesB),
            ]),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/boss.png");

        Assert.Contains("NES", exception.Message, StringComparison.Ordinal);
        Assert.Contains("260", exception.Message, StringComparison.Ordinal);
        Assert.Contains("250", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'Hero'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'Boss'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Placed_tiles_may_place_at_or_above_checks_none_constants_and_every()
    {
        Assert.False(TilemapPlacedTiles.None.MayPlaceAtOrAbove(6));
        Assert.False(TilemapPlacedTiles.Of(new Dictionary<int, SourceSpan> { [0] = default, [1] = default, [5] = default }, default).MayPlaceAtOrAbove(6));
        Assert.True(TilemapPlacedTiles.Of(new Dictionary<int, SourceSpan> { [1] = default, [6] = default }, default).MayPlaceAtOrAbove(6));
        Assert.True(TilemapPlacedTiles.All(default, default).MayPlaceAtOrAbove(6));
    }

    [Fact]
    public void Build_report_computes_per_scene_resident_and_scene_tiles_room_left_and_palettes()
    {
        var tileA = Tile4bpp(0x11);
        var tileB = Tile4bpp(0x22);
        var tileC = Tile4bpp(0x33);
        var tileD = Tile4bpp(0x44);
        var target = new SpriteTileTarget("sms", TileBytes: 32, FirstTile: 0, MaxTiles: 512, Deduplication: SpriteTileDeduplication.Exact);
        var doc = new SourceFile("/game/main.rcs", "void Main() {\n  Sprite.Draw(Hero, 0, 0, 0);\n}\n");
        var heroDraw = new SpriteResidentDraw(new SourceSpan(doc, 16, 25), "Game.Draw");

        var residency = new SpriteResidencyPlan(
            ["World", "Lair", "Vault"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["World"] = "World", ["Lair"] = "Lair", ["Vault"] = "Vault" },
            new Dictionary<string, SpriteAssetResidency>(StringComparer.Ordinal)
            {
                ["Hero"] = new("Hero", SpriteResidency.Resident, [], [heroDraw]),
                ["Slime"] = new("Slime", SpriteResidency.Scene, ["World"], []),
                ["Boss"] = new("Boss", SpriteResidency.Scene, ["Lair"], []),
            },
            new Dictionary<Sdk2DCallSite, SpriteSceneDrawGuard>());

        var plan = SpriteTilePlan.Create(target, [
            new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, Concat(tileA, tileB), [], [heroDraw]),
            // Slime shares tileB with resident Hero -> adds only 1 unique scene tile (tileC).
            new SpriteTileAssetInput("Slime", "Slime", "/art/slime.png", SpriteResidency.Scene, Concat(tileB, tileC), ["World"], []),
            new SpriteTileAssetInput("Boss", "Boss", "/art/boss.png", SpriteResidency.Scene, Concat(tileC, tileD), ["Lair"], []),
        ], hasMultipleScenes: true, declaredScenes: residency.DeclaredScenes);

        var report = plan.BuildReport(residency, windowTiles: 192, paletteCapacity: 15, (_, active) => active.Count * 2);

        Assert.NotNull(report);
        Assert.Equal(192, report.WindowTiles);
        Assert.Equal(2, report.ResidentTiles);
        Assert.Equal(0, report.PagedBufferTiles);
        Assert.Equal(5, report.TotalTiles);

        var heroEntry = Assert.Single(report.Assets, a => a.Name == "Hero");
        Assert.Equal("resident", heroEntry.Residency);
        Assert.Equal(["main.rcs:2 (Game.Draw)"], heroEntry.KeptResidentBy);
        Assert.Null(heroEntry.Scenes);

        var slimeEntry = Assert.Single(report.Assets, a => a.Name == "Slime");
        Assert.Equal("scene", slimeEntry.Residency);
        Assert.Equal(["World"], slimeEntry.Scenes);
        Assert.Null(slimeEntry.KeptResidentBy);

        Assert.Equal(3, report.Scenes.Count);
        var world = report.Scenes[0];
        Assert.Equal("World", world.Scene);
        Assert.Equal(2, world.ResidentTiles);
        Assert.Equal(1, world.SceneTiles);
        Assert.Equal(0, world.PagedBufferTiles);
        Assert.Equal(189, world.RoomLeft);
        Assert.Equal(4, world.PaletteEntries);
        Assert.Equal(15, world.PaletteCapacity);
        Assert.Equal(["Slime"], world.SceneAssets);

        var lair = report.Scenes[1];
        Assert.Equal("Lair", lair.Scene);
        Assert.Equal(2, lair.SceneTiles);
        Assert.Equal(188, lair.RoomLeft);
        Assert.Equal(["Boss"], lair.SceneAssets);

        var vault = report.Scenes[2];
        Assert.Equal("Vault", vault.Scene);
        Assert.Equal(0, vault.SceneTiles);
        Assert.Equal(190, vault.RoomLeft);
        Assert.Empty(vault.SceneAssets);
    }

    [Fact]
    public void Resident_overflow_names_largest_resident_assets_draws_and_hints_scene_is_active_when_multi_scene()
    {
        var target = new SpriteTileTarget("NES", TileBytes: 16, FirstTile: 6, MaxTiles: 256, Deduplication: SpriteTileDeduplication.FlipAware, TransformTile: FlipNes2bpp);
        var doc = new SourceFile("/game/main.rcs", "line1\nline2\nline3\n");
        var smallDraw = new SpriteResidentDraw(new SourceSpan(doc, 0, 5), "Hud.Draw");
        var bigDraw = new SpriteResidentDraw(new SourceSpan(doc, 6, 5), "World.Draw");
        var hugeDraw = new SpriteResidentDraw(new SourceSpan(doc, 12, 5), "Boss.Draw");

        SpriteTileAssetInput[] inputs =
        [
            new("Small", "Small", "/art/small.png", SpriteResidency.Resident, Distinct2bppTiles(0, 10), [], [smallDraw]),
            new("Big", "Big", "/art/big.png", SpriteResidency.Resident, Distinct2bppTiles(10, 120), [], [bigDraw]),
            new("Huge", "Huge", "/art/huge.png", SpriteResidency.Resident, Distinct2bppTiles(130, 140), [], [hugeDraw]),
        ];

        var multiScene = DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(target, inputs, hasMultipleScenes: true),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/huge.png");

        Assert.Contains("Largest resident assets:", multiScene.Message, StringComparison.Ordinal);
        Assert.Contains("'Huge' (140 tiles, kept resident by main.rcs:3 (Boss.Draw))", multiScene.Message, StringComparison.Ordinal);
        Assert.Contains("'Big' (120 tiles, kept resident by main.rcs:2 (World.Draw))", multiScene.Message, StringComparison.Ordinal);
        Assert.Contains("Scene.IsActive(...)", multiScene.Message, StringComparison.Ordinal);
        // Huge must appear before Big (sorted descending by tile count).
        Assert.True(
            multiScene.Message.IndexOf("'Huge' (140", StringComparison.Ordinal) < multiScene.Message.IndexOf("'Big' (120", StringComparison.Ordinal));

        var singleScene = DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(target, inputs, hasMultipleScenes: false),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/huge.png");

        Assert.Contains("Largest resident assets:", singleScene.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Scene.IsActive", singleScene.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Per_scene_overlapping_placement_packs_scenes_above_resident_and_keeps_shared_multi_scene_assets_aligned()
    {
        // 3 scenes: World has Slime (60 tiles) + Bat (20 tiles); Dungeon has Bat (20 tiles) + Knight (60 tiles);
        // Lair has Boss (80 tiles). Resident Hero has 40 tiles. Total = 260 > 192, but peak = 40 + 80 = 120 <= 192!
        var hero = Distinct4bppTiles(seed: 1, count: 40);
        var slime = Distinct4bppTiles(seed: 100, count: 60);
        var bat = Distinct4bppTiles(seed: 200, count: 20);
        var knight = Distinct4bppTiles(seed: 300, count: 60);
        var boss = Distinct4bppTiles(seed: 400, count: 80);
        var target = new SpriteTileTarget(
            Name: "sms",
            TileBytes: 32,
            FirstTile: 0,
            MaxTiles: 192,
            Deduplication: SpriteTileDeduplication.Exact,
            SceneGapTiles: 16);

        var plan = SpriteTilePlan.Create(
            target,
            [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, hero),
                new SpriteTileAssetInput("Slime", "Slime", "/art/slime.png", SpriteResidency.Scene, slime, ["World"]),
                new SpriteTileAssetInput("Bat", "Bat", "/art/bat.png", SpriteResidency.Scene, bat, ["World", "Dungeon"]),
                new SpriteTileAssetInput("Knight", "Knight", "/art/knight.png", SpriteResidency.Scene, knight, ["Dungeon"]),
                new SpriteTileAssetInput("Boss", "Boss", "/art/boss.png", SpriteResidency.Scene, boss, ["Lair"]),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["World", "Dungeon", "Lair", "Empty"]);

        Assert.True(plan.HasSceneSets);
        Assert.Equal(40, plan.ResidentTileCount);
        Assert.Equal(56, plan.SceneWindowFirstTile); // 40 resident + 16 HUD gap
        Assert.Equal(120, plan.PeakTileCount); // 40 resident + 80 peak scene
        Assert.Equal(80, plan.Scenes["World"].TileCount);
        Assert.Equal(80, plan.Scenes["Dungeon"].TileCount);
        Assert.Equal(80, plan.Scenes["Lair"].TileCount);
        Assert.Equal(0, plan.Scenes["Empty"].TileCount);
        Assert.Empty(plan.Scenes["Empty"].TileData);

        // Bat sits at the same indices in both World and Dungeon blobs.
        var batPlacement = plan.Asset("Bat");
        Assert.Equal(56, batPlacement.FirstTile);
        var worldBlob = plan.Scenes["World"].TileData;
        var dungeonBlob = plan.Scenes["Dungeon"].TileData;
        for (var i = 0; i < 20; i++)
        {
            var rel = batPlacement.Tiles[i].TileIndex - plan.SceneWindowFirstTile;
            var expected = bat.AsSpan(i * 32, 32);
            Assert.True(worldBlob.AsSpan(rel * 32, 32).SequenceEqual(expected));
            Assert.True(dungeonBlob.AsSpan(rel * 32, 32).SequenceEqual(expected));
        }
    }

    [Fact]
    public void Per_scene_nes_r0_r1_enforces_resident_and_scene_windows_and_deduplicates_scene_tiles_against_resident_and_flips()
    {
        var baseTile = new byte[16];
        baseTile[0] = 0x80;
        baseTile[8 + 1] = 0x40;
        var flipX = FlipNes2bpp(baseTile, SpriteTransform.FlipX);
        var sceneOnlyA = Distinct2bppTiles(seed: 10, count: 100);
        var sceneOnlyB = Distinct2bppTiles(seed: 200, count: 100);
        var target = new SpriteTileTarget(
            Name: "NES",
            TileBytes: 16,
            FirstTile: 6,
            MaxTiles: 256,
            Deduplication: SpriteTileDeduplication.FlipAware,
            TransformTile: FlipNes2bpp,
            ResidentMaxTiles: 128,
            SceneFirstTile: 128,
            SceneWindowDescription: "the 128-tile scene sprite window (MMC3 R1)");

        var plan = SpriteTilePlan.Create(
            target,
            [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, baseTile),
                new SpriteTileAssetInput("FoeA", "FoeA", "/art/foe_a.png", SpriteResidency.Scene, Concat(flipX, sceneOnlyA), ["RoomA"]),
                new SpriteTileAssetInput("FoeB", "FoeB", "/art/foe_b.png", SpriteResidency.Scene, sceneOnlyB, ["RoomB"]),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["RoomA", "RoomB"]);

        Assert.Equal(6, plan.FirstTile);
        Assert.Equal(1, plan.ResidentTileCount);
        Assert.Equal(128, plan.SceneWindowFirstTile);
        // FoeA's first tile matches resident Hero tile 6 under FlipX, so RoomA adds only 100 scene tiles (not 101).
        Assert.Equal(new PlacedSpriteTile(6, SpriteTransform.FlipX), plan.Asset("FoeA").Tiles[0]);
        Assert.Equal(128, plan.Asset("FoeA").Tiles[1].TileIndex);
        Assert.Equal(100, plan.Scenes["RoomA"].TileCount);
        Assert.Equal(100, plan.Scenes["RoomB"].TileCount);
        Assert.Equal(2, plan.DistinctSceneSets.Count);
        Assert.Equal(0, plan.Scenes["RoomA"].SetIndex);
        Assert.Equal(1, plan.Scenes["RoomB"].SetIndex);

        // Resident tiles beyond R0's 122-tile ceiling spill into the opening slots of every scene's R1 bank (#4570).
        var bigResident = Distinct2bppTiles(seed: 1, count: 130);
        var spilled = SpriteTilePlan.Create(
            target,
            [
                new SpriteTileAssetInput("Big", "Big", "/art/big.png", SpriteResidency.Resident, bigResident),
                new SpriteTileAssetInput("FoeA", "FoeA", "/art/foe_a.png", SpriteResidency.Scene, Distinct2bppTiles(seed: 500, count: 8), ["RoomA"]),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["RoomA", "RoomB"]);
        Assert.Equal(122, spilled.ResidentTileCount);
        Assert.Equal(128, spilled.Asset("Big").Tiles[122].TileIndex);
        Assert.Equal(135, spilled.Asset("Big").Tiles[129].TileIndex);
        Assert.Equal(136, spilled.Asset("FoeA").Tiles[0].TileIndex);
        Assert.Equal(16, spilled.Scenes["RoomA"].TileCount); // 8 spilled resident + 8 FoeA
        Assert.Equal(8, spilled.Scenes["RoomB"].TileCount);  // 8 spilled resident carried into empty RoomB too
        Assert.Equal(138, spilled.PeakTileCount);

        // Overflowing R1 reports the human-readable scene display name, never the canonical symbol.
        var ex = DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(
                target,
                [
                    new SpriteTileAssetInput("Big", "Big", "/art/big.png", SpriteResidency.Resident, Distinct2bppTiles(seed: 1, count: 245)),
                    new SpriteTileAssetInput("FoeA", "FoeA", "/art/foe_a.png", SpriteResidency.Scene, Distinct2bppTiles(seed: 500, count: 10), ["__rs_sym_room_a"]),
                ],
                hasMultipleScenes: true,
                declaredScenes: ["__rs_sym_room_a", "__rs_sym_room_b"],
                sceneDisplayNames: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["__rs_sym_room_a"] = "RoomA",
                    ["__rs_sym_room_b"] = "RoomB",
                }),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/foe_a.png");
        Assert.Contains("in scene 'RoomA'", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("__rs_sym_", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Per_scene_game_boy_keeps_split_window_headroom_based_on_peak_scene_tiles_and_rebases_cleanly()
    {
        var hero = new byte[40 * 16];
        var foesA = new byte[60 * 16];
        var foesB = new byte[60 * 16];
        var foesC = new byte[60 * 16];
        // Total = 220 > 128, but peak = 40 + 60 = 100 <= 128 -> split window ends at 128 with 0 BG tiles lost!
        var target = new SpriteTileTarget(
            Name: "Game Boy",
            TileBytes: 16,
            FirstTile: 200,
            MaxTiles: 256,
            Deduplication: SpriteTileDeduplication.None,
            TileAlignment: 2,
            PreferredSplitEnd: 128);

        var plan = SpriteTilePlan.Create(
            target,
            [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, hero),
                new SpriteTileAssetInput("FoesA", "FoesA", "/art/a.png", SpriteResidency.Scene, foesA, ["A"]),
                new SpriteTileAssetInput("FoesB", "FoesB", "/art/b.png", SpriteResidency.Scene, foesB, ["B"]),
                new SpriteTileAssetInput("FoesC", "FoesC", "/art/c.png", SpriteResidency.Scene, foesC, ["C"]),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["A", "B", "C"]);

        Assert.True(plan.UsesSplitWindow);
        Assert.Equal(28, plan.FirstTile); // 128 - 100 = 28
        Assert.Equal(68, plan.SceneWindowFirstTile); // 28 + 40 = 68
        Assert.Equal(100, plan.PeakTileCount);
        Assert.Equal(68, plan.Scenes["A"].FirstTile);
        Assert.Equal(60, plan.Scenes["A"].TileCount);
        Assert.Equal(68, plan.Asset("FoesA").FirstTile);
        Assert.Equal(68, plan.Asset("FoesB").FirstTile);
        Assert.Equal(68, plan.Asset("FoesC").FirstTile);

        // Rebasing to combined window (FirstTile = 20, 20 + 100 <= 256) shifts both resident and scene placements.
        var combined = plan.Rebase(20);
        Assert.False(combined.UsesSplitWindow);
        Assert.Equal(20, combined.FirstTile);
        Assert.Equal(60, combined.SceneWindowFirstTile);
        Assert.Equal(60, combined.Scenes["A"].FirstTile);
        Assert.Equal(60, combined.Asset("FoesB").FirstTile);
    }

    [Fact]
    public void Per_scene_tile_data_by_scene_allows_different_palette_encodings_for_shared_multi_scene_asset()
    {
        var heroTile = Tile4bpp(0x11);
        var batRoomA = Tile4bpp(0x44);
        var batRoomB = Tile4bpp(0x66);
        var target = new SpriteTileTarget("sms", TileBytes: 32, FirstTile: 0, MaxTiles: 192, Deduplication: SpriteTileDeduplication.Exact);

        var plan = SpriteTilePlan.Create(
            target,
            [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, heroTile),
                new SpriteTileAssetInput(
                    "Bat",
                    "Bat",
                    "/art/bat.png",
                    SpriteResidency.Scene,
                    batRoomA,
                    Scenes: ["RoomA", "RoomB"],
                    TileDataByScene: new Dictionary<string, byte[]>(StringComparer.Ordinal)
                    {
                        ["RoomA"] = batRoomA,
                        ["RoomB"] = batRoomB,
                    }),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["RoomA", "RoomB", "RoomC"]);

        Assert.Equal(1, plan.Asset("Bat").Tiles[0].TileIndex);
        Assert.Equal(batRoomA, plan.Scenes["RoomA"].TileData);
        Assert.Equal(batRoomB, plan.Scenes["RoomB"].TileData);
        Assert.Empty(plan.Scenes["RoomC"].TileData);
    }

    [Fact]
    public void Banked_resident_window_promotes_largest_single_owner_asset_spills_residents_to_r1_first_and_packs_compact_r0_banks()
    {
        var nesPagedTarget = new SpriteTileTarget(
            Name: "NES",
            TileBytes: 16,
            FirstTile: 6,
            MaxTiles: 256,
            Deduplication: SpriteTileDeduplication.FlipAware,
            TileAlignment: 1,
            TransformTile: FlipNes2bpp,
            WindowDescription: "the 256-tile sprite pattern table",
            ResidentMaxTiles: 128,
            SceneFirstTile: 128,
            SceneWindowDescription: "the 128-tile scene sprite window (MMC3 R1)",
            PagingMode: SpritePagingMode.BankedResidentWindow,
            MaxPagedAssets: 1);

        // 1) Program that fits statically does not promote any asset to Paged.
        var smallHeroTiles = Distinct2bppTiles(seed: 0, count: 16);
        var smallPlan = SpriteTilePlan.Create(
            nesPagedTarget,
            [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, smallHeroTiles, FrameSlices: UniformSlices(4, 4)),
            ]);
        Assert.False(smallPlan.HasPagedAssets);
        Assert.Equal(SpriteResidency.Resident, smallPlan.Asset("Hero").Residency);

        // 2) Multi-scene program with 40 resident tiles + 64-frame 16x16 Hero (256 tiles) + 2 scenes (50 tiles each):
        //    R1 has 128 - 50 = 78 free tiles, so all 40 residents spill into R1 (128..167), leaving all 122 R0 slots
        //    free for Hero (floor(122 / 4) = 30 frames/bank -> 3 compact 2 KiB R0 banks).
        var commonTiles = Distinct2bppTiles(seed: 1000, count: 40);
        var heroTiles = Distinct2bppTiles(seed: 0, count: 64 * 4);
        var roomATiles = Distinct2bppTiles(seed: 2000, count: 50);
        var roomBTiles = Distinct2bppTiles(seed: 3000, count: 50);

        var plan = SpriteTilePlan.Create(
            nesPagedTarget,
            [
                new SpriteTileAssetInput("Common", "Common", "/art/common.png", SpriteResidency.Resident, commonTiles),
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, heroTiles, FrameSlices: UniformSlices(64, 4), MaxConcurrentInstances: 1),
                new SpriteTileAssetInput("FoeA", "FoeA", "/art/foea.png", SpriteResidency.Scene, roomATiles, Scenes: ["RoomA"]),
                new SpriteTileAssetInput("FoeB", "FoeB", "/art/foeb.png", SpriteResidency.Scene, roomBTiles, Scenes: ["RoomB"]),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["RoomA", "RoomB"]);

        Assert.True(plan.HasPagedAssets);
        Assert.Equal(SpriteResidency.Paged, plan.Asset("Hero").Residency);
        Assert.Equal(SpriteResidency.Resident, plan.Asset("Common").Residency);
        Assert.Equal(0, plan.ResidentTileCount);
        Assert.Equal(128, plan.Asset("Common").Tiles[0].TileIndex);
        Assert.Equal(167, plan.Asset("Common").Tiles[39].TileIndex);
        var pagedHero = Assert.Single(plan.PagedAssets);
        Assert.Equal("Hero", pagedHero.Symbol);
        Assert.Equal(4, pagedHero.SlotTiles);
        Assert.Equal(64, pagedHero.Frames.Count);
        Assert.Equal(3, pagedHero.Banks.Count);
        for (var f = 0; f < 64; f++)
        {
            var frame = pagedHero.Frames[f];
            var bank = pagedHero.Banks[frame.BankIndex];
            Assert.Equal(4, frame.Tiles.Count);
            for (var t = 0; t < 4; t++)
            {
                var placed = frame.Tiles[t];
                Assert.InRange(placed.TileIndex, 6, 127);
                var expected = heroTiles.AsSpan((f * 4 + t) * 16, 16);
                var stored = bank.TileData.AsSpan((placed.TileIndex - 6) * 16, 16);
                Assert.True(expected.SequenceEqual(stored), $"Frame {f} tile {t} bank payload mismatch.");
            }
        }

        // BuildReport reflects Paged residency, PagedBufferTiles == 4, and includes Hero in activeSymbols for palette counts.
        var residency = new SpriteResidencyPlan(
            ["RoomA", "RoomB"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["RoomA"] = "RoomA", ["RoomB"] = "RoomB" },
            new Dictionary<string, SpriteAssetResidency>(StringComparer.Ordinal),
            new Dictionary<Sdk2DCallSite, SpriteSceneDrawGuard>());
        var seenSymbols = new List<IReadOnlyList<string>>();
        var report = plan.BuildReport(residency, windowTiles: 250, paletteCapacity: 12, (_, symbols) =>
        {
            seenSymbols.Add(symbols);
            return symbols.Count;
        })!;
        Assert.Equal(4, report.PagedBufferTiles);
        Assert.Equal("paged", report.Assets.Single(a => a.Name == "Hero").Residency);
        Assert.Equal(256, report.Assets.Single(a => a.Name == "Hero").Tiles);
        Assert.All(seenSymbols, syms => Assert.Contains("Hero", syms));
        Assert.All(report.Scenes, scene => Assert.Equal(250 - 40 - 50 - 4, scene.RoomLeft));

        // 3) Single-scene 120 resident tiles + 64-frame 16x16 Hero: all 120 residents spill into static R1 (128..247),
        //    so Hero gets all 122 R0 slots -> 3 banks (not 64 banks!).
        var heavyResident = Distinct2bppTiles(seed: 4000, count: 120);
        var singleSceneSpillPlan = SpriteTilePlan.Create(
            nesPagedTarget,
            [
                new SpriteTileAssetInput("Heavy", "Heavy", "/art/heavy.png", SpriteResidency.Resident, heavyResident),
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, Distinct2bppTiles(seed: 5000, count: 64 * 4), FrameSlices: UniformSlices(64, 4), MaxConcurrentInstances: 1),
            ]);
        Assert.True(singleSceneSpillPlan.HasPagedAssets);
        Assert.Equal(0, singleSceneSpillPlan.ResidentTileCount);
        Assert.Equal(120 * 16, singleSceneSpillPlan.ResidentSpillTileData.Length);
        Assert.Equal(128, singleSceneSpillPlan.Asset("Heavy").Tiles[0].TileIndex);
        Assert.Equal(247, singleSceneSpillPlan.Asset("Heavy").Tiles[119].TileIndex);
        Assert.Equal(3, Assert.Single(singleSceneSpillPlan.PagedAssets).Banks.Count);

        // 4) Multi-scene 100 resident tiles + 90 scene tiles + 64-frame 16x16 Hero: R1 fits 38 residents + 90 scene
        //    (128..255), so 62 residents stay in R0 (6..67) repeated in every bank, leaving 60 R0 slots (15 frames/bank -> 5 banks).
        var partialResident = Distinct2bppTiles(seed: 6000, count: 100);
        var heavySceneA = Distinct2bppTiles(seed: 7000, count: 90);
        var heavySceneB = Distinct2bppTiles(seed: 8000, count: 90);
        var splitResidentPlan = SpriteTilePlan.Create(
            nesPagedTarget,
            [
                new SpriteTileAssetInput("Common", "Common", "/art/common.png", SpriteResidency.Resident, partialResident),
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, heroTiles, FrameSlices: UniformSlices(64, 4), MaxConcurrentInstances: 1),
                new SpriteTileAssetInput("FoeA", "FoeA", "/art/foea.png", SpriteResidency.Scene, heavySceneA, Scenes: ["RoomA"]),
                new SpriteTileAssetInput("FoeB", "FoeB", "/art/foeb.png", SpriteResidency.Scene, heavySceneB, Scenes: ["RoomB"]),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["RoomA", "RoomB"]);
        Assert.True(splitResidentPlan.HasPagedAssets);
        Assert.Equal(62, splitResidentPlan.ResidentTileCount);
        var splitPagedHero = Assert.Single(splitResidentPlan.PagedAssets);
        Assert.Equal(5, splitPagedHero.Banks.Count);
        Assert.All(splitPagedHero.Banks, bank =>
        {
            Assert.Equal(6, bank.FirstTile);
            Assert.Equal(partialResident.AsSpan(0, 62 * 16).ToArray(), bank.TileData.AsSpan(0, 62 * 16).ToArray());
        });
        Assert.Equal(128, splitResidentPlan.Asset("Common").Tiles[62].TileIndex);
        Assert.Equal(165, splitResidentPlan.Asset("Common").Tiles[99].TileIndex);

        // 5) Boundary: 120 resident + 128 scene + 4-tile-frame paged Hero exceeds R0+R1 (needs 120 + 4 = 124 > 122 in R0
        //    since R1 is full), so the R0 frame reservation forces 2 residents to spill into R1 and throws ResourceLimitExceeded
        //    rather than silently overflowing a 128-tile R0 bank.
        DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(
                nesPagedTarget,
                [
                    new SpriteTileAssetInput("FullRes", "FullRes", "/art/fullres.png", SpriteResidency.Resident, Distinct2bppTiles(seed: 9000, count: 120)),
                    new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, heroTiles, FrameSlices: UniformSlices(64, 4), MaxConcurrentInstances: 1),
                    new SpriteTileAssetInput("FullSceneA", "FullSceneA", "/art/fsa.png", SpriteResidency.Scene, Distinct2bppTiles(seed: 10000, count: 128), Scenes: ["RoomA"]),
                    new SpriteTileAssetInput("FullSceneB", "FullSceneB", "/art/fsb.png", SpriteResidency.Scene, Distinct2bppTiles(seed: 11000, count: 128), Scenes: ["RoomB"]),
                ],
                hasMultipleScenes: true,
                declaredScenes: ["RoomA", "RoomB"]),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/fsa.png");
    }

    [Fact]
    public void Overflow_reports_multi_instance_draw_and_max_paged_assets_diagnostics()
    {
        var nesPagedTarget = new SpriteTileTarget(
            Name: "NES",
            TileBytes: 16,
            FirstTile: 6,
            MaxTiles: 256,
            Deduplication: SpriteTileDeduplication.FlipAware,
            TileAlignment: 1,
            TransformTile: FlipNes2bpp,
            ResidentMaxTiles: 128,
            SceneFirstTile: 128,
            PagingMode: SpritePagingMode.BankedResidentWindow,
            MaxPagedAssets: 1);

        var multiDraw = new SpriteResidentDraw(default, "Enemy.Draw");
        var multiEx = DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(nesPagedTarget, [
                new SpriteTileAssetInput(
                    "Enemy",
                    "Enemy",
                    "/art/enemy.png",
                    SpriteResidency.Resident,
                    Distinct2bppTiles(0, 65 * 4),
                    FrameSlices: UniformSlices(65, 4),
                    MaxConcurrentInstances: 4,
                    MultiInstanceDraws: [multiDraw]),
            ]),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/enemy.png");
        Assert.Contains("Cannot page 'Enemy'", multiEx.Message, StringComparison.Ordinal);
        Assert.Contains("4", multiEx.Message, StringComparison.Ordinal);
        Assert.Contains("Enemy.Draw", multiEx.Message, StringComparison.Ordinal);

        // Two huge single-owner assets on NES (MaxPagedAssets = 1): largest is paged, second overflows with 1-asset explanation.
        var twoHugeEx = DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(nesPagedTarget, [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, Distinct2bppTiles(0, 70 * 4), FrameSlices: UniformSlices(70, 4), MaxConcurrentInstances: 1),
                new SpriteTileAssetInput("Boss", "Boss", "/art/boss.png", SpriteResidency.Resident, Distinct2bppTiles(1000, 65 * 4), FrameSlices: UniformSlices(65, 4), MaxConcurrentInstances: 1),
            ]),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/boss.png");
        Assert.Contains("'Boss'", twoHugeEx.Message, StringComparison.Ordinal);
        Assert.Contains("at most 1 paged sprite asset", twoHugeEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Double_buffered_slot_paging_honors_split_peak_ceiling_shifts_buffers_on_rebase_and_reports_multi_instance_overflow()
    {
        var gbPagedTarget = new SpriteTileTarget(
            Name: "Game Boy",
            TileBytes: 16,
            FirstTile: 6,
            MaxTiles: 256,
            Deduplication: SpriteTileDeduplication.Exact,
            TileAlignment: 2,
            PreferredSplitEnd: 128,
            WindowDescription: "the 256 tile VRAM index range",
            PagingMode: SpritePagingMode.DoubleBufferedSlot,
            MaxPagedAssets: 6,
            MaxSplitPeakTiles: 184);

        // 1) Program whose static sprites fit within MaxSplitPeakTiles does not page.
        var smallPlan = SpriteTilePlan.Create(
            gbPagedTarget,
            [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, Distinct2bppTiles(0, 8 * 4), FrameSlices: UniformSlices(8, 4), MaxConcurrentInstances: 1),
            ]);
        Assert.False(smallPlan.HasPagedAssets);
        Assert.Equal(SpriteResidency.Resident, smallPlan.Asset("Hero").Residency);

        // 2) Single-owner 50-frame Hero (200 tiles) <= MaxTiles (256) but > MaxSplitPeakTiles (184):
        //    promoted to DoubleBufferedSlot (SlotTiles = 4 -> 8 buffer tiles) alongside resident + scene assets.
        var residentTiles = Distinct2bppTiles(1000, 20);
        var heroTiles = Distinct2bppTiles(0, 50 * 4);
        var foeATiles = Distinct2bppTiles(2000, 40);
        var foeBTiles = Distinct2bppTiles(3000, 32);

        var plan = SpriteTilePlan.Create(
            gbPagedTarget,
            [
                new SpriteTileAssetInput("Common", "Common", "/art/common.png", SpriteResidency.Resident, residentTiles),
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, heroTiles, FrameSlices: UniformSlices(50, 4), MaxConcurrentInstances: 1),
                new SpriteTileAssetInput("FoeA", "FoeA", "/art/foea.png", SpriteResidency.Scene, foeATiles, Scenes: ["RoomA"]),
                new SpriteTileAssetInput("FoeB", "FoeB", "/art/foeb.png", SpriteResidency.Scene, foeBTiles, Scenes: ["RoomB"]),
            ],
            hasMultipleScenes: true,
            declaredScenes: ["RoomA", "RoomB"]);

        Assert.True(plan.HasPagedAssets);
        Assert.Equal(SpriteResidency.Paged, plan.Asset("Hero").Residency);
        Assert.Equal(20, plan.ResidentTileCount);
        Assert.Equal(20 + 40 + 8, plan.PeakTileCount);
        Assert.Equal(20 + 40 + 32 + 200, plan.TotalStoredTiles);
        var pagedHero = Assert.Single(plan.PagedAssets);
        Assert.Equal(4, pagedHero.SlotTiles);
        Assert.Equal(200, pagedHero.StoredTileCount);
        Assert.Empty(pagedHero.Banks);
        Assert.Equal(50, pagedHero.Frames.Count);
        // Placed strictly after resident (6..25) and busiest scene (26..65) => BufferFirstTile = 66.
        Assert.Equal(6, plan.FirstTile);
        Assert.Equal(26, plan.SceneWindowFirstTile);
        Assert.Equal(66, pagedHero.BufferFirstTile);
        Assert.Equal(66, plan.Asset("Hero").FirstTile);
        Assert.Equal(0, pagedHero.Frames[0].Tiles[0].TileIndex);
        Assert.Equal(3, pagedHero.Frames[49].Tiles[3].TileIndex);

        // 3) Rebase into split VRAM (background at 200 -> CombinedFirstSpriteTile = 202, 202 + 68 > 256 -> split to 128 - 68 = 60):
        //    shifts FirstTile, SceneWindowFirstTile, and BufferFirstTile together.
        var rebased = plan.Rebase(202);
        Assert.True(rebased.UsesSplitWindow);
        Assert.True(rebased.HasPagedAssets);
        Assert.Equal(60, rebased.FirstTile);
        Assert.Equal(80, rebased.SceneWindowFirstTile);
        var rebasedHero = Assert.Single(rebased.PagedAssets);
        Assert.Equal(120, rebasedHero.BufferFirstTile);
        Assert.Equal(120, rebased.Asset("Hero").FirstTile);

        // BuildReport reports PagedBufferTiles == 2 * SlotTiles == 8 and exact RoomLeft.
        var residency = new SpriteResidencyPlan(
            ["RoomA", "RoomB"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["RoomA"] = "RoomA", ["RoomB"] = "RoomB" },
            new Dictionary<string, SpriteAssetResidency>(StringComparer.Ordinal),
            new Dictionary<Sdk2DCallSite, SpriteSceneDrawGuard>());
        var report = rebased.BuildReport(residency, windowTiles: 184, paletteCapacity: 6, (_, _) => 3)!;
        Assert.Equal(8, report.PagedBufferTiles);
        Assert.Equal(20 + 40 + 32 + 200, report.TotalTiles);
        Assert.Equal("paged", report.Assets.Single(a => a.Name == "Hero").Residency);
        Assert.Equal(200, report.Assets.Single(a => a.Name == "Hero").Tiles);
        Assert.Equal(184 - (20 + 40 + 8), report.Scenes.Single(s => s.Scene == "RoomA").RoomLeft);
        Assert.Equal(184 - (20 + 32 + 8), report.Scenes.Single(s => s.Scene == "RoomB").RoomLeft);

        // 4) Multiple paged assets reserve disjoint consecutive double buffers and sum PagedBufferTiles.
        var twoPaged = SpriteTilePlan.Create(
            gbPagedTarget,
            [
                new SpriteTileAssetInput("Hero", "Hero", "/art/hero.png", SpriteResidency.Resident, Distinct2bppTiles(0, 40 * 4), FrameSlices: UniformSlices(40, 4), MaxConcurrentInstances: 1),
                new SpriteTileAssetInput("Boss", "Boss", "/art/boss.png", SpriteResidency.Resident, Distinct2bppTiles(500, 40 * 4), FrameSlices: UniformSlices(40, 4), MaxConcurrentInstances: 1),
                new SpriteTileAssetInput("Common", "Common", "/art/common.png", SpriteResidency.Resident, Distinct2bppTiles(1000, 30)),
            ]);
        Assert.Equal(2, twoPaged.PagedAssets.Count);
        Assert.Equal(twoPaged.PagedAssets[0].BufferFirstTile + 8, twoPaged.PagedAssets[1].BufferFirstTile);
        Assert.Equal(30 + 16, twoPaged.PeakTileCount);
        Assert.Equal(16, twoPaged.BuildReport(residency, 184, 6, (_, _) => 3)!.PagedBufferTiles);

        // 5) A 2-frame sprite (staticTiles == 8 == 2 * SlotTiles) has zero net savings and is not promoted.
        var twoFrameNoGain = SpriteTilePlan.TryCreate(
            gbPagedTarget with { MaxSplitPeakTiles = 16 },
            [
                new SpriteTileAssetInput("TinyA", "TinyA", "/art/a.png", SpriteResidency.Resident, Distinct2bppTiles(0, 2 * 4), FrameSlices: UniformSlices(2, 4), MaxConcurrentInstances: 1),
                new SpriteTileAssetInput("TinyB", "TinyB", "/art/b.png", SpriteResidency.Resident, Distinct2bppTiles(100, 12)),
            ]);
        Assert.Null(twoFrameNoGain);

        // 6) Multi-instance overflow produces explicit diagnostic naming the asset and instance count.
        var swarmDraw = new SpriteResidentDraw(default, "Swarm.Draw");
        var multiEx = DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(gbPagedTarget, [
                new SpriteTileAssetInput(
                    "Swarm",
                    "Swarm",
                    "/art/swarm.png",
                    SpriteResidency.Resident,
                    Distinct2bppTiles(0, 65 * 4),
                    FrameSlices: UniformSlices(65, 4),
                    MaxConcurrentInstances: 3,
                    MultiInstanceDraws: [swarmDraw]),
            ]),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/swarm.png");
        Assert.Contains("Cannot page 'Swarm'", multiEx.Message, StringComparison.Ordinal);
        Assert.Contains("3", multiEx.Message, StringComparison.Ordinal);
        Assert.Contains("Swarm.Draw", multiEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Double_buffered_multi_instance_paging_promotes_single_owner_first_respects_scene_gap_and_slot_cap()
    {
        // Master System / Game Gear target facts: 192 tiles, 4bpp exact dedup, unlimited paged assets and instances,
        // 64 runtime slots, and a 16-tile HUD glyph gap.
        var smsTarget = new SpriteTileTarget(
            Name: "Target 'sms'",
            TileBytes: 32,
            FirstTile: 0,
            MaxTiles: 192,
            Deduplication: SpriteTileDeduplication.Exact,
            TileAlignment: 1,
            WindowDescription: "the 192-tile sprite pattern table",
            SceneGapTiles: 0,
            PagingMode: SpritePagingMode.DoubleBufferedSlot,
            MaxPagedAssets: int.MaxValue,
            MaxInstancesPerPagedAsset: int.MaxValue,
            MaxPagedSlots: 64);

        // 1) Mirrors frost-arena: Hero (124 tiles, 1 instance, 12-tile frames), Enemy (172 tiles, 2 instances,
        //    12-tile frames), Snowball (60 tiles, 2 instances, 9-tile frames), Shot (4 tiles), Status (3 tiles).
        //    Static total = 363 > 192. Single-owner Hero promotes first (24 buffer tiles -> 363 - 100 = 263 > 192),
        //    then bounded 2-instance Enemy promotes (48 buffer tiles -> 263 - 124 = 139 <= 192), leaving Snowball,
        //    Shot, and Status static with zero VBlank upload cost.
        var sbjPlan = SpriteTilePlan.Create(
            smsTarget,
            [
                new SpriteTileAssetInput("Hero", "HeroSprite", "/art/hero.png", SpriteResidency.Resident, Distinct4bppTiles(0, 124), FrameSlices: UniformSlices(10, 12), MaxConcurrentInstances: 1),
                new SpriteTileAssetInput("Shot", "SnowShotSprite", "/art/shot.png", SpriteResidency.Resident, Distinct4bppTiles(200, 4)),
                new SpriteTileAssetInput("Enemy", "EnemySprite", "/art/demon.png", SpriteResidency.Resident, Distinct4bppTiles(300, 172), FrameSlices: UniformSlices(14, 12), MaxConcurrentInstances: 2),
                new SpriteTileAssetInput("Snowball", "SnowballSprite", "/art/snowball.png", SpriteResidency.Resident, Distinct4bppTiles(600, 60), FrameSlices: UniformSlices(6, 9), MaxConcurrentInstances: 2),
                new SpriteTileAssetInput("Status", "StatusSprite", "/art/status.png", SpriteResidency.Resident, Distinct4bppTiles(800, 3)),
            ]);

        Assert.True(sbjPlan.HasPagedAssets);
        Assert.Equal(2, sbjPlan.PagedAssets.Count);
        Assert.Equal("Hero", sbjPlan.PagedAssets[0].Symbol);
        Assert.Equal(1, sbjPlan.PagedAssets[0].InstanceCount);
        Assert.Equal(12, sbjPlan.PagedAssets[0].SlotTiles);
        Assert.Equal("Enemy", sbjPlan.PagedAssets[1].Symbol);
        Assert.Equal(2, sbjPlan.PagedAssets[1].InstanceCount);
        Assert.Equal(12, sbjPlan.PagedAssets[1].SlotTiles);
        Assert.Equal(SpriteResidency.Resident, sbjPlan.Asset("Snowball").Residency);
        Assert.Equal(SpriteResidency.Resident, sbjPlan.Asset("Shot").Residency);
        Assert.Equal(SpriteResidency.Resident, sbjPlan.Asset("Status").Residency);
        Assert.Equal(67, sbjPlan.ResidentTileCount);
        Assert.Equal(67, sbjPlan.PagedAssets[0].BufferFirstTile);
        Assert.Equal(67 + 24, sbjPlan.PagedAssets[1].BufferFirstTile);
        Assert.Equal(67 + 24 + 48, sbjPlan.PeakTileCount);

        var sbjResidency = new SpriteResidencyPlan(
            ["Stage1"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Stage1"] = "Stage1" },
            new Dictionary<string, SpriteAssetResidency>(StringComparer.Ordinal),
            new Dictionary<Sdk2DCallSite, SpriteSceneDrawGuard>());
        var sbjReport = sbjPlan.BuildReport(sbjResidency, windowTiles: 192, paletteCapacity: 15, (_, _) => 6)!;
        Assert.Equal(72, sbjReport.PagedBufferTiles);
        Assert.Equal(192 - 139, sbjReport.Scenes.Single().RoomLeft);

        // 2) Single-scene SceneGapTiles (sprite HUD = 16 tiles) is reserved before paged buffers and counted in the
        //    192-tile static threshold: 176 + 16 stays static; 177 + 16 promotes to paged after the 16 HUD glyphs.
        var hudTarget = smsTarget with { SceneGapTiles = 16 };
        var fitsStatic = SpriteTilePlan.Create(
            hudTarget,
            [
                new SpriteTileAssetInput("Many", "Many", "/art/many.png", SpriteResidency.Resident, Distinct4bppTiles(0, 176), FrameSlices: UniformSlices(176, 1), MaxConcurrentInstances: 1),
            ]);
        Assert.False(fitsStatic.HasPagedAssets);

        var pagesWithHud = SpriteTilePlan.Create(
            hudTarget,
            [
                new SpriteTileAssetInput("Common", "Common", "/art/common.png", SpriteResidency.Resident, Distinct4bppTiles(1000, 10)),
                new SpriteTileAssetInput("Many", "Many", "/art/many.png", SpriteResidency.Resident, Distinct4bppTiles(0, 167), FrameSlices: UniformSlices(167, 1), MaxConcurrentInstances: 1),
            ]);
        Assert.True(pagesWithHud.HasPagedAssets);
        Assert.Equal(10, pagesWithHud.ResidentTileCount);
        // Buffers start after Resident (10) + HUD SceneGapTiles (16) = tile 26.
        Assert.Equal(26, Assert.Single(pagesWithHud.PagedAssets).BufferFirstTile);

        // 3) Unbounded loop (MaxConcurrentInstances == int.MaxValue) is never paged even when MaxInstancesPerPagedAsset == int.MaxValue.
        var unboundedDraw = new SpriteResidentDraw(default, "Loop.Draw");
        var unboundedEx = DiagnosticAssert.ThrowsInFile(
            () => SpriteTilePlan.Create(smsTarget, [
                new SpriteTileAssetInput(
                    "Unbounded",
                    "Unbounded",
                    "/art/unbounded.png",
                    SpriteResidency.Resident,
                    Distinct4bppTiles(0, 200),
                    FrameSlices: UniformSlices(50, 4),
                    MaxConcurrentInstances: int.MaxValue,
                    MultiInstanceDraws: [unboundedDraw]),
            ]),
            DiagnosticCodes.ResourceLimitExceeded,
            "/art/unbounded.png");
        Assert.Contains("Cannot page 'Unbounded'", unboundedEx.Message, StringComparison.Ordinal);
        Assert.Contains("uncounted loop", unboundedEx.Message, StringComparison.Ordinal);

        // 4) MaxPagedSlots bounds total concurrent paged slots across promoted assets:
        //    - cap = 2 rejects a single 3-instance asset;
        //    - cap = 2 with Static (120) + FoeA (60, 2 instances) + FoeB (60, 2 instances) requires BOTH paged to
        //      fit (120 + 16 + 60 = 196 > 192; 120 + 16 + 16 = 152 <= 192). FoeA consumes both slots so FoeB is
        //      skipped at the cumulative cap (TryCreate returns null), whereas cap = 4 promotes both.
        var cappedTarget = smsTarget with { MaxPagedSlots = 2 };
        var capped = SpriteTilePlan.TryCreate(
            cappedTarget,
            [
                new SpriteTileAssetInput("Triple", "Triple", "/art/triple.png", SpriteResidency.Resident, Distinct4bppTiles(0, 200), FrameSlices: UniformSlices(50, 4), MaxConcurrentInstances: 3),
            ]);
        Assert.Null(capped);

        var twoPairs = new SpriteTileAssetInput[]
        {
            new("Static", "Static", "/art/static.png", SpriteResidency.Resident, Distinct4bppTiles(0, 120)),
            new("FoeA", "FoeA", "/art/foe_a.png", SpriteResidency.Resident, Distinct4bppTiles(200, 60), FrameSlices: UniformSlices(15, 4), MaxConcurrentInstances: 2),
            new("FoeB", "FoeB", "/art/foe_b.png", SpriteResidency.Resident, Distinct4bppTiles(400, 60), FrameSlices: UniformSlices(15, 4), MaxConcurrentInstances: 2),
        };
        Assert.Null(SpriteTilePlan.TryCreate(cappedTarget, twoPairs));
        var uncappedPairs = SpriteTilePlan.Create(smsTarget with { MaxPagedSlots = 4 }, twoPairs);
        Assert.Equal<string>(["FoeA", "FoeB"], uncappedPairs.PagedAssets.Select(asset => asset.Symbol).ToArray());

        // 5) Double-buffered slot cost multiplies by InstanceCount when ranking NetSavings:
        //    - FoeA: 42 static tiles, 6-tile frames, 3 instances -> true cost 36 (saving 6), unmultiplied cost 12 (saving 30).
        //    - FoeB: 30 static tiles, 2-tile frames, 2 instances -> true cost 8 (saving 22), unmultiplied cost 4 (saving 26).
        //    With Static (140), paging FoeB alone fits (140 + 42 + 8 = 190 <= 192). True NetSavings ranks FoeB ahead of
        //    FoeA so only FoeB promotes; dropping InstanceCount from slotCost wrongly ranks FoeA first.
        var orderBySavingsPlan = SpriteTilePlan.Create(
            smsTarget,
            [
                new SpriteTileAssetInput("Static", "Static", "/art/static.png", SpriteResidency.Resident, Distinct4bppTiles(0, 140)),
                new SpriteTileAssetInput("FoeA", "FoeA", "/art/foe_a.png", SpriteResidency.Resident, Distinct4bppTiles(300, 42), FrameSlices: UniformSlices(7, 6), MaxConcurrentInstances: 3),
                new SpriteTileAssetInput("FoeB", "FoeB", "/art/foe_b.png", SpriteResidency.Resident, Distinct4bppTiles(600, 30), FrameSlices: UniformSlices(15, 2), MaxConcurrentInstances: 2),
            ]);
        Assert.Equal<string>(["FoeB"], orderBySavingsPlan.PagedAssets.Select(asset => asset.Symbol).ToArray());
        Assert.Equal(SpriteResidency.Resident, orderBySavingsPlan.Asset("FoeA").Residency);
    }

    private static SpriteTileFrameSlice[] UniformSlices(int frames, int tilesPerFrame) =>
        Enumerable.Range(0, frames).Select(f => new SpriteTileFrameSlice(f * tilesPerFrame, tilesPerFrame)).ToArray();

    private static byte[] Distinct4bppTiles(int seed, int count)
    {
        var bytes = new byte[count * 32];
        for (var i = 0; i < count; i++)
        {
            var id = seed + i + 1;
            bytes[(i * 32) + 0] = (byte)(id & 0xFF);
            bytes[(i * 32) + 1] = (byte)((id >> 8) & 0xFF);
            bytes[(i * 32) + 2] = 0xAA;
        }

        return bytes;
    }

    private static byte[] Solid2bpp(byte plane0, byte plane1)
    {
        var tile = new byte[16];
        for (var i = 0; i < 8; i++)
        {
            tile[i] = plane0;
            tile[8 + i] = plane1;
        }

        return tile;
    }

    private static byte[] Tile4bpp(byte fill) => Enumerable.Repeat(fill, 32).ToArray();

    private static byte[] Distinct2bppTiles(int seed, int count)
    {
        var bytes = new byte[count * 16];
        for (var i = 0; i < count; i++)
        {
            // Asymmetric 16-bit tag in rows 0..1 of plane 0 and row 0 of plane 1 so no two tiles match under X/Y flips.
            var id = seed + i + 1;
            bytes[(i * 16) + 0] = 0x80; // anchors top-left
            bytes[(i * 16) + 1] = (byte)(id & 0xFF);
            bytes[(i * 16) + 2] = (byte)((id >> 8) & 0xFF);
            bytes[(i * 16) + 8] = 0x40; // breaks horizontal symmetry even further
        }

        return bytes;
    }

    private static byte[] Concat(params byte[][] chunks) => chunks.SelectMany(chunk => chunk).ToArray();

    private static byte[] FlipNes2bpp(ReadOnlySpan<byte> tile, SpriteTransform transform)
    {
        var result = new byte[16];
        var flipX = transform.HasFlag(SpriteTransform.FlipX);
        var flipY = transform.HasFlag(SpriteTransform.FlipY);
        for (var row = 0; row < 8; row++)
        {
            var srcRow = flipY ? 7 - row : row;
            var p0 = tile[srcRow];
            var p1 = tile[8 + srcRow];
            result[row] = flipX ? ReverseByte(p0) : p0;
            result[8 + row] = flipX ? ReverseByte(p1) : p1;
        }

        return result;
    }

    private static byte ReverseByte(byte value)
    {
        byte reversed = 0;
        for (var bit = 0; bit < 8; bit++)
        {
            reversed = (byte)((reversed << 1) | ((value >> bit) & 1));
        }

        return reversed;
    }
}
