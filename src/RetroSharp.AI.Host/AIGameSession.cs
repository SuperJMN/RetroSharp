namespace RetroSharp.AI.Host;

using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed record AIGameSessionOptions
{
    /// <summary>How often, in game time (60 Hz frames), the host bumps <c>hostHeartbeat</c>: 500 ms = 30 frames.</summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan CommandPollInterval { get; init; } = TimeSpan.FromMilliseconds(15);

    public int StateReadCoalesceGap { get; init; } = 16;

    public int MaxDialoguePages { get; init; } = 16;

    /// <summary>The frames a bark shows for: 2 s at 60 Hz, long enough to read a row.</summary>
    public byte BarkFrames { get; init; } = 120;

    /// <summary>
    /// How long the ROM's tick may stay still before the game counts as not running (<see cref="AIGameSession.TickFrozen"/>):
    /// 60 frames, longer than any stretch a game spends without <c>AI.Poll</c>, which takes no command either.
    /// </summary>
    public TimeSpan FrozenTickTimeout { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Snapshot parsed from a single contiguous read of the ROM's SPSC mailbox. <paramref name="Busy"/> is whether the
/// game was not in play in its last frame (<c>AI.Poll</c>'s <c>busy</c> or <c>Scene.IsCovered()</c>).
/// <paramref name="HostGame"/> and <paramref name="HostGameEvent"/> are the host's mark: the memory's game the
/// playthrough is (0 until a host marks it) and the last event the host recorded in it.
/// </summary>
public sealed record AIMailboxSnapshot(
    byte Magic,
    byte ProtocolVersion,
    ushort BuildId,
    ushort Tick,
    bool Busy,
    byte AppliedCmdSeq,
    byte CmdResult,
    byte HostHeartbeat,
    byte CmdSeq,
    byte CmdActionId,
    byte EventHead,
    ushort HostGame,
    byte HostGameEvent,
    byte[] RawBytes);

/// <summary>
/// Named gameplay event drained from the ROM's SPSC event ring buffer; <paramref name="StartsNewGame"/> when
/// the game's manifest lists its id in <c>newGameEvents</c>.
/// </summary>
public sealed record AIGameEvent(byte Sequence, byte EventId, string Name, byte Arg0, byte Arg1, bool StartsNewGame);

public enum AISyntheticEventKind
{
    StateReloaded,

    /// <summary>
    /// What <see cref="AIPerception"/> noticed of the player's movement around the companion, or a notable thing he came
    /// upon.
    /// </summary>
    Observation,

    /// <summary>
    /// The player picked a phrase and saw the answer the client prepared for it (<see cref="AIDialogueAnswer"/>), shown by
    /// the host with no client turn.
    /// </summary>
    Answered,
}

public sealed record AISyntheticEvent(AISyntheticEventKind Kind, string Name, string Reason)
{
    /// <summary>
    /// The terrain near the player when an observation fired, nearest first: the tileset classes of the player's map around
    /// him (<see cref="TiledSceneSummary.TerrainNear"/>), less those of <see cref="Ahead"/>; empty away from it or when the
    /// game's room names no map.
    /// </summary>
    public IReadOnlyList<string> Terrain { get; init; } = [];

    /// <summary>
    /// The terrain in front of the player when an observation fired: the tileset classes of the map cell he faces
    /// (<see cref="TiledSceneSummary.TerrainAt"/>); empty when the game declares no facing (<see cref="AIPerceivedFacing"/>),
    /// he faces no way or nothing classed.
    /// </summary>
    public IReadOnlyList<string> Ahead { get; init; } = [];

    /// <summary>
    /// The notable thing the player came upon, by its class (<see cref="TiledThing.Class"/>), such as <c>cave mouth</c>: set
    /// on <c>player_finds</c> alone.
    /// </summary>
    public string? Thing { get; init; }

    // Which thing of which scene the player came upon (AIPerceivedThing.Key), for whether the find still holds.
    internal string? ThingKey { get; init; }

    /// <summary>
    /// When <see cref="AIPerception"/> made an observation, in game time (<see cref="AIGameSession.GameTime"/>); null for
    /// other kinds. The host reports whether it still holds (<see cref="AIHostRuntime.Holds"/>) and how long ago it was made
    /// (<see cref="AIHostRuntime.Age"/>).
    /// </summary>
    public TimeSpan? ObservedAt { get; init; }
}

public sealed record AIPollResult(
    AIMailboxSnapshot Mailbox,
    IReadOnlyList<AIGameEvent> Events,
    int DroppedEventCount,
    bool Resynced,
    IReadOnlyList<AISyntheticEvent> SyntheticEvents);

public enum AICommandStatus
{
    None,
    Applied,

    /// <summary>The game was busy: the host holds the command and sends it again once the game is free.</summary>
    Held,
    RejectedInvalid,
    Unknown,
    Timeout,
    AbortedByResync,
    PendingCommandInFlight,
}

public sealed record AICommandResult(
    AICommandStatus Status,
    byte CommandSeq,
    byte RawResultCode,
    bool Resynced);

/// <summary>
/// Snapshot parsed from a single contiguous read of #4214's SPSC <c>AIDialogueMailbox</c>.
/// State, request-kind, view-kind, and proactive-result names are resolved from the manifest's enum maps.
/// </summary>
public sealed record AIDialogueSnapshot(
    byte StateCode,
    string State,
    byte ReqSeq,
    byte ReqKindCode,
    string ReqKind,
    byte ReqArg,
    byte AckRespSeq,
    byte AckProactiveSeq,
    byte ProactiveResultCode,
    string ProactiveResult,
    byte RespSeq,
    byte ProactiveSeq,
    byte ViewKindCode,
    string ViewKind,
    byte PageIndex,
    byte PageCount,
    byte OptionCount,
    string? Said = null,
    byte? SaidOption = null);

/// <summary>
/// Whether the host answered a dialogue request itself (<see cref="AIGameSession.ServiceDialogueRequestAsync"/>), and,
/// when that answer was one the client prepared, what the player said and saw.
/// </summary>
public sealed record AIDialogueServiceResult(bool Served, AISyntheticEvent? Answered = null)
{
    public static AIDialogueServiceResult NotServed { get; } = new(Served: false);
}

/// <summary>A move a prepared answer carries: an actor action of the manifest and its arguments.</summary>
public sealed record AIDialogueMove(byte ActionId, IReadOnlyDictionary<string, object?>? Arguments = null);

/// <summary>
/// The answer to one phrase a reply or a preloaded talk offers, with the same text rules as the reply: the host shows it
/// as soon as the player picks that phrase, with no client turn, and sends the move it carries, which runs as the player
/// closes the box. Its own phrases have no answers.
/// </summary>
public sealed record AIDialogueAnswer(
    string Text,
    IReadOnlyList<string>? Pages = null,
    IReadOnlyList<string>? Options = null,
    AIDialogueMove? Move = null);

/// <summary>
/// A reply or preload as the host staged it, or why it staged nothing: a preload while the box is open is
/// <see cref="RejectedBusy"/>, and a reply when the game asks for none is <see cref="NotRequested"/>.
/// </summary>
public sealed record AIDialogueReplyResult(
    byte CommitSeq,
    int PageCount,
    int OptionCount,
    IReadOnlyList<string> Options,
    bool RejectedBusy = false,
    bool NotRequested = false);

/// <summary>What became of a bark: shown on its row at once, held until the game is free, or refused as busy.</summary>
public enum AIBarkStatus
{
    /// <summary>The bark shows now, for its frames.</summary>
    Shown,

    /// <summary>The game is not in play: the bark waits, and shows for its frames once the game is free.</summary>
    Held,

    /// <summary>The last bark has not shown yet or still shows: this one is dropped.</summary>
    RejectedBusy,
}

/// <summary>The bark's row as the font writes it, and what became of it.</summary>
public sealed record AIBarkResult(string Text, AIBarkStatus Status);

/// <summary>
/// Universal RetroSharp.AI protocol engine: single-read mailbox poll, header/buildId verification, heartbeat,
/// save-state/reset resynchronization, host-side SPSC event ring draining, typed resource reading, atomic
/// action dispatch, local dialogue pagination/view-swap, and one-row HUD barks.
/// </summary>
public sealed class AIGameSession : IAsyncDisposable
{
    /// <summary>The nominal frame rate (60 Hz) that turns the ROM's frame count into game time.</summary>
    public const int GameFramesPerSecond = 60;

    private readonly AIManifest manifest;
    private readonly IEmulatorMemoryTransport transport;
    private readonly AIGameSessionOptions options;
    private readonly IAIHostClock clock;
    private readonly AIStateReader stateReader;
    private readonly AIHostTrace? trace;
    private readonly SemaphoreSlim gate = new(1, 1);

    // Whether the transaction holding the gate has read the game's mailbox header there (EnterAsync, WriteLockedAsync).
    private bool headerHeld;

    private bool initialized;
    private bool awaitingPostResetRecovery;
    private ushort lastTick;
    private long gameFrames;
    private byte lastCmdSeq;
    private byte? pendingTimedOutCmdSeq;
    private byte eventCursor;
    private byte hostHeartbeat;

    // When a mailbox read first found the tick lastTick holds, and whether it had stayed for FrozenTickTimeout.
    private DateTimeOffset lastTickSince;
    private bool tickFrozen;

    // Local dialogue cache & SPSC sequence state
    private PaginatedDialogue? cachedDialogue;
    // The answers prepared for the first phrases of cachedDialogue, in their order: read only while it is staged, so
    // dropping cachedDialogue drops them.
    private IReadOnlyList<StagedAnswer> stagedAnswers = [];
    private byte? lastDialogueRespSeq;
    // The last dialogue request the host saw, which the trace wrote.
    private byte? lastSeenReqSeq;
    private byte dialogueProactiveSeq;
    private bool hasPendingDialoguePreload;

    // Per actor, the last command sent that the ROM has not yet taken (applied or invalid), oldest first.
    private readonly List<PendingAction> pendingActions = [];

    // The state_reloaded of the last resync, until a poll reports it (a send can find a resync too).
    private AISyntheticEvent? unreportedResync;

    // The new games the ring held when the host last took its head without draining it, until a poll or a connect reports them.
    private readonly List<AIGameEvent> unreportedNewGames = [];

    // The number of the memory's game being played, and the mark the mailbox held when last read (MarkGameAsync).
    private int game;
    private (ushort Game, byte Event) mailboxMark;
    // Whether the last mailbox read found the game busy, so that a held command waits for it to be free.
    private bool gameBusy;

    // The ranges of the CPU bus the console refused (ReadBusAsync), with its refusal, until the host resyncs. Its own lock:
    // a read of the bus does not take the gate.
    private readonly Dictionary<AIBusRange, AIBusRefusal> refusedBus = [];

    // The resyncs so far, under refusedBus's lock: a refusal read across one is not kept.
    private int busResyncs;

    // HUD bark SPSC sequence state
    private byte lastBarkSeq;
    private bool barkSeqInitialized;

    public AIGameSession(
        AIManifest manifest,
        IEmulatorMemoryTransport transport,
        AIGameSessionOptions? options = null,
        IAIHostClock? clock = null,
        int game = 1,
        AIHostTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(transport);
        this.manifest = manifest;
        this.transport = transport;
        this.options = options ?? new AIGameSessionOptions();
        this.clock = clock ?? SystemAIHostClock.Instance;
        this.game = game;
        this.trace = trace;
        stateReader = new AIStateReader(manifest, transport, this.options.StateReadCoalesceGap);
    }

    public AIManifest Manifest => manifest;

    public AIGameSessionOptions Options => options;

    public bool HasPendingDialoguePreload => hasPendingDialoguePreload;

    /// <summary>
    /// Whether the game is not running: the last mailbox read found the tick, which <c>AI.Poll</c> advances once a frame,
    /// where it was <see cref="AIGameSessionOptions.FrozenTickTimeout"/> ago or earlier, as in a crashed emulator or a
    /// debugger's pause. A read that finds it moved, a reboot's or a reload's included, ends it.
    /// </summary>
    public bool TickFrozen => Volatile.Read(ref tickFrozen);

    /// <summary>
    /// Frames the ROM's <c>tick</c> has advanced across this session's mailbox reads: a <c>u16</c> that wraps, with a
    /// connect or a resync starting its tick baseline afresh without moving the count back. Zero frames advance while the
    /// game is stopped.
    /// </summary>
    public long GameFrames => Volatile.Read(ref gameFrames);

    /// <summary>Elapsed game time for <see cref="GameFrames"/> at 60 Hz; exact for every multiple of 3 frames (50 ms).</summary>
    public TimeSpan GameTime => FramesToTime(GameFrames);

    /// <summary>Turns a count of 60 Hz game frames into game time, exact for every multiple of 3 frames (50 ms).</summary>
    public static TimeSpan FramesToTime(long frames) =>
        TimeSpan.FromTicks(frames * TimeSpan.TicksPerSecond / GameFramesPerSecond);

    /// <summary>
    /// Sends again the oldest actor command the game held as busy, if any, once the last mailbox read found the game free
    /// (<see cref="AIMailboxSnapshot.Busy"/>): it runs then, and an answer of busy holds it until the game is free again.
    /// Returns whether a command was sent.
    /// </summary>
    public async Task<bool> ResendHeldActionAsync(CancellationToken cancellationToken = default)
    {
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var held = pendingActions.Find(action => action.InFlightSeq is null);
            if (held is null || gameBusy)
            {
                return false;
            }

            await SendCommandLockedAsync(held.Actor, held.Tool, held.Args, cancellationToken, held).ConfigureAwait(false);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Performs a single contiguous mailbox read, verifies <c>{magic, protocolVersion, buildId}</c>,
    /// initializes host cursors from ROM state, and sends the initial heartbeat. Its events are the new games the ROM's
    /// event ring still holds (<see cref="AdoptEventHeadLocked"/>).
    /// </summary>
    public async Task<AIPollResult> ConnectAsync(CancellationToken cancellationToken = default)
    {
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = await ReadAndVerifyMailboxLockedAsync(cancellationToken).ConfigureAwait(false);
            initialized = true;
            awaitingPostResetRecovery = false;
            lastTick = snapshot.Tick;
            lastCmdSeq = snapshot.AppliedCmdSeq;
            pendingTimedOutCmdSeq = null;
            AdoptEventHeadLocked(snapshot);
            hostHeartbeat = snapshot.HostHeartbeat;

            await SendHeartbeatLockedAsync(cancellationToken).ConfigureAwait(false);
            return new AIPollResult(snapshot, TakeUnreportedNewGamesLocked(), DroppedEventCount: 0, Resynced: false, SyntheticEvents: []);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Marks the playthrough as <paramref name="game"/>, the memory's game once it recorded every event reported so far:
    /// writes the mailbox's game mark, that game and the last event the host drained, when the mailbox does not hold it
    /// already. A connect or a resync that finds the mark of the game being played reports only the new games after
    /// that event (<see cref="AdoptEventHeadLocked"/>).
    /// </summary>
    public async Task MarkGameAsync(int game, CancellationToken cancellationToken = default)
    {
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            this.game = game;
            // Only a poll that drained events, or began a game, writes: a state loaded since the last read keeps its own
            // mark on every other poll, which a write computed from that read would overwrite.
            (ushort Game, byte Event) mark = ((ushort)game, unchecked((byte)(eventCursor - 1)));
            if (!initialized || mark == mailboxMark)
            {
                return;
            }

            // The event before the game: a mark torn between the two writes names an older game, which reports every
            // new game the ring holds, never fewer.
            var fields = manifest.Protocol.Fields;
            await WriteByteAsync(fields.HostGameEvent, mark.Event, cancellationToken).ConfigureAwait(false);
            await WriteLockedAsync(fields.HostGame, new byte[] { (byte)mark.Game, (byte)(mark.Game >> 8) }, cancellationToken).ConfigureAwait(false);
            mailboxMark = mark;
        }
        catch (AITransportException)
        {
            DropPendingActionsOnDisconnectLocked();
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SendHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SendHeartbeatLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The bytes of <paramref name="ranges"/> of the console's CPU bus as one snapshot
    /// (<see cref="IEmulatorMemoryTransport.ReadBusAsync"/>), or the console's refusal of one of them. A range the console
    /// refused is not asked again: a read that holds it gets that refusal and sends nothing, until the host resyncs (a
    /// reloaded state or a reset) or, as the console runs another game, another session reads. It does not wait for the
    /// session's mailbox transactions.
    /// </summary>
    public async Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        int resyncs;
        lock (refusedBus)
        {
            if (ranges.Select(range => refusedBus.GetValueOrDefault(range)).OfType<AIBusRefusal>().FirstOrDefault() is { } refused)
            {
                return AIBusRead.Refused(refused.Range, refused.Answer);
            }

            resyncs = busResyncs;
        }

        var read = await transport.ReadBusAsync(ranges, cancellationToken).ConfigureAwait(false);
        if (read.Refusal is { } refusal)
        {
            lock (refusedBus)
            {
                if (resyncs == busResyncs)
                {
                    refusedBus[refusal.Range] = refusal;
                }
            }
        }

        return read;
    }

    /// <summary>
    /// The frame the console shows now (<see cref="IEmulatorMemoryTransport.ReadFrameAsync"/>), or why it gives none. It
    /// does not wait for the session's mailbox transactions.
    /// </summary>
    public Task<AIFrameRead> ReadFrameAsync(CancellationToken cancellationToken = default) => transport.ReadFrameAsync(cancellationToken);

    /// <summary>
    /// Polls the contiguous mailbox in one read, checks header integrity, detects save-state loads or resets,
    /// and drains new events from the ROM's SPSC event ring without writing any bytes to ROM RAM.
    /// </summary>
    public async Task<AIPollResult> PollAsync(CancellationToken cancellationToken = default)
    {
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await PollLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AIStateSnapshot> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await stateReader.ReadAllResourcesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<AIValue>> ReadNodesAsync(IReadOnlyList<AIStorageNode> nodes, CancellationToken cancellationToken = default)
    {
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await stateReader.ReadNodesAsync(nodes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The world state the game's SDK keeps, read in one batch: the active scene's name, null when the manifest cannot tell
    /// (no scene active yet, one it does not name, or a game with several scenes that activates none); the tiles the game
    /// has changed in that scene, each authored collectible <c>Scene.Collect</c> took there (#4308), as the tile it shows
    /// once taken, then each change of the change list (#4280), which a cell's later change follows; and, by scene, the
    /// remembered cells its memory holds (#4307), each with the tile it shows. Null when the manifest describes no world
    /// state.
    /// </summary>
    public async Task<AIWorldState?> ReadWorldStateAsync(CancellationToken cancellationToken = default)
    {
        if (manifest.World is not { } world)
        {
            return null;
        }

        AIStorageNode?[] parts = [world.ActiveScene, world.Collectibles, world.TileChanges, world.Memory];
        var read = await ReadNodesAsync([.. parts.OfType<AIStorageNode>()], cancellationToken).ConfigureAwait(false);
        var next = 0;
        AIValue? Next(AIStorageNode? part) => part is null ? null : read[next++];
        var (activeScene, collectibles, tileChanges, memory) = (Next(world.ActiveScene), (AIStructValue?)Next(world.Collectibles), (AIStructValue?)Next(world.TileChanges), (AIStructValue?)Next(world.Memory));
        int Number(AIStructValue value, string field) => (int)((AIScalarValue)value.Fields[field]).RawValue;
        string? Label(AIStructValue value, string field) => ((AIScalarValue)value.Fields[field]).EnumName;
        var active = activeScene is AIScalarValue scene
            ? scene.EnumName
            : manifest.Assets.Scenes.Count == 1 ? manifest.Assets.Scenes[0].Name : null;

        var changes = new List<AITileChange>();
        // A collectible of the active scene (with no scene, of the only one of a game that activates none) whose bit is set
        // is taken.
        foreach (var cell in collectibles?.Fields.Values.Cast<AIStructValue>() ?? [])
        {
            if ((!cell.Fields.ContainsKey("scene") || Label(cell, "scene") == active)
                && (Number(cell, "taken") & Number(cell, "mask")) != 0
                && Label(cell, "collected") is { } collected)
            {
                changes.Add(new AITileChange(Number(cell, "column"), Number(cell, "row"), collected));
            }
        }

        if (tileChanges is not null)
        {
            var entries = ((AIArrayValue)tileChanges.Fields["changes"]).Elements;
            foreach (var entry in entries.Take(Math.Min(Number(tileChanges, "count"), entries.Count)).Cast<AIStructValue>())
            {
                // A tile number the manifest names no tile for is left out.
                if (Label(entry, "tile") is { } tile)
                {
                    changes.Add(new AITileChange(Number(entry, "column"), Number(entry, "row"), tile));
                }
            }
        }

        var remembered = new List<(string Scene, AITileChange Cell)>();
        // A byte that names no tile leaves its cell as Tiled drew it.
        foreach (var cell in memory?.Fields.Values.Cast<AIStructValue>() ?? [])
        {
            if (Label(cell, "tile") is { } tile)
            {
                remembered.Add((Label(cell, "scene")!, new AITileChange(Number(cell, "column"), Number(cell, "row"), tile)));
            }
        }

        return new AIWorldState(active, active is null ? [] : changes, remembered);
    }

    public async Task<AIValue> ReadResourceAsync(string resourceName, CancellationToken cancellationToken = default)
    {
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await stateReader.ReadResourceAsync(resourceName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<AICommandResult> ExecuteActionAsync(
        string actorName,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        var (actor, tool) = manifest.FindTool(actorName, toolName)
            ?? throw new AIActionValidationException($"Tool '{actorName}.{toolName}' is not declared in the manifest.");
        return ExecuteToolAsync(actor, tool, arguments, cancellationToken);
    }

    public Task<AICommandResult> ExecuteActionAsync(
        byte actionId,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        var (actor, tool) = manifest.FindToolByActionId(actionId)
            ?? throw new AIActionValidationException($"Action ID {actionId} is not declared in the manifest.");
        return ExecuteToolAsync(actor, tool, arguments, cancellationToken);
    }

    public async Task<AIDialogueSnapshot> ReadDialogueStateAsync(CancellationToken cancellationToken = default)
    {
        var dialogue = RequireDialogueUi();
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadDialogueSnapshotLockedAsync(dialogue, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Whether the player waits for a reply: a <c>Talk</c> or <c>Said</c> request the host has not answered, in a box still
    /// waiting on it. A request the player cancelled with B, or that a lost connection closed, waits for nothing.
    /// </summary>
    public static bool IsPendingAIDialogueRequest(AIDialogueUiManifest dialogueUi, AIDialogueSnapshot snapshot)
    {
        var isAiRequest = snapshot.ReqKindCode == dialogueUi.RequestKinds.Talk
            || snapshot.ReqKindCode == dialogueUi.RequestKinds.Said;
        return isAiRequest && snapshot.ReqSeq != snapshot.RespSeq && snapshot.StateCode == dialogueUi.States.WaitingAI;
    }

    public async Task<AIDialogueReplyResult> ReplyDialogueAsync(
        string text,
        IReadOnlyList<string>? explicitPages = null,
        IReadOnlyList<string>? dialogueOptions = null,
        IReadOnlyList<AIDialogueAnswer>? answers = null,
        CancellationToken cancellationToken = default)
    {
        var dialogue = RequireDialogueUi();
        var (paginated, menuFirst) = Paginate(dialogue, text, explicitPages, dialogueOptions);
        var staged = StageAnswers(dialogue, paginated, answers);

        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A reply answers the player's pending request and nothing else: while the player reads a reply or turns its
            // page, another would swap the pages under the one on screen (#4344).
            var snapshot = await ReadDialogueSnapshotLockedAsync(dialogue, cancellationToken).ConfigureAwait(false);
            if (!IsPendingAIDialogueRequest(dialogue, snapshot))
            {
                return new AIDialogueReplyResult(
                    CommitSeq: snapshot.RespSeq,
                    PageCount: 0,
                    OptionCount: 0,
                    Options: [],
                    NotRequested: true);
            }

            await CommitReplyLockedAsync(dialogue, snapshot, paginated, menuFirst, staged, cancellationToken).ConfigureAwait(false);
            return new AIDialogueReplyResult(snapshot.ReqSeq, paginated.Pages.Count, paginated.Options.Count, paginated.Options);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AIDialogueReplyResult> PreloadDialogueAsync(
        string text,
        IReadOnlyList<string>? explicitPages = null,
        IReadOnlyList<string>? dialogueOptions = null,
        IReadOnlyList<AIDialogueAnswer>? answers = null,
        CancellationToken cancellationToken = default)
    {
        var dialogue = RequireDialogueUi();
        var (paginated, menuFirst) = Paginate(dialogue, text, explicitPages, dialogueOptions);
        var staged = StageAnswers(dialogue, paginated, answers);

        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = await ReadDialogueSnapshotLockedAsync(dialogue, cancellationToken).ConfigureAwait(false);
            if (snapshot.StateCode != dialogue.States.Closed)
            {
                return new AIDialogueReplyResult(
                    CommitSeq: snapshot.ProactiveSeq,
                    PageCount: 0,
                    OptionCount: 0,
                    Options: [],
                    RejectedBusy: true);
            }

            dialogueProactiveSeq = unchecked((byte)(snapshot.ProactiveSeq + 1));
            cachedDialogue = paginated;
            stagedAnswers = staged;
            hasPendingDialoguePreload = true;

            await WriteFirstViewLockedAsync(dialogue, paginated, menuFirst, cancellationToken).ConfigureAwait(false);

            // Commit host-owned proactiveSeq LAST (strict SPSC; never touches ROM-owned ackProactiveSeq or proactiveResult).
            await WriteByteAsync(dialogue.Fields.ProactiveSeq, dialogueProactiveSeq, cancellationToken).ConfigureAwait(false);
            await TraceLockedAsync("preload", DialogueFields("proactiveSeq", dialogueProactiveSeq, paginated)).ConfigureAwait(false);

            return new AIDialogueReplyResult(dialogueProactiveSeq, paginated.Pages.Count, paginated.Options.Count, paginated.Options);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Answers, with no client, the dialogue request the host holds the answer to: a <c>ViewSwap</c> gets the staged
    /// dialogue's page or menu, and a <c>Said</c> request for a phrase with a prepared answer (<see cref="AIDialogueAnswer"/>)
    /// gets that answer, whose move is sent too: the game holds it while the box is open and runs it as the player closes
    /// the box. A typed text, or a phrase with no answer, stays a request for the client. The dialogue is read only while
    /// the host has staged one.
    /// </summary>
    public async Task<AIDialogueServiceResult> ServiceDialogueRequestAsync(CancellationToken cancellationToken = default)
    {
        var dialogue = RequireDialogueUi();

        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (cachedDialogue is null)
            {
                return AIDialogueServiceResult.NotServed;
            }

            var snapshot = await ReadDialogueSnapshotLockedAsync(dialogue, cancellationToken).ConfigureAwait(false);
            if (snapshot.ReqSeq == snapshot.RespSeq || snapshot.ReqSeq == lastDialogueRespSeq)
            {
                return AIDialogueServiceResult.NotServed;
            }

            if (snapshot.ReqKindCode == dialogue.RequestKinds.ViewSwap)
            {
                await WriteViewLockedAsync(dialogue, cachedDialogue, snapshot, cancellationToken).ConfigureAwait(false);
                return new AIDialogueServiceResult(Served: true);
            }

            if (snapshot.ReqKindCode == dialogue.RequestKinds.Said
                && snapshot.SaidOption is { } picked
                && picked < stagedAnswers.Count)
            {
                return new AIDialogueServiceResult(
                    Served: true,
                    Answered: await ShowPreparedAnswerLockedAsync(dialogue, snapshot, stagedAnswers[picked], cancellationToken).ConfigureAwait(false));
            }

            return AIDialogueServiceResult.NotServed;
        }
        finally
        {
            gate.Release();
        }
    }

    // The page or the menu a ViewSwap asks for, of the dialogue the host staged.
    private async Task WriteViewLockedAsync(
        AIDialogueUiManifest dialogue,
        PaginatedDialogue staged,
        AIDialogueSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var menu = snapshot.ReqArg == dialogue.RequestKinds.ViewSwapMenuArg;
        var page = menu ? 0 : Math.Clamp((int)snapshot.ReqArg, 0, staged.Pages.Count - 1);
        var rows = menu ? BuildMenuRows(staged.Options, dialogue) : staged.Pages[page];
        await WriteDialogueRowsLockedAsync(dialogue, rows, cancellationToken).ConfigureAwait(false);
        await WriteByteAsync(dialogue.Fields.ViewKind, menu ? dialogue.ViewKinds.Menu : dialogue.ViewKinds.Page, cancellationToken).ConfigureAwait(false);
        await WriteByteAsync(dialogue.Fields.PageIndex, (byte)page, cancellationToken).ConfigureAwait(false);

        await WriteByteAsync(dialogue.Fields.PageCount, (byte)staged.Pages.Count, cancellationToken).ConfigureAwait(false);
        await WriteByteAsync(dialogue.Fields.OptionCount, (byte)staged.Options.Count, cancellationToken).ConfigureAwait(false);

        // Commit respSeq LAST.
        await WriteByteAsync(dialogue.Fields.RespSeq, snapshot.ReqSeq, cancellationToken).ConfigureAwait(false);
        lastDialogueRespSeq = snapshot.ReqSeq;
        await TraceLockedAsync(
            "view",
            new JsonObject { ["reqSeq"] = snapshot.ReqSeq, ["view"] = menu ? "menu" : "page", ["page"] = menu ? null : page }).ConfigureAwait(false);
    }

    // Shows a picked phrase's prepared answer, sends its move, and says for the client what the player said and saw.
    private async Task<AISyntheticEvent> ShowPreparedAnswerLockedAsync(
        AIDialogueUiManifest dialogue,
        AIDialogueSnapshot snapshot,
        StagedAnswer answer,
        CancellationToken cancellationToken)
    {
        await CommitReplyLockedAsync(dialogue, snapshot, answer.Dialogue, answer.MenuFirst, [], cancellationToken).ConfigureAwait(false);
        var reason = $"The player said \"{snapshot.Said}\" and sees the answer you prepared for it: \"{answer.Shown}\".";
        if (answer.Move is { } move)
        {
            var sent = await SendCommandLockedAsync(move.Actor, move.Tool, move.Args, cancellationToken).ConfigureAwait(false);
            reason += $" Its move {move.Actor.Name}.{move.Tool.Name} was sent: {sent.Status}.";
        }

        return new AISyntheticEvent(AISyntheticEventKind.Answered, "player_said", reason);
    }

    /// <summary>
    /// Shows <paramref name="text"/> on the bark row: lines up to <see cref="AIBarkUiManifest.Cols"/> display statically
    /// for <see cref="AIGameSessionOptions.BarkFrames"/> frames, and longer lines up to <see cref="AIBarkUiManifest.MaxChars"/>
    /// scroll horizontally across the row before clearing. A bark longer than <see cref="AIBarkUiManifest.MaxChars"/> is
    /// refused with an <see cref="ArgumentException"/>. While the ROM has not taken the last bark or still shows it, the
    /// new one is refused as busy, so a bark is never cut short by the next. While the game is not in play
    /// (<see cref="AIMailboxSnapshot.Busy"/>), the ROM's row waits, so the bark is held until the game is free.
    /// </summary>
    public async Task<AIBarkResult> ShowBarkAsync(string text, CancellationToken cancellationToken = default)
    {
        var bark = RequireBarkUi();
        var line = AITextFormatter.NormalizeLine(text, bark.Characters);
        if (line.Length > bark.MaxChars)
        {
            throw new ArgumentException(
                $"The bark '{line}' is {line.Length} characters; a bark is at most {bark.MaxChars} characters.",
                nameof(text));
        }

        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var mailbox = await ReadAndVerifyMailboxLockedAsync(cancellationToken).ConfigureAwait(false);
            if (await IsBarkRowBusyLockedAsync(bark, cancellationToken).ConfigureAwait(false))
            {
                await TraceLockedAsync("bark", new JsonObject { ["text"] = line, ["status"] = AIToolExecutor.MapBarkStatus(AIBarkStatus.RejectedBusy) })
                    .ConfigureAwait(false);
                return new AIBarkResult(line, AIBarkStatus.RejectedBusy);
            }

            await WriteBarkLockedAsync(bark, line, options.BarkFrames, cancellationToken).ConfigureAwait(false);
            var status = mailbox.Busy ? AIBarkStatus.Held : AIBarkStatus.Shown;
            await TraceLockedAsync(
                "bark",
                new JsonObject { ["text"] = line, ["frames"] = options.BarkFrames, ["status"] = AIToolExecutor.MapBarkStatus(status) }).ConfigureAwait(false);
            return new AIBarkResult(line, status);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Whether the bark row is taken: the ROM has not taken the last bark yet or still shows it, so that a bark now would be
    /// refused as busy (<see cref="ShowBarkAsync"/>). False for a game with no bark row.
    /// </summary>
    public async Task<bool> BarkRowTakenAsync(CancellationToken cancellationToken = default)
    {
        if (manifest.Ui?.Bark is not { } bark)
        {
            return false;
        }

        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await IsBarkRowBusyLockedAsync(bark, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Blanks the bark row at once: a bark of 0 frames, for which the ROM's <c>AIBark.Update</c> clears it.</summary>
    public async Task ClearBarkAsync(CancellationToken cancellationToken = default)
    {
        var bark = RequireBarkUi();
        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LearnBarkSeqLockedAsync(bark, cancellationToken).ConfigureAwait(false);
            await WriteBarkLockedAsync(bark, string.Empty, 0, cancellationToken).ConfigureAwait(false);
            await TraceLockedAsync("bark", new JsonObject { ["status"] = "cleared" }).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        gate.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<AICommandResult> ExecuteToolAsync(
        AIActorDefinition actor,
        AIToolDefinition tool,
        IReadOnlyDictionary<string, object?>? arguments,
        CancellationToken cancellationToken)
    {
        // Validate and encode arguments BEFORE touching RAM or taking the session lock.
        var encodedArgs = EncodeArguments(tool, arguments);

        await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SendCommandLockedAsync(actor, tool, encodedArgs, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    // Sends a command, or again the held one (resent), whose sending the trace showed already.
    private async Task<AICommandResult> SendCommandLockedAsync(
        AIActorDefinition actor,
        AIToolDefinition tool,
        byte[] encodedArgs,
        CancellationToken cancellationToken,
        PendingAction? resent = null)
    {
        try
        {
            if (!initialized)
            {
                var baseline = await ReadAndVerifyMailboxLockedAsync(cancellationToken).ConfigureAwait(false);
                initialized = true;
                awaitingPostResetRecovery = false;
                lastTick = baseline.Tick;
                lastCmdSeq = baseline.AppliedCmdSeq;
                pendingTimedOutCmdSeq = null;
                AdoptEventHeadLocked(baseline);
                hostHeartbeat = baseline.HostHeartbeat;
            }

            // Never overwrite cmdArgs / cmdActionId while an earlier timed-out command is still unacknowledged by the ROM:
            // writing new args before the ROM consumes pendingTimedOutCmdSeq would run the old action with the new args.
            if (pendingTimedOutCmdSeq is { } inFlightSeq)
            {
                AIMailboxSnapshot check;
                try
                {
                    check = await ReadAndVerifyMailboxLockedAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (AIProtocolException)
                {
                    awaitingPostResetRecovery = true;
                    pendingTimedOutCmdSeq = null;
                    CancelPendingWorkLocked();
                    throw;
                }

                if (IsBackwardTickJump(check.Tick))
                {
                    PerformResyncLocked(check, "tick moved backwards while checking pending command");
                    return new AICommandResult(AICommandStatus.AbortedByResync, inFlightSeq, check.CmdResult, Resynced: true);
                }

                AdvanceTickLocked(check.Tick);
                if (check.AppliedCmdSeq != inFlightSeq)
                {
                    return new AICommandResult(AICommandStatus.PendingCommandInFlight, inFlightSeq, check.CmdResult, Resynced: false);
                }

                ResolveCommandLocked(inFlightSeq, check);
            }

            var nextSeq = unchecked((byte)(lastCmdSeq + 1));
            var fields = manifest.Protocol.Fields;

            // Strict atomic commit order: cmdArgs -> cmdActionId -> cmdSeq (last!).
            if (encodedArgs.Length > 0)
            {
                await WriteLockedAsync(fields.CmdArgsBase, encodedArgs, cancellationToken).ConfigureAwait(false);
            }

            await WriteByteAsync(fields.CmdActionId, tool.ActionId, cancellationToken).ConfigureAwait(false);
            await WriteByteAsync(fields.CmdSeq, nextSeq, cancellationToken).ConfigureAwait(false);
            if (resent is not null)
            {
                resent.InFlightSeq = nextSeq;
            }
            else
            {
                // A newer command for an actor replaces its held one.
                pendingActions.RemoveAll(action => action.Actor == actor);
                pendingActions.Add(new PendingAction(actor, tool, encodedArgs) { InFlightSeq = nextSeq });
                await TraceLockedAsync(
                    "command",
                    new JsonObject { ["seq"] = nextSeq, ["status"] = "sent", ["action"] = $"{actor.Name}.{tool.Name}" }).ConfigureAwait(false);
            }

            var deadline = clock.UtcNow + options.CommandTimeout;
            while (true)
            {
                AIMailboxSnapshot snapshot;
                try
                {
                    snapshot = await ReadAndVerifyMailboxLockedAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (AIProtocolException)
                {
                    awaitingPostResetRecovery = true;
                    pendingTimedOutCmdSeq = null;
                    CancelPendingWorkLocked();
                    throw;
                }

                if (IsBackwardTickJump(snapshot.Tick))
                {
                    PerformResyncLocked(snapshot, "tick moved backwards while awaiting command acknowledgment");
                    return new AICommandResult(AICommandStatus.AbortedByResync, nextSeq, snapshot.CmdResult, Resynced: true);
                }

                AdvanceTickLocked(snapshot.Tick);
                if (snapshot.AppliedCmdSeq == nextSeq)
                {
                    ResolveCommandLocked(nextSeq, snapshot);
                    return new AICommandResult(MapResultCode(snapshot.CmdResult), nextSeq, snapshot.CmdResult, Resynced: false);
                }

                if (clock.UtcNow >= deadline)
                {
                    pendingTimedOutCmdSeq = nextSeq;
                    TraceLocked(
                        snapshot.Tick,
                        "command",
                        new JsonObject { ["seq"] = nextSeq, ["status"] = AIToolExecutor.MapCommandStatus(AICommandStatus.Timeout) });
                    return new AICommandResult(AICommandStatus.Timeout, nextSeq, snapshot.CmdResult, Resynced: false);
                }

                await clock.DelayAsync(options.CommandPollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (AITransportException)
        {
            DropPendingActionsOnDisconnectLocked();
            throw;
        }
    }

    /// <summary>
    /// Records the ROM's answer to <paramref name="seq"/>, which <paramref name="snapshot"/> read: busy holds its actor's
    /// command for a resend, traced held once however many times the game holds it, and any other answer means the game
    /// took it.
    /// </summary>
    private void ResolveCommandLocked(byte seq, AIMailboxSnapshot snapshot)
    {
        var cmdResult = snapshot.CmdResult;
        lastCmdSeq = seq;
        pendingTimedOutCmdSeq = null;
        var sent = pendingActions.Find(action => action.InFlightSeq == seq);
        var busy = cmdResult == manifest.Protocol.CmdResultCodes.RejectedBusy;
        if (!(busy && sent is { Held: true }))
        {
            TraceLocked(
                snapshot.Tick,
                "command",
                new JsonObject { ["seq"] = seq, ["status"] = AIToolExecutor.MapCommandStatus(MapResultCode(cmdResult)) });
        }

        if (sent is null)
        {
            return;
        }

        if (busy)
        {
            sent.InFlightSeq = null;
            sent.Held = true;
        }
        else
        {
            pendingActions.Remove(sent);
        }
    }

    private async Task<AIPollResult> PollLockedAsync(CancellationToken cancellationToken)
    {
        AIMailboxSnapshot snapshot;
        try
        {
            snapshot = await ReadAndVerifyMailboxLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AIProtocolException)
        {
            if (initialized)
            {
                awaitingPostResetRecovery = true;
                pendingTimedOutCmdSeq = null;
                CancelPendingWorkLocked();
            }

            throw;
        }
        catch (AITransportException)
        {
            DropPendingActionsOnDisconnectLocked();
            throw;
        }

        if (!initialized)
        {
            initialized = true;
            awaitingPostResetRecovery = false;
            lastTick = snapshot.Tick;
            lastCmdSeq = snapshot.AppliedCmdSeq;
            pendingTimedOutCmdSeq = null;
            AdoptEventHeadLocked(snapshot);
            hostHeartbeat = snapshot.HostHeartbeat;
            return new AIPollResult(snapshot, TakeUnreportedNewGamesLocked(), DroppedEventCount: 0, Resynced: false, SyntheticEvents: []);
        }

        if (awaitingPostResetRecovery)
        {
            var reason = "mailbox header recovered after reset or buildId change";
            PerformResyncLocked(snapshot, reason);
            return new AIPollResult(snapshot, TakeUnreportedNewGamesLocked(), DroppedEventCount: 0, Resynced: true, TakeUnreportedResyncLocked());
        }

        if (IsBackwardTickJump(snapshot.Tick))
        {
            var reason = $"tick jumped backward ({lastTick} -> {snapshot.Tick})";
            PerformResyncLocked(snapshot, reason);
            return new AIPollResult(snapshot, TakeUnreportedNewGamesLocked(), DroppedEventCount: 0, Resynced: true, TakeUnreportedResyncLocked());
        }

        if (snapshot.AppliedCmdSeq != lastCmdSeq)
        {
            if (pendingTimedOutCmdSeq is { } pending && snapshot.AppliedCmdSeq == pending)
            {
                ResolveCommandLocked(pending, snapshot);
            }
            else
            {
                var reason = $"appliedCmdSeq diverged ({lastCmdSeq} -> {snapshot.AppliedCmdSeq})";
                PerformResyncLocked(snapshot, reason);
                return new AIPollResult(snapshot, TakeUnreportedNewGamesLocked(), DroppedEventCount: 0, Resynced: true, TakeUnreportedResyncLocked());
            }
        }

        AdvanceTickLocked(snapshot.Tick);
        var newGames = TakeUnreportedNewGamesLocked();
        var (events, dropped) = DrainEventsLocked(snapshot, eventCursor);
        var resync = TakeUnreportedResyncLocked();
        return new AIPollResult(snapshot, [.. newGames, .. events], dropped, Resynced: resync.Count > 0, resync);
    }

    private IReadOnlyList<AISyntheticEvent> TakeUnreportedResyncLocked()
    {
        IReadOnlyList<AISyntheticEvent> taken = unreportedResync is { } resync ? [resync] : [];
        unreportedResync = null;
        return taken;
    }

    private void PerformResyncLocked(AIMailboxSnapshot snapshot, string reason)
    {
        awaitingPostResetRecovery = false;
        lastTick = snapshot.Tick;
        lastCmdSeq = snapshot.AppliedCmdSeq;
        pendingTimedOutCmdSeq = null;
        CancelPendingWorkLocked();
        lock (refusedBus)
        {
            refusedBus.Clear();
            busResyncs++;
        }

        unreportedResync = new AISyntheticEvent(AISyntheticEventKind.StateReloaded, "state_reloaded", reason);
        TraceLocked(snapshot.Tick, "resync", new JsonObject { ["reason"] = reason });
        AdoptEventHeadLocked(snapshot);
    }

    /// <summary>
    /// Takes the ROM's event head without draining the ring, on a connect or a resync, where the host cannot know which
    /// events it already saw, and keeps for the next poll or connect to report the new games among the events the ring
    /// holds that the memory has not recorded. When the mailbox holds the mark of the game being played
    /// (<see cref="MarkGameAsync"/>), a state of the same playthrough reloaded or a host attached again, those are the
    /// events after the marked one. Otherwise they are all the events since power on, when the ROM's write counter
    /// started at 0: a reset or a power on clears the mark, and a game that starts anew then, with no save, emits its new
    /// game before any host attaches or resyncs, and the memory of the game before must still be archived. They replace
    /// those of an earlier adoption not yet reported: the ring read again still holds them, unless the ROM restarted, and
    /// then holds the new game of that restart.
    /// </summary>
    private void AdoptEventHeadLocked(AIMailboxSnapshot snapshot)
    {
        var from = snapshot.HostGame == game ? unchecked((byte)(snapshot.HostGameEvent + 1)) : (byte)0;
        unreportedNewGames.Clear();
        unreportedNewGames.AddRange(DrainEventsLocked(snapshot, from).Events.Where(ev => ev.StartsNewGame));
    }

    private IReadOnlyList<AIGameEvent> TakeUnreportedNewGamesLocked()
    {
        IReadOnlyList<AIGameEvent> taken = [.. unreportedNewGames];
        unreportedNewGames.Clear();
        return taken;
    }

    private void CancelPendingWorkLocked()
    {
        pendingActions.Clear();
        cachedDialogue = null;
        lastDialogueRespSeq = null;
        lastSeenReqSeq = null;
        hasPendingDialoguePreload = false;
        barkSeqInitialized = false;
    }

    private void AdvanceTickLocked(ushort tick)
    {
        var delta = unchecked((ushort)(tick - lastTick));
        lastTick = tick;
        if (delta != 0)
        {
            Volatile.Write(ref gameFrames, gameFrames + delta);
        }
    }

    private bool IsBackwardTickJump(ushort currentTick) =>
        unchecked((short)(currentTick - lastTick)) < 0;

    // Reads the ring's events from sequence `from` to the ROM's head, the last capacity of them, and moves the cursor there.
    private (IReadOnlyList<AIGameEvent> Events, int DroppedCount) DrainEventsLocked(AIMailboxSnapshot snapshot, byte from)
    {
        eventCursor = snapshot.EventHead;
        var delta = (int)unchecked((byte)(snapshot.EventHead - from));
        if (delta == 0)
        {
            return ([], 0);
        }

        var fields = manifest.Protocol.Fields;
        var capacity = fields.EventCapacity;
        var stride = fields.EventStride;
        var dropped = delta > capacity ? delta - capacity : 0;
        var readableCount = Math.Min(delta, capacity);
        var startSeq = dropped > 0 ? unchecked((byte)(snapshot.EventHead - capacity)) : from;
        var bufferOffset = fields.EventBuffer - manifest.Protocol.MailboxAddress;

        var drained = new List<AIGameEvent>(readableCount);
        for (var i = 0; i < readableCount; i++)
        {
            var seq = unchecked((byte)(startSeq + i));
            var slot = seq % capacity;
            var offset = bufferOffset + (slot * stride);
            var eventId = snapshot.RawBytes[offset];
            var arg0 = snapshot.RawBytes[offset + 1];
            var arg1 = snapshot.RawBytes[offset + 2];
            var name = manifest.Events.TryGetValue(eventId, out var declared)
                ? declared
                : string.Create(CultureInfo.InvariantCulture, $"Unknown({eventId})");
            drained.Add(new AIGameEvent(seq, eventId, name, arg0, arg1, manifest.NewGameEvents.Contains(eventId)));
        }

        return (drained, dropped);
    }

    private async Task<AIMailboxSnapshot> ReadAndVerifyMailboxLockedAsync(CancellationToken cancellationToken)
    {
        var protocol = manifest.Protocol;
        var raw = await transport.ReadRamAsync(protocol.MailboxAddress, protocol.MailboxSize, cancellationToken).ConfigureAwait(false);
        var header = AIMailboxHeader.Read(protocol, raw);
        if (header.Mismatch(protocol) is { } mismatch)
        {
            throw mismatch;
        }

        headerHeld = true;
        var (magic, version, buildId) = header;
        var fields = protocol.Fields;
        var baseAddr = protocol.MailboxAddress;
        byte ReadU8(ushort addr) => raw[addr - baseAddr];
        ushort ReadU16(ushort addr) => BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(addr - baseAddr, 2));

        var snapshot = new AIMailboxSnapshot(
            Magic: magic,
            ProtocolVersion: version,
            BuildId: buildId,
            Tick: ReadU16(fields.Tick),
            Busy: ReadU8(fields.Busy) != 0,
            AppliedCmdSeq: ReadU8(fields.AppliedCmdSeq),
            CmdResult: ReadU8(fields.CmdResult),
            HostHeartbeat: ReadU8(fields.HostHeartbeat),
            CmdSeq: ReadU8(fields.CmdSeq),
            CmdActionId: ReadU8(fields.CmdActionId),
            EventHead: ReadU8(fields.EventHead),
            HostGame: ReadU16(fields.HostGame),
            HostGameEvent: ReadU8(fields.HostGameEvent),
            RawBytes: raw);
        mailboxMark = (snapshot.HostGame, snapshot.HostGameEvent);
        gameBusy = snapshot.Busy;
        // Polling and command callers take the read's tick into lastTick after it returns, so lastTick is still the
        // last read's here (ShowBarkAsync reads Busy without advancing lastTick).
        var now = clock.UtcNow;
        if (!initialized || snapshot.Tick != lastTick)
        {
            lastTickSince = now;
        }

        Volatile.Write(ref tickFrozen, now - lastTickSince >= options.FrozenTickTimeout);
        return snapshot;
    }

    private async Task SendHeartbeatLockedAsync(CancellationToken cancellationToken)
    {
        hostHeartbeat = unchecked((byte)(hostHeartbeat + 1));
        try
        {
            await WriteByteAsync(manifest.Protocol.Fields.HostHeartbeat, hostHeartbeat, cancellationToken).ConfigureAwait(false);
        }
        catch (AITransportException)
        {
            DropPendingActionsOnDisconnectLocked();
            throw;
        }
    }

    /// <summary>The game is gone: a command kept for it is not sent to whatever answers next.</summary>
    private void DropPendingActionsOnDisconnectLocked() => pendingActions.Clear();

    private async Task<AIDialogueSnapshot> ReadDialogueSnapshotLockedAsync(
        AIDialogueUiManifest dialogue,
        CancellationToken cancellationToken)
    {
        var f = dialogue.Fields;
        ushort[] headerAddrs =
        [
            f.State, f.ReqSeq, f.ReqKind, f.ReqArg, f.AckRespSeq, f.AckProactiveSeq, f.ProactiveResult,
            f.RespSeq, f.ProactiveSeq, f.ViewKind, f.PageIndex, f.PageCount, f.OptionCount, f.SaidOption,
        ];
        var minAddr = headerAddrs.Min();
        var maxAddr = headerAddrs.Max();

        // Single coalesced read of all dialogue header fields for <10 ms ViewSwap turnaround over UDP.
        var span = await transport.ReadRamAsync(minAddr, (maxAddr - minAddr) + 1, cancellationToken).ConfigureAwait(false);
        byte At(ushort addr) => span[addr - minAddr];

        var stateCode = At(f.State);
        var reqKindCode = At(f.ReqKind);
        var proactiveResultCode = At(f.ProactiveResult);
        var viewKindCode = At(f.ViewKind);
        // The words of a Said request the host has not answered yet: once answered, or while the player types the next
        // text, the said rows are not a request.
        var said = reqKindCode == dialogue.RequestKinds.Said && At(f.ReqSeq) != At(f.RespSeq)
            ? await ReadSaidLockedAsync(dialogue, At(f.ReqArg), cancellationToken).ConfigureAwait(false)
            : null;

        var snapshot = new AIDialogueSnapshot(
            StateCode: stateCode,
            State: MapDialogueState(dialogue.States, stateCode),
            ReqSeq: At(f.ReqSeq),
            ReqKindCode: reqKindCode,
            ReqKind: MapDialogueRequestKind(dialogue.RequestKinds, reqKindCode),
            ReqArg: At(f.ReqArg),
            AckRespSeq: At(f.AckRespSeq),
            AckProactiveSeq: At(f.AckProactiveSeq),
            ProactiveResultCode: proactiveResultCode,
            ProactiveResult: MapProactiveResult(dialogue.ProactiveResultCodes, proactiveResultCode),
            RespSeq: At(f.RespSeq),
            ProactiveSeq: At(f.ProactiveSeq),
            ViewKindCode: viewKindCode,
            ViewKind: MapDialogueViewKind(dialogue.ViewKinds, viewKindCode),
            PageIndex: At(f.PageIndex),
            PageCount: At(f.PageCount),
            OptionCount: At(f.OptionCount),
            Said: said,
            SaidOption: said is null ? null : At(f.SaidOption));
        if (snapshot.ReqSeq != snapshot.RespSeq && snapshot.ReqSeq != lastSeenReqSeq)
        {
            lastSeenReqSeq = snapshot.ReqSeq;
            await TraceLockedAsync(
                "request",
                new JsonObject
                {
                    ["reqSeq"] = snapshot.ReqSeq,
                    ["kind"] = snapshot.ReqKind,
                    ["arg"] = snapshot.ReqArg,
                    ["said"] = snapshot.Said,
                    ["option"] = snapshot.SaidOption,
                }).ConfigureAwait(false);
        }

        return snapshot;
    }

    /// <summary>The player's words of a Said request: the first <paramref name="length"/> characters of the said rows.</summary>
    private async Task<string> ReadSaidLockedAsync(AIDialogueUiManifest dialogue, byte length, CancellationToken cancellationToken)
    {
        var chars = new List<byte>(dialogue.Cols * dialogue.Fields.Said.Count);
        foreach (var row in dialogue.Fields.Said)
        {
            chars.AddRange(await transport.ReadRamAsync(row, dialogue.Cols, cancellationToken).ConfigureAwait(false));
        }

        return AITextFormatter.DecodeAscii(chars.Take(length));
    }

    private static string MapDialogueState(AIDialogueStateCodes codes, byte code)
    {
        if (code == codes.Closed) return "Closed";
        if (code == codes.WaitingAI) return "WaitingAI";
        if (code == codes.ShowingPage) return "ShowingPage";
        if (code == codes.ChoosingOption) return "ChoosingOption";
        if (code == codes.Typing) return "Typing";
        return string.Create(CultureInfo.InvariantCulture, $"Unknown({code})");
    }

    private static string MapDialogueRequestKind(AIDialogueRequestKindCodes codes, byte code)
    {
        if (code == codes.None) return "None";
        if (code == codes.Talk) return "Talk";
        if (code == codes.Said) return "Said";
        if (code == codes.ViewSwap) return "ViewSwap";
        return string.Create(CultureInfo.InvariantCulture, $"Unknown({code})");
    }

    private static string MapDialogueViewKind(AIDialogueViewKindCodes codes, byte code)
    {
        if (code == codes.Page) return "Page";
        if (code == codes.Menu) return "Menu";
        return string.Create(CultureInfo.InvariantCulture, $"Unknown({code})");
    }

    private static string MapProactiveResult(AIProactiveResultCodes codes, byte code)
    {
        if (code == codes.None) return "None";
        if (code == codes.Opened) return "Opened";
        if (code == codes.RejectedBusy) return "RejectedBusy";
        if (code == codes.Superseded) return "Superseded";
        return string.Create(CultureInfo.InvariantCulture, $"Unknown({code})");
    }

    /// <summary>
    /// A dialogue with no text opens straight on its menu: the suggested phrases, which the game follows with its own
    /// option to type freely.
    /// </summary>
    private static bool OpensOnMenu(string text, IReadOnlyList<string>? explicitPages) =>
        string.IsNullOrWhiteSpace(text) && explicitPages is not { Count: > 0 };

    private (PaginatedDialogue Paginated, bool MenuFirst) Paginate(
        AIDialogueUiManifest dialogue,
        string text,
        IReadOnlyList<string>? explicitPages,
        IReadOnlyList<string>? dialogueOptions)
    {
        var paginated = AITextFormatter.Paginate(
            text,
            dialogue.Rows,
            dialogue.Cols,
            dialogue.Characters,
            explicitPages,
            dialogueOptions,
            dialogue.MaxOptions,
            dialogue.OptionChars,
            Math.Clamp(options.MaxDialoguePages, 1, 255));
        return (paginated, OpensOnMenu(text, explicitPages));
    }

    // Paginates each answer and encodes its move before anything is written, so a bad answer fails the call that offers
    // it, never the pick.
    private IReadOnlyList<StagedAnswer> StageAnswers(
        AIDialogueUiManifest dialogue,
        PaginatedDialogue offered,
        IReadOnlyList<AIDialogueAnswer>? answers)
    {
        if (answers is null || answers.Count == 0)
        {
            return [];
        }

        if (answers.Count > offered.Options.Count)
        {
            throw new ArgumentException(
                $"{answers.Count} answers were given for {offered.Options.Count} phrases: each answer answers the phrase at its position in options.");
        }

        var staged = new StagedAnswer[answers.Count];
        for (var i = 0; i < answers.Count; i++)
        {
            var answer = answers[i];
            var (paginated, menuFirst) = Paginate(dialogue, answer.Text, answer.Pages, answer.Options);
            StagedMove? move = null;
            if (answer.Move is { } requested)
            {
                var (actor, tool) = manifest.FindToolByActionId(requested.ActionId)
                    ?? throw new AIActionValidationException($"Action ID {requested.ActionId} is not declared in the manifest.");
                move = new StagedMove(actor, tool, EncodeArguments(tool, requested.Arguments));
            }

            var shown = menuFirst ? string.Join(" / ", paginated.Options) : Words(paginated);
            staged[i] = new StagedAnswer(paginated, menuFirst, shown, move);
        }

        return staged;
    }

    // Writes a reply's first view and commits respSeq, last, for the request of snapshot; its answers wait for a pick.
    private async Task CommitReplyLockedAsync(
        AIDialogueUiManifest dialogue,
        AIDialogueSnapshot snapshot,
        PaginatedDialogue paginated,
        bool menuFirst,
        IReadOnlyList<StagedAnswer> answers,
        CancellationToken cancellationToken)
    {
        cachedDialogue = paginated;
        stagedAnswers = answers;
        hasPendingDialoguePreload = false;
        await WriteFirstViewLockedAsync(dialogue, paginated, menuFirst, cancellationToken).ConfigureAwait(false);

        // Commit respSeq LAST so the ROM observes all row buffers and metadata atomically.
        await WriteByteAsync(dialogue.Fields.RespSeq, snapshot.ReqSeq, cancellationToken).ConfigureAwait(false);
        lastDialogueRespSeq = snapshot.ReqSeq;
        await TraceLockedAsync("reply", DialogueFields("reqSeq", snapshot.ReqSeq, paginated)).ConfigureAwait(false);
    }

    // The words a dialogue's pages show, row after row.
    private static string Words(PaginatedDialogue paginated) =>
        string.Join(" ", paginated.Pages.SelectMany(page => page).Select(row => row.Trim()).Where(row => row.Length > 0));

    // A committed dialogue's trace fields: its sequence number, its words and its phrases.
    private static JsonObject DialogueFields(string seqName, byte seq, PaginatedDialogue paginated) => new()
    {
        [seqName] = seq,
        ["text"] = Words(paginated),
        ["pages"] = paginated.Pages.Count,
        ["options"] = new JsonArray([.. paginated.Options.Select(option => (JsonNode?)option)]),
    };

    // A line of the trace at the frame the ROM is in now: the mailbox's tick read afresh, as a debugger reads it. Only a
    // traced host reads it, and an unreadable tick is null. The read is not cancelled, so a line never leaves a commit
    // without the host's bookkeeping after it: the trace never fails a transaction.
    private async Task TraceLockedAsync(string name, JsonObject? fields)
    {
        if (trace is null)
        {
            return;
        }

        ushort? tick = null;
        if (initialized)
        {
            try
            {
                var raw = await transport.ReadRamAsync(manifest.Protocol.Fields.Tick, 2, CancellationToken.None).ConfigureAwait(false);
                tick = raw.Length < 2 ? null : BinaryPrimitives.ReadUInt16LittleEndian(raw);
            }
            catch (AITransportException)
            {
            }
        }

        trace.Write(tick, clock.UtcNow, name, fields);
    }

    // A line of the trace at the tick of the mailbox read that observed it.
    private void TraceLocked(ushort tick, string name, JsonObject fields) => trace?.Write(tick, clock.UtcNow, name, fields);

    /// <summary>
    /// Writes a look at the screen to the trace: <c>look</c>, with its form and, when it got no picture, why. A look reads
    /// no mailbox, so its tick is the host's last mailbox read's.
    /// </summary>
    internal void TraceLook(AILookForm form, string? missing, bool talk)
    {
        var fields = new JsonObject { ["view"] = form.ToString().ToLowerInvariant(), ["missing"] = missing };
        if (talk)
        {
            fields["talk"] = true;
        }

        trace?.Write(Volatile.Read(ref initialized) ? Volatile.Read(ref lastTick) : null, clock.UtcNow, "look", fields);
    }

    private sealed record StagedMove(AIActorDefinition Actor, AIToolDefinition Tool, byte[] Args);

    // An answer as the host shows it: its pages, whether it opens on its phrases, its words for the client, and its move.
    private sealed record StagedAnswer(PaginatedDialogue Dialogue, bool MenuFirst, string Shown, StagedMove? Move);

    /// <summary>Stages a dialogue's first view, its first page or its menu, and its metadata, before the commit.</summary>
    private async Task WriteFirstViewLockedAsync(
        AIDialogueUiManifest dialogue,
        PaginatedDialogue paginated,
        bool menuFirst,
        CancellationToken cancellationToken)
    {
        var firstView = menuFirst ? BuildMenuRows(paginated.Options, dialogue) : paginated.Pages[0];
        await WriteDialogueRowsLockedAsync(dialogue, firstView, cancellationToken).ConfigureAwait(false);
        await WriteByteAsync(dialogue.Fields.ViewKind, menuFirst ? dialogue.ViewKinds.Menu : dialogue.ViewKinds.Page, cancellationToken).ConfigureAwait(false);
        await WriteByteAsync(dialogue.Fields.PageIndex, 0, cancellationToken).ConfigureAwait(false);
        await WriteByteAsync(dialogue.Fields.PageCount, (byte)paginated.Pages.Count, cancellationToken).ConfigureAwait(false);
        await WriteByteAsync(dialogue.Fields.OptionCount, (byte)paginated.Options.Count, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteDialogueRowsLockedAsync(
        AIDialogueUiManifest dialogue,
        IReadOnlyList<string> rows,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < dialogue.Fields.Rows.Count; i++)
        {
            var text = i < rows.Count ? rows[i] : string.Empty;
            var encoded = AITextFormatter.EncodeFixedAscii(text, dialogue.Cols);
            await WriteLockedAsync(dialogue.Fields.Rows[i], encoded, cancellationToken).ConfigureAwait(false);
        }
    }

    // Whether the ROM has not taken the last bark yet (appliedBarkSeq behind it) or still shows it (barkFrames left).
    private async Task<bool> IsBarkRowBusyLockedAsync(AIBarkUiManifest bark, CancellationToken cancellationToken)
    {
        await LearnBarkSeqLockedAsync(bark, cancellationToken).ConfigureAwait(false);
        var fields = bark.Fields;
        var minAddr = Math.Min(fields.AppliedBarkSeq, fields.BarkFrames);
        var maxAddr = Math.Max(fields.AppliedBarkSeq, fields.BarkFrames);
        var span = await transport.ReadRamAsync(minAddr, (maxAddr - minAddr) + 1, cancellationToken).ConfigureAwait(false);
        return span[fields.AppliedBarkSeq - minAddr] != lastBarkSeq || span[fields.BarkFrames - minAddr] != 0;
    }

    // The last barkSeq committed, read from the ROM after a connection or a resync.
    private async Task LearnBarkSeqLockedAsync(AIBarkUiManifest bark, CancellationToken cancellationToken)
    {
        if (!barkSeqInitialized)
        {
            var currentSeqBytes = await transport.ReadRamAsync(bark.Fields.BarkSeq, 1, cancellationToken).ConfigureAwait(false);
            lastBarkSeq = currentSeqBytes[0];
            barkSeqInitialized = true;
        }
    }

    private async Task WriteBarkLockedAsync(
        AIBarkUiManifest bark,
        string text,
        byte frames,
        CancellationToken cancellationToken)
    {
        var encoded = AITextFormatter.EncodeFixedAscii(text, bark.MaxChars);
        await WriteLockedAsync(bark.Fields.BarkText, encoded, cancellationToken).ConfigureAwait(false);
        await WriteByteAsync(bark.Fields.BarkDuration, frames, cancellationToken).ConfigureAwait(false);

        // Commit barkSeq LAST (strict SPSC; host never writes the ROM's appliedBarkSeq or barkFrames).
        lastBarkSeq = unchecked((byte)(lastBarkSeq + 1));
        await WriteByteAsync(bark.Fields.BarkSeq, lastBarkSeq, cancellationToken).ConfigureAwait(false);
    }

    // The menu view's rows: option i's characters, a row's width at a time, in rows i, i + maxOptions, ..., and blank rows
    // past them, as the ROM's AIDialogue reads them back.
    private static IReadOnlyList<string> BuildMenuRows(IReadOnlyList<string> options, AIDialogueUiManifest dialogue)
    {
        var result = Enumerable.Repeat(new string(' ', dialogue.Cols), dialogue.Rows).ToArray();
        for (var i = 0; i < options.Count; i++)
        {
            for (var part = 0; part * dialogue.Cols < options[i].Length; part++)
            {
                var start = part * dialogue.Cols;
                result[i + (part * dialogue.MaxOptions)] = options[i][start..Math.Min(start + dialogue.Cols, options[i].Length)].PadRight(dialogue.Cols);
            }
        }

        return result;
    }

    private AICommandStatus MapResultCode(byte raw)
    {
        var codes = manifest.Protocol.CmdResultCodes;
        if (raw == codes.None)
        {
            return AICommandStatus.None;
        }

        if (raw == codes.Applied)
        {
            return AICommandStatus.Applied;
        }

        if (raw == codes.RejectedBusy)
        {
            return AICommandStatus.Held;
        }

        if (raw == codes.RejectedInvalid)
        {
            return AICommandStatus.RejectedInvalid;
        }

        return AICommandStatus.Unknown;
    }

    private sealed class PendingAction(AIActorDefinition actor, AIToolDefinition tool, byte[] args)
    {
        public AIActorDefinition Actor { get; } = actor;

        public AIToolDefinition Tool { get; } = tool;

        public byte[] Args { get; } = args;

        /// <summary>The <c>cmdSeq</c> it was last sent with, until the ROM answers it.</summary>
        public byte? InFlightSeq { get; set; }

        /// <summary>Whether the game held it as busy once: the trace showed it held, and its resends add no line until its answer.</summary>
        public bool Held { get; set; }
    }

    private static byte[] EncodeArguments(AIToolDefinition tool, IReadOnlyDictionary<string, object?>? arguments)
    {
        var provided = arguments ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        var declaredNames = new HashSet<string>(tool.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        foreach (var key in provided.Keys)
        {
            if (!declaredNames.Contains(key))
            {
                throw new AIActionValidationException($"Unknown parameter '{key}' for tool '{tool.Name}'.");
            }
        }

        var buffer = new byte[tool.ArgsSize];
        foreach (var param in tool.Parameters)
        {
            if (!provided.TryGetValue(param.Name, out var rawValue) || rawValue is null)
            {
                throw new AIActionValidationException($"Missing required parameter '{param.Name}' for tool '{tool.Name}'.");
            }

            EncodeParameterValue(tool.Name, param, UnwrapJsonElement(rawValue), buffer.AsSpan(param.Offset, param.Size));
        }

        return buffer;
    }

    private static object UnwrapJsonElement(object value)
    {
        if (value is not JsonElement json)
        {
            return value;
        }

        return json.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => json.GetString()!,
            JsonValueKind.Number when json.TryGetInt64(out var integral) => integral,
            _ => value,
        };
    }

    private static void EncodeParameterValue(string toolName, AIToolParameter param, object value, Span<byte> destination)
    {
        if (string.Equals(param.WireType, "bool", StringComparison.Ordinal))
        {
            if (value is bool flag)
            {
                destination[0] = flag ? (byte)1 : (byte)0;
                return;
            }

            throw new AIActionValidationException($"Parameter '{toolName}.{param.Name}' expects a bool value.");
        }

        long numeric;
        if (param.EnumValues.Count > 0 && value is string enumLabel)
        {
            numeric = ResolveEnumMember(toolName, param, enumLabel);
        }
        else if (!TryConvertIntegral(value, out numeric))
        {
            throw new AIActionValidationException(
                $"Parameter '{toolName}.{param.Name}' expects {(param.EnumValues.Count > 0 ? $"an enum label or {param.WireType} integer" : $"a {param.WireType} integer")}.");
        }
        else if (param.EnumValues.Count > 0 && !param.EnumValues.ContainsKey(numeric))
        {
            throw new AIActionValidationException(
                $"Numeric value {numeric} is not a declared member of enum '{param.Type}' for '{toolName}.{param.Name}'.");
        }

        switch (param.WireType)
        {
            case "u8":
                if (numeric is < byte.MinValue or > byte.MaxValue)
                {
                    throw new AIActionValidationException($"Parameter '{toolName}.{param.Name}' value {numeric} is out of u8 range (0..255).");
                }

                destination[0] = (byte)numeric;
                break;

            case "i8":
                if (numeric is < sbyte.MinValue or > sbyte.MaxValue)
                {
                    throw new AIActionValidationException($"Parameter '{toolName}.{param.Name}' value {numeric} is out of i8 range (-128..127).");
                }

                destination[0] = unchecked((byte)(sbyte)numeric);
                break;

            case "u16":
                if (numeric is < ushort.MinValue or > ushort.MaxValue)
                {
                    throw new AIActionValidationException($"Parameter '{toolName}.{param.Name}' value {numeric} is out of u16 range (0..65535).");
                }

                BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)numeric);
                break;

            case "i16":
                if (numeric is < short.MinValue or > short.MaxValue)
                {
                    throw new AIActionValidationException($"Parameter '{toolName}.{param.Name}' value {numeric} is out of i16 range (-32768..32767).");
                }

                BinaryPrimitives.WriteInt16LittleEndian(destination, (short)numeric);
                break;

            default:
                throw new AIActionValidationException($"Unsupported wireType '{param.WireType}' for '{toolName}.{param.Name}'.");
        }
    }

    private static long ResolveEnumMember(string toolName, AIToolParameter param, string label)
    {
        foreach (var entry in param.EnumValues)
        {
            if (string.Equals(entry.Value, label, StringComparison.Ordinal))
            {
                return entry.Key;
            }
        }

        throw new AIActionValidationException(
            $"Unknown enum label '{label}' for parameter '{toolName}.{param.Name}' ({param.Type}).");
    }

    private static bool TryConvertIntegral(object value, out long numeric)
    {
        switch (value)
        {
            case byte b:
                numeric = b;
                return true;
            case sbyte sb:
                numeric = sb;
                return true;
            case short s:
                numeric = s;
                return true;
            case ushort us:
                numeric = us;
                return true;
            case int i:
                numeric = i;
                return true;
            case uint ui:
                numeric = ui;
                return true;
            case long l:
                numeric = l;
                return true;
            default:
                numeric = 0;
                return false;
        }
    }

    private AIDialogueUiManifest RequireDialogueUi() =>
        manifest.Ui?.Dialogue
        ?? throw new AIProtocolException(AIProtocolMismatchKind.UiFeatureNotDeclared, "Manifest does not declare a ui.dialogue section.");

    private AIBarkUiManifest RequireBarkUi() =>
        manifest.Ui?.Bark
        ?? throw new AIProtocolException(AIProtocolMismatchKind.UiFeatureNotDeclared, "Manifest does not declare a ui.bark section.");

    private Task WriteByteAsync(ushort address, byte value, CancellationToken cancellationToken) =>
        WriteLockedAsync(address, new[] { value }, cancellationToken);

    // Enters the gate, for a transaction that has not read the game's mailbox header yet.
    private async Task EnterAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        headerHeld = false;
    }

    // Writes the game's RAM in a transaction (under the gate), once it has read there the game's mailbox header: a session
    // writes nothing into the RAM of a ROM that is not its game, such as another the console opened.
    private async Task WriteLockedAsync(ushort address, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (!headerHeld)
        {
            var protocol = manifest.Protocol;
            if ((await AIMailboxHeader.ReadAsync(protocol, transport, cancellationToken).ConfigureAwait(false)).Mismatch(protocol) is { } mismatch)
            {
                throw mismatch;
            }

            headerHeld = true;
        }

        await transport.WriteRamAsync(address, data, cancellationToken).ConfigureAwait(false);
    }
}
