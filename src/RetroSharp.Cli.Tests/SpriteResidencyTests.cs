namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Cross-target integration tests for Portable2D per-scene sprite residency inference, user-variable non-speculation,
/// build-report breakdown, and resident overflow diagnostics (#4569, roadmap #4565).
/// </summary>
public sealed class SpriteResidencyTests
{
    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void SpawnLayer_and_SceneIsActive_classify_scene_sets_while_keeping_common_and_user_guarded_assets_resident(string target)
    {
        using var workspace = TemporaryWorkspace();
        WriteFixtureAssets(workspace.Path);
        var sourcePath = Path.Combine(workspace.Path, "main.rcs");
        File.WriteAllText(sourcePath, MultiSceneResidencyProgram);
        var romPath = Path.Combine(workspace.Path, $"game.{target}");
        var reportPath = Path.Combine(workspace.Path, $"game.{target}.build-report.json");

        var result = RunCli("--target", target, "--out", romPath, "--build-report-out", reportPath, sourcePath);

        Assert.True(result.ExitCode == 0, result.StandardError);
        using var document = JsonDocument.Parse(File.ReadAllText(reportPath));
        var sprites = document.RootElement.GetProperty("sprites");
        Assert.True(sprites.GetProperty("windowTiles").GetInt32() > 0);
        Assert.True(sprites.GetProperty("residentTiles").GetInt32() > 0);
        Assert.Equal(0, sprites.GetProperty("pagedBufferTiles").GetInt32());

        var assets = sprites.GetProperty("assets").EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("name").GetString()!, StringComparer.Ordinal);

        // Resident: unguarded Hero, code-spawned ShotArt, mixed-draw HeartArt, user-variable-guarded UserGuardArt,
        // negated !Scene.IsActive(Lair) NegatedArt, flag-disjoined FlagOrArt, second non-Tiled pool SamePoolTypeArt,
        // unspawned union case WispArt, and AllScenesArt (scoped to every declared scene).
        foreach (var residentName in new[] { "HeroArt", "ShotArt", "HeartArt", "UserGuardArt", "NegatedArt", "FlagOrArt", "SamePoolTypeArt", "WispArt", "AllScenesArt" })
        {
            var entry = assets[residentName];
            Assert.Equal("resident", entry.GetProperty("residency").GetString());
            Assert.True(entry.TryGetProperty("keptResidentBy", out var keptBy) && keptBy.GetArrayLength() > 0,
                $"{residentName} should report keptResidentBy.");
        }

        // An asset drawn only after an early return is never emitted, compiles cleanly, and is pruned from the sprite tile plan.
        Assert.False(assets.ContainsKey("UnreachableArt"));

        // Scene-scoped via SpawnLayer (union + single-type pool + manual slots loop):
        AssertSceneAsset(assets["SlimeArt"], ["World"]);
        AssertSceneAsset(assets["BatArt"], ["World", "Dungeon"]);
        AssertSceneAsset(assets["BossArt"], ["Lair"]);

        // Scene-scoped via Scene.IsActive (direct if, ||, early return on !Scene.IsActive, value helper):
        AssertSceneAsset(assets["NpcArt"], ["World"]);
        AssertSceneAsset(assets["BannerArt"], ["World", "Dungeon"]);
        AssertSceneAsset(assets["RelicArt"], ["Dungeon"]);
        AssertSceneAsset(assets["CrownArt"], ["Lair"]);

        // Per-scene breakdown lists World, Dungeon, Lair with roomLeft = windowTiles - residentTiles - sceneTiles.
        var scenes = sprites.GetProperty("scenes").EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("scene").GetString()!, StringComparer.Ordinal);
        Assert.Equal(3, scenes.Count);
        var windowTiles = sprites.GetProperty("windowTiles").GetInt32();
        var residentTiles = sprites.GetProperty("residentTiles").GetInt32();
        foreach (var scene in scenes.Values)
        {
            var sceneTiles = scene.GetProperty("sceneTiles").GetInt32();
            var paged = scene.GetProperty("pagedBufferTiles").GetInt32();
            Assert.Equal(residentTiles, scene.GetProperty("residentTiles").GetInt32());
            Assert.Equal(windowTiles - residentTiles - sceneTiles - paged, scene.GetProperty("roomLeft").GetInt32());
            Assert.True(scene.GetProperty("paletteCapacity").GetInt32() > 0);
            Assert.True(scene.GetProperty("paletteEntries").GetInt32() > 0);
        }

        Assert.Equal<string>(["SlimeArt", "BatArt", "NpcArt", "BannerArt"], SceneAssetNames(scenes["World"]));
        Assert.Equal<string>(["BatArt", "BannerArt", "RelicArt"], SceneAssetNames(scenes["Dungeon"]));
        Assert.Equal<string>(["BossArt", "CrownArt"], SceneAssetNames(scenes["Lair"]));

        // On SMS/GG, Lair's BossArt introduces a distinct palette color not used in Dungeon, so paletteEntries differs per scene.
        if (target is "sms" or "gg")
        {
            Assert.True(
                scenes["Lair"].GetProperty("paletteEntries").GetInt32() > scenes["Dungeon"].GetProperty("paletteEntries").GetInt32(),
                $"{target}: Lair's extra boss color should raise Lair's paletteEntries above Dungeon's.");
        }
    }

    [Fact]
    public void Resident_overflow_names_largest_resident_assets_draw_and_scene_is_active_hint()
    {
        using var workspace = TemporaryWorkspace();
        WriteBaseMaps(workspace.Path);
        // 33 frames of 16x16 = 132 distinct 8x8 tiles each; 2 resident sheets = 264 > 250 NES sprite tiles.
        WriteDistinctStripPng(Path.Combine(workspace.Path, "giant_a.png"), frameCount: 33, seed: 1);
        WriteDistinctStripPng(Path.Combine(workspace.Path, "giant_b.png"), frameCount: 33, seed: 500);

        var sourcePath = Path.Combine(workspace.Path, "main.rcs");
        File.WriteAllText(sourcePath, """
            import RetroSharp.Portable2D;

            SceneAsset RoomA = Scene.Load("world.tmj");
            SceneAsset RoomB = Scene.Load("lair.tmj");
            SpriteAsset GiantA = Sprite.Asset("giant_a.png", 16, 16);
            SpriteAsset GiantB = Sprite.Asset("giant_b.png", 16, 16);

            struct OverflowGame : IGame
            {
                u8 room;
                void Start() { Scene.Activate(RoomA); }
                void Update() { if (room == 1) { Scene.Activate(RoomB); } }
                void Draw()
                {
                    // Drawn in a 2-pass loop so neither multi-instance asset can be promoted to NES R0 paging.
                    for (u8 i in 0..2)
                    {
                        Sprite.Draw(GiantA, 16 + i * 16, 16, 0);
                        if (room == 1) { Sprite.Draw(GiantB, 48 + i * 16, 16, 0); }
                    }
                }
            }

            void Main()
            {
                OverflowGame game;
                Game.Run(ref game);
            }
            """);

        var result = RunCli("--target", "nes", "--out", Path.Combine(workspace.Path, "overflow.nes"), sourcePath);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("RS3302", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("Largest resident assets:", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("'GiantA'", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("'GiantB'", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("kept resident by main.rcs:", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("(Draw)", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("Scene.IsActive(...)", result.StandardError, StringComparison.Ordinal);
    }

    // A loop that advances scene activation, in its body or in the condition a do-while reads between passes, lets
    // the next pass run in another scene, so a draw that follows a Scene.IsActive(World) guard outside the loop is not
    // World's alone (#4604).
    [Theory]
    [InlineData("while (Rooms.room < 3) { Sprite.Draw(NpcArt, 8, 8, 0); switch (Rooms.room) { case 1 { Leave(); } default { } } Rooms.room = Rooms.room + 1; }")]
    [InlineData("do { Sprite.Draw(NpcArt, 8, 8, 0); Rooms.room = Rooms.room + 1; } while (Pick() != 7);")]
    public void An_activation_advance_in_a_loop_widens_the_draw_it_follows(string loop)
    {
        using var workspace = TemporaryWorkspace();
        WriteFixtureAssets(workspace.Path);
        var sourcePath = Path.Combine(workspace.Path, "main.rcs");
        File.WriteAllText(sourcePath, $$"""
            import RetroSharp.Portable2D;

            SceneAsset World = Scene.Load("world.tmj");
            SceneAsset Lair = Scene.Load("lair.tmj");
            SpriteAsset HeroArt = Sprite.Asset("hero.png", 8, 8);
            SpriteAsset NpcArt = Sprite.Asset("npc.png", 8, 8);

            static class Rooms
            {
                static u8 room;
            }

            void Leave() { if (Scene.AdvanceActivation()) { Rooms.room = 0; } }
            u8 Pick() { if (Scene.AdvanceActivation()) { return 1; } return 0; }

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(World);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Scene.BeginActivate(Lair);
                while (true)
                {
                    Sprite.Draw(HeroArt, 8, 8, 0);
                    if (Scene.IsActive(World))
                    {
                        {{loop}}
                    }

                    Video.WaitVBlank();
                }
            }
            """);
        var reportPath = Path.Combine(workspace.Path, "game.gb.build-report.json");

        var result = RunCli("--target", "gb", "--out", Path.Combine(workspace.Path, "game.gb"), "--build-report-out", reportPath, sourcePath);

        Assert.True(result.ExitCode == 0, result.StandardError);
        using var document = JsonDocument.Parse(File.ReadAllText(reportPath));
        var npc = document.RootElement.GetProperty("sprites").GetProperty("assets").EnumerateArray()
            .Single(entry => entry.GetProperty("name").GetString() == "NpcArt");
        Assert.Equal("resident", npc.GetProperty("residency").GetString());
    }

    private static void AssertSceneAsset(JsonElement entry, string[] expectedScenes)
    {
        Assert.Equal("scene", entry.GetProperty("residency").GetString());
        Assert.Equal(expectedScenes, entry.GetProperty("scenes").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.False(entry.TryGetProperty("keptResidentBy", out _));
    }

    private static string[] SceneAssetNames(JsonElement scene) =>
        scene.GetProperty("sceneAssets").EnumerateArray().Select(e => e.GetString()!).ToArray();

    private const string MultiSceneResidencyProgram = """
        import RetroSharp.Portable2D;

        SceneAsset World = Scene.Load("world.tmj");
        SceneAsset Dungeon = Scene.Load("dungeon.tmj");
        SceneAsset Lair = Scene.Load("lair.tmj");

        SpriteAsset HeroArt = Sprite.Asset("hero.png", 8, 8);
        SpriteAsset ShotArt = Sprite.Asset("shot.png", 8, 8);
        SpriteAsset HeartArt = Sprite.Asset("heart.png", 8, 8);
        SpriteAsset UserGuardArt = Sprite.Asset("user_guard.png", 8, 8);
        SpriteAsset NegatedArt = Sprite.Asset("negated.png", 8, 8);
        SpriteAsset FlagOrArt = Sprite.Asset("flag_or.png", 8, 8);
        SpriteAsset SamePoolTypeArt = Sprite.Asset("same_pool.png", 8, 8);
        SpriteAsset SlimeArt = Sprite.Asset("slime.png", 8, 8);
        SpriteAsset BatArt = Sprite.Asset("bat.png", 8, 8);
        SpriteAsset BossArt = Sprite.Asset("boss.png", 8, 8);
        SpriteAsset NpcArt = Sprite.Asset("npc.png", 8, 8);
        SpriteAsset BannerArt = Sprite.Asset("banner.png", 8, 8);
        SpriteAsset RelicArt = Sprite.Asset("relic.png", 8, 8);
        SpriteAsset CrownArt = Sprite.Asset("crown.png", 8, 8);
        SpriteAsset WispArt = Sprite.Asset("wisp.png", 8, 8);
        SpriteAsset AllScenesArt = Sprite.Asset("all_scenes.png", 8, 8);
        SpriteAsset UnreachableArt = Sprite.Asset("unreachable.png", 8, 8);

        struct Slime : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; }
            void Draw(i16 screenX, i16 screenY)
            {
                Sprite.Draw(SlimeArt, screenX, screenY, 0);
                Sprite.Draw(HeartArt, screenX, screenY, 0);
            }
        }

        struct Bat : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; }
            void Draw(i16 screenX, i16 screenY) { Sprite.Draw(BatArt, screenX, screenY, 0); }
        }

        struct Wisp : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; }
            void Draw(i16 screenX, i16 screenY) { Sprite.Draw(WispArt, screenX, screenY, 0); }
        }

        union Foe(Slime, Bat, Wisp) : IActor;

        struct Boss : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; }
            void Draw(i16 screenX, i16 screenY) { Sprite.Draw(BossArt, screenX, screenY, 0); }
        }

        struct Shot : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { Sprite.Draw(ShotArt, screenX, screenY, 0); }
        }

        struct Critter : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; }
            void Draw(i16 screenX, i16 screenY) { Sprite.Draw(SamePoolTypeArt, screenX, screenY, 0); }
        }

        pure bool InLair() => Scene.IsActive(Lair);

        struct ResidencyGame : IGame
        {
            ActorSlots<Foe, 2> foes;
            ActorSlots<Boss, 1> boss;
            ActorSlots<Shot, 2> shots;
            ActorSlots<Critter, 2> tiledCritters;
            ActorSlots<Critter, 2> manualCritters;
            SceneAsset currentScene;
            bool flag;

            void Start()
            {
                currentScene = World;
                Scene.Activate(World);
            }

            void Update()
            {
                foes.SpawnLayer(World, "foes", 0, 0);
                foes.SpawnLayer(Dungeon, "foes", 0, 0);
                boss.SpawnLayer(Lair, "boss", 0, 0);
                tiledCritters.SpawnLayer(World, "critters", 0, 0);
                if (flag) { Scene.Activate(Dungeon); }
                else { Scene.Activate(Lair); }
            }

            void DrawRelic()
            {
                if (!Scene.IsActive(Dungeon)) { return; }
                Sprite.Draw(RelicArt, 40, 40, 0);
            }

            void DrawUnreachable()
            {
                return;
                Sprite.Draw(UnreachableArt, 80, 48, 0);
            }

            void Draw()
            {
                Sprite.Draw(HeroArt, 8, 8, 0);
                Sprite.Draw(HeartArt, 16, 8, 0);
                foes.Draw(0, 0);
                for (u8 i in 0..countof(boss.slots))
                {
                    if (boss.slots[i].IsActive()) { boss.slots[i].Draw(24, 24); }
                }
                shots.Draw(0, 0);
                tiledCritters.Draw(0, 0);
                manualCritters.Draw(0, 0);

                // User-variable guard must NOT be speculated upon.
                if (currentScene == Lair) { Sprite.Draw(UserGuardArt, 32, 8, 0); }
                if (!Scene.IsActive(Lair)) { Sprite.Draw(NegatedArt, 40, 8, 0); }
                if (Scene.IsActive(Lair) || flag) { Sprite.Draw(FlagOrArt, 48, 8, 0); }

                // SDK-owned Scene.IsActive dominance forms.
                if (Scene.IsActive(World) && flag) { Sprite.Draw(NpcArt, 56, 8, 0); }
                if (Scene.IsActive(World) || Scene.IsActive(Dungeon)) { Sprite.Draw(BannerArt, 64, 8, 0); }
                if (Scene.IsActive(World) || Scene.IsActive(Dungeon) || Scene.IsActive(Lair)) { Sprite.Draw(AllScenesArt, 72, 16, 0); }
                DrawRelic();
                if (InLair()) { Sprite.Draw(CrownArt, 72, 8, 0); }
                DrawUnreachable();
            }
        }

        void Main()
        {
            ResidencyGame game;
            Game.Run(ref game);
        }
        """;

    private static void WriteFixtureAssets(string directory)
    {
        WriteBaseMaps(directory);
        WriteSolidSprite(Path.Combine(directory, "hero.png"), (240, 240, 240), 1);
        WriteSolidSprite(Path.Combine(directory, "shot.png"), (240, 240, 240), 2);
        WriteSolidSprite(Path.Combine(directory, "heart.png"), (240, 80, 80), 3);
        WriteSolidSprite(Path.Combine(directory, "user_guard.png"), (240, 240, 240), 4);
        WriteSolidSprite(Path.Combine(directory, "negated.png"), (240, 240, 240), 5);
        WriteSolidSprite(Path.Combine(directory, "flag_or.png"), (240, 240, 240), 6);
        WriteSolidSprite(Path.Combine(directory, "same_pool.png"), (240, 240, 240), 7);
        WriteSolidSprite(Path.Combine(directory, "slime.png"), (80, 220, 80), 8);
        WriteSolidSprite(Path.Combine(directory, "bat.png"), (240, 80, 80), 9);
        // Boss uses a unique color (0, 85, 255) not shared with resident/Dungeon sprites so Lair palette count rises on SMS/GG.
        WriteSolidSprite(Path.Combine(directory, "boss.png"), (0, 85, 255), 10);
        WriteSolidSprite(Path.Combine(directory, "npc.png"), (80, 220, 80), 11);
        WriteSolidSprite(Path.Combine(directory, "banner.png"), (240, 240, 240), 12);
        WriteSolidSprite(Path.Combine(directory, "relic.png"), (240, 240, 240), 13);
        WriteSolidSprite(Path.Combine(directory, "crown.png"), (240, 240, 240), 14);
        WriteSolidSprite(Path.Combine(directory, "wisp.png"), (240, 240, 240), 15);
        WriteSolidSprite(Path.Combine(directory, "all_scenes.png"), (240, 240, 240), 16);
        WriteSolidSprite(Path.Combine(directory, "unreachable.png"), (240, 240, 240), 17);
    }

    private static void WriteBaseMaps(string directory)
    {
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
        File.WriteAllText(Path.Combine(directory, "world.tmj"), MapJson(
            ("foes", [("Slime", 24, 24), ("Bat", 40, 24)]),
            ("critters", [("Critter", 56, 24)])));
        File.WriteAllText(Path.Combine(directory, "dungeon.tmj"), MapJson(
            ("foes", [("Bat", 32, 32)])));
        File.WriteAllText(Path.Combine(directory, "lair.tmj"), MapJson(
            ("boss", [("Boss", 48, 48)])));
    }

    private static void WriteSolidSprite(string path, (byte R, byte G, byte B) color, int patternSeed) =>
        TestPng.Write(path, 8, 8, (x, y) => ((x + (y * 8)) % 17 == patternSeed % 17 || (x == 0 && y == 0)) ? color : null);

    private static void WriteDistinctStripPng(string path, int frameCount, int seed)
    {
        TestPng.Write(path, frameCount * 16, 16, (x, y) =>
        {
            var tileX = x / 8;
            var tileY = y / 8;
            var lx = x % 8;
            var ly = y % 8;
            var tileId = seed + (tileX * 2) + tileY;
            // Anchor bit at (0,0) + 12-bit tileId encoded across pixels so every 8x8 tile is asymmetric and unique under flips.
            if (lx == 0 && ly == 0)
            {
                return ((byte)240, (byte)240, (byte)240);
            }

            if (lx == 1 && ly == 0)
            {
                return ((byte)240, (byte)80, (byte)80);
            }

            var bitIndex = (ly * 8) + lx - 2;
            if (bitIndex is >= 0 and < 16 && ((tileId >> bitIndex) & 1) != 0)
            {
                return ((byte)80, (byte)220, (byte)80);
            }

            return null;
        });
    }

    private static string MapJson(params (string LayerName, (string Kind, int X, int Y)[] Objects)[] objectLayers)
    {
        var tiles = Enumerable.Repeat(1, 32 * 30).ToArray();
        var layers = new List<object>
        {
            new { data = tiles, height = 30, id = 1, name = "scene", opacity = 1, type = "tilelayer", visible = true, width = 32, x = 0, y = 0 },
        };
        var nextLayerId = 2;
        var nextObjectId = 1;
        foreach (var (layerName, objects) in objectLayers)
        {
            var layerObjects = new List<object>();
            foreach (var (kind, x, y) in objects)
            {
                layerObjects.Add(new
                {
                    height = 8,
                    id = nextObjectId++,
                    name = kind.ToLowerInvariant(),
                    rotation = 0,
                    type = kind,
                    visible = true,
                    width = 8,
                    x,
                    y,
                });
            }

            layers.Add(new
            {
                draworder = "topdown",
                id = nextLayerId++,
                name = layerName,
                objects = layerObjects,
                opacity = 1,
                type = "objectgroup",
                visible = true,
                x = 0,
                y = 0,
            });
        }

        var map = new
        {
            compressionlevel = -1,
            height = 30,
            infinite = false,
            layers,
            nextlayerid = nextLayerId,
            nextobjectid = nextObjectId,
            orientation = "orthogonal",
            properties = new object[]
            {
                new { name = "retrosharpStreamY", type = "int", value = 0 },
            },
            renderorder = "right-down",
            tiledversion = "1.10.2",
            tileheight = 8,
            tilesets = new object[]
            {
                new { columns = 1, firstgid = 1, image = "tiles.png", imageheight = 8, imagewidth = 8, margin = 0, name = "tiles", spacing = 0, tilecount = 1, tileheight = 8, tilewidth = 8 },
            },
            tilewidth = 8,
            type = "map",
            version = "1.10",
            width = 32,
        };
        return JsonSerializer.Serialize(map);
    }

    private static CliExecutionResult RunCli(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = CliRunner.Run(args, stdout, stderr);
        return new CliExecutionResult(exitCode, stdout.ToString(), stderr.ToString());
    }

    private static TemporaryDirectory TemporaryWorkspace() => new();

    private sealed record CliExecutionResult(int ExitCode, string StandardOutput, string StandardError);

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"retrosharp-residency-cli-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
