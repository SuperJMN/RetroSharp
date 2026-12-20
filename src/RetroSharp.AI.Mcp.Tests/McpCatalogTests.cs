namespace RetroSharp.AI.Mcp.Tests;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.TestSupport;
using Xunit;

// #4423: a host serves the game of its catalog that the console runs, recognized by the mailbox header the ROM writes.
public sealed class McpCatalogTests
{
    private const ushort OtherBuildId = 0x0B0B;

    // Two games of one catalog: Ember, with the companion's and the boss's tools, and another game, with the companion's
    // alone, its ROM writing another buildId.
    private static readonly AIManifest Ember = McpTestFixtures.LoadManifest();

    private static readonly AIManifest Other = Ember with
    {
        RomFileName = "other.gb",
        Protocol = Ember.Protocol with { BuildId = OtherBuildId },
        Actors = [Ember.Actors[0]],
    };

    [Fact]
    public async Task A_console_serves_the_tools_of_the_game_it_runs_and_of_the_next_game_of_the_catalog_it_opens()
    {
        var clock = new FakeAIHostClock();
        await using var ram = new InMemoryEmulatorTransport();
        await using var console = OpenConsole(ram, clock);
        await using var mcp = new McpStdioClient(new McpSessionHandler(console));
        Assert.NotEqual(Tools(Ember), Tools(Other));

        // The client attaches before the ROM boots: no game, no tool, until the host tells it the tools changed.
        Assert.Empty(await ListToolsAsync(mcp, 1));
        TestFixtures.InitializeValidMailbox(ram);
        await console.ServiceStepAsync();
        await ListsChangedAsync(mcp);
        Assert.Equal(Tools(Ember), await ListToolsAsync(mcp, 2));
        Assert.Equal("ember.gb", (await ReadStateAsync(mcp, 3))["romFileName"]!.GetValue<string>());

        // The ROM reboots: until it writes its header again, the console serves no game, and says what it read.
        ram.WriteByte(TestFixtures.MagicAddress, 0);
        await Assert.ThrowsAsync<AIProtocolException>(() => console.ServiceStepAsync());
        await ListsChangedAsync(mcp);
        Assert.Empty(await ListToolsAsync(mcp, 4));
        Assert.Contains("read {magic=0x00, version=1, buildId=0x4215}", (await ReadStateAsync(mcp, 5))["recognition"]!.GetValue<string>(), StringComparison.Ordinal);

        // The player opens the other game.
        TestFixtures.InitializeValidMailbox(ram, buildIdOverride: OtherBuildId);
        await console.ServiceStepAsync();
        await ListsChangedAsync(mcp);
        Assert.Equal(("other.gb", null), (console.Game!.Bundle.Name, console.Recognition));
        Assert.Equal(Tools(Other), await ListToolsAsync(mcp, 6));
        Assert.Equal("other.gb", (await ReadStateAsync(mcp, 7))["romFileName"]!.GetValue<string>());

        // Then a game of no bundle: the console serves none.
        TestFixtures.InitializeValidMailbox(ram, buildIdOverride: 0x7777);
        await Assert.ThrowsAsync<AIProtocolException>(() => console.ServiceStepAsync());
        await ListsChangedAsync(mcp);
        Assert.Empty(await ListToolsAsync(mcp, 8));
        var state = await ReadStateAsync(mcp, 9);
        Assert.False(state["connected"]!.GetValue<bool>());
        Assert.Contains("read {magic=0xA1, version=1, buildId=0x7777}", state["recognition"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_console_writes_nothing_into_the_ram_of_a_rom_it_stopped_serving()
    {
        var clock = new FakeAIHostClock();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var console = OpenConsole(ram, clock);
        await console.ServiceStepAsync();
        var session = console.Game!.Runtime.Session;

        // The player opens a game of no bundle, whose RAM holds its own data where Ember's mailbox was; the host's
        // heartbeat comes due at each of the next steps, and a client still holding Ember acts and barks on it.
        ram.WriteBytes(TestFixtures.MailboxAddress, Enumerable.Repeat((byte)0x55, Ember.Protocol.MailboxSize).ToArray());
        ram.ClearWrites();
        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<AIProtocolException>(() => console.ServiceStepAsync());
        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<AIProtocolException>(() => console.ServiceStepAsync());
        await Assert.ThrowsAsync<AIProtocolException>(() => session.ExecuteActionAsync(
            "BossTactician",
            "SetTactic",
            new Dictionary<string, object?> { ["aggression"] = 7, ["bias"] = -1 }));
        await Assert.ThrowsAsync<AIProtocolException>(() => session.ShowBarkAsync("OUCH!"));

        Assert.Null(console.Game);
        Assert.Empty(ram.Writes);
    }

    [Fact]
    public async Task A_console_running_a_rom_of_no_bundle_says_which_header_it_read_and_which_bundles_it_tried()
    {
        var clock = new FakeAIHostClock();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, buildIdOverride: 0x7777);
        await using var console = OpenConsole(ram, clock);
        await using var mcp = new McpStdioClient(new McpSessionHandler(console));

        var state = await ReadStateAsync(mcp, 1);

        Assert.False(state["connected"]!.GetValue<bool>());
        var recognition = state["recognition"]!.GetValue<string>();
        Assert.StartsWith("No game of the catalog runs on the console", recognition, StringComparison.Ordinal);
        Assert.Contains("'ember.gb' expects {magic=0xA1, version=1, buildId=0x4215} at 0xC000", recognition, StringComparison.Ordinal);
        Assert.Contains("'other.gb' expects {magic=0xA1, version=1, buildId=0x0B0B} at 0xC000", recognition, StringComparison.Ordinal);
        Assert.Equal(2, recognition.Split("read {magic=0xA1, version=1, buildId=0x7777}").Length - 1);
        Assert.Empty(await ListToolsAsync(mcp, 2));

        var call = await mcp.RequestAsync(McpTestFixtures.Request(3, "tools/call", new JsonObject { ["name"] = "game_wait_event" }));
        Assert.Equal(recognition, call["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_wait_on_a_game_the_console_stops_serving_ends_saying_so()
    {
        var clock = new FakeAIHostClock();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var console = OpenConsole(ram, clock);
        await using var mcp = new McpStdioClient(new McpSessionHandler(console));
        Assert.NotNull(await console.GameAsync());

        // While the client waits, the player opens the other game, and the host's background step serves it.
        clock.OnDelay = _ =>
        {
            if (ram.ReadUInt16(TestFixtures.BuildIdAddress) != OtherBuildId)
            {
                TestFixtures.InitializeValidMailbox(ram, buildIdOverride: OtherBuildId);
                console.ServiceStepAsync().GetAwaiter().GetResult();
            }
        };

        var wait = await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 5.0 },
        }));

        var result = wait["result"]!.AsObject();
        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Equal(nameof(AIGameChangedException), result["structuredContent"]!["kind"]!.GetValue<string>());
        Assert.Equal("other.gb", console.Game!.Bundle.Name);
    }

    // #4429: a service's user removes the game the console runs while a client waits on it.
    [Fact]
    public async Task A_wait_on_a_game_the_catalog_stops_holding_ends_saying_so_and_the_console_serves_none()
    {
        var clock = new FakeAIHostClock();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var console = OpenConsole(ram, clock);
        await using var mcp = new McpStdioClient(new McpSessionHandler(console));
        Assert.NotNull(await console.GameAsync());

        // While the client waits, the game is removed, and the host's background step finds it gone.
        clock.OnDelay = _ =>
        {
            if (console.Catalog.Remove("ember.gb"))
            {
                console.ServiceStepAsync().GetAwaiter().GetResult();
            }
        };

        var wait = await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 5.0 },
        }));

        var result = wait["result"]!.AsObject();
        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Equal(nameof(AIGameChangedException), result["structuredContent"]!["kind"]!.GetValue<string>());
        Assert.Null(console.Game);
        Assert.Empty(await ListToolsAsync(mcp, 2));
    }

    [Fact]
    public void A_role_is_accepted_when_a_game_of_the_catalog_has_that_actor()
    {
        var boss = Ember.Actors[1].Name;
        Assert.DoesNotContain(Other.Actors, actor => actor.Name == boss);

        new AIGameCatalog([Bundle("other.gb", Other), Bundle("ember.gb", Ember)]).RequireRole(boss);
        var refused = Assert.Throws<AIConfigurationException>(() => new AIGameCatalog([Bundle("other.gb", Other)]).RequireRole(boss));

        Assert.StartsWith($"No game of the catalog has the role '{boss}'", refused.Message, StringComparison.Ordinal);

        // A service's user that registered no game yet.
        var empty = Assert.Throws<AIConfigurationException>(() => new AIGameCatalog([]).RequireRole(boss));
        Assert.Equal($"No game of the catalog has the role '{boss}': the catalog holds no game.", empty.Message);
    }

    private static AIGameBundle Bundle(string name, AIManifest manifest) => new(Path.Combine(Path.GetTempPath(), name), manifest);

    // The host tells the client, once, that the tools and the resources changed with the game the console serves.
    private static async Task ListsChangedAsync(McpStdioClient mcp)
    {
        Assert.Equal("notifications/tools/list_changed", await mcp.NextNotificationAsync());
        Assert.Equal("notifications/resources/list_changed", await mcp.NextNotificationAsync());
    }

    private static AIConsole OpenConsole(InMemoryEmulatorTransport ram, FakeAIHostClock clock)
    {
        return new AIConsole(
            new AIGameCatalog([Bundle("ember.gb", Ember), Bundle("other.gb", Other)]),
            ram,
            (bundle, memory) => new AIHostRuntime(bundle.Manifest, memory, new EpisodicMemoryStore(clock: clock), Path.GetTempPath(), clock: clock),
            clock: clock);
    }

    private static string[] Tools(AIManifest manifest) =>
        [.. new AIToolCatalog(manifest, roleFilter: null, includeWaitEvent: true).Tools.Select(tool => tool.Name)];

    private static async Task<string[]> ListToolsAsync(McpStdioClient mcp, int id) =>
        [.. (await mcp.RequestAsync(McpTestFixtures.Request(id, "tools/list")))["result"]!["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>())];

    private static async Task<JsonObject> ReadStateAsync(McpStdioClient mcp, int id)
    {
        var read = await mcp.RequestAsync(McpTestFixtures.Request(id, "resources/read", new JsonObject { ["uri"] = "game://state" }));
        return JsonNode.Parse(read["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
    }
}
