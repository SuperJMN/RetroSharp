namespace RetroSharp.AI.Mcp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.AI.Mcp;
using RetroSharp.TestSupport;
using Xunit;

public sealed class McpEventsAndMultiRoleTests
{
    // A companion reads a new game's events and then notes a moment of the game before: the note joins that game.
    [Fact]
    public async Task A_note_made_after_a_new_game_about_the_game_before_joins_that_game()
    {
        var clock = new FakeAIHostClock();
        var memory = new EpisodicMemoryStore(clock: clock);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var runtime = new AIHostRuntime(McpTestFixtures.LoadManifest(), ram, memory, Path.GetTempPath(), clock: clock);
        await runtime.ConnectAsync();
        await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);

        async Task<JsonObject> Call(int id, string name, JsonObject arguments) =>
            (await mcp.RequestAsync(McpTestFixtures.Request(id, "tools/call", new JsonObject
            {
                ["name"] = name,
                ["arguments"] = arguments,
            })))!["result"]!.AsObject();

        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        var woke = (await Call(1, "game_wait_event", new JsonObject { ["timeoutSeconds"] = 1.0 }))["structuredContent"]!.AsObject();
        Assert.Equal(
            new[] { ("HeroDied", 1), ("NewGame", 2) },
            woke["events"]!.AsArray().Select(e => (e!["name"]!.GetValue<string>(), e["game"]!.GetValue<int>())).ToArray());
        Assert.Equal(2, woke["game"]!.GetValue<int>());

        var late = await Call(2, "memory_add", new JsonObject { ["note"] = "The hero fell to the slime", ["game"] = 1 });
        Assert.Equal(1, late["structuredContent"]!["entry"]!["game"]!.GetValue<int>());
        await Call(3, "memory_add", new JsonObject { ["note"] = "A new hero woke in the village", ["game"] = 2 });
        var future = await Call(4, "memory_add", new JsonObject { ["note"] = "Not yet", ["game"] = 3 });
        Assert.True(future["isError"]!.GetValue<bool>());
        Assert.Contains("game 2", future["structuredContent"]!["error"]!.GetValue<string>(), StringComparison.Ordinal);
        var unsaid = await Call(5, "memory_add", new JsonObject { ["note"] = "Which game?" });
        Assert.True(unsaid["isError"]!.GetValue<bool>());

        // The memory shows the game being played and each archived game with its notes.
        var read = await mcp.RequestAsync(McpTestFixtures.Request(6, "resources/read", new JsonObject { ["uri"] = "game://memory" }));
        var shown = JsonNode.Parse(read!["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
        Assert.Equal(2, shown["game"]!.GetValue<int>());
        var now = Assert.Single(shown["entries"]!.AsArray())!;
        Assert.Equal(("A new hero woke in the village", 2), (now["note"]!.GetValue<string>(), now["game"]!.GetValue<int>()));
        var archived = Assert.Single(shown["archives"]!.AsArray())!.AsObject();
        Assert.Equal((1, "NewGame"), (archived["game"]!.GetValue<int>(), archived["reason"]!.GetValue<string>()));
        Assert.Equal("The hero fell to the slime", Assert.Single(archived["entries"]!.AsArray())!["note"]!.GetValue<string>());
    }

    // #4739: the lasting memories and the opinion of the player last the whole game, through a respawn, and a new game
    // starts without them, archived with the game before. A full lasting list drops nothing by itself: a lasting note is
    // refused until it names the memories it replaces, and drops or merges only those.
    [Fact]
    public async Task Lasting_memories_and_the_opinion_last_the_game_and_a_full_list_drops_only_what_a_note_replaces()
    {
        var clock = new FakeAIHostClock();
        var memory = new EpisodicMemoryStore(options: new EpisodicMemoryStoreOptions { MaxLasting = 3 }, clock: clock);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var runtime = new AIHostRuntime(McpTestFixtures.LoadManifest(), ram, memory, Path.GetTempPath(), clock: clock);
        await runtime.ConnectAsync();
        await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);
        var id = 0;

        async Task<JsonObject> Call(string name, JsonObject arguments) =>
            (await mcp.RequestAsync(McpTestFixtures.Request(++id, "tools/call", new JsonObject
            {
                ["name"] = name,
                ["arguments"] = arguments,
            })))!["result"]!.AsObject();

        async Task<JsonObject> Memory()
        {
            var read = await mcp.RequestAsync(McpTestFixtures.Request(++id, "resources/read", new JsonObject { ["uri"] = "game://memory" }));
            return JsonNode.Parse(read!["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
        }

        static IEnumerable<string> Notes(JsonNode? lasting) => lasting!.AsArray().Select(entry => entry!["note"]!.GetValue<string>());

        async Task<int> Lasting(string note, params int[] replaces)
        {
            var arguments = new JsonObject { ["note"] = note, ["game"] = 1, ["lasting"] = true };
            if (replaces.Length > 0)
            {
                arguments["replaces"] = new JsonArray([.. replaces.Select(replaced => (JsonNode?)replaced)]);
            }

            var added = await Call("memory_add", arguments);
            Assert.False(added["isError"]?.GetValue<bool>() ?? false, added.ToJsonString());
            return added["structuredContent"]!["entry"]!["id"]!.GetValue<int>();
        }

        var insult = await Lasting("The hero called me TONTA");
        var rescue = await Lasting("He saved me from the slime");
        var name = await Lasting("He named me Lyra");
        var count = await Call("memory_add", new JsonObject { ["note"] = "He picked a flower", ["game"] = 1 });
        Assert.Equal((1, 3), (count["structuredContent"]!["count"]!.GetValue<int>(), count["structuredContent"]!["lastingCount"]!.GetValue<int>()));
        await Call("memory_opinion", new JsonObject { ["opinion"] = "Rude, but he saved me", ["game"] = 1 });

        var full = await Call("memory_add", new JsonObject { ["note"] = "He gave me a flower", ["game"] = 1, ["lasting"] = true });
        Assert.True(full["isError"]!.GetValue<bool>());
        Assert.Contains("replaces", full["structuredContent"]!["error"]!.GetValue<string>(), StringComparison.Ordinal);
        var unknown = await Call("memory_add", new JsonObject { ["note"] = "He gave me a flower", ["game"] = 1, ["lasting"] = true, ["replaces"] = new JsonArray(insult, 99) });
        Assert.True(unknown["isError"]!.GetValue<bool>());
        var kept = await Memory();
        Assert.Equal(["The hero called me TONTA", "He saved me from the slime", "He named me Lyra"], Notes(kept["lasting"]));
        Assert.Equal(3, kept["lastingLimit"]!.GetValue<int>());

        await Lasting("He called me silly, then gave me a flower", insult);
        await Lasting("He saved me from the slime and named me Lyra", rescue, name);
        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied
        await Call("game_wait_event", new JsonObject { ["timeoutSeconds"] = 1.0 });
        var respawned = await Memory();
        Assert.Equal(["He called me silly, then gave me a flower", "He saved me from the slime and named me Lyra"], Notes(respawned["lasting"]));
        Assert.Equal("Rude, but he saved me", respawned["opinion"]!.GetValue<string>());

        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        await Call("game_wait_event", new JsonObject { ["timeoutSeconds"] = 1.0 });
        await Call("memory_opinion", new JsonObject { ["opinion"] = "Rude, but he saved me, and he died bravely", ["game"] = 1 });
        var newGame = await Memory();
        Assert.Equal(2, newGame["game"]!.GetValue<int>());
        Assert.Empty(newGame["lasting"]!.AsArray());
        Assert.Null(newGame["opinion"]);
        var archived = Assert.Single(newGame["archives"]!.AsArray())!;
        Assert.Equal(["He called me silly, then gave me a flower", "He saved me from the slime and named me Lyra"], Notes(archived["lasting"]));
        Assert.Equal("Rude, but he saved me, and he died bravely", archived["opinion"]!.GetValue<string>());
    }

    // A 16-pixel hero at (24, 24), by the village's pond (pixels 16..40, 16..32): it is around him, or, when the game
    // declares his facing and he faces up, ahead of him.
    [Theory]
    [InlineData(false, new[] { "water" }, null)]
    [InlineData(true, null, new[] { "water" })]
    public async Task Game_wait_event_wakes_on_an_observation_of_the_player(bool facingUp, string[]? terrain, string[]? ahead)
    {
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true, includeFacing: facingUp);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 100);
        ram.WriteUInt16(TestFixtures.HeroXAddress, 24);
        ram.WriteUInt16(TestFixtures.HeroYAddress, 24);
        ram.WriteByte(TestFixtures.PlayerFacingAddress, 1); // Up
        ram.WriteUInt16(TestFixtures.CompanionXAddress, 100);
        var clock = TestFixtures.RunningGameClock(ram);
        var assetsDir = TestFixtures.CreateTempEmberAssetsDir();
        try
        {
            await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(clock: clock), assetsDir, clock: clock);
            await runtime.ConnectAsync();
            await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);

            var response = await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
            {
                ["name"] = "game_wait_event",
                ["arguments"] = new JsonObject { ["timeoutSeconds"] = 20.0 },
            }));

            var payload = response!["result"]!["structuredContent"]!.AsObject();
            Assert.Equal("observation", payload["reason"]!.GetValue<string>());
            var observation = Assert.Single(payload["syntheticEvents"]!.AsArray())!;
            Assert.Equal("player_idle", observation["name"]!.GetValue<string>());
            Assert.Equal(terrain, observation["terrain"]?.AsArray().Select(name => name!.GetValue<string>()).ToArray());
            Assert.Equal(ahead, observation["ahead"]?.AsArray().Select(name => name!.GetValue<string>()).ToArray());
            Assert.True(observation["holds"]!.GetValue<bool>());
            Assert.Equal(0.0, observation["ageSeconds"]!.GetValue<double>());
        }
        finally
        {
            Directory.Delete(assetsDir, recursive: true);
        }
    }

    // The game drew two wells, tiles its tileset marks notable, apart, at pixels (96..104, 80..88), where the hero stands,
    // and (112..120, 80..88): two things, both found at once and both listed by game://state while he stays by them.
    [Fact]
    public async Task Game_wait_event_wakes_on_the_notable_things_the_player_comes_upon_naming_each()
    {
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true, includeWorld: true);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 100);
        ram.WriteUInt16(TestFixtures.HeroXAddress, 100);
        ram.WriteUInt16(TestFixtures.HeroYAddress, 80);
        ram.WriteUInt16(TestFixtures.CompanionXAddress, 300);
        ram.WriteBytes(TestFixtures.TileChangesAddress, [2, 12, 10, 3, 14, 10, 3]);
        var clock = TestFixtures.RunningGameClock(ram);
        var assetsDir = TestFixtures.CreateTempEmberAssetsDir();
        try
        {
            await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(clock: clock), assetsDir, clock: clock);
            await runtime.ConnectAsync();
            await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);

            var response = await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
            {
                ["name"] = "game_wait_event",
                ["arguments"] = new JsonObject { ["timeoutSeconds"] = 1.0 },
            }));

            var payload = response!["result"]!["structuredContent"]!.AsObject();
            var state = await ReadStateAsync(mcp, 2);

            Assert.Equal("observation", payload["reason"]!.GetValue<string>());
            Assert.Equal(
                [("player_finds", "well", true), ("player_finds", "well", true)],
                payload["syntheticEvents"]!.AsArray().Select(found => (found!["name"]!.GetValue<string>(), found["thing"]!.GetValue<string>(), found["holds"]!.GetValue<bool>())));
            Assert.Equal(
                [("player_finds", "well"), ("player_finds", "well")],
                state["observations"]!.AsArray().Select(held => (held!["name"]!.GetValue<string>(), held["thing"]!.GetValue<string>())));
        }
        finally
        {
            Directory.Delete(assetsDir, recursive: true);
        }
    }

    // A client about to react to an observation seconds after it was made reads game://state: the hero who stood still
    // is listed there while he stands, with the observation's age, and is gone once he walks on.
    [Fact]
    public async Task Game_state_lists_the_observations_that_still_hold()
    {
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 100);
        ram.WriteUInt16(TestFixtures.HeroXAddress, 300);
        ram.WriteUInt16(TestFixtures.CompanionXAddress, 100);
        var clock = TestFixtures.RunningGameClock(ram);
        var assetsDir = TestFixtures.CreateTempEmberAssetsDir();
        try
        {
            await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(clock: clock), assetsDir, clock: clock);
            await runtime.ConnectAsync();
            await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);
            await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
            {
                ["name"] = "game_wait_event",
                ["arguments"] = new JsonObject { ["timeoutSeconds"] = 20.0 },
            }));

            // The background loop keeps sampling while the client thinks.
            TestFixtures.Pass(clock, ram, TimeSpan.FromSeconds(5));
            await runtime.ServiceStepAsync();
            var standing = await ReadStateAsync(mcp, 2);
            ram.WriteUInt16(TestFixtures.HeroXAddress, 304);
            TestFixtures.Pass(clock, ram, TimeSpan.FromSeconds(1));
            await runtime.ServiceStepAsync();
            var walking = await ReadStateAsync(mcp, 3);

            var held = Assert.Single(standing["observations"]!.AsArray())!;
            Assert.Equal("player_idle", held["name"]!.GetValue<string>());
            Assert.Equal(5.0, held["ageSeconds"]!.GetValue<double>());
            Assert.Empty(walking["observations"]!.AsArray());
        }
        finally
        {
            Directory.Delete(assetsDir, recursive: true);
        }
    }

    private static async Task<JsonObject> ReadStateAsync(McpStdioClient mcp, int id)
    {
        var response = await mcp.RequestAsync(McpTestFixtures.Request(id, "resources/read", new JsonObject { ["uri"] = "game://state" }));
        return JsonNode.Parse(response!["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
    }

    // A crashed or paused emulator still holds the ROM's mailbox, but its tick no longer moves.
    [Fact]
    public async Task Game_wait_event_and_game_state_report_a_frozen_game_as_not_running()
    {
        await using var ram = TestFixtures.CreateInitializedRam(tick: 100);
        var clock = new FakeAIHostClock();
        await using var runtime = new AIHostRuntime(
            TestFixtures.LoadEmberManifest(), ram, new EpisodicMemoryStore(clock: clock), Path.GetTempPath(), clock: clock);
        await runtime.ConnectAsync();
        await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);

        var wait = await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 2.0 },
        }));
        var state = await mcp.RequestAsync(McpTestFixtures.Request(2, "resources/read", new JsonObject { ["uri"] = "game://state" }));

        Assert.False(wait!["result"]!["structuredContent"]!["state"]!["running"]!.GetValue<bool>());
        Assert.False(JsonNode.Parse(state!["result"]!["contents"]![0]!["text"]!.GetValue<string>())!["running"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Game_wait_event_drains_rapid_bursts_handles_onlyDialogue_resync_and_memory_lifecycle()
    {
        var manifest = McpTestFixtures.LoadManifest();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 100);

        // Populate a Slime union case in foes.slots[0] so snapshot proves ActorSlots/union decoding
        ram.WriteByte(TestFixtures.FoesTagBase, 1); // Slime
        ram.WriteUInt16(TestFixtures.FoesSlimeXBase, 77);
        ram.WriteByte(TestFixtures.FoesSlimeHpBase, 12);

        var clock = new FakeAIHostClock();
        var memory = new EpisodicMemoryStore(clock: clock);
        memory.Add("Entered Whispering Woods", game: 1);

        await using var runtime = new AIHostRuntime(manifest, ram, memory, Path.GetTempPath(), clock: clock);
        await runtime.ConnectAsync();
        await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);

        // Emit 5 events in one burst, drain via background step, then emit 5 more (>8 ROM ring capacity total!)
        for (byte i = 0; i < 5; i++)
        {
            TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: i, arg1: 0); // HeroHurt
        }

        await runtime.ServiceStepAsync();

        for (byte i = 5; i < 10; i++)
        {
            TestFixtures.EmitRomEvent(ram, eventId: 4, arg0: i, arg1: 1); // ChestOpened
        }

        var waitResp = await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 1.0 },
        }));

        var payload = waitResp!["result"]!["structuredContent"]!.AsObject();
        Assert.Equal("event", payload["reason"]!.GetValue<string>());
        Assert.Equal(0, payload["droppedEventCount"]!.GetValue<int>());
        var events = payload["events"]!.AsArray();
        Assert.Equal(10, events.Count);
        Assert.Equal("HeroHurt", events[0]!["name"]!.GetValue<string>());
        Assert.Equal(0, events[0]!["arg0"]!.GetValue<int>());
        Assert.Equal("ChestOpened", events[9]!["name"]!.GetValue<string>());
        Assert.Equal(9, events[9]!["arg0"]!.GetValue<int>());

        // Verify decoded ActorSlots/union state in returned snapshot
        var slot0 = payload["state"]!["resources"]!["foes"]!["slots"]![0]!.AsObject();
        Assert.Equal("Slime", slot0["case"]!.GetValue<string>());
        Assert.Equal(77, slot0["value"]!["x"]!.GetValue<int>());
        Assert.Equal(12, slot0["value"]!["hp"]!.GetValue<int>());

        // HeroDied preserves episodic memory; NewGame archives and resets active memory
        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied
        await runtime.ServiceStepAsync();
        Assert.Single(memory.List());
        Assert.Empty(memory.GetArchives());

        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        await runtime.ServiceStepAsync();
        Assert.Empty(memory.List());
        Assert.Single(memory.GetArchives());

        // Drain the HeroDied + NewGame events
        var lifecycleWait = await mcp.RequestAsync(McpTestFixtures.Request(2, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 1.0 },
        }));
        Assert.Equal(
            new[] { "HeroDied", "NewGame" },
            lifecycleWait!["result"]!["structuredContent"]!["events"]!.AsArray().Select(e => e!["name"]!.GetValue<string>()).ToArray());

        // onlyDialogue ignores non-dialogue game events without losing them, and wakes on Talk request
        TestFixtures.EmitRomEvent(ram, eventId: 4, arg0: 99); // ChestOpened
        var pollSteps = 0;
        clock.OnDelay = _ =>
        {
            pollSteps++;
            if (pollSteps == 2)
            {
                ram.WriteByte(TestFixtures.DlgStateAddress, 1); // WaitingAI
                ram.WriteByte(TestFixtures.DlgReqSeqAddress, 1);
                ram.WriteByte(TestFixtures.DlgReqKindAddress, 1); // Talk
            }
        };

        var dlgWait = await mcp.RequestAsync(McpTestFixtures.Request(3, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 2.0, ["onlyDialogue"] = true },
        }));
        clock.OnDelay = null;
        var dlgPayload = dlgWait!["result"]!["structuredContent"]!.AsObject();
        Assert.Equal("dialogue", dlgPayload["reason"]!.GetValue<string>());
        Assert.True(dlgPayload["dialogue"]!["pending"]!.GetValue<bool>());
        Assert.Empty(dlgPayload["events"]!.AsArray());

        // Subsequent non-onlyDialogue wait still receives the preserved ChestOpened(99) event
        ram.WriteByte(TestFixtures.DlgRespSeqAddress, 1); // clear pending dialogue
        var preservedWait = await mcp.RequestAsync(McpTestFixtures.Request(4, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 1.0 },
        }));
        var preservedEv = Assert.Single(preservedWait!["result"]!["structuredContent"]!["events"]!.AsArray())!.AsObject();
        Assert.Equal("ChestOpened", preservedEv["name"]!.GetValue<string>());
        Assert.Equal(99, preservedEv["arg0"]!.GetValue<int>());

        // Save-state reload (backward tick jump) wakes even in onlyDialogue=true mode with state_reloaded
        ram.WriteUInt16(TestFixtures.TickAddress, 5); // backward from 100
        var resyncWait = await mcp.RequestAsync(McpTestFixtures.Request(5, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 1.0, ["onlyDialogue"] = true },
        }));
        var resyncPayload = resyncWait!["result"]!["structuredContent"]!.AsObject();
        Assert.Equal("resync", resyncPayload["reason"]!.GetValue<string>());
        var synthetic = Assert.Single(resyncPayload["syntheticEvents"]!.AsArray())!.AsObject();
        Assert.Equal("state_reloaded", synthetic["name"]!.GetValue<string>());

        // Full ROM reset (magic zeroed -> ServiceStep throws AIProtocolException -> magic restored)
        // must still emit state_reloaded on recovery instead of re-running ConnectAsync
        ram.WriteByte(TestFixtures.MagicAddress, 0);
        await Assert.ThrowsAsync<AIProtocolException>(() => runtime.ServiceStepAsync());
        Assert.False(runtime.IsConnected);
        TestFixtures.InitializeValidMailbox(ram, tick: 1);
        await runtime.ServiceStepAsync();
        Assert.True(runtime.IsConnected);

        var postResetWait = await mcp.RequestAsync(McpTestFixtures.Request(6, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 0.0 },
        }));
        Assert.Equal("resync", postResetWait!["result"]!["structuredContent"]!["reason"]!.GetValue<string>());

        // Idle timeout when no events or dialogue arrive
        var idleWait = await mcp.RequestAsync(McpTestFixtures.Request(7, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 0.2 },
        }));
        Assert.Equal("timeout", idleWait!["result"]!["structuredContent"]!["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task Background_loop_survives_startup_disconnect_obeys_session_heartbeat_and_preserves_events_on_memory_save_error()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"retrosharp-mcp-mem-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var memPath = Path.Combine(tempDir, "memory.json");
        try
        {
            var manifest = McpTestFixtures.LoadManifest();
            // Start unbooted (magic == 0)
            await using var ram = new InMemoryEmulatorTransport();
            var clock = new FakeAIHostClock();
            var memory = new EpisodicMemoryStore(memPath, clock: clock);
            memory.Add("Initial playthrough memory", game: 1);

            var logs = new StringWriter();
            var runtimeOptions = new AIHostRuntimeOptions { BackgroundPollInterval = TimeSpan.FromSeconds(1) };
            await using var runtime = new AIHostRuntime(
                manifest,
                ram,
                memory,
                Path.GetTempPath(),
                runtimeOptions: runtimeOptions,
                sessionOptions: new AIGameSessionOptions { HeartbeatInterval = TimeSpan.FromSeconds(3) },
                clock: clock,
                logWriter: logs);
            var console = new AIConsole(
                new AIGameCatalog([new AIGameBundle(Path.GetTempPath(), manifest)]),
                ram,
                (_, _) => runtime,
                runtimeOptions,
                clock,
                logs);
            await using var mcp = new McpStdioClient(new McpSessionHandler(console));

            using var loopCts = new CancellationTokenSource();
            var tick = 0;
            byte heartbeatAfterBoot = 0;
            byte heartbeatBeforeInterval = 0;
            clock.OnDelay = _ =>
            {
                tick++;
                if (tick == 2)
                {
                    // Boot the ROM after two failed startup ticks
                    TestFixtures.InitializeValidMailbox(ram, tick: 10);
                }
                else if (tick == 3)
                {
                    heartbeatAfterBoot = ram.ReadByte(TestFixtures.HostHeartbeatAddress);
                    // Replace memory.json with a directory so SaveToDiskLocked fails on NewGame archive
                    File.Delete(memPath);
                    Directory.CreateDirectory(memPath);
                    TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: 4); // HeroHurt
                    TestFixtures.EmitRomEvent(ram, eventId: 3, arg0: 0); // NewGame
                    TestFixtures.AdvanceTick(ram, 60);
                }
                else if (tick == 4)
                {
                    // 1s of game time after connect (< 3s session HeartbeatInterval): heartbeat must not have ticked yet
                    heartbeatBeforeInterval = ram.ReadByte(TestFixtures.HostHeartbeatAddress);
                    TestFixtures.AdvanceTick(ram, 60);
                }
                else if (tick == 5)
                {
                    TestFixtures.AdvanceTick(ram, 60);
                }
                else if (tick == 6)
                {
                    // 3s of game time after connect: heartbeat has ticked and loop survived memory error
                    loopCts.Cancel();
                }
            };

            await console.RunBackgroundLoopAsync(loopCts.Token);

            Assert.True(runtime.IsConnected);
            Assert.Equal((byte)1, heartbeatAfterBoot);
            Assert.Equal(heartbeatAfterBoot, heartbeatBeforeInterval);
            Assert.True(ram.ReadByte(TestFixtures.HostHeartbeatAddress) > heartbeatAfterBoot);

            // The unbooted ROM logged once (not spammed), then the game it serves, and the memory error
            var logText = logs.ToString();
            Assert.Single(logText.Split('\n'), line => line.Contains("No game of the catalog runs on the console", StringComparison.Ordinal));
            Assert.Contains("Serving 'ember.gb'", logText, StringComparison.Ordinal);
            Assert.Contains("Failed to update episodic memory", logText, StringComparison.Ordinal);

            // Despite the failed memory archive save on NewGame, neither HeroHurt nor NewGame was lost!
            clock.OnDelay = null;
            var waitResp = await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
            {
                ["name"] = "game_wait_event",
                ["arguments"] = new JsonObject { ["timeoutSeconds"] = 0.0 },
            }));
            var names = waitResp!["result"]!["structuredContent"]!["events"]!.AsArray()
                .Select(e => e!["name"]!.GetValue<string>())
                .ToArray();
            Assert.Equal(new[] { "HeroHurt", "NewGame" }, names);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Two_in_process_role_sessions_both_receive_broadcast_events_without_stealing()
    {
        var manifest = McpTestFixtures.LoadManifest();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 10);
        var clock = new FakeAIHostClock();

        await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(clock: clock), Path.GetTempPath(), clock: clock);
        await runtime.ConnectAsync();
        var console = await McpStdioClient.ConsoleAsync(runtime, ram);

        await using var companion = new McpStdioClient(new McpSessionHandler(console, "CompanionActions"));
        await using var boss = new McpStdioClient(new McpSessionHandler(console, "BossTactician"));

        TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: 7); // HeroHurt

        var compWait = await companion.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 1.0 },
        }));
        var bossWait = await boss.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
        {
            ["name"] = "game_wait_event",
            ["arguments"] = new JsonObject { ["timeoutSeconds"] = 1.0 },
        }));

        var compEv = Assert.Single(compWait!["result"]!["structuredContent"]!["events"]!.AsArray())!.AsObject();
        var bossEv = Assert.Single(bossWait!["result"]!["structuredContent"]!["events"]!.AsArray())!.AsObject();
        Assert.Equal("HeroHurt", compEv["name"]!.GetValue<string>());
        Assert.Equal("HeroHurt", bossEv["name"]!.GetValue<string>());
        Assert.Equal(7, bossEv["arg0"]!.GetValue<int>());
    }

    [Fact]
    public void Cli_parser_validates_catalog_addressing_and_the_serve_verb()
    {
        var ok = McpCliParser.Parse([
            "--catalog", "out/catalog",
            "--transport", "retroarch",
            "--host", "127.0.0.1",
            "--port", "55356",
            "--addressing", "region",
            "--frame-port", "55400",
            "--receive-timeout", "2500",
            "--memory", "state/memory",
            "--role", "CompanionActions",
            "--fallback-text", "Lyra is away.",
            "--trace", "out/trace.jsonl",
        ]);
        Assert.True(ok.IsSuccess);
        Assert.Equal("out/catalog", ok.Options!.Connection.CatalogPath);
        Assert.Equal(55356, ok.Options.Connection.Port);
        Assert.Equal(RetroArchAddressingMode.RegionZeroBased, ok.Options.Connection.AddressingMode);
        Assert.Equal(
            RetroArchAddressingMode.CoreMemory,
            McpCliParser.Parse(["--catalog", "games", "--addressing", "core-memory"]).Options!.Connection.AddressingMode);
        Assert.Equal(
            "Invalid --addressing value 'bogus'. Expected 'auto', 'bus', 'region', or 'core-memory'.",
            McpCliParser.Parse(["--catalog", "games", "--addressing", "bogus"]).Error);
        Assert.Equal(55400, ok.Options.Connection.FramePort);
        Assert.Null(McpCliParser.Parse(["--catalog", "games"]).Options!.Connection.FramePort);
        Assert.Equal("Invalid --frame-port value '0'. Expected an integer between 1 and 65535.", McpCliParser.Parse(["--catalog", "games", "--frame-port", "0"]).Error);
        Assert.Equal(TimeSpan.FromMilliseconds(2500), ok.Options.Connection.ReceiveTimeout);
        Assert.Null(McpCliParser.Parse(["--catalog", "games"]).Options!.Connection.ReceiveTimeout);
        Assert.Equal(
            "Invalid --receive-timeout value '-1'. Expected a whole number of milliseconds, 0 for no deadline.",
            McpCliParser.Parse(["--catalog", "games", "--receive-timeout", "-1"]).Error);
        Assert.Equal("state/memory", ok.Options.Connection.MemoryDirectory);
        Assert.Equal("CompanionActions", ok.Options.Connection.Role);
        Assert.Equal("Lyra is away.", ok.Options.Connection.FallbackDialogueText);
        Assert.Equal("out/trace.jsonl", ok.Options.Connection.TracePath);
        Assert.Null(ok.Options.ServeConfigurationPath);

        // Missing catalog fails
        Assert.False(McpCliParser.Parse(["--host", "127.0.0.1"]).IsSuccess);

        // serve takes the service's configuration file and nothing else: its token never comes from the command line
        var serve = McpCliParser.Parse(["serve", "service.json"]);
        Assert.True(serve.IsSuccess);
        Assert.Equal("service.json", serve.Options!.ServeConfigurationPath);
        Assert.False(McpCliParser.Parse(["serve"]).IsSuccess);
        Assert.False(McpCliParser.Parse(["serve", "service.json", "--token", "s3cret"]).IsSuccess);
        Assert.False(McpCliParser.Parse(["serve", "service.json", "--catalog", "games"]).IsSuccess);
        Assert.True(McpCliParser.Parse(["serve", "--help"]).Options!.ShowHelp);

        // Invalid transport fails
        Assert.False(McpCliParser.Parse(["--catalog", "games", "--transport", "bogus"]).IsSuccess);

        // --help succeeds cleanly
        var help = McpCliParser.Parse(["--help"]);
        Assert.True(help.IsSuccess);
        Assert.True(help.Options!.ShowHelp);
    }

    [Fact]
    public async Task Program_main_returns_zero_on_help_and_two_on_missing_arguments()
    {
        Assert.Equal(0, await Program.Main(["--help"]));
        Assert.Equal(2, await Program.Main([]));
    }
}
