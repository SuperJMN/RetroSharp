namespace RetroSharp.TestSupport;

using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// A Tiled spawn whose object carries the bool property <c>remembered</c> stays defeated when its scene is activated
/// again (#3707): <c>pool.Defeat</c> on it lasts across activations, kept in the scenes' memory, so <c>Scene.Forget()</c>
/// brings it back and <c>Save</c> holds it. An unmarked spawn comes back with its scene. Each target project derives a
/// sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class RememberedSpawnTests
{
    internal abstract ITargetUnderTest Target { get; }

    // A game Game.Run runs over Stage, which it activates once it loads its save, through a window from 200 to 360. Two
    // pool types fill from it: Walkers stand at 220, 300 and 320, marked remembered, and at 240, unmarked, and a Bat,
    // marked, at 280 in a layer of its own. Three frames after each completed activation the game notes which came in, a
    // bit each: 1 the Walker at 220, 2 at 240, 4 at 300, 8 at 320, 16 the Bat. After the first it defeats every one but
    // the Walker at 220 unless its save loaded, and activates Stage again; after the second it stores, forgets what the
    // scenes remember and activates Stage again; after the third it is done. It changes a remembered cell with
    // Scene.SetTile, so its scenes' memory holds a cell beside the spawns' bits.
    internal const string Source = """
        import RetroSharp.Portable2D;

        SceneAsset Stage = Scene.Load("spawns.tmj");

        struct Progress { u8 stored; }

        struct Walker : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
            void Spawn(i16 spawnX, i16 spawnY) { x = spawnX; y = spawnY; live = true; }
        }

        struct Bat : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
            void Spawn(i16 spawnX, i16 spawnY) { x = spawnX; y = spawnY; live = true; }
        }

        struct KeepGame : IGame, ISceneLoaded
        {
            ActorSlots<Walker, 4> enemies;
            ActorSlots<Bat, 1> bats;
            Progress progress;
            bool loaded;
            bool changed;
            u8 loads;
            u8 frames;
            u8 arrived;
            u8 back;
            u8 forgotten;
            u8 done;

            void Start()
            {
                loaded = Save.Load(ref progress);
                Scene.Activate(Stage);
            }

            void OnSceneLoaded()
            {
                loads += 1;
                frames = 0;
            }

            u8 Present()
            {
                u8 present = 0;
                for (u8 slot in 0..countof(enemies.slots))
                {
                    if (enemies.slots[slot].IsActive())
                    {
                        i16 x = enemies.slots[slot].X();
                        if (x == 220) { present |= 1; }
                        if (x == 240) { present |= 2; }
                        if (x == 300) { present |= 4; }
                        if (x == 320) { present |= 8; }
                    }
                }

                if (bats.slots[0].IsActive()) { present |= 16; }
                return present;
            }

            void Update()
            {
                enemies.SpawnWindow(Stage, "enemies", 0, 0, 200, 160);
                bats.SpawnWindow(Stage, "bats", 0, 0, 200, 160);
                frames += 1;
                if (frames != 3 || done != 0) { return; }
                if (loads == 1)
                {
                    arrived = Present();
                    if (!loaded)
                    {
                        changed = Scene.SetTile(0, 0, "ground");
                        for (u8 slot in 0..countof(enemies.slots))
                        {
                            if (enemies.slots[slot].IsActive() && enemies.slots[slot].X() != 220)
                            {
                                enemies.Defeat(slot);
                                enemies.slots[slot].live = false;
                            }
                        }

                        if (bats.slots[0].IsActive())
                        {
                            bats.Defeat(0);
                            bats.slots[0].live = false;
                        }
                    }

                    Scene.Activate(Stage);
                }
                else if (loads == 2)
                {
                    back = Present();
                    progress.stored = 1;
                    Save.Store(progress);
                    Scene.Forget();
                    Scene.Activate(Stage);
                }
                else
                {
                    forgotten = Present();
                    done = 1;
                }
            }

            void Draw() { }
        }

        void Main()
        {
            KeepGame game;
            Game.Run(ref game);
        }
        """;

    // Stage: the game's Walkers, three marked remembered and one not, and moreMarked marked Walkers from 400 on, which
    // the game's window never reaches; a marked Bat in the layer 'bats'; and a remembered cell at the scene's top-left
    // corner, its tileset's one tile, named 'ground'. A marked spawn's bit follows the marked spawns before it, pool type
    // after pool type and in world X order within one, so the Walker the game spares takes the first bit, the bit the
    // Bat's would take if the second pool type's bits started again from it, and with 7 more Walkers the Bat takes the
    // eleventh, in the second byte.
    internal static string Directory(int moreMarked = 7)
    {
        var map = JsonNode.Parse(ActorSpawnProgram.WorldMap(
        [
            ActorSpawnProgram.Spawn(1, "Walker", 220, 20, ("remembered", true)),
            ActorSpawnProgram.Spawn(2, "Walker", 240, 20),
            ActorSpawnProgram.Spawn(3, "Walker", 300, 20, ("remembered", true)),
            ActorSpawnProgram.Spawn(4, "Walker", 320, 20, ("remembered", true)),
            .. Enumerable.Range(0, moreMarked).Select(index => ActorSpawnProgram.Spawn(5 + index, "Walker", 400 + 2 * index, 20, ("remembered", true))),
        ]))!;
        map["tilesets"]![0]!["tiles"] = JsonNode.Parse("""
            [ { "id": 0, "properties": [
              { "name": "name", "type": "string", "value": "ground" },
              { "name": "remembered", "type": "bool", "value": true } ] } ]
            """);
        map["layers"]![0]!["data"]![0] = 1;
        map["layers"]!.AsArray().Add(JsonNode.Parse(
            $$"""{ "name": "bats", "type": "objectgroup", "objects": [ {{System.Text.Json.JsonSerializer.Serialize(ActorSpawnProgram.Spawn(100, "Bat", 280, 20, ("remembered", true)))}} ] }"""));
        return ActorSpawnProgram.WorldDirectory(map.ToJsonString());
    }

    [Fact]
    public void A_defeated_spawn_marked_remembered_stays_defeated_until_the_scenes_are_forgotten_and_a_save_holds_it()
    {
        var build = Target.Build(Source, Directory());

        var newCartridge = Target.Run(build);
        newCartridge.RunUntil("game.done", 1);
        // Every spawn comes in; of those defeated only the unmarked Walker comes back, beside the marked one the game
        // spared; after Scene.Forget every one does.
        newCartridge.AssertValues("game.loaded=0 game.changed=1 game.arrived=31 game.back=3 game.forgotten=31");

        // The store before Scene.Forget held the marked spawns defeated: after a power cycle they stay away.
        var next = Target.Run(build, newCartridge.Battery!);
        next.RunUntil("game.done", 1);
        next.AssertValues("game.loaded=1 game.arrived=3 game.back=3 game.forgotten=31");
        Assert.Equal(0, newCartridge.Resets + next.Resets);
    }

    // The save holds the marks' bytes in its size, as it holds the remembered cells': a build whose maps mark spawns in
    // another number of bytes, 1 for 4 marks where the store held 2 for 11, reads the save as no save.
    [Fact]
    public void A_save_of_a_build_that_marks_spawns_in_another_number_of_bytes_loads_as_no_save()
    {
        var stored = Target.Run(Target.Build(Source, Directory()));
        stored.RunUntil("game.done", 1);

        var fewer = Target.Run(Target.Build(Source, Directory(moreMarked: 0)), stored.Battery!);
        fewer.RunUntil("game.done", 1);

        fewer.AssertValues("game.loaded=0 game.arrived=31");
    }
}
