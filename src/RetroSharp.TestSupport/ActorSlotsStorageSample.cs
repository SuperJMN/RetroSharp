namespace RetroSharp.TestSupport;

using Xunit;

// samples/actor-slots-spawn with a pool of any size, and the sizes its declarations promise
// (ActorSlotsStorageCases.cs says why). Kept apart from the assertions on capacity reports so that
// a test project without access to the targets' capacity types, as the CLI's, can build the pool.
internal static partial class ActorSlotsStorageCases
{
    internal const string Pool = "game.enemies";

    internal const int SampleSlots = 4;

    // Past what any target's reserve holds beside the rest of the sample, by at least 10 bytes, so
    // that the sample's other storage can shrink (#1463 made 12 slots fit on Game Boy, #1433 15)
    // without the pool fitting, while the pool and its spawn state still fit before the request
    // that does not. The target capacity tests and the CLI's error test build this pool.
    internal const int OversizeSlots = 17;

    // Slots that alone take more than any target's reserve, within the 255 bytes an indexed array
    // may span.
    internal const int SlotsPastTheReserve = 25;

    internal const int BytesPerSlot = 10;

    // The pool's own field: the slot its draw starts with (#1373).
    internal const int PoolFieldBytes = 1;

    // stage.tmj places eight enemies on one object layer.
    private const int Spawns = 8;
    private const int Layers = 1;

    private const string PoolDeclaration = "ActorSlots<Enemy, 4> enemies;";

    internal static int SpawnStateBytes(int slots) => slots + Spawns + 2 * Layers + 2;

    /// <summary>The sample's directory, which its world and art paths are relative to.</summary>
    internal static string SampleDirectory => Path.Combine(TestRepository.Root(), "samples", "actor-slots-spawn");

    /// <summary>The sample's source with a pool of <paramref name="slots"/> slots.</summary>
    internal static string Source(int slots)
    {
        var source = File.ReadAllText(Path.Combine(SampleDirectory, "spawns.rcs"));
        Assert.True(
            source.Contains(PoolDeclaration, StringComparison.Ordinal),
            $"The sample no longer declares '{PoolDeclaration}', so the test no longer sizes its pool.");
        return source.Replace(PoolDeclaration, $"ActorSlots<Enemy, {slots}> enemies;", StringComparison.Ordinal);
    }
}
