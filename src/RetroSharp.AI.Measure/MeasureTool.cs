namespace RetroSharp.AI.Measure;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Runner;

/// <summary>
/// <c>RetroSharp.AI.Measure</c>: the player asks the companion about what is on screen, at each scene of a game's file, and
/// a real model answers through the runner, as on a handheld (#4476). Per scene it prints one JSON line: the talk the
/// player opened with Select and the question typed after it, each with the wall time from the press to the frame the
/// box shows her reply, the model's calls (seconds, input tokens when the API reports them), the looks the model took
/// and the reply; whether the answer holds one of the scene's right words; and the turns other wakes brought (an idle
/// heartbeat, an observation). Then a summary line.
/// </summary>
public static class MeasureTool
{
    private const string LookTool = "look";

    // The talks Select opens at a scene before one offers its menu.
    private const int MaxTalks = 3;

    // The frames the hero stands at a scene's place before the runner's turn and the talk: the camera's way there.
    private const int SettleFrames = 180;

    public const string UsageText =
        """
        Usage: RetroSharp.AI.Measure --rom <rom> --scenes <file> [--wake-view on|off] --provider <name> [runner options]

          --rom <rom>            The Game Boy ROM; its game bundle is the catalog beside it, <rom>.ai-catalog.
          --scenes <file>        The scenes to ask at (samples/emberwick-ai/scenes.json).
          --wake-view <on|off>   off: the model gets each wake without its view, as before a talk carried it,
                                 and sees the screen only through look (default: on).
          The other options are retrosharp-ai-runner's (--provider, --model, --llm-timeout-secs...), but for the
          console's server, which the tool serves itself.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter errors)
    {
        string? rom = null;
        string? scenesPath = null;
        var wakeView = true;
        var runnerArgs = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            try
            {
                switch (args[i])
                {
                    case "--rom": rom = Value(); break;
                    case "--scenes": scenesPath = Value(); break;
                    case "--wake-view":
                        wakeView = Value() switch { "on" => true, "off" => false, var other => throw new ArgumentException($"--wake-view takes on or off, not '{other}'.") };
                        break;
                    case "--mcp" or "--token-file" or "--":
                        throw new ArgumentException($"{args[i]}: the tool serves the console itself.");
                    default: runnerArgs.Add(args[i]); break;
                }
            }
            catch (ArgumentException exception)
            {
                return await UsageAsync(errors, exception.Message);
            }
        }

        // The runner's options, for the endpoint the tool serves.
        var parsed = RunnerCliParser.Parse([.. runnerArgs, "--mcp", "http://127.0.0.1/consoles/handheld/mcp"]);
        if (rom is null || scenesPath is null || !parsed.IsSuccess)
        {
            return await UsageAsync(errors, parsed.Error ?? "--rom and --scenes are required.");
        }

        try
        {
            var scenes = SightScenes.Load(scenesPath);
            using var api = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            using var model = LlmDriverFactory.Create(parsed.Options!, api);
            await MeasureAsync(rom, scenes, model, parsed.Options!.RunnerOptions(), wakeView, output);
            return 0;
        }
        catch (MeasureException exception)
        {
            return await FailAsync(errors, exception.Message);
        }
        catch (RunnerConfigurationException exception)
        {
            return await FailAsync(errors, exception.Message);
        }
        catch (IOException exception)
        {
            return await FailAsync(errors, exception.Message);
        }
        catch (InvalidDataException exception)
        {
            return await FailAsync(errors, exception.Message);
        }
        catch (System.Text.Json.JsonException exception)
        {
            return await FailAsync(errors, $"{scenesPath}: {exception.Message}");
        }
    }

    private static async Task<int> FailAsync(TextWriter errors, string error)
    {
        await errors.WriteLineAsync($"Error: {error}");
        return 1;
    }

    /// <summary>
    /// Asks at each scene with <paramref name="model"/> as the runner's driver, and prints a JSON line per scene and the
    /// summary. With <paramref name="wakeView"/> off, the runner's waits come with no view (<see cref="WithoutWakeView"/>).
    /// The seconds it reports are <paramref name="time"/>'s (the system's by default).
    /// </summary>
    public static async Task MeasureAsync(
        string rom, SightScenes scenes, ILlmDriver model, RunnerOptions options, bool wakeView, TextWriter output, TimeProvider? time = null)
    {
        using var mcp = new HttpClient(wakeView ? new HttpClientHandler() : new WithoutWakeView(new HttpClientHandler())) { Timeout = Timeout.InfiniteTimeSpan };
        var driver = new MeasuredDriver(model, time ?? TimeProvider.System);
        await using var game = await HeadlessGame.StartAsync(rom, mcp);
        var runner = await AutonomousGameRunner.OpenAsync(game.Client, driver, options)
            ?? throw new MeasureException("The console serves no game.");
        var measured = new List<JsonObject>();
        foreach (var scene in scenes.Scenes)
        {
            var line = await AskAsync(game, runner, driver, scenes, scene);
            measured.Add(line);
            await output.WriteLineAsync(line.ToJsonString());
        }

        await output.WriteLineAsync(new JsonObject { ["summary"] = Summary(measured, driver, wakeView) }.ToJsonString());
    }

    private static async Task<int> UsageAsync(TextWriter errors, string error)
    {
        await errors.WriteLineAsync($"Error: {error}");
        await errors.WriteLineAsync(UsageText);
        return 2;
    }

    // One scene, staged from the hero's first frame at its place to the box closed: the hero there with the companion
    // behind him in his room, a turn of whatever wakes the runner, the talk Select opens, the question typed on the
    // keyboard, and the box closed.
    private static async Task<JsonObject> AskAsync(HeadlessGame game, AutonomousGameRunner runner, MeasuredDriver driver, SightScenes scenes, SightScene scene)
    {
        await game.StageAsync(scene, scenes);
        await game.StepAsync(SettleFrames);
        if (!game.FoeStaged)
        {
            throw new MeasureException($"{scene.Name}: no live {scene.Foe!.Name} in {scene.Room} near the hero.");
        }

        var wakes = new JsonArray();
        wakes.Add(Wake(await TurnAsync(runner, driver)));

        // Select, again while the talk stays closed; the reply's pages to its menu. A reply with no phrases closes on its last page, with no ESCRIBIR...: the player talks again.
        var talks = new JsonArray();
        while (true)
        {
            if (talks.Count == MaxTalks)
            {
                throw new MeasureException($"{scene.Name}: none of {MaxTalks} replies to Select offered a menu.");
            }

            var pressed = driver.Time.GetTimestamp();
            for (var press = 0; game.DialogueState == game.Dialogue.Closed; press++)
            {
                if (press == 60)
                {
                    throw new MeasureException($"{scene.Name}: Select opened no talk.");
                }

                pressed = driver.Time.GetTimestamp();
                await game.PressAsync("select", settle: 0);
            }

            var talk = await AnswerAsync(game, runner, driver, "Talk", wakes);
            talks.Add(talk.Json(driver.Time.GetElapsedTime(pressed).TotalSeconds));
            for (var press = 0; game.DialogueState != game.Dialogue.ChoosingOption && game.DialogueState != game.Dialogue.Closed; press++)
            {
                if (press == 12)
                {
                    throw new MeasureException($"{scene.Name}: the reply's pages led to no menu.");
                }

                await game.PressAsync("a", settle: 12);
            }

            if (game.DialogueState == game.Dialogue.ChoosingOption)
            {
                break;
            }
        }

        // ESCRIBIR..., the menu's last item, one up from its first, and the question.
        await game.StepAsync(12);
        await game.PressAsync("up", settle: 4);
        await game.PressAsync("a", settle: 12);
        if (game.DialogueState != game.Dialogue.Typing)
        {
            throw new MeasureException($"{scene.Name}: ESCRIBIR... opened no keyboard.");
        }

        var question = scene.Question ?? scenes.Question;
        await game.TypeAsync(question);
        var sent = driver.Time.GetTimestamp();
        await game.PressAsync("start", settle: 0);
        var answer = await AnswerAsync(game, runner, driver, "Said", wakes);
        var answerSeconds = driver.Time.GetElapsedTime(sent).TotalSeconds;

        for (var press = 0; game.DialogueState != game.Dialogue.Closed; press++)
        {
            if (press == 12)
            {
                throw new MeasureException($"{scene.Name}: B did not close the box.");
            }

            await game.PressAsync("b", settle: 4);
        }

        var text = answer.Text;
        return new JsonObject
        {
            ["scene"] = scene.Name,
            ["question"] = question,
            ["right"] = scene.Right.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)),
            ["foe"] = scene.Foe?.Name,
            ["talks"] = talks,
            ["answer"] = answer.Json(answerSeconds),
            ["wakes"] = wakes,
        };
    }

    // The turns until the one that answers the player's request of that kind, and the frame its reply shows in; the
    // turns before it, woken by something else, go to the scene's wakes.
    private static async Task<Turn> AnswerAsync(HeadlessGame game, AutonomousGameRunner runner, MeasuredDriver driver, string kind, JsonArray wakes)
    {
        for (var turns = 0; turns < 8; turns++)
        {
            var turn = await TurnAsync(runner, driver);
            if (turn.Result.DialoguePending && turn.Result.Wait["dialogue"]?["reqKind"]?.GetValue<string>() == kind)
            {
                if (!await game.StepUntilAsync(60, game.Dialogue.ShowingPage, game.Dialogue.ChoosingOption))
                {
                    throw new MeasureException($"The {kind}'s reply did not show.");
                }

                return turn;
            }

            wakes.Add(Wake(turn));
        }

        throw new MeasureException($"No {kind} request woke the runner in 8 turns.");
    }

    private static async Task<Turn> TurnAsync(AutonomousGameRunner runner, MeasuredDriver driver)
    {
        var before = driver.Calls.Count;
        var result = await runner.RunTurnAsync();
        return new Turn(result, [.. driver.Calls.Skip(before)]);
    }

    private static JsonObject Wake(Turn turn) => new()
    {
        ["reason"] = turn.Result.Reason,
        ["calls"] = turn.Calls.Count,
        ["looks"] = turn.Looks,
    };

    private static JsonObject Summary(IReadOnlyList<JsonObject> scenes, MeasuredDriver driver, bool wakeView)
    {
        // A scene's exchanges: its talks and the answer to its question, a talk with Lyra from Select to the box closed.
        IEnumerable<JsonNode> Exchanges(JsonObject scene) => scene["talks"]!.AsArray().Append(scene["answer"]).OfType<JsonNode>();
        var talks = scenes.SelectMany(scene => scene["talks"]!.AsArray()).OfType<JsonNode>().ToList();
        var answers = scenes.Select(scene => scene["answer"]!).ToList();
        var talkLooks = scenes.SelectMany(Exchanges).Sum(exchange => exchange["looks"]!.GetValue<int>());
        var talkTokens = scenes
            .Select(scene => Exchanges(scene).SelectMany(exchange => exchange["calls"]!.AsArray()).Select(call => call!["inputTokens"]?.GetValue<int>()).ToList())
            .Where(tokens => tokens.All(count => count is not null))
            .Select(tokens => (double)tokens.Sum(count => count!.Value))
            .ToList();
        var asked = scenes.Where(scene => scene["foe"] is null).ToList();
        var foes = scenes.Where(scene => scene["foe"] is not null).ToList();
        return new JsonObject
        {
            ["provider"] = driver.ProviderName,
            ["model"] = driver.Model,
            ["wakeView"] = wakeView,
            ["right"] = $"{asked.Count(scene => scene["right"]!.GetValue<bool>())} of {asked.Count}",
            ["foeWordMatched"] = $"{foes.Count(scene => scene["right"]!.GetValue<bool>())} of {foes.Count}",
            ["selectToReplyMedian"] = Median(talks.Select(talk => talk["seconds"]!.GetValue<double>())),
            ["startToAnswerMedian"] = Median(answers.Select(answer => answer["seconds"]!.GetValue<double>())),
            ["modelCallMedian"] = Median(driver.Calls.Select(call => call.Seconds)),
            ["inputTokensPerSceneMedian"] = talkTokens.Count == 0 ? null : Median(talkTokens),
            ["looksPerScene"] = Math.Round((double)talkLooks / scenes.Count, 2),
            ["looksOutsideTalks"] = scenes.SelectMany(scene => scene["wakes"]!.AsArray()).Sum(wake => wake!["looks"]!.GetValue<int>()),
        };
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0
            ? 0
            : Math.Round(sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[(sorted.Count / 2) - 1] + sorted[sorted.Count / 2]) / 2, 2);
    }

    // A turn of the runner and the model calls it made.
    private sealed record Turn(RunnerTurnResult Result, IReadOnlyList<MeasuredCall> Calls)
    {
        public int Looks => Result.ToolExecutions.Count(execution => execution.ToolName == LookTool);

        // What the player read: the fallback, or the reply's text or its pages one after another; nothing in a reply of
        // phrases alone, whose phrases are its options.
        public string Text => Result switch
        {
            { UsedFallbackDialogue: true } => "(fallback)",
            { Reply: { } reply } when reply["pages"] is JsonArray { Count: > 0 } pages => string.Join(' ', pages.Select(page => page!.GetValue<string>())),
            { Reply: { } reply } => reply["text"]?.GetValue<string>() ?? string.Empty,
            _ => string.Empty,
        };

        public JsonObject Json(double seconds) => new()
        {
            ["seconds"] = Math.Round(seconds, 2),
            ["calls"] = new JsonArray([.. Calls.Select(call => (JsonNode)new JsonObject { ["seconds"] = Math.Round(call.Seconds, 2), ["inputTokens"] = call.InputTokens })]),
            ["looks"] = Looks,
            ["text"] = Text,
            ["options"] = new JsonArray([.. (Result.Reply?["options"] as JsonArray ?? []).Select(option => JsonValue.Create(option?.GetValue<string>()))]),
            ["actors"] = new JsonArray([.. (Result.Wait["view"]?["actors"] as JsonArray ?? []).Select(actor => JsonValue.Create(actor?["name"]?.GetValue<string>()))]),
        };
    }
}
