namespace RetroSharp.FrameBudget;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;

/// <summary>
/// A RetroSharp.AI host that plays a script's <see cref="HostScript"/> on the machine's RAM, as RetroSharp.Timeline
/// does: the host's runtime serves the game on every step (<see cref="AIHostRuntime.ServeFrameAsync"/>: connecting once the
/// game's mailbox is live, then keeping its heartbeat, its polls, its dialogue and the resend of held actions), and each call of the script runs on its step, by the tool name the MCP server
/// and Timeline give it. Time passes for the host a frame a step: it runs between the steps, on the run's own thread,
/// and every wait of its runtime ends on a later step.
/// </summary>
internal sealed class ScriptedHost
{
    private readonly AIGameBundle bundle;
    private readonly HostScript script;
    private readonly AIToolCatalog catalog;
    private readonly StepClock clock = new();
    private Task? playing;

    internal ScriptedHost(AIGameBundle bundle, HostScript script)
    {
        this.bundle = bundle;
        this.script = script;
        // No call waits for events: the script makes its calls on their steps.
        catalog = new AIToolCatalog(bundle.Manifest, includeWaitEvent: false);
        catalog.RequireTools(script.Calls.Select(call => call.Tool), "The script's host");
    }

    /// <summary>
    /// The machine's RAM as the host reads and writes it, by CPU address: the run's target gives it when it starts the
    /// machine, before the first step.
    /// </summary>
    internal void Attach(Func<int, int> read, Action<int, int> write)
    {
        var runtime = new AIHostRuntime(
            bundle.Manifest, new HeadlessEmulatorTransport(read, write), new EpisodicMemoryStore(clock: clock), bundle.Root, clock: clock);
        playing = PlayAsync(runtime);
    }

    /// <summary>Step <paramref name="step"/> begins: the host does what it has to before the game runs it.</summary>
    internal void Step(int step)
    {
        if (playing is null)
        {
            throw new InvalidOperationException("The script has a host, but the target gives it no memory to play on.");
        }

        // The continuations of the host's waits run inline, on this thread, only outside a synchronization context.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            clock.Reach(step);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }

        if (playing.IsFaulted)
        {
            var error = playing.Exception!.GetBaseException();
            throw new InvalidOperationException($"The script's host failed on step {step}: {error.Message}", error);
        }

        if (!playing.IsCompleted && !clock.Waiting)
        {
            throw new InvalidOperationException($"The script's host waited on something other than the steps on step {step}.");
        }
    }

    private async Task PlayAsync(AIHostRuntime runtime)
    {
        await clock.UntilAsync(0).ConfigureAwait(false);
        var cursor = runtime.CreateEventCursor();
        var next = 0;
        while (true)
        {
            await runtime.ServeFrameAsync().ConfigureAwait(false);
            for (; next < script.Calls.Count && script.Calls[next].Step <= clock.Step; next++)
            {
                var call = script.Calls[next];
                var outcome = await AIToolExecutor.InvokeAsync(
                    () => AIToolExecutor.ExecuteAsync(runtime, cursor, catalog.FindTool(call.Tool)!, (JsonObject)call.Arguments.DeepClone(), catalog.FindTool))
                    .ConfigureAwait(false);
                // The game's answer (applied, held and sent again, rejected) is the game's, as for any host; a call the
                // host cannot make, such as one before the game's mailbox is live, measures nothing the script asks.
                if (outcome.IsError)
                {
                    throw new InvalidOperationException($"The host cannot make the call {call.Tool} of step {call.Step}: {outcome.Payload.ToJsonString()}");
                }
            }

            await clock.UntilAsync(clock.Step + 1).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The host's clock: a frame passes for each step the run begins. A wait ends on the step it reaches, its
    /// continuation running there, on the run's thread. <see cref="FrameSteppingClock"/> cannot serve: it runs frames
    /// inside its waits, which here would re-enter the run's instruction loop from its own callback.
    /// </summary>
    private sealed class StepClock : IAIHostClock
    {
        private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private readonly List<(int Step, TaskCompletionSource Done)> waits = [];

        internal int Step { get; private set; } = -1;

        internal bool Waiting => waits.Count > 0;

        public DateTimeOffset UtcNow => Origin + AIGameSession.FramesToTime(Math.Max(0, Step));

        public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask(UntilAsync(Step + Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds * AIGameSession.GameFramesPerSecond))));
        }

        internal Task UntilAsync(int step)
        {
            if (step <= Step)
            {
                return Task.CompletedTask;
            }

            var done = new TaskCompletionSource();
            waits.Add((step, done));
            return done.Task;
        }

        internal void Reach(int step)
        {
            Step = step;
            var due = waits.Where(wait => wait.Step <= step).ToList();
            waits.RemoveAll(wait => wait.Step <= step);
            foreach (var (_, done) in due)
            {
                done.SetResult();
            }
        }
    }
}
