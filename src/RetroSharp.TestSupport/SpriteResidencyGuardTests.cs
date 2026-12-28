namespace RetroSharp.TestSupport;

using System.Text.Json;
using Xunit;

/// <summary>
/// Safe draw guards for scene-resident sprites (#4569, roadmap #4565): an actor whose sprite asset belongs only to
/// a subset of scenes (via <c>SpawnLayer</c> or <c>Scene.IsActive</c>) draws normally in its scenes and draws nothing
/// if left active after switching to another scene, while resident sprites, unspawned union cases placed by code,
/// and the new scene's actors continue to draw.
/// Exercises single-scene positive guards, multi-scene positive guards, statically dominated <c>Scene.IsActive</c>,
/// and resident preservation for an unspawned union case.
/// Each target project derives a sealed class naming its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class SpriteResidencyGuardTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Actor_left_active_across_scene_switch_draws_nothing_in_other_scene()
    {
        var directory = FixtureDirectory();
        try
        {
            var run = Target.Run(Source, directory);

            // RoomA: Hero (resident), Slime (RoomA only), Bat (RoomA+RoomB), Villager (Scene.IsActive(RoomA)),
            // and Wisp (unspawned union case placed by code -> stays resident) all draw.
            run.RunUntil("game.phase", 1);
            run.AssertValues("game.wispActive=1");
            var roomASprites = run.ShownSprites;
            Assert.Contains(roomASprites, cell => cell.X == 16 && cell.Y == 16); // Hero (resident)
            Assert.Contains(roomASprites, cell => cell.X == 40 && cell.Y == 32); // Slime (RoomA: 1-scene guard)
            Assert.Contains(roomASprites, cell => cell.X == 56 && cell.Y == 32); // Bat (RoomA+RoomB: 2-scene guard)
            Assert.Contains(roomASprites, cell => cell.X == 88 && cell.Y == 32); // Villager (Scene.IsActive(RoomA))
            Assert.Contains(roomASprites, cell => cell.X == 104 && cell.Y == 32); // Wisp (unspawned union case -> resident)

            // RoomB: Bat draws; manually re-activated Slime (RoomA-only) and Villager (RoomA-only) must draw nothing.
            run.RunUntil("game.phase", 2);
            run.AssertValues("game.staleSlimeActive=1");
            var roomBSprites = run.ShownSprites;
            Assert.Contains(roomBSprites, cell => cell.X == 16 && cell.Y == 16); // Hero (resident)
            Assert.Contains(roomBSprites, cell => cell.X == 56 && cell.Y == 48); // Bat (RoomB spawn)
            Assert.DoesNotContain(roomBSprites, cell => cell.X == 40 && cell.Y == 32); // Stale Slime must draw nothing
            Assert.DoesNotContain(roomBSprites, cell => cell.X == 88 && cell.Y == 32); // Stale Villager must draw nothing

            // RoomC: neither Slime nor Bat belongs to RoomC; manually re-activated Bat must draw nothing, while
            // manually placed Wisp (unspawned union case -> resident) still draws.
            run.RunUntil("game.phase", 3);
            run.AssertValues("game.staleRoomCActive=1");
            var roomCSprites = run.ShownSprites;
            Assert.Contains(roomCSprites, cell => cell.X == 16 && cell.Y == 16); // Hero (resident)
            Assert.Contains(roomCSprites, cell => cell.X == 104 && cell.Y == 64); // Wisp (unspawned union case -> resident)
            Assert.DoesNotContain(roomCSprites, cell => cell.X == 56 && cell.Y == 64); // Stale Bat (2-scene guard)
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private const string Source = """
        import RetroSharp.Portable2D;

        SceneAsset RoomA = Scene.Load("room_a.tmj");
        SceneAsset RoomB = Scene.Load("room_b.tmj");
        SceneAsset RoomC = Scene.Load("room_c.tmj");

        SpriteAsset HeroArt = Sprite.Asset("hero.png", 8, 8);
        SpriteAsset SlimeArt = Sprite.Asset("slime.png", 8, 8);
        SpriteAsset BatArt = Sprite.Asset("bat.png", 8, 8);
        SpriteAsset WispArt = Sprite.Asset("wisp.png", 8, 8);
        SpriteAsset VillagerArt = Sprite.Asset("villager.png", 8, 8);

        struct Slime : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; }
            void Draw(i16 screenX, i16 screenY) { Sprite.Draw(SlimeArt, screenX, screenY, 0); }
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

        struct GuardGame : IGame, ISceneLoaded
        {
            ActorSlots<Foe, 4> foes;
            bool villagerActive;
            u8 ticks;
            u8 phase;
            bool wispActive;
            bool staleSlimeActive;
            bool staleRoomCActive;

            void Start()
            {
                villagerActive = true;
                Scene.Activate(RoomA);
            }

            void OnSceneLoaded()
            {
                if (Scene.IsActive(RoomA))
                {
                    // Place an unspawned Wisp case manually into slot 3: it has no Tiled spawn scope, so it stays resident and draws.
                    Wisp wisp;
                    wisp.Spawn(104, 32);
                    foes.slots[3] = wisp;
                    wispActive = foes.slots[3].IsActive();
                }
                else if (Scene.IsActive(RoomB))
                {
                    // Simulate a RoomA-only Slime left active across the switch into RoomB.
                    Slime stale;
                    stale.Spawn(40, 32);
                    foes.slots[3] = stale;
                    staleSlimeActive = foes.slots[3].IsActive();
                }
                else if (Scene.IsActive(RoomC))
                {
                    // Simulate Bat (RoomA+RoomB) left active in RoomC alongside a code-placed Wisp (resident).
                    Bat staleBat;
                    staleBat.Spawn(56, 64);
                    foes.slots[0] = staleBat;
                    Wisp wisp;
                    wisp.Spawn(104, 64);
                    foes.slots[1] = wisp;
                    staleRoomCActive = foes.slots[0].IsActive() && foes.slots[1].IsActive();
                }
            }

            void Update()
            {
                foes.SpawnLayer(RoomA, "foes", 0, 0);
                foes.SpawnLayer(RoomB, "foes", 0, 0);
                foes.SpawnLayer(RoomC, "foes", 0, 0);
                ticks += 1;
                if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 4)
                {
                    phase = 1;
                    Scene.Activate(RoomB);
                    ticks = 0;
                }
                else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 4)
                {
                    phase = 2;
                    Scene.Activate(RoomC);
                    ticks = 0;
                }
                else if (phase == 2 && Scene.IsActive(RoomC) && ticks >= 4)
                {
                    phase = 3;
                }
            }

            void Draw()
            {
                Sprite.Draw(HeroArt, 16, 16, 0);
                foes.Draw(0, 0);
                if (Scene.IsActive(RoomA) && villagerActive)
                {
                    Sprite.Draw(VillagerArt, 88, 32, 0);
                }
            }
        }

        void Main()
        {
            GuardGame game;
            Game.Run(ref game);
        }
        """;

    private static string FixtureDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-residency-guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
        TestPng.Write(Path.Combine(directory, "hero.png"), 8, 8, (x, y) => x is >= 1 and <= 6 && y is >= 1 and <= 6 ? ((byte)240, (byte)240, (byte)240) : null);
        TestPng.Write(Path.Combine(directory, "slime.png"), 8, 8, (x, y) => x is >= 2 and <= 5 && y is >= 2 and <= 5 ? ((byte)80, (byte)220, (byte)80) : null);
        TestPng.Write(Path.Combine(directory, "bat.png"), 8, 8, (x, y) => x == y || x + y == 7 ? ((byte)220, (byte)80, (byte)220) : null);
        TestPng.Write(Path.Combine(directory, "wisp.png"), 8, 8, (x, y) => (x + y) % 2 == 0 ? ((byte)180, (byte)180, (byte)240) : null);
        TestPng.Write(Path.Combine(directory, "villager.png"), 8, 8, (x, y) => x == 3 || y == 3 ? ((byte)80, (byte)180, (byte)240) : null);
        File.WriteAllText(Path.Combine(directory, "room_a.tmj"), MapJson(("Slime", 40, 32), ("Bat", 56, 32)));
        File.WriteAllText(Path.Combine(directory, "room_b.tmj"), MapJson(("Bat", 56, 48)));
        File.WriteAllText(Path.Combine(directory, "room_c.tmj"), MapJson());
        return directory;
    }

    private static string MapJson(params (string Kind, int X, int Y)[] objects)
    {
        var tiles = Enumerable.Repeat(1, 32 * 30).ToArray();
        var map = new
        {
            compressionlevel = -1,
            height = 30,
            infinite = false,
            layers = new object[]
            {
                new { data = tiles, height = 30, id = 1, name = "scene", opacity = 1, type = "tilelayer", visible = true, width = 32, x = 0, y = 0 },
                new
                {
                    draworder = "topdown",
                    id = 2,
                    name = "foes",
                    objects = objects.Select((obj, index) => (object)new
                    {
                        height = 8,
                        id = index + 1,
                        name = obj.Kind.ToLowerInvariant(),
                        rotation = 0,
                        type = obj.Kind,
                        visible = true,
                        width = 8,
                        x = obj.X,
                        y = obj.Y,
                    }).ToArray(),
                    opacity = 1,
                    type = "objectgroup",
                    visible = true,
                    x = 0,
                    y = 0,
                },
            },
            nextlayerid = 3,
            nextobjectid = objects.Length + 1,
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
}
