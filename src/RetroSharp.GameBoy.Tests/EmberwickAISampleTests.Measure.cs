namespace RetroSharp.GameBoy.Tests;

using System.Text.Json.Nodes;
using RetroSharp.AI.Measure;
using RetroSharp.AI.Runner;
using RetroSharp.AI.Runner.Tests;
using Xunit;

/// <summary>
/// The measurement of the talk that carries the view (#4476), <c>RetroSharp.AI.Measure</c>, on the sample's Game Boy ROM
/// with a scripted model in place of a real one, at two scenes of <c>samples/emberwick-ai/scenes.json</c>: one in the
/// overworld and one in the hall, behind its doors.
/// </summary>
public sealed partial class EmberwickAISampleTests
{
    // A scripted model call's time and input tokens.
    private static readonly TimeSpan CallTime = TimeSpan.FromSeconds(0.1);
    private const int CallTokens = 1000;

    // The scene holds while a model thinks (#4483). A real model's call for the wake before the talk takes seconds, and
    // the runner keeps a wait for dialogue open beside it, in which the host runs the console's frames: here that wait is
    // the test's own, five seconds of the game with nothing to wake it. The slime does not walk off the screen and the
    // bat does not hunt the hero meanwhile: Select then opens the talk at once, and its wake carries the view of the
    // scene, the hero in its picture and, in its caption's actors, the scene's foe where the scene puts it, 64 px in
    // front of him: on the player's screen, past the picture's window. The turret is the one foe that fires: its shots do not
    // make the stand a fight.
    [Theory]
    [InlineData("Slime")]
    [InlineData("Bat")]
    [InlineData("Turret")]
    public async Task A_staged_scene_holds_through_the_frames_a_wait_of_the_host_runs_and_the_talk_carries_its_foe(string name)
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-measure-");
        try
        {
            var rom = Path.Combine(work.FullName, "emberwick-ai.gb");
            await File.WriteAllBytesAsync(rom, CompiledSample.Build.Rom);
            WriteSampleCatalog(rom + RetroSharp.AI.Host.AIGameBundle.CatalogSuffix);
            var scenes = SightScenes.Load(TestRepository.File($"{SampleDirRelative}/scenes.json"));
            var scene = scenes.Scenes.Single(each => each.Name == name);
            var (dx, dy) = HeadlessGame.Direction(scene.Facing);
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            await using var game = await HeadlessGame.StartAsync(rom, http);

            await game.StageAsync(scene, scenes);
            await game.StepAsync(180);
            var idle = await game.Client.CallToolAsync("game_wait_event", new JsonObject { ["timeoutSeconds"] = 5, ["onlyDialogue"] = true });
            await game.PressAsync("select", settle: 0);
            var talk = await game.Client.CallToolAsync("game_wait_event", new JsonObject { ["timeoutSeconds"] = 5, ["onlyDialogue"] = true });

            Assert.True(game.FoeStaged);
            Assert.Equal("timeout", idle.Payload["reason"]!.GetValue<string>());
            Assert.Equal("Talk", talk.Payload["dialogue"]!["reqKind"]!.GetValue<string>());
            var view = talk.Payload["view"]!;
            var hero = view["hero"]!;
            Assert.Equal((scene.X, scene.Y, scene.Room), (hero["x"]!.GetValue<int>(), hero["y"]!.GetValue<int>(), hero["room"]!.GetValue<string>()));
            Assert.NotNull(hero["inPicture"]);
            // Lyra where the stage brings her, 24 px behind him.
            var companion = view["companion"]!;
            Assert.Equal((scene.X - (dx * 24), scene.Y - (dy * 24), scene.Room), (companion["x"]!.GetValue<int>(), companion["y"]!.GetValue<int>(), companion["room"]!.GetValue<string>()));
            var foe = Assert.Single(view["actors"]!.AsArray(), actor => actor!["name"]!.GetValue<string>() == scene.Foe!.Name)!.AsObject();
            Assert.Equal((scene.X + (dx * scene.Foe!.Ahead), scene.Y + (dy * scene.Foe.Ahead)), (foe["x"]!.GetValue<int>(), foe["y"]!.GetValue<int>()));
            Assert.False(foe.ContainsKey("inPicture"), foe.ToJsonString());
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // The overworld has two doors, the cave's and the house's (#4477): from the start the stage walks through the house's
    // to the bed, and from the house back through the overworld and the cave's doors to the bat in the hall; at each, a
    // look, at the screen the handheld's bus gives, finds Lyra in the scene's room.
    [Fact]
    public async Task A_stage_walks_through_the_doors_that_lead_to_its_room()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-measure-");
        try
        {
            var rom = Path.Combine(work.FullName, "emberwick-ai.gb");
            await File.WriteAllBytesAsync(rom, CompiledSample.Build.Rom);
            WriteSampleCatalog(rom + RetroSharp.AI.Host.AIGameBundle.CatalogSuffix);
            var scenes = SightScenes.Load(TestRepository.File($"{SampleDirRelative}/scenes.json"));
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            await using var game = await HeadlessGame.StartAsync(rom, http);

            foreach (var scene in scenes.Scenes.Where(each => each.Name is "Bed" or "Bat"))
            {
                await game.StageAsync(scene, scenes);
                var look = await game.Client.CallToolAsync("look", new JsonObject());

                // The hero in the scene's room, and Lyra, whom the companion's tool brings there, on the screen.
                Assert.Equal(
                    (scene.Room, scene.Room, "screen"),
                    (game.Room, look.Payload["companion"]!["room"]!.GetValue<string>(), look.Payload["source"]!.GetValue<string>()));
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // The scripted model looks only when the wake brings no view: with the wake's view, each request the player waits on
    // gets its answer in one call; without it, the question about the screen takes a look and the answer, two calls, and
    // the model's requests hold no picture of a wake and no view in its JSON. Its first reply to a talk offers no phrase,
    // so the box closes with no ESCRIBIR...: the player presses Select again, and the scene holds both talks. A reply
    // reaches the player in more forms than a call's text, and the measurement's text is what they read in each: the
    // first talk's is a plain text with no call, which the runner commits, and the answer with the view is two pages
    // (a real model answered a whole session so, #4492); the answer after a look is a call's text. Each call
    // takes a tenth of a second of the measurement's clock and reports its input tokens: a talk's seconds, from the press
    // to the reply shown, hold its calls' seconds, and the summary's tokens per scene are the median of each scene's calls
    // together.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_measurement_asks_at_each_scene_and_reports_the_answer_its_calls_and_looks_with_and_without_the_wake_view(bool wakeView)
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-measure-");
        try
        {
            var rom = Path.Combine(work.FullName, "emberwick-ai.gb");
            await File.WriteAllBytesAsync(rom, CompiledSample.Build.Rom);
            WriteSampleCatalog(rom + RetroSharp.AI.Host.AIGameBundle.CatalogSuffix);
            var scenes = SightScenes.Load(TestRepository.File($"{SampleDirRelative}/scenes.json"));
            scenes = scenes with { Scenes = [.. scenes.Scenes.Where(scene => scene.Name is "Tree" or "Key")] };
            var talks = 0;
            var time = new SteppedTimeProvider();
            var requests = new List<(int Pictures, bool View)>();
            var places = new List<(int X, int Y)>();
            var model = new StubLlmDriver((request, _) =>
            {
                if (Wake(request) is { } wake && wake["dialogue"]?["pending"]?.GetValue<bool>() == true)
                {
                    requests.Add((request.Messages[^1].Pictures.Count, wake.ContainsKey("view")));
                    var body = wake["state"]!["resources"]!["player"]!["body"]!;
                    places.Add((body["x"]!.GetValue<int>(), body["y"]!.GetValue<int>()));
                }

                time.Advance(CallTime);
                return Task.FromResult(Answer(request, ref talks) with { InputTokens = CallTokens });
            });
            var output = new StringWriter();

            await MeasureTool.MeasureAsync(rom, scenes, model, new RunnerOptions(), wakeView, output, time);

            var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
            Assert.Equal(["Tree", "Key"], lines.Take(2).Select(line => line["scene"]!.GetValue<string>()));
            var looks = wakeView ? 0 : 1;
            // Each exchange names the phrases its reply offered: the Tree's first talk none, each later talk its "HI".
            Assert.Equal(
                [[(1, 0, "HELLO.", ""), (1, 0, "HELLO.", "HI")], [(1, 0, "HELLO.", "HI")]],
                lines.Take(2).Select(line => line["talks"]!.AsArray().Select(talk => Exchange(talk!)).ToList()));
            foreach (var line in lines.Take(2))
            {
                Assert.True(line["right"]!.GetValue<bool>(), line.ToJsonString());
                Assert.Equal((looks + 1, looks, "A TREE AND A KEY.", ""), Exchange(line["answer"]!));
                Assert.All(line["talks"]!.AsArray().Append(line["answer"]), exchange =>
                {
                    var calls = exchange!["calls"]!.AsArray();
                    Assert.All(calls, call => Assert.Equal(CallTokens, call!["inputTokens"]!.GetValue<int>()));
                    Assert.All(calls, call => Assert.Equal(CallTime.TotalSeconds, call!["seconds"]!.GetValue<double>()));
                    // From the press to the reply shown, the model's calls of the exchange at least; each figure rounded to
                    // a hundredth of a second.
                    Assert.True(exchange["seconds"]!.GetValue<double>() + 0.005 >= calls.Count * CallTime.TotalSeconds, exchange.ToJsonString());
                });
                Assert.NotEmpty(line["wakes"]!.AsArray());
            }

            // The Tree's calls: two talks and the answer; the Key's: a talk and the answer; a look more in each answer
            // without the wake's view.
            var summary = lines[2]["summary"]!;
            Assert.Equal(("2 of 2", "0 of 0", wakeView, looks * 1.0, CallTokens * (wakeView ? 2.5 : 3.5)), (
                summary["right"]!.GetValue<string>(), summary["foeWordMatched"]!.GetValue<string>(),
                summary["wakeView"]!.GetValue<bool>(), summary["looksPerScene"]!.GetValue<double>(),
                summary["inputTokensPerSceneMedian"]!.GetValue<double>()));

            // The scripted model looks in no wake outside a talk.
            Assert.Equal(0, summary["looksOutsideTalks"]!.GetValue<int>());

            // The wakes of the player's requests, as each call got them: the runner adds to a turn's messages after a call.
            Assert.Equal(Enumerable.Repeat((wakeView ? 1 : 0, wakeView), 5), requests);

            // Each of them finds the hero where its scene stages him: the Tree's two talks and its question, the Key's talk
            // and its question. The scripted model answers at once and nothing moves him meanwhile, so this says that the
            // tool stages each scene, not that the stage holds: that is the staged scene's test above.
            var (tree, key) = (scenes.Scenes[0], scenes.Scenes[1]);
            Assert.Equal([.. Enumerable.Repeat((tree.X, tree.Y), 3), .. Enumerable.Repeat((key.X, key.Y), 2)], places);
        }
        finally
        {
            work.Delete(recursive: true);
        }

        static (int Calls, int Looks, string Text, string Options) Exchange(JsonNode exchange) =>
            (exchange["calls"]!.AsArray().Count, exchange["looks"]!.GetValue<int>(), exchange["text"]!.GetValue<string>(),
                string.Join('|', exchange["options"]!.AsArray().Select(option => option!.GetValue<string>())));

        // The wake a request answers: its last message's JSON, unless that message holds the results of the model's calls.
        static JsonObject? Wake(LlmRequest request) =>
            request.Messages[^1] is { Role: LlmMessageRole.User, Text: { } text } ? JsonNode.Parse(text)!.AsObject() : null;

        static LlmResponse Answer(LlmRequest request, ref int talks)
        {
            var wake = Wake(request);
            var dialogue = wake?["dialogue"];
            JsonObject? call = (wake, dialogue?["pending"]?.GetValue<bool>(), dialogue?["reqKind"]?.GetValue<string>()) switch
            {
                (null, _, _) => new JsonObject { ["text"] = "A TREE AND A KEY." },
                (_, true, "Talk") when talks++ == 0 => new JsonObject { ["plain"] = "HELLO." },
                (_, true, "Talk") => new JsonObject { ["text"] = "HELLO.", ["options"] = new JsonArray("HI") },
                (_, true, "Said") when !wake!.ContainsKey("view") => null,
                (_, true, "Said") => new JsonObject { ["pages"] = new JsonArray("A TREE", "AND A KEY.") },
                _ => [],
            };
            return call switch
            {
                null => new LlmResponse(null, [new LlmToolCall("look", "look", [])], "tool_use"),
                { Count: 0 } => new LlmResponse(null, [], "end_turn"),
                _ when call["plain"] is { } plain => new LlmResponse(plain.GetValue<string>(), [], "end_turn"),
                _ => new LlmResponse(null, [new LlmToolCall("reply", "dialogue_reply", call)], "tool_use"),
            };
        }
    }
}
