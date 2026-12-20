namespace RetroSharp.AI.Runner;

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>
/// Builds the system prompt of a game from what its console's MCP endpoint serves (its tools and the resources
/// <c>game://state</c>, <c>game://prompts</c> and <c>game://world</c>), and each turn's user prompt from the wait's result
/// and the game's episodic memory (<c>game://memory</c>).
/// </summary>
public static class RunnerPromptBuilder
{
    public static string BuildSystemPrompt(JsonObject state, JsonObject prompts, JsonObject world, IReadOnlyList<McpTool> tools)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(tools);

        var sb = new StringBuilder();
        sb.AppendLine($"You are an autonomous in-game AI agent driving RetroSharp.AI cartridge '{Text(state["romFileName"])}' (target: {Text(state["target"])}).");
        if (prompts["activeRole"] is JsonValue role)
        {
            sb.AppendLine($"Active role scope: {Text(role)}.");
        }

        sb.AppendLine();

        var items = (prompts["prompts"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (items.Count > 0)
        {
            sb.AppendLine("## Game Lore & Persona");
            foreach (var item in items)
            {
                sb.AppendLine($"### [{Text(item["role"])}]");
                sb.AppendLine(Text(item["text"]).Trim());
                sb.AppendLine();
            }
        }

        AppendWorld(sb, world);

        var dialogue = tools.Any(tool => tool.Name == "dialogue_reply");
        sb.AppendLine("## Operating Rules");
        sb.AppendLine("- Respond using the provided tools whenever you act on the game.");
        sb.AppendLine("- Keep text concise and punchy, within the characters and the sizes each tool's description gives.");
        foreach (var tool in tools.Where(tool => tool.ReadOnly))
        {
            sb.AppendLine($"- `{tool.Name}` changes nothing in the game, and what it returns comes back to you in the same turn. When you need it, call it alone and reply or act once it returns.");
        }

        if (dialogue && tools.Any(tool => tool.Name == "look"))
        {
            sb.AppendLine("- A pending `Talk` or `Said` request comes with `view`, the caption of the picture that comes with the wake: a window of the player's screen around the hero, as the player saw it when the talk opened, or with `source` `map` of his scene drawn from its map (`area`, the part of the room it shows, at `scale` times its size). The caption gives where the hero and the companion stand in it (`inPicture`), the game's names for the live actors in view (`actors`), what lies in front of the hero (`ahead`: the box of the picture that shows the cell he faces, `inPicture`, and the map's `classes` for it when any names it) and the terrain in the picture; a name in the caption wins over what the picture suggests. What is in front of him is what that box shows, named or not, not his own sprite at `hero.inPicture`. Answer what the player asks about the screen from the view. Call `look` only for what it does not show: the whole screen, a closer look at one spot, another place; or when a wake without a view is about what the player sees. With `view.missing` there is no picture: answer from the caption.");
        }

        if (dialogue)
        {
            sb.AppendLine("- When `dialogue.pending` is true (`WaitingAI`), you MUST call `dialogue_reply` so the player is never left waiting, in your answer or right after what a read-only call returns; you may also call `memory_add` or actor tools in the same turn. An actor action made while the dialogue is open comes back `held` and runs by itself once the player closes it, so make the move the player asks for in the turn that answers.");
            sb.AppendLine("- A pending `Said` request carries in `dialogue.said` the player's own words, a phrase they picked among those you offered or text they typed: answer them in character. When the player typed a notable fact, discovery, name, claim, or correction, or words that touch you (an insult, a kindness, a promise), also call `memory_add` in the same turn as `dialogue_reply` (with the current `game`) so you remember it later; skip `memory_add` for trivial banter, greetings, or plain commands.");
            sb.AppendLine("- On `Talk`, you may reply with no text and only `options`: the player sees the phrases at once. The game adds a last option to type freely.");
            sb.AppendLine("- A proactive dialogue (`dialogue_preload`) stops the player while its box is open: keep it for the moments the persona names and bark otherwise. The game may refuse one as busy (`dialogue.proactiveResult` `RejectedBusy`), as in a fight or too soon after the last one: then bark instead.");
            sb.AppendLine("- With the `options` of a reply or a proactive dialogue, prepare `answers`, one per phrase in the same order, each with the `move` it announces when it starts one: a picked phrase then shows its answer at once and its move runs as the player closes the box, with no turn of yours. You wake with reason `said` and a `player_said` event saying what the player said and saw: do not reply again (no request waits); add a bark, a memory note or another move as the moment asks.");
        }

        sb.AppendLine("- Each turn's `memory` is yours for this game: your `opinion` of the player, your `lasting` memories, which every turn shows, and the `recent` notes, the details, which fade. With `memory_add`, make a note `lasting` only when it marked you (an insult, a kindness, a promise, a name the player gave you, a big scare, a shared victory), and leave the rest details. While `lasting` holds `lastingLimit` memories, a lasting note names in `replaces` the ids of those it takes the place of, saying what should stay of them. Rewrite your opinion with `memory_opinion` when what you think of the player changes. Bring a lasting memory back now and then in your own lines, a bark or an answer, in a new way each time, never as a phrase you offer the player: his phrases come from the moment.");
        sb.AppendLine("- On gameplay events or idle heartbeats when no dialogue is pending, act as the game's persona asks, with the tools you have: a non-blocking bark, an actor action, a memory note or a proactive dialogue.");
        sb.AppendLine("- On `resync` (`state_reloaded`), re-orient from the fresh live state snapshot.");
        if (state.ContainsKey("observations"))
        {
            sb.AppendLine("- On `observation`, a synthetic event says in words what the companion just noticed of the player's movement (standing still, pacing, circling her, running off, chasing her, facing her, turning away) or the notable thing he came upon for the first time in the game (`player_finds`, the thing in its `thing`), or something he has not seen before in the game that came near him (`player_sees_new`: call `look` to see what it is, if you want to say something about it), its `ahead`, when present, what lies right in front of the player, the thing he faces, and its `terrain`, when present, what lies around him (the classes of the world maps' tiles, nearest first): react to it as the persona asks, and name what he faces only from `ahead`. If the player has moved on by the time you answer, the observation no longer holds and the game refuses your barks, talks and moves (status `over`).");
        }

        sb.AppendLine("- Available tools: " + string.Join(", ", tools.Select(tool => tool.Name)));
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The user prompt of a turn: what woke it (<c>game_wait_event</c>'s result) and, with <paramref name="memory"/>
    /// (<c>game://memory</c>), the game's memory, which only the turn being asked about carries: the turns the
    /// conversation keeps leave it out. It holds the opinion of the player, every lasting memory, their limit, and the
    /// last notes, the details.
    /// </summary>
    public static string BuildTurnUserPrompt(JsonObject wait, JsonObject? memory, int maxRecentMemoryEntries = 20)
    {
        ArgumentNullException.ThrowIfNull(wait);

        var root = wait.DeepClone().AsObject();
        if (memory is null)
        {
            return root.ToJsonString();
        }

        static JsonArray Copy(IEnumerable<JsonNode?> entries) => new([.. entries.Select(entry => entry?.DeepClone())]);

        var entries = (memory["entries"] as JsonArray ?? []).ToList();
        var shown = new JsonObject();
        if (memory["opinion"] is JsonValue opinion)
        {
            shown["opinion"] = opinion.DeepClone();
        }

        shown["lasting"] = Copy(memory["lasting"] as JsonArray ?? []);
        if (memory["lastingLimit"] is JsonValue limit)
        {
            shown["lastingLimit"] = limit.DeepClone();
        }

        shown["recent"] = Copy(maxRecentMemoryEntries > 0 ? entries.TakeLast(maxRecentMemoryEntries) : []);
        root["memory"] = shown;
        return root.ToJsonString();
    }

    private static void AppendWorld(StringBuilder sb, JsonObject world)
    {
        var scenes = (world["scenes"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (scenes.Count == 0)
        {
            return;
        }

        var declared = (world["declaredTerrain"] as JsonArray ?? []).Select(Text).ToList();
        sb.AppendLine("## World Maps");
        sb.AppendLine("A SceneAsset field of the live state (a room) holds the value of its scene.");
        foreach (var scene in scenes)
        {
            sb.Append(CultureInfo.InvariantCulture, $"- Scene '{Text(scene["name"])}' (value {Text(scene["value"])}, {Text(scene["widthTiles"])}x{Text(scene["heightTiles"])} tiles, {Text(scene["widthPixels"])}x{Text(scene["heightPixels"])}px)");
            if (scene["properties"] is JsonObject { Count: > 0 } properties)
            {
                sb.Append($" [{Pairs(properties)}]");
            }

            sb.AppendLine();
            var terrain = scene["terrain"] as JsonObject ?? [];
            var lacks = declared.Where(name => !terrain.ContainsKey(name)).ToList();
            if (terrain.Count > 0 || lacks.Count > 0)
            {
                var has = terrain.Count > 0
                    ? string.Join(", ", terrain.Select(entry => $"{entry.Key} ({Text(entry.Value)} tiles)"))
                    : "none";
                sb.Append($"  - has: {has}");
                if (lacks.Count > 0)
                {
                    sb.Append($"; lacks: {string.Join(", ", lacks)}");
                }

                sb.AppendLine();
            }

            foreach (var layer in (scene["objectLayers"] as JsonArray ?? []).OfType<JsonObject>())
            {
                foreach (var obj in (layer["objects"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    sb.Append(CultureInfo.InvariantCulture, $"  - [{Text(layer["name"])}] {Text(obj["name"])} ({Text(obj["type"])}) at ({Number(obj["x"])},{Number(obj["y"])})");
                    if (obj["properties"] is JsonObject { Count: > 0 } objProperties)
                    {
                        sb.Append($" {{{Pairs(objProperties)}}}");
                    }

                    sb.AppendLine();
                }
            }
        }

        sb.AppendLine();
    }

    private static string Pairs(JsonObject properties) =>
        string.Join(", ", properties.Select(entry => $"{entry.Key}={Text(entry.Value)}"));

    private static string Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<double>(out var number)
            ? number.ToString("0.#", CultureInfo.InvariantCulture)
            : Text(node);

    private static string Text(JsonNode? node) => node switch
    {
        null => string.Empty,
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        _ => node.ToJsonString(),
    };
}
