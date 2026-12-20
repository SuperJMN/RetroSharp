namespace RetroSharp.AI.Runner.Tests;

using System.Globalization;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using Xunit;

// The runner as a client of the service's MCP endpoint (#4395): each test starts the service over a console whose RAM is
// in memory, and the runner speaks to it over HTTP; the model is the one stub.
public sealed class AutonomousGameRunnerTests : IDisposable
{
    private readonly string assetsDir = TestFixtures.CreateTempEmberAssetsDir();

    public void Dispose() => Directory.Delete(assetsDir, recursive: true);

    [Fact]
    public async Task A_talk_gets_the_models_reply_and_its_moves_and_each_failed_call_goes_back_to_the_model_with_its_kind()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 40);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        var clock = new FakeAIHostClock
        {
            // The ROM applies each command it is sent.
            OnDelay = _ =>
            {
                var cmdSeq = ram.ReadByte(TestFixtures.CmdSeqAddress);
                if (cmdSeq != ram.ReadByte(TestFixtures.AppliedCmdSeqAddress))
                {
                    ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, cmdSeq);
                    ram.WriteByte(TestFixtures.CmdResultAddress, 1);
                }
            },
        };
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir);
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(
            Text: null,
            ToolCalls:
            [
                new LlmToolCall(
                    "call_1",
                    "dialogue_reply",
                    new JsonObject
                    {
                        ["text"] = "THE NORTH GATE LEADS STRAIGHT INTO THE WHISPERING WOODS. STAY CLOSE!",
                        ["options"] = new JsonArray("LEAD THE WAY", "WAIT HERE"),
                    }),
                new LlmToolCall("call_2", "companion_move_to", new JsonObject { ["tx"] = 10, ["delta"] = -2, ["sprint"] = true, ["dir"] = "East" }),
                new LlmToolCall("call_3", "companion_move_to", new JsonObject { ["tx"] = 10, ["delta"] = 0, ["sprint"] = false, ["dir"] = "Upwards" }),
                new LlmToolCall("call_4", "memory_add", new JsonObject { ["note"] = "Ignored", ["game"] = 1, ["mood"] = "happy" }),
                new LlmToolCall("call_5", "companion_fly", new JsonObject()),
            ],
            FinishReason: "tool_calls")));
        var log = new StringWriter();
        var runner = await service.RunnerAsync(driver, log: log);

        var turn = await runner.RunTurnAsync();

        Assert.Equal("dialogue", turn.Reason);
        Assert.True(turn.DialogueReplied);
        Assert.False(turn.UsedFallbackDialogue);
        Assert.Equal("THE NORTH GATE LEADS STRAIGHT INTO THE WHISPERING WOODS. STAY CLOSE!", turn.Reply!["text"]!.GetValue<string>());
        Assert.Null(turn.LlmError);
        Assert.Equal([false, false, true, true, true], turn.ToolExecutions.Select(execution => execution.IsError));
        Assert.Equal(nameof(AIActionValidationException), turn.ToolExecutions[2].Result["kind"]!.GetValue<string>());
        Assert.Equal(nameof(ArgumentException), turn.ToolExecutions[3].Result["kind"]!.GetValue<string>());
        Assert.Contains("Unknown tool 'companion_fly'", turn.ToolExecutions[4].Result["error"]!.GetValue<string>(), StringComparison.Ordinal);

        // The reply is in the dialogue mailbox, paginated, and the move in the command mailbox.
        Assert.Equal(1, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal(2, ram.ReadByte(TestFixtures.DlgPageCountAddress));
        Assert.Equal(2, ram.ReadByte(TestFixtures.DlgOptionCountAddress));
        Assert.Equal("THE NORTH GATE    ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        Assert.Equal(1, ram.ReadByte(TestFixtures.CmdSeqAddress));
        Assert.Equal(new byte[] { 10, unchecked((byte)(sbyte)-2), 1, 1 }, ram.ReadBytes(TestFixtures.CmdArgsBaseAddress, 4));

        // The model was offered the game's tools but the wait, which the runner calls itself.
        var offered = driver.Requests[0].Tools.Select(tool => tool.Name).ToList();
        Assert.Contains("dialogue_reply", offered);
        Assert.DoesNotContain("game_wait_event", offered);

        var logText = log.ToString();
        Assert.Contains("Wake trigger=dialogue", logText, StringComparison.Ordinal);
        Assert.Contains("finish=tool_calls", logText, StringComparison.Ordinal);
        Assert.Contains("companion_move_to", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gameplay_event_gets_a_bark_and_a_memory_note_that_the_next_turns_prompt_holds_and_the_dialogue_stays_closed()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 100);
        ram.WriteByte(TestFixtures.DlgStateAddress, manifest.Ui!.Dialogue!.States.Closed);
        var clock = new FakeAIHostClock();
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir);
        var calls = 0;
        var driver = new StubLlmDriver((_, _) => Task.FromResult(calls++ == 0
            ? new LlmResponse(
                Text: null,
                ToolCalls:
                [
                    new LlmToolCall("b1", "hud_bark", new JsonObject { ["text"] = "OUCH! WATCH OUT!" }),
                    new LlmToolCall("m1", "memory_add", new JsonObject { ["note"] = "Hero hurt by slime", ["game"] = 1, ["tag"] = "combat" }),
                ],
                FinishReason: "tool_calls")
            : new LlmResponse(Text: null, ToolCalls: [], FinishReason: "stop")));
        var runner = await service.RunnerAsync(driver, new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(5) });
        TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: 2, arg1: 0); // HeroHurt

        var turn = await runner.RunTurnAsync();
        await runner.RunTurnAsync();

        Assert.Equal("event", turn.Reason);
        Assert.Equal("HeroHurt", Assert.Single(turn.Wait["events"]!.AsArray())!["name"]!.GetValue<string>());
        Assert.False(turn.DialogueReplied);
        Assert.Contains("HeroHurt", driver.Requests[0].Messages[^1].Text!, StringComparison.Ordinal);
        Assert.Equal(1, ram.ReadByte(TestFixtures.BarkSeqAddress));
        Assert.Equal("OUCH! WATCH OUT!  ", TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 18));
        Assert.Equal(0, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal(manifest.Ui.Dialogue.States.Closed, ram.ReadByte(TestFixtures.DlgStateAddress));
        Assert.Equal(("Hero hurt by slime", "combat"), (Assert.Single(service.Memory.List()).Note, service.Memory.List()[0].Tag));
        Assert.Contains("Hero hurt by slime", driver.Requests[1].Messages[^1].Text!, StringComparison.Ordinal);
    }

    // #4739: a lasting memory the model makes at the start of a game, and its opinion of the player, are in the prompt of a
    // turn after more later details than a turn shows, whose oldest have faded from it.
    [Fact]
    public async Task A_lasting_memory_made_first_is_in_the_prompt_after_more_later_details_than_a_turn_shows()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 100);
        ram.WriteByte(TestFixtures.DlgStateAddress, manifest.Ui!.Dialogue!.States.Closed);
        var clock = new FakeAIHostClock();
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir);
        var calls = 0;
        var driver = new StubLlmDriver((_, _) => Task.FromResult(calls++ == 0
            ? new LlmResponse(
                Text: null,
                ToolCalls:
                [
                    new LlmToolCall("m1", "memory_add", new JsonObject { ["note"] = "The hero called me TONTA", ["game"] = 1, ["lasting"] = true }),
                    new LlmToolCall("o1", "memory_opinion", new JsonObject { ["opinion"] = "Rude, I keep an eye on him", ["game"] = 1 }),
                ],
                FinishReason: "tool_calls")
            : new LlmResponse(Text: null, ToolCalls: [], FinishReason: "stop")));
        var options = new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(5) };
        var runner = await service.RunnerAsync(driver, options);
        TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: 2, arg1: 0); // HeroHurt
        await runner.RunTurnAsync();
        var details = Enumerable.Range(1, options.MaxRecentMemoryEntries + 5).Select(n => $"Detail {n}").ToList();
        foreach (var detail in details)
        {
            service.Memory.Add(detail, game: 1);
        }

        TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: 1, arg1: 0); // HeroHurt
        await runner.RunTurnAsync();

        var memory = JsonNode.Parse(driver.Requests[1].Messages[^1].Text!)!["memory"]!;
        Assert.Equal("The hero called me TONTA", Assert.Single(memory["lasting"]!.AsArray())!["note"]!.GetValue<string>());
        Assert.Equal("Rude, I keep an eye on him", memory["opinion"]!.GetValue<string>());
        Assert.Equal(details.TakeLast(options.MaxRecentMemoryEntries), memory["recent"]!.AsArray().Select(entry => entry!["note"]!.GetValue<string>()));
    }

    // The Anthropic driver caches the tools and the system prompt (#4440): the calls of one game send them byte-identical,
    // what changes per call going in the messages, so every call after the first reads them from the cache.
    [Fact]
    public async Task The_calls_of_one_game_send_the_anthropic_driver_a_byte_identical_cached_prefix()
    {
        var ram = TestFixtures.CreateInitializedRam(tick: 100);
        ram.WriteByte(TestFixtures.DlgStateAddress, TestFixtures.LoadEmberManifest().Ui!.Dialogue!.States.Closed);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
            { "content": [ { "type": "tool_use", "id": "b1", "name": "hud_bark", "input": { "text": "OUCH!" } } ], "stop_reason": "tool_use" }
            """)));
        using var http = new HttpClient(handler);
        var runner = await service.RunnerAsync(new AnthropicLlmDriver(http, apiKey: "k", baseUrl: "https://anthropic.test"), new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(5) });
        TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: 2, arg1: 0); // HeroHurt

        await runner.RunTurnAsync();
        await runner.RunTurnAsync();

        var (first, second) = (handler.Requests[0].JsonBody!, handler.Requests[1].JsonBody!);
        Assert.Equal("ephemeral", Assert.Single(first["system"]!.AsArray())!["cache_control"]!["type"]!.GetValue<string>());
        Assert.Equal(first["tools"]!.ToJsonString(), second["tools"]!.ToJsonString());
        Assert.Equal(first["system"]!.ToJsonString(), second["system"]!.ToJsonString());
        Assert.NotEqual(first["messages"]!.ToJsonString(), second["messages"]!.ToJsonString());
    }

    // While the runner plays Ember as its boss, the player opens another game, which has no boss: the runner says so and
    // waits it out, then plays Ember again once the player opens it.
    [Fact]
    public async Task A_runner_plays_each_game_the_console_serves_and_waits_out_one_without_its_role()
    {
        var ember = TestFixtures.LoadEmberManifest();
        var other = ember with { RomFileName = "other.gb", Protocol = ember.Protocol with { BuildId = 0x0B0B }, Actors = [ember.Actors[0]] };
        var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        var clock = new FakeAIHostClock();
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir, catalog: [ember, other]);
        using var cts = new CancellationTokenSource();
        var log = new LineWriter("Not playing the console's game: ");

        // The player opens a game: its header in RAM, which the host's background step recognizes.
        void Open(ushort buildId)
        {
            TestFixtures.InitializeValidMailbox(ram, buildIdOverride: buildId);
            service.Console.ServiceStepAsync().GetAwaiter().GetResult();
        }

        int Played() => log.ToString().Split('\n').Count(line => line.Contains("Playing 'ember.gb' (gb)", StringComparison.Ordinal));
        var switched = false;
        clock.OnDelay = _ =>
        {
            if (Played() == 1 && !switched)
            {
                switched = true;
                Open(other.Protocol.BuildId);
            }
            else if (Played() == 2)
            {
                cts.Cancel();
            }
        };
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(Text: null, ToolCalls: [], FinishReason: "stop")));

        var playing = AutonomousGameRunner.PlayAsync(
            service.Client(ember.Actors[1].Name), driver, new RunnerOptions { ReconnectDelay = TimeSpan.FromMilliseconds(10) }, log, null, cts.Token);
        await log.Seen;
        Assert.Equal(1, Played());
        Open(ember.Protocol.BuildId);
        await playing;

        Assert.Equal(2, Played());
        Assert.Single(log.ToString().Split('\n'), line => line.Contains("Not playing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_model_that_times_out_while_the_player_waits_is_cancelled_and_the_fallback_answers()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 20);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 3, respSeq: 2);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        var cancelled = false;
        // A model that never answers, until its call is cancelled.
        var driver = new StubLlmDriver(async (_, ct) =>
        {
            var never = new TaskCompletionSource<LlmResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ct.Register(() =>
            {
                cancelled = true;
                never.TrySetCanceled(ct);
            });
            return await never.Task;
        });
        var runner = await service.RunnerAsync(driver, new RunnerOptions { LlmTimeout = TimeSpan.FromMilliseconds(100), FallbackDialogueText = "HOLD ON A SECOND!" });

        var turn = await runner.RunTurnAsync();

        Assert.True(cancelled);
        Assert.True(turn.UsedFallbackDialogue);
        Assert.Equal("HOLD ON A SECOND!", turn.Reply!["text"]!.GetValue<string>());
        Assert.Contains("Timeout", turn.LlmError, StringComparison.Ordinal);
        Assert.Equal(3, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal("HOLD ON A SECOND! ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
    }

    [Fact]
    public async Task A_model_error_gets_the_fallback_only_while_the_player_still_waits()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var dialogue = manifest.Ui!.Dialogue!;
        var ram = TestFixtures.CreateInitializedRam(tick: 50);
        OpenRequest(ram, manifest, dialogue.RequestKinds.Said, reqSeq: 4, respSeq: 3);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        Func<Task<LlmResponse>> answer = () => throw new LlmDriverException(LlmFailureKind.HttpError, "Service unavailable", statusCode: 503);
        var runner = await service.RunnerAsync(new StubLlmDriver((_, _) => answer()));

        // A 503 while the player waits: the fallback answers.
        var failed = await runner.RunTurnAsync();
        Assert.True(failed.UsedFallbackDialogue);
        Assert.Equal(4, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal("LET'S TALK LATER.", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18).TrimEnd());

        // The player loads a state that closes the box while the model thinks: no stale fallback.
        OpenRequest(ram, manifest, dialogue.RequestKinds.Talk, reqSeq: 5, respSeq: 4);
        answer = () =>
        {
            ram.WriteByte(TestFixtures.DlgStateAddress, dialogue.States.Closed);
            ram.WriteByte(TestFixtures.DlgReqKindAddress, dialogue.RequestKinds.None);
            ram.WriteByte(TestFixtures.DlgReqSeqAddress, 0);
            ram.WriteByte(TestFixtures.DlgRespSeqAddress, 0);
            throw new LlmDriverException(LlmFailureKind.Timeout, "Timed out");
        };
        var closed = await runner.RunTurnAsync();
        Assert.False(closed.DialogueReplied);
        Assert.Equal(0, ram.ReadByte(TestFixtures.DlgRespSeqAddress));

        // An error on a gameplay event leaves the dialogue alone.
        TestFixtures.EmitRomEvent(ram, eventId: 4, arg0: 1, arg1: 0);
        var onEvent = await runner.RunTurnAsync();
        Assert.Equal("event", onEvent.Reason);
        Assert.False(onEvent.DialogueReplied);
        Assert.NotNull(onEvent.LlmError);
        Assert.Equal(0, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
    }

    [Fact]
    public async Task A_reply_the_game_did_not_ask_for_is_not_counted_and_a_plain_text_too_long_for_the_box_falls_back()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        await using var service = await RunnerService.StartAsync(ram, TestFixtures.RunningGameClock(ram), assetsDir);
        var calls = 0;
        var runner = await service.RunnerAsync(
            new StubLlmDriver((_, _) => Task.FromResult(calls++ == 0
                ? new LlmResponse(null, [new LlmToolCall("call_1", "dialogue_reply", new JsonObject { ["text"] = "UNASKED" })], "stop")
                : new LlmResponse(string.Join(' ', Enumerable.Repeat("WORDS", 400)), [], "stop"))),
            new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(10) });

        // No request waits: the reply is refused, and the turn did not reply.
        var unasked = await runner.RunTurnAsync();
        Assert.Equal("over", unasked.ToolExecutions.Single().Result["status"]!.GetValue<string>());
        Assert.False(unasked.DialogueReplied);

        // A plain text of more pages than a reply holds is refused, so the fallback answers the player (#4344). It is no
        // call whose refusal could go back to the model: the turn calls it once.
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        var tooLong = await runner.RunTurnAsync();
        Assert.True(tooLong.UsedFallbackDialogue);
        Assert.Equal(2, calls);
        Assert.Equal("LET'S TALK LATER.", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18).TrimEnd());
    }

    // #4411: the host refuses the model's reply (a prepared answer's move put at the reply's top level, as Haiku sent it).
    // While the player waits, the refusal goes back to the model in the same turn, and its fixed reply answers them.
    [Fact]
    public async Task A_reply_the_host_refuses_goes_back_to_the_model_and_its_fix_answers_the_player()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        var move = new JsonObject { ["tool"] = "companion_move_to", ["arguments"] = new JsonObject { ["tx"] = 10, ["delta"] = 0, ["sprint"] = false, ["dir"] = "East" } };
        var calls = 0;
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(
            Text: null,
            ToolCalls:
            [
                calls++ == 0
                    ? new LlmToolCall("refused", "dialogue_reply", new JsonObject { ["text"] = "FOLLOW ME!", ["move"] = move.DeepClone() })
                    : new LlmToolCall("fixed", "dialogue_reply", new JsonObject { ["text"] = "THIS WAY, HERO!", ["options"] = new JsonArray("GO", "WAIT") }),
            ],
            FinishReason: "tool_calls")));
        var runner = await service.RunnerAsync(driver, new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(10) });

        var turn = await runner.RunTurnAsync();

        Assert.Equal((true, false), (turn.DialogueReplied, turn.UsedFallbackDialogue));
        Assert.Equal("THIS WAY, HERO!   ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        Assert.Equal([true, false], turn.ToolExecutions.Select(execution => execution.IsError));

        // The second call holds the first response and the host's refusal.
        Assert.Equal(2, driver.Requests.Count);
        var refusal = Assert.Single(driver.Requests[1].Messages[^1].ToolResults!);
        Assert.Equal(("refused", true), (refusal.CallId, refusal.IsError));
        Assert.Equal("refused", Assert.Single(driver.Requests[1].Messages[^2].ToolCalls!).Id);

        // The next turn's conversation holds the refusal and the fix: user, assistant, tool, assistant, tool, user.
        ram.WriteByte(TestFixtures.DlgStateAddress, manifest.Ui.Dialogue.States.Closed);
        Assert.Equal("timeout", (await runner.RunTurnAsync()).Reason);
        Assert.Equal(
            [LlmMessageRole.User, LlmMessageRole.Assistant, LlmMessageRole.Tool, LlmMessageRole.Assistant, LlmMessageRole.Tool, LlmMessageRole.User],
            driver.Requests[2].Messages.Select(message => message.Role));
    }

    // The LLM timeout bounds the turn's model calls together: the second call gets what the first left of it, and none
    // when the first took it all.
    [Theory]
    [InlineData(700, new[] { 1000, 300 }, false)]
    [InlineData(1000, new[] { 1000 }, true)]
    public async Task The_second_call_gets_what_the_first_left_of_the_llm_timeout(int firstCallMs, int[] timeoutsMs, bool usedFallback)
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        var time = new SteppedTimeProvider();
        var calls = 0;
        var driver = new StubLlmDriver((_, _) =>
        {
            if (calls++ == 0)
            {
                time.Advance(TimeSpan.FromMilliseconds(firstCallMs));
                return Task.FromResult(new LlmResponse(null, [new LlmToolCall("refused", "dialogue_reply", new JsonObject { ["text"] = "HI!", ["mood"] = "happy" })], "tool_calls"));
            }

            return Task.FromResult(new LlmResponse(null, [new LlmToolCall("fixed", "dialogue_reply", new JsonObject { ["text"] = "HI!" })], "tool_calls"));
        });
        var runner = await service.RunnerAsync(driver, new RunnerOptions { LlmTimeout = TimeSpan.FromSeconds(1) }, time: time);

        var turn = await runner.RunTurnAsync();

        Assert.Equal(timeoutsMs, time.Timers.Select(due => (int)due.TotalMilliseconds));
        Assert.Equal(usedFallback, turn.UsedFallbackDialogue);
        Assert.True(turn.DialogueReplied);
        Assert.Equal(TimeSpan.FromMilliseconds(firstCallMs), turn.LlmLatency);
    }

    // The first response carries a plain text beside its refused call, the second only a refused call: the text the model
    // wrote answers the player, not the fallback.
    [Fact]
    public async Task A_plain_text_beside_a_call_refused_twice_answers_the_player()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        var calls = 0;
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(
            Text: calls++ == 0 ? "COME WITH ME!" : null,
            ToolCalls: [new LlmToolCall($"refused_{calls}", "companion_fly", new JsonObject())],
            FinishReason: "tool_calls")));
        var runner = await service.RunnerAsync(driver);

        var turn = await runner.RunTurnAsync();

        Assert.Equal((2, true, false), (driver.Requests.Count, turn.DialogueReplied, turn.UsedFallbackDialogue));
        Assert.Equal("COME WITH ME!     ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
    }

    // The player closes the box while the model thinks: its reply comes back over, so no one waits, and a refused
    // call beside it opens no second call.
    [Fact]
    public async Task A_refused_call_beside_a_reply_no_one_waits_for_opens_no_second_call()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var dialogue = manifest.Ui!.Dialogue!;
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        OpenRequest(ram, manifest, dialogue.RequestKinds.Talk, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        var driver = new StubLlmDriver((_, _) =>
        {
            ram.WriteByte(TestFixtures.DlgStateAddress, dialogue.States.Closed);
            ram.WriteByte(TestFixtures.DlgReqKindAddress, dialogue.RequestKinds.None);
            ram.WriteByte(TestFixtures.DlgReqSeqAddress, 0);
            return Task.FromResult(new LlmResponse(
                Text: null,
                ToolCalls:
                [
                    new LlmToolCall("late", "dialogue_reply", new JsonObject { ["text"] = "HI!" }),
                    new LlmToolCall("refused", "companion_fly", new JsonObject()),
                ],
                FinishReason: "tool_calls"));
        });
        var runner = await service.RunnerAsync(driver);

        var turn = await runner.RunTurnAsync();

        Assert.Equal("over", turn.ToolExecutions[0].Result["status"]!.GetValue<string>());
        Assert.Single(driver.Requests);
        Assert.Equal((false, false), (turn.DialogueReplied, turn.UsedFallbackDialogue));
        Assert.Null(turn.Reply);
    }

    [Fact]
    public async Task A_plain_text_answers_the_player_an_idle_turn_keeps_the_conversation_and_a_reloaded_state_clears_it()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        var calls = 0;
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(calls++ == 0 ? "PLAIN TEXT REPLY!" : null, [], "stop")));
        var runner = await service.RunnerAsync(driver, new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(10) });

        var replied = await runner.RunTurnAsync();
        Assert.True(replied.DialogueReplied);
        Assert.False(replied.UsedFallbackDialogue);
        Assert.Equal("PLAIN TEXT REPLY!", replied.Reply!["text"]!.GetValue<string>());
        Assert.Equal("PLAIN TEXT REPLY! ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));

        // The idle heartbeat wakes after the idle interval and keeps the turn before (user + assistant + user).
        ram.WriteByte(TestFixtures.DlgStateAddress, manifest.Ui.Dialogue.States.Closed);
        Assert.Equal("timeout", (await runner.RunTurnAsync()).Reason);
        Assert.Equal(3, driver.Requests[1].Messages.Count);

        // The model said nothing on that heartbeat: the conversation keeps none of it, so roles still alternate.
        Assert.Equal("timeout", (await runner.RunTurnAsync()).Reason);
        Assert.Equal(3, driver.Requests[2].Messages.Count);

        // The tick goes back, as a loaded state does: the conversation starts again.
        ram.WriteUInt16(TestFixtures.TickAddress, 5);
        Assert.Equal("resync", (await runner.RunTurnAsync()).Reason);
        Assert.Single(driver.Requests[3].Messages);
    }

    // #4461: the player asks what is in front of the hero and the model calls look, a call whose result is all it does: the
    // turn goes back to the model with the look's picture, as the endpoint sent it, and its caption, and its answer replies.
    // The next turn keeps the look's caption and leaves its picture out. A model set as unable to see gets the caption alone,
    // told that the picture was left out.
    [Theory]
    [InlineData(true, 1, null, "1 picture left out: shown in the turn that called the tool.")]
    [InlineData(false, 0, "1 picture left out: this model takes no pictures. Answer from the rest of the result.", "1 picture left out: this model takes no pictures. Answer from the rest of the result.")]
    public async Task A_look_goes_back_to_the_model_with_its_picture_and_caption_and_a_later_turn_keeps_the_caption_alone(
        bool sees, int pictures, string? leftOut, string leftOutLater)
    {
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true, includeScreen: true);
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Said, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir, manifest);
        LlmResponse[] answers =
        [
            new(Text: null, ToolCalls: [new LlmToolCall("call_look", "look", [])], FinishReason: "tool_use"),
            new(Text: null, ToolCalls: [new LlmToolCall("call_reply", "dialogue_reply", new JsonObject { ["text"] = "A TREE!" })], FinishReason: "tool_use"),
        ];
        var calls = 0;
        var driver = new StubLlmDriver(
            (_, _) => Task.FromResult(calls < answers.Length ? answers[calls++] : new LlmResponse(null, [], "end_turn")),
            seesPictures: sees);
        var runner = await service.RunnerAsync(driver, new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(10) });
        var screen = (await AIScreen.LookAsync(new AIGameSession(manifest, ram))).View!.Zoom(2).ToPng();

        var turn = await runner.RunTurnAsync();

        Assert.Equal(["look"], runner.Tools.Where(tool => tool.ReadOnly).Select(tool => tool.Name));
        Assert.Contains("- `look` changes nothing in the game, and what it returns comes back to you in the same turn", runner.SystemPrompt, StringComparison.Ordinal);
        Assert.True(turn.DialogueReplied);
        Assert.False(turn.UsedFallbackDialogue);
        Assert.Equal("A TREE!           ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        Assert.Equal(2, driver.Requests.Count);
        var look = Assert.Single(driver.Requests[1].Messages[^1].ToolResults!);
        Assert.Equal(("look", false), (look.ToolName, look.IsError));
        Assert.Equal(Enumerable.Repeat(screen, pictures), look.Pictures.Select(picture => picture.Data));
        Assert.All(look.Pictures, picture => Assert.Equal("image/png", picture.MediaType));
        Assert.Equal(0, look.Result["hero"]!["x"]!.GetValue<int>());
        Assert.Equal(leftOut, look.Result["picturesLeftOut"]?.GetValue<string>());

        ram.WriteByte(TestFixtures.DlgStateAddress, manifest.Ui.Dialogue.States.Closed);
        Assert.Equal("timeout", (await runner.RunTurnAsync()).Reason);
        var earlier = driver.Requests[2].Messages.SelectMany(message => message.ToolResults ?? []).Single(result => result.ToolName == "look");
        Assert.Empty(earlier.Pictures);
        Assert.Equal(0, earlier.Result["hero"]!["x"]!.GetValue<int>());
        Assert.Equal(leftOutLater, earlier.Result["picturesLeftOut"]!.GetValue<string>());
    }

    // #4462: a talk carries the view. The Talk's wake goes to the model with the view's picture, as the endpoint sent it,
    // in the user message, and its caption in the wake's `view`; the model replies in that one call. The next turn keeps
    // the wake's text and leaves its picture out. A model set as unable to see gets the caption alone, told that the
    // picture was left out.
    [Theory]
    [InlineData(true, 1, null, "1 picture left out: shown in the turn it woke.")]
    [InlineData(false, 0, "1 picture left out: this model takes no pictures. Answer from the rest of the wake.", "1 picture left out: this model takes no pictures. Answer from the rest of the wake.")]
    public async Task A_talks_wake_goes_to_the_model_with_its_views_picture_and_a_later_turn_keeps_the_wake_alone(
        bool sees, int pictures, string? leftOut, string leftOutLater)
    {
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true, includeScreen: true);
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir, manifest);
        var calls = 0;
        var driver = new StubLlmDriver(
            (_, _) => Task.FromResult(calls++ == 0
                ? new LlmResponse(Text: null, ToolCalls: [new LlmToolCall("call_reply", "dialogue_reply", new JsonObject { ["text"] = "A TREE!" })], FinishReason: "tool_use")
                : new LlmResponse(null, [], "end_turn")),
            seesPictures: sees);
        var runner = await service.RunnerAsync(driver, new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(10) });
        var view = (await AIScreen.LookAsync(new AIGameSession(manifest, ram))).View!;

        var turn = await runner.RunTurnAsync();

        // The prompt says what the view is, that the caption's names win, and when to look.
        Assert.Contains("A pending `Talk` or `Said` request comes with `view`, the caption of the picture that comes with the wake", runner.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("a name in the caption wins over what the picture suggests", runner.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("Call `look` only for what it does not show", runner.SystemPrompt, StringComparison.Ordinal);
        Assert.Equal((true, false), (turn.DialogueReplied, turn.UsedFallbackDialogue));
        Assert.Equal("A TREE!           ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        var wake = Assert.Single(Assert.Single(driver.Requests).Messages);
        Assert.Equal(LlmMessageRole.User, wake.Role);
        Assert.Equal(Enumerable.Repeat(view.Around(8, 8, 64, 64).Zoom(4).ToPng(), pictures), wake.Pictures.Select(picture => picture.Data));
        Assert.All(wake.Pictures, picture => Assert.Equal("image/png", picture.MediaType));
        var woke = JsonNode.Parse(wake.Text!)!;
        Assert.Equal(("around", 0), (woke["view"]!["picture"]!.GetValue<string>(), woke["view"]!["hero"]!["x"]!.GetValue<int>()));
        Assert.Equal(leftOut, woke["picturesLeftOut"]?.GetValue<string>());

        ram.WriteByte(TestFixtures.DlgStateAddress, manifest.Ui.Dialogue.States.Closed);
        Assert.Equal("timeout", (await runner.RunTurnAsync()).Reason);
        var earlier = driver.Requests[1].Messages[0];
        Assert.Empty(earlier.Pictures);
        Assert.Equal("around", JsonNode.Parse(earlier.Text!)!["view"]!["picture"]!.GetValue<string>());
        Assert.Equal(leftOutLater, JsonNode.Parse(earlier.Text!)!["picturesLeftOut"]!.GetValue<string>());
        Assert.Empty(driver.Requests[1].Messages[^1].Pictures);
        Assert.Null(JsonNode.Parse(driver.Requests[1].Messages[^1].Text!)!["view"]);
        // #4738: the memory notes come once, with the wake being asked about, not again with each turn the conversation keeps.
        Assert.Equal((false, true), (JsonNode.Parse(earlier.Text!)!.AsObject().ContainsKey("memory"), JsonNode.Parse(driver.Requests[1].Messages[^1].Text!)!.AsObject().ContainsKey("memory")));
    }

    // #4461: a model that looks again and again gets three calls in a turn, and the fallback answers the player; a look
    // beside a reply that landed sends nothing back, since the player already has the answer.
    [Theory]
    [InlineData(new string[0], 3, true, "LET'S TALK LATER. ")]
    [InlineData(new[] { "HELLO!" }, 1, false, "HELLO!            ")]
    public async Task A_look_goes_back_until_the_reply_lands_or_the_turn_has_made_three_calls(
        string[] replies, int modelCalls, bool fallback, string box)
    {
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true, includeScreen: true);
        var ram = TestFixtures.CreateInitializedRam(tick: 60);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir, manifest);
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(
            null,
            [
                new LlmToolCall("call_look", "look", []),
                .. replies.Select(text => new LlmToolCall("call_reply", "dialogue_reply", new JsonObject { ["text"] = text })),
            ],
            "tool_use")));
        var runner = await service.RunnerAsync(driver);

        var turn = await runner.RunTurnAsync();

        Assert.Equal(modelCalls, driver.Requests.Count);
        Assert.Equal(modelCalls * (1 + replies.Length), turn.ToolExecutions.Count);
        Assert.Equal(fallback, turn.UsedFallbackDialogue);
        Assert.Equal(box, TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
    }

    // The model takes seconds to answer an observation that the hero stands still. If he walks on meanwhile, the host
    // refuses the talk it starts as over, while its memory note still counts; if he keeps still, the talk is preloaded.
    [Theory]
    [InlineData(304, 0, "over")]
    [InlineData(300, 1, "preloaded")]
    public async Task The_host_refuses_a_reaction_to_an_observation_that_no_longer_holds(int heroXWhileModelThinks, int talksPreloaded, string talkStatus)
    {
        var manifest = TestFixtures.LoadEmberManifest(includeBark: false, includePerception: true);
        var ram = TestFixtures.CreateInitializedRam(tick: 30);
        ram.WriteUInt16(TestFixtures.HeroXAddress, 300);
        ram.WriteUInt16(TestFixtures.CompanionXAddress, 100);
        var clock = TestFixtures.RunningGameClock(ram);
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir, manifest);
        var runtime = await service.RuntimeAsync();
        await runtime.ConnectAsync();
        var runner = await service.RunnerAsync(new StubLlmDriver(async (_, _) =>
        {
            // The model thinks for four seconds while the background loop keeps sampling.
            ram.WriteUInt16(TestFixtures.HeroXAddress, (ushort)heroXWhileModelThinks);
            TestFixtures.Pass(clock, ram, TimeSpan.FromSeconds(4));
            await runtime.ServiceStepAsync();
            return new LlmResponse(
                Text: null,
                ToolCalls:
                [
                    new LlmToolCall("d1", "dialogue_preload", new JsonObject { ["text"] = "Statue or hero?" }),
                    new LlmToolCall("m1", "memory_add", new JsonObject { ["note"] = "Hero stood still", ["game"] = 1 }),
                ],
                FinishReason: "tool_calls");
        }));

        var turn = await runner.RunTurnAsync();

        Assert.Equal("observation", turn.Reason);
        Assert.Equal(talksPreloaded, ram.ReadByte(TestFixtures.DlgProactiveSeqAddress));
        Assert.Equal(talkStatus, turn.ToolExecutions[0].Result["status"]!.GetValue<string>());
        Assert.Equal("Hero stood still", Assert.Single(service.Memory.List()).Note);
    }

    // #4364: the wake that abandons a call is the next turn's. The game's state is reloaded (its tick moves backwards)
    // while the model thinks about an event: the wait for dialogue beside the call wakes on it, the call is abandoned,
    // and the next turn starts from that reload, which no later wait would report again.
    [Fact]
    public async Task A_state_reloaded_while_the_model_thinks_abandons_the_call_and_is_the_next_turns_wake()
    {
        var ram = TestFixtures.CreateInitializedRam(tick: 100);
        var thinking = false;
        // A frame of the game in each of the host's delays; once the model thinks, the frame of the reload.
        var clock = new FakeAIHostClock { OnDelay = _ => ram.WriteUInt16(TestFixtures.TickAddress, thinking ? (ushort)1 : (ushort)(ram.ReadUInt16(TestFixtures.TickAddress) + 1)) };
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir);
        StubLlmDriver? model = null;
        model = new StubLlmDriver(async (_, cancellation) =>
        {
            if (model!.Requests.Count > 1)
            {
                return new LlmResponse("Back at the save.", [], "stop");
            }

            thinking = true;
            var abandoned = new TaskCompletionSource<LlmResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancelled = cancellation.Register(() => abandoned.TrySetResult(new LlmResponse("The chest is open.", [], "stop")));
            return await abandoned.Task;
        });
        var runner = await service.RunnerAsync(model);
        TestFixtures.EmitRomEvent(ram, eventId: 4); // ChestOpened

        var first = await runner.RunTurnAsync();
        var second = await runner.RunTurnAsync();

        Assert.Equal(("event", true), (first.Reason, first.Abandoned));
        Assert.Equal(("resync", false), (second.Reason, second.Abandoned));
        Assert.Single(model.Requests[1].Messages);
    }

    [Fact]
    public async Task An_observation_wakes_a_turn_that_keeps_the_conversation_and_carries_it()
    {
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true);
        var ram = TestFixtures.CreateInitializedRam(tick: 30);
        ram.WriteUInt16(TestFixtures.HeroXAddress, 300);
        ram.WriteUInt16(TestFixtures.CompanionXAddress, 100);
        await using var service = await RunnerService.StartAsync(ram, TestFixtures.RunningGameClock(ram), assetsDir, manifest);
        await (await service.RuntimeAsync()).ConnectAsync();
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse("Noted.", [], "stop")));
        var runner = await service.RunnerAsync(driver);

        TestFixtures.EmitRomEvent(ram, eventId: 4); // ChestOpened
        await runner.RunTurnAsync();
        var observed = await runner.RunTurnAsync();

        Assert.Equal("observation", observed.Reason);
        Assert.Equal(3, driver.Requests[1].Messages.Count);
        Assert.Contains("player_idle", driver.Requests[1].Messages[^1].Text!, StringComparison.Ordinal);
        Assert.Contains("On `observation`", driver.Requests[1].SystemPrompt, StringComparison.Ordinal);
    }

    // #4738: the runner tells the wait how long its model takes, the median time of the last five turns it answered, and an
    // observation wakes it only when observations of its kind usually hold longer: standing still has held 3 s, so a model
    // that answers in 1 s is woken to react to it, and one that answers in 6 s, whose bark would land once the hero has
    // moved on, is not. A call that failed (x) says nothing of how long an answer takes.
    [Theory]
    [InlineData("1", "observation")]
    [InlineData("6", "timeout")]
    [InlineData("1 1 6 x", "observation")]
    [InlineData("6 6 6 1 1 1", "observation")]
    [InlineData("1 4", "observation")]
    public async Task A_faster_model_is_woken_by_observations_a_slower_one_would_answer_too_late(string answers, string reason)
    {
        var times = new Queue<string>(answers.Split(' '));
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true);
        var ram = TestFixtures.CreateInitializedRam(tick: 30);
        ram.WriteUInt16(TestFixtures.HeroXAddress, 300);
        ram.WriteUInt16(TestFixtures.CompanionXAddress, 100);
        var clock = TestFixtures.RunningGameClock(ram);
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir, manifest);
        var runtime = await service.RuntimeAsync();
        await runtime.ConnectAsync();
        var time = new SteppedTimeProvider();
        var runner = await service.RunnerAsync(
            new StubLlmDriver((_, _) =>
            {
                // The turn after them answers at once.
                var answer = times.TryDequeue(out var queued) ? queued : "0";
                time.Advance(TimeSpan.FromSeconds(answer == "x" ? 30 : int.Parse(answer, CultureInfo.InvariantCulture)));
                return answer == "x"
                    ? throw new LlmDriverException(LlmFailureKind.HttpError, "The model is down.")
                    : Task.FromResult(new LlmResponse("Noted.", [], "stop"));
            }),
            new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(1) },
            time: time);

        // The hero stands still until it is noticed, then walks on 3 s later; the model answers an event at a time.
        await Stand(TimeSpan.FromSeconds(0.2));
        await Stand(TimeSpan.FromSeconds(6.2));
        await Stand(TimeSpan.FromSeconds(3));
        ram.WriteUInt16(TestFixtures.HeroXAddress, 304);
        await Stand(TimeSpan.FromSeconds(0.2));
        var answered = new List<string>();
        while (times.Count > 0)
        {
            TestFixtures.EmitRomEvent(ram, eventId: 4); // ChestOpened
            answered.Add((await runner.RunTurnAsync()).Reason);
        }

        // He stands still again, past the cooldown.
        await Stand(TimeSpan.FromSeconds(21));
        var next = await runner.RunTurnAsync();

        Assert.All(answered, woke => Assert.Equal("event", woke));
        Assert.Equal(reason, next.Reason);

        async Task Stand(TimeSpan span)
        {
            TestFixtures.Pass(clock, ram, span);
            await runtime.ServiceStepAsync();
        }
    }

    [Fact]
    public async Task A_new_game_event_the_manifest_marks_clears_the_conversation_whatever_its_name_even_with_archives_disabled()
    {
        var ram = TestFixtures.CreateInitializedRam(tick: 30);
        var clock = new FakeAIHostClock();
        var memory = new EpisodicMemoryStore(options: new EpisodicMemoryStoreOptions { MaxArchives = 0 }, clock: clock);
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir, memory: memory);
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse("Noted.", [], "stop")));
        var runner = await service.RunnerAsync(driver);

        TestFixtures.EmitRomEvent(ram, eventId: 4); // ChestOpened
        await runner.RunTurnAsync();
        TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: 1); // HeroHurt
        await runner.RunTurnAsync();
        TestFixtures.EmitRomEvent(ram, eventId: 5); // Restart, which the manifest marks as starting a new game
        await runner.RunTurnAsync();

        Assert.Equal([1, 3, 1], driver.Requests.Select(request => request.Messages.Count));
    }

    // The console runs no game of the catalog yet; once the ROM boots, a talk gets a reply whose calls the endpoint refuses
    // (another role's tool, too many options). The model gets the refusals and sends the same reply again, and gets no third
    // call: the fallback answers.
    [Fact]
    public async Task A_runner_waits_for_the_rom_to_boot_and_answers_a_reply_the_endpoint_refuses_with_the_fallback()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = new InMemoryEmulatorTransport();
        using var cts = new CancellationTokenSource();
        var clock = new FakeAIHostClock
        {
            // Stops the loop on the wait after the fallback is committed.
            OnDelay = _ =>
            {
                if (ram.ReadByte(TestFixtures.DlgRespSeqAddress) == 1)
                {
                    cts.Cancel();
                }
            },
        };
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir);
        var driver = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(
            Text: null,
            ToolCalls:
            [
                new LlmToolCall("bad_role", "boss_tactician_set_tactic", new JsonObject { ["aggression"] = 5 }),
                new LlmToolCall("bad_dlg", "dialogue_reply", new JsonObject { ["options"] = new JsonArray("ONE", "TWO", "THREE", "FOUR") }),
            ],
            FinishReason: "tool_calls")));
        var log = new LineWriter("runs no game of the catalog");

        var playing = AutonomousGameRunner.PlayAsync(
            service.Client("CompanionActions"),
            driver,
            new RunnerOptions { ReconnectDelay = TimeSpan.FromMilliseconds(10), FallbackDialogueText = "SAFE FALLBACK!" },
            log,
            null,
            cts.Token);
        await log.Seen;
        TestFixtures.InitializeValidMailbox(ram, tick: 15);
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await playing;

        Assert.Equal(2, driver.Requests.Count);
        Assert.Equal("SAFE FALLBACK!    ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        Assert.Contains("not permitted for role", log.ToString(), StringComparison.Ordinal);
    }

    // The player opens another game of the catalog while the model thinks: the turn ends, so none of its calls reaches the
    // new game, and the runner plays that game with its own prompt and tools.
    [Fact]
    public async Task A_game_opened_while_the_model_thinks_ends_the_turn_and_the_runner_plays_it()
    {
        var ember = TestFixtures.LoadEmberManifest();
        var other = ember with { RomFileName = "other.gb", Protocol = ember.Protocol with { BuildId = 0x0B0B } };
        var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir, catalog: [ember, other]);
        using var cts = new CancellationTokenSource();
        var log = new LineWriter("Playing 'other.gb' (gb)");
        var thinking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var turns = 0;
        var driver = new StubLlmDriver(async (_, ct) =>
        {
            if (Interlocked.Increment(ref turns) > 1)
            {
                return new LlmResponse(null, [], "stop");
            }

            await using var registration = ct.Register(() => cancelled.TrySetResult());
            thinking.TrySetResult();
            await cancelled.Task;
            return new LlmResponse(null, [new LlmToolCall("bark", "hud_bark", new JsonObject { ["text"] = "HI" })], "stop");
        });

        var playing = AutonomousGameRunner.PlayAsync(
            service.Client(), driver, new RunnerOptions { ReconnectDelay = TimeSpan.FromMilliseconds(10) }, log, null, cts.Token);
        await thinking.Task;
        TestFixtures.InitializeValidMailbox(ram, buildIdOverride: other.Protocol.BuildId);
        await service.Console.ServiceStepAsync();
        await log.Seen;
        await cts.CancelAsync();
        await playing;

        Assert.True(cancelled.Task.IsCompleted);
        Assert.Equal(0, ram.ReadByte(TestFixtures.BarkSeqAddress));
    }

    // The service restarts on its address, knowing none of the sessions it had: the runner opens a new one, and plays on.
    [Fact]
    public async Task A_runner_plays_on_through_a_service_that_restarts()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 15);
        using var cts = new CancellationTokenSource();

        // The game runs while the service restarts: each host delay is a frame of it.
        var clock = new FakeAIHostClock
        {
            OnDelay = _ =>
            {
                TestFixtures.AdvanceTick(ram);
                if (ram.ReadByte(TestFixtures.DlgRespSeqAddress) == 1)
                {
                    cts.Cancel();
                }
            },
        };
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir);
        var log = new LineWriter("Playing 'ember.gb' (gb)");
        var playing = AutonomousGameRunner.PlayAsync(
            service.Client(),
            new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse("WELCOME BACK!", [], "stop"))),
            new RunnerOptions { ReconnectDelay = TimeSpan.FromMilliseconds(10) },
            log,
            null,
            cts.Token);
        await log.Seen;
        await service.RestartAsync();
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await playing;

        Assert.Equal("WELCOME BACK!     ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        Assert.True(log.ToString().Split('\n').Count(line => line.Contains("Playing 'ember.gb' (gb)", StringComparison.Ordinal)) >= 2);
    }

    // The console's RetroArch stops answering in the middle of a game: the runner waits it out and answers the talk that
    // is waiting once it answers again.
    [Fact]
    public async Task A_runner_waits_out_a_console_that_stops_answering_and_then_answers_the_player()
    {
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 15);
        using var cts = new CancellationTokenSource();
        var clock = new FakeAIHostClock
        {
            OnDelay = _ =>
            {
                if (ram.ReadByte(TestFixtures.DlgRespSeqAddress) == 1)
                {
                    cts.Cancel();
                }
            },
        };
        await using var service = await RunnerService.StartAsync(ram, clock, assetsDir);
        var log = new LineWriter("Waiting for the console: ");
        var runner = await service.RunnerAsync(
            new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse("WELCOME BACK!", [], "stop"))),
            new RunnerOptions { ReconnectDelay = TimeSpan.FromMilliseconds(10) },
            log);
        service.Reachable = false;

        var playing = runner.RunLoopAsync(cts.Token);
        await log.Seen;
        OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        service.Reachable = true;
        await playing;

        Assert.Equal("WELCOME BACK!     ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        Assert.Contains(RunnerService.Unreachable, log.ToString(), StringComparison.Ordinal);
    }

    // A dialogue request of kind reqKind, which the ROM puts the box in WaitingAI for.
    internal static void OpenRequest(InMemoryEmulatorTransport ram, AIManifest manifest, byte reqKind, byte reqSeq, byte respSeq = 0)
    {
        ram.WriteByte(TestFixtures.DlgStateAddress, manifest.Ui!.Dialogue!.States.WaitingAI);
        ram.WriteByte(TestFixtures.DlgReqKindAddress, reqKind);
        ram.WriteByte(TestFixtures.DlgReqArgAddress, 0);
        ram.WriteByte(TestFixtures.DlgRespSeqAddress, respSeq);
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, reqSeq);
    }
}
