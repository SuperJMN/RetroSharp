namespace RetroSharp.GameBoy.Tests;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Runner;
using RetroSharp.AI.Runner.Tests;
using Xunit;

/// <summary>
/// A talk carries the view (#4462): the wake of a player's <c>Talk</c> or <c>Said</c> holds the look around the hero, its
/// picture and its caption, taken as the talk opened, so a question about the screen takes one model call.
/// </summary>
public sealed partial class EmberwickAISampleTests
{
    // The hero at the cave's mouth, facing it, as #4457 places him on the way to the hall.
    private const int CaveMouthX = 320;
    private const int CaveMouthY = 56;

    // The player talks to Lyra at the cave's mouth and the scripted model answers from the wake alone: the Talk's request
    // holds one picture, byte for byte the window around the hero of the frame before the talk, and its caption; the reply
    // lands after that one call. Then the player picks ESCRIBIR and types, while the keyboard covers the screen: the Said's
    // request holds the same picture. The runner's wakes before the talk, the idle heartbeat and an observation, hold no
    // view. On a console that gives no video memory, the view is the scene drawn from its map (#4464), the same picture
    // for the Talk and the Said, and the trace from the request to the reply is at most two frames shorter.
    [Fact]
    public async Task A_talk_and_its_typed_question_carry_the_view_of_when_the_talk_opened_and_the_reply_comes_after_one_model_call()
    {
        var seen = await TalkAtTheCaveMouthAsync(withVideoMemory: true);
        var blind = await TalkAtTheCaveMouthAsync(withVideoMemory: false);

        Assert.Superset(new HashSet<string> { "timeout", "observation" }, seen.Before.Select(wake => wake.Reason).ToHashSet());
        Assert.All(seen.Before, wake =>
        {
            Assert.Empty(wake.Pictures);
            Assert.Null(wake.Caption);
        });

        Assert.Equal((1, 1), (seen.Talk.ModelCalls, seen.Said.ModelCalls));
        Assert.Equal(seen.Expected, Assert.Single(seen.Talk.Pictures));
        Assert.Equal(seen.Expected, Assert.Single(seen.Said.Pictures));
        Assert.NotEqual(seen.Expected, seen.Covered);
        foreach (var caption in new[] { seen.Talk.Caption!, seen.Said.Caption! })
        {
            var hero = caption["hero"]!;
            Assert.Equal((CaveMouthX, CaveMouthY, "Up"), (hero["x"]!.GetValue<int>(), hero["y"]!.GetValue<int>(), hero["facing"]!.GetValue<string>()));
            Assert.Equal(("around", 4, "screen"), (caption["picture"]!.GetValue<string>(), caption["scale"]!.GetValue<int>(), caption["source"]!.GetValue<string>()));
            Assert.NotNull(hero["inPicture"]);
            Assert.Contains("cave mouth", caption["terrain"]!.AsArray().Select(entry => entry!["class"]!.GetValue<string>()));
            Assert.Contains("Bat", caption["actors"]!.AsArray().Select(actor => actor!["name"]!.GetValue<string>()));
        }

        Assert.Equal((1, 1), (blind.Talk.ModelCalls, blind.Said.ModelCalls));
        Assert.Equal(Assert.Single(blind.Talk.Pictures), Assert.Single(blind.Said.Pictures));
        Assert.Equal("map", blind.Talk.Caption!["source"]!.GetValue<string>());
        Assert.False(blind.Talk.Caption.ContainsKey("missing"), blind.Talk.Caption.ToJsonString());
        Assert.Equal((CaveMouthX, CaveMouthY), (blind.Talk.Caption["hero"]!["x"]!.GetValue<int>(), blind.Talk.Caption["hero"]!["y"]!.GetValue<int>()));
        // On a console that answers a command a frame, the view's read is one burst, and the refusal of one a command too.
        Assert.InRange(seen.TalkFrames, 0, blind.TalkFrames + 2);
    }

    // Puts each live bat of the hero's room at (x, y): a slot of the foes whose union holds the Bat case and whose live
    // field is set, by the fields the manifest places it with.
    private static void PutBats(Session session, int x, int y)
    {
        foreach (var (bat, slot) in session.Player.LiveActors().Where(each => each.Actor.Name == "Bat").ToList())
        {
            session.Player.Put(bat, slot, x, y);
        }
    }

    // A console that, once it Charges, answers the host's commands as RetroArch does, every command waiting once a frame:
    // each read or write of the host, and each burst of the bus, waits for the next frame.
    private sealed class OneFramePerCommand(HeadlessEmulatorTransport console, Session session) : IEmulatorMemoryTransport, IEmulatorConnection
    {
        public bool Charges { get; set; }

        public IReadOnlyList<AIGameMemory> Memories(AIManifest manifest) => [new("bus", this)];

        public Task<string> PingAsync(CancellationToken cancellationToken = default) => console.PingAsync(cancellationToken);

        public Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default)
        {
            Answer();
            return console.ReadRamAsync(cpuAddress, length, cancellationToken);
        }

        public Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            Answer();
            return console.WriteRamAsync(cpuAddress, data, cancellationToken);
        }

        public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default)
        {
            Answer();
            return console.ReadBusAsync(ranges, cancellationToken);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private void Answer()
        {
            if (Charges)
            {
                session.Step(1);
            }
        }
    }

    private sealed record WakeSeen(string Reason, IReadOnlyList<LlmPicture> Pictures, JsonObject? Caption);

    private sealed record TalkSeen(int ModelCalls, IReadOnlyList<LlmMessage> Prompt, IReadOnlyList<byte[]> Pictures, JsonObject? Caption);

    private sealed record CaveMouthTalk(
        IReadOnlyList<WakeSeen> Before, TalkSeen Talk, TalkSeen Said, byte[] Expected, byte[] Covered, int TalkFrames);

    // The talk at the cave's mouth, through the service's endpoint and the runner with a scripted model, on the headless
    // console with its bus (Gambatte's) or with its RAM alone: what the model got on each wake, the window around the hero
    // of the frame before the talk and of the keyboard's screen, and the frames from the Talk's request to its reply.
    private static async Task<CaveMouthTalk> TalkAtTheCaveMouthAsync(bool withVideoMemory)
    {
        const string Question = "WHAT IS THIS?";
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-talk-view-");
        try
        {
            var session = Session.Start();
            var lines = new FrameStampedLines(session.RomTick);
            using var trace = new AIHostTrace(lines);
            var retroArch = new OneFramePerCommand(withVideoMemory ? session.BusTransport : session.Transport, session);
            var (served, service) = Serve(session, work, retroArch, trace);
            await using var console = served;
            await using var server = service;
            using var http = new HttpClient();
            await using var client = new McpHttpConsoleClient(http, new Uri(await server.StartAsync(), "consoles/handheld/mcp?role=CompanionActions"), ServiceToken);
            var model = new StubLlmDriver((request, _) =>
            {
                var dialogue = JsonNode.Parse(request.Messages[^1].Text!)!["dialogue"];
                var reply = dialogue?["pending"]?.GetValue<bool>() != true
                    ? null
                    : dialogue["reqKind"]!.GetValue<string>() == "Talk"
                        ? new JsonObject { ["text"] = "A cave.", ["options"] = new JsonArray("Thanks") }
                        : new JsonObject { ["text"] = "The cave's mouth." };
                return Task.FromResult(reply is null
                    ? new LlmResponse(null, [], "end_turn")
                    : new LlmResponse(null, [new LlmToolCall("reply", "dialogue_reply", reply)], "tool_use"));
            });
            var runner = await AutonomousGameRunner.OpenAsync(client, model, new RunnerOptions { IdleInterval = TimeSpan.FromSeconds(1) })
                ?? throw new InvalidOperationException($"The service serves no game at {client.Server}.");
            session.KeepHeartbeatAlive();

            // The wakes before the talk, at the Tree scene, where no foe flies: the idle heartbeat and the hero standing still;
            // the console with no video memory gives no picture to any wake, and its run goes straight to the talk.
            session.Place(216, 192, "Up");
            session.Step(180);
            var before = new List<WakeSeen>();
            for (var turns = 0; withVideoMemory && turns < 12 && !(before.Any(wake => wake.Reason == "timeout") && before.Any(wake => wake.Reason == "observation")); turns++)
            {
                var turn = await runner.RunTurnAsync();
                before.Add(new WakeSeen(turn.Reason, model.Requests[^1].Messages[^1].Pictures, turn.Wait["view"]?.AsObject()));
            }

            // The cave's mouth, Lyra in the hero's room. The bat that flies there hunts the hero, and no talk opens in a fight
            // (#4481): before each press of Select he is put back on his place, his hearts whole, and the bat 72 px below
            // him, out of his reach, until his hurt frames run out.
            session.Place(CaveMouthX, CaveMouthY, "Up");
            await client.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "World", ["targetX"] = CaveMouthX - 24, ["targetY"] = CaveMouthY });
            session.Step(180, keepUnhurt: true);

            // The player presses Select, again until the bat is out of the hero's reach and he is not hurt: no talk opens in
            // a fight (#4481). The world stands still while the dialogue is open, so every frame of the talk shows
            // the screen the talk opened on, the box below it: the window the talk's view shows, around the centre of the
            // hero's 16x16 body, read once the box shows, with the box left out. Here that window ends above the box's top
            // line: that the look's view leaves the box's rows out is EmberwickAISampleTests.Screen's.
            var bus = new AIGameSession(session.Manifest, session.BusTransport);
            var dialogue = session.Manifest.Ui!.Dialogue!;
            var hp = FindFieldAddress(session.Manifest, "player", "body", "hp");
            retroArch.Charges = true;
            for (var press = 0; press < 120 && session.Wram(dialogue.Fields.State) == dialogue.States.Closed; press++)
            {
                session.SetWram(hp, 3);
                session.Place(CaveMouthX, CaveMouthY, "Up");
                PutBats(session, CaveMouthX, CaveMouthY + 72);
                session.Held.Add("select");
                session.Step(1);
                session.Held.Remove("select");
                session.Step(1);
            }

            Assert.True(session.Wram(dialogue.Fields.State) != dialogue.States.Closed, "Select opened no talk.");
            session.Step(2);
            var expected = (await AIScreen.LookAsync(bus)).View!.Around(CaveMouthX + 8, CaveMouthY + 8, 64, 64).Zoom(4).ToPng();
            var talk = await TurnOnAsync(runner, model, "Talk");
            session.Step(12);
            AssertScreenText(session, [(1, AIDialogueTop, "A cave.           ")], blank: (0, AIDialogueTop));

            // A shows the menu, which the host stages, its phrase and ESCRIBIR..., which opens the keyboard; the player types
            // and sends.
            var runtime = (await console.GameAsync())!.Runtime;
            session.Press("a", settle: 0);
            for (var frame = 0; session.Wram(dialogue.Fields.State) != dialogue.States.ChoosingOption; frame++)
            {
                Assert.True(frame < 30, "The menu did not show.");
                await runtime.ServiceStepAsync();
                session.Step(1);
            }

            session.Step(12);
            session.Press("down", settle: 4);
            session.Press("a", settle: 12);
            var covered = (await AIScreen.LookAsync(bus, pageBand: true)).View!
                .Around(CaveMouthX + 8, CaveMouthY + 8, 64, 64).Zoom(4).ToPng();
            TypeOnKeyboard(session, (0, 0), Question);
            session.Press("start", settle: 12);
            var said = await TurnOnAsync(runner, model, "Said");
            retroArch.Charges = false;
            Assert.Equal(Question, said.Prompt[^1].Text is { } text ? JsonNode.Parse(text)!["dialogue"]!["said"]!.GetValue<string>() : null);
            session.Step(12);
            AssertScreenText(session, [(1, AIDialogueTop, "The cave's mouth. ")], blank: (0, AIDialogueTop));
            session.AssertSafe();

            var stamped = lines.Lines.Select(line => (Event: line.Line["event"]!.GetValue<string>(), Kind: line.Line["kind"]?.GetValue<string>(), line.Frame)).ToList();
            var request = stamped.FindIndex(line => (line.Event, line.Kind) == ("request", "Talk"));
            var replied = stamped.FindIndex(request, line => line.Event == "reply");
            return new CaveMouthTalk(before, talk, said, expected, covered, stamped[replied].Frame - stamped[request].Frame);
        }
        finally
        {
            work.Delete(recursive: true);
        }

        // The turn that answers the player's request of that kind: the model's calls in it and its last request.
        static async Task<TalkSeen> TurnOnAsync(AutonomousGameRunner runner, StubLlmDriver model, string kind)
        {
            for (var turns = 0; turns < 8; turns++)
            {
                var calls = model.Requests.Count;
                var turn = await runner.RunTurnAsync();
                if (turn.DialoguePending && turn.Wait["dialogue"]!["reqKind"]!.GetValue<string>() == kind)
                {
                    Assert.Equal((true, false), (turn.DialogueReplied, turn.UsedFallbackDialogue));
                    var prompt = model.Requests[^1].Messages;
                    return new TalkSeen(model.Requests.Count - calls, prompt, [.. prompt[^1].Pictures.Select(picture => picture.Data)], turn.Wait["view"]?.AsObject());
                }
            }

            throw new InvalidOperationException($"No {kind} request woke the runner.");
        }
    }
}
