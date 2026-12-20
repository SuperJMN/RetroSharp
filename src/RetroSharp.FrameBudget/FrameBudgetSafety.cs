namespace RetroSharp.FrameBudget;

/// <summary>
/// What a run did that a player must never see, from power-on to its last measured step: how many
/// times the program reset, and how many of its writes to video memory landed while the picture was
/// being drawn, where the hardware drops them or shows a glitch. Every target times its video
/// writes. <see cref="Examples"/> describes the first few unsafe writes.
/// </summary>
internal sealed record FrameBudgetSafety(
    int Resets,
    int UnsafeVideoWrites,
    IReadOnlyList<string> Examples,
    ushort? StackLowWaterAddress = null)
{
    internal const int ExampleLimit = 4;

    /// <summary>The run's resets and the unsafe writes among <paramref name="unsafeWrites"/>, described lazily.</summary>
    internal static FrameBudgetSafety Of(
        int resets,
        IEnumerable<string> unsafeWrites,
        ushort? stackLowWaterAddress = null)
    {
        var examples = new List<string>();
        var count = 0;
        foreach (var write in unsafeWrites)
        {
            if (count++ < ExampleLimit)
            {
                examples.Add(write);
            }
        }

        return new FrameBudgetSafety(resets, count, examples, stackLowWaterAddress);
    }
}
