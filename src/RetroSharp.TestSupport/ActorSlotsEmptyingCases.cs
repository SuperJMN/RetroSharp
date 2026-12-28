namespace RetroSharp.TestSupport;

using RetroSharp.Sdk.CompilerModel;
using Xunit;

// What emptying the slots of an ActorSlots pool costs (#1463). A pool of two slots of a union,
// ActorSlots<Foe, 2>, is filled from a Tiled layer of the world Stage that places Walkers, and
// the program empties it each way the SDK does: pool.SpawnLayer empties the slots its actors left,
// pool.Retire empties one, and Game.Run empties the pool and returns its spawns to the map when an
// activation completes. The union's other case, Spare, which no spawn places, can be padded with bytes
// that only make the union larger.
internal static class ActorSlotsEmptyingCases
{
    internal const string Pool = "enemies";

    internal const int Slots = 2;

    // Bytes that make Spare, and so the union, larger.
    internal const int Padding = 8;

    // Each byte a written-out reset clears is one store of zero to a fixed address. For the 16 bytes
    // that the padding adds to the two slots, the reset grows by 3.0 bytes of code per byte on Game
    // Boy (ld (nn),a, with a zero in a) and 4.0 on NES (sta abs, with a zero in a). These bounds leave
    // a quarter to a third of headroom; a loop over the slots, which addresses each byte through a
    // runtime index, does not grow with them at all.
    internal const int GameBoyCodeBytesPerClearedByte = 4;

    internal const int NesCodeBytesPerClearedByte = 5;

    // The largest spawn state, N + S + 2 * R + 2 bytes, that the activation reset stores zero over
    // byte by byte; a larger one is cleared by ActorSpawning.Reset's loops (Portable2DSpawns).
    internal const int LargestWrittenOutSpawnState = 16;

    // The spawns of one layer that make the pool's spawn state stateBytes bytes long.
    internal static int SpawnsForState(int stateBytes) => stateBytes - Slots - 2 - 2;

    // The world's map: spawns Walkers at 40, 56, 72 and so on.
    internal static string Directory(int spawns = 2) => ActorSpawnProgram.WorldDirectory(ActorSpawnProgram.WorldMap(
        Enumerable.Range(0, spawns).Select(index => ActorSpawnProgram.Spawn(index + 1, "Walker", 40 + 16 * index, 20)).ToArray()));

    /// <summary>
    /// The program, a game that Game.Run runs, with Spare padded by <paramref name="padding"/> bytes:
    /// it fills the pool from Tiled, retires a slot, and, when it <paramref name="activates"/>, requests
    /// the world again, so that Game.Run empties the pool and returns its spawns to the map when the
    /// activation completes.
    /// </summary>
    internal static string Source(int padding = 0, bool activates = true)
    {
        var pad = string.Concat(Enumerable.Range(0, padding).Select(index => $"    u8 pad{index};\n"));
        var request = activates ? "        if (frame == 10) { Scene.Activate(Stage); }\n" : "";
        return $$"""
            import RetroSharp.Portable2D;

            SceneAsset Stage = Scene.Load("{{ActorSpawnProgram.MapFileName}}");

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

            struct Spare : IActor
            {
                i16 x;
                i16 y;
                bool live;
            {{pad}}
                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
                void Spawn(i16 spawnX, i16 spawnY) { live = true; }
            }

            union Foe(Walker, Spare) : IActor;

            struct EmptyingGame : IGame
            {
                ActorSlots<Foe, {{Slots}}> {{Pool}};
                u8 frame;

                void Start() { }

                void Update()
                {
                    {{Pool}}.SpawnLayer(Stage, "enemies", 0, 0);
                    frame += 1;
                    if (frame == 5) { {{Pool}}.Retire(0); }
            {{request}}    }

                void Draw() { }
            }

            void Main()
            {
                EmptyingGame game;
                Game.Run(ref game);
            }
            """;
    }

    /// <summary>
    /// Emptying a union slot stores zero over it in place: the temporaries of the program do not
    /// grow when the union does, as they would if each emptying built the union's zero value in a
    /// local first. The padded union is larger, or the test would show nothing.
    /// </summary>
    internal static void AssertEmptyingTakesNoUnionTemporary(
        UserStorageBreakdown plainPoolRegion,
        UserStorageBreakdown paddedPoolRegion,
        UserStorageBreakdown plainLocals,
        UserStorageBreakdown paddedLocals,
        string target)
    {
        var plainPool = Assert.Single(plainPoolRegion.Pools);
        var paddedPool = Assert.Single(paddedPoolRegion.Pools);
        Assert.True(
            paddedPool.BytesPerSlot == plainPool.BytesPerSlot + Padding,
            $"{target}: padding Spare by {Padding} bytes made the slots {paddedPool.BytesPerSlot - plainPool.BytesPerSlot} bytes larger, so the test no longer grows the union.");
        Assert.True(
            paddedLocals.TemporaryBytes == plainLocals.TemporaryBytes,
            $"{target}: the temporaries grew from {plainLocals.TemporaryBytes} to {paddedLocals.TemporaryBytes} bytes when the union grew by {Padding}; emptying a slot builds the union's zero value in a local again.");
    }

    /// <summary>
    /// Game.Run's reset of the pool when an activation completes stores zero over each byte of its
    /// slots. Its code is measured by how much it grows when <see cref="Padding"/> bytes make each
    /// slot larger: what the padding adds to the program that activates beyond what it adds to the
    /// same program without the activation, which resets nothing, so that the code both share (the
    /// spawns' placement, pool.Retire, the loading byte) cancels. The growth is bounded by the target's
    /// <paramref name="codeBytesPerClearedByte"/> per byte the slots grew, and is at least one byte per
    /// byte, or the reset no longer stores zero over a small pool directly.
    /// </summary>
    internal static void AssertResetIsWrittenOut(
        int activating,
        int activatingPadded,
        int still,
        int stillPadded,
        PoolStorage pool,
        PoolStorage paddedPool,
        int codeBytesPerClearedByte,
        string target)
    {
        var grown = paddedPool.Bytes - pool.Bytes;
        Assert.True(
            grown == Slots * Padding,
            $"{target}: padding Spare by {Padding} bytes made the pool {grown} bytes larger, not {Slots * Padding}, so the test no longer grows the slots the reset clears.");
        var reset = (activatingPadded - activating) - (stillPadded - still);
        Assert.True(
            reset >= grown,
            $"{target}: {grown} bytes more of slots added {reset} bytes of reset code, so the activation no longer stores zero over each byte of the pool.");
        Assert.True(
            reset <= codeBytesPerClearedByte * grown,
            $"{target}: {grown} bytes more of slots added {reset} bytes of reset code, more than {codeBytesPerClearedByte} per byte; the reset no longer stores zero over a small pool directly.");
    }

    // The spawn states that AssertSpawnStateResetChangesAtTheThreshold compares: two written out
    // and two cleared in loops.
    internal static readonly int[] ThresholdStates =
        [LargestWrittenOutSpawnState - 1, LargestWrittenOutSpawnState, LargestWrittenOutSpawnState + 1, LargestWrittenOutSpawnState + 10];

    /// <summary>
    /// What the activation adds to the program, for each spawn state of
    /// <see cref="ThresholdStates"/>, in <paramref name="siteBytes"/>, and the spawn state each
    /// program reports, in <paramref name="stateBytes"/>. Up to <see cref="LargestWrittenOutSpawnState"/>
    /// bytes the reset stores zero over each byte, so one byte more of state adds one store, from 2
    /// to 10 bytes of code, and no loops; past it,
    /// ActorSpawning.Reset's loops clear the state, and their code does not grow with it: ten bytes
    /// more add less than one byte of code each.
    /// </summary>
    internal static void AssertSpawnStateResetChangesAtTheThreshold(IReadOnlyList<int> siteBytes, IReadOnlyList<int> stateBytes, string target)
    {
        Assert.True(
            stateBytes.SequenceEqual(ThresholdStates),
            $"{target}: the programs keep {string.Join(", ", stateBytes)} bytes of spawn state, not {string.Join(", ", ThresholdStates)}, so the test no longer straddles the threshold.");
        var written = siteBytes[1] - siteBytes[0];
        Assert.True(
            written is >= 2 and <= 10,
            $"{target}: a spawn state of {stateBytes[1]} bytes takes {written} bytes more reset code than one of {stateBytes[0]}, not the one store more of a state stored zero byte by byte up to {LargestWrittenOutSpawnState} bytes.");
        var looped = siteBytes[3] - siteBytes[2];
        Assert.True(
            looped < stateBytes[3] - stateBytes[2],
            $"{target}: a spawn state of {stateBytes[3]} bytes takes {looped} bytes more reset code than one of {stateBytes[2]}; a state past {LargestWrittenOutSpawnState} bytes is no longer cleared in loops.");
    }
}
