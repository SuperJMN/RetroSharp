namespace RetroSharp.AI.Host;

using System.Text;
using System.Text.Json.Nodes;

public enum AIToolKind
{
    ActorAction,
    DialogueReply,
    DialoguePreload,
    HudBark,
    GameWaitEvent,
    MemoryAdd,
    MemoryOpinion,
    MemoryClear,
    Look,
}

public sealed record AIToolDescriptor(
    string Name,
    string Description,
    JsonObject InputSchema,
    AIToolKind Kind,
    AIActorDefinition? Actor = null,
    AIToolDefinition? Action = null)
{
    /// <summary>
    /// Whether a call changes nothing in the game, so its result is all it does: <c>look</c>. The MCP server lists it as
    /// the tool's <c>readOnlyHint</c>, and the runner gives such a result back to its model in the same turn.
    /// </summary>
    public bool ReadOnly => Kind == AIToolKind.Look;
}

/// <summary>
/// Dynamic tool catalog generated from a loaded <see cref="AIManifest"/> with collision-escalating
/// <c>&lt;actor_snake&gt;_&lt;method_snake&gt;</c> names and optional single-actor <c>--role</c> filtering.
/// The MCP server lists its tools to every client, the runner included.
/// </summary>
public sealed class AIToolCatalog
{
    private static readonly HashSet<string> ReservedBuiltinToolNames = new(StringComparer.Ordinal)
    {
        "dialogue_reply",
        "dialogue_preload",
        "hud_bark",
        "game_wait_event",
        "memory_add",
        "memory_opinion",
        "memory_clear",
        "look",
    };

    private readonly AIManifest manifest;
    private readonly AIActorDefinition? activeRole;
    private readonly IReadOnlyList<AIToolDescriptor> tools;
    private readonly Dictionary<string, AIToolDescriptor> toolsByName;
    private readonly HashSet<string> otherRoleToolNames;

    public AIToolCatalog(AIManifest manifest, string? roleFilter = null, bool includeWaitEvent = true)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        this.manifest = manifest;
        activeRole = ResolveRole(manifest, roleFilter);

        var (visibleTools, hiddenTools) = BuildTools(manifest, activeRole, includeWaitEvent);
        tools = visibleTools;
        toolsByName = visibleTools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        otherRoleToolNames = hiddenTools;
    }

    public AIManifest Manifest => manifest;

    public AIActorDefinition? ActiveRole => activeRole;

    public IReadOnlyList<AIToolDescriptor> Tools => tools;

    public AIToolDescriptor? FindTool(string name) =>
        toolsByName.TryGetValue(name, out var tool) ? tool : null;

    /// <summary>
    /// Refuses the names in <paramref name="names"/> of tools the catalog does not offer, as a script's calls name them,
    /// naming the tools it offers; <paramref name="origin"/>, such as the script's path, begins the message.
    /// </summary>
    public void RequireTools(IEnumerable<string> names, string origin)
    {
        var unknown = names.Where(name => FindTool(name) is null).Distinct().ToArray();
        if (unknown.Length != 0)
        {
            throw new InvalidDataException(
                $"{origin}: no host tool {string.Join(", ", unknown.Select(name => $"'{name}'"))}; the host offers {string.Join(", ", tools.Select(tool => tool.Name))}.");
        }
    }

    public bool IsOtherRoleTool(string name) => otherRoleToolNames.Contains(name);

    private static AIActorDefinition? ResolveRole(AIManifest manifest, string? roleFilter)
    {
        if (string.IsNullOrWhiteSpace(roleFilter))
        {
            return null;
        }

        var trimmed = roleFilter.Trim();

        // Exact QualifiedName match always identifies a single declared actor.
        var qualifiedMatches = manifest.Actors
            .Where(a => string.Equals(a.QualifiedName, trimmed, StringComparison.Ordinal))
            .ToArray();
        if (qualifiedMatches.Length == 1)
        {
            return qualifiedMatches[0];
        }

        var simpleMatches = manifest.Actors
            .Where(a => string.Equals(a.Name, trimmed, StringComparison.Ordinal))
            .ToArray();
        if (simpleMatches.Length == 1)
        {
            return simpleMatches[0];
        }

        if (simpleMatches.Length > 1)
        {
            var qualifiedNames = string.Join(", ", simpleMatches.Select(a => a.QualifiedName));
            throw new AIConfigurationException(
                $"Role '{trimmed}' is ambiguous in manifest '{manifest.RomFileName}'. Specify a qualified name: {qualifiedNames}.");
        }

        var simpleNameCounts = manifest.Actors
            .GroupBy(a => a.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var declared = manifest.Actors.Count == 0
            ? "(none)"
            : string.Join(", ", manifest.Actors.Select(a => simpleNameCounts[a.Name] > 1 ? a.QualifiedName : a.Name));
        throw new AIConfigurationException(
            $"Role '{trimmed}' is not declared in manifest '{manifest.RomFileName}'. Declared actors: {declared}.");
    }

    private static (IReadOnlyList<AIToolDescriptor> Visible, HashSet<string> HiddenRoleTools) BuildTools(
        AIManifest manifest,
        AIActorDefinition? roleFilter,
        bool includeWaitEvent)
    {
        var actorPrefixes = ComputeActorPrefixes(manifest.Actors);
        var usedNames = new HashSet<string>(ReservedBuiltinToolNames, StringComparer.Ordinal);
        var visible = new List<AIToolDescriptor>();
        var hidden = new HashSet<string>(StringComparer.Ordinal);

        for (var actorIndex = 0; actorIndex < manifest.Actors.Count; actorIndex++)
        {
            var actor = manifest.Actors[actorIndex];
            var prefix = actorPrefixes[actorIndex];
            var includeActor = roleFilter is null || ReferenceEquals(actor, roleFilter);

            foreach (var action in actor.Tools)
            {
                var toolName = FormatActorToolName(prefix, action.Name);
                if (!usedNames.Add(toolName))
                {
                    var kind = ReservedBuiltinToolNames.Contains(toolName) ? "built-in tool" : "another declared actor tool";
                    throw new AIConfigurationException(
                        $"Generated tool name '{toolName}' for '{actor.QualifiedName}.{action.Name}' collides with {kind} even after qualified-name escalation.");
                }

                if (includeActor)
                {
                    visible.Add(new AIToolDescriptor(
                        Name: toolName,
                        Description: $"Invoke {actor.QualifiedName}.{action.Name} (actionId {action.ActionId}) on the live ROM mailbox.",
                        InputSchema: BuildActionSchema(action),
                        Kind: AIToolKind.ActorAction,
                        Actor: actor,
                        Action: action));
                }
                else
                {
                    hidden.Add(toolName);
                }
            }
        }

        if (manifest.Ui?.Dialogue is { } dialogue)
        {
            visible.Add(new AIToolDescriptor(
                Name: "dialogue_reply",
                Description: $"Reply to the player's pending Talk or Said request ({dialogue.Rows}x{dialogue.Cols} chars per page, up to {dialogue.MaxOptions} options, in the characters `{dialogue.Characters}`); reports status over, and changes nothing, when no request waits for a reply.",
                InputSchema: BuildDialogueSchema(dialogue),
                Kind: AIToolKind.DialogueReply));

            visible.Add(new AIToolDescriptor(
                Name: "dialogue_preload",
                Description: $"Preload a proactive dialogue message ({dialogue.Rows}x{dialogue.Cols} chars per page, in the characters `{dialogue.Characters}`); reports rejected_busy if a dialogue modal is already open. The ROM's later outcome appears in dialogue.proactiveResult.",
                InputSchema: BuildDialogueSchema(dialogue),
                Kind: AIToolKind.DialoguePreload));
        }

        if (manifest.Ui?.Bark is { } bark)
        {
            visible.Add(new AIToolDescriptor(
                Name: "hud_bark",
                Description: $"Display a non-blocking HUD bark on row {bark.HudRow}: at most {bark.MaxChars} characters, among `{bark.Characters}` (up to {bark.Cols} characters display statically; longer lines scroll horizontally across the row); a longer bark is an error, one sent while the game is not in play (a dialogue, menu, cover or busy) reports held and shows once the game is free, and one sent while the last has not shown yet or still shows reports rejected_busy.",
                InputSchema: BuildBarkSchema(bark),
                Kind: AIToolKind.HudBark));
        }

        if (includeWaitEvent)
        {
            visible.Add(new AIToolDescriptor(
                Name: "game_wait_event",
                Description: "Wait for ROM events (values of the game's event enum), a pending dialogue request, a phrase the player picked and saw your prepared answer to (syntheticEvents player_said, reason said), a state_reloaded resync, an observation of how the player moves around the companion (syntheticEvents, reason observation), or idle timeout, returning drained events and a fresh decoded state snapshot."
                    + (manifest.Ui?.Bark is null
                        ? string.Empty
                        : " While the last bark has not shown or still shows, ROM events and observations wait, and come once the bark row frees or the timeout ends the wait.")
                    + (manifest.Perception is null
                        ? string.Empty
                        : " A pending Talk or Said request comes with `view`, the caption of the window of the screen around the player as the talk opened, its picture as image content beside the JSON; `view.missing` says why there is no picture."),
                InputSchema: BuildWaitEventSchema(),
                Kind: AIToolKind.GameWaitEvent));
        }

        if (manifest.Perception is { } perception)
        {
            visible.Add(new AIToolDescriptor(
                Name: "look",
                Description: "Look at the player's screen: returns a picture of it (PNG image content, where the client shows images) and its caption, what the game declares about it: where the picture comes from (source: screen, the console's own; or map, the room's map drawn with its art, where the console gives no picture of its screen or the point is the companion off it: no sprite is drawn in it, and inPicture says where each one stands), the room it shows, the part of that room (area, in room pixels) and its scale, where the hero and the companion stand (inPicture, in the picture's pixels), the way the hero faces, the map cell right in front of him (ahead: its box in the picture, inPicture, the pixels a question about what is in front of him is about, named or not, and the Tiled classes that name it, when any), and the Tiled classes in the picture with the boxes they lie in." + (manifest.Placed is { Count: > 0 } placed
                    ? $" actors lists the live sprites the game names ({string.Join(", ", placed.Select(actor => actor.Name).Distinct(StringComparer.Ordinal))}): name, the game's own name for it, x and y in the room, where the game draws it, and inPicture when the picture shows that place. A declared name wins over what the pixels suggest; the classes name the map's tiles only, so any other sprite (people, pickups) shows in the picture alone."
                    : " A declared name wins over what the pixels suggest; the classes name the map's tiles only, so sprites (people, foes, pickups) show in the picture alone.") + " view: screen (the default, the whole screen at 2x), around (64x64 pixels of the room around a point, at 4x) or closeup (32x32, at 8x); the point is the hero (of, the default), the companion, or x and y of the hero's room. A point of the hero's room off the player's screen is refused; the companion off it is shown in her room, drawn from its map. Where no picture can be had, the caption comes alone, with why the picture is missing.",
                InputSchema: BuildLookSchema(perception.Companion is not null),
                Kind: AIToolKind.Look));
        }

        visible.Add(new AIToolDescriptor(
            Name: "memory_add",
            Description: "Persist an episodic memory note for future turns. A detail (the default) fades: a turn shows the last ones. A lasting note, for what marked you (an insult, a kindness, a promise, a name the player gave you, a big scare, a shared victory), is shown on every turn of the game, up to the game's limit of lasting memories (lastingLimit in game://memory): a lasting note made while they are full is refused until it names in replaces the ones it takes the place of, saying what should stay of them; nothing is dropped otherwise.",
            InputSchema: BuildMemoryAddSchema(),
            Kind: AIToolKind.MemoryAdd));

        visible.Add(new AIToolDescriptor(
            Name: "memory_opinion",
            Description: "Rewrite your opinion of the player: one short line of what you think and feel about them now, shown on every turn of the game (opinion in game://memory) until you rewrite it. A new game starts without one.",
            InputSchema: BuildMemoryOpinionSchema(),
            Kind: AIToolKind.MemoryOpinion));

        visible.Add(new AIToolDescriptor(
            Name: "memory_clear",
            Description: "Clear the memory of the game being played: its notes, its lasting memories and its opinion of the player (and optionally archived playthroughs).",
            InputSchema: BuildMemoryClearSchema(),
            Kind: AIToolKind.MemoryClear));

        return (visible, hidden);
    }

    private static string[] ComputeActorPrefixes(IReadOnlyList<AIActorDefinition> actors)
    {
        var shortened = new string[actors.Count];
        var fullSimple = new string[actors.Count];
        var fullQualified = new string[actors.Count];
        var shortenedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var simpleCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var i = 0; i < actors.Count; i++)
        {
            var name = actors[i].Name;
            fullSimple[i] = ToSnakeCase(name);
            fullQualified[i] = ToSnakeCase(actors[i].QualifiedName);
            var trimmed = name.Length > 7 && name.EndsWith("Actions", StringComparison.Ordinal)
                ? name[..^7]
                : name;
            shortened[i] = ToSnakeCase(trimmed);
            shortenedCounts[shortened[i]] = shortenedCounts.GetValueOrDefault(shortened[i]) + 1;
            simpleCounts[fullSimple[i]] = simpleCounts.GetValueOrDefault(fullSimple[i]) + 1;
        }

        // Prefix tiers: 0 = shortened simple, 1 = full simple, 2 = QualifiedName.
        var tiers = new int[actors.Count];
        for (var i = 0; i < actors.Count; i++)
        {
            if (simpleCounts[fullSimple[i]] > 1)
            {
                tiers[i] = 2;
            }
            else if (shortenedCounts[shortened[i]] > 1)
            {
                tiers[i] = 1;
            }
        }

        string PrefixAt(int index) => tiers[index] switch
        {
            0 => shortened[index],
            1 => fullSimple[index],
            _ => fullQualified[index],
        };

        // Escalate any actor whose candidate tool name collides with a built-in tool or another actor's tool.
        for (var pass = 0; pass < 3; pass++)
        {
            var toolOwners = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var escalated = false;

            for (var i = 0; i < actors.Count; i++)
            {
                var prefix = PrefixAt(i);
                foreach (var action in actors[i].Tools)
                {
                    var name = FormatActorToolName(prefix, action.Name);
                    if (ReservedBuiltinToolNames.Contains(name))
                    {
                        if (tiers[i] < 2)
                        {
                            tiers[i]++;
                            escalated = true;
                        }

                        continue;
                    }

                    if (!toolOwners.TryGetValue(name, out var owners))
                    {
                        owners = [];
                        toolOwners[name] = owners;
                    }

                    owners.Add(i);
                }
            }

            foreach (var owners in toolOwners.Values)
            {
                if (owners.Count <= 1)
                {
                    continue;
                }

                foreach (var owner in owners)
                {
                    if (tiers[owner] < 2)
                    {
                        tiers[owner]++;
                        escalated = true;
                    }
                }
            }

            if (!escalated)
            {
                break;
            }
        }

        var result = new string[actors.Count];
        for (var i = 0; i < actors.Count; i++)
        {
            result[i] = PrefixAt(i);
        }

        return result;
    }

    private static string FormatActorToolName(string prefix, string actionName) =>
        string.IsNullOrEmpty(prefix) ? ToSnakeCase(actionName) : $"{prefix}_{ToSnakeCase(actionName)}";

    private static JsonObject BuildActionSchema(AIToolDefinition action)
    {
        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var param in action.Parameters)
        {
            properties[param.Name] = BuildParameterSchema(param);
            required.Add(param.Name);
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = required,
            ["additionalProperties"] = false,
        };
    }

    private static JsonObject BuildParameterSchema(AIToolParameter param)
    {
        if (string.Equals(param.WireType, "bool", StringComparison.Ordinal))
        {
            return new JsonObject
            {
                ["type"] = "boolean",
                ["description"] = $"{param.Type} boolean parameter.",
            };
        }

        if (param.EnumValues.Count > 0)
        {
            var enumValues = new JsonArray();
            foreach (var entry in param.EnumValues.OrderBy(kv => kv.Key))
            {
                enumValues.Add(entry.Value);
            }

            return new JsonObject
            {
                ["type"] = "string",
                ["enum"] = enumValues,
                ["description"] = $"{param.Type} enum ({param.WireType}).",
            };
        }

        var (min, max) = param.WireType switch
        {
            "u8" => (0, 255),
            "i8" => (-128, 127),
            "u16" => (0, 65535),
            "i16" => (-32768, 32767),
            _ => throw new AIConfigurationException($"Unsupported wireType '{param.WireType}' on parameter '{param.Name}'."),
        };

        return new JsonObject
        {
            ["type"] = "integer",
            ["minimum"] = min,
            ["maximum"] = max,
            ["description"] = $"{param.Type} integer ({param.WireType}, {min}..{max}).",
        };
    }

    private static JsonObject BuildDialogueSchema(AIDialogueUiManifest dialogue)
    {
        var schema = BuildDialogueTextSchema(dialogue);
        var answer = BuildDialogueTextSchema(dialogue);
        answer["description"] = "The answer to the phrase at the same position in options, shown at once when the player picks it.";
        ((JsonObject)answer["properties"]!)["move"] = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "A move this answer announces: one of your actor tools and its arguments. It is sent as the answer shows and runs as the player closes the box.",
            ["properties"] = new JsonObject
            {
                ["tool"] = new JsonObject { ["type"] = "string", ["description"] = "The name of one of your actor tools." },
                ["arguments"] = new JsonObject { ["type"] = "object", ["description"] = "That tool's arguments." },
            },
            ["required"] = new JsonArray("tool"),
            ["additionalProperties"] = false,
        };
        ((JsonObject)schema["properties"]!)["answers"] = new JsonObject
        {
            ["type"] = "array",
            ["items"] = answer,
            ["maxItems"] = dialogue.MaxOptions,
            ["description"] = "Optional answers prepared for the phrases of options, in their order: when the player picks a phrase that has one, the game shows it at once, with no turn of yours, and you wake with reason said and a player_said event saying what the player said and saw. An answer's own phrases have no answers.",
        };
        return schema;
    }

    private static JsonObject BuildDialogueTextSchema(AIDialogueUiManifest dialogue) =>
        new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["text"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = $"Dialogue body text, automatically normalized and wrapped to {dialogue.Rows}x{dialogue.Cols} pages.",
                },
                ["pages"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Optional pages split by you, instead of text: each starts a page, and one longer than a page flows on to the next.",
                },
                ["options"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["maxItems"] = dialogue.MaxOptions,
                    ["description"] = $"Optional phrases the player could say next (up to {dialogue.MaxOptions}, {dialogue.OptionChars} chars max each; one longer than a menu row shows its start and scrolls while the player points at it, so put the words that matter first). The game always adds a last option to type freely; do not offer it yourself. With no text and no pages, the menu of phrases shows at once; a reply without options closes after its last page.",
                },
            },
            ["additionalProperties"] = false,
        };

    private static JsonObject BuildBarkSchema(AIBarkUiManifest bark) =>
        new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["text"] = new JsonObject
                {
                    ["type"] = "string",
                    ["minLength"] = 1,
                    ["description"] = $"Short HUD commentary, at most {bark.MaxChars} characters (up to {bark.Cols} display statically; longer lines scroll horizontally).",
                },
            },
            ["required"] = new JsonArray("text"),
            ["additionalProperties"] = false,
        };

    private static JsonObject BuildWaitEventSchema() =>
        new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["timeoutSeconds"] = new JsonObject
                {
                    ["type"] = "number",
                    ["minimum"] = 0,
                    ["maximum"] = 300,
                    ["description"] = "Maximum seconds to wait before returning an idle timeout snapshot (default 25).",
                },
                ["onlyDialogue"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["description"] = "When true, wait only for a pending Talk/Said dialogue request or state_reloaded resync without consuming ROM events.",
                },
                ["latencySeconds"] = new JsonObject
                {
                    ["type"] = "number",
                    ["minimum"] = 0,
                    ["description"] = "How long you take from a wake to your calls, in seconds. An observation then wakes you only when observations of its kind usually hold longer than its age and that together, so that what you do lands while it holds; the others come with a later wake that still finds them holding. Omitted: every observation wakes you.",
                },
            },
            ["additionalProperties"] = false,
        };

    private static JsonObject BuildLookSchema(bool companion) =>
        new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["view"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray("screen", "around", "closeup"),
                    ["description"] = "screen (default): the whole screen; around: 64x64 pixels around the point; closeup: 32x32 around it.",
                },
                ["of"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = companion ? new JsonArray("hero", "companion") : new JsonArray("hero"),
                    ["description"] = "The point of around or closeup (default hero).",
                },
                ["x"] = new JsonObject { ["type"] = "integer", ["description"] = "With y, a point of the hero's room for around or closeup, in room pixels." },
                ["y"] = new JsonObject { ["type"] = "integer", ["description"] = "With x, a point of the hero's room for around or closeup, in room pixels." },
            },
            ["additionalProperties"] = false,
        };

    private static JsonObject BuildMemoryAddSchema() =>
        new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["note"] = new JsonObject
                {
                    ["type"] = "string",
                    ["minLength"] = 1,
                    ["description"] = "Episodic memory note to store.",
                },
                ["game"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["description"] = "The game the note is about: the game of the event it follows, or game_wait_event's game, the game being played. A note about the game before a NewGame joins that game, not the new one.",
                },
                ["tag"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Optional category tag for the memory entry.",
                },
                ["lasting"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["description"] = "True for a lasting memory, kept and shown for the whole game, with an id of its own; false or left out for a detail, which fades.",
                },
                ["replaces"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "integer" },
                    ["description"] = "The ids of the game's lasting memories this note takes the place of: they go as it joins, so it should say what should stay of them. One drops a memory for this note; several merge into it.",
                },
            },
            ["required"] = new JsonArray("note", "game"),
            ["additionalProperties"] = false,
        };

    private static JsonObject BuildMemoryOpinionSchema() =>
        new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["opinion"] = new JsonObject
                {
                    ["type"] = "string",
                    ["minLength"] = 1,
                    ["description"] = "Your opinion of the player now, in one short line: it replaces the one before.",
                },
                ["game"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["description"] = "The game the opinion is about, as memory_add's game.",
                },
            },
            ["required"] = new JsonArray("opinion", "game"),
            ["additionalProperties"] = false,
        };

    private static JsonObject BuildMemoryClearSchema() =>
        new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["includeArchives"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["description"] = "When true, also clears archived playthrough histories (default false).",
                },
            },
            ["additionalProperties"] = false,
        };

    internal static string ToSnakeCase(string identifier)
    {
        if (string.IsNullOrEmpty(identifier))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(identifier.Length + 4);
        for (var i = 0; i < identifier.Length; i++)
        {
            var ch = identifier[i];
            if (!char.IsLetterOrDigit(ch))
            {
                if (builder.Length > 0 && builder[^1] != '_')
                {
                    builder.Append('_');
                }

                continue;
            }

            if (char.IsUpper(ch))
            {
                var prevIsLowerOrDigit = i > 0 && (char.IsLower(identifier[i - 1]) || char.IsDigit(identifier[i - 1]));
                var nextIsLower = i + 1 < identifier.Length && char.IsLower(identifier[i + 1]);
                var prevIsUpper = i > 0 && char.IsUpper(identifier[i - 1]);
                if (builder.Length > 0 && builder[^1] != '_' && (prevIsLowerOrDigit || (prevIsUpper && nextIsLower)))
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                builder.Append(ch);
            }
        }

        return builder.ToString().Trim('_');
    }
}
