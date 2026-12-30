namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;
using System.Text.Json;
using RetroSharp.Sdk.CompilerModel;

// A program that fills an ActorSlots pool of a two-case union from a Tiled object layer through
// pool.SpawnWindow, moves its camera through a script, and counts every frame whose pool
// disagrees with the lifecycle a player expects: a spawn comes in when the window reaches it, into
// the first free slot, as its kind's case with the authored fields over zero and its Spawn(x, y)
// run last; an actor stays in its slot while its spawn is in the window, wherever it is; once its
// spawn is outside the window, an actor more than 16 px past the window leaves its slot and one
// within stays, a frame after it passed the margin or the window left the spawn, since the scan,
// which runs after the release, says whether the window shows the spawn; a spawn whose actor left, or that the game made inactive, comes in again once the
// window has left it and come back, also when the window left it to the right or skipped its page;
// and a defeated spawn never comes back.
//
// The window is 128 px wide from the camera X on every target, so the script means the same on
// each. Spawns, in world X order: Walker 40 (hp 3, speed -2, armored), Walker 60 (nothing
// authored), Bat 100 (wing 7, drift -300), Walker 120 (hp 9), Walker 300 (hp 200), Bat 520 (wing 1).
// The map lists them in another order, which the SDK sorts.
internal static class ActorSpawnProgram
{
    internal const string MapFileName = "spawns.tmj";

    // Finds and counts the actors of arena.enemies, whatever their type.
    private const string Helpers = """
        // The slot whose active actor stands at x, or 255.
        inline u8 SlotAt(Arena arena, i16 x)
        {
            u8 found = 255;
            for (u8 slot in 0..countof(arena.enemies.slots))
            {
                if (arena.enemies.slots[slot].IsActive() && arena.enemies.slots[slot].X() == x)
                {
                    found = slot;
                }
            }

            return found;
        }

        inline u8 ActiveCount(Arena arena)
        {
            u8 count = 0;
            for (u8 slot in 0..countof(arena.enemies.slots))
            {
                if (arena.enemies.slots[slot].IsActive())
                {
                    count += 1;
                }
            }

            return count;
        }
        """;

    internal const string Declarations = """
        interface ISpawnedActor : IActor
        {
            void MoveTo(i16 newX);
            void Retire();
        }

        struct Walker : ISpawnedActor
        {
            i16 x;
            i16 y;
            u8 hp;
            i8 speed;
            i8 vx;
            bool armored;
            bool live;
            u8 hpAtSpawn;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
            void MoveTo(i16 newX) { x = newX; }
            void Retire() { live = false; }
            void Spawn(i16 spawnX, i16 spawnY)
            {
                x = spawnX;
                y = spawnY;
                live = true;
                hpAtSpawn = hp;
            }
        }

        struct Bat : ISpawnedActor
        {
            i16 x;
            i16 y;
            u8 wing;
            i16 drift;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
            void MoveTo(i16 newX) { x = newX; }
            void Retire() { live = false; }
            void Spawn(i16 spawnX, i16 spawnY)
            {
                x = spawnX;
                y = spawnY + drift;
                live = true;
            }
        }

        union EnemySlot(Walker, Bat) : ISpawnedActor;

        struct Arena
        {
            ActorSlots<EnemySlot, 3> enemies;
        }

        inline pure u8 KindOf(EnemySlot actor) => actor switch { Walker walker => 1, Bat bat => 2 };
        inline pure u8 HpOf(EnemySlot actor) => actor switch { Walker walker => walker.hp, Bat bat => 0 };
        inline pure u8 HpAtSpawnOf(EnemySlot actor) => actor switch { Walker walker => walker.hpAtSpawn, Bat bat => 0 };
        inline pure i8 SpeedOf(EnemySlot actor) => actor switch { Walker walker => walker.speed, Bat bat => 0 };
        inline pure bool ArmoredOf(EnemySlot actor) => actor switch { Walker walker => walker.armored, Bat bat => false };
        inline pure u8 WingOf(EnemySlot actor) => actor switch { Walker walker => 0, Bat bat => bat.wing };
        inline pure i16 DriftOf(EnemySlot actor) => actor switch { Walker walker => 0, Bat bat => bat.drift };

        """;

    // Each frame of the script: the camera X, the X of every actor expected in the pool after the
    // spawn call, the checks of their fields, and what the game then does.
    private static readonly Step[] Steps =
    [
        // Four spawns are in the window and three slots: the first three in world X order come in,
        // each into the first free slot.
        new(0, [40, 60, 100], [InSlot(0, Walker(40, hp: 3, speed: -2, armored: true)), InSlot(1, Walker(60, hp: 0, speed: 0, armored: false)), InSlot(2, Bat(100, wing: 7, y: 10 - 300))], Move(60, 200)),
        // Walker 60 lies past the margin, but the window shows its spawn: it stays in its slot.
        new(0, [40, 200, 100], [InSlot(1, Walker(200, hp: 0, speed: 0, armored: false))], Move(40, 34)),
        // The window from 50 leaves Walker 40's spawn; its actor at 34 lies 16 px left of the window
        // and stays, and Walker 60's stays while its spawn is in view.
        new(50, [34, 200, 100], [], Move(34, 33)),
        // One more pixel and, with its spawn out of view, the actor leaves its slot a frame later,
        // which takes the next armed spawn.
        new(50, [33, 200, 100], [], ""),
        new(50, [120, 200, 100], [InSlot(0, Walker(120, hp: 9, speed: 0, armored: false))], ""),
        // The window from 200 leaves every spawn of the first page; the last frame's scan found
        // Walker 120's and the Bat's in the window, so their actors stay one more frame.
        new(200, [120, 200, 100], [], ""),
        // Then the actors past the margin leave, Walker 60's at 200 stays, and Walker 300 comes into
        // the first free slot.
        new(200, [300, 200], [InSlot(0, Walker(300, hp: 200, speed: 0, armored: false))], Move(200, 343)),
        // 343 is within 16 px of the window's right edge (328): the actor stays; one more and it
        // leaves, a frame later.
        new(200, [300, 343], [], Move(343, 344)),
        new(200, [300, 344], [], ""),
        new(200, [300], [], Defeat(300)),
        // Walker 300 is defeated: it does not come back while the window shows it.
        new(200, [], [], ""),
        // Back at the start, the first three come in again with their authored fields.
        new(0, [40, 60, 100], [Walker(40, hp: 3, speed: -2, armored: true), Walker(60, hp: 0, speed: 0, armored: false)], Retire(100)),
        // The game made the Bat inactive without defeating it: its spawn waits while the window shows
        // it, and the free slot takes the next armed spawn.
        new(0, [40, 60, 120], [], ""),
        // The window leaves the waiting Bat to the right, and Walker 120's spawn with it, whose actor
        // leaves past the margin, a frame later...
        new(-40, [40, 60, 120], [], ""),
        new(-40, [40, 60], [], ""),
        // ...so the Bat comes in again on return, though no scan saw it outside the window.
        new(0, [40, 60, 100], [Bat(100, wing: 7, y: 10 - 300)], Retire(40)),
        new(0, [60, 100, 120], [], ""),
        // A window on the next page skips the waiting spawns of the first one, and Walker 300 stays
        // defeated...
        new(270, [60, 100, 120], [], ""),
        new(270, [], [], ""),
        // ...which come in again on return.
        new(0, [40, 60, 100], [], ""),
        // The third page's Bat, once the first page's actors left.
        new(450, [40, 60, 100], [], ""),
        new(450, [520], [Bat(520, wing: 1, y: 50)], ""),
    ];

    internal static string Source() => Build(Declarations, Steps);

    // The same pool and script, with Walker's Spawn taken from a body of ISpawnedActor, which calls Walker's Place, and
    // Bat, which conforms to the same interface, keeping its own Spawn, which alone adds Bat's drift (#3053).
    internal static string InterfaceSpawnSource() => Build(InterfaceSpawnDeclarations, Steps);

    internal static string InterfaceSpawnDeclarations => Replaced(
        Replaced(WalkerPlaces(Declarations), "    void Retire();\n}", "    void Retire();\n    void Place(i16 px, i16 py);\n    void Spawn(i16 spawnX, i16 spawnY) { Place(spawnX, spawnY); }\n}"),
        "    void Spawn(i16 spawnX, i16 spawnY)\n    {\n        x = spawnX;\n        y = spawnY + drift;",
        "    void Place(i16 px, i16 py) { }\n    void Spawn(i16 spawnX, i16 spawnY)\n    {\n        x = spawnX;\n        y = spawnY + drift;");

    // Walker's Spawn renamed Place, so Walker declares no Spawn of its own.
    internal static string WalkerPlaces(string declarations) => Replaced(
        declarations,
        "    void Spawn(i16 spawnX, i16 spawnY)\n    {\n        x = spawnX;\n        y = spawnY;\n        live = true;\n        hpAtSpawn = hp;",
        "    void Place(i16 spawnX, i16 spawnY)\n    {\n        x = spawnX;\n        y = spawnY;\n        live = true;\n        hpAtSpawn = hp;");

    internal static string Replaced(string text, string old, string replacement) =>
        text.Contains(old, StringComparison.Ordinal)
            ? text.Replace(old, replacement, StringComparison.Ordinal)
            : throw new InvalidOperationException($"The program has no '{old}' to replace.");

    // The same pool through a window 20 px right of the camera and wider than a page on every target
    // (Viewport.Width + 140: 300 px on Game Boy, 396 on NES and Master System), whose arguments the
    // generated code takes into locals of the call and splits into page and offset.
    internal static string WideWindowSource() => Build(
        Declarations,
        WideWindowSteps,
        "arena.enemies.SpawnWindow(Stage, \"enemies\", camera, cameraY, 20, Viewport.Width + 140);");

    private static readonly Step[] WideWindowSteps =
    [
        // The window holds Walker 300 too, but the three slots take the first three spawns.
        new(0, [40, 60, 100], [InSlot(0, Walker(40, hp: 3, speed: -2, armored: true)), InSlot(1, Walker(60, hp: 0, speed: 0, armored: false)), InSlot(2, Bat(100, wing: 7, y: 10 - 300))], Retire(60)),
        // Walker 60's spawn waits while the window shows it, and the free slot takes Walker 120.
        new(0, [40, 100, 120], [InSlot(1, Walker(120, hp: 9, speed: 0, armored: false))], ""),
        // The window starts at 320 and reaches the third page: the first page's actors leave, a frame
        // later, Walker 300 lies left of the window, and the Bat at 520 comes into the first slot.
        new(300, [40, 100, 120], [], ""),
        new(300, [520], [InSlot(0, Bat(520, wing: 1, y: 50))], ""),
        // Back left of the start: the first three spawns come in again, Walker 60 too, the third once
        // the Bat at 520 left the first slot.
        new(-10, [520, 40, 60], [InSlot(1, Walker(40, hp: 3, speed: -2, armored: true)), InSlot(2, Walker(60, hp: 0, speed: 0, armored: false))], ""),
        new(-10, [40, 60, 100], [InSlot(1, Walker(40, hp: 3, speed: -2, armored: true)), InSlot(2, Walker(60, hp: 0, speed: 0, armored: false)), InSlot(0, Bat(100, wing: 7, y: 10 - 300))], ""),
    ];

    // The two searches of the lifecycle on a pool of eight slots, each once where what it looks for
    // is in the first slot and once where it is in the last: ActorSpawning.FreeSlot, the first slot
    // that holds no actor, and ActorSpawning.TakeClaim, the slot of the next claimed spawn, whose
    // spawns every other slot holds. Each pass runs twice, so an interrupt can lengthen only one of
    // the spans it marks (CodegenRun.SpanCycles takes the cheapest).
    internal const string SearchCostSource = """
        import RetroSharp.Portable2D;

        struct Walker : IActor
        {
            i16 x;
            i16 y;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
        }

        void Main()
        {
            u8 done = 0;
            u8 mark = 0;
            i8 freeFirst = 0;
            i8 freeLast = 0;
            i8 claimFirst = 0;
            i8 claimLast = 0;
            ActorSlots<Walker, 8> pool;
            ActorSpawns<8, 8, 1> spawns;
            for (u8 pass in 0..2)
            {
                for (u8 slot in 0..8)
                {
                    spawns.origin[slot] = 0;
                    spawns.state[slot] = 2;
                    pool.slots[slot].live = slot != 0;
                }

                mark = 1;
                freeFirst = ActorSpawning.FreeSlot<Walker, 8, 8, 1>(pool, spawns);
                mark = 2;
                pool.slots[0].live = true;
                pool.slots[7].live = false;
                mark = 3;
                freeLast = ActorSpawning.FreeSlot<Walker, 8, 8, 1>(pool, spawns);
                mark = 4;
                for (u8 slot in 0..8)
                {
                    spawns.origin[slot] = slot + 1;
                }

                spawns.state[0] = 3;
                spawns.claimed = 1;
                mark = 5;
                claimFirst = ActorSpawning.TakeClaim<8, 8, 1>(ref spawns);
                mark = 6;
                spawns.state[7] = 3;
                spawns.claimed = 1;
                mark = 7;
                claimLast = ActorSpawning.TakeClaim<8, 8, 1>(ref spawns);
                mark = 8;
            }

            done = 1;
            while (true) { }
        }
        """;

    // Each search stops at what it looks for: finding it in the first slot costs less than half of
    // finding it in the last, past seven others. A search that went on through every slot would cost
    // about the same in both.
    internal static void AssertSearchesStopEarly<TMachine>(CodegenRun<TMachine> run)
    {
        run.AssertValues("freeFirst=0 freeLast=7 claimFirst=0 claimLast=7");
        foreach (var (search, first, last) in new[] { ("FreeSlot", 1, 3), ("TakeClaim", 5, 7) })
        {
            var atFirst = run.SpanCycles(first);
            var atLast = run.SpanCycles(last);
            Xunit.Assert.True(
                atFirst * 2 < atLast,
                $"{run.Target}: ActorSpawning.{search} took {atFirst} cycles to find the first slot and {atLast} to find the last; it no longer stops at what it looks for.");
        }
    }

    // A pool of a single class, ActorSlots<Walker, 2>, filled from SingleTypeMap: three Walkers at
    // 40 (hp 3), 60 and 200 (hp 9), with an enum and a nested struct field. A slot of a single type
    // is written field by field, so the script checks that each placement starts from zero (Spawn
    // counts its calls in motion.ticks), that a slot the margin releases is emptied before the scan
    // of the same frame, that a defeated Walker never returns, and that one the game retires through
    // pool.Retire returns as one it made inactive does.
    internal static string SingleTypeSource() => Build(SingleTypeDeclarations, SingleTypeSteps);

    private const string SingleTypeDeclarations = """
        enum Mode { Idle, Walking }

        struct Motion
        {
            i16 vx;
            u8 ticks;
        }

        struct Walker : IActor
        {
            i16 x;
            i16 y;
            u8 hp;
            Mode mode;
            Motion motion;
            bool live;
            u8 hpAtSpawn;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
            void MoveTo(i16 newX) { x = newX; }
            void Retire() { live = false; }
            void Spawn(i16 spawnX, i16 spawnY)
            {
                x = spawnX;
                y = spawnY;
                live = true;
                mode = Mode.Walking;
                hpAtSpawn = hp;
                motion.ticks += 1;
            }
        }

        struct Arena
        {
            ActorSlots<Walker, 2> enemies;
        }
        """;

    private static readonly Step[] SingleTypeSteps =
    [
        // Walker 40 takes slot 0 and Walker 60 slot 1; the game then makes Walker 40 inactive,
        // which leaves its fields in slot 0.
        new(0, [40, 60], [InSlot(0, Single(40, hp: 3)), InSlot(1, Single(60, hp: 0))], Retire(40)),
        new(0, [60], [], Move(60, 150)),
        // Past the margin, but its spawn is in view: it stays in its slot.
        new(0, [150], [InSlot(1, Single(150, hp: 0))], ""),
        // The window leaves its spawn too: slot 1 is emptied, a frame later.
        new(300, [150], [], ""),
        new(300, [], [], ""),
        // Walker 200 comes into slot 0, from zero, not over what Walker 40 left there.
        new(100, [200], [InSlot(0, Single(200, hp: 9))], ""),
        // Back at the start Walker 40 comes into slot 1; a frame later Walker 200 leaves its slot,
        // which is emptied before the scan of the same frame, so Walker 60 comes in at once.
        new(0, [200, 40], [InSlot(1, Single(40, hp: 3))], ""),
        new(0, [40, 60], [InSlot(1, Single(40, hp: 3)), InSlot(0, Single(60, hp: 0))], Defeat(40)),
        new(0, [60], [], ""),
        new(300, [60], [], ""),
        new(300, [], [], ""),
        // The defeated Walker 40 never comes back.
        new(0, [60], [Single(60, hp: 0)], ""),
        // The game retires Walker 60 through the pool without defeating it: its spawn waits while
        // the window shows it, and comes in again once the window has left it and come back.
        new(0, [60], [], PoolRetire(60)),
        new(0, [], [], ""),
        new(300, [], [], ""),
        new(0, [60], [Single(60, hp: 0)], ""),
        // The window from 70 leaves its spawn, and its actor, moved to 50, past the margin, stays for a frame; back at the
        // start before it leaves, it stays where it is, not placed again at its spawn, and the free slot takes no second
        // Walker 60.
        new(70, [60], [], Move(60, 50)),
        new(70, [50], [], ""),
        new(0, [50], [], ""),
    ];

    // A zone two screens tall (#3706): 60 rows, 480 px, twice the NES playfield and more than twice the Game Boy's and
    // the Master System's, filled through pool.SpawnLayer. Walker 40 stands at its top (Y 16) and Walker 60 near its
    // bottom (Y 400). The camera stays at X 0, where the window's columns hold both, and moves only down and up, so its
    // rows alone decide what comes in and what leaves. Each step's camera Y is written over Viewport.Height, so the
    // script means the same on every target.
    internal static string TallSource() => Build(SingleTypeDeclarations, TallSteps, """arena.enemies.SpawnLayer(Stage, "enemies", camera, cameraY);""");

    // The first two steps through pool.SpawnWindow, whose rows are the playfield's from the camera Y it takes.
    internal static string TallWindowSource() => Build(SingleTypeDeclarations, TallSteps[..2], """arena.enemies.SpawnWindow(Stage, "enemies", camera, cameraY, 0, 128);""");

    internal static string TallDirectory() => MapDirectory(Map(80, 60, [Spawn(1, "Walker", 40, 16, ("hp", 3)), Spawn(2, "Walker", 60, 400)]));

    private static readonly Step[] TallSteps =
    [
        // The window's last row is one above Walker 60, and Walker 40 lies well above its first (144 px on NES): neither
        // is in the pool.
        new(0, [], [], "", CameraY: "400 - Viewport.Height"),
        // The camera reaches Walker 60's row, which comes in at the window's bottom edge.
        new(0, [60], [InSlot(0, Single(60, hp: 0, y: 400))], "", CameraY: "401 - Viewport.Height"),
        // 16 px below the window's last row the actor stays; one more and it leaves, a frame later.
        new(0, [60], [], "", CameraY: "385 - Viewport.Height"),
        new(0, [60], [], "", CameraY: "384 - Viewport.Height"),
        new(0, [], [], "", CameraY: "384 - Viewport.Height"),
        // At the top, Walker 60 lies more than 16 px below the window and leaves; Walker 40 lies one row above it.
        new(0, [], [], "", CameraY: "17"),
        // The camera reaches Walker 40's row, which comes in at the window's top edge.
        new(0, [40], [InSlot(0, Single(40, hp: 3, y: 16))], "", CameraY: "16"),
        // 16 px above the window's first row the actor stays; one more and it leaves, a frame later.
        new(0, [40], [], "", CameraY: "32"),
        new(0, [40], [], "", CameraY: "33"),
        new(0, [], [], "", CameraY: "33"),
        // The window left the spawn on Y, so it comes in again on return.
        new(0, [40], [Single(40, hp: 3, y: 16)], PoolRetire(40), CameraY: "16"),
        // Retired in view, the spawn waits while the window shows it...
        new(0, [], [], "", CameraY: "16"),
        // ...and comes in again once the window has left it, while Walker 60 comes back at the bottom
        // and leaves a frame after the window left its spawn.
        new(0, [60], [Single(60, hp: 0, y: 400)], "", CameraY: "480 - Viewport.Height"),
        new(0, [40, 60], [], "", CameraY: "16"),
        new(0, [40], [Single(40, hp: 3, y: 16)], "", CameraY: "16"),
    ];

    // A Walker 32 px wide and tall at (40, 16) in a zone two screens tall, filled through pool.SpawnLayer: the layer's
    // margin is its largest object's size, so the actor stays until all of it lies 32 px outside the window, on X and
    // on Y, and, wherever it is, while the window shows its spawn.
    internal static string WideActorSource() => Build(SingleTypeDeclarations, WideActorSteps, """arena.enemies.SpawnLayer(Stage, "enemies", camera, cameraY);""");

    internal static string WideActorDirectory() => MapDirectory(Map(80, 60, [Sized(Spawn(1, "Walker", 40, 16, ("hp", 3)), 32, 32)]));

    private static readonly Step[] WideActorSteps =
    [
        new(0, [40], [InSlot(0, Single(40, hp: 3, y: 16))], ""),
        // The window from 72 leaves the spawn and the actor's last column; its first column lies 32 px left of the window,
        // and it stays, frame after frame. One more pixel and it leaves, a frame later; back in view before then, it
        // stays, the spawn's only actor.
        new(72, [40], [], ""),
        new(72, [40], [], ""),
        new(73, [40], [], ""),
        new(0, [40], [], ""),
        new(73, [40], [], ""),
        new(73, [], [], ""),
        new(0, [40], [Single(40, hp: 3, y: 16)], ""),
        // The same on Y: its first row lies 32 px above the window's from row 48, and it stays; one more row and it leaves,
        // a frame later.
        new(0, [40], [], "", CameraY: "48"),
        new(0, [40], [], "", CameraY: "48"),
        new(0, [40], [], "", CameraY: "49"),
        new(0, [], [], "", CameraY: "49"),
        // Back in view, it drops far below the window, which shows its spawn: it stays in its slot.
        new(0, [40], [Single(40, hp: 3, y: 16)], Drop(40, 400)),
        new(0, [40], [InSlot(0, Single(40, hp: 3, y: 400))], ""),
    ];

    // A zone two screens tall whose Walker 40 lies at Y 300, below row 256, where the window's rows reach it through the
    // second band of 256 rows they cover, and Walker 50 at Y 250, in the first band, which the window's first pass reads:
    // the window's first row lies above row 250 on every target. Retired in view, both spawns wait while the window still
    // shows them, then the window leaves for the top rows, where its rows lie in the first band only and above Walker 50,
    // and comes back: both spawns come in again.
    internal static string BandSource() => Build(SingleTypeDeclarations, BandSteps, """arena.enemies.SpawnLayer(Stage, "enemies", camera, cameraY);""");

    internal static string BandDirectory() => MapDirectory(Map(80, 60, [Spawn(1, "Walker", 40, 300, ("hp", 3)), Spawn(2, "Walker", 60, 16), Spawn(3, "Walker", 50, 250)]));

    private static readonly Step[] BandSteps =
    [
        // The window's last row is Walker 40's, and its first lies above row 256: the first pass brings Walker 50 into the
        // first slot, and the second Walker 40 into the next.
        new(0, [40, 50], [InSlot(1, Single(40, hp: 3, y: 300)), InSlot(0, Single(50, hp: 0, y: 250))], PoolRetire(40) + PoolRetire(50), CameraY: "301 - Viewport.Height"),
        new(0, [], [], "", CameraY: "301 - Viewport.Height"),
        // The window's rows lie above row 250, and Walker 60 comes in at their top.
        new(0, [60], [Single(60, hp: 0, y: 16)], "", CameraY: "0"),
        // Back down, Walker 50 comes in through the first pass, and Walker 40 once Walker 60 left,
        // a frame after the window left its spawn.
        new(0, [60, 50], [Single(50, hp: 0, y: 250)], "", CameraY: "301 - Viewport.Height"),
        new(0, [40, 50], [Single(40, hp: 3, y: 300), Single(50, hp: 0, y: 250)], "", CameraY: "301 - Viewport.Height"),
        // Dropped far below the window while its spawn is in view, Walker 40 stays in its slot, frame after frame; the
        // game then retires it.
        new(0, [40, 50], [], Drop(40, 600), CameraY: "301 - Viewport.Height"),
        new(0, [40, 50], [Single(40, hp: 3, y: 600)], "", CameraY: "301 - Viewport.Height"),
        new(0, [40, 50], [Single(40, hp: 3, y: 600)], PoolRetire(40), CameraY: "301 - Viewport.Height"),
        new(0, [50], [], Move(50, -40), CameraY: "301 - Viewport.Height"),
        // Walker 50's actor lies past the margin, left of the window, whose first row lies one below its spawn, in the
        // band the first pass reads: it stays for a frame. Back in the window before it leaves, the free slot takes no
        // second Walker 50 once the window shows its spawn again, and the retired Walker 40, still in the window, waits.
        new(0, [-40], [], Move(-40, 50), CameraY: "251"),
        new(0, [50], [], "", CameraY: "301 - Viewport.Height"),
    ];

    // A zone 640 px tall and three bands of rows deep whose spawns lie near X 32000, 125 pages of 256 px: the bands' starts
    // then take more than 256 bytes a page each, so each start covers two pages. The window walks right from X 31500 in
    // the rows of the first two bands, one spawn at a time, then shows the top rows and the third band.
    internal static string PagesSource() => Build(SingleTypeDeclarations, PagesSteps, """arena.enemies.SpawnLayer(Stage, "enemies", camera, cameraY);""");

    internal static string PagesDirectory() => MapDirectory(Map(80, 80,
    [
        Spawn(1, "Walker", 31600, 300), Spawn(2, "Walker", 31800, 304), Spawn(3, "Walker", 32000, 310),
        Spawn(4, "Walker", 31950, 40), Spawn(5, "Walker", 100, 600),
    ]));

    private static readonly Step[] PagesSteps =
    [
        // Each spawn comes in as the window reaches it, and its actor leaves a frame after the window
        // left its spawn.
        new(31500, [31600], [], "", CameraY: "311 - Viewport.Height"),
        new(31700, [31600, 31800], [], "", CameraY: "311 - Viewport.Height"),
        new(31700, [31800], [], "", CameraY: "311 - Viewport.Height"),
        new(31900, [31800, 32000], [Single(32000, hp: 0, y: 310)], "", CameraY: "311 - Viewport.Height"),
        new(31900, [32000], [], "", CameraY: "311 - Viewport.Height"),
        new(31900, [32000, 31950], [Single(31950, hp: 0, y: 40)], "", CameraY: "0"),
        new(31900, [31950], [], "", CameraY: "0"),
        new(0, [31950, 100], [Single(100, hp: 0, y: 600)], "", CameraY: "601 - Viewport.Height"),
        new(0, [100], [], "", CameraY: "601 - Viewport.Height"),
    ];

    // A zone shorter than the screen, ten rows, whose Walker 40 lies below them at Y 300: the window's rows do not decide
    // in such a zone, so its columns bring it in, beside Walker 60 inside the zone.
    internal static string BelowSource() => Build(SingleTypeDeclarations, BelowSteps, """arena.enemies.SpawnLayer(Stage, "enemies", camera, cameraY);""");

    internal static string BelowDirectory() => MapDirectory(Map(80, 10, [Spawn(1, "Walker", 40, 300), Spawn(2, "Walker", 60, 40)]));

    private static readonly Step[] BelowSteps =
    [
        new(0, [40, 60], [Single(40, hp: 0, y: 300), Single(60, hp: 0, y: 40)], ""),
    ];

    // SpawnLayer calls over a zone two screens tall with four Walkers above row 256 and four below it: the window below
    // row 256 with the first four in its columns above its rows (span 1), the window above row 256, wholly in the first
    // band of rows, with the other four in its columns below its rows (span 2), the window below row 256 with no spawn in
    // its columns (span 3), and the window across row 256 with none in its columns (span 4).
    internal const string BandCostSource = """
        import RetroSharp.Portable2D;

        SceneAsset Stage = Scene.Load("spawns.tmj");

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

        void Main()
        {
            u8 done = 0;
            u8 mark = 0;
            ActorSlots<Walker, 4> pool;
            for (u8 pass in 0..2)
            {
                mark = 1;
                pool.SpawnLayer(Stage, "enemies", 0, 300);
                mark = 2;
                pool.SpawnLayer(Stage, "enemies", 700, 0);
                mark = 3;
                pool.SpawnLayer(Stage, "enemies", 400, 300);
                mark = 4;
                pool.SpawnLayer(Stage, "enemies", 400, 200);
                mark = 5;
            }

            done = 1;
        }
        """;

    internal static string BandCostDirectory() => MapDirectory(Map(160, 60,
    [
        Spawn(1, "Walker", 16, 40), Spawn(2, "Walker", 48, 48), Spawn(3, "Walker", 80, 56), Spawn(4, "Walker", 112, 64),
        Spawn(5, "Walker", 720, 300), Spawn(6, "Walker", 752, 310), Spawn(7, "Walker", 784, 320), Spawn(8, "Walker", 816, 330),
    ]));

    // The zone of BandCostSource with only its four Walkers below row 256, all in one band of rows.
    internal static string OneBandCostDirectory() => MapDirectory(Map(160, 60,
    [
        Spawn(5, "Walker", 720, 300), Spawn(6, "Walker", 752, 310), Spawn(7, "Walker", 784, 320), Spawn(8, "Walker", 816, 330),
    ]));

    // On a short screen (Game Boy, Game Gear), the scan reads only the bands of 256 rows the window's rows reach.
    internal static void AssertSpawnsOfAnotherBandCostNothing<TMachine>(CodegenRun<TMachine> run)
    {
        var above = run.SpanCycles(1);
        var below = run.SpanCycles(2);
        var none = run.SpanCycles(3);
        Xunit.Assert.True(
            above <= none + (none / 8) && below <= none + (none / 8),
            $"{run.Target}: SpawnLayer took {above} cycles with four spawns in the window's columns above its band of rows, {below} with four below its band, and {none} with none in its columns; the scan reads spawns of a band of rows the window does not reach.");
    }

    // On a tall screen (Master System, NES), whose window reaches two bands of 256 rows at most of its positions, and for a
    // layer whose spawns lie in one band, the scan reads the layer's spawns in one pass, wherever the window's rows lie.
    internal static void AssertAWindowAcrossTwoBandsScansOnce<TMachine>(CodegenRun<TMachine> run)
    {
        var one = run.SpanCycles(3);
        var across = run.SpanCycles(4);
        Xunit.Assert.True(
            across <= one + (one / 32),
            $"{run.Target}: SpawnLayer took {across} cycles with the window across row 256 and {one} with it below row 256, with no spawn in its columns; the scan reads the window's bands of rows one pass each.");
    }

    internal static string SingleTypeMap() => Map(SingleTypeSpawns());

    private static object[] SingleTypeSpawns() =>
    [
        Spawn(3, "Walker", 200, 30, ("hp", 9)),
        Spawn(1, "Walker", 40, 20, ("hp", 3)),
        Spawn(2, "Walker", 60, 25),
    ];

    private static Actor Single(int x, int hp, int y) => Single(x, hp) with { Conditions = [.. Single(x, hp).Conditions, $"slot.y == {y}"] };

    private static Actor Single(int x, int hp) => new(x,
    [
        $"slot.hp == {hp}",
        $"slot.hpAtSpawn == {hp}",
        "slot.motion.ticks == 1",
        "slot.motion.vx == 0",
        "slot.mode == Mode.Walking",
    ]);

    private static string Build(string declarations, Step[] steps, string spawn = "arena.enemies.SpawnWindow(Stage, \"enemies\", camera, cameraY, 0, 128);", string start = "")
    {
        declarations = WithScene(declarations);
        // Each step sets the camera and what it expects; one call site of each helper reads them, so
        // their code is paid once.
        var script = new StringBuilder();
        for (var index = 0; index < steps.Length; index++)
        {
            var step = steps[index];
            var expected = Enumerable.Range(0, 3).Select(item => item < step.Expected.Length ? step.Expected[item] : -1000).ToArray();
            script.AppendLine(CultureInfo.InvariantCulture,
                $"if (step == {index}) {{ camera = {step.Camera}; cameraY = {step.CameraY}; expectedCount = {step.Expected.Length}; expected0 = {expected[0]}; expected1 = {expected[1]}; expected2 = {expected[2]}; {step.Reset} }}");
        }

        var checks = new StringBuilder();
        var check = 100;
        for (var index = 0; index < steps.Length; index++)
        {
            var step = steps[index];
            checks.AppendLine(CultureInfo.InvariantCulture, $"if (step == {index}) {{");
            foreach (var actor in step.Actors)
            {
                checks.AppendLine(CultureInfo.InvariantCulture, $"at = SlotAt(arena, {actor.X});");
                checks.AppendLine("if (at != 255) {");
                foreach (var condition in actor.Conditions)
                {
                    var test = condition.Replace("slot", "arena.enemies.slots[at]", StringComparison.Ordinal);
                    checks.AppendLine(CultureInfo.InvariantCulture, $"if (!({test})) {{ failures += 1; lastFailure = {++check}; }}");
                }

                checks.AppendLine("}");
            }

            checks.AppendLine(step.Action);
            checks.AppendLine("}");
        }

        if (check > byte.MaxValue)
        {
            throw new InvalidOperationException("lastFailure is a byte; split the checks.");
        }

        return $$"""
            import RetroSharp.Portable2D;

            {{declarations}}

            {{Helpers}}

            struct ScriptGame : IGame
            {
                u8 failures;
                u8 lastFailure;
                u8 done;
                u8 step;
                u8 count;
                u8 at;
                i16 camera;
                i16 cameraY;
                u8 expectedCount;
                i16 expected0;
                i16 expected1;
                i16 expected2;
                Arena arena;

                void Start() { {{start}} }

                // One step of the script a frame. A step that activates the world ends with the request,
                // and Game.Run empties the pools when the activation completes, before the next step.
                void Update()
                {
                    if (step < {{steps.Length}})
                    {
                        {{script}}
                        {{spawn}}

                        // Every expected actor is in the pool, and nothing else: failure codes below 100 name the step.
                        count = ActiveCount(arena);
                        if (count != expectedCount) { failures += 1; lastFailure = step + 1; }
                        at = SlotAt(arena, expected0);
                        if (expected0 != -1000 && at == 255) { failures += 1; lastFailure = step + 1; }
                        at = SlotAt(arena, expected1);
                        if (expected1 != -1000 && at == 255) { failures += 1; lastFailure = step + 1; }
                        at = SlotAt(arena, expected2);
                        if (expected2 != -1000 && at == 255) { failures += 1; lastFailure = step + 1; }

                        {{checks}}
                        step += 1;
                    }
                    else
                    {
                        done = 1;
                    }
                }

                void Draw() { }
            }

            void Main()
            {
                ScriptGame game;
                Game.Run(ref game);
            }
            """;
    }

    // A directory of its own holding the map, to compile the program from.
    internal static string MapDirectory() => MapDirectory(Map());

    // A Tiled map with the six spawns, listed out of world X order, and an empty world layer.
    internal static string Map() => Map(Spawns());

    private static object[] Spawns() =>
    [
        Spawn(5, "Walker", 300, 40, ("hp", 200)),
        Spawn(3, "Bat", 100, 10, ("wing", 7), ("drift", -300)),
        Spawn(1, "Walker", 40, 20, ("hp", 3), ("speed", -2), ("armored", true)),
        Spawn(6, "Bat", 520, 50, ("wing", 1)),
        Spawn(4, "Walker", 120, 30, ("hp", 9)),
        Spawn(2, "Walker", 60, 25),
    ];

    // A map 80 columns wide whose 'enemies' layer holds the given objects (Spawn).
    internal static string Map(params object[] objects) => Map(80, 2, objects);

    // The same as a world the program activates: 64 columns, since NES activates only worlds that
    // fit its two nametables. The spawns the activation programs reach lie within it.
    internal static string WorldMap(params object[] objects) => Map(64, 2, objects);

    private static string Map(int width, int height, object[] objects)
    {
        var map = new
        {
            type = "map",
            orientation = "orthogonal",
            infinite = false,
            width,
            height,
            tilewidth = 8,
            tileheight = 8,
            properties = new[] { new { name = "retrosharpStreamY", type = "int", value = 0 } },
            tilesets = new[] { new { firstgid = 1, name = "ground", tilewidth = 8, tileheight = 8, tilecount = 1, columns = 1, image = "ground.png", imagewidth = 8, imageheight = 8 } },
            layers = new object[]
            {
                new { name = "scene", type = "tilelayer", width, height, data = new int[width * height] },
                new { name = "enemies", type = "objectgroup", objects },
            },
        };

        return JsonSerializer.Serialize(map);
    }

    // A Tiled object of the given kind with integer or bool custom properties.
    internal static object Spawn(int id, string kind, int x, int y, params (string Name, object Value)[] properties) => new
    {
        id,
        type = kind,
        x,
        y,
        width = 8,
        height = 8,
        properties = properties.Select(property => new
        {
            name = property.Name,
            type = property.Value is bool ? "bool" : property.Value is string ? "string" : "int",
            value = property.Value,
        }).ToArray(),
    };

    // The Tiled object spawn, width by height pixels instead of 8 by 8.
    internal static object Sized(object spawn, int width, int height)
    {
        var fields = JsonSerializer.SerializeToNode(spawn)!.AsObject();
        fields["width"] = width;
        fields["height"] = height;
        return fields;
    }

    // A directory of its own holding a map and its tileset image, to compile a program from.
    internal static string MapDirectory(string map)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-actor-spawns", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, MapFileName), map);
        File.WriteAllBytes(Path.Combine(directory, "ground.png"), Convert.FromBase64String(GroundPng));
        return directory;
    }

    // The declarations with the scene Stage that loads the map, unless they declare their own scenes.
    private static string WithScene(string declarations) =>
        declarations.Contains("SceneAsset ", StringComparison.Ordinal) ? declarations : WorldDeclaration + declarations;

    // The program's declarations around one statement of Main that names arena.enemies.
    internal static string ProgramWith(string statement, string functions = "", string declarations = Declarations) => $$"""
        import RetroSharp.Portable2D;

        {{(functions.Contains("SceneAsset ", StringComparison.Ordinal) ? "" : WorldDeclaration)}}
        {{declarations}}

        {{Helpers}}

        {{functions}}

        void Main() {
            i16 camera = 0;
            Arena arena;
            {{statement}}
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // Activating a world returns the pool to the map (#1404): the program fills it from the world
    // Stage, defeats Walker 40 and pushes Walker 60 out, so its spawn waits while it stays in view,
    // and activates Stage again. The pool is empty once the activation completes, and the next
    // spawn call brings in the first three spawns, the defeated Walker and the waiting one included.
    // A second activation brings back the Walker 300 defeated after the first.
    internal static string ReactivationSource() => Build(
        WorldDeclaration + Declarations,
        ReactivationSteps,
        """arena.enemies.SpawnWindow(Stage, "enemies", camera, cameraY, 0, 128);""");

    internal const string Scout = """
        struct Scout : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        """;

    internal const string WorldDeclaration = """
        SceneAsset Stage = Scene.Load("spawns.tmj");

        """;

    private static readonly Step[] ReactivationSteps =
    [
        new(0, [40, 60, 100], [Walker(40, hp: 3, speed: -2, armored: true)], Defeat(40) + Retire(60)),
        new(0, [100, 120], [], Activate),
        new(0, [40, 60, 100], [Walker(40, hp: 3, speed: -2, armored: true), Walker(60, hp: 0, speed: 0, armored: false), Bat(100, wing: 7, y: 10 - 300)], "", Emptied(241)),
        new(200, [40, 60, 100], [], ""),
        new(200, [300], [Walker(300, hp: 200, speed: 0, armored: false)], Defeat(300)),
        new(200, [], [], Activate),
        new(200, [300], [Walker(300, hp: 200, speed: 0, armored: false)], "", Emptied(244)),
    ];

    // Two worlds whose layers fill one pool of a single type (#1404): world A of SingleTypeMap and
    // world B of OtherMap, Walkers at 80 (hp 5) and 90 (hp 7). Only the active world's spawns run,
    // each activation empties the pool, and the Walker 40 defeated in A is back when A returns.
    // Built from TwoWorldDirectory.
    internal static string TwoWorldSource() => Build(
        """
        SceneAsset A = Scene.Load("spawns.tmj");
        SceneAsset B = Scene.Load("other.tmj");

        """ + SingleTypeDeclarations,
        TwoWorldSteps,
        """
        arena.enemies.SpawnWindow(A, "enemies", camera, cameraY, 0, 128);
        arena.enemies.SpawnWindow(B, "enemies", camera, cameraY, 0, 128);
        """,
        "Scene.Activate(A);");

    internal static string TwoWorldDirectory() => WorldDirectory(WorldMap(SingleTypeSpawns()));

    private static readonly Step[] TwoWorldSteps =
    [
        new(0, [40, 60], [Single(40, hp: 3)], Defeat(40)),
        new(0, [60], [], "Scene.Activate(B);"),
        new(0, [80, 90], [Single(80, hp: 5), Single(90, hp: 7)], "Scene.Activate(A);", Emptied(242)),
        new(0, [40, 60], [Single(40, hp: 3), Single(60, hp: 0)], "", Emptied(243)),
    ];

    // A pool of a single class whose actor embeds a RetroSharp.Kinematics piece, a PatrolMotion, which
    // the game's source does not declare (#1448), filled in the world Stage from SingleTypeSpawns:
    // Walkers at 40 (hp 3), 60 and 200 (hp 9). Spawn takes one patrol step from wherever the slot
    // left the piece, so a placement over a cleared slot shows motion.x 2, one step counted and
    // facing right. The game paces an actor through a turn before pool.Retire, or before an
    // activation, and checks that every field of the slot, the piece's included, is zero right
    // after: once retired (check 250) and once the activation has completed (251 and 252).
    // The actors placed afterwards start from zero too, also in a slot the game made inactive
    // without clearing it. Built from KinematicsDirectory with the
    // Kinematics library (EnemyMotionProgram.Registry).
    internal static string KinematicsSource() => Build(
        "import RetroSharp.Kinematics;\n\n" + WorldDeclaration + KinematicsDeclarations,
        KinematicsSteps,
        """arena.enemies.SpawnWindow(Stage, "enemies", camera, cameraY, 0, 128);""");

    internal static string KinematicsDirectory() => WorldDirectory(WorldMap(SingleTypeSpawns()));

    private const string KinematicsDeclarations = """
        struct Walker : IActor
        {
            i16 x;
            i16 y;
            u8 hp;
            PatrolMotion motion;
            bool live;
            u8 hpAtSpawn;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { }
            void Pace() { motion.Step(2, 3); }
            void Leave() { live = false; }
            void Spawn(i16 spawnX, i16 spawnY)
            {
                x = spawnX;
                y = spawnY;
                live = true;
                hpAtSpawn = hp;
                motion.Step(2, 3);
            }
        }

        struct Arena
        {
            ActorSlots<Walker, 2> enemies;
        }
        """;

    private static readonly Step[] KinematicsSteps =
    [
        // Walker 40 takes slot 0 and Walker 60 slot 1. Walker 40 paces through a turn and is retired.
        new(0, [40, 60], [Paced(40, hp: 3), Paced(60, hp: 0)], PaceThroughATurn(40) + PoolRetire(40) + Cleared("arena.enemies.slots[at]", 250)),
        // Its spawn waits while the window shows it, and comes in again once the window has left it and come back.
        new(0, [60], [], ""),
        new(300, [60], [], ""),
        new(300, [], [], ""),
        new(0, [40, 60], [Paced(40, hp: 3), Paced(60, hp: 0)],
            PaceThroughATurn(40) + PaceThroughATurn(60) + Activate),
        // The activation returned both spawns to the map: they come in again from zero. Walker 40
        // then paces through a turn and the game makes it inactive, which leaves its fields in its slot.
        new(0, [40, 60], [Paced(40, hp: 3), Paced(60, hp: 0)], PaceThroughATurn(40) + "arena.enemies.slots[at].Leave();",
            Emptied(241) + Cleared("arena.enemies.slots[0]", 251) + Cleared("arena.enemies.slots[1]", 252)),
        new(0, [60], [], ""),
        // Walker 200 comes into that slot from zero, not over the piece Walker 40 left there, and
        // Walker 60 leaves a frame after the window left its spawn.
        new(100, [60, 200], [Paced(200, hp: 9)], ""),
        new(100, [200], [], ""),
    ];

    private static Actor Paced(int x, int hp) => new(x,
    [
        $"slot.hp == {hp}",
        $"slot.hpAtSpawn == {hp}",
        "slot.motion.x == 2",
        "slot.motion.y == 0",
        "slot.motion.steps == 1",
        "!slot.motion.facingLeft",
    ]);

    // Two more steps make three since the spawn: the piece turns, so it no longer holds zeros.
    private static string PaceThroughATurn(int x) => $"at = SlotAt(arena, {x}); arena.enemies.slots[at].Pace(); arena.enemies.slots[at].Pace(); ";

    // Counts a failure named check unless every field of the slot holds zero.
    private static string Cleared(string slot, int check) =>
        $"if ({slot}.x != 0 || {slot}.y != 0 || {slot}.hp != 0 || {slot}.live || {slot}.hpAtSpawn != 0 "
        + $"|| {slot}.motion.x != 0 || {slot}.motion.y != 0 || {slot}.motion.steps != 0 || {slot}.motion.facingLeft) "
        + $"{{ failures += 1; lastFailure = {check}; }} ";

    private static string OtherMap() => WorldMap(
        Spawn(2, "Walker", 90, 30, ("hp", 7)),
        Spawn(1, "Walker", 80, 20, ("hp", 5)));

    // A game run by Game.Run that activates its world again from Update (#1404), before its spawn
    // call, which then waits for the activation. After the activation, Game.Run draws before it
    // updates: drawn counts the active slots that first draw after the activation sees, before
    // counts them when the activation was requested, and after once the next spawn call ran. With
    // follow the camera follows a target and the spawn call takes Camera.X(), the followed
    // camera's.
    // With staticPool, the game fills a pool held in a static field, which the activation empties by its name.
    internal static string ManagedReactivationSource(bool follow = false, bool staticPool = false)
    {
        var pool = staticPool ? "Shared.foes" : "foes";
        return $$"""
        import RetroSharp.Portable2D;

        {{WorldDeclaration}}
        {{Declarations}}
        {{(follow ? Scout : "")}}

        {{(staticPool ? "static class Shared { static ActorSlots<EnemySlot, 3> foes; }" : "")}}

        struct SpawnGame : IGame
        {
            {{(staticPool ? "" : "ActorSlots<EnemySlot, 3> foes;")}}
            {{(follow ? "Scout scout;" : "")}}
            u8 frame;
            bool requested;
            u8 before;
            u8 drawn;
            u8 after;
            u8 done;

            inline u8 Count()
            {
                u8 count = 0;
                for (u8 slot in 0..countof({{pool}}.slots))
                {
                    if ({{pool}}.slots[slot].IsActive())
                    {
                        count += 1;
                    }
                }

                return count;
            }

            void Start()
            {
                drawn = 255;
                {{(follow ? "Camera.Follow(scout);" : "")}}
            }

            void Update()
            {
                frame += 1;
                if (frame == 3)
                {
                    u8 counted = Count();
                    before = counted;
                    Scene.Activate(Stage);
                    requested = true;
                }

                // Also on the frame of the request, when it must wait for the activation. Camera.X() after
                // the request depends on the scene being replaced, so the call that passes it waits itself.
                {{(follow ? $$"""if (!Scene.IsActivating()) { {{pool}}.SpawnWindow(Stage, "enemies", Camera.X(), Camera.Y(), 0, 128); }""" : $"""{pool}.SpawnWindow(Stage, "enemies", 0, 0, 0, 128);""")}}
                if (requested && drawn != 255)
                {
                    u8 counted = Count();
                    after = counted;
                    done = 1;
                    requested = false;
                }
            }

            void Draw()
            {
                if (requested && drawn == 255)
                {
                    u8 counted = Count();
                    drawn = counted;
                }

                {{pool}}.Draw(0, 0);
            }
        }

        void Main()
        {
            SpawnGame game;
            Game.Run(ref game);
        }
        """;
    }

    // A directory of its own holding the map, other.tmj of the two-world program, and their tileset
    // image, to load them as worlds.
    internal static string WorldDirectory() => WorldDirectory(WorldMap(Spawns()));

    // The same world with four more Walkers, at 440 to 470, which no window of ReactivationSource's
    // script reaches: ten spawns of one layer for three slots keep a spawn state of 17 bytes, past
    // the 16 that an activation stores zero over byte by byte, so ReactivationSource then returns
    // its spawns to the map through ActorSpawning.Reset's loops (#1463).
    internal static string LargeStateWorldDirectory() => WorldDirectory(WorldMap(
        [.. Spawns(), Spawn(7, "Walker", 440, 20), Spawn(8, "Walker", 450, 20), Spawn(9, "Walker", 460, 20), Spawn(10, "Walker", 470, 20)]));

    // A program built from LargeStateWorldDirectory keeps more spawn state for its pool than an
    // activation writes out, or the program no longer runs the reset's loops.
    internal static void AssertResetRunsItsLoops(UserStorageBreakdown breakdown, string target)
    {
        var bytes = Xunit.Assert.Single(breakdown.States, state => state.Group == "Tiled spawn state").Bytes;
        Xunit.Assert.True(
            bytes > ActorSlotsEmptyingCases.LargestWrittenOutSpawnState,
            $"{target}: the pool keeps {bytes} bytes of spawn state, which an activation stores zero over byte by byte, so the test no longer runs ActorSpawning.Reset's loops.");
    }

    internal static string WorldDirectory(string map)
    {
        var directory = MapDirectory(map);
        File.WriteAllText(Path.Combine(directory, "other.tmj"), OtherMap());
        return directory;
    }

    // An 8x8 tile of one green.
    private const string GroundPng = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR42mNQaFDAihiGlgQAwdYwAaU7aaIAAAAASUVORK5CYII=";

    // A step's action that requests the world Stage again; Game.Run empties the pool when it completes.
    private const string Activate = "Scene.Activate(Stage);";

    // What the step after an activation checks first, before its spawn call: the pool is empty.
    private static string Emptied(int check) => $"count = ActiveCount(arena); if (count != 0) {{ failures += 1; lastFailure = {check}; }} ";

    private static string Move(int x, int to) => $"at = SlotAt(arena, {x}); arena.enemies.slots[at].MoveTo({to});";

    private static string Drop(int x, int to) => $"at = SlotAt(arena, {x}); arena.enemies.slots[at].y = {to};";

    private static string Retire(int x) => $"at = SlotAt(arena, {x}); arena.enemies.slots[at].Retire();";

    private static string PoolRetire(int x) => $"at = SlotAt(arena, {x}); arena.enemies.Retire(at);";

    private static string Defeat(int x) =>
        $"at = SlotAt(arena, {x}); arena.enemies.Defeat(at); arena.enemies.slots[at].Retire();";

    private static Actor Walker(int x, int hp, int speed, bool armored) => new(x,
    [
        "KindOf(slot) == 1",
        $"HpOf(slot) == {hp}",
        $"HpAtSpawnOf(slot) == {hp}",
        $"SpeedOf(slot) == {speed}",
        armored ? "ArmoredOf(slot)" : "!ArmoredOf(slot)",
    ]);

    private static Actor Bat(int x, int wing, int y) => new(x,
    [
        "KindOf(slot) == 2",
        $"WingOf(slot) == {wing}",
        $"slot.Y() == {y}",
    ]);

    // The actor, checked to stand in the given slot: a spawn takes the first free slot.
    private static Actor InSlot(int slot, Actor actor) => actor with { Conditions = [.. actor.Conditions, $"at == {slot}"] };

    private sealed record Actor(int X, string[] Conditions);

    // Reset runs first, before the spawn call: the checks of what the previous step's activation emptied.
    private sealed record Step(int Camera, int[] Expected, Actor[] Actors, string Action, string Reset = "", string CameraY = "0");
}
