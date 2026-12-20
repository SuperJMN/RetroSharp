namespace RetroSharp.AI.Host;

/// <summary>
/// The game of a catalog a console runs, which the host serves: its <paramref name="Bundle"/>, the
/// <paramref name="Runtime"/> that serves it, and <paramref name="Ended"/>, cancelled when the console stops serving it
/// because it runs another game of the catalog or the catalog no longer holds its bundle.
/// </summary>
public sealed record AIConsoleGame(AIGameBundle Bundle, AIHostRuntime Runtime, CancellationToken Ended);

/// <summary>
/// One console, reached through <paramref name="connection"/>, and the game of <paramref name="catalog"/> it runs: the
/// console serves the bundle whose mailbox header it holds (<see cref="AIGameCatalog.RecognizeAsync"/>), through a runtime
/// <paramref name="openGame"/> opens on the memory the header was read through. While the served game's header is not
/// there, the console serves no game (<see cref="Game"/> is null) and keeps what it read in <see cref="Recognition"/>; it
/// recognizes again, and serves another bundle whose header it reads, or the same game when its header comes back (a ROM
/// rebooting writes it again), whose runtime it kept and which recovers. When the catalog stops holding the served
/// bundle, removed or replaced by another build of its game, the console stops serving it on its next call and recognizes
/// again, so it serves the new build. <paramref name="options"/> give the background
/// loop's interval and its log prefix.
/// </summary>
public sealed class AIConsole(
    AIGameCatalog catalog,
    IEmulatorConnection connection,
    Func<AIGameBundle, IEmulatorMemoryTransport, AIHostRuntime> openGame,
    AIHostRuntimeOptions? options = null,
    IAIHostClock? clock = null,
    TextWriter? logWriter = null) : IAsyncDisposable
{
    private readonly AIHostRuntimeOptions options = options ?? new AIHostRuntimeOptions();
    private readonly IAIHostClock clock = clock ?? SystemAIHostClock.Instance;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object stateSync = new();
    private CancellationTokenSource? served;
    private AIConsoleGame? game;
    private AIRecognition? recognition;
    private AIConsoleGame? published;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? loggedState;

    public AIGameCatalog Catalog { get; } = catalog ?? throw new ArgumentNullException(nameof(catalog));

    /// <summary>
    /// The game the console serves: null before it has recognized one, and while the header it reads is not that game's.
    /// </summary>
    public AIConsoleGame? Game
    {
        get
        {
            lock (stateSync)
            {
                return published;
            }
        }
    }

    /// <summary>
    /// What the console's last recognition read when it found no game of the catalog: before it serves one, or while the
    /// served game's header is not there. Null while the console serves a game.
    /// </summary>
    public AIRecognition? Recognition
    {
        get
        {
            lock (stateSync)
            {
                return recognition;
            }
        }
    }

    /// <summary>A task that completes when <see cref="Game"/> next changes: the console serves another game, or none.</summary>
    public Task Changed
    {
        get
        {
            lock (stateSync)
            {
                return changed.Task;
            }
        }
    }

    /// <summary>The game the console serves, recognizing the console's game first when it serves none; null when none is.</summary>
    public async Task<AIConsoleGame?> GameAsync(CancellationToken cancellationToken = default)
    {
        if (Game is { } current && Catalog.Holds(current.Bundle))
        {
            return current;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Game is not { } serving || !Catalog.Holds(serving.Bundle))
            {
                await RecognizeLockedAsync(cancellationToken).ConfigureAwait(false);
            }

            return Game;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Runs the service step (<see cref="AIHostRuntime.ServiceStepAsync"/>) of the game the console last recognized,
    /// recognizing the console's game first when it has none. When that step does not find the game's mailbox header,
    /// or the console refuses a read of the game's memory (<see cref="AITransportException.Refusal"/>: its core holds
    /// no such memory, as a core of another target does), the console recognizes again: it serves the other game it
    /// reads, and when it reads none, it serves no game and the step throws the runtime's error, as it does when it reads
    /// the same game again after a refusal. A console that does not answer keeps the game it serves.
    /// </summary>
    public async Task ServiceStepAsync(CancellationToken cancellationToken = default)
    {
        AIConsoleGame? current;
        lock (stateSync)
        {
            current = game;
        }

        // A game the catalog no longer holds is not stepped: the console recognizes again.
        if (current is not null && !Catalog.Holds(current.Bundle))
        {
            current = null;
        }

        if ((current ?? await GameAsync(cancellationToken).ConfigureAwait(false)) is not { } stepped)
        {
            return;
        }

        try
        {
            await stepped.Runtime.ServiceStepAsync(cancellationToken).ConfigureAwait(false);
            lock (stateSync)
            {
                if (ReferenceEquals(game, stepped))
                {
                    recognition = null;
                    PublishLocked();
                }
            }
        }
        catch (AIHostException ex) when (ex is AIProtocolException
            {
                MismatchKind: AIProtocolMismatchKind.MagicMismatch
                    or AIProtocolMismatchKind.ProtocolVersionMismatch
                    or AIProtocolMismatchKind.BuildIdMismatch,
            } or AITransportException { Refusal: not null })
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await RecognizeLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }

            // The same game read again is its header back after a mismatch; after a refusal, it is a read its own core
            // refuses, which the step still reports.
            if (Game is null || (ex is AITransportException && ReferenceEquals(Game, stepped)))
            {
                throw;
            }
        }
    }

    /// <summary>
    /// Runs <see cref="ServiceStepAsync"/> every <see cref="AIHostRuntimeOptions.BackgroundPollInterval"/> until
    /// <paramref name="cancellationToken"/> is cancelled, logging each change of what the console serves.
    /// </summary>
    public async Task RunBackgroundLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await ServiceStepAsync(cancellationToken).ConfigureAwait(false);
                    if (Game is { } current)
                    {
                        LogState(
                            current.Bundle.Name,
                            $"Serving '{current.Runtime.Manifest.RomFileName}' ({current.Runtime.Manifest.Target}) from the game bundle '{current.Bundle.Name}'.");
                    }
                    else if (Recognition is { } read)
                    {
                        LogState("no game", read.ToString());
                    }
                }
                catch (AIHostException ex) when (ex is AITransportException or AIProtocolException)
                {
                    LogState("waiting", $"Waiting for live ROM mailbox: {(Recognition is { } read ? read.ToString() : ex.Message)}");
                }
                catch (AIHostException ex)
                {
                    logWriter?.WriteLine($"[{options.LogPrefix}] Background service warning: {ex.Message}");
                }
                catch (ArgumentException ex)
                {
                    logWriter?.WriteLine($"[{options.LogPrefix}] Background service error: {ex.Message}");
                }

                await clock.DelayAsync(options.BackgroundPollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        AIConsoleGame? current;
        lock (stateSync)
        {
            served?.Cancel();
            current = game;
        }

        if (current is not null)
        {
            await current.Runtime.DisposeAsync().ConfigureAwait(false);
        }

        gate.Dispose();
    }

    // Recognizes the console's game and serves it, unless it is the game recognized last, which it serves again while the
    // catalog holds its bundle. A game the console stops serving for another, or whose bundle the catalog no longer holds
    // (removed, or replaced by another build), ends (its Ended token is cancelled); its runtime is not disposed, since a
    // client may still be inside a call on it, and holds nothing but memory.
    private async Task RecognizeLockedAsync(CancellationToken cancellationToken)
    {
        var read = await Catalog.RecognizeAsync(connection, cancellationToken).ConfigureAwait(false);

        // The gate is held: nothing else writes the game.
        var opened = read.Match is { } match && game?.Bundle != match.Bundle
            ? (Bundle: match.Bundle, Runtime: openGame(match.Bundle, match.Memory.Transport), Ends: new CancellationTokenSource())
            : default;
        CancellationTokenSource? ended = null;
        lock (stateSync)
        {
            recognition = read.Match is null ? read : null;
            if (opened.Bundle is not null)
            {
                ended = served;
                served = opened.Ends;
                game = new AIConsoleGame(opened.Bundle, opened.Runtime, opened.Ends.Token);
            }
            else if (game is not null && !Catalog.Holds(game.Bundle))
            {
                ended = served;
                served = null;
                game = null;
            }

            PublishLocked();
        }

        ended?.Cancel();
    }

    // Makes the game the console serves what Game gives, completing Changed when it changes.
    private void PublishLocked()
    {
        var serving = recognition is null ? game : null;
        if (ReferenceEquals(serving, published))
        {
            return;
        }

        published = serving;
        var previous = changed;
        changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.SetResult();
    }

    // Logs a message when what the console does changes, once.
    private void LogState(string state, string message)
    {
        if (string.Equals(state, loggedState, StringComparison.Ordinal))
        {
            return;
        }

        loggedState = state;
        logWriter?.WriteLine($"[{options.LogPrefix}] {message}");
    }
}
