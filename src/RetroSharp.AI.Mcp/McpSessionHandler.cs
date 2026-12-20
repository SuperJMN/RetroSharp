namespace RetroSharp.AI.Mcp;

using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;

/// <summary>
/// Per-client MCP JSON-RPC 2.0 session handler backed by a shared <see cref="AIConsole"/>: each request serves the game the
/// console serves, with the handler's own <see cref="AIMcpCatalog"/> of it (scoped by optional <c>--role</c>) and
/// <see cref="AIEventCursor"/> on its runtime, made again when the console serves another game, so the sessions of
/// several clients, each with its role, share one console safely. While the console serves no game, <c>game://state</c> says what its recognition read.
/// </summary>
public sealed class McpSessionHandler
{
    private static readonly string[] SupportedProtocolVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly string DefaultProtocolVersion = "2025-06-18";
    private static readonly string ServerVersion = ResolveServerVersion();

    private static readonly JsonSerializerOptions WorldJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private const string StateUri = "game://state";

    private readonly AIConsole console;
    private readonly string? roleFilter;
    private readonly object servedSync = new();
    private Served? served;

    /// <summary>
    /// A handler of <paramref name="console"/>'s game, scoped to <paramref name="roleFilter"/>, which must be an actor of a
    /// game of its catalog; when the console serves a game already, the handler serves it from here on.
    /// </summary>
    public McpSessionHandler(AIConsole console, string? roleFilter = null)
    {
        ArgumentNullException.ThrowIfNull(console);
        this.console = console;
        this.roleFilter = roleFilter;
        console.Catalog.RequireRole(roleFilter);
        if (console.Game is { } game)
        {
            served = Serve(game, fromFirstEvent: false);
        }
    }

    /// <summary>
    /// A task that completes when the game the handler serves next changes (<see cref="AIConsole.Changed"/>): its tools
    /// and resources change with it.
    /// </summary>
    internal Task GameChanged => console.Changed;

    // A game the handler serves: the console's, the handler's catalog of its tools, and its cursor on the game's events.
    private sealed record Served(AIConsoleGame Game, AIMcpCatalog Catalog, AIEventCursor Cursor)
    {
        public AIHostRuntime Runtime => Game.Runtime;
    }

    internal async Task<JsonObject> HandleRequestAsync(McpJsonRpcEnvelope request, CancellationToken cancellationToken = default)
    {
        var id = request.Id;
        var method = request.Method!;
        var parameters = request.Params;

        try
        {
            return method switch
            {
                "initialize" => SuccessResponse(id, HandleInitialize(parameters)),
                "ping" => SuccessResponse(id, new JsonObject()),
                "resources/list" => SuccessResponse(id, HandleResourcesList(await ServedAsync(cancellationToken).ConfigureAwait(false))),
                "resources/read" => await HandleResourcesReadAsync(id, parameters, cancellationToken).ConfigureAwait(false),
                "tools/list" => SuccessResponse(id, HandleToolsList(await ServedAsync(cancellationToken).ConfigureAwait(false))),
                "tools/call" => await HandleToolsCallAsync(id, parameters, cancellationToken).ConfigureAwait(false),
                _ => CreateErrorResponse(id, -32601, $"Method not found: '{method}'."),
            };
        }
        catch (AIHostException ex)
        {
            return CreateErrorResponse(id, -32603, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return CreateErrorResponse(id, -32602, ex.Message);
        }
    }

    private JsonObject HandleInitialize(JsonObject? parameters)
    {
        var requestedVersion = parameters?["protocolVersion"]?.GetValueKind() == JsonValueKind.String
            ? parameters["protocolVersion"]!.GetValue<string>()
            : null;
        var negotiated = requestedVersion is not null && SupportedProtocolVersions.Contains(requestedVersion, StringComparer.Ordinal)
            ? requestedVersion
            : DefaultProtocolVersion;

        // The game the console serves now, without reading the console: the handshake does not wait for it.
        var game = console.Game is { } current ? current.Runtime.Manifest : null;
        var gameText = game is not null
            ? $"'{game.RomFileName}' ({game.Target})"
            : "the games of its catalog, of which the console runs none now: when it runs one, the host sends notifications/tools/list_changed and lists that game's tools";
        var role = Volatile.Read(ref served)?.Catalog.ActiveRole?.Name ?? roleFilter;
        var roleSuffix = role is not null ? $" Role scope: {role}." : string.Empty;
        return new JsonObject
        {
            ["protocolVersion"] = negotiated,
            ["capabilities"] = new JsonObject
            {
                ["resources"] = new JsonObject
                {
                    ["subscribe"] = false,
                    ["listChanged"] = true,
                },
                ["tools"] = new JsonObject
                {
                    ["listChanged"] = true,
                },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "retrosharp-ai-mcp",
                ["version"] = ServerVersion,
            },
            ["instructions"] = $"RetroSharp.AI MCP host for {gameText}.{roleSuffix}",
        };
    }

    private static JsonObject HandleResourcesList(Served? served)
    {
        var arr = new JsonArray();
        IEnumerable<AIMcpResourceDescriptor> resources = served is not null
            ? served.Catalog.Resources
            : [new(StateUri, "Live Game State", "The console runs no game of the catalog now: what the host read of it.", "application/json")];
        foreach (var resource in resources)
        {
            arr.Add(new JsonObject
            {
                ["uri"] = resource.Uri,
                ["name"] = resource.Name,
                ["description"] = resource.Description,
                ["mimeType"] = resource.MimeType,
            });
        }

        return new JsonObject { ["resources"] = arr };
    }

    private async Task<JsonObject> HandleResourcesReadAsync(
        JsonNode? id,
        JsonObject? parameters,
        CancellationToken cancellationToken)
    {
        if (parameters is null
            || !parameters.TryGetPropertyValue("uri", out var uriNode)
            || uriNode is not JsonValue uriVal
            || !uriVal.TryGetValue<string>(out var uriText)
            || string.IsNullOrWhiteSpace(uriText))
        {
            return ErrorResponse(id, -32602, "Invalid params: 'uri' string is required.");
        }

        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, "game", StringComparison.Ordinal))
        {
            return ErrorResponse(id, -32002, $"Resource not found: '{uriText}'.");
        }

        var pathSegment = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
        JsonNode payload;

        if (await ServedAsync(cancellationToken).ConfigureAwait(false) is not { } served)
        {
            if (uri.Host != "state" || pathSegment.Length != 0)
            {
                throw NoGame();
            }

            payload = new JsonObject
            {
                ["connected"] = false,
                ["game"] = null,
                ["recognition"] = NoGame().Message,
            };
            return Contents(id, uriText, payload);
        }

        var runtime = served.Runtime;
        switch (uri.Host)
        {
            case "state" when pathSegment.Length == 0:
                payload = await ReadFullStateResourceAsync(runtime, cancellationToken).ConfigureAwait(false);
                break;

            case "state":
                var def = runtime.Manifest.FindResource(pathSegment);
                if (def is null)
                {
                    return ErrorResponse(id, -32002, $"Unknown exposed resource '{pathSegment}' in '{uriText}'.");
                }

                var value = await runtime.Session.ReadResourceAsync(pathSegment, cancellationToken).ConfigureAwait(false);
                payload = new JsonObject
                {
                    ["name"] = def.Name,
                    ["type"] = def.Storage.Type,
                    ["readOnly"] = def.ReadOnly,
                    ["value"] = value.ToJsonNode(),
                };
                break;

            case "world" when pathSegment.Length == 0:
                var world = await runtime.ReadWorldAsync(cancellationToken).ConfigureAwait(false);
                payload = JsonSerializer.SerializeToNode(world, WorldJsonOptions)!;
                break;

            case "prompts" when pathSegment.Length == 0:
                payload = BuildPromptsResource(served);
                break;

            case "memory" when pathSegment.Length == 0:
                payload = BuildMemoryResource(runtime);
                break;

            default:
                return ErrorResponse(id, -32002, $"Resource not found: '{uriText}'.");
        }

        return Contents(id, uriText, payload);
    }

    private static JsonObject Contents(JsonNode? id, string uriText, JsonNode payload) =>
        SuccessResponse(id, new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject
            {
                ["uri"] = uriText,
                ["mimeType"] = "application/json",
                ["text"] = payload.ToJsonString(),
            }),
        });

    private static JsonObject HandleToolsList(Served? served)
    {
        var arr = new JsonArray();
        foreach (var tool in served?.Catalog.Tools ?? [])
        {
            var listed = new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.InputSchema.DeepClone(),
            };
            if (tool.ReadOnly)
            {
                listed["annotations"] = new JsonObject { ["readOnlyHint"] = true };
            }

            arr.Add(listed);
        }

        return new JsonObject { ["tools"] = arr };
    }

    private async Task<JsonObject> HandleToolsCallAsync(
        JsonNode? id,
        JsonObject? parameters,
        CancellationToken cancellationToken)
    {
        if (parameters is null
            || !parameters.TryGetPropertyValue("name", out var nameNode)
            || nameNode is not JsonValue nameVal
            || !nameVal.TryGetValue<string>(out var toolName)
            || string.IsNullOrWhiteSpace(toolName))
        {
            return ErrorResponse(id, -32602, "Invalid params: 'name' string is required.");
        }

        var served = await ServedAsync(cancellationToken).ConfigureAwait(false) ?? throw NoGame();
        var catalog = served.Catalog;
        var descriptor = catalog.FindTool(toolName);
        if (descriptor is null)
        {
            if (catalog.IsOtherRoleTool(toolName) && catalog.ActiveRole is { } role)
            {
                return ErrorResponse(id, -32602, $"Tool '{toolName}' is not permitted for role '{role.Name}'.");
            }

            return ErrorResponse(id, -32602, $"Unknown tool '{toolName}'.");
        }

        JsonObject arguments;
        if (!parameters.TryGetPropertyValue("arguments", out var argsNode) || argsNode is null)
        {
            arguments = new JsonObject();
        }
        else if (argsNode is JsonObject argsObj)
        {
            arguments = argsObj;
        }
        else
        {
            return ErrorResponse(id, -32602, "Invalid params: 'arguments' must be a JSON object.");
        }

        var outcome = await AIToolExecutor.InvokeAsync(async () => descriptor.Kind == AIToolKind.GameWaitEvent
            ? await ExecuteWaitEventAsync(served, arguments, cancellationToken).ConfigureAwait(false)
            : await AIToolExecutor.ExecuteAsync(served.Runtime, served.Cursor, descriptor, arguments, catalog.FindTool, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        return SuccessResponse(id, ToolResult(outcome));
    }

    private static async Task<JsonObject> ReadFullStateResourceAsync(AIHostRuntime runtime, CancellationToken cancellationToken)
    {
        await runtime.EnsureInitialConnectAsync(cancellationToken).ConfigureAwait(false);
        var poll = await runtime.PollAndRecordAsync(cancellationToken).ConfigureAwait(false);
        var state = await runtime.Session.ReadStateAsync(cancellationToken).ConfigureAwait(false);

        var root = new JsonObject
        {
            ["target"] = runtime.Manifest.Target,
            ["romFileName"] = runtime.Manifest.RomFileName,
            ["running"] = !runtime.Session.TickFrozen,
            ["tick"] = (int)poll.Mailbox.Tick,
            ["buildId"] = string.Create(CultureInfo.InvariantCulture, $"0x{poll.Mailbox.BuildId:X4}"),
            ["resynced"] = poll.Resynced,
            ["resources"] = state.ToJsonNode(),
        };

        if (runtime.Manifest.Perception is not null)
        {
            // What the companion noticed that still holds.
            root["observations"] = new JsonArray([.. runtime.CurrentObservations().Select(observation => AIToolExecutor.BuildSyntheticJson(runtime, observation))]);
        }

        if (runtime.Manifest.Ui?.Dialogue is { } dialogueUi)
        {
            var dlg = await runtime.Session.ReadDialogueStateAsync(cancellationToken).ConfigureAwait(false);
            root["dialogue"] = AIToolExecutor.BuildDialogueJson(dialogueUi, dlg, runtime.Session.HasPendingDialoguePreload);
        }

        return root;
    }

    private static JsonObject BuildPromptsResource(Served served)
    {
        var loaded = served.Runtime.LoadPrompts();
        var promptsArray = new JsonArray();
        foreach (var item in loaded)
        {
            var entry = new JsonObject
            {
                ["role"] = item.Role,
                ["kind"] = item.Kind,
                ["text"] = item.Text,
            };
            if (item.Path is not null)
            {
                entry["path"] = item.Path;
            }

            promptsArray.Add(entry);
        }

        var root = new JsonObject
        {
            ["prompts"] = promptsArray,
        };
        if (served.Catalog.ActiveRole is { } role)
        {
            root["activeRole"] = role.Name;
        }

        return root;
    }

    private static JsonObject BuildMemoryResource(AIHostRuntime runtime)
    {
        static JsonArray Entries(IEnumerable<EpisodicMemoryEntry> entries) =>
            new([.. entries.Select(entry => (JsonNode?)AIToolExecutor.BuildMemoryEntryJson(entry))]);

        static JsonObject WithOpinion(JsonObject memory, string? opinion)
        {
            if (opinion is not null)
            {
                memory["opinion"] = opinion;
            }

            return memory;
        }

        var store = runtime.MemoryStore;
        return WithOpinion(
            new JsonObject
            {
                ["game"] = store.Game,
                ["entries"] = Entries(store.List()),
                ["lasting"] = Entries(store.ListLasting()),
                ["lastingLimit"] = store.LastingLimit,
                ["archives"] = new JsonArray([.. store.GetArchives().Select(archive => (JsonNode?)WithOpinion(
                    new JsonObject
                    {
                        ["game"] = archive.Game,
                        ["archivedAt"] = archive.ArchivedAt,
                        ["reason"] = archive.Reason,
                        ["entries"] = Entries(archive.Entries),
                        ["lasting"] = Entries(archive.Lasting),
                    },
                    archive.Opinion))]),
            },
            store.Opinion);
    }

    // Waits on the served game, until the console stops serving it, which ends the wait with an AIGameChangedException. A
    // talk's view comes with its picture, as look's.
    private static async Task<AIToolOutcome> ExecuteWaitEventAsync(Served served, JsonObject arguments, CancellationToken cancellationToken)
    {
        var runtime = served.Runtime;
        AIToolExecutor.RejectUnknownArguments(arguments, ["timeoutSeconds", "onlyDialogue", "latencySeconds"]);
        var timeout = Seconds("timeoutSeconds") ?? TimeSpan.FromSeconds(runtime.Options.DefaultWaitTimeoutSeconds);
        var onlyDialogue = AIToolExecutor.ReadOptionalBool(arguments, "onlyDialogue") ?? false;
        var latency = Seconds("latencySeconds");

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, served.Game.Ended);
        try
        {
            var result = await runtime.WaitForEventsAsync(
                served.Cursor,
                timeout,
                onlyDialogue,
                latency,
                waiting.Token).ConfigureAwait(false);

            return new AIToolOutcome(AIToolExecutor.BuildWaitResultJson(runtime, result), IsError: false, result.View?.Picture?.ToPng());
        }
        catch (OperationCanceledException) when (served.Game.Ended.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new AIGameChangedException(
                $"The console stopped serving '{served.Game.Bundle.Name}' during the wait: it runs another game of the catalog, or the catalog no longer holds this build. List the tools again.");
        }

        // An optional argument of seconds, none or zero and more.
        TimeSpan? Seconds(string name) =>
            AIToolExecutor.ReadOptionalDouble(arguments, name) switch
            {
                null => null,
                var seconds when double.IsNaN(seconds.Value) || double.IsInfinity(seconds.Value) || seconds < 0 =>
                    throw new ArgumentException($"Parameter '{name}' must be a non-negative number."),
                var seconds => TimeSpan.FromSeconds(seconds.Value),
            };
    }

    // The game the console serves, recognizing it first when the console serves none, as the handler serves it: with the
    // handler's catalog and cursor of it, made the first time the handler serves it; a game served after the handler was
    // made came after its client, which sees its events from the first. Null while the console serves none.
    private async Task<Served?> ServedAsync(CancellationToken cancellationToken)
    {
        if (await console.GameAsync(cancellationToken).ConfigureAwait(false) is not { } game)
        {
            return null;
        }

        lock (servedSync)
        {
            if (served?.Game != game)
            {
                served = Serve(game, fromFirstEvent: true);
            }

            return served;
        }
    }

    private Served Serve(AIConsoleGame game, bool fromFirstEvent) =>
        new(game, new AIMcpCatalog(game.Runtime.Manifest, roleFilter), game.Runtime.CreateEventCursor(fromFirstEvent));

    private AIGameNotRecognizedException NoGame() =>
        new(console.Recognition?.ToString() ?? "No game of the catalog runs on the console yet.");

    // A tool call's MCP result: its picture, when it has one, as image content, then its payload as text and as the
    // structured content.
    private static JsonObject ToolResult(AIToolOutcome outcome)
    {
        var content = new JsonArray();
        if (outcome.Picture is { } png)
        {
            content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(png), ["mimeType"] = "image/png" });
        }

        content.Add(new JsonObject { ["type"] = "text", ["text"] = outcome.Payload.ToJsonString() });
        return new JsonObject
        {
            ["content"] = content,
            ["structuredContent"] = outcome.Payload.DeepClone(),
            ["isError"] = outcome.IsError,
        };
    }

    private static JsonObject SuccessResponse(JsonNode? id, JsonObject result) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        };

    internal static JsonObject CreateErrorResponse(JsonNode? id, int code, string message) =>
        ErrorResponse(id, code, message);

    private static JsonObject ErrorResponse(JsonNode? id, int code, string message) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            },
        };

    private static string ResolveServerVersion()
    {
        var info = typeof(McpSessionHandler).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            return info;
        }

        return typeof(McpSessionHandler).Assembly.GetName().Version?.ToString() ?? "0.1.0";
    }
}
