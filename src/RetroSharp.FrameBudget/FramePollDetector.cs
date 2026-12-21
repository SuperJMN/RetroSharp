namespace RetroSharp.FrameBudget;

/// <summary>A read of a frame signal and the value read.</summary>
internal readonly record struct FramePoll(int Channel, int Value);

/// <summary>
/// Finds a program's frame waits from the reads of its frame signal, one instruction at a time, on a
/// CPU without a halt-based wait. A wait is a run of polls of one signal, at most
/// <see cref="MaximumGap"/> main-line instructions apart unless the compiler marks the wait's polls
/// (interrupt handlers do not count), that ends with a read the
/// signal's <c>ready</c> rule accepts. The wait starts with the run's first poll and
/// ends after the accepting one; a run that never accepts is ordinary work. A read that also writes
/// the signal (a decrement that acknowledges a pending flag) is not a poll: the target passes none.
/// <para>
/// Every instruction's cycles (to the next instruction's start) go to the label it runs under, while
/// a profiled step is open. The instructions of a run are held back until the run is known: a wait
/// drops them, a run that breaks or ends in direct admission charges them.
/// </para>
/// </summary>
internal sealed class FramePollDetector(
    StepRecorder recorder,
    Func<FramePoll?, FramePoll, bool> ready,
    Func<long, int> scanlineAt,
    CodeOwners? owners,
    bool marked = false)
{
    private const int MaximumGap = 3;

    private readonly List<(string Label, long Cycles)> held = [];
    private bool inRun;
    private long runStart;
    private int gap;
    private FramePoll? previous;

    /// <summary>
    /// One instruction ran from <paramref name="start"/> to <paramref name="end"/> at
    /// <paramref name="address"/>, with <paramref name="bank"/> mapped into its window, polling
    /// <paramref name="poll"/> if it read a frame signal. <paramref name="mainLine"/> is false inside
    /// an interrupt handler.
    /// </summary>
    internal void Instruction(long start, long end, ushort address, int? bank, FramePoll? poll, bool mainLine)
    {
        var label = recorder.Profiling && owners is not null ? owners.At(address, bank) : null;
        if (poll is { } read && mainLine)
        {
            if (!inRun || previous?.Channel != read.Channel)
            {
                Release();
                inRun = true;
                runStart = start;
                previous = null;
            }

            Hold(label, end - start);
            gap = 0;
            if (ready(previous, read))
            {
                // The wait's own instructions are idle time, not the step's work. A wait accepted on
                // its first poll found its frame already begun: it did not wait.
                held.Clear();
                inRun = false;
                var waited = previous is not null;
                previous = null;
                recorder.FrameWait(runStart, scanlineAt(runStart), end, waited);
                return;
            }

            previous = read;
            return;
        }

        if (inRun)
        {
            if (mainLine && !marked && ++gap > MaximumGap)
            {
                Release();
                Charge(label, end - start);
                return;
            }

            Hold(label, end - start);
            return;
        }

        Charge(label, end - start);
    }

    /// <summary>
    /// The program entered a frame without polling for it, at <paramref name="cycle"/>, and the target's
    /// machine counts that entry as the end of a frame wait: a wait that found its frame begun.
    /// </summary>
    internal void FrameEntered(long cycle)
    {
        Release();
        recorder.FrameWait(cycle, scanlineAt(cycle), cycle, waited: false);
    }

    private void Hold(string? label, long cycles)
    {
        if (label is not null)
        {
            held.Add((label, cycles));
        }
    }

    // The run was not a wait: its instructions were work.
    private void Release()
    {
        foreach (var (label, cycles) in held)
        {
            recorder.Charge(label, cycles);
        }

        held.Clear();
        inRun = false;
        previous = null;
    }

    private void Charge(string? label, long cycles)
    {
        if (label is not null)
        {
            recorder.Charge(label, cycles);
        }
    }
}
