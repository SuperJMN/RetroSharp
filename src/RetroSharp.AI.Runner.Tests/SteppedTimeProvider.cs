namespace RetroSharp.AI.Runner.Tests;

#pragma warning disable RS0030 // No clock is read: the test steps this one, to see what timeout the runner asks for.

/// <summary>A clock that moves only when the test advances it, and records the due time of each timer it is asked for; its timers never fire.</summary>
internal sealed class SteppedTimeProvider : TimeProvider
{
    private long ticks;

    public List<TimeSpan> Timers { get; } = [];

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => ticks;

    public void Advance(TimeSpan by) => ticks += by.Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Timers.Add(dueTime);
        return new IdleTimer();
    }

    private sealed class IdleTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

#pragma warning restore RS0030
