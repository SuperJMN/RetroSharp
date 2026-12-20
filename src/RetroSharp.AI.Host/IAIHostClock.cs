namespace RetroSharp.AI.Host;

/// <summary>Wall-clock and delay abstraction for wait deadlines, command timeouts, frozen-tick detection, UDP chunk pacing, and trace/memory timestamps.</summary>
public interface IAIHostClock
{
    DateTimeOffset UtcNow { get; }

    ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default);
}

/// <summary>Default wall-clock implementation backed by <see cref="DateTimeOffset.UtcNow"/> and <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
public sealed class SystemAIHostClock : IAIHostClock
{
    public static SystemAIHostClock Instance { get; } = new();

    private SystemAIHostClock()
    {
    }

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default) =>
        delay <= TimeSpan.Zero
            ? ValueTask.CompletedTask
            : new ValueTask(Task.Delay(delay, cancellationToken));
}

/// <summary>
/// The host's clock for a ROM on an emulator in the same process (<see cref="HeadlessEmulatorTransport"/>): time passes
/// only as the emulator runs frames, at 60 a second (<see cref="AIGameSession.FramesToTime"/>), so every wall-clock wait
/// of the host (a command's result, <c>game_wait_event</c>) runs the ROM.
/// </summary>
public sealed class FrameSteppingClock(Action stepFrame) : IAIHostClock
{
    private static readonly DateTimeOffset Origin = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    public static readonly TimeSpan FrameTime = AIGameSession.FramesToTime(1);

    private long frames;

    public DateTimeOffset UtcNow => Origin + AIGameSession.FramesToTime(frames);

    /// <summary>Runs the emulator for a number of frames.</summary>
    public void Step(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            stepFrame();
            this.frames++;
        }
    }

    public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Step(Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds * AIGameSession.GameFramesPerSecond)));
        return ValueTask.CompletedTask;
    }
}
