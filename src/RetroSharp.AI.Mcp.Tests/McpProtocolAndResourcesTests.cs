namespace RetroSharp.AI.Mcp.Tests;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.AI.Mcp;
using RetroSharp.TestSupport;
using Xunit;

public sealed class McpProtocolAndResourcesTests
{
    [Fact]
    public async Task Stdio_lifecycle_handles_initialize_notifications_ping_and_all_dynamic_resources()
    {
        var assetsRoot = McpTestFixtures.CreateTempAssetsDir();
        try
        {
            var manifest = McpTestFixtures.LoadManifest();
            await using var ram = new InMemoryEmulatorTransport();
            TestFixtures.InitializeValidMailbox(ram, tick: 42);

            // Populate hero struct and dialogue state in RAM
            ram.WriteUInt16(TestFixtures.HeroXAddress, unchecked((ushort)(short)128));
            ram.WriteUInt16(TestFixtures.HeroYAddress, unchecked((ushort)(short)-16));
            ram.WriteByte(TestFixtures.HeroHpAddress, 9);
            ram.WriteByte(TestFixtures.HeroFacingAddress, 2); // South
            ram.WriteByte(TestFixtures.DlgStateAddress, 1); // WaitingAI
            ram.WriteByte(TestFixtures.DlgReqSeqAddress, 3);
            ram.WriteByte(TestFixtures.DlgReqKindAddress, 1); // Talk

            var clock = new FakeAIHostClock();
            var memory = new EpisodicMemoryStore(clock: clock);
            memory.Add("Met Pip at the north gate.", game: 1, "story");

            await using var runtime = new AIHostRuntime(manifest, ram, memory, assetsRoot, clock: clock);
            await runtime.ConnectAsync();
            var handler = new McpSessionHandler(await McpStdioClient.ConsoleAsync(runtime, ram));

            var responses = await McpTestFixtures.RunStdioBatchAsync(
                handler,
                McpTestFixtures.Request(1, "initialize", new JsonObject { ["protocolVersion"] = "2024-11-05" }),
                McpTestFixtures.Notification("notifications/initialized"),
                McpTestFixtures.Request(2, "ping"),
                McpTestFixtures.Request(3, "resources/list"),
                McpTestFixtures.Request(4, "resources/read", new JsonObject { ["uri"] = "game://state" }),
                McpTestFixtures.Request(5, "resources/read", new JsonObject { ["uri"] = "game://state/hero" }),
                McpTestFixtures.Request(6, "resources/read", new JsonObject { ["uri"] = "game://world" }),
                McpTestFixtures.Request(7, "resources/read", new JsonObject { ["uri"] = "game://prompts" }),
                McpTestFixtures.Request(8, "resources/read", new JsonObject { ["uri"] = "game://memory" }));

            // Notification produces no response -> exactly 8 responses for 8 requests
            Assert.Equal(8, responses.Count);
            var byId = responses.ToDictionary(r => r["id"]!.GetValue<int>());

            // 1. initialize
            var initResult = byId[1]["result"]!.AsObject();
            Assert.Equal("2024-11-05", initResult["protocolVersion"]!.GetValue<string>());
            Assert.Equal("retrosharp-ai-mcp", initResult["serverInfo"]!["name"]!.GetValue<string>());
            Assert.NotNull(initResult["capabilities"]!["resources"]);
            Assert.NotNull(initResult["capabilities"]!["tools"]);

            // 2. ping
            Assert.NotNull(byId[2]["result"]!.AsObject());

            // 3. resources/list
            var uris = byId[3]["result"]!["resources"]!.AsArray()
                .Select(n => n!["uri"]!.GetValue<string>())
                .ToArray();
            Assert.Equal(
                new[] { "game://state", "game://state/hero", "game://state/foes", "game://world", "game://prompts", "game://memory" },
                uris);

            // 4. game://state
            var stateJson = JsonNode.Parse(byId[4]["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
            Assert.True(stateJson["running"]!.GetValue<bool>());
            Assert.Equal(42, stateJson["tick"]!.GetValue<int>());
            Assert.Equal("South", stateJson["resources"]!["hero"]!["facing"]!.GetValue<string>());
            Assert.Equal(9, stateJson["resources"]!["hero"]!["hp"]!.GetValue<int>());
            Assert.Equal("WaitingAI", stateJson["dialogue"]!["state"]!.GetValue<string>());
            Assert.True(stateJson["dialogue"]!["hasPendingRequest"]!.GetValue<bool>());

            // 5. game://state/hero
            var heroJson = JsonNode.Parse(byId[5]["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
            Assert.Equal("hero", heroJson["name"]!.GetValue<string>());
            Assert.Equal(128, heroJson["value"]!["x"]!.GetValue<int>());
            Assert.Equal(-16, heroJson["value"]!["y"]!.GetValue<int>());
            Assert.Equal("South", heroJson["value"]!["facing"]!.GetValue<string>());

            // 6. game://world
            var worldJson = JsonNode.Parse(byId[6]["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
            var scene = Assert.Single(worldJson["scenes"]!.AsArray())!.AsObject();
            Assert.Equal("Village", scene["name"]!.GetValue<string>());
            Assert.Equal("Emberwick", scene["properties"]!["region"]!.GetValue<string>());
            Assert.Equal("NorthGate", scene["objectLayers"]![0]!["objects"]![0]!["name"]!.GetValue<string>());

            // 7. game://prompts (inline + file resolved via assetsRoot)
            var promptsJson = JsonNode.Parse(byId[7]["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
            var prompts = promptsJson["prompts"]!.AsArray();
            Assert.Equal(2, prompts.Count);
            Assert.Equal("You are Pip, a helpful 8-bit companion.", prompts[0]!["text"]!.GetValue<string>());
            Assert.Equal("Emberwick rests beside the Whispering Woods.", prompts[1]!["text"]!.GetValue<string>());

            // 8. game://memory
            var memoryJson = JsonNode.Parse(byId[8]["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
            var entry = Assert.Single(memoryJson["entries"]!.AsArray())!.AsObject();
            Assert.Equal("Met Pip at the north gate.", entry["note"]!.GetValue<string>());
            Assert.Equal("story", entry["tag"]!.GetValue<string>());
        }
        finally
        {
            Directory.Delete(assetsRoot, recursive: true);
        }
    }

    [Fact]
    public async Task JsonRpc_errors_and_discovery_before_the_rom_boots_say_what_the_host_read()
    {
        var assetsRoot = McpTestFixtures.CreateTempAssetsDir();
        try
        {
            var manifest = McpTestFixtures.LoadManifest();
            // Do NOT initialize RAM mailbox -> emulator not booted yet!
            await using var ram = new InMemoryEmulatorTransport();
            var clock = new FakeAIHostClock();
            var memory = new EpisodicMemoryStore(clock: clock);

            await using var runtime = new AIHostRuntime(manifest, ram, memory, assetsRoot, clock: clock);
            var handler = new McpSessionHandler(await McpStdioClient.ConsoleAsync(runtime, ram));

            var responses = await McpTestFixtures.RunStdioBatchAsync(
                handler,
                "{not valid json",
                "[]",
                """{"jsonrpc":"1.0","id":99,"method":"ping"}""",
                McpTestFixtures.Request(1, "unknown/method"),
                McpTestFixtures.Request(2, "resources/read", new JsonObject { ["uri"] = "game://state/does_not_exist" }),
                McpTestFixtures.Request(3, "resources/read"),
                McpTestFixtures.Request(4, "initialize", new JsonObject { ["protocolVersion"] = "2099-01-01" }),
                McpTestFixtures.Request(5, "resources/list"),
                McpTestFixtures.Request(6, "tools/list"),
                McpTestFixtures.Request(7, "resources/read", new JsonObject { ["uri"] = "game://world" }),
                McpTestFixtures.Request(8, "resources/read", new JsonObject { ["uri"] = "game://prompts" }),
                McpTestFixtures.Request(9, "resources/read", new JsonObject { ["uri"] = "game://memory" }),
                McpTestFixtures.Request(10, "resources/read", new JsonObject { ["uri"] = "game://state" }));

            Assert.Equal(13, responses.Count);
            var nullIdErrors = responses.Where(r => r["id"] is null).Select(r => r["error"]!["code"]!.GetValue<int>()).ToArray();
            Assert.Contains(-32700, nullIdErrors);
            Assert.Contains(-32600, nullIdErrors);

            var byId = responses.Where(r => r["id"] is not null).ToDictionary(r => r["id"]!.GetValue<int>());
            Assert.Equal(-32600, byId[99]["error"]!["code"]!.GetValue<int>());
            Assert.Equal(-32601, byId[1]["error"]!["code"]!.GetValue<int>());
            Assert.Equal(-32603, byId[2]["error"]!["code"]!.GetValue<int>());
            Assert.StartsWith("No game of the catalog runs on the console", byId[2]["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Equal(-32602, byId[3]["error"]!["code"]!.GetValue<int>());

            // Unknown protocol version negotiates to latest supported version
            Assert.Equal("2025-06-18", byId[4]["result"]!["protocolVersion"]!.GetValue<string>());

            // Before the host recognizes the console's game, it has no tool, and game://state alone, which says what it read
            Assert.Equal("game://state", Assert.Single(byId[5]["result"]!["resources"]!.AsArray())!["uri"]!.GetValue<string>());
            Assert.Empty(byId[6]["result"]!["tools"]!.AsArray());
            Assert.All([byId[7], byId[8], byId[9]], response => Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>()));
            var state = JsonNode.Parse(byId[10]["result"]!["contents"]![0]!["text"]!.GetValue<string>())!;
            Assert.False(state["connected"]!.GetValue<bool>());
            Assert.Contains("read {magic=0x00, version=0, buildId=0x0000}", state["recognition"]!.GetValue<string>(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(assetsRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Stdio_server_dispatches_ping_concurrently_during_wait_event_and_cancels_silently_on_notification()
    {
        var manifest = McpTestFixtures.LoadManifest();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 10);

        var enteredDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new BlockingDelayClock(enteredDelay, cancelObserved);

        await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(clock: clock), Path.GetTempPath(), clock: clock);
        await runtime.ConnectAsync();
        await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);

        // 1. Send a long-running game_wait_event (id=1) that blocks inside DelayAsync
        await mcp.SendAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 60.0 },
        }));
        await enteredDelay.Task;

        // 2. While id=1 is waiting, send ping (id=2) -> must answer immediately
        var pingResp = await mcp.RequestAsync(McpTestFixtures.Request(2, "ping"));
        Assert.Equal(2, pingResp["id"]!.GetValue<int>());
        Assert.NotNull(pingResp["result"]);

        // 3. Cancel id=1 via notifications/cancelled -> stops the waiting request and sends NO response (MCP 2025-06-18)
        await mcp.SendAsync(McpTestFixtures.Notification("notifications/cancelled", new JsonObject { ["requestId"] = 1 }));
        await cancelObserved.Task;

        // 4. Next ping (id=3) is the very next line on stdout — proving no unsolicited response was emitted for id=1
        var afterCancelResp = await mcp.RequestAsync(McpTestFixtures.Request(3, "ping"));
        Assert.Equal(3, afterCancelResp["id"]!.GetValue<int>());
        Assert.NotNull(afterCancelResp["result"]);
    }
}
