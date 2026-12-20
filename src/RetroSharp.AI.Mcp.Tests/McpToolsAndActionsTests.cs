namespace RetroSharp.AI.Mcp.Tests;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.AI.Mcp;
using RetroSharp.TestSupport;
using Xunit;

public sealed class McpToolsAndActionsTests
{
    [Fact]
    public async Task Tools_list_generates_accurate_schemas_and_escalates_actor_and_builtin_collisions()
    {
        var manifest = McpTestFixtures.LoadManifest(
            includeDialogue: true,
            includeBark: true,
            includeCollidingActor: true,
            includeDuplicateSimpleNameActor: true,
            includeReservedNameCollisionActor: true);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        var clock = new FakeAIHostClock();
        await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(clock: clock), Path.GetTempPath(), clock: clock);
        var handler = new McpSessionHandler(await McpStdioClient.ConsoleAsync(runtime, ram));

        var responses = await McpTestFixtures.RunStdioBatchAsync(handler, McpTestFixtures.Request(1, "tools/list"));
        var tools = responses[0]["result"]!["tools"]!.AsArray().Select(n => n!.AsObject()).ToDictionary(t => t["name"]!.GetValue<string>());

        // Duplicate simple name CompanionActions escalates to QualifiedName prefixes (Ember.CompanionActions & Other.CompanionActions)
        Assert.Contains("ember_companion_actions_move_to", tools.Keys);
        Assert.Contains("other_companion_actions_wave", tools.Keys);
        Assert.Contains("companion_move_to", tools.Keys);
        Assert.Contains("boss_tactician_set_tactic", tools.Keys);
        // Built-in name clashes escalate cleanly: DialogueActions.Reply -> dialogue_actions_reply, Game.Memory.Add -> game_memory_add
        Assert.Contains("dialogue_actions_reply", tools.Keys);
        Assert.Contains("game_memory_add", tools.Keys);
        Assert.Contains("dialogue_reply", tools.Keys);
        Assert.Contains("dialogue_preload", tools.Keys);
        Assert.Contains("hud_bark", tools.Keys);
        Assert.Contains("game_wait_event", tools.Keys);
        Assert.Contains("memory_add", tools.Keys);
        Assert.Contains("memory_clear", tools.Keys);

        var moveSchema = tools["ember_companion_actions_move_to"]["inputSchema"]!.AsObject();
        Assert.False(moveSchema["additionalProperties"]!.GetValue<bool>());
        var props = moveSchema["properties"]!.AsObject();
        Assert.Equal("integer", props["tx"]!["type"]!.GetValue<string>());
        Assert.Equal(0, props["tx"]!["minimum"]!.GetValue<int>());
        Assert.Equal(255, props["tx"]!["maximum"]!.GetValue<int>());
        Assert.Equal(-128, props["delta"]!["minimum"]!.GetValue<int>());
        Assert.Equal(127, props["delta"]!["maximum"]!.GetValue<int>());
        Assert.Equal("boolean", props["sprint"]!["type"]!.GetValue<string>());
        Assert.Equal("string", props["dir"]!["type"]!.GetValue<string>());
        Assert.Equal(new[] { "North", "East", "South", "West" }, props["dir"]!["enum"]!.AsArray().Select(e => e!.GetValue<string>()).ToArray());
        Assert.Equal(new[] { "tx", "delta", "sprint", "dir" }, moveSchema["required"]!.AsArray().Select(r => r!.GetValue<string>()).ToArray());

        var tacticProps = tools["boss_tactician_set_tactic"]["inputSchema"]!["properties"]!.AsObject();
        Assert.Equal(0, tacticProps["aggression"]!["minimum"]!.GetValue<int>());
        Assert.Equal(65535, tacticProps["aggression"]!["maximum"]!.GetValue<int>());
        Assert.Equal(-32768, tacticProps["bias"]!["minimum"]!.GetValue<int>());
        Assert.Equal(32767, tacticProps["bias"]!["maximum"]!.GetValue<int>());

        // Ambiguous simple --role name must fail as ambiguous listing qualified names, while qualified name succeeds
        var ambiguous = Assert.Throws<AIConfigurationException>(() => new AIMcpCatalog(manifest, "CompanionActions"));
        Assert.Contains("ambiguous", ambiguous.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ember.CompanionActions", ambiguous.Message, StringComparison.Ordinal);
        Assert.Contains("Other.CompanionActions", ambiguous.Message, StringComparison.Ordinal);

        var qualifiedCatalog = new AIMcpCatalog(manifest, "Other.CompanionActions");
        Assert.Equal("Other.CompanionActions", qualifiedCatalog.ActiveRole!.QualifiedName);
        Assert.Contains(qualifiedCatalog.Tools, t => t.Name == "other_companion_actions_wave");
        Assert.DoesNotContain(qualifiedCatalog.Tools, t => t.Name == "ember_companion_actions_move_to");
    }

    [Fact]
    public async Task Calling_actor_tool_writes_mailbox_bytes_and_returns_applied_pending_and_timeout()
    {
        var manifest = McpTestFixtures.LoadManifest();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 10, appliedCmdSeq: 0);

        var clock = new FakeAIHostClock();
        var sessionOptions = new AIGameSessionOptions
        {
            CommandTimeout = TimeSpan.FromMilliseconds(45),
            CommandPollInterval = TimeSpan.FromMilliseconds(15),
        };
        await using var runtime = new AIHostRuntime(
            manifest,
            ram,
            new EpisodicMemoryStore(clock: clock),
            Path.GetTempPath(),
            sessionOptions: sessionOptions,
            clock: clock);
        await runtime.ConnectAsync();
        await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);

        // 1. Applied: simulate ROM acknowledging cmdSeq=1 with Applied(1) on first poll delay
        var romAckCalls = 0;
        clock.OnDelay = _ =>
        {
            romAckCalls++;
            if (romAckCalls == 1)
            {
                ram.WriteByte(TestFixtures.CmdResultAddress, 1); // Applied
                ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, ram.ReadByte(TestFixtures.CmdSeqAddress));
            }
        };

        var appliedResp = await mcp.RequestAsync(McpTestFixtures.Request(1, "tools/call", new JsonObject
        {
            ["name"] = "companion_move_to",
            ["arguments"] = new JsonObject
            {
                ["tx"] = 14,
                ["delta"] = -5,
                ["sprint"] = true,
                ["dir"] = "West",
            },
        }));

        Assert.NotNull(appliedResp);
        var appliedResult = appliedResp!["result"]!.AsObject();
        Assert.False(appliedResult["isError"]!.GetValue<bool>());
        var appliedPayload = appliedResult["structuredContent"]!.AsObject();
        Assert.Equal("applied", appliedPayload["status"]!.GetValue<string>());
        Assert.Equal(1, appliedPayload["commandSeq"]!.GetValue<int>());
        // Verify exact mailbox bytes written (actionId=1, args: 14, (byte)-5=0xFB, 1, West=3)
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.CmdActionIdAddress));
        Assert.Equal(new byte[] { 14, 0xFB, 1, 3 }, ram.ReadBytes(TestFixtures.CmdArgsBaseAddress, 4));

        // 2. Busy: the ROM replies cmdResult=2 (RejectedBusy) and the host holds the command
        clock.OnDelay = _ =>
        {
            ram.WriteByte(TestFixtures.CmdResultAddress, 2);
            ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, ram.ReadByte(TestFixtures.CmdSeqAddress));
        };

        var busyResp = await mcp.RequestAsync(McpTestFixtures.Request(2, "tools/call", new JsonObject
        {
            ["name"] = "companion_follow",
            ["arguments"] = new JsonObject(),
        }));
        var busyPayload = busyResp!["result"]!["structuredContent"]!.AsObject();
        Assert.Equal("held", busyPayload["status"]!.GetValue<string>());
        Assert.Equal(2, busyPayload["commandSeq"]!.GetValue<int>());

        // 3. Timeout: ROM does not advance appliedCmdSeq
        clock.OnDelay = null;
        var timeoutResp = await mcp.RequestAsync(McpTestFixtures.Request(3, "tools/call", new JsonObject
        {
            ["name"] = "companion_follow",
            ["arguments"] = new JsonObject(),
        }));
        var timeoutPayload = timeoutResp!["result"]!["structuredContent"]!.AsObject();
        Assert.Equal("timeout", timeoutPayload["status"]!.GetValue<string>());
        Assert.Equal(3, timeoutPayload["commandSeq"]!.GetValue<int>());

        // 4. Invalid argument returns MCP tool isError=true (not protocol crash)
        var invalidResp = await mcp.RequestAsync(McpTestFixtures.Request(4, "tools/call", new JsonObject
        {
            ["name"] = "companion_move_to",
            ["arguments"] = new JsonObject
            {
                ["tx"] = 10,
                ["delta"] = 0,
                ["sprint"] = false,
                ["dir"] = "Upwards",
            },
        }));
        Assert.True(invalidResp["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal(nameof(AIActionValidationException), invalidResp["result"]!["structuredContent"]!["kind"]!.GetValue<string>());
    }

    [Fact]
    public async Task Dialogue_reply_atomic_preload_hud_bark_and_memory_tools_work_and_omit_ui_tools_when_undeclared()
    {
        // First verify UI tools are omitted when manifest has no ui section
        var noUiManifest = McpTestFixtures.LoadManifest(includeDialogue: false, includeBark: false);
        await using var noUiRam = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(noUiRam);
        await using var noUiRuntime = new AIHostRuntime(noUiManifest, noUiRam, new EpisodicMemoryStore(), Path.GetTempPath(), clock: new FakeAIHostClock());
        await using var noUiMcp = await McpStdioClient.ServeAsync(noUiRuntime, noUiRam);
        var noUiList = await noUiMcp.RequestAsync(McpTestFixtures.Request(1, "tools/list"));
        var noUiNames = noUiList!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToArray();
        Assert.DoesNotContain("dialogue_reply", noUiNames);
        Assert.DoesNotContain("dialogue_preload", noUiNames);
        Assert.DoesNotContain("hud_bark", noUiNames);

        // Now test full UI manifest
        var manifest = McpTestFixtures.LoadManifest(includeDialogue: true, includeBark: true);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        var clock = new FakeAIHostClock();
        await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(clock: clock), Path.GetTempPath(), clock: clock);
        await runtime.ConnectAsync();
        await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);

        // 1. Preload while dialogue is Closed -> preloaded
        var preloadOk = await mcp.RequestAsync(McpTestFixtures.Request(10, "tools/call", new JsonObject
        {
            ["name"] = "dialogue_preload",
            ["arguments"] = new JsonObject { ["text"] = "Watch out ahead!" },
        }));
        Assert.Equal("preloaded", preloadOk!["result"]!["structuredContent"]!["status"]!.GetValue<string>());
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.DlgProactiveSeqAddress));
        Assert.True(runtime.Session.HasPendingDialoguePreload);

        // 2. Preload while dialogue modal is active (ShowingPage=2) -> maps Host RejectedBusy to "rejected_busy"
        ram.WriteByte(TestFixtures.DlgStateAddress, 2);
        var preloadBusy = await mcp.RequestAsync(McpTestFixtures.Request(11, "tools/call", new JsonObject
        {
            ["name"] = "dialogue_preload",
            ["arguments"] = new JsonObject { ["text"] = "Should not overwrite!" },
        }));
        Assert.Equal("rejected_busy", preloadBusy!["result"]!["structuredContent"]!["status"]!.GetValue<string>());
        Assert.Equal("WATCH OUT AHEAD!  ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));

        // 3. dialogue_reply clears stale preload, writes page 0, and background ServiceStep services ViewSwap
        ram.WriteByte(TestFixtures.DlgStateAddress, 1); // WaitingAI
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 5);
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 1); // Talk

        var replyResp = await mcp.RequestAsync(McpTestFixtures.Request(12, "tools/call", new JsonObject
        {
            ["name"] = "dialogue_reply",
            ["arguments"] = new JsonObject
            {
                ["pages"] = new JsonArray("Page one text", "Page two text"),
                ["options"] = new JsonArray("Yes", "No"),
            },
        }));
        var replyPayload = replyResp!["result"]!["structuredContent"]!.AsObject();
        Assert.Equal("replied", replyPayload["status"]!.GetValue<string>());
        Assert.Equal(2, replyPayload["pageCount"]!.GetValue<int>());
        Assert.False(runtime.Session.HasPendingDialoguePreload);
        Assert.Equal((byte)5, ram.ReadByte(TestFixtures.DlgRespSeqAddress));

        // ROM requests ViewSwap to page 1 (reqSeq=6, reqKind=3, reqArg=1) -> ServiceStep answers automatically
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 3);
        ram.WriteByte(TestFixtures.DlgReqArgAddress, 1);
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 6);
        await runtime.ServiceStepAsync();
        Assert.Equal((byte)6, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal("PAGE TWO TEXT     ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));

        // 4. hud_bark shows lines up to maxChars (scrolling when > cols), refuses a second while active, and rejects > maxChars
        async Task<JsonObject> Bark(int id, string text) =>
            (await mcp.RequestAsync(McpTestFixtures.Request(id, "tools/call", new JsonObject
            {
                ["name"] = "hud_bark",
                ["arguments"] = new JsonObject { ["text"] = text },
            })))!["result"]!.AsObject();

        var shown = await Bark(13, "Watch out, slimes!");
        Assert.Equal("shown", shown["structuredContent"]!["status"]!.GetValue<string>());
        Assert.Equal("WATCH OUT, SLIMES!".PadRight(60), TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 60));
        Assert.Equal("rejected_busy", (await Bark(17, "Boss ahead!"))["structuredContent"]!["status"]!.GetValue<string>());
        Assert.Equal("WATCH OUT, SLIMES!".PadRight(60), TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 60));

        // Longer than maxChars (61 chars) is a tool error without advancing barkSeq.
        var tooLong = await Bark(18, "Watch out for the slime hiding right behind the eastern bush!");
        Assert.True(tooLong["isError"]!.GetValue<bool>());
        Assert.Equal(nameof(ArgumentException), tooLong["structuredContent"]!["kind"]!.GetValue<string>());
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.BarkSeqAddress));

        // Once the first has shown, a scrolling bark in (cols, maxChars] succeeds and writes all 60 bytes.
        ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, 1);
        ram.WriteByte(TestFixtures.BarkFramesAddress, 0);
        var scrolling = await Bark(180, "Watch out for the slime hiding behind the bush");
        Assert.Equal("shown", scrolling["structuredContent"]!["status"]!.GetValue<string>());
        Assert.Equal("WATCH OUT FOR THE SLIME HIDING BEHIND THE BUSH".PadRight(60), TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 60));
        Assert.Equal((byte)2, ram.ReadByte(TestFixtures.BarkSeqAddress));

        // Once that bark finishes, one sent while the game is not in play (AIMailbox.busy) is held until it is free.
        ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, 2);
        ram.WriteByte(TestFixtures.BusyAddress, 1);
        var held = (await Bark(19, "Off we go, then!"))["structuredContent"]!;
        Assert.Equal(("held", "OFF WE GO, THEN!"), (held["status"]!.GetValue<string>(), held["text"]!.GetValue<string>()));
        Assert.Equal((byte)3, ram.ReadByte(TestFixtures.BarkSeqAddress));

        // 5. memory_add and memory_clear, which clears the game's notes, lasting memories and opinion
        var memAdd = await mcp.RequestAsync(McpTestFixtures.Request(14, "tools/call", new JsonObject
        {
            ["name"] = "memory_add",
            ["arguments"] = new JsonObject { ["note"] = "Found secret chest", ["game"] = 1, ["tag"] = "loot" },
        }));
        Assert.Equal("added", memAdd!["result"]!["structuredContent"]!["status"]!.GetValue<string>());
        Assert.Single(runtime.MemoryStore.List());

        // A tool argument the tool does not declare returns MCP tool isError=true with its kind
        var memAddUnknown = await mcp.RequestAsync(McpTestFixtures.Request(16, "tools/call", new JsonObject
        {
            ["name"] = "memory_add",
            ["arguments"] = new JsonObject { ["note"] = "Ignored", ["game"] = 1, ["mood"] = "happy" },
        }));
        Assert.True(memAddUnknown["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal(nameof(ArgumentException), memAddUnknown["result"]!["structuredContent"]!["kind"]!.GetValue<string>());
        Assert.Single(runtime.MemoryStore.List());
        runtime.MemoryStore.Add("He called me silly", game: 1, lasting: true);
        runtime.MemoryStore.SetOpinion("Rude", game: 1);

        var memClear = await mcp.RequestAsync(McpTestFixtures.Request(15, "tools/call", new JsonObject
        {
            ["name"] = "memory_clear",
            ["arguments"] = new JsonObject(),
        }));
        Assert.Equal("cleared", memClear!["result"]!["structuredContent"]!["status"]!.GetValue<string>());
        Assert.Empty(runtime.MemoryStore.List());
        Assert.Empty(runtime.MemoryStore.ListLasting());
        Assert.Null(runtime.MemoryStore.Opinion);
    }

    [Fact]
    public async Task A_reply_of_options_alone_opens_on_its_menu_and_an_option_that_does_not_fit_is_refused_instead_of_cut()
    {
        var manifest = McpTestFixtures.LoadManifest(includeDialogue: true, includeBark: true);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        var clock = new FakeAIHostClock();
        await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(clock: clock), Path.GetTempPath(), clock: clock);
        await runtime.ConnectAsync();
        await using var mcp = await McpStdioClient.ServeAsync(runtime, ram);
        ram.WriteByte(TestFixtures.DlgStateAddress, 1); // WaitingAI
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 1);
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 1); // Talk

        async Task<JsonObject> Reply(int id, JsonArray options) =>
            (await mcp.RequestAsync(McpTestFixtures.Request(id, "tools/call", new JsonObject
            {
                ["name"] = "dialogue_reply",
                ["arguments"] = new JsonObject { ["options"] = options },
            })))!["result"]!.AsObject();

        // The menu is 17 characters wide and shows 3 phrases: a wider phrase, or a fourth, is a tool error naming the limit,
        // and the reply writes nothing.
        var wide = await Reply(1, new JsonArray("Llevame a la cueva", "Espera aqui"));
        Assert.True(wide["isError"]!.GetValue<bool>());
        Assert.Contains("at most 17 characters", wide["structuredContent"]!["error"]!.GetValue<string>(), StringComparison.Ordinal);
        var many = await Reply(2, new JsonArray("Uno", "Dos", "Tres", "Cuatro"));
        Assert.True(many["isError"]!.GetValue<bool>());
        Assert.Contains("at most 3", many["structuredContent"]!["error"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal((byte)0, ram.ReadByte(TestFixtures.DlgRespSeqAddress));

        // Phrases alone answer the talk on its menu.
        var phrases = await Reply(3, new JsonArray("Llevame a la cuev", "Espera aqui"));
        Assert.Equal("replied", phrases["structuredContent"]!["status"]!.GetValue<string>());
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.DlgViewKindAddress)); // Menu
        Assert.Equal((byte)2, ram.ReadByte(TestFixtures.DlgOptionCountAddress));
        Assert.Equal("LLEVAME A LA CUEV ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
    }
}
