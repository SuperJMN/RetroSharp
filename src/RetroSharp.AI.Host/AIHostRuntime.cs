namespace RetroSharp.AI.Host;

using System.Globalization;

public sealed record AIHostRuntimeOptions
{
    public TimeSpan BackgroundPollInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    public TimeSpan WaitEventPollInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    public int EventLogCapacity { get; init; } = 256;

    public double DefaultWaitTimeoutSeconds { get; init; } = 25.0;

    public string LogPrefix { get; init; } = "retrosharp-ai";

    /// <summary>
    /// The reply the host commits for a <c>Talk</c> or <c>Said</c> request no client took within
    /// <see cref="UntakenDialogueTimeout"/>.
    /// </summary>
    public string FallbackDialogueText { get; init; } = "LET'S TALK LATER.";

    /// <summary>
    /// How long, in game time (<see cref="AIGameSession.GameTime"/>), a <c>Talk</c> or <c>Said</c> request may wait for a
    /// client to take it (<see cref="AIHostRuntime.WaitForEventsAsync"/> returns it) before the host answers it with
    /// <see cref="FallbackDialogueText"/>, so the box leaves THINKING with no client.
    /// </summary>
    public TimeSpan UntakenDialogueTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public AIPerceptionOptions Perception { get; init; } = new();
}

/// <summary>
/// A client's place in a game: what it has drained of the host's logs, and <see cref="LastWake"/>, the wake it received
/// last, which says what its actions answer (<see cref="AIToolExecutor.ExecuteAsync"/>).
/// </summary>
public sealed class AIEventCursor
{
    private AIWaitEventResult? lastWake;

    /// <summary>What <see cref="AIHostRuntime.WaitForEventsAsync"/> returned to the client last; null before its first wait.</summary>
    public AIWaitEventResult? LastWake
    {
        get => Volatile.Read(ref lastWake);
        internal set => Volatile.Write(ref lastWake, value);
    }

    internal long NextGameEventSeq { get; set; }

    internal long NextSyntheticEventSeq { get; set; }

    internal long SeenDroppedRomEvents { get; set; }
}

/// <summary>A drained ROM event and <paramref name="Game"/>, the number of the game it happened in (<see cref="EpisodicMemoryStore.Game"/>).</summary>
public sealed record AIRecordedGameEvent(AIGameEvent Event, int Game);

/// <summary>
/// What <see cref="AIHostRuntime.DrainEvents"/> drained: the ROM events, how many the ROM or the host's log dropped before
/// the cursor read them, the synthetic events that still hold, and <paramref name="Game"/>, the game being played.
/// </summary>
public sealed record AIDrainedEvents(
    IReadOnlyList<AIRecordedGameEvent> Events,
    int DroppedEventCount,
    IReadOnlyList<AISyntheticEvent> SyntheticEvents,
    int Game);

/// <summary>
/// What <see cref="AIHostRuntime.WaitForEventsAsync"/> woke on, <paramref name="Game"/>, the game being played,
/// <paramref name="Running"/>, whether the game ran at the read <paramref name="Mailbox"/> holds: false while its tick is
/// frozen (<see cref="AIGameSession.TickFrozen"/>), and, on a pending <c>Talk</c> or <c>Said</c> request,
/// <paramref name="View"/>, the talk's view: the look around the hero taken as the dialogue opened.
/// </summary>
public sealed record AIWaitEventResult(
    string Reason,
    IReadOnlyList<AIRecordedGameEvent> Events,
    int DroppedEventCount,
    IReadOnlyList<AISyntheticEvent> SyntheticEvents,
    AIMailboxSnapshot Mailbox,
    AIDialogueSnapshot? Dialogue,
    bool DialoguePending,
    AIStateSnapshot State,
    int Game,
    bool Running,
    AILook? View = null)
{
    /// <summary>The <see cref="Reason"/> of a wake on what the companion noticed of the player, with nothing else to report.</summary>
    public const string Observation = "observation";
}

/// <summary>
/// Single transport owner that hosts one <see cref="AIGameSession"/>, maintains background heartbeat,
/// dialogue <c>ViewSwap</c>, blanks the HUD bark on a new game or a reloaded state, and broadcasts drained ROM
/// events to one or more consumers (MCP sessions) without concurrent <c>cmdSeq</c> writes or out-of-order
/// event logging. Each service step also answers with <see cref="AIHostRuntimeOptions.FallbackDialogueText"/> a dialogue
/// request no waiter took within <see cref="AIHostRuntimeOptions.UntakenDialogueTimeout"/>, sends again an actor command
/// the game rejected as busy and, when the game
/// declares its player (<see cref="AIManifest.Perception"/>), samples the positions <see cref="AIPerception"/> turns into
/// observations, which wake waiters as synthetic events while they still hold (<see cref="Holds"/>).
/// </summary>
public sealed class AIHostRuntime : IAsyncDisposable
{
    private readonly AIManifest manifest;
    private readonly AIGameSession session;
    private readonly EpisodicMemoryStore memoryStore;
    private readonly string assetsRoot;
    private readonly AIHostRuntimeOptions options;
    private readonly IAIHostClock clock;
    private readonly TextWriter? logWriter;

    private readonly SemaphoreSlim connectGate = new(1, 1);
    private readonly SemaphoreSlim pollGate = new(1, 1);
    private readonly object eventSync = new();
    private readonly List<RecordedGameEvent> gameEvents = [];
    private readonly List<RecordedSyntheticEvent> syntheticEvents = [];
    // The sequence of the first event of each log.
    private const long FirstLogSeq = 1;
    private long nextGameEventSeq = FirstLogSeq;
    private long nextSyntheticEventSeq = FirstLogSeq;
    private long totalDroppedRomEvents;

    private readonly object perceptionSync = new();
    private readonly AIPerception? perception;
    private readonly IReadOnlyList<AIStorageNode> perceivedNodes = [];
    private readonly Dictionary<string, AISyntheticEvent> lastObservations = new(StringComparer.Ordinal);
    private TimeSpan? lastPerceptionSample;

    private readonly object worldSync = new();
    private TiledWorldSummary? cachedWorld;
    private bool loggedUnreadableWorld;

    // Why the host could not read the scenes' maps, the last time it could not.
    private string? unreadableWorld;

    // The Talk or Said request waiting for a reply, when the service step first saw it, and whether a waiter took it.
    private readonly object dialogueSync = new();
    private WaitingRequest? waitingRequest;

    // The talk's view: the look around the hero that the first poll to see the dialogue open started, kept until a poll sees
    // it closed or the state is reloaded.
    private Lazy<Task<AILook?>>? talkView;

    private const long NoHeartbeat = -1;
    private bool hasEverConnected;
    private bool connected;
    private long lastHeartbeatFrame = NoHeartbeat;

    public AIHostRuntime(
        AIManifest manifest,
        IEmulatorMemoryTransport transport,
        EpisodicMemoryStore memoryStore,
        string assetsRoot,
        AIHostRuntimeOptions? runtimeOptions = null,
        AIGameSessionOptions? sessionOptions = null,
        IAIHostClock? clock = null,
        TextWriter? logWriter = null,
        AIHostTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(memoryStore);

        this.manifest = manifest;
        this.memoryStore = memoryStore;
        this.assetsRoot = assetsRoot ?? string.Empty;
        options = runtimeOptions ?? new AIHostRuntimeOptions();
        this.clock = clock ?? SystemAIHostClock.Instance;
        this.logWriter = logWriter;

        if (options.EventLogCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(runtimeOptions), "EventLogCapacity must be positive.");
        }

        if (string.IsNullOrWhiteSpace(options.FallbackDialogueText))
        {
            throw new ArgumentException("FallbackDialogueText cannot be empty.", nameof(runtimeOptions));
        }

        session = new AIGameSession(manifest, transport, sessionOptions, this.clock, memoryStore.Game, trace);
        if (manifest.Perception is { } declared)
        {
            perception = new AIPerception(options.Perception);
            // The player's position and room, the companion's when declared, then the player's facing when declared.
            perceivedNodes =
            [
                declared.Player.X, declared.Player.Y, declared.Player.Room,
                .. declared.Companion is { } companion ? [companion.X, companion.Y, companion.Room] : Array.Empty<AIStorageNode>(),
                .. declared.Player.Facing is { } facing ? [facing.Storage] : Array.Empty<AIStorageNode>(),
            ];
        }
    }

    public AIManifest Manifest => manifest;

    public AIGameSession Session => session;

    public EpisodicMemoryStore MemoryStore => memoryStore;

    public string AssetsRoot => assetsRoot;

    public AIHostRuntimeOptions Options => options;

    public bool IsConnected => Volatile.Read(ref connected);

    /// <summary>
    /// A cursor that next drains what the runtime logs from now on or, with <paramref name="fromFirstEvent"/>, from the
    /// first event it logged: for a client that came before the game, which sees all of it.
    /// </summary>
    public AIEventCursor CreateEventCursor(bool fromFirstEvent = false)
    {
        if (fromFirstEvent)
        {
            return new AIEventCursor { NextGameEventSeq = FirstLogSeq, NextSyntheticEventSeq = FirstLogSeq };
        }

        lock (eventSync)
        {
            return new AIEventCursor
            {
                NextGameEventSeq = nextGameEventSeq,
                NextSyntheticEventSeq = nextSyntheticEventSeq,
                SeenDroppedRomEvents = totalDroppedRomEvents,
            };
        }
    }

    public async Task<AIMailboxSnapshot> ConnectAsync(CancellationToken cancellationToken = default)
    {
        await connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await session.ConnectAsync(cancellationToken).ConfigureAwait(false);
            await RecordPollResultAsync(result, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref hasEverConnected, true);
            Volatile.Write(ref connected, true);
            Volatile.Write(ref lastHeartbeatFrame, session.GameFrames);

            return result.Mailbox;
        }
        finally
        {
            connectGate.Release();
        }
    }

    public async Task EnsureInitialConnectAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref hasEverConnected))
        {
            return;
        }

        await connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref hasEverConnected))
            {
                return;
            }

            var result = await session.ConnectAsync(cancellationToken).ConfigureAwait(false);
            await RecordPollResultAsync(result, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref hasEverConnected, true);
            Volatile.Write(ref connected, true);
            Volatile.Write(ref lastHeartbeatFrame, session.GameFrames);
        }
        finally
        {
            connectGate.Release();
        }
    }

    /// <summary>
    /// Polls the ROM mailbox and appends drained events to the broadcast log under one serialization gate
    /// so concurrent callers can never reorder events.
    /// </summary>
    public async Task<AIPollResult> PollAndRecordAsync(CancellationToken cancellationToken = default)
    {
        await pollGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await session.PollAsync(cancellationToken).ConfigureAwait(false);

            // A bark of the game before does not stay on a new game's HUD, nor on a state reloaded under it.
            if (manifest.Ui?.Bark is not null && (result.Resynced || result.Events.Any(ev => ev.StartsNewGame)))
            {
                await session.ClearBarkAsync(cancellationToken).ConfigureAwait(false);
            }

            Volatile.Write(ref hasEverConnected, true);
            Volatile.Write(ref connected, true);
            await RecordPollResultAsync(result, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (AIHostException ex) when (ex is AITransportException or AIProtocolException)
        {
            Volatile.Write(ref connected, false);
            throw;
        }
        finally
        {
            pollGate.Release();
        }
    }

    /// <summary>
    /// One step of the host's background service (<see cref="AIConsole.RunBackgroundLoopAsync"/>): a poll, the heartbeat
    /// when it is due, and the dialogue and perception the class describes. A transport or protocol error leaves the
    /// runtime disconnected.
    /// </summary>
    public async Task ServiceStepAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await PollAndMaintainAsync(sendHeartbeatIfDue: true, cancellationToken).ConfigureAwait(false);
        }
        catch (AIHostException ex) when (ex is AITransportException or AIProtocolException)
        {
            Volatile.Write(ref connected, false);
            throw;
        }
    }

    /// <summary>
    /// Serves the host after a frame of a console it holds itself: <see cref="ServiceStepAsync"/>, where a game whose
    /// mailbox is not live yet (a transport or protocol error) is waited for, as the background loop of
    /// <see cref="AIConsole"/> waits.
    /// </summary>
    public async Task ServeFrameAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await ServiceStepAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AIHostException exception) when (exception is AITransportException or AIProtocolException)
        {
        }
    }

    /// <summary>
    /// Waits for what <paramref name="cursor"/>'s client is to act on, and drains it: a reloaded state, the player's pending
    /// <c>Talk</c> or <c>Said</c>, a phrase whose prepared answer shows, then, unless <paramref name="onlyDialogue"/>, the
    /// game's events and the observations that hold, or else the deadline <paramref name="timeout"/> away. With
    /// <paramref name="latency"/>, how long the client takes to act, an observation wakes it only when its kind usually
    /// holds longer than its age and that latency together (<see cref="AIPerception.UsualHold"/>). While the bark row is taken
    /// (<see cref="AIGameSession.BarkRowTakenAsync"/>), events and observations do not wake it before the deadline: they
    /// wait in the log, and come with the wake once the row frees.
    /// </summary>
    public async Task<AIWaitEventResult> WaitForEventsAsync(
        AIEventCursor cursor,
        TimeSpan timeout,
        bool onlyDialogue,
        TimeSpan? latency = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        var clampedTimeout = timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout;
        var deadline = clock.UtcNow + clampedTimeout;

        while (true)
        {
            (AIPollResult Poll, AIDialogueSnapshot? Dialogue, bool DialoguePending, AILook? View) step;
            try
            {
                step = await PollAndMaintainAsync(sendHeartbeatIfDue: false, cancellationToken).ConfigureAwait(false);
            }
            catch (AIProtocolException ex) when (ex.MismatchKind != AIProtocolMismatchKind.UiFeatureNotDeclared && clock.UtcNow < deadline)
            {
                // A ROM that reboots has no header until it writes it again: the wait goes on, and the poll that finds it
                // back resyncs.
                await DelayUntilNextPollAsync(deadline, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var (poll, dialogue, dialoguePending, view) = step;
            var running = !session.TickFrozen;
            var (hasResync, hasObservation, hasAnswered) = PendingSyntheticEvents(cursor, latency);
            var hasGameEvents = !onlyDialogue && HasPendingGameEvents(cursor);

            string? wakeReason = null;
            if (hasResync)
            {
                wakeReason = "resync";
            }
            else if (dialoguePending)
            {
                wakeReason = "dialogue";
            }
            else if (hasAnswered)
            {
                // The player picked a phrase and already sees its prepared answer: dialogue, which onlyDialogue waits for.
                wakeReason = "said";
            }
            else if (hasGameEvents)
            {
                wakeReason = "event";
            }
            else if (hasObservation && !onlyDialogue)
            {
                wakeReason = AIWaitEventResult.Observation;
            }
            else if (clock.UtcNow >= deadline)
            {
                wakeReason = "timeout";
            }

            // While the companion's last bark has not shown or still shows, what the game logged would bring a bark the
            // row refuses: the wait holds it, until the row frees or the deadline comes, and wakes then with all of it.
            if (wakeReason is "event" or AIWaitEventResult.Observation
                && clock.UtcNow < deadline
                && await session.BarkRowTakenAsync(cancellationToken).ConfigureAwait(false))
            {
                wakeReason = null;
            }

            if (wakeReason is not null)
            {
                // A wait cancelled up to here took nothing: the request stays no one's and the cursor where it was. From
                // here the wake is the client's, with no await that a cancellation could end.
                var state = await session.ReadStateAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (dialoguePending)
                {
                    // The client this returns to learns of the request: it is the client's to answer.
                    TakeDialogueRequest(dialogue!.ReqSeq);
                }

                var drained = DrainEvents(cursor, onlyDialogue);
                return cursor.LastWake = new AIWaitEventResult(
                    Reason: wakeReason,
                    Events: drained.Events,
                    DroppedEventCount: drained.DroppedEventCount,
                    SyntheticEvents: drained.SyntheticEvents,
                    Mailbox: poll.Mailbox,
                    Dialogue: dialogue,
                    DialoguePending: dialoguePending,
                    State: state,
                    Game: drained.Game,
                    Running: running,
                    View: dialoguePending ? view : null);
            }

            await DelayUntilNextPollAsync(deadline, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DelayUntilNextPollAsync(DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        var remaining = deadline - clock.UtcNow;
        var delay = remaining < options.WaitEventPollInterval ? remaining : options.WaitEventPollInterval;
        if (delay > TimeSpan.Zero)
        {
            await clock.DelayAsync(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Drains what the host logged since <paramref name="cursor"/> last drained, as <see cref="WaitForEventsAsync"/> returns
    /// it when it wakes: the ROM events, unless <paramref name="onlyDialogue"/> leaves them, and the synthetic events that
    /// still hold. It reads the log alone: it neither polls the ROM nor takes a dialogue request as a client's.
    /// </summary>
    public AIDrainedEvents DrainEvents(AIEventCursor cursor, bool onlyDialogue = false)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var synthetic = ConsumeSyntheticEvents(cursor);
        var (events, dropped, game) = ConsumeGameEvents(cursor, onlyDialogue);
        return new AIDrainedEvents(events, dropped, synthetic, game);
    }

    /// <summary>The scenes' Tiled maps as designed, read once.</summary>
    public TiledWorldSummary GetWorldSummary()
    {
        lock (worldSync)
        {
            cachedWorld ??= TiledWorldSummarizer.Summarize(manifest, assetsRoot);
            return cachedWorld;
        }
    }

    /// <summary>
    /// The world as it is now: the scenes as designed (<see cref="GetWorldSummary"/>), the active one with the tiles the
    /// game has changed in it (#4280), and every other with the remembered cells its memory keeps (#4307), as the game left
    /// it, read from the game's RAM where the manifest says the SDK keeps them. The memory of the active scene is written
    /// only when the game leaves it, so it shows its change list instead.
    /// </summary>
    public async Task<TiledWorldSummary> ReadWorldAsync(CancellationToken cancellationToken = default)
    {
        var world = GetWorldSummary();
        if (await session.ReadWorldStateAsync(cancellationToken).ConfigureAwait(false) is not { } state)
        {
            return world;
        }

        return new TiledWorldSummary([.. world.Scenes.Select(summary => string.Equals(summary.Name, state.ActiveScene, StringComparison.Ordinal)
            ? summary.WithChanges(state.Changes)
            : summary.WithChanges(state.Remembered.Where(cell => string.Equals(cell.Scene, summary.Name, StringComparison.Ordinal)).Select(cell => cell.Cell)))]);
    }

    public IReadOnlyList<(string Role, string Kind, string? Path, string Text)> LoadPrompts()
    {
        var result = new List<(string Role, string Kind, string? Path, string Text)>(manifest.Prompts.Count);
        foreach (var prompt in manifest.Prompts)
        {
            if (string.Equals(prompt.Kind, "file", StringComparison.Ordinal))
            {
                var relPath = prompt.Path ?? string.Empty;
                var resolved = Path.IsPathRooted(relPath)
                    ? relPath
                    : Path.GetFullPath(Path.Combine(assetsRoot, relPath));
                string text;
                try
                {
                    text = File.ReadAllText(resolved);
                }
                catch (IOException ex)
                {
                    throw new AIManifestException(
                        $"Failed to read prompt file '{resolved}' for role '{prompt.Role}': {ex.Message}", ex);
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new AIManifestException(
                        $"Access denied reading prompt file '{resolved}' for role '{prompt.Role}': {ex.Message}", ex);
                }

                result.Add((prompt.Role, prompt.Kind, prompt.Path, text));
            }
            else
            {
                result.Add((prompt.Role, prompt.Kind, prompt.Path, prompt.Text ?? string.Empty));
            }
        }

        return result;
    }

    public async ValueTask DisposeAsync()
    {
        await session.DisposeAsync().ConfigureAwait(false);
        connectGate.Dispose();
        pollGate.Dispose();
    }

    private async Task<(AIPollResult Poll, AIDialogueSnapshot? Dialogue, bool DialoguePending, AILook? View)> PollAndMaintainAsync(
        bool sendHeartbeatIfDue,
        CancellationToken cancellationToken)
    {
        // Only run ConnectAsync before the first valid connection; after a reset/reload,
        // PollAndRecordAsync lets AIGameSession detect post-reset recovery and emit state_reloaded.
        if (!Volatile.Read(ref hasEverConnected))
        {
            await EnsureInitialConnectAsync(cancellationToken).ConfigureAwait(false);
        }

        // Poll first so session.GameTime reflects the frames elapsed since the last read before checking heartbeat cadence.
        var poll = await PollAndRecordAsync(cancellationToken).ConfigureAwait(false);

        if (sendHeartbeatIfDue)
        {
            await SendHeartbeatIfDueAsync(cancellationToken).ConfigureAwait(false);
        }

        AIDialogueSnapshot? dialogue = null;
        var dialoguePending = false;
        if (manifest.Ui?.Dialogue is { } dialogueUi)
        {
            if ((await session.ServiceDialogueRequestAsync(cancellationToken).ConfigureAwait(false)).Answered is { } answered)
            {
                lock (eventSync)
                {
                    RecordSyntheticLocked(answered);
                }
            }
            dialogue = await session.ReadDialogueStateAsync(cancellationToken).ConfigureAwait(false);
            dialoguePending = AIGameSession.IsPendingAIDialogueRequest(dialogueUi, dialogue);
            if (IsUntakenPastBound(dialoguePending ? dialogue.ReqSeq : null)
                && await AnswerUntakenRequestAsync(dialogue, cancellationToken).ConfigureAwait(false))
            {
                dialogue = await session.ReadDialogueStateAsync(cancellationToken).ConfigureAwait(false);
                dialoguePending = AIGameSession.IsPendingAIDialogueRequest(dialogueUi, dialogue);
            }
        }

        await session.ResendHeldActionAsync(cancellationToken).ConfigureAwait(false);

        var open = manifest.Ui?.Dialogue is { } shownDialogue && dialogue is { } shown && shown.StateCode != shownDialogue.States.Closed;
        var view = TalkView(open) is { } reading ? await reading.ConfigureAwait(false) : null;

        await SamplePerceptionAsync(poll.Mailbox.Busy, poll.Resynced, cancellationToken).ConfigureAwait(false);

        return (poll, dialogue, dialoguePending, view);
    }

    // Sends a heartbeat when HeartbeatInterval of game time has elapsed since the last one, or immediately after a resync
    // (when lastHeartbeatFrame was cleared). A stopped game advances no game time and gets no heartbeat.
    private async Task SendHeartbeatIfDueAsync(CancellationToken cancellationToken)
    {
        var frames = session.GameFrames;
        var last = Volatile.Read(ref lastHeartbeatFrame);
        if (last != NoHeartbeat && AIGameSession.FramesToTime(frames - last) < session.Options.HeartbeatInterval)
        {
            return;
        }

        await session.SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref lastHeartbeatFrame, frames);
    }

    // The talk's view (#4462) while the dialogue is open, in a game that declares its player: the look around the hero, read
    // once, by the first poll that sees the dialogue open, before the player types over the scene, so a Said seconds later
    // carries the view of when the talk opened. Concurrent polls share the read; one that failed, as any read of the console
    // fails its poll, is read again by the next. A look the hero's place refuses (he is off the screen the console shows)
    // leaves the talk without a view, as on a console that gives none a picture.
    private Task<AILook?>? TalkView(bool open)
    {
        if (manifest.Perception is null)
        {
            return null;
        }

        Lazy<Task<AILook?>>? reading;
        lock (dialogueSync)
        {
            if (!open)
            {
                talkView = null;
                return null;
            }

            if (talkView is null || (talkView.IsValueCreated && (talkView.Value.IsFaulted || talkView.Value.IsCanceled)))
            {
                talkView = new Lazy<Task<AILook?>>(ReadTalkViewAsync);
            }

            reading = talkView;
        }

        return reading.Value;
    }

    private async Task<AILook?> ReadTalkViewAsync()
    {
        try
        {
            return await LookAsync(new AILookRequest(AILookForm.Around), talk: true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // Keeps the request the step sees waiting for a reply (null for none), its bound starting afresh for another request
    // (and after a resync, RecordPollResult), and says whether no waiter took it within UntakenDialogueTimeout of game time.
    private bool IsUntakenPastBound(byte? reqSeq)
    {
        var now = session.GameTime;
        lock (dialogueSync)
        {
            if (reqSeq is not { } seq)
            {
                waitingRequest = null;
                return false;
            }

            var request = waitingRequest is not { } known || known.ReqSeq != seq
                ? new WaitingRequest(seq, now)
                : known;
            waitingRequest = request;
            return !request.Taken && now - request.Since >= options.UntakenDialogueTimeout;
        }
    }

    private void TakeDialogueRequest(byte reqSeq)
    {
        var now = session.GameTime;
        lock (dialogueSync)
        {
            waitingRequest = waitingRequest?.ReqSeq == reqSeq
                ? waitingRequest with { Taken = true }
                : new WaitingRequest(reqSeq, now, Taken: true);
        }
    }

    // Answers a request no client took with the fallback text; a client's reply that landed first wins.
    private async Task<bool> AnswerUntakenRequestAsync(AIDialogueSnapshot request, CancellationToken cancellationToken)
    {
        var reply = await session.ReplyDialogueAsync(options.FallbackDialogueText, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (reply.NotRequested)
        {
            return false;
        }

        logWriter?.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[{options.LogPrefix}] No client took the player's {request.ReqKind} within {options.UntakenDialogueTimeout.TotalSeconds}s: answered \"{options.FallbackDialogueText}\"."));
        return true;
    }

    // Samples the declared positions once per SampleInterval of game time, with the notable things and the tiles near the
    // player in the map of his room as it is now; a game that is not in play (AIMailboxSnapshot.Busy: a cover, dialogue, menu or
    // explicit busy) pauses perception, since the player stands still while the ROM's tick still advances, and a reload of
    // the game's state makes it forget what it saw. A stopped game advances no game time, so it takes no sample past its
    // baseline.
    private async Task SamplePerceptionAsync(bool paused, bool resynced, CancellationToken cancellationToken)
    {
        if (perception is null)
        {
            return;
        }

        var now = session.GameTime;
        lock (perceptionSync)
        {
            if (resynced)
            {
                perception.Forget();
                lastPerceptionSample = null;
            }

            if (lastPerceptionSample is { } last && now - last < perception.Options.SampleInterval)
            {
                return;
            }

            lastPerceptionSample = now;
        }

        var declared = manifest.Perception!;
        var (player, companion, _) = await ReadPerceivedAsync(cancellationToken).ConfigureAwait(false);

        // What perception does not see, paused, it need not read.
        var map = paused ? null : await RoomMapAsync(player.Room, cancellationToken).ConfigureAwait(false);
        var (centreX, centreY) = Centre(player);
        IReadOnlyList<AIPerceivedThing> things = map is null
            ? []
            : [.. map.ThingsNear(centreX, centreY, options.Perception.TerrainDistance)
                .Select(thing => new AIPerceivedThing($"{map.Name}/{thing.Class}/{thing.Column},{thing.Row}", thing.Class))];

        var tiles = map?.TilesNear(centreX, centreY, options.Perception.TerrainDistance) ?? [];

        IReadOnlyList<AISyntheticEvent> observations;
        lock (perceptionSync)
        {
            observations = perception.Observe(session.GameTime, player, companion, paused, things, tiles);
        }

        if (observations.Count == 0)
        {
            return;
        }

        var (ahead, around) = map is null ? ([], []) : TerrainNear(map, player, declared.Player.Facing, centreX, centreY);
        observations = observations.Select(observation => observation with { Ahead = ahead, Terrain = around }).ToList();

        lock (eventSync)
        {
            foreach (var observation in observations)
            {
                lastObservations[observation.ThingKey ?? observation.Name] = observation;
                RecordSyntheticLocked(observation);
            }
        }
    }

    /// <summary>
    /// Whether a synthetic event still holds: an observation while its condition has held at every sample since it was
    /// made (<see cref="AIPerception.Holds"/>), as the background loop samples it; any other kind always.
    /// </summary>
    public bool Holds(AISyntheticEvent synthetic)
    {
        ArgumentNullException.ThrowIfNull(synthetic);
        if (synthetic.ObservedAt is null || perception is null)
        {
            return true;
        }

        lock (perceptionSync)
        {
            return perception.Holds(synthetic);
        }
    }

    // How long observations of the name of synthetic usually hold (AIPerception.UsualHold); null for other kinds, and before
    // one stopped holding.
    private TimeSpan? UsualHold(AISyntheticEvent synthetic)
    {
        ArgumentNullException.ThrowIfNull(synthetic);
        if (synthetic.ObservedAt is null || perception is null)
        {
            return null;
        }

        lock (perceptionSync)
        {
            return perception.UsualHold(synthetic.Name);
        }
    }

    // Whether an observation is worth waking a client that takes latency to act: with no latency given, or before its kind
    // ever stopped holding, always; else when its kind usually holds longer than its age and that latency together.
    private bool WakesFor(AISyntheticEvent observation, TimeSpan? latency) =>
        latency is not { } acting || UsualHold(observation) is not { } usual || usual > Age(observation) + acting;

    /// <summary>How long ago an observation was made, in game time (<see cref="AIGameSession.GameTime"/>); zero for other kinds.</summary>
    public TimeSpan Age(AISyntheticEvent synthetic)
    {
        ArgumentNullException.ThrowIfNull(synthetic);
        return synthetic.ObservedAt is { } observedAt ? session.GameTime - observedAt : TimeSpan.Zero;
    }

    /// <summary>The observations that hold now (<see cref="Holds"/>), the last of each name, oldest first.</summary>
    public IReadOnlyList<AISyntheticEvent> CurrentObservations()
    {
        lock (eventSync)
        {
            return [.. lastObservations.Values.Where(Holds).OrderBy(observation => observation.ObservedAt)];
        }
    }

    /// <summary>
    /// A look (#4460): the picture of the form asked (<see cref="AILookForm"/>), with what the host knows about it: where
    /// the hero and the companion stand, the way he faces, what lies in front of him and the terrain in the picture, read
    /// from the declared positions and the maps as they are now, as perception reads them. The player's screen is the view
    /// the console's video memory gives (<see cref="AIScreen.LookAsync"/>, her own dialogue box left out) or, where it
    /// gives none, the hero's scene drawn from its map and art (<see cref="AISceneView"/>, #4464): the window of the
    /// target's screen size around him, the camera not being known. A point of his room off the player's screen is
    /// refused (<see cref="ArgumentException"/>); the companion off it, in his room or another, is seen in her room drawn
    /// around her. With no picture, the look says why (<see cref="AILook.Missing"/>).
    /// </summary>
    public Task<AILook> LookAsync(AILookRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return LookAsync(request, talk: false, cancellationToken);
    }

    // A look; the talk's view (talk) traces as one.
    private async Task<AILook> LookAsync(AILookRequest request, bool talk, CancellationToken cancellationToken)
    {
        if (manifest.Perception is not { } declared)
        {
            throw new AIConfigurationException($"'{manifest.RomFileName}' declares no player's place (AI.ExposePlayer): nothing says where a look stands.");
        }

        var (player, companion, facing) = await ReadPerceivedAsync(cancellationToken).ConfigureAwait(false);
        if (request.Centre == AILookCentre.Companion && companion is null)
        {
            throw new ArgumentException($"'{manifest.RomFileName}' declares no companion (AI.ExposeCompanion).");
        }

        var room = RoomName(player.Room) ?? "a room of no scene";
        var (centreX, centreY) = Centre(player);
        var map = await RoomMapAsync(player.Room, cancellationToken).ConfigureAwait(false);

        // The player's screen: the console's, or, where its video memory gives none, his scene drawn around him.
        var screen = await AIScreen.LookAsync(session, pageBand: false, cancellationToken).ConfigureAwait(false);
        var (shown, source, missing) = (screen.View, AILookSource.Screen, screen.Reason);
        if (shown is null)
        {
            var drawn = Draw(map, player.Room);
            (shown, source, missing) = drawn.View is { } scene
                ? (scene.Around(centreX, centreY, manifest.Viewport.Width, manifest.Viewport.Height), AILookSource.Map, (string?)null)
                : ((AIScreenView?)null, source, $"{missing} {drawn.Reason}");
        }

        var (pointX, pointY, pointRoom) = (request.Centre, companion) switch
        {
            (AILookCentre.Companion, { } she) => (she.X, she.Y, she.Room),
            (AILookCentre.Position, _) => (request.X, request.Y, player.Room),
            _ => (centreX, centreY, player.Room),
        };
        var (view, viewRoom, viewMap) = (shown, player.Room, map);
        if (request.Form != AILookForm.Screen && !(shown is not null && pointRoom == player.Room && Shows(shown, pointX, pointY)))
        {
            if (request.Centre == AILookCentre.Companion)
            {
                // She is off the player's screen: her room drawn around her.
                viewMap = await RoomMapAsync(pointRoom, cancellationToken).ConfigureAwait(false);
                var drawn = Draw(viewMap, pointRoom);
                (view, viewRoom, missing) = (drawn.View, pointRoom, drawn.Reason);
                source = view is null ? source : AILookSource.Map;
            }
            else if (shown is not null)
            {
                throw new ArgumentException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The look is refused: ({pointX}, {pointY}) of {room} is not on the player's screen, which shows ({shown.WorldX}, {shown.WorldY}) to ({shown.WorldX + shown.Width - 1}, {shown.WorldY + shown.Height - 1})."));
            }
        }

        var picture = view is null
            ? null
            : request.Form switch
            {
                AILookForm.Around => view.Around(pointX, pointY, 64, 64).Zoom(4),
                AILookForm.Closeup => view.Around(pointX, pointY, 32, 32).Zoom(8),
                _ => view.Zoom(2),
            };

        AILookActor Actor(AIPerceivedPosition position, string? facing) => new(
            position.X,
            position.Y,
            RoomName(position.Room),
            facing,
            picture is not null && position.Room == viewRoom && Shows(picture, position.X, position.Y) ? picture.Locate(position.X, position.Y) : null);

        IReadOnlyList<TiledTerrainBox> terrain = picture is null || viewMap is null
            ? []
            : [.. viewMap.TerrainIn(picture.WorldX, picture.WorldY, picture.Width / picture.Scale, picture.Height / picture.Scale)
                .Select(box => InPicture(picture, (box.X, box.Y, box.Width, box.Height)) is { } at
                    ? box with { X = at.X, Y = at.Y, Width = at.Width, Height = at.Height }
                    : null)
                .OfType<TiledTerrainBox>()];

        // The cell in front of the hero, named or not, and where the picture shows it when it is of his room.
        var ahead = map is not null && AheadPoint(map, player, declared.Player.Facing, centreX, centreY) is { } front && map.CellAt(front.X, front.Y) is { } cell
            ? new AILookAhead(map.TerrainAt(front.X, front.Y), picture is not null && viewRoom == player.Room ? InPicture(picture, cell) : null)
            : null;

        // The game places its actors in the hero's room.
        var actors = await ReadPlacedAsync(viewRoom == player.Room ? picture : null, cancellationToken).ConfigureAwait(false);
        session.TraceLook(request.Form, missing, talk);
        return new AILook(request.Form, picture, missing, source, picture is null ? null : RoomName(viewRoom), Actor(player, facing), companion is { } her ? Actor(her, null) : null, actors, ahead, terrain);
    }

    // A room's scene drawn from its map, or why it is not: a room of no scene has no map, and a map the host could not read
    // draws nothing.
    private AIScreenLook Draw(TiledSceneSummary? map, long room) => (map, SceneOf(room)) switch
    {
        ({ } scene, _) => AISceneView.Draw(scene),
        (null, { } asset) => new AIScreenLook(null, $"The host could not read the map of scene '{asset.Name}': {Volatile.Read(ref unreadableWorld)}"),
        _ => new AIScreenLook(null, string.Create(CultureInfo.InvariantCulture, $"Room {room} is no scene of the manifest, so no map draws it.")),
    };

    // The live actors the game places (AIPlacedActor), in the manifest's order and by slot: an element holds one while
    // each union tag on its way has its case's value and its active field is set. One batch of RAM reads.
    private async Task<IReadOnlyList<AILookPlaced>> ReadPlacedAsync(AIScreenView? picture, CancellationToken cancellationToken)
    {
        if (manifest.Placed is not { Count: > 0 } placed)
        {
            return [];
        }

        // A leaf inside an array is element 0's, with the array's length and stride: read as the array of its elements.
        static AIStorageNode Slots(AIStorageNode leaf) => leaf.Length is null
            ? leaf
            : new AIStorageNode(AIStorageKind.Array, leaf.Type, null, leaf.Region, null, leaf.Size, leaf.Length, leaf.Stride, new Dictionary<long, string>(), leaf, [], null, []);
        static long At(AIValue value, int slot) => ((AIScalarValue)(value is AIArrayValue slots ? slots.Elements[slot] : value)).RawValue;

        var nodes = placed.SelectMany(actor => new[] { actor.X, actor.Y, actor.Active }.Concat(actor.When.Select(each => each.Tag))).Select(Slots).ToList();
        var values = await session.ReadNodesAsync(nodes, cancellationToken).ConfigureAwait(false);
        var live = new List<AILookPlaced>();
        var first = 0;
        foreach (var actor in placed)
        {
            for (var slot = 0; slot < (actor.X.Length ?? 1); slot++)
            {
                if (At(values[first + 2], slot) != 0 && actor.When.Select((each, index) => At(values[first + 3 + index], slot) == each.Value).All(holds => holds))
                {
                    var (x, y) = ((int)At(values[first], slot), (int)At(values[first + 1], slot));
                    live.Add(new AILookPlaced(actor.Name, actor.Resource, actor.X.Length is null ? null : slot, x, y, picture is not null && Shows(picture, x, y) ? picture.Locate(x, y) : null));
                }
            }

            first += 3 + actor.When.Count;
        }

        return live;
    }

    // Whether a view shows a position of the scene.
    private static bool Shows(AIScreenView view, int x, int y)
    {
        var (column, row) = view.Locate(x, y);
        return column >= 0 && row >= 0 && column < view.Width && row < view.Height;
    }

    // The player's and the companion's positions and rooms, as the game declares them, the player's with the way he faces,
    // and the label of his facing; null for what the game does not declare.
    private async Task<(AIPerceivedPosition Player, AIPerceivedPosition? Companion, string? Facing)> ReadPerceivedAsync(CancellationToken cancellationToken)
    {
        var values = await session.ReadNodesAsync(perceivedNodes, cancellationToken).ConfigureAwait(false);
        AIPerceivedPosition Position(int at) => new(
            (int)((AIScalarValue)values[at]).RawValue,
            (int)((AIScalarValue)values[at + 1]).RawValue,
            ((AIScalarValue)values[at + 2]).RawValue);

        var declared = manifest.Perception!;
        var player = Position(0);
        string? label = null;
        if (declared.Player.Facing is not null)
        {
            // A label that names no direction, such as a None, faces no way.
            label = ((AIScalarValue)values[^1]).EnumName;
            player = player with { Facing = label is not null && AIPerceivedFacing.Directions.TryGetValue(label, out var step) ? step : (0, 0) };
        }

        return (player, declared.Companion is not null ? Position(3) : null, label);
    }

    // The point what lies around the player is measured from: the centre of his body when the game declares its size, else
    // his declared point.
    private (int X, int Y) Centre(AIPerceivedPosition player) =>
        manifest.Perception!.Player.Facing is { } body && player.Facing is not null
            ? (player.X + (body.Width / 2), player.Y + (body.Height / 2))
            : (player.X, player.Y);

    // The scene whose value a room holds; null for a room of no scene.
    private AISceneAsset? SceneOf(long room) => manifest.Assets.Scenes.FirstOrDefault(scene => scene.Value == room);

    // The name of the scene a room is; null for a room of no scene.
    private string? RoomName(long room) => SceneOf(room)?.Name;

    // The map of a room as it is now: the scene whose value the room holds; none for a room of no scene. Maps the host
    // cannot read (a wrong asset root) leave observations and looks without terrain, things or a drawn scene, and say so
    // once in the log.
    private async Task<TiledSceneSummary?> RoomMapAsync(long room, CancellationToken cancellationToken)
    {
        if (SceneOf(room) is not { } asset)
        {
            return null;
        }

        TiledWorldSummary world;
        try
        {
            world = await ReadWorldAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AIManifestException ex)
        {
            Volatile.Write(ref unreadableWorld, ex.Message);
            lock (worldSync)
            {
                if (!loggedUnreadableWorld)
                {
                    loggedUnreadableWorld = true;
                    logWriter?.WriteLine($"[{options.LogPrefix}] Observations carry no terrain: {ex.Message}");
                }
            }

            return null;
        }

        return world.Scenes.First(scene => string.Equals(scene.Name, asset.Name, StringComparison.Ordinal));
    }

    // The terrain ahead of the player and around him, measured from (centreX, centreY), as AheadPoint says: ahead is the
    // map cell in front of him, and around what lies within TerrainDistance of that point but ahead.
    private (IReadOnlyList<string> Ahead, IReadOnlyList<string> Around) TerrainNear(
        TiledSceneSummary map,
        AIPerceivedPosition player,
        AIPerceivedFacing? body,
        int centreX,
        int centreY)
    {
        IReadOnlyList<string> ahead = AheadPoint(map, player, body, centreX, centreY) is { } point ? map.TerrainAt(point.X, point.Y) : [];
        var around = map.TerrainNear(centreX, centreY, options.Perception.TerrainDistance).Except(ahead, StringComparer.Ordinal).ToList();
        return (ahead, around);
    }

    // A point of the map cell in front of the player, measured from (centreX, centreY): with a declared facing, the centre
    // of his body, and the point one half-body and one half-tile from it along the way he faces; none without one, or
    // facing no way.
    private static (int X, int Y)? AheadPoint(TiledSceneSummary map, AIPerceivedPosition player, AIPerceivedFacing? body, int centreX, int centreY) =>
        body is null || player.Facing is not { } facing || facing == (0, 0)
            ? null
            : (centreX + (facing.X * ((body.Width / 2) + (map.TileWidth / 2))), centreY + (facing.Y * ((body.Height / 2) + (map.TileHeight / 2))));

    // The box of a picture that shows an area of its scene, given in the scene's pixels, clipped to the picture; none when
    // the picture shows none of it.
    private static AILookBox? InPicture(AIScreenView picture, (int X, int Y, int Width, int Height) area)
    {
        var (left, top) = (Math.Max(area.X, picture.WorldX), Math.Max(area.Y, picture.WorldY));
        var right = Math.Min(area.X + area.Width, picture.WorldX + (picture.Width / picture.Scale));
        var bottom = Math.Min(area.Y + area.Height, picture.WorldY + (picture.Height / picture.Scale));
        if (right <= left || bottom <= top)
        {
            return null;
        }

        var (x, y) = picture.Locate(left, top);
        return new AILookBox(x, y, (right - left) * picture.Scale, (bottom - top) * picture.Scale);
    }

    // Records the poll, then marks the playthrough in the mailbox as the memory's game, so that a state of it reloaded, or a
    // host attached again, does not begin a game the memory already began.
    private async Task RecordPollResultAsync(AIPollResult poll, CancellationToken cancellationToken)
    {
        RecordPollResult(poll);
        await session.MarkGameAsync(memoryStore.Game, cancellationToken).ConfigureAwait(false);
    }

    // Records each drained event with the game it belongs to: an event that starts a new game begins it in the memory, and
    // belongs to it. A memory persistence error is logged, and loses no event.
    private void RecordPollResult(AIPollResult poll)
    {
        lock (eventSync)
        {
            if (poll.DroppedEventCount > 0)
            {
                totalDroppedRomEvents += poll.DroppedEventCount;
            }

            foreach (var ev in poll.Events)
            {
                if (ev.StartsNewGame)
                {
                    BeginGame(ev.Name);
                }

                gameEvents.Add(new RecordedGameEvent(nextGameEventSeq++, new AIRecordedGameEvent(ev, memoryStore.Game)));
                while (gameEvents.Count > options.EventLogCapacity)
                {
                    gameEvents.RemoveAt(0);
                }
            }

            foreach (var synthetic in poll.SyntheticEvents)
            {
                RecordSyntheticLocked(synthetic);
            }
        }

        // A reloaded state's request is another, whatever its reqSeq: its bound starts afresh, and a rebooted ROM needs a
        // fresh heartbeat on the next service step.
        if (poll.Resynced)
        {
            lock (dialogueSync)
            {
                waitingRequest = null;
                talkView = null;
            }

            Volatile.Write(ref lastHeartbeatFrame, NoHeartbeat);
        }
    }

    // A new game: the memory archives the game before, and perception finds its things anew.
    private void BeginGame(string reason)
    {
        if (perception is not null)
        {
            lock (perceptionSync)
            {
                perception.BeginGame();
            }
        }

        try
        {
            memoryStore.BeginGame(reason);
        }
        catch (AIMemoryStoreException ex)
        {
            logWriter?.WriteLine($"[{options.LogPrefix}] Failed to update episodic memory on ROM event: {ex.Message}");
        }
    }

    private void RecordSyntheticLocked(AISyntheticEvent synthetic)
    {
        syntheticEvents.Add(new RecordedSyntheticEvent(nextSyntheticEventSeq++, synthetic));
        while (syntheticEvents.Count > options.EventLogCapacity)
        {
            syntheticEvents.RemoveAt(0);
        }
    }

    // The synthetic events the cursor has not drained that hold, by kind; an observation counts only when it would still
    // hold once a client that takes latency to act acts on it (WakesFor).
    private (bool Resync, bool Observation, bool Answered) PendingSyntheticEvents(AIEventCursor cursor, TimeSpan? latency)
    {
        lock (eventSync)
        {
            var resync = false;
            var observation = false;
            var answered = false;
            foreach (var entry in syntheticEvents)
            {
                if (entry.LogSeq >= cursor.NextSyntheticEventSeq && Holds(entry.Event))
                {
                    resync |= entry.Event.Kind == AISyntheticEventKind.StateReloaded;
                    observation |= entry.Event.Kind == AISyntheticEventKind.Observation && WakesFor(entry.Event, latency);
                    answered |= entry.Event.Kind == AISyntheticEventKind.Answered;
                }
            }

            return (resync, observation, answered);
        }
    }

    private bool HasPendingGameEvents(AIEventCursor cursor)
    {
        lock (eventSync)
        {
            return cursor.NextGameEventSeq < nextGameEventSeq
                || cursor.SeenDroppedRomEvents < totalDroppedRomEvents;
        }
    }

    private IReadOnlyList<AISyntheticEvent> ConsumeSyntheticEvents(AIEventCursor cursor)
    {
        lock (eventSync)
        {
            if (cursor.NextSyntheticEventSeq >= nextSyntheticEventSeq)
            {
                return [];
            }

            // An observation that no longer holds is withdrawn: the player has moved on.
            var list = new List<AISyntheticEvent>();
            foreach (var entry in syntheticEvents)
            {
                if (entry.LogSeq >= cursor.NextSyntheticEventSeq && Holds(entry.Event))
                {
                    list.Add(entry.Event);
                }
            }

            cursor.NextSyntheticEventSeq = nextSyntheticEventSeq;
            return list;
        }
    }

    // The events the cursor has not drained, unless onlyDialogue leaves them, and the game they reach: read in the section
    // that records events and begins games, it is the game of the last event recorded.
    private (IReadOnlyList<AIRecordedGameEvent> Events, int DroppedCount, int Game) ConsumeGameEvents(AIEventCursor cursor, bool onlyDialogue)
    {
        lock (eventSync)
        {
            var game = memoryStore.Game;
            if (onlyDialogue)
            {
                return ([], 0, game);
            }

            var dropped = (int)Math.Min(int.MaxValue, Math.Max(0, totalDroppedRomEvents - cursor.SeenDroppedRomEvents));
            cursor.SeenDroppedRomEvents = totalDroppedRomEvents;

            if (cursor.NextGameEventSeq >= nextGameEventSeq)
            {
                return ([], dropped, game);
            }

            if (gameEvents.Count > 0 && gameEvents[0].LogSeq > cursor.NextGameEventSeq)
            {
                var logDropped = gameEvents[0].LogSeq - cursor.NextGameEventSeq;
                dropped = (int)Math.Min(int.MaxValue, dropped + logDropped);
            }

            var list = new List<AIRecordedGameEvent>();
            foreach (var entry in gameEvents)
            {
                if (entry.LogSeq >= cursor.NextGameEventSeq)
                {
                    list.Add(entry.Event);
                }
            }

            cursor.NextGameEventSeq = nextGameEventSeq;
            return (list, dropped, game);
        }
    }

    private sealed record RecordedGameEvent(long LogSeq, AIRecordedGameEvent Event);

    private sealed record RecordedSyntheticEvent(long LogSeq, AISyntheticEvent Event);

    private sealed record WaitingRequest(byte ReqSeq, TimeSpan Since, bool Taken = false);
}
