namespace RetroSharp.AI.Host;

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Executes catalogued <see cref="AIToolDescriptor"/> invocations (actor actions, dialogue reply/preload,
/// HUD barks, and episodic memory updates) against an <see cref="AIHostRuntime"/>, producing structured
/// JSON payloads the MCP server returns to its clients.
/// </summary>
public static class AIToolExecutor
{
    /// <summary>
    /// Runs one tool call of the client whose place in the game is <paramref name="client"/>. <paramref name="findTool"/>
    /// is the caller's catalog lookup, through which the move of a prepared answer names one of the caller's actor tools.
    /// A call that answers a moment that is over changes nothing and reports status <c>over</c>, whoever the client is: a
    /// bark, a talk the companion starts or an actor action when the wake the client received last
    /// (<see cref="AIEventCursor.LastWake"/>) was an observation and none of its observations holds any more, and a reply
    /// when no request waits for one. The memory's tools and <c>look</c> always run; a look's outcome carries its picture.
    /// </summary>
    public static async Task<AIToolOutcome> ExecuteAsync(
        AIHostRuntime runtime,
        AIEventCursor client,
        AIToolDescriptor descriptor,
        JsonObject arguments,
        Func<string, AIToolDescriptor?> findTool,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(findTool);

        // A command to a game that is not running would wait for an answer that never comes, or land in a frame the
        // player no longer sees; the memory is the host's and stays open, and a look writes nothing.
        if (descriptor.Kind is not (AIToolKind.MemoryAdd or AIToolKind.MemoryOpinion or AIToolKind.MemoryClear or AIToolKind.Look) && runtime.Session.TickFrozen)
        {
            throw new AIGameNotRunningException(string.Create(
                CultureInfo.InvariantCulture,
                $"The game is not running: its tick has not moved for {runtime.Session.Options.FrozenTickTimeout.TotalSeconds} s, as in a crashed or paused emulator. game_wait_event reports state.running again once it runs."));
        }

        // The model answers seconds after the observation that woke its client: once none of the wake's observations
        // holds, the player has moved on, and a bark, a talk or a move would react to what is over.
        if (descriptor.Kind is AIToolKind.ActorAction or AIToolKind.DialoguePreload or AIToolKind.HudBark
            && client.LastWake is { Reason: AIWaitEventResult.Observation } wake
            && !wake.SyntheticEvents.Any(runtime.Holds))
        {
            return new AIToolOutcome(Over("None of the observations of your last game_wait_event holds any more: the player has moved on. Wait for the next event."), IsError: false);
        }

        if (descriptor.Kind == AIToolKind.Look)
        {
            var look = await runtime.LookAsync(ReadLookRequest(arguments), cancellationToken).ConfigureAwait(false);
            return new AIToolOutcome(BuildLookJson(look), IsError: false, look.Picture?.ToPng());
        }

        return new AIToolOutcome(
            await (descriptor.Kind switch
            {
                AIToolKind.ActorAction => ExecuteActorActionAsync(runtime, descriptor, arguments, cancellationToken),
                AIToolKind.DialogueReply => ExecuteDialogueReplyAsync(runtime, arguments, findTool, cancellationToken),
                AIToolKind.DialoguePreload => ExecuteDialoguePreloadAsync(runtime, arguments, findTool, cancellationToken),
                AIToolKind.HudBark => ExecuteHudBarkAsync(runtime, arguments, cancellationToken),
                AIToolKind.MemoryAdd => Task.FromResult(ExecuteMemoryAdd(runtime, arguments)),
                AIToolKind.MemoryOpinion => Task.FromResult(ExecuteMemoryOpinion(runtime, arguments)),
                AIToolKind.MemoryClear => Task.FromResult(ExecuteMemoryClear(runtime, arguments)),
                _ => throw new AIConfigurationException($"Tool kind '{descriptor.Kind}' is not executable via AIToolExecutor."),
            }).ConfigureAwait(false),
            IsError: false);
    }

    /// <summary>
    /// Runs one tool call and returns its outcome, or, when the call fails in a way the model can read and correct
    /// (an <see cref="AIHostException"/> or an <see cref="ArgumentException"/>), an <c>{error, kind}</c> payload
    /// marked as a tool error. Every host that offers tools to a model reports tool errors through it.
    /// </summary>
    public static async Task<AIToolOutcome> InvokeAsync(Func<Task<AIToolOutcome>> call)
    {
        ArgumentNullException.ThrowIfNull(call);

        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (AIHostException ex)
        {
            return ToolError(ex.Message, ex.GetType().Name);
        }
        catch (ArgumentException ex)
        {
            return ToolError(ex.Message, nameof(ArgumentException));
        }
    }

    // The result of a call that answers a moment that is over: it changed nothing.
    private static JsonObject Over(string reason) => new() { ["status"] = "over", ["reason"] = reason };

    private static AIToolOutcome ToolError(string message, string kind) =>
        new(new JsonObject { ["error"] = message, ["kind"] = kind }, IsError: true);

    public static JsonObject BuildWaitResultJson(AIHostRuntime runtime, AIWaitEventResult result)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(result);

        var eventsArray = new JsonArray([.. result.Events.Select(BuildGameEventJson)]);
        var syntheticArray = new JsonArray([.. result.SyntheticEvents.Select(syn => BuildSyntheticJson(runtime, syn))]);

        var root = new JsonObject
        {
            ["reason"] = result.Reason,
            ["game"] = result.Game,
            ["events"] = eventsArray,
            ["droppedEventCount"] = result.DroppedEventCount,
            ["syntheticEvents"] = syntheticArray,
            ["state"] = new JsonObject
            {
                ["running"] = result.Running,
                ["tick"] = (int)result.Mailbox.Tick,
                ["resources"] = result.State.ToJsonNode(),
            },
        };

        if (runtime.Manifest.Ui?.Dialogue is { } dialogueUi && result.Dialogue is { } dlg)
        {
            var dlgObj = BuildDialogueJson(dialogueUi, dlg, runtime.Session.HasPendingDialoguePreload);
            dlgObj["pending"] = result.DialoguePending;
            root["dialogue"] = dlgObj;
        }

        // The talk's view: its caption, as look's; its picture goes beside the JSON.
        if (result.View is { } view)
        {
            root["view"] = BuildLookJson(view);
        }

        return root;
    }

    /// <summary>A drained ROM event as a client reads it, with the game it happened in.</summary>
    public static JsonObject BuildGameEventJson(AIRecordedGameEvent recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        var ev = recorded.Event;
        return new JsonObject
        {
            ["sequence"] = (int)ev.Sequence,
            ["eventId"] = (int)ev.EventId,
            ["name"] = ev.Name,
            ["arg0"] = (int)ev.Arg0,
            ["arg1"] = (int)ev.Arg1,
            ["game"] = recorded.Game,
        };
    }

    /// <summary>
    /// A synthetic event as a client reads it; an observation also says whether it still <c>holds</c> and its
    /// <c>ageSeconds</c>, how long ago it was made.
    /// </summary>
    public static JsonObject BuildSyntheticJson(AIHostRuntime runtime, AISyntheticEvent syn)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(syn);

        var synthetic = new JsonObject
        {
            ["name"] = syn.Name,
            ["reason"] = syn.Reason,
        };
        if (syn.Terrain.Count > 0)
        {
            synthetic["terrain"] = new JsonArray(syn.Terrain.Select(terrain => (JsonNode?)terrain).ToArray());
        }

        if (syn.Ahead.Count > 0)
        {
            synthetic["ahead"] = new JsonArray(syn.Ahead.Select(terrain => (JsonNode?)terrain).ToArray());
        }

        if (syn.Thing is not null)
        {
            synthetic["thing"] = syn.Thing;
        }

        if (syn.ObservedAt is not null)
        {
            synthetic["holds"] = runtime.Holds(syn);
            synthetic["ageSeconds"] = Math.Round(runtime.Age(syn).TotalSeconds, 1);
        }

        return synthetic;
    }

    public static JsonObject BuildDialogueJson(AIDialogueUiManifest dialogueUi, AIDialogueSnapshot dlg, bool hasPendingPreload) =>
        new()
        {
            ["state"] = dlg.State,
            ["reqSeq"] = (int)dlg.ReqSeq,
            ["reqKind"] = dlg.ReqKind,
            ["reqArg"] = (int)dlg.ReqArg,
            ["said"] = dlg.Said,
            ["respSeq"] = (int)dlg.RespSeq,
            ["proactiveSeq"] = (int)dlg.ProactiveSeq,
            ["ackProactiveSeq"] = (int)dlg.AckProactiveSeq,
            ["proactiveResult"] = dlg.ProactiveResult,
            ["viewKind"] = dlg.ViewKind,
            ["pageIndex"] = (int)dlg.PageIndex,
            ["pageCount"] = (int)dlg.PageCount,
            ["optionCount"] = (int)dlg.OptionCount,
            ["hasPendingRequest"] = AIGameSession.IsPendingAIDialogueRequest(dialogueUi, dlg),
            ["hasPendingPreload"] = hasPendingPreload,
        };

    public static string MapCommandStatus(AICommandStatus status) => status switch
    {
        AICommandStatus.Applied => "applied",
        AICommandStatus.Held => "held",
        AICommandStatus.RejectedInvalid => "rejected_invalid",
        AICommandStatus.Timeout => "timeout",
        AICommandStatus.AbortedByResync => "aborted_by_resync",
        AICommandStatus.PendingCommandInFlight => "pending_command_in_flight",
        AICommandStatus.None => "none",
        _ => "unknown",
    };

    public static string MapBarkStatus(AIBarkStatus status) => status switch
    {
        AIBarkStatus.Shown => "shown",
        AIBarkStatus.Held => "held",
        _ => "rejected_busy",
    };

    public static void RejectUnknownArguments(JsonObject arguments, string[] allowed)
    {
        foreach (var key in arguments.Select(kv => kv.Key))
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Unknown parameter '{key}'.");
            }
        }
    }

    public static string ReadRequiredString(JsonObject arguments, string name)
    {
        var value = ReadOptionalString(arguments, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Missing required string parameter '{name}'.");
        }

        return value;
    }

    public static string? ReadOptionalString(JsonObject arguments, string name)
    {
        if (!arguments.TryGetPropertyValue(name, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue val && val.TryGetValue<string>(out var text))
        {
            return text;
        }

        throw new ArgumentException($"Parameter '{name}' must be a string.");
    }

    /// <summary>
    /// The optional array argument <paramref name="name"/>, each element a <typeparamref name="T"/>, which
    /// <paramref name="kind"/> names in the error that refuses another (a string, an integer).
    /// </summary>
    public static IReadOnlyList<T>? ReadOptionalArray<T>(JsonObject arguments, string name, string kind)
    {
        if (!arguments.TryGetPropertyValue(name, out var node) || node is null)
        {
            return null;
        }

        if (node is not JsonArray arr)
        {
            throw new ArgumentException($"Parameter '{name}' must be an array, each element {kind}.");
        }

        return [.. arr.Select(item => item is JsonValue val && val.TryGetValue<T>(out var element)
            ? element
            : throw new ArgumentException($"Every element of '{name}' must be {kind}."))];
    }

    public static int ReadRequiredInt(JsonObject arguments, string name)
    {
        if (arguments.TryGetPropertyValue(name, out var node) && node is JsonValue val && val.TryGetValue<int>(out var number))
        {
            return number;
        }

        throw new ArgumentException($"Missing required integer parameter '{name}'.");
    }

    /// <summary>A memory note as every host shows it to a model: when, what, the game it is about, a lasting memory's id, and its tag.</summary>
    public static JsonObject BuildMemoryEntryJson(EpisodicMemoryEntry entry)
    {
        var json = new JsonObject
        {
            ["timestamp"] = entry.Timestamp,
            ["note"] = entry.Note,
            ["game"] = entry.Game,
        };
        if (entry.Id is { } id)
        {
            json["id"] = id;
        }

        if (entry.Tag is not null)
        {
            json["tag"] = entry.Tag;
        }

        return json;
    }

    public static double? ReadOptionalDouble(JsonObject arguments, string name)
    {
        if (!arguments.TryGetPropertyValue(name, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue val)
        {
            if (val.TryGetValue<double>(out var d))
            {
                return d;
            }

            if (val.TryGetValue<long>(out var l))
            {
                return l;
            }
        }

        throw new ArgumentException($"Parameter '{name}' must be a number.");
    }

    public static bool? ReadOptionalBool(JsonObject arguments, string name)
    {
        if (!arguments.TryGetPropertyValue(name, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue val && val.TryGetValue<bool>(out var flag))
        {
            return flag;
        }

        throw new ArgumentException($"Parameter '{name}' must be a boolean.");
    }

    /// <summary>
    /// A look's caption as JSON: the form (<c>picture</c>), and either <c>missing</c>, why there is no picture, or where
    /// it comes from (<c>source</c>: <c>screen</c>, the console's, or <c>map</c>, the scene's map drawn with its art,
    /// which shows no sprite), the scene it shows (<c>room</c>), the part of it it shows (<c>area</c>, in the room's
    /// pixels) and its <c>scale</c>; the <c>hero</c> and the
    /// <c>companion</c>, each with <c>inPicture</c> when the picture shows it; <c>actors</c>, when the game places live
    /// ones, each with its name, resource, slot, position and <c>inPicture</c>; <c>ahead</c>, the map cell in front of the
    /// hero, with its <c>classes</c> when any names it and its box (<c>inPicture</c>) when the picture shows it; and, with a
    /// picture, the
    /// <c>terrain</c> in it, each class with the boxes it lies in, in the picture's pixels.
    /// </summary>
    public static JsonObject BuildLookJson(AILook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        static JsonObject Actor(AILookActor actor)
        {
            var json = new JsonObject { ["x"] = actor.X, ["y"] = actor.Y, ["room"] = actor.Room };
            if (actor.Facing is { } facing)
            {
                json["facing"] = facing;
            }

            if (actor.InPicture is { } at)
            {
                json["inPicture"] = new JsonObject { ["x"] = at.X, ["y"] = at.Y };
            }

            return json;
        }

        // A box of the picture, in its pixels.
        static JsonObject Box(int x, int y, int width, int height) => new() { ["x"] = x, ["y"] = y, ["width"] = width, ["height"] = height };

        var json = new JsonObject { ["picture"] = look.Form.ToString().ToLowerInvariant() };
        if (look.Picture is { } picture)
        {
            json["source"] = look.Source.ToString().ToLowerInvariant();
            json["room"] = look.Room;
            json["area"] = new JsonObject
            {
                ["x"] = picture.WorldX,
                ["y"] = picture.WorldY,
                ["width"] = picture.Width / picture.Scale,
                ["height"] = picture.Height / picture.Scale,
            };
            json["scale"] = picture.Scale;
        }
        else
        {
            json["missing"] = look.Missing;
        }

        json["hero"] = Actor(look.Hero);
        if (look.Companion is { } companion)
        {
            json["companion"] = Actor(companion);
        }

        // No list where the game places no live actor: an empty one would read as no sprite on screen, where one the game
        // does not place may show.
        if (look.Actors.Count != 0)
        {
            json["actors"] = new JsonArray([.. look.Actors.Select(actor =>
            {
                var entry = new JsonObject { ["name"] = actor.Name, ["resource"] = actor.Resource };
                if (actor.Slot is { } slot)
                {
                    entry["slot"] = slot;
                }

                entry["x"] = actor.X;
                entry["y"] = actor.Y;
                if (actor.InPicture is { } at)
                {
                    entry["inPicture"] = new JsonObject { ["x"] = at.X, ["y"] = at.Y };
                }

                return (JsonNode?)entry;
            })]);
        }

        // The cell in front of the hero: its classes, left out when none names it, since an empty list would read as nothing
        // in front of him where a sprite, or a class a step further, may stand; and its box, where the picture shows it.
        if (look.Ahead is { } ahead && (ahead.Classes.Count != 0 || ahead.InPicture is not null))
        {
            var entry = new JsonObject();
            if (ahead.Classes.Count != 0)
            {
                entry["classes"] = ToJsonStringArray(ahead.Classes);
            }

            if (ahead.InPicture is { } box)
            {
                entry["inPicture"] = Box(box.X, box.Y, box.Width, box.Height);
            }

            json["ahead"] = entry;
        }

        if (look.Picture is not null)
        {
            json["terrain"] = new JsonArray([.. look.Terrain.GroupBy(box => box.Class, StringComparer.Ordinal).Select(boxes => (JsonNode?)new JsonObject
            {
                ["class"] = boxes.Key,
                ["inPicture"] = new JsonArray([.. boxes.Select(box => (JsonNode?)Box(box.X, box.Y, box.Width, box.Height))]),
            })]);
        }

        return json;
    }

    // The look a call's arguments ask for: `view` (screen, the default; around; closeup) and, but for the whole screen,
    // its point: `of` (hero, the default; companion) or a position, `x` and `y`.
    private static AILookRequest ReadLookRequest(JsonObject arguments)
    {
        RejectUnknownArguments(arguments, ["view", "of", "x", "y"]);
        var form = ReadOptionalString(arguments, "view") switch
        {
            null or "screen" => AILookForm.Screen,
            "around" => AILookForm.Around,
            "closeup" => AILookForm.Closeup,
            var other => throw new ArgumentException($"Parameter 'view' is 'screen', 'around' or 'closeup', not '{other}'."),
        };
        var of = ReadOptionalString(arguments, "of");
        var (hasX, hasY) = (arguments.ContainsKey("x"), arguments.ContainsKey("y"));
        if (hasX != hasY)
        {
            throw new ArgumentException("Parameters 'x' and 'y' go together: they are a position of the hero's room.");
        }

        if (form == AILookForm.Screen && (of is not null || hasX))
        {
            throw new ArgumentException("The whole screen is around no point: give 'of', or 'x' and 'y', to view 'around' or 'closeup'.");
        }

        if (of is not null && hasX)
        {
            throw new ArgumentException("Give the point as 'of' or as 'x' and 'y', not both.");
        }

        return hasX
            ? new AILookRequest(form, AILookCentre.Position, ReadRequiredInt(arguments, "x"), ReadRequiredInt(arguments, "y"))
            : new AILookRequest(form, of switch
            {
                null or "hero" => AILookCentre.Hero,
                "companion" => AILookCentre.Companion,
                _ => throw new ArgumentException($"Parameter 'of' is 'hero' or 'companion', not '{of}'."),
            });
    }

    private static async Task<JsonObject> ExecuteActorActionAsync(
        AIHostRuntime runtime,
        AIToolDescriptor descriptor,
        JsonObject arguments,
        CancellationToken cancellationToken)
    {
        var action = descriptor.Action!;
        var actor = descriptor.Actor!;
        var result = await runtime.Session.ExecuteActionAsync(action.ActionId, ToActionArguments(arguments), cancellationToken).ConfigureAwait(false);

        return new JsonObject
        {
            ["status"] = MapCommandStatus(result.Status),
            ["action"] = $"{actor.Name}.{action.Name}",
            ["actionId"] = (int)action.ActionId,
            ["commandSeq"] = (int)result.CommandSeq,
            ["rawResultCode"] = (int)result.RawResultCode,
            ["resynced"] = result.Resynced,
        };
    }

    private static Dictionary<string, object?> ToActionArguments(JsonObject arguments)
    {
        var converted = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in arguments)
        {
            converted[prop.Key] = prop.Value is null
                ? null
                : JsonSerializer.SerializeToElement(prop.Value);
        }

        return converted;
    }

    private static async Task<JsonObject> ExecuteDialogueReplyAsync(
        AIHostRuntime runtime,
        JsonObject arguments,
        Func<string, AIToolDescriptor?> findTool,
        CancellationToken cancellationToken)
    {
        var (text, pages, options, answers) = ReadDialogueArguments(arguments, findTool);
        var reply = await runtime.Session.ReplyDialogueAsync(text, pages, options, answers, cancellationToken).ConfigureAwait(false);
        if (reply.NotRequested)
        {
            return Over("The game asks for no reply: wait for a Talk or Said request with game_wait_event. To speak first, use dialogue_preload while the dialogue is closed.");
        }

        return new JsonObject
        {
            ["status"] = "replied",
            ["commitSeq"] = (int)reply.CommitSeq,
            ["pageCount"] = reply.PageCount,
            ["optionCount"] = reply.OptionCount,
            ["options"] = ToJsonStringArray(reply.Options),
        };
    }

    private static async Task<JsonObject> ExecuteDialoguePreloadAsync(
        AIHostRuntime runtime,
        JsonObject arguments,
        Func<string, AIToolDescriptor?> findTool,
        CancellationToken cancellationToken)
    {
        var (text, pages, options, answers) = ReadDialogueArguments(arguments, findTool);
        var preloaded = await runtime.Session.PreloadDialogueAsync(text, pages, options, answers, cancellationToken).ConfigureAwait(false);
        if (preloaded.RejectedBusy)
        {
            return new JsonObject
            {
                ["status"] = "rejected_busy",
                ["reason"] = "Dialogue modal is currently active.",
            };
        }

        return new JsonObject
        {
            ["status"] = "preloaded",
            ["commitSeq"] = (int)preloaded.CommitSeq,
            ["pageCount"] = preloaded.PageCount,
            ["optionCount"] = preloaded.OptionCount,
            ["options"] = ToJsonStringArray(preloaded.Options),
        };
    }

    private static async Task<JsonObject> ExecuteHudBarkAsync(
        AIHostRuntime runtime,
        JsonObject arguments,
        CancellationToken cancellationToken)
    {
        RejectUnknownArguments(arguments, ["text"]);
        var text = ReadRequiredString(arguments, "text");
        var bark = await runtime.Session.ShowBarkAsync(text, cancellationToken).ConfigureAwait(false);
        var status = MapBarkStatus(bark.Status);
        return bark.Status switch
        {
            AIBarkStatus.RejectedBusy => new JsonObject { ["status"] = status, ["reason"] = "The last bark has not shown yet or still shows." },
            AIBarkStatus.Held => new JsonObject
            {
                ["status"] = status,
                ["text"] = bark.Text,
                ["reason"] = "The game is not in play: the bark shows once it is free.",
            },
            _ => new JsonObject { ["status"] = status, ["text"] = bark.Text },
        };
    }

    private static JsonObject ExecuteMemoryAdd(AIHostRuntime runtime, JsonObject arguments)
    {
        RejectUnknownArguments(arguments, ["note", "game", "tag", "lasting", "replaces"]);
        var note = ReadRequiredString(arguments, "note");
        var game = ReadRequiredInt(arguments, "game");
        var tag = ReadOptionalString(arguments, "tag");
        var lasting = ReadOptionalBool(arguments, "lasting") ?? false;
        var replaces = ReadOptionalArray<int>(arguments, "replaces", "an integer");
        var entry = runtime.MemoryStore.Add(note, game, tag, lasting, replaces);

        return new JsonObject
        {
            ["status"] = "added",
            ["entry"] = BuildMemoryEntryJson(entry),
            ["count"] = runtime.MemoryStore.List().Count,
            ["lastingCount"] = runtime.MemoryStore.ListLasting().Count,
        };
    }

    private static JsonObject ExecuteMemoryOpinion(AIHostRuntime runtime, JsonObject arguments)
    {
        RejectUnknownArguments(arguments, ["opinion", "game"]);
        var opinion = ReadRequiredString(arguments, "opinion");
        var game = ReadRequiredInt(arguments, "game");
        return new JsonObject { ["status"] = "set", ["opinion"] = runtime.MemoryStore.SetOpinion(opinion, game), ["game"] = game };
    }

    private static JsonObject ExecuteMemoryClear(AIHostRuntime runtime, JsonObject arguments)
    {
        RejectUnknownArguments(arguments, ["includeArchives"]);
        var includeArchives = ReadOptionalBool(arguments, "includeArchives") ?? false;
        runtime.MemoryStore.Clear(includeArchives);

        return new JsonObject
        {
            ["status"] = "cleared",
            ["includeArchives"] = includeArchives,
        };
    }

    private static (string Text, IReadOnlyList<string>? Pages, IReadOnlyList<string>? Options, IReadOnlyList<AIDialogueAnswer>? Answers) ReadDialogueArguments(
        JsonObject arguments,
        Func<string, AIToolDescriptor?> findTool)
    {
        RejectUnknownArguments(arguments, ["text", "pages", "options", "answers"]);
        var (text, pages, options) = ReadDialogueText(arguments, "the reply");
        if (!arguments.TryGetPropertyValue("answers", out var answersNode) || answersNode is null)
        {
            return (text, pages, options, null);
        }

        if (answersNode is not JsonArray answersArray)
        {
            throw new ArgumentException("Parameter 'answers' must be an array of objects.");
        }

        var answers = new List<AIDialogueAnswer>(answersArray.Count);
        foreach (var item in answersArray)
        {
            if (item is not JsonObject answer)
            {
                throw new ArgumentException("Every element of 'answers' must be an object.");
            }

            RejectUnknownArguments(answer, ["text", "pages", "options", "move"]);
            var (answerText, answerPages, answerOptions) = ReadDialogueText(answer, "an answer");
            answers.Add(new AIDialogueAnswer(answerText, answerPages, answerOptions, ReadAnswerMove(answer, findTool)));
        }

        return (text, pages, options, answers);
    }

    // A reply's or an answer's text: its text or pages, or, with neither, its phrases alone, which show at once.
    private static (string Text, IReadOnlyList<string>? Pages, IReadOnlyList<string>? Options) ReadDialogueText(JsonObject arguments, string what)
    {
        var text = ReadOptionalString(arguments, "text");
        var pages = ReadOptionalArray<string>(arguments, "pages", "a string");
        var options = ReadOptionalArray<string>(arguments, "options", "a string");

        if (string.IsNullOrWhiteSpace(text) && (pages is null || pages.Count == 0) && (options is null || options.Count == 0))
        {
            throw new ArgumentException($"{char.ToUpperInvariant(what[0])}{what[1..]} needs 'text', a non-empty 'pages' array or 'options'.");
        }

        return (text ?? string.Empty, pages, options);
    }

    // The move an answer carries: one of the caller's actor tools and its arguments.
    private static AIDialogueMove? ReadAnswerMove(JsonObject answer, Func<string, AIToolDescriptor?> findTool)
    {
        if (!answer.TryGetPropertyValue("move", out var moveNode) || moveNode is null)
        {
            return null;
        }

        if (moveNode is not JsonObject move)
        {
            throw new ArgumentException("An answer's 'move' must be an object with 'tool' and 'arguments'.");
        }

        RejectUnknownArguments(move, ["tool", "arguments"]);
        var toolName = ReadOptionalString(move, "tool")
            ?? throw new ArgumentException("An answer's 'move' needs 'tool', the name of an actor tool.");
        if (findTool(toolName) is not { Kind: AIToolKind.ActorAction, Action: { } action })
        {
            throw new ArgumentException($"An answer's move names '{toolName}', which is not one of your actor tools.");
        }

        var moveArguments = move.TryGetPropertyValue("arguments", out var argumentsNode) && argumentsNode is not null
            ? argumentsNode as JsonObject ?? throw new ArgumentException("An answer's move 'arguments' must be an object.")
            : new JsonObject();
        return new AIDialogueMove(action.ActionId, ToActionArguments(moveArguments));
    }

    private static JsonArray ToJsonStringArray(IReadOnlyList<string> items)
    {
        var arr = new JsonArray();
        foreach (var item in items)
        {
            arr.Add(item);
        }

        return arr;
    }
}

/// <summary>
/// The result of one tool call: its payload, or, when <see cref="IsError"/>, its <c>{error, kind}</c> tool error; and the
/// PNG of the picture a look got (<see cref="AIToolKind.Look"/>), when it got one.
/// </summary>
public sealed record AIToolOutcome(JsonObject Payload, bool IsError, byte[]? Picture = null);
