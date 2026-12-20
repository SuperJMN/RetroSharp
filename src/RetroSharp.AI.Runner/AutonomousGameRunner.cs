namespace RetroSharp.AI.Runner;

using System.Globalization;
using System.Text.Json.Nodes;

public sealed record RunnerOptions
{
    public TimeSpan IdleInterval { get; init; } = TimeSpan.FromSeconds(25);

    public TimeSpan LlmTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    public int MaxRecentMemoryEntries { get; init; } = 20;

    public int MaxConversationTurns { get; init; } = 6;

    public int MaxOutputTokens { get; init; } = 2048;

    public double? Temperature { get; init; }

    /// <summary>The line the runner commits when its model fails, times out or answers nothing while the player waits.</summary>
    public string FallbackDialogueText { get; init; } = "LET'S TALK LATER.";
}

/// <summary>A call the runner ran for its model: the tool, its arguments, its result and the pictures it returned.</summary>
public sealed record RunnerToolExecution(
    string ToolName,
    JsonObject Arguments,
    JsonObject Result,
    bool IsError)
{
    public IReadOnlyList<LlmPicture> Pictures { get; init; } = [];
}

/// <summary>
/// A turn: what woke it (<paramref name="Wait"/>, <c>game_wait_event</c>'s result), the model's latency (its calls'
/// together), the tools it ran, and whether the player's pending request got a reply, the fallback's or another.
/// <paramref name="Abandoned"/> says the player talked while the model thought of something else: the turn ran nothing,
/// and the next one answers the player.
/// </summary>
public sealed record RunnerTurnResult(
    JsonObject Wait,
    TimeSpan LlmLatency,
    IReadOnlyList<RunnerToolExecution> ToolExecutions,
    bool UsedFallbackDialogue,
    string? LlmError,
    bool Abandoned = false)
{
    public string Reason => Wait["reason"]?.GetValue<string>() ?? string.Empty;

    public bool DialoguePending => Wait["dialogue"]?["pending"]?.GetValue<bool>() == true;

    /// <summary>
    /// The reply that reached the player: the arguments of the <c>dialogue_reply</c> the host took for their request,
    /// whether the model called it or the runner did with the model's plain text or the fallback. Null when the turn
    /// answered no one.
    /// </summary>
    public JsonObject? Reply { get; init; }

    /// <summary>Whether the player's pending request got a reply.</summary>
    public bool DialogueReplied => Reply is not null;
}

/// <summary>
/// The automatic companion of one console's game, as an MCP client of that console's server (<see cref="McpConsoleClient"/>:
/// the service's endpoint, or a local server over stdio): it waits with <c>game_wait_event</c> for ROM events, dialogue requests, save-state
/// resyncs, observations or idle heartbeats, prompts an <see cref="ILlmDriver"/> with the game's system prompt, the wait's
/// result, with the picture of a talk's view for a model that sees it, and the recent episodic memory, and runs the tools
/// the model calls through the endpoint. A response that called a read-only tool (<c>look</c>) goes back to the model with the results, pictures included for a model that sees them;
/// while the player waits for a reply, a response whose calls the endpoint refused goes back to the model once with the
/// refusals; a turn makes at most three model calls; and a fallback reply answers when the model fails, times out,
/// answers nothing or is refused again. The player comes first: a call
/// woken by anything else is abandoned as the player talks, and the next turn answers them. It plays the game until
/// the endpoint's tools change (<see cref="McpConsoleClient.ToolsChangedAsync"/>), which ends the turn in flight.
/// </summary>
public sealed class AutonomousGameRunner
{
    private const string WaitTool = "game_wait_event";

    // A look, the answer that uses it, and one retry of an answer the host refused while the player waits.
    private const int MaxModelCalls = 3;

    // How many of the last turns the model answered say how long it takes to act on a wake.
    private const int RecentTurns = 5;

    private readonly McpConsoleClient client;
    private readonly ILlmDriver driver;
    private readonly RunnerOptions options;
    private readonly TimeProvider time;
    private readonly TextWriter? logWriter;
    private readonly Task toolsChanged;
    private readonly List<IReadOnlyList<LlmMessage>> conversationTurns = [];
    // The model time of the last turns the model answered, oldest first.
    private readonly Queue<TimeSpan> recentLatencies = new();
    private int? lastGame;
    // The wake that abandoned the last turn, which the next turn starts from.
    private McpToolResult? takenWake;

    private AutonomousGameRunner(
        McpConsoleClient client,
        ILlmDriver driver,
        IReadOnlyList<McpTool> tools,
        string systemPrompt,
        string game,
        RunnerOptions options,
        TimeProvider time,
        TextWriter? logWriter,
        Task toolsChanged)
    {
        this.client = client;
        this.toolsChanged = toolsChanged;
        this.driver = driver;
        Tools = tools;
        SystemPrompt = systemPrompt;
        Game = game;
        this.options = options;
        this.time = time;
        this.logWriter = logWriter;
    }

    /// <summary>The tools the model is offered: the endpoint's, but the wait, which the runner calls itself.</summary>
    public IReadOnlyList<McpTool> Tools { get; }

    public string SystemPrompt { get; }

    /// <summary>The ROM the runner plays and its target, as <c>game://state</c> names them.</summary>
    public string Game { get; }

    /// <summary>
    /// A runner of the game the console serves now, with the system prompt built from its endpoint; null while the
    /// console serves none. A role the game has no actor of fails as the endpoint's <see cref="McpRpcException"/>. It
    /// watches for the tools to change before it lists them, so it misses no change of game after.
    /// </summary>
    public static async Task<AutonomousGameRunner?> OpenAsync(
        McpConsoleClient client,
        ILlmDriver driver,
        RunnerOptions? options = null,
        TextWriter? logWriter = null,
        TimeProvider? time = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(driver);
        options ??= new RunnerOptions();
        Validate(options);

        while (true)
        {
            var toolsChanged = await client.ToolsChangedAsync(cancellationToken).ConfigureAwait(false);
            var listed = await client.ListToolsAsync(cancellationToken).ConfigureAwait(false);
            if (!listed.Any(tool => tool.Name == WaitTool))
            {
                return null;
            }

            var tools = listed.Where(tool => tool.Name != WaitTool).ToList();
            var state = await client.ReadResourceAsync("game://state", cancellationToken).ConfigureAwait(false);
            var prompts = await client.ReadResourceAsync("game://prompts", cancellationToken).ConfigureAwait(false);
            var world = await client.ReadResourceAsync("game://world", cancellationToken).ConfigureAwait(false);

            // The tools changed while the runner read them, as they do when the listing is what makes the console
            // recognize its game: what it read may be two games', so it reads them again.
            if (toolsChanged.IsCompleted)
            {
                continue;
            }

            return new AutonomousGameRunner(
                client,
                driver,
                tools,
                RunnerPromptBuilder.BuildSystemPrompt(state, prompts, world, tools),
                $"'{state["romFileName"]}' ({state["target"]})",
                options,
                time ?? TimeProvider.System,
                logWriter,
                toolsChanged);
        }
    }

    /// <summary>
    /// Plays each game the console serves, until <paramref name="cancellationToken"/> is cancelled: a runner of the game
    /// runs its loop until the endpoint's tools change. While the console serves no game, or one the runner cannot play
    /// (its role is not one of the game's actors), or the server cannot be reached (a local server that ended ends it,
    /// <see cref="McpServerEndedException"/>), it says so once and asks again every
    /// <see cref="RunnerOptions.ReconnectDelay"/>.
    /// </summary>
    public static async Task PlayAsync(
        McpConsoleClient client,
        ILlmDriver driver,
        RunnerOptions? options,
        TextWriter? logWriter,
        TimeProvider? time,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(driver);
        options ??= new RunnerOptions();
        time ??= TimeProvider.System;
        string? said = null;
        void Say(string message)
        {
            if (message != said)
            {
                said = message;
                logWriter?.WriteLine($"[retrosharp-ai-runner] {message}");
            }
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                AutonomousGameRunner? runner;
                try
                {
                    runner = await OpenAsync(client, driver, options, logWriter, time, cancellationToken).ConfigureAwait(false);
                }
                catch (McpRpcException ex)
                {
                    Say($"Not playing the console's game: {ex.Message} Asking again.");
                    await Task.Delay(options.ReconnectDelay, time, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                catch (McpTransportException ex)
                {
                    Say($"Waiting for the service: {ex.Message}");
                    await Task.Delay(options.ReconnectDelay, time, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (runner is null)
                {
                    Say($"The console of {client.Server} runs no game of the catalog: waiting for one.");
                    await Task.Delay(options.ReconnectDelay, time, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                said = null;
                runner.Log($"Playing {runner.Game} with {runner.Tools.Count} tool(s).");
                await runner.RunLoopAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Runs turns until the console stops serving the game, which the endpoint's tools changing says, and ends the turn in
    /// flight, or until <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    public async Task RunLoopAsync(CancellationToken cancellationToken = default)
    {
        using var playing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var turns = RunTurnsAsync(playing.Token);
        if (await Task.WhenAny(turns, toolsChanged).ConfigureAwait(false) != turns)
        {
            Log($"The console's tools changed: it may no longer serve {Game}.");
            await playing.CancelAsync().ConfigureAwait(false);
        }

        await turns.ConfigureAwait(false);
    }

    private async Task RunTurnsAsync(CancellationToken cancellationToken)
    {
        var loggedDisconnected = false;
        async Task WaitOutAsync(string message)
        {
            if (!loggedDisconnected)
            {
                loggedDisconnected = true;
                Log($"Waiting for the console: {message}");
            }

            await Task.Delay(options.ReconnectDelay, time, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await RunTurnAsync(cancellationToken).ConfigureAwait(false);
                    loggedDisconnected = false;
                }
                catch (McpRpcException ex)
                {
                    // A wait or a read the endpoint fails, as when the console's RetroArch does not answer or it serves
                    // no game: the tools changing ends the game.
                    await WaitOutAsync(ex.Message).ConfigureAwait(false);
                }
                catch (McpTransportException ex)
                {
                    await WaitOutAsync(ex.Message).ConfigureAwait(false);
                }
                catch (RunnerWaitException ex)
                {
                    await WaitOutAsync(ex.Message).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    public async Task<RunnerTurnResult> RunTurnAsync(CancellationToken cancellationToken = default)
    {
        var woke = takenWake ?? await WaitAsync(cancellationToken).ConfigureAwait(false);
        takenWake = null;
        var wait = woke.Payload;
        var reason = wait["reason"]?.GetValue<string>() ?? string.Empty;
        var synthetic = (wait["syntheticEvents"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var game = wait["game"]?.GetValue<int>();
        var newGame = lastGame is not null && game is not null && game != lastGame;
        lastGame = game ?? lastGame;
        if ((newGame || synthetic.Any(e => Name(e) == "state_reloaded")) && conversationTurns.Count > 0)
        {
            conversationTurns.Clear();
            Log($"Cleared rolling LLM history after {reason}.");
        }

        LogWakeEvent(wait);

        var memory = await client.ReadResourceAsync("game://memory", cancellationToken).ConfigureAwait(false);
        // A wake's pictures (a talk's view) come with it to a model that sees them; the conversation the next turns carry
        // keeps the wake's JSON alone, saying that they were left out.
        // The memory notes come with the turn being asked about alone, not again with each turn the conversation keeps.
        LlmMessage Prompt(string? leftOut, JsonObject? notes) => new(
            LlmMessageRole.User,
            Text: RunnerPromptBuilder.BuildTurnUserPrompt(LeftOut(wait, woke.Pictures.Count, leftOut), notes, options.MaxRecentMemoryEntries));
        const string NoPictures = "this model takes no pictures. Answer from the rest of the wake.";
        var userMessage = driver.SeesPictures
            ? Prompt(null, memory) with { Pictures = woke.Pictures }
            : Prompt(NoPictures, memory);
        var keptUserMessage = Prompt(driver.SeesPictures ? "shown in the turn it woke." : NoPictures, null);
        var messages = conversationTurns.SelectMany(turn => turn).Append(userMessage).ToList();
        var turnMessages = new List<LlmMessage> { userMessage };
        var pending = wait["dialogue"]?["pending"]?.GetValue<bool>() == true;
        var executions = new List<RunnerToolExecution>();
        var usedFallback = false;
        JsonObject? reply = null;
        string? text = null;
        string? llmError = null;
        var modelTime = TimeSpan.Zero;
        var startedAt = time.GetTimestamp();

        // A response's results go back to the model, in what the turn has left of the LLM timeout, when they are for it: a
        // read-only call's, whose result is all it does, or, while the player waits, the host's refusals, once, so that a
        // fixed reply answers the player instead of the fallback.
        var refusalSentBack = false;
        for (var calls = 0; calls < MaxModelCalls; calls++)
        {
            var callStartedAt = time.GetTimestamp();
            LlmResponse? response = null;
            try
            {
                (response, takenWake) = await CallDriverWithTimeoutAsync(
                    new LlmRequest(SystemPrompt, messages, Tools, options.MaxOutputTokens, options.Temperature),
                    options.LlmTimeout - time.GetElapsedTime(startedAt),
                    watchForDialogue: !pending,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (LlmDriverException ex)
            {
                llmError = $"{ex.FailureKind}: {ex.Message}";
            }
            catch (HttpRequestException ex)
            {
                llmError = $"HttpError: {ex.Message}";
            }

            var callTime = time.GetElapsedTime(callStartedAt);
            modelTime += callTime;
            var callLatency = (long)Math.Round(callTime.TotalMilliseconds);
            if (takenWake is not null)
            {
                // The player talked while the model thought of something else: nothing of this call runs or is kept, and
                // the next turn, which starts from that wake, answers them.
                Log(string.Create(CultureInfo.InvariantCulture, $"LLM ({driver.ProviderName}/{driver.Model}) call abandoned after {callLatency}ms: the player comes first."));
                return new RunnerTurnResult(wait, modelTime, executions, UsedFallbackDialogue: false, LlmError: null, Abandoned: true);
            }

            if (response is null)
            {
                Log(string.Create(CultureInfo.InvariantCulture, $"LLM ({driver.ProviderName}/{driver.Model}) failed in {callLatency}ms: {llmError}"));
                break;
            }

            text = string.IsNullOrWhiteSpace(response.Text) ? text : response.Text.Trim();
            var finishSuffix = string.IsNullOrWhiteSpace(response.FinishReason) ? string.Empty : $" finish={response.FinishReason}";
            Log(string.Create(
                CultureInfo.InvariantCulture,
                $"LLM ({driver.ProviderName}/{driver.Model}) responded in {callLatency}ms with {response.ToolCalls.Count} tool call(s){finishSuffix}."));

            var toolResults = new List<LlmToolResult>(response.ToolCalls.Count);
            foreach (var call in response.ToolCalls)
            {
                var exec = await ExecuteToolCallAsync(call, cancellationToken).ConfigureAwait(false);
                executions.Add(exec);
                var result = new LlmToolResult(call.Id, call.Name, exec.Result, exec.IsError) { Pictures = exec.Pictures };
                toolResults.Add(driver.SeesPictures ? result : WithoutPictures(result, "this model takes no pictures. Answer from the rest of the result."));

                // A reply the game did not ask for is refused (over): it answered no one, and no one waits.
                if (!exec.IsError && call.Name == "dialogue_reply")
                {
                    if (exec.Result["status"]?.GetValue<string>() == "replied")
                    {
                        reply = call.Arguments;
                    }

                    pending &= exec.Result["status"]?.GetValue<string>() != "over";
                }
            }

            // An empty response (a silent idle tick) is left out of the conversation, so roles alternate for every provider.
            if (string.IsNullOrWhiteSpace(response.Text) && response.ToolCalls.Count == 0)
            {
                break;
            }

            var answered = new List<LlmMessage> { new(LlmMessageRole.Assistant, Text: response.Text, ToolCalls: response.ToolCalls) };
            if (toolResults.Count > 0)
            {
                answered.Add(new LlmMessage(LlmMessageRole.Tool, ToolResults: toolResults));
            }

            turnMessages.AddRange(answered);
            // A look beside a reply that landed goes back to no one: the player already has the answer.
            var looked = reply is null && response.ToolCalls.Any(call => Tools.Any(tool => tool.Name == call.Name && tool.ReadOnly));
            var refused = pending && reply is null && !refusalSentBack && toolResults.Any(result => result.IsError);
            if (!looked && !refused)
            {
                break;
            }

            messages.AddRange(answered);
            refusalSentBack |= refused;
            Log(refused
                ? "The host refused a call while the player waits: the model gets the refusal and tries again."
                : "The model called a read-only tool: it gets the result.");
        }

        if (pending && reply is null)
        {
            var hasText = text is not null;
            if (hasText)
            {
                reply = await TryCommitDialogueIfStillPendingAsync(text!, "plain-text LLM response", cancellationToken).ConfigureAwait(false);
            }

            // A model that failed or answered nothing, a reply refused again, or a plain text the host refused (longer
            // than a reply holds) leaves the player waiting: the fallback answers.
            if (reply is null)
            {
                // A failed call's reason is in the line that logged it.
                reply = await TryCommitDialogueIfStillPendingAsync(
                    options.FallbackDialogueText,
                    llmError is not null ? "the LLM call failed"
                        : (hasText ? "plain-text LLM response refused during WaitingAI"
                        : executions.Any(execution => execution.IsError) ? "LLM reply refused during WaitingAI"
                        : "empty LLM response during WaitingAI"),
                    cancellationToken).ConfigureAwait(false);
                usedFallback = reply is not null;
            }
        }

        RecordConversationTurn([keptUserMessage, .. turnMessages.Skip(1)]);
        if (llmError is null)
        {
            RecordLatency(modelTime);
        }

        return new RunnerTurnResult(wait, modelTime, executions, usedFallback, llmError) { Reply = reply };
    }

    private static void Validate(RunnerOptions options)
    {
        if (options.IdleInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "IdleInterval must be positive.");
        }

        if (options.LlmTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "LlmTimeout must be positive.");
        }

        if (options.MaxOutputTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxOutputTokens must be positive.");
        }

        if (options.MaxConversationTurns < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxConversationTurns cannot be negative.");
        }

        if (string.IsNullOrWhiteSpace(options.FallbackDialogueText))
        {
            throw new ArgumentException("FallbackDialogueText cannot be empty.", nameof(options));
        }
    }

    // The wait's result, its JSON and the pictures of a talk's view. A wait that fails (the console's RetroArch does not
    // answer, the ROM's mailbox is not there yet, the console serves another game) is waited out: the tools changing is
    // what ends the game. Once the model has answered, the wait is told how long it takes to act: the median of its recent
    // turns, so that an observation that would be over by the time it acts does not wake it.
    private async Task<McpToolResult> WaitAsync(CancellationToken cancellationToken)
    {
        var arguments = new JsonObject { ["timeoutSeconds"] = options.IdleInterval.TotalSeconds };
        if (recentLatencies.Count > 0)
        {
            var sorted = recentLatencies.Order().ToList();
            var middle = sorted.Count / 2;
            var median = sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
            arguments["latencySeconds"] = median.TotalSeconds;
        }

        var result = await client.CallToolAsync(WaitTool, arguments, cancellationToken).ConfigureAwait(false);
        return result.IsError
            ? throw new RunnerWaitException(result.Payload["error"]?.GetValue<string>() ?? result.Payload.ToJsonString())
            : result;
    }

    // A model call bounded by what the turn has left of the LLM timeout; none is made once it is spent. With
    // watchForDialogue, a wait for dialogue alone stays open beside the call: when it wakes, the call is cancelled and
    // the wake is returned instead of a response.
    private async Task<(LlmResponse? Response, McpToolResult? Wake)> CallDriverWithTimeoutAsync(
        LlmRequest request,
        TimeSpan left,
        bool watchForDialogue,
        CancellationToken cancellationToken)
    {
        if (left > TimeSpan.Zero)
        {
            using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var driverTask = driver.CompleteAsync(request, call.Token);
            var timeout = Task.Delay(left, time, call.Token);
            // A driver that answers at once, as a scripted one does, leaves no call in flight to abandon: no watch opens.
            var watch = watchForDialogue && !driverTask.IsCompleted ? WatchForDialogueAsync(call.Token) : Task.FromResult<McpToolResult?>(null);
            // A watch that ends with no wake (the endpoint failed it) leaves the call to end by itself.
            var first = await Task.WhenAny(driverTask, timeout, watch).ConfigureAwait(false);
            if (first == watch && await watch.ConfigureAwait(false) is null)
            {
                first = await Task.WhenAny(driverTask, timeout).ConfigureAwait(false);
            }

            // The call or its timeout ends the watch, whose wake, had it woken already, still comes first.
            await call.CancelAsync().ConfigureAwait(false);
            if (await watch.ConfigureAwait(false) is { } wake)
            {
                _ = driverTask.ContinueWith(static task => _ = task.Exception, TaskScheduler.Default);
                return (null, wake);
            }

            if (first == driverTask)
            {
                return (await driverTask.ConfigureAwait(false), null);
            }

            cancellationToken.ThrowIfCancellationRequested();
            _ = driverTask.ContinueWith(static task => _ = task.Exception, TaskScheduler.Default);
        }

        throw new LlmDriverException(
            LlmFailureKind.Timeout,
            string.Create(CultureInfo.InvariantCulture, $"LLM calls exceeded the turn's timeout of {options.LlmTimeout.TotalSeconds:0.#}s."));
    }

    // The wake of a wait for dialogue alone (a Talk or Said request, a phrase whose prepared answer shows, a reloaded
    // state), or null when the wait is cancelled, fails or ends with none. Its timeout outlasts the turn's calls.
    private async Task<McpToolResult?> WatchForDialogueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await client.CallToolAsync(
                WaitTool,
                new JsonObject { ["timeoutSeconds"] = options.LlmTimeout.TotalSeconds * 2, ["onlyDialogue"] = true },
                cancellationToken).ConfigureAwait(false);
            return result.IsError || result.Payload["reason"]?.GetValue<string>() == "timeout" ? null : result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (McpRpcException)
        {
            return null;
        }
        catch (McpTransportException)
        {
            return null;
        }
    }

    // Runs a call of the model through the endpoint; a call the endpoint refuses (an unknown tool, another role's) goes
    // back to the model as a tool error.
    private async Task<RunnerToolExecution> ExecuteToolCallAsync(LlmToolCall call, CancellationToken cancellationToken)
    {
        McpToolResult result;
        try
        {
            result = await client.CallToolAsync(call.Name, call.Arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (McpRpcException ex)
        {
            result = new McpToolResult(new JsonObject { ["error"] = ex.Message }, IsError: true);
        }

        Log(result.IsError
            ? $"Tool error [{call.Name}]: {result.Payload["error"]}"
            : $"Tool {call.Name}: {call.Arguments.ToJsonString()} -> {result.Payload.ToJsonString()}{(result.Pictures.Count > 0 ? $" and {Pictures(result.Pictures.Count)}" : string.Empty)}");
        return new RunnerToolExecution(call.Name, call.Arguments, result.Payload, result.IsError) { Pictures = result.Pictures };
    }

    // A result without its pictures, its JSON saying how many were left out and why: the drivers send none of them.
    private static LlmToolResult WithoutPictures(LlmToolResult result, string why) =>
        result.Pictures.Count == 0 ? result : result with { Result = LeftOut(result.Result, result.Pictures.Count, why), Pictures = [] };

    // The JSON of a result or a wake whose pictures were left out, saying how many and why; as it is with none or no why.
    private static JsonObject LeftOut(JsonObject json, int pictures, string? why)
    {
        if (pictures == 0 || why is null)
        {
            return json;
        }

        var left = json.DeepClone().AsObject();
        left["picturesLeftOut"] = $"{Pictures(pictures)} left out: {why}";
        return left;
    }

    private static string Pictures(int count) => string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? "picture" : "pictures")}");

    // Replies to the player's pending request with the text, the runner's own call: the arguments the host took, or
    // null when it took none.
    private async Task<JsonObject?> TryCommitDialogueIfStillPendingAsync(string text, string reason, CancellationToken cancellationToken)
    {
        if (!Tools.Any(tool => tool.Name == "dialogue_reply"))
        {
            return null;
        }

        var arguments = new JsonObject { ["text"] = text };
        McpToolResult reply;
        try
        {
            reply = await client.CallToolAsync("dialogue_reply", arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (McpRpcException ex)
        {
            reply = new McpToolResult(new JsonObject { ["error"] = ex.Message }, IsError: true);
        }

        if (reply.IsError)
        {
            Log($"Failed to commit fallback dialogue reply: {reply.Payload["error"]}");
            return null;
        }

        if (reply.Payload["status"]?.GetValue<string>() != "replied")
        {
            Log($"Skipped fallback dialogue reply ({reason}): dialogue is no longer pending.");
            return null;
        }

        Log($"Dialogue fallback committed (seq={reply.Payload["commitSeq"]}, pages={reply.Payload["pageCount"]}, reason={reason}): \"{text}\"");
        return arguments;
    }

    // Keeps the turn's messages (its prompt, and each answer of the model with the results of its calls) for the turns
    // after it, without their pictures, which only the turn that called for them sends: a look keeps its caption, as the
    // prompt the caller gives keeps its wake's JSON. A turn the model answered nothing in keeps none.
    private void RecordConversationTurn(IReadOnlyList<LlmMessage> turnMessages)
    {
        if (options.MaxConversationTurns <= 0 || turnMessages.Count < 2)
        {
            return;
        }

        conversationTurns.Add([.. turnMessages.Select(message => message.ToolResults is { } results
            ? message with { ToolResults = [.. results.Select(result => WithoutPictures(result, "shown in the turn that called the tool."))] }
            : message)]);
        while (conversationTurns.Count > options.MaxConversationTurns)
        {
            conversationTurns.RemoveAt(0);
        }
    }

    // Keeps how long a turn the model answered took, among the last RecentTurns: an abandoned turn, whose answer never
    // came, or a failed one says nothing of how long an answer takes.
    private void RecordLatency(TimeSpan modelTime)
    {
        recentLatencies.Enqueue(modelTime);
        if (recentLatencies.Count > RecentTurns)
        {
            recentLatencies.Dequeue();
        }
    }

    private void LogWakeEvent(JsonObject wait)
    {
        if (logWriter is null)
        {
            return;
        }

        var events = (wait["events"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var eventSummary = events.Count == 0 ? "none" : string.Join(", ", events.Select(e => $"{Name(e)}({e["arg0"]},{e["arg1"]})"));
        var dialogue = wait["dialogue"];
        var dialogueSuffix = dialogue?["pending"]?.GetValue<bool>() == true
            ? $" dialogue={dialogue["reqKind"]}(seq={dialogue["reqSeq"]},arg={dialogue["reqArg"]}){(dialogue["said"] is JsonValue said ? $" said=\"{said}\"" : string.Empty)}"
            : string.Empty;
        Log($"Wake trigger={wait["reason"]} tick={wait["state"]?["tick"]} events=[{eventSummary}]{dialogueSuffix}");
    }

    private static string Name(JsonObject item) => item["name"]?.GetValue<string>() ?? string.Empty;

    private void Log(string message) => logWriter?.WriteLine($"[retrosharp-ai-runner] {message}");
}

/// <summary>A wait the console could not serve, such as a RetroArch that does not answer: the loop waits it out.</summary>
public sealed class RunnerWaitException(string message) : Exception(message);
