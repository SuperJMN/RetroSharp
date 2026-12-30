namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Mcp;
using RetroSharp.AI.Measure;
using RetroSharp.AI.Runner;
using RetroSharp.AI.Runner.Tests;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.AI;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Headless Game Boy validation for <c>samples/emberwick-ai</c> (#4218): proves both offline 1989 hardware fallback
/// (<c>AI.IsConnected() == false</c>) and connected <c>RetroSharp.AI</c> gameplay through <c>RetroSharp.AI.Host</c>
/// (<see cref="AIManifestLoader"/>, <see cref="AIGameSession"/>, <see cref="AIStateReader"/>,
/// <see cref="TiledWorldSummarizer"/>, <see cref="EpisodicMemoryStore"/>, and <see cref="AIToolCatalog"/>).
/// </summary>
[LongRunning]
public sealed partial class EmberwickAISampleTests
{
    private const string SampleDirRelative = "samples/emberwick-ai";
    private const string EmberwickAIFontCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>abcdefghijklmnopqrstuvwxyz";
    private const ushort Lcdc = 0xFF40;
    private const ushort SecondMap = 0x9C00;
    private const int HudRows = 2;
    private const int PlayfieldRows = 18 - HudRows;
    private const int OfflineBoxTop = PlayfieldRows - 2;
    // AIDialogue's box: six rows, the last two the HUD's, which it covers (#4284).
    private const int AIDialogueTop = PlayfieldRows + HudRows - 6;
    private const int BarkHudRow = PlayfieldRows + 1;
    // AIDialogue's keyboard: two text rows, four rows of 8 keys and the send key, ending on the box's last row.
    private const int KeyboardTop = AIDialogueTop + 6 - 7;
    // The game's Rules: the frames a hit leaves the hero unhurtable, and the frames a knockback lasts.
    private const int HurtFrames = 60;
    private const int KnockFrames = 6;
    // Rules.ApproachStopDistance, Rules.TalkStillFrames and Rules.TalkRestFrames: where Lyra stops by the hero, how long he
    // stands still before she opens a talk of her own, and the play after her talk before she may start another.
    private const int ApproachStopDistance = 24;
    private const int TalkStillFrames = 30;
    private const int TalkRestFrames = 3600;
    // Where the cave's door puts the hero in the overworld, and saves: the cave mouth, which the overworld's bat flies to.
    private static readonly (int X, int Y) CaveMouth = (320, 52);

    // The sample's in-process build and its game bundle, whose root is the host's asset root.
    private static (TargetBuild Build, AIGameBundle Bundle) CompiledSample => EmberwickAIHeadlessGame.Build(GameBoyUnderTest.Instance);

    private static string AssetRoot => CompiledSample.Bundle.Root;

    private static string WriteSampleCatalog(string directory) =>
        AIBuiltGame.WriteCatalog(CompiledSample.Build, directory);

    // #4272: A at the road sign reads it and does not swing the sword: below the sign, facing it, the hero's strike stays 0
    // on every frame until the box shows its message.
    [Fact]
    public void A_at_the_road_sign_reads_it_without_swinging_the_sword()
    {
        var session = Session.Start();
        var strike = FindFieldAddress(session.Manifest, "player", "strike");
        session.WalkTo(352, 224);
        session.Hold("up", 2);

        session.Press("a", settle: 0);
        for (var frame = 0; frame < 12; frame++)
        {
            Assert.Equal(0, session.Wram(strike));
            session.Step(1);
        }

        Assert.Equal(0, session.Wram(strike));
        Assert.True(session.ShowsCoverAtRow(OfflineBoxTop), "A at the sign opened no box.");
        AssertScreenText(session, [(2, OfflineBoxTop, "BEWARE!"), (2, OfflineBoxTop + 1, "CAVE NORTH")], blank: (0, OfflineBoxTop));
        session.AssertSafe();
    }

    [Fact]
    public void Offline_mode_keeps_villager_stationary_and_shows_classic_fallback_dialogue()
    {
        var session = Session.Start();

        Assert.False(session.IsConnected());
        var initialState = session.ReadState();
        var villager = AsStruct(initialState.Resources["villager"]);
        Assert.Equal(256, AsInt(villager["x"]));
        Assert.Equal(272, AsInt(villager["y"]));
        Assert.Equal(SceneValue(session.Manifest, "World"), AsInt(villager["room"]));

        // Walk down to row 272 and left against the villager at (256, 272): offline she blocks movement like classic Emberwick.
        session.WalkTo(272, 272);
        var beforePushX = AsInt(AsStruct(AsStruct(session.ReadState().Resources["player"])["body"])["x"]);
        session.Hold("left", 16);
        var afterPushX = AsInt(AsStruct(AsStruct(session.ReadState().Resources["player"])["body"])["x"]);
        Assert.Equal(beforePushX, afterPushX);

        // Press A facing left toward the villager: opens the classic 2-row fallback dialogue "A WAND LIES" / "EAST.", which
        // hides the HUD, as every box of the sample does (#4284).
        var mapBefore = session.BackgroundAboveHud();
        var hudBefore = session.Hud();
        session.Press("a", settle: 12);
        Assert.True(session.ShowsCoverAtRow(OfflineBoxTop), "Offline villager talk did not open the classic dialogue box.");
        AssertScreenText(session, [(2, OfflineBoxTop, "A WAND LIES"), (2, OfflineBoxTop + 1, "EAST.")], blank: (0, OfflineBoxTop));
        Assert.All(session.Hud(), shade => Assert.Equal(session.ScreenPixel(0, OfflineBoxTop * 8), shade));

        // Pressing A closes the classic fallback box and restores the room background and the HUD cleanly.
        session.Press("a", settle: 12);
        Assert.False(session.ShowsCoverAtRow(OfflineBoxTop), "Classic fallback dialogue box did not close.");
        Assert.Equal(mapBefore, session.BackgroundAboveHud());
        Assert.Equal(hudBefore, session.Hud());
        Assert.False(session.IsConnected());
        session.AssertSafe();
    }

    // #4429, roadmap #4392: the service starts with an empty catalog and a console running the ROM, which it serves no
    // game; one call registers the Game Boy bundle and the console's endpoint serves its tools, with no restart. A rebuilt
    // bundle registered again replaces the old build: the console serves the new one, and tells its clients.
    [Fact]
    public async Task A_game_registered_with_the_service_is_served_on_the_console_running_its_rom_with_no_restart()
    {
        const string Token = "s3cret-token";
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-register-");
        try
        {
            var bundle = Path.Combine(WriteSampleCatalog(Path.Combine(work.FullName, "catalog")), "emberwick-ai.gb");
            var games = McpGameRegistry.Open(Path.Combine(work.FullName, "data", "owner", "games"), TextWriter.Null);
            var session = Session.Start();
            await using var console = new AIConsole(
                games.Catalog,
                session.Transport,
                (game, memory) => new AIHostRuntime(game.Manifest, memory, new EpisodicMemoryStore(), game.Root, clock: session.Clock));
            await using var server = new McpHttpServer(
                new IPEndPoint(IPAddress.Loopback, 0),
                [new McpServiceUser("owner", Token, games, new Dictionary<string, AIConsole> { ["handheld"] = console })]);
            var address = await server.StartAsync();
            using var handheld = await McpHttpClient.OpenAsync(address, "handheld", Token);
            using var owner = new McpGamesClient(address, Token);

            Assert.Empty(await handheld.ToolNamesAsync());
            var state = await handheld.ReadResourceAsync("game://state");
            Assert.False(state["connected"]!.GetValue<bool>());
            Assert.Equal("No game of the catalog runs on the console: the catalog holds no game.", state["recognition"]!.GetValue<string>());

            using (var registered = await owner.RegisterAsync("emberwick-ai.gb", bundle))
            {
                Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
            }

            Assert.Superset(new HashSet<string> { "companion_follow", "dialogue_reply", "hud_bark", "game_wait_event", "memory_add" }, (await handheld.ToolNamesAsync()).ToHashSet());
            var first = console.Game!.Bundle;
            Assert.Equal("emberwick-ai.gb", first.Name);

            // The developer changes Lyra's prompt and registers the rebuilt bundle: the console serves the new build.
            using var stream = await handheld.SendAsync(HttpMethod.Get);
            using var events = new StreamReader(await stream.Content.ReadAsStreamAsync());
            var companionPrompt = Directory.GetFiles(bundle, "companion.md", SearchOption.AllDirectories).Single();
            File.AppendAllText(companionPrompt, "\nLyra was rebuilt.");
            using (var rebuilt = await owner.RegisterAsync("emberwick-ai.gb", bundle))
            {
                Assert.Equal(HttpStatusCode.OK, rebuilt.StatusCode);
            }

            Assert.Equal<string[]>(["emberwick-ai.gb"], await owner.NamesAsync());
            var prompts = (await handheld.ReadResourceAsync("game://prompts"))["prompts"]!.AsArray();
            Assert.EndsWith("Lyra was rebuilt.", prompts.Single(prompt => prompt!["role"]!.GetValue<string>() == "CompanionActions")!["text"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.NotSame(first, console.Game!.Bundle);
            Assert.Same(Assert.Single(games.Catalog.Bundles), console.Game.Bundle);
            Assert.Equal("notifications/tools/list_changed", (await McpHttpClient.ReadEventAsync(events))!["method"]!.GetValue<string>());
            Assert.Contains("companion_follow", await handheld.ToolNamesAsync());
            session.AssertSafe();
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // #4469, #4430, roadmap #4392: from the sample's CLI-built Game Boy ROM and its bundle beside it, one command
    // (`retrosharp-ai-mcp deploy`) registers the bundle with a service whose catalog is empty and puts the ROM in the
    // handheld's folder; the handheld's RetroArch, in its menu until it opens that ROM, then gets the game's tools from
    // the service, with no other step.
    [Fact]
    public async Task Deploy_registers_the_sample_with_the_service_and_the_rom_it_puts_in_the_device_folder_gets_the_games_tools()
    {
        const string Token = "s3cret-token";
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-deploy-");
        try
        {
            var games = McpGameRegistry.Open(Path.Combine(work.FullName, "data", "owner", "games"), TextWriter.Null);
            Session? running = null;
            var retroArch = new HeadlessEmulatorTransport(
                address => running?.Wram((ushort)address) ?? 0,
                (address, value) => running?.SetWram((ushort)address, (byte)value),
                () => running?.KeepHeartbeatAlive());
            await using var console = new AIConsole(
                games.Catalog,
                retroArch,
                (game, memory) => new AIHostRuntime(game.Manifest, memory, new EpisodicMemoryStore(), game.Root, clock: running!.Clock));
            await using var server = new McpHttpServer(
                new IPEndPoint(IPAddress.Loopback, 0),
                [new McpServiceUser("owner", Token, games, new Dictionary<string, AIConsole> { ["handheld"] = console })]);
            var address = await server.StartAsync();
            var device = Directory.CreateDirectory(Path.Combine(work.FullName, "handheld")).FullName;
            var rom = Path.Combine(work.FullName, "bin", "emberwick-ai.gb");
            Directory.CreateDirectory(Path.GetDirectoryName(rom)!);
            File.WriteAllBytes(rom, CompiledSample.Build.Rom);
            WriteSampleCatalog(rom + AIGameBundle.CatalogSuffix);
            var log = new StringWriter();

            var parsed = McpCliParser.Parse(["deploy", "--copy-to", device, rom]);
            Assert.True(parsed.IsSuccess, parsed.Error);
            var exit = await DeployCommand.RunAsync(
                parsed.Options!.Deploy!,
                log,
                log,
                name => name switch
                {
                    DeployCommand.ServiceVariable => address.ToString(),
                    DeployCommand.TokenVariable => Token,
                    _ => null,
                });

            Assert.True(exit == 0, log.ToString());
            running = Session.Start(File.ReadAllBytes(Path.Combine(device, "emberwick-ai.gb")), Assert.Single(games.Catalog.Bundles).Manifest);
            using var handheld = await McpHttpClient.OpenAsync(address, "handheld", Token);
            Assert.Superset(new HashSet<string> { "companion_follow", "dialogue_reply", "hud_bark", "game_wait_event", "memory_add" }, (await handheld.ToolNamesAsync()).ToHashSet());
            Assert.Equal("emberwick-ai.gb", console.Game!.Bundle.Name);
            running.AssertSafe();
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // #4394, roadmap #4392: the service, over a catalog holding the Game Boy bundle, serves two consoles that run the ROM
    // headless, each at its own endpoint and only to a client with the token: each console's game is recognized by its
    // mailbox header, a runner on each console answers only its own console's talk (#4395), a command sent to one console
    // does not reach the other, and neither does a memory note.
    [Fact]
    public async Task The_service_serves_two_consoles_running_the_rom_each_with_its_own_game_and_memory()
    {
        const string Token = "s3cret-token";
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-service-");
        try
        {
            var gamesDirectory = WriteSampleCatalog(Path.Combine(work.FullName, "games"));
            var games = new McpGameRegistry(gamesDirectory, AIGameCatalog.Load(gamesDirectory));
            var onHandheld = Session.Start();
            var onPc = Session.Start();
            AIConsole Console(Session session) => new(
                games.Catalog,
                session.Transport,
                (bundle, memory) => new AIHostRuntime(bundle.Manifest, memory, new EpisodicMemoryStore(), bundle.Root, clock: session.Clock));
            await using var handheldConsole = Console(onHandheld);
            await using var pcConsole = Console(onPc);
            await using var server = new McpHttpServer(
                new IPEndPoint(IPAddress.Loopback, 0),
                [new McpServiceUser("owner", Token, games, new Dictionary<string, AIConsole> { ["handheld"] = handheldConsole, ["pc"] = pcConsole })]);
            var address = await server.StartAsync();

            using var stranger = new McpHttpClient(address, "handheld", token: null);
            using (var refused = await stranger.InitializeAsync())
            {
                Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            }

            using var handheld = await McpHttpClient.OpenAsync(address, "handheld", Token);
            using var pc = await McpHttpClient.OpenAsync(address, "pc", Token);
            Assert.Superset(new HashSet<string> { "companion_follow", "dialogue_reply", "hud_bark", "game_wait_event", "memory_add" }, (await handheld.ToolNamesAsync()).ToHashSet());
            Assert.Superset(new HashSet<string> { "companion_follow", "dialogue_reply", "hud_bark", "game_wait_event", "memory_add" }, (await pc.ToolNamesAsync()).ToHashSet());
            Assert.Equal("emberwick-ai.gb", handheldConsole.Game?.Bundle.Name);
            Assert.Equal("emberwick-ai.gb", pcConsole.Game?.Bundle.Name);

            // #4395: each console's companion is a runner, an MCP client of the console's endpoint with a scripted model.
            // The hero talks to Lyra on both: the handheld's model replies, the PC's never answers, so once its timeout
            // passes its runner commits the fallback. Each box shows its own console's line.
            using var http = new HttpClient();
            await using var handheldClient = new McpHttpConsoleClient(http, new Uri(address, "consoles/handheld/mcp?role=CompanionActions"), Token);
            await using var pcClient = new McpHttpConsoleClient(http, new Uri(address, "consoles/pc/mcp?role=CompanionActions"), Token);
            async Task<AutonomousGameRunner> Runner(McpConsoleClient client, ILlmDriver model) =>
                await AutonomousGameRunner.OpenAsync(
                    client,
                    model,
                    new RunnerOptions { LlmTimeout = TimeSpan.FromMilliseconds(200), FallbackDialogueText = "LYRA IS AWAY." })
                ?? throw new InvalidOperationException($"The service serves no game at {client.Server}.");
            var handheldModel = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(
                Text: null,
                ToolCalls: [new LlmToolCall("reply", "dialogue_reply", new JsonObject { ["text"] = "Hello, handheld!" })],
                FinishReason: "tool_calls")));
            var silentModel = new StubLlmDriver(async (_, cancellation) =>
            {
                var never = new TaskCompletionSource<LlmResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var cancelled = cancellation.Register(() => never.TrySetCanceled(cancellation));
                return await never.Task;
            });
            var handheldRunner = await Runner(handheldClient, handheldModel);
            var pcRunner = await Runner(pcClient, silentModel);
            foreach (var session in (Session[])[onHandheld, onPc])
            {
                session.WalkTo(280, 272);
                session.Hold("left", 2);
                session.Press("a", settle: 1);
            }

            var replied = await handheldRunner.RunTurnAsync();
            var fellBack = await pcRunner.RunTurnAsync();
            Assert.Equal((true, false, "Talk"), (replied.DialogueReplied, replied.UsedFallbackDialogue, replied.Wait["dialogue"]!["reqKind"]!.GetValue<string>()));
            Assert.Equal((true, true, "Talk"), (fellBack.DialogueReplied, fellBack.UsedFallbackDialogue, fellBack.Wait["dialogue"]!["reqKind"]!.GetValue<string>()));
            onHandheld.Step(12);
            onPc.Step(12);
            AssertScreenText(onHandheld, [(1, AIDialogueTop, "Hello, handheld!  ")], blank: (0, AIDialogueTop));
            AssertScreenText(onPc, [(1, AIDialogueTop, "LYRA IS AWAY.     ")], blank: (0, AIDialogueTop));
            foreach (var session in (Session[])[onHandheld, onPc])
            {
                session.Hold("b", 2);
                session.Step(12);
            }

            // A command sent to the handheld moves its Lyra, and the PC's stays as she was.
            static string LyrasMode(Session session) => AsEnumName(AsStruct(session.ReadState().Resources["villager"])["mode"]);
            Assert.Equal(("Stay", "Stay"), (LyrasMode(onHandheld), LyrasMode(onPc)));
            Assert.Equal("applied", (await handheld.CallToolAsync("companion_follow"))["status"]!.GetValue<string>());
            onPc.Step(30);
            Assert.Equal(("Follow", "Stay"), (LyrasMode(onHandheld), LyrasMode(onPc)));

            // A note written through the handheld is in its memory, and not in the PC's.
            var game = (await handheld.ReadResourceAsync("game://memory"))["game"]!.GetValue<int>();
            await handheld.CallToolAsync("memory_add", new JsonObject { ["note"] = "The hero asked about the cave.", ["game"] = game });
            var remembered = Assert.Single((await handheld.ReadResourceAsync("game://memory"))["entries"]!.AsArray());
            Assert.Equal("The hero asked about the cave.", remembered!["note"]!.GetValue<string>());
            Assert.Empty((await pc.ReadResourceAsync("game://memory"))["entries"]!.AsArray());
            onHandheld.AssertSafe();
            onPc.AssertSafe();
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // #4364: the player comes first. The hero stands by Lyra, and the runner's model is thinking about an observation of
    // him (a call that only ends when it is cancelled) when he talks to her: the runner abandons that call, and the call
    // that answers him starts at once, so the reply is in the box one model latency after the talk, where waiting for
    // the first call would have cost its whole timeout. The abandoned call's answer, which lands as it is cancelled,
    // asked for a bark, a move and a talk: none happens.
    [Fact]
    public async Task A_talk_while_the_model_thinks_about_an_observation_is_answered_one_model_latency_later_and_that_call_runs_nothing()
    {
        const int ModelLatencyFrames = 90;
        // The wait beside the call polls every 50 ms (3 frames), and the reply's write takes the frames of its commit.
        const int HostFrames = 12;
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-first-");
        try
        {
            var session = Session.Start();
            var dialogue = session.Manifest.Ui!.Dialogue!;
            var (served, service) = Serve(session, work);
            await using var console = served;
            await using var server = service;
            var address = await server.StartAsync();
            using var http = new HttpClient();
            await using var client = new McpHttpConsoleClient(http, new Uri(address, "consoles/handheld/mcp?role=CompanionActions"), ServiceToken);

            // The game's frames, the frame the hero presses A on, and the frame the game asks for a reply on.
            var frames = 0;
            int? talkAt = null;
            int? askedAt = null;
            session.BetweenFrames = () =>
            {
                frames++;
                if (frames == talkAt)
                {
                    session.Held.Add("a");
                }

                if (frames == talkAt + 2)
                {
                    session.Held.Remove("a");
                }

                if (session.Wram(dialogue.Fields.State) == dialogue.States.WaitingAI)
                {
                    askedAt ??= frames;
                }
            };
            var lateReaction = new LlmResponse(
                Text: null,
                ToolCalls:
                [
                    new LlmToolCall("bark", "hud_bark", new JsonObject { ["text"] = "Statue or hero?" }),
                    new LlmToolCall("move", "companion_follow", []),
                    new LlmToolCall("talk", "dialogue_preload", new JsonObject { ["text"] = "Are you asleep?" }),
                ],
                FinishReason: "tool_calls");
            var model = new StubLlmDriver(async (request, cancellation) =>
            {
                var wake = JsonNode.Parse(request.Messages[^1].Text!)!;
                if (wake["dialogue"]!["pending"]!.GetValue<bool>())
                {
                    await session.Clock.DelayAsync(FrameSteppingClock.FrameTime * ModelLatencyFrames, cancellation);
                    return new LlmResponse(Text: null, ToolCalls: [new LlmToolCall("reply", "dialogue_reply", new JsonObject { ["text"] = "Hello, hero!" })], FinishReason: "tool_calls");
                }

                if (wake["reason"]!.GetValue<string>() != "observation")
                {
                    return new LlmResponse(Text: null, ToolCalls: [], FinishReason: "stop");
                }

                talkAt = frames + 30;
                var abandoned = new TaskCompletionSource<LlmResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var cancelled = cancellation.Register(() => abandoned.TrySetResult(lateReaction));
                return await abandoned.Task;
            });
            var runner = await AutonomousGameRunner.OpenAsync(client, model) ?? throw new InvalidOperationException($"The service serves no game at {client.Server}.");
            session.WalkTo(280, 272);
            session.Hold("left", 2);

            var thinking = await runner.RunTurnAsync();
            for (var turn = 0; thinking.Reason != "observation"; turn++)
            {
                Assert.True(turn < 8, "No observation of the standing hero woke the runner.");
                thinking = await runner.RunTurnAsync();
            }

            var answering = await runner.RunTurnAsync();
            var repliedAt = frames;

            Assert.True(thinking.Abandoned);
            Assert.Empty(thinking.ToolExecutions);
            Assert.Equal((true, false, "Talk"), (answering.DialogueReplied, answering.UsedFallbackDialogue, answering.Wait["dialogue"]!["reqKind"]!.GetValue<string>()));
            Assert.Single(model.Requests[^1].Messages);
            Assert.InRange(repliedAt - askedAt!.Value, ModelLatencyFrames, ModelLatencyFrames + HostFrames);
            session.Step(12);
            AssertScreenText(session, [(1, AIDialogueTop, "Hello, hero!      ")], blank: (0, AIDialogueTop));

            // The box closed, the HUD shows no bark, Lyra stays where she was and no talk of hers waits.
            session.Hold("b", 2);
            session.Step(30);
            var state = await client.ReadResourceAsync("game://state");
            Assert.Equal(("Closed", false), (state["dialogue"]!["state"]!.GetValue<string>(), state["dialogue"]!["hasPendingPreload"]!.GetValue<bool>()));
            AssertScreenText(session, [(1, BarkHudRow, "                  ")], blank: (0, BarkHudRow));
            Assert.Equal("Stay", AsEnumName(AsStruct(session.ReadState().Resources["villager"])["mode"]));
            session.AssertSafe();
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // #4364: one rule for every client. An MCP client wakes on the observation that the hero stands still; he walks on
    // while it thinks, and the bark and the move it sends then answer a moment that is over: the host refuses both with
    // status over, as it does a runner's (AutonomousGameRunnerTests), so Lyra neither barks nor moves, while the note it
    // writes in the same answer is kept.
    [Fact]
    public async Task A_bark_and_a_move_an_MCP_client_sends_after_the_idle_hero_walked_on_are_refused_as_over_and_its_note_is_kept()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-over-");
        try
        {
            var session = Session.Start();
            var (served, service) = Serve(session, work);
            await using var console = served;
            await using var server = service;
            using var client = await McpHttpClient.OpenAsync(await server.StartAsync(), "handheld", ServiceToken, role: "CompanionActions");
            session.WalkTo(280, 272);
            session.Hold("left", 2);

            var wake = await client.CallToolAsync("game_wait_event", new JsonObject { ["timeoutSeconds"] = 10 });
            for (var wait = 0; !Observed(wake).Contains("player_idle"); wait++)
            {
                Assert.True(wait < 8, "No wait woke on the idle hero.");
                wake = await client.CallToolAsync("game_wait_event", new JsonObject { ["timeoutSeconds"] = 10 });
            }

            // He walks away from her for most of a second, and the host's service samples where he is.
            session.Held.Add("right");
            await session.Clock.DelayAsync(FrameSteppingClock.FrameTime * 40);
            session.Held.Remove("right");
            await console.Game!.Runtime.ServiceStepAsync();
            var bark = await client.CallToolAsync("hud_bark", new JsonObject { ["text"] = "Statue or hero?" });
            var move = await client.CallToolAsync("companion_follow");
            var note = await client.CallToolAsync("memory_add", new JsonObject { ["note"] = "The hero stood still by me.", ["game"] = wake["game"]!.GetValue<int>() });
            session.Step(30);

            Assert.Equal("observation", wake["reason"]!.GetValue<string>());
            Assert.Equal(("over", "over", "added"), (Status(bark), Status(move), Status(note)));
            AssertScreenText(session, [(1, BarkHudRow, "                  ")], blank: (0, BarkHudRow));
            Assert.Equal("Stay", AsEnumName(AsStruct(session.ReadState().Resources["villager"])["mode"]));
            Assert.Equal("The hero stood still by me.", Assert.Single(console.Game.Runtime.MemoryStore.List()).Note);
            session.AssertSafe();
        }
        finally
        {
            work.Delete(recursive: true);
        }

        static string Status(JsonObject result) => result["status"]!.GetValue<string>();
        static IEnumerable<string> Observed(JsonObject wake) => wake["syntheticEvents"]!.AsArray().Select(synthetic => synthetic!["name"]!.GetValue<string>());
    }

    // #4431, roadmap #4392: a game in development needs no service. The runner starts the local server itself, as its child
    // over stdio, on a plain catalog holding the Game Boy bundle, against the ROM running headless behind a RetroArch
    // command port reached with --port and --addressing bus, as the debugging server's is: the hero's talk gets the scripted
    // model's reply in the box, with no service, configuration file or token. The port answers between the frames this
    // test steps, so the server waits for each answer with no deadline (--receive-timeout 0): a wall-clock one would race
    // the machine's load (#4915).
    [Fact]
    public async Task The_runner_starts_the_local_server_over_stdio_and_a_talk_gets_the_models_reply_with_no_service()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-local-");
        try
        {
            var catalog = WriteSampleCatalog(Path.Combine(work.FullName, "catalog"));
            var session = Session.Start();
            using var retroArch = new RetroArchCommandPort(session.Transport);
            session.BetweenFrames = retroArch.Serve;
            await using var client = new McpStdioConsoleClient(
                "dotnet",
                [typeof(RetroSharp.AI.Mcp.Program).Assembly.Location, "--catalog", catalog, "--port", $"{retroArch.Port}", "--addressing", "bus", "--receive-timeout", "0", "--role", "CompanionActions"]);
            var model = new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(
                Text: null,
                ToolCalls: [new LlmToolCall("reply", "dialogue_reply", new JsonObject { ["text"] = "Hello from home!" })],
                FinishReason: "tool_calls")));

            var opening = AutonomousGameRunner.OpenAsync(client, model);
            PlayUntil(session, () => opening.IsCompleted);
            var runner = await opening ?? throw new InvalidOperationException($"The local server {client.Server} serves no game.");
            PlayUntil(session, session.IsConnected);
            session.WalkTo(280, 272);
            session.Hold("left", 2);
            session.Press("a", settle: 1);
            var turn = runner.RunTurnAsync();
            PlayUntil(session, () => turn.IsCompleted);
            var replied = await turn;

            Assert.Equal((true, false, "Talk"), (replied.DialogueReplied, replied.UsedFallbackDialogue, replied.Wait["dialogue"]!["reqKind"]!.GetValue<string>()));
            session.Step(12);
            AssertScreenText(session, [(1, AIDialogueTop, "Hello from home!  ")], blank: (0, AIDialogueTop));
            session.AssertSafe();

            // #4364: a wait the client gives up, as the runner's wait for dialogue beside a model call, is cancelled on the
            // server, which takes nothing with it: a state reloaded after it (the tick moves backwards) wakes the client's
            // next wait, where a wait left running on the server would have taken it.
            void PlayFor(int looks) => PlayUntil(session, () => looks-- == 0);
            using (var givingUp = new CancellationTokenSource())
            {
                var watch = client.CallToolAsync("game_wait_event", new JsonObject { ["timeoutSeconds"] = 3600, ["onlyDialogue"] = true }, givingUp.Token);
                PlayFor(10);
                await givingUp.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch);
            }

            session.SetWord(session.Manifest.Protocol.Fields.Tick, 1);
            PlayFor(30);
            var next = client.CallToolAsync("game_wait_event", new JsonObject { ["timeoutSeconds"] = 5 });
            PlayUntil(session, () => next.IsCompleted);
            Assert.Equal("resync", (await next).Payload["reason"]!.GetValue<string>());

            // The console stops running the game, its mailbox header gone as when it resets: the local server says the
            // tools changed, which ends the runner's game, and lists none.
            var changed = await client.ToolsChangedAsync();
            session.SetWram(session.Manifest.Protocol.Fields.Magic, 0);
            PlayUntil(session, () => changed.IsCompleted);
            var listing = client.ListToolsAsync();
            PlayUntil(session, () => listing.IsCompleted);
            Assert.Empty(await listing);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // #4458, roadmap #4457: a look reads the console's video memory in one burst, beside the host's mailbox traffic. The
    // ROM runs behind a RetroArch command port that answers between frames, with the host attached over UDP as on a
    // handheld (RetroSharp.Timeline drives the host in process, where a read cannot fall between the mailbox's
    // datagrams). With a burst read of a Game Boy look every 60 frames, the host's trace, each line stamped with the
    // ROM's frame tick, is a talk's without the reads, as in
    // The_runner_starts_the_local_server_over_stdio_and_a_talk_gets_the_models_reply_with_no_service: the heartbeat
    // keeps the game connected, the Talk gets its reply in the box, and no resync or lost command shows. The port answers
    // between the frames this test steps, so the connection waits for each answer with no deadline: a wall-clock one would
    // race the machine's load (#4915), and the test serves the port until the host's loop has stopped. The console and
    // the host share this process, where the load can keep the host's loop from running while the test steps on, so the
    // console steps a frame only while a command of the host's waits for it: the frames between two heartbeats count the
    // host's exchanges, not the time the machine gives the host (#4962). It plays on until three reads have completed,
    // rather than counting those that fit in a number of frames: a read starts only once the one before it has completed,
    // which waits its turn among the host's exchanges.
    [Fact]
    public async Task A_burst_read_every_second_leaves_the_heartbeat_and_a_talk_and_its_reply_as_without_the_reads()
    {
        var with = await TalkAsync(readEvery: 60);

        // The talk's view (#4462), read as the dialogue opens, may land before or after the reply the test sends at once.
        Assert.Equal(["request Talk", "reply Hello from home!"], with.Trace.Where(line => line != "look "));
        Assert.Single(with.Trace, "look ");
        Assert.Equal(0, with.Drops);
        Assert.DoesNotMatch("Waiting|warning|error", with.Log);
        Assert.All(with.Reads, read => Assert.Equal([12, 160, 8192], read.Ranges.Select(bytes => bytes.Length)));

        // Each is the console's video memory: LCDC with the display on, and the tiles the screen shows.
        Assert.All(with.Reads, read => Assert.True((read.Ranges[0][0] & 0x80) != 0 && read.Ranges[2].Count(value => value != 0) > 1000));

        static async Task<(IReadOnlyList<string> Trace, int Drops, string Log, IReadOnlyList<AIBusRead> Reads)> TalkAsync(int readEvery)
        {
            AIBusRange[] look = [new(0xFF40, 12), new(0xFE00, 160), new(0x8000, 8192)];
            var session = Session.Start();
            session.WalkTo(280, 272);
            using var retroArch = new RetroArchCommandPort(session.Console());
            await using var connection = new RetroArchUdpConnection(
                new RetroArchUdpOptions { Port = retroArch.Port, AddressingMode = RetroArchAddressingMode.BusAddress, ReceiveTimeout = Timeout.InfiniteTimeSpan });
            var traced = new StringWriter();
            using var trace = new AIHostTrace(traced);
            var log = new StringWriter();
            await using var console = new AIConsole(
                new AIGameCatalog([CompiledSample.Bundle]),
                connection,
                (game, memory) => new AIHostRuntime(game.Manifest, memory, new EpisodicMemoryStore(), game.Root, trace: trace),
                logWriter: log);
            using var stop = new CancellationTokenSource();
            var service = Task.Run(() => console.RunBackgroundLoopAsync(stop.Token));
            var reads = new List<Task<AIBusRead>>();
            var (frames, drops, connected) = (0, 0, false);
            session.BetweenFrames = () =>
            {
                retroArch.Serve();
                frames++;
                drops += connected && !session.IsConnected() ? 1 : 0;
                connected = session.IsConnected();
                if (frames % readEvery == 0 && console.Game is { } game && reads.All(read => read.IsCompleted))
                {
                    reads.Add(game.Runtime.Session.ReadBusAsync(look));
                }
            };

            PlayUntil(session, session.IsConnected, retroArch.Asked);
            var runtime = console.Game!.Runtime;
            var catalog = new AIToolCatalog(runtime.Manifest, includeWaitEvent: false);
            session.Hold("left", 2);
            session.Press("a", settle: 1);
            PlayUntil(session, () => traced.ToString().Contains("\"event\":\"request\"", StringComparison.Ordinal), retroArch.Asked);
            var reply = AIToolExecutor.ExecuteAsync(
                runtime, runtime.CreateEventCursor(), catalog.FindTool("dialogue_reply")!, new JsonObject { ["text"] = "Hello from home!" }, catalog.FindTool);
            PlayUntil(session, () => reply.IsCompleted, retroArch.Asked);
            await reply;
            var played = frames;
            PlayUntil(session, () => frames >= played + 180 && reads.Count >= 3 && reads.All(read => read.IsCompleted), retroArch.Asked);
            AssertScreenText(session, [(1, AIDialogueTop, "Hello from home!  ")], blank: (0, AIDialogueTop));
            await stop.CancelAsync();
            session.BetweenFrames = retroArch.Serve;
            PlayUntil(session, () => service.IsCompleted, retroArch.Asked);
            await service;
            session.AssertSafe();

            var lines = traced.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!.AsObject());
            return (
                [.. lines.Select(line => $"{line["event"]} {line["kind"] ?? line["text"]}")],
                drops,
                log.ToString(),
                [.. reads.Select(read => read.Result)]);
        }
    }

    // While the offline villager's 2-row box shows, the world's sprites keep off its rows and its text, and show again
    // when it closes (#4270).
    [Fact]
    public void The_worlds_sprites_keep_off_the_villagers_box_and_show_again_when_it_closes()
    {
        var session = Session.Start();
        AssertWorldSpritesKeepOff(session, OfflineBoxTop, open: "a", close: "a");
        session.AssertSafe();
    }

    // While AIDialogue's 4-row box shows, the world's sprites keep off its rows and its text, and show again when it
    // closes (#4270).
    [Fact]
    public async Task The_worlds_sprites_keep_off_the_AI_dialogue_box_and_show_again_when_it_closes()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        Assert.True(session.IsConnected());
        AssertWorldSpritesKeepOff(session, AIDialogueTop, open: "select", close: "b");
        session.AssertSafe();
    }

    // The hero stands where the camera puts the pickups at (388, 240) and (404, 240) on the box's rows, with the companion
    // beside him; `open` opens the box, and once it asks to open the companion stands beside the pickups, under its rows:
    // on every frame the box shows, no sprite reaches its rows, and after `close` closes it the pickups and the companion
    // show on them again.
    private static void AssertWorldSpritesKeepOff(Session session, int boxTop, string open, string close)
    {
        var villagerX = FindFieldAddress(session.Manifest, "villager", "x");
        var villagerY = FindFieldAddress(session.Manifest, "villager", "y");
        var boxLine = boxTop * 8;
        session.WalkTo(384, 168, keepUnhurt: true);
        // The slime that patrols the row above recoils off the hero and walks away, half a screen from him: until it does
        // and the hurt frames keepUnhurt leaves run out, he fights, and A swings instead of talking (#4271). It keeps its
        // slot while the window shows its spawn (#4748).
        for (var frame = 0; Slime(session) is { } slime && Math.Abs(slime.X - Hero(session).X) < 80; frame++)
        {
            Assert.True(frame < 300, "The slime stayed by the hero.");
            session.Step(1, keepUnhurt: true);
        }

        session.Step(2);
        var pickups = session.SpritesReaching(boxLine);
        Assert.True(pickups > 0, "No pickup showed on the box's rows before it opened.");

        // The companion, standing where she is put while she stays, right of the hero, who walked right last and faces her.
        session.SetWord(villagerX, 400);
        session.SetWord(villagerY, 168);
        session.Press(open, settle: 0);
        session.SetWord(villagerX, 352);
        session.SetWord(villagerY, 240);
        var shown = 0;
        for (var frame = 0; frame < 30; frame++)
        {
            session.Step(1);
            shown += session.ShowsCoverAtRow(boxTop) ? 1 : 0;
            Assert.False(session.ShowsCoverAtRow(boxTop) && session.SpritesReaching(boxLine) > 0, $"A sprite showed over the box's rows on its frame {shown}.");
        }

        Assert.True(shown > 0, "The box never opened.");
        session.Press(close, settle: 4);
        Assert.False(session.ShowsCoverAtRow(boxTop), "The box did not close.");
        Assert.True(session.SpritesReaching(boxLine) > pickups, "The pickups and the companion did not show again on the box's rows.");
    }

    // A hero felled where he last saved, the cave mouth, by the bat that flies there continues standing on that save, not
    // slid off it by the felling hit's knockback, and walks away for the whole invulnerability unhurt (#4269).
    [Fact]
    public void A_hero_the_bat_fells_at_the_cave_mouth_continues_on_the_save_and_walks_away_unhurt()
    {
        var session = AtTheCaveMouth();
        var hp = FindFieldAddress(session.Manifest, "player", "body", "hp");
        var deaths = FindFieldAddress(session.Manifest, "telemetry", "deaths");
        var saved = session.Wram(hp);
        session.SetWram(hp, 1);
        session.StepUntil(() => session.Wram(deaths) == 1, 400, "The bat never felled the hero at the cave mouth.");

        // The fall loads the room again, with the display off, which returns the bat to its spawn.
        session.StepUntil(() => !session.DisplayOn, 20, "The fall did not load the room again.");
        session.StepUntil(() => session.DisplayOn, 60, "The room did not show again after the fall.");
        session.Step(KnockFrames);
        Assert.Equal(CaveMouth, Hero(session));

        session.Hold("left", HurtFrames);
        Assert.True(Hero(session).X <= CaveMouth.X - 32, $"The hero did not walk away from the save: {Hero(session)}.");
        Assert.Equal(saved, session.Wram(hp));
        Assert.Equal(1, session.Wram(deaths));
        session.AssertSafe();
    }

    // A bat that hits the hero recoils off him, so it does not stay on him while he blinks, and it is not touching him
    // when his invulnerability ends: it has to come back to hit again (#4269).
    [Fact]
    public void A_bat_that_hits_the_hero_recoils_off_him_and_has_to_come_back_to_hit_again()
    {
        var session = AtTheCaveMouth();
        var hp = FindFieldAddress(session.Manifest, "player", "body", "hp");
        var hurt = FindFieldAddress(session.Manifest, "player", "hurt");
        var hearts = session.Wram(hp);
        session.StepUntil(() => session.Wram(hp) < hearts, 400, "The bat never hit the hero at the cave mouth.");

        for (var frame = 1; session.Wram(hurt) > 0; frame++)
        {
            session.Step(1);
            Assert.False(frame > KnockFrames && BatTouchesHero(session), $"The bat was on the hero {frame} frames after its hit.");
        }

        Assert.False(BatTouchesHero(session), "The bat was on the hero when his invulnerability ended.");
        Assert.Equal(hearts - 1, session.Wram(hp));
        session.AssertSafe();
    }

    // The hero comes out of the cave into the overworld, where its door saves, at the cave mouth, with the bat flying at him.
    private static Session AtTheCaveMouth()
    {
        var session = Session.Start();
        session.WalkTo(256, 96, keepUnhurt: true);
        session.WalkTo(300, 80, keepUnhurt: true);
        // Short of the door's line: the walk into it steps right to it first.
        session.WalkIntoDoor(320, 32, "up", expectedRoom: "Entry");
        session.WalkIntoDoor(96, 176, "down", expectedRoom: "World");
        Assert.Equal(CaveMouth, Hero(session));
        Assert.NotNull(Bat(session));
        return session;
    }

    // The live bat's place, as the foes' pool holds it.
    private static (int X, int Y)? Bat(Session session)
    {
        foreach (var slot in AsArray(AsStruct(session.ReadState().Resources["foes"])["slots"]))
        {
            if (slot is AIUnionValue { ActiveCaseType: "Bat", Payload: AIStructValue bat } && AsBool(bat.Fields["live"]))
            {
                var body = AsStruct(bat.Fields["body"]);
                return (AsInt(body["x"]), AsInt(body["y"]));
            }
        }

        return null;
    }

    // The hero's place.
    private static (int X, int Y) Hero(Session session)
    {
        var body = AsStruct(AsStruct(session.ReadState().Resources["player"])["body"]);
        return (AsInt(body["x"]), AsInt(body["y"]));
    }

    // Whether the bat's hit box (Bat.HitLeft, HitTop: 3, 4, 10 by 8) overlaps the box the game hurts the hero by
    // (StepFoes: 2, 2, 12 by 12).
    private static bool BatTouchesHero(Session session)
    {
        if (Bat(session) is not var (batX, batY))
        {
            return false;
        }

        var (heroX, heroY) = Hero(session);
        return batX + 3 < heroX + 14 && heroX + 2 < batX + 13 && batY + 4 < heroY + 14 && heroY + 2 < batY + 12;
    }

    [Fact]
    public void No_text_print_of_the_sample_passes_the_cells_a_frame_writes()
    {
        // The Game Boy writes 18 text cells a frame: the classic lines and AIDialogue's and AIBark's rows print at most that
        // many each, so the build gives no RS2012 warning ("... so its text shows over N frames").
        Assert.DoesNotContain(CompiledSample.Build.Warnings, warning => warning.Contains("so its text shows over", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Combat_sword_swings_and_follow_distance_do_not_accidentally_open_dialogue()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        var connected = (await host.ConnectAsync()).Mailbox;
        Assert.Equal(0xA1, connected.Magic);
        Assert.Equal(1, connected.ProtocolVersion);
        Assert.Equal(session.Manifest.Protocol.BuildId, connected.BuildId);
        session.Step(4);
        Assert.True(session.IsConnected());

        // Stand directly east of the villager (within talk distance 24 px), facing RIGHT (away from villager at x=256).
        session.WalkTo(272, 272);
        session.Hold("right", 2);
        session.Press("a", settle: 4);

        // Sword swings instead of accidentally opening AI dialogue.
        var dialogueAfterSwing = await host.ReadDialogueStateAsync();
        Assert.Equal("Closed", dialogueAfterSwing.State);
        Assert.False(session.ShowsCoverAtRow(AIDialogueTop));

        // #4475: Select opens AI dialogue with Lyra from anywhere in her room, here 64 px east of her, well past talking
        // distance, with his back to her; he keeps facing right, so "in front of me" is what he looked at. B cancels mid-wait.
        session.WalkTo(320, 272);
        session.Hold("right", 2);
        Assert.True(Hero(session).X - Place(session).X > 24, $"The hero stands within talking distance of Lyra: hero {Hero(session)}, Lyra {Place(session)}.");
        session.Press("select", settle: 8);
        var dialogueAfterSelect = await host.ReadDialogueStateAsync();
        Assert.Equal("WaitingAI", dialogueAfterSelect.State);
        Assert.Equal("Talk", dialogueAfterSelect.ReqKind);
        Assert.Equal(1, dialogueAfterSelect.ReqArg);
        Assert.Equal("Right", AsEnumName(AsStruct(session.ReadState().Resources["player"])["facing"]));
        session.Press("b", settle: 10);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);

        // Activate Follow mode and walk east: companion follows but stops ~32 px away, outside accidental talk range.
        var followResult = await host.ExecuteActionAsync("CompanionActions", "Follow");
        Assert.Equal(AICommandStatus.Applied, followResult.Status);
        session.WalkTo(352, 272);
        session.Step(120);

        var state = await host.ReadStateAsync();
        var heroX = AsInt(AsStruct(AsStruct(state.Resources["player"])["body"])["x"]);
        var villager = AsStruct(state.Resources["villager"]);
        var villagerX = AsInt(villager["x"]);
        Assert.Equal("Follow", AsEnumName(villager["mode"]));
        Assert.True(villagerX > 256, $"Companion did not follow hero east (still at x={villagerX}).");
        var gap = Math.Abs(heroX - villagerX);
        Assert.InRange(gap, 28, 36);

        // Facing left toward the following companion and swinging A from 32 px away still does not open dialogue.
        session.Hold("left", 2);
        session.Press("a", settle: 4);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        session.AssertSafe();
    }

    // #4335: AI.ExposePlayerFacing points the host at the hero's facing, which it reads through the manifest as he turns.
    [Fact]
    public async Task The_host_reads_which_way_the_hero_faces_through_the_manifest()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        var facing = session.Manifest.Perception!.Player.Facing!;
        Assert.Equal(FindFieldAddress(session.Manifest, "player", "facing"), facing.Storage.Address);
        Assert.Equal((16, 16), (facing.Width, facing.Height));

        session.Hold("right", 2);
        var right = Assert.IsType<AIScalarValue>(Assert.Single(await host.ReadNodesAsync([facing.Storage]))).EnumName;
        session.Hold("up", 2);
        var up = Assert.IsType<AIScalarValue>(Assert.Single(await host.ReadNodesAsync([facing.Storage]))).EnumName;

        Assert.Equal(("Right", "Up"), (right, up));
        session.AssertSafe();
    }

    // #4271: A talks to Lyra only when the hero faces her at talking distance, off him, and is not fighting; otherwise it
    // swings. Neither Select nor a Lyra who comes to talk on her own opens the box in a fight.
    [Fact]
    public async Task A_swings_the_sword_when_Lyra_stands_on_the_hero_or_a_foe_is_near_and_she_does_not_talk_in_a_fight()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        var strike = FindFieldAddress(session.Manifest, "player", "strike");

        // In the village, with no foe near: Lyra on the hero, a few pixels ahead of him, takes no A.
        session.Hold("right", 2);
        var hero = Hero(session);
        await Teleport(host, hero.X + 6, hero.Y);
        session.Press("a", settle: 2);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.True(session.Wram(strike) > 0, "A did not swing the sword with Lyra on the hero.");

        // A hurt hero fights too: Lyra at talking distance, faced and off him, takes no A while he blinks.
        session.Step(12);
        await Teleport(host, hero.X + 20, hero.Y);
        session.SetWram(FindFieldAddress(session.Manifest, "player", "hurt"), 30);
        session.Press("a", settle: 2);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.True(session.Wram(strike) > 0, "A did not swing the sword while the hero was hurt.");

        // #4475: nor does Select, which calls her from anywhere in her room, open a talk while he fights.
        session.Press("select", settle: 2);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.True(session.Wram(FindFieldAddress(session.Manifest, "player", "hurt")) > 0, "The hero no longer fights: Select was not pressed in a fight.");

        // The slime east of the village, which shows once the hero is near, walks east along its row at half his pace: he
        // walks after it until it is in his sword's reach.
        session.WalkTo(440, 272, keepUnhurt: true);
        for (var step = 0; !SlimeInReach(session); step++)
        {
            Assert.True(step < 120, $"The slime never came into the sword's reach: hero {Hero(session)}, slime {Slime(session)}.");
            session.Hold("right", 1);
        }

        hero = Hero(session);
        var hearts = Slime(session)!.Value.Hp;
        await Teleport(host, hero.X + 6, hero.Y);
        session.Press("a", settle: 2);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.Equal(hearts - 1, Slime(session)!.Value.Hp);

        // With the slime near, Lyra at talking distance, faced and off the hero, still takes no A.
        session.Step(12);
        hero = Hero(session);
        await Teleport(host, hero.X + 20, hero.Y);
        session.Press("a", settle: 2);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.True(session.Wram(strike) > 0, "A did not swing the sword with a slime near.");

        // Lyra comes to talk on her own: in the fight she refuses, and the host learns it as busy.
        Assert.False((await host.PreloadDialogueAsync("NICE SWING!")).RejectedBusy);
        Assert.Equal(
            AICommandStatus.Applied,
            (await host.ExecuteActionAsync("CompanionActions", "ApproachCall", new Dictionary<string, object?> { ["alert"] = true, ["autoTalk"] = true })).Status);
        session.Step(4);
        var refused = await host.ReadDialogueStateAsync();
        Assert.Equal(("Closed", "RejectedBusy"), (refused.State, refused.ProactiveResult));
        session.AssertSafe();
    }

    // #4271: a talk Lyra opens on her own while the hero presses A to fight shows its first page, or its menu: the box
    // takes no A for a moment after it opens, and then A turns the page as ever.
    [Fact]
    public async Task An_auto_talk_that_opens_while_A_is_pressed_repeatedly_stays_on_its_first_page()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);

        await AutoTalkWhileMashingA(session, host, () => host.PreloadDialogueAsync(string.Empty, explicitPages: ["FIRST PAGE", "SECOND PAGE"]));
        var opened = await host.ReadDialogueStateAsync();
        Assert.Equal(("ShowingPage", "Opened", "None"), (opened.State, opened.ProactiveResult, opened.ReqKind));
        AssertScreenText(session, [(1, AIDialogueTop, "FIRST PAGE        ")], blank: (0, AIDialogueTop));

        session.Step(12);
        session.Press("a");
        var turned = await host.ReadDialogueStateAsync();
        Assert.Equal(("WaitingAI", "ViewSwap"), (turned.State, turned.ReqKind));
        session.Press("b", settle: 12);

        // A line with no text opens on its menu, which takes no A either, once her rest after the last talk is over.
        session.Step(TalkRestFrames);
        await AutoTalkWhileMashingA(session, host, () => host.PreloadDialogueAsync(string.Empty, dialogueOptions: ["HI LYRA"]));
        var menu = await host.ReadDialogueStateAsync();
        Assert.Equal(("ChoosingOption", "Opened"), (menu.State, menu.ProactiveResult));
        session.Press("b", settle: 12);

        // Closed with B as it opens, it leaves nothing of its quiet to a talk the player opens: its page answers A at once.
        session.Step(TalkRestFrames);
        var hero = Hero(session);
        await Teleport(host, hero.X - 40, hero.Y);
        Assert.False((await host.PreloadDialogueAsync("SHORT LINE")).RejectedBusy);
        await host.ExecuteActionAsync("CompanionActions", "ApproachCall", new Dictionary<string, object?> { ["alert"] = true, ["autoTalk"] = true });
        for (var frame = 0; (await host.ReadDialogueStateAsync()).State == "Closed"; frame++)
        {
            Assert.True(frame < 120, "The auto-talk never opened.");
            session.Step(1);
        }

        // The box reads buttons from the frame after the one it opens on.
        session.Step(1);
        session.Press("b", settle: 1);
        session.Press("select", settle: 0);
        var talk = await host.ReadDialogueStateAsync();
        Assert.Equal(("WaitingAI", "Talk"), (talk.State, talk.ReqKind));
        await host.ReplyDialogueAsync(text: string.Empty, explicitPages: ["HELLO", "AGAIN"]);
        session.Step(2);
        session.Press("a", settle: 0);
        var paged = await host.ReadDialogueStateAsync();
        Assert.Equal(("WaitingAI", "ViewSwap"), (paged.State, paged.ReqKind));
        session.AssertSafe();
    }

    // #4342: the box's covers, page turns and menu write no palette the picture shows: over five talks of twelve pages,
    // each opened and closed, BGP, OBP0 and OBP1 keep the game's values and the display and its background stay on, on
    // every frame.
    [Fact]
    public async Task Turning_the_boxs_pages_keeps_the_games_palettes_on_every_frame()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        var palettes = session.Palettes();
        var start = session.IoWrites.Count;
        string[] pages = [.. Enumerable.Range(1, 12).Select(page => $"PAGE {page}")];

        for (var talk = 0; talk < 5; talk++)
        {
            var hero = Hero(session);
            await Teleport(host, hero.X - 20, hero.Y);
            session.Step(4);
            session.Press("select", settle: 8);
            Assert.Equal("WaitingAI", (await host.ReadDialogueStateAsync()).State);
            await host.ReplyDialogueAsync(text: string.Empty, explicitPages: pages, dialogueOptions: ["GO ON"]);
            session.Step(12);
            for (var page = 1; page < pages.Length; page++)
            {
                session.Press("a", settle: 2);
                Assert.True((await host.ServiceDialogueRequestAsync()).Served);
                session.Step(10);
                AssertScreenText(session, [(1, AIDialogueTop, $"PAGE {page + 1}".PadRight(18))], blank: (0, AIDialogueTop));
            }

            session.Press("a", settle: 2);
            Assert.True((await host.ServiceDialogueRequestAsync()).Served);
            session.Step(10);
            Assert.Equal("ChoosingOption", (await host.ReadDialogueStateAsync()).State);
            session.Press("b", settle: 12);
            Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        }

        var writes = session.IoWrites.Skip(start).ToArray();
        Assert.Contains(writes, write => write.Register == Lcdc);
        Assert.All(
            writes.Where(write => write.Register is >= 0xFF47 and <= 0xFF49),
            write => Assert.Equal(palettes[write.Register - 0xFF47], write.Value));
        Assert.All(writes.Where(write => write.Register == Lcdc), write => Assert.Equal(0x81, write.Value & 0x81));
        Assert.Equal(palettes, session.Palettes());
        session.AssertSafe();
    }

    // Lyra, put 40 px west of the hero, who faces down, away from her, walks up with a preloaded line and opens it, while
    // he presses A every 6 frames, until the talk opens and for 18 frames after.
    private static async Task AutoTalkWhileMashingA(Session session, AIGameSession host, Func<Task<AIDialogueReplyResult>> preload)
    {
        session.Hold("down", 1);
        var hero = Hero(session);
        await Teleport(host, hero.X - 40, hero.Y);
        Assert.False((await preload()).RejectedBusy);
        await host.ExecuteActionAsync("CompanionActions", "ApproachCall", new Dictionary<string, object?> { ["alert"] = true, ["autoTalk"] = true });
        for (var press = 0; (await host.ReadDialogueStateAsync()).State == "Closed"; press++)
        {
            Assert.True(press < 40, "The auto-talk never opened.");
            session.Press("a");
        }

        for (var press = 0; press < 3; press++)
        {
            session.Press("a");
        }
    }

    // #4271: Lyra following the hero through a door arrives beside him, not on him.
    [Fact]
    public async Task A_following_Lyra_arrives_beside_the_hero_after_a_door()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        await host.ExecuteActionAsync("CompanionActions", "Follow");
        session.WalkTo(256, 96, keepUnhurt: true);
        session.WalkTo(320, 80, keepUnhurt: true);
        session.WalkIntoDoor(320, 32, "up", expectedRoom: "Entry");
        session.Step(30);

        var hero = Hero(session);
        var lyra = Villager(session);
        Assert.Equal(SceneValue(session.Manifest, "Entry"), AsInt(AsStruct(session.ReadState().Resources["villager"])["room"]));
        Assert.True(
            Math.Max(Math.Abs(lyra.X - hero.X), Math.Abs(lyra.Y - hero.Y)) >= 16,
            $"Lyra ({lyra.X}, {lyra.Y}) is on the hero ({hero.X}, {hero.Y}) after the door.");
        session.AssertSafe();
    }

    // #4347: in the cave, the hero Lyra follows turns back and walks into her toward the door's passage, one
    // tile wide: she backs into it off him, facing him and never on him, and A, facing her at talking distance, talks to
    // her.
    [Fact]
    public async Task A_following_Lyra_backs_off_a_hero_who_walks_into_her_in_a_passage_and_A_facing_her_talks()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        await host.ExecuteActionAsync("CompanionActions", "Follow");
        session.WalkTo(256, 96, keepUnhurt: true);
        session.WalkTo(320, 80, keepUnhurt: true);
        session.WalkIntoDoor(320, 32, "up", expectedRoom: "Entry");
        session.Step(30);
        Assert.Equal(((96, 144), (96, 160)), (Hero(session), Place(session)));

        for (var frame = 0; frame < 16; frame++)
        {
            session.Hold("down", 1);
            var (hero, lyra) = (Hero(session), Place(session));
            Assert.True(
                Math.Max(Math.Abs(lyra.X - hero.X), Math.Abs(lyra.Y - hero.Y)) >= 16,
                $"Lyra ({lyra.X}, {lyra.Y}) is on the hero ({hero.X}, {hero.Y}) in the cave.");
        }

        // She backs off facing him, not with her back to him.
        Assert.Equal(((96, 160), (96, 176), "Up"), (Hero(session), Place(session), Villager(session).Facing));
        session.Press("a", settle: 4);
        Assert.NotEqual("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.Equal(0, session.Wram(FindFieldAddress(session.Manifest, "player", "strike")));
        session.AssertSafe();
    }

    // #4347: a hero who leaves the room while Lyra leads, here while she waits for him in the cave, has walked away from
    // her lead: it ends HeroLeft, and she follows him through the door.
    [Fact]
    public async Task A_hero_who_leaves_the_room_ends_Lyras_lead_and_she_follows_him_through_the_door()
    {
        var session = Session.Start();
        var manifest = session.Manifest;
        await using var runtime = new AIHostRuntime(manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.Step(4);
        session.WalkTo(256, 96, keepUnhurt: true);
        session.WalkTo(320, 80, keepUnhurt: true);
        session.WalkIntoDoor(320, 32, "up", expectedRoom: "Entry");
        await Act(runtime, "Teleport", ("room", "Entry"), ("targetX", 96), ("targetY", 128));
        await Act(runtime, "Lead", ("targetX", 160), ("targetY", 112));
        session.Step(300, keepUnhurt: true);
        Assert.Equal(("Lead", "Walking"), (Villager(session).Mode, Villager(session).Goal));
        await runtime.PollAndRecordAsync();

        session.WalkIntoDoor(96, 176, "down", expectedRoom: "World");
        session.Step(60, keepUnhurt: true);
        var lyra = Villager(session);
        Assert.Equal(("Follow", "HeroLeft"), (lyra.Mode, lyra.Goal));
        Assert.Equal(SceneValue(manifest, "World"), AsInt(AsStruct(session.ReadState().Resources["villager"])["room"]));
        Assert.Contains((await runtime.PollAndRecordAsync()).Events, ev => ev.Name == "CompanionStopped" && ev.Arg0 == Goal(manifest, "HeroLeft"));
        session.AssertSafe();
    }

    // #4398: A talks to Lyra only when she is mostly along the hero's facing. Facing left, with her 22 px below him and
    // a pixel to his left, he swings; with her 22 px to his left and a pixel below, he talks.
    [Fact]
    public async Task A_swings_with_Lyra_beside_the_hero_and_talks_with_her_ahead_of_him()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        var strike = FindFieldAddress(session.Manifest, "player", "strike");
        session.WalkTo(280, 250);
        session.Hold("left", 2);
        var hero = Hero(session);

        await Teleport(host, hero.X - 1, hero.Y + 22);
        session.Step(2);
        Assert.Equal((hero.X - 1, hero.Y + 22), Place(session));
        session.Press("a", settle: 2);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.True(session.Wram(strike) > 0, "A did not swing the sword with Lyra beside the hero.");

        session.Step(12);
        await Teleport(host, hero.X - 22, hero.Y + 1);
        session.Step(2);
        Assert.Equal((hero.X - 22, hero.Y + 1), Place(session));
        session.Press("a", settle: 2);
        Assert.NotEqual("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.Equal(0, session.Wram(strike));
        session.AssertSafe();
    }

    // #4347: a talk the hero opens turns Lyra to him, from wherever she faced, and she faces him while it lasts.
    [Fact]
    public async Task Lyra_turns_to_face_the_hero_when_he_opens_a_talk()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        Assert.Equal(((256, 272), "Down"), (Place(session), Villager(session).Facing));

        session.WalkTo(280, 272);
        session.Hold("left", 2);
        session.Press("a", settle: 1);
        Assert.NotEqual("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.Equal("Right", Villager(session).Facing);
        session.Step(60);
        Assert.Equal("Right", Villager(session).Facing);
        session.Press("b", settle: 10);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);

        // A talk she opens on her own, coming to him, turns her too: here she is already near him, below, facing right.
        await host.PreloadDialogueAsync("HELLO!");
        await host.ExecuteActionAsync("CompanionActions", "Teleport", new Dictionary<string, object?> { ["room"] = "World", ["targetX"] = 278, ["targetY"] = 292 });
        await host.ExecuteActionAsync("CompanionActions", "ApproachCall", new Dictionary<string, object?> { ["alert"] = true, ["autoTalk"] = true });
        session.Step(4);
        Assert.NotEqual("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.Equal("Up", Villager(session).Facing);
        session.AssertSafe();
    }

    // #4400: a talk is time the host's perception does not see, not a forgetting: a hero who stood idle, talked to Lyra and
    // stays where he stood once the box closes is the same idle hero, reported once, however long the talk lasted, with the
    // host served every frame.
    [Fact]
    public async Task A_hero_who_stays_idle_through_a_talk_is_reported_idle_once()
    {
        var session = Session.Start();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        var cursor = runtime.CreateEventCursor();
        session.Step(4);
        session.WalkTo(280, 272);
        session.Hold("left", 2);
        var stood = Hero(session);

        async Task Serve(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                await session.Clock.DelayAsync(FrameSteppingClock.FrameTime);
                await runtime.ServiceStepAsync();
            }
        }

        // The observations the host reported since the last call that still hold.
        async Task<IEnumerable<string>> Reported() =>
            (await runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: false)).SyntheticEvents
                .Where(synthetic => synthetic.Kind == AISyntheticEventKind.Observation)
                .Select(synthetic => synthetic.Name);

        await Serve(8 * 60);
        var beforeTalk = await Reported();

        session.Press("a", settle: 1);
        var talk = await runtime.Session.ReadDialogueStateAsync();
        Assert.Equal(("WaitingAI", "Talk"), (talk.State, talk.ReqKind));
        await runtime.Session.ReplyDialogueAsync("Hello.");
        await Serve(30 * 60); // longer than the cooldown between two reports of one observation
        session.Hold("b", 2);
        for (var frame = 0; (await runtime.Session.ReadDialogueStateAsync()).State != "Closed"; frame++)
        {
            Assert.True(frame < 60, "B did not close the box.");
            await Serve(1);
        }

        await Serve(10 * 60);
        var afterTalk = await Reported();

        Assert.Equal(stood, Hero(session));
        Assert.Equal(["player_idle"], beforeTalk.Concat(afterTalk).Where(name => name == "player_idle"));
        session.AssertSafe();
    }

    // #4420: opening the bag or reading a sign covers the scene, which pauses perception just as an AI dialogue does:
    // keeping either open past IdleTime, then closing it and walking, reports no player_idle.
    [Fact]
    public async Task Keeping_the_bag_or_a_sign_open_past_idle_time_then_walking_reports_no_player_idle()
    {
        var session = Session.Start();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        var cursor = runtime.CreateEventCursor();
        var seen = new List<string>();
        session.Step(4);

        async Task Serve(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                await session.Clock.DelayAsync(FrameSteppingClock.FrameTime);
                await runtime.ServiceStepAsync();
                seen.AddRange(runtime.DrainEvents(cursor).SyntheticEvents
                    .Where(synthetic => synthetic.Kind == AISyntheticEventKind.Observation)
                    .Select(synthetic => synthetic.Name));
            }
        }

        async Task Walk(string direction, int frames)
        {
            session.Held.Add(direction);
            try
            {
                await Serve(frames);
            }
            finally
            {
                session.Held.Remove(direction);
            }
        }

        // 1. Stand, open the bag past IdleTime (6 s), close it, and walk: no player_idle.
        await Serve(2 * 60);
        session.Press("start", settle: 8);
        Assert.True(session.ShowsCoverAtRow(0), "Start did not open the bag.");
        await Serve(8 * 60);
        session.Press("start", settle: 8);
        Assert.False(session.ShowsCoverAtRow(0), "Start did not close the bag.");
        var beforeBagWalk = Hero(session);
        await Walk("right", 30);
        Assert.NotEqual(beforeBagWalk, Hero(session));
        Assert.DoesNotContain("player_idle", seen);

        // 2. Walk to the road sign, stand, read it past IdleTime (6 s), close it, and walk: no player_idle.
        session.WalkTo(352, 224);
        session.Hold("up", 2);
        await Serve(2 * 60);
        session.Press("a", settle: 12);
        Assert.True(session.ShowsCoverAtRow(OfflineBoxTop), "A at the sign did not open its box.");
        await Serve(8 * 60);
        session.Press("a", settle: 12);
        Assert.False(session.ShowsCoverAtRow(OfflineBoxTop), "A did not close the sign's box.");
        var beforeSignWalk = Hero(session);
        await Walk("down", 30);
        Assert.NotEqual(beforeSignWalk, Hero(session));
        Assert.DoesNotContain("player_idle", seen);
        session.AssertSafe();
    }

    // #4405: a talk no client takes leaves THINKING, once the host's bound passes, for the host's own reply, which the box
    // shows as written, apostrophe included.
    [Fact]
    public async Task A_talk_no_client_takes_shows_the_hosts_fallback_reply()
    {
        var session = Session.Start();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.Step(4);
        session.WalkTo(280, 272);
        session.Hold("left", 2);
        session.Press("a", settle: 1);
        Assert.Equal("WaitingAI", (await runtime.Session.ReadDialogueStateAsync()).State);

        for (var frame = 0; (await runtime.Session.ReadDialogueStateAsync()).State == "WaitingAI"; frame++)
        {
            Assert.True(frame < 11 * 60, "The host did not answer the talk no client took.");
            await session.Clock.DelayAsync(FrameSteppingClock.FrameTime);
            await runtime.ServiceStepAsync();
        }

        session.Step(4);
        AssertScreenText(session, [(1, AIDialogueTop, "LET'S TALK LATER. ")], blank: (0, AIDialogueTop));
        session.AssertSafe();
    }

    // #4419, #4279: the host's heartbeat runs on game time (counted from the ROM's tick), not wall time: running 600-frame
    // bursts much faster than real time keeps AI.IsConnected() true on every frame, and stopping the host drops it within
    // the ROM's documented HeartbeatTimeoutFrames (180 frames).
    [Fact]
    public async Task A_fast_game_stays_connected_on_every_frame_and_disconnects_when_the_host_stops()
    {
        var session = Session.Start();
        var hostClock = new ManualHostClock();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Console(), new EpisodicMemoryStore(clock: hostClock), AssetRoot, clock: hostClock);
        await runtime.ConnectAsync();
        session.Step(1);
        Assert.True(session.IsConnected());

        // Two 600-frame bursts (100 frames per host step while the host's wall clock moves only 10 ms per step, far under
        // the 500 ms HeartbeatInterval): the game clock sees 100 frames (>= 30) on each step and bumps the heartbeat.
        for (var burst = 0; burst < 2; burst++)
        {
            for (var step = 0; step < 6; step++)
            {
                for (var frame = 0; frame < 100; frame++)
                {
                    session.Step(1);
                    Assert.True(session.IsConnected(), $"Disconnected during burst {burst}, step {step}, frame {frame}.");
                }

                hostClock.Advance(TimeSpan.FromMilliseconds(10));
                await runtime.ServiceStepAsync();
            }
        }

        // Stop the host: frame 1 consumes the last heartbeat (loading HeartbeatTimeoutFrames = 180), and 180 frames
        // later (frame 181) the ROM reports disconnected.
        session.Step(session.Manifest.Protocol.HeartbeatTimeoutFrames);
        Assert.True(session.IsConnected());
        session.Step(1);
        Assert.False(session.IsConnected());
        session.AssertSafe();
    }

    // #4419: on a stopped game, a pending Talk request does not time out into the fallback reply however long wall time
    // runs; once the game runs again, a client still wakes on it and its reply shows in the box.
    [Fact]
    public async Task A_stopped_game_keeps_a_pending_talk_past_wall_timeout_until_a_client_answers_after_resume()
    {
        var session = Session.Start();
        session.WalkTo(280, 272);
        session.Hold("left", 2);
        var hostClock = new ManualHostClock();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Console(), new EpisodicMemoryStore(clock: hostClock), AssetRoot, clock: hostClock);
        await runtime.ConnectAsync();
        var cursor = runtime.CreateEventCursor();
        session.Step(4);
        session.Press("a", settle: 1);
        await runtime.ServiceStepAsync();
        Assert.Equal(("WaitingAI", "Talk"), ((await runtime.Session.ReadDialogueStateAsync()).State, (await runtime.Session.ReadDialogueStateAsync()).ReqKind));

        // Game stopped (0 ROM frames) while wall time runs past UntakenDialogueTimeout (10 s).
        for (var i = 0; i < 30; i++)
        {
            hostClock.Advance(TimeSpan.FromMilliseconds(500));
            await runtime.ServiceStepAsync();
        }

        var whileStopped = await runtime.Session.ReadDialogueStateAsync();
        Assert.Equal("WaitingAI", whileStopped.State);
        Assert.NotEqual(whileStopped.ReqSeq, whileStopped.RespSeq);

        // Resume the game: the client still takes and answers the request.
        session.Step(4);
        var woke = await runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: true);
        Assert.Equal(("dialogue", true), (woke.Reason, woke.DialoguePending));
        await runtime.Session.ReplyDialogueAsync("Back in action!");
        session.Step(12);
        AssertScreenText(session, [(1, AIDialogueTop, "Back in action!   ")], blank: (0, AIDialogueTop));
        session.AssertSafe();
    }

    // #4419: on a stopped game, standing still advances no game time and reports no player_idle, even past IdleTime of wall time.
    [Fact]
    public async Task A_stopped_game_with_a_standing_hero_reports_no_player_idle()
    {
        var session = Session.Start();
        session.WalkTo(280, 272);
        session.Hold("right", 2);
        var hostClock = new ManualHostClock();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Console(), new EpisodicMemoryStore(clock: hostClock), AssetRoot, clock: hostClock);
        await runtime.ConnectAsync();
        var cursor = runtime.CreateEventCursor();
        session.Step(4);
        await runtime.ServiceStepAsync();

        // Stand for 5.5 s of game time (330 frames, 0.5 s short of IdleTime = 6 s).
        for (var i = 0; i < 11; i++)
        {
            session.Step(30);
            hostClock.Advance(TimeSpan.FromMilliseconds(500));
            await runtime.ServiceStepAsync();
        }

        // Stop the game (0 ROM frames) for 15 s of wall time: no player_idle may fire (neither before nor after FrozenTickTimeout).
        for (var i = 0; i < 75; i++)
        {
            hostClock.Advance(TimeSpan.FromMilliseconds(200));
            await runtime.ServiceStepAsync();
        }

        var woke = await runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: false);
        Assert.DoesNotContain(woke.SyntheticEvents, ev => ev.Name == "player_idle");
        session.AssertSafe();
    }

    // #4419: at faster than real time (5x), standing for less than IdleTime of game time reports no player_idle, and walking
    // straight away from Lyra is measured against game time rather than misclassified as a teleport jump (so player_flees_companion fires).
    [Fact]
    public async Task A_fast_game_measures_idle_and_walk_speed_in_game_time_without_false_jumps()
    {
        var session = Session.Start();
        session.WalkTo(280, 272);
        session.Hold("right", 2);
        var hostClock = new ManualHostClock();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Console(), new EpisodicMemoryStore(clock: hostClock), AssetRoot, clock: hostClock);
        await runtime.ConnectAsync();
        var cursor = runtime.CreateEventCursor();
        session.Step(4);
        await runtime.ServiceStepAsync();

        // 5x real time: 60 frames (1 s of game time) per 200 ms of wall time.
        // Stand for 4 s of game time (240 frames < IdleTime = 6 s).
        for (var i = 0; i < 4; i++)
        {
            session.Step(60, keepUnhurt: true);
            hostClock.Advance(TimeSpan.FromMilliseconds(200));
            await runtime.ServiceStepAsync();
        }

        // Walk straight east away from Lyra for 2 s of game time (120 frames, ~120 px > FleeDistance = 80).
        // On wall time (200 ms per 60 px step), 60 px > MaxSpeed * 0.2 s (24 px) would look like a jump and wipe history.
        session.Held.Add("right");
        for (var i = 0; i < 2; i++)
        {
            session.Step(60, keepUnhurt: true);
            hostClock.Advance(TimeSpan.FromMilliseconds(200));
            await runtime.ServiceStepAsync();
        }

        session.Held.Remove("right");
        var afterWalk = runtime.DrainEvents(cursor);
        Assert.DoesNotContain(afterWalk.SyntheticEvents, ev => ev.Name == "player_idle");
        Assert.Contains(afterWalk.SyntheticEvents, ev => ev.Name == "player_flees_companion");

        // Standing 6 s of game time (360 frames) at 5x real time takes only 1.2 s of wall time (< IdleTime of wall time),
        // yet reports player_idle because IdleTime runs on the game clock.
        for (var i = 0; i < 6; i++)
        {
            session.Step(60, keepUnhurt: true);
            hostClock.Advance(TimeSpan.FromMilliseconds(200));
            await runtime.ServiceStepAsync();
        }

        var afterStand = runtime.DrainEvents(cursor);
        Assert.Contains(afterStand.SyntheticEvents, ev => ev.Name == "player_idle");
        session.AssertSafe();
    }

    // #4350: a talk Lyra starts herself never stops a walking hero: beside him, she waits while he walks and through
    // pauses shorter than half a second, and opens it once he stands still.
    [Fact]
    public async Task An_auto_talk_waits_while_the_hero_walks_and_opens_once_he_stands_still()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        session.WalkTo(280, 272);
        await Teleport(host, 280, 292);
        Assert.False((await host.PreloadDialogueAsync("HELLO!")).RejectedBusy);
        await host.ExecuteActionAsync("CompanionActions", "ApproachCall", new Dictionary<string, object?> { ["alert"] = true, ["autoTalk"] = true });

        foreach (var direction in new[] { "right", "left", "right", "left", "right", "left" })
        {
            session.Hold(direction, 16);
            Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
            session.Step(TalkStillFrames - 6);
            Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        }

        var hero = Hero(session);
        var lyra = Place(session);
        Assert.True(
            Math.Max(Math.Abs(hero.X - lyra.X), Math.Abs(hero.Y - lyra.Y)) <= ApproachStopDistance,
            $"Lyra was not at talking distance as the hero walked: hero {hero}, Lyra {lyra}.");

        for (var frame = 0; (await host.ReadDialogueStateAsync()).State == "Closed"; frame++)
        {
            Assert.True(frame < TalkStillFrames + 8, "The auto-talk never opened once the hero stood still.");
            session.Step(1);
        }

        var opened = await host.ReadDialogueStateAsync();
        Assert.Equal(("ShowingPage", "Opened"), (opened.State, opened.ProactiveResult));
        session.AssertSafe();
    }

    // #4350: Lyra starts at most one talk a minute of play, counted from when her last one closes: one she starts a little
    // sooner is refused as busy, and the host learns it; one after the minute opens. Her first talk stays open for four
    // seconds, which do not count.
    [Fact]
    public async Task A_second_auto_talk_within_the_rest_is_refused_as_busy()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        session.WalkTo(280, 272);

        Assert.Equal(("ShowingPage", "Opened"), await AutoTalkBeside(session, host, "FIRST!"));
        session.Step(240);
        session.Press("b", settle: 12);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);

        session.Step(TalkRestFrames - 120);
        Assert.Equal(("Closed", "RejectedBusy"), await AutoTalkBeside(session, host, "AGAIN!"));

        session.Step(120);
        Assert.Equal(("ShowingPage", "Opened"), await AutoTalkBeside(session, host, "LATER!"));
        session.AssertSafe();
    }

    // Lyra, put just below the hero, who stands still, comes to him with a preloaded line and her talk: the dialogue's
    // state and the proactive result once she has stood beside him for longer than he needs to stand still.
    private static async Task<(string State, string? ProactiveResult)> AutoTalkBeside(Session session, AIGameSession host, string line)
    {
        var hero = Hero(session);
        await Teleport(host, hero.X, hero.Y + 20);
        Assert.False((await host.PreloadDialogueAsync(line)).RejectedBusy);
        await host.ExecuteActionAsync("CompanionActions", "ApproachCall", new Dictionary<string, object?> { ["alert"] = true, ["autoTalk"] = true });
        session.Step(TalkStillFrames + 8);
        var state = await host.ReadDialogueStateAsync();
        return (state.State, state.ProactiveResult);
    }

    private static async Task Teleport(AIGameSession host, int x, int y)
    {
        var result = await host.ExecuteActionAsync(
            "CompanionActions",
            "Teleport",
            new Dictionary<string, object?> { ["room"] = "World", ["targetX"] = x, ["targetY"] = y });
        Assert.Equal(AICommandStatus.Applied, result.Status);
    }

    // The live slime nearest the hero: its place and hearts.
    private static (int X, int Y, int Hp)? Slime(Session session)
    {
        var hero = Hero(session);
        return AsArray(AsStruct(session.ReadState().Resources["foes"])["slots"])
            .OfType<AIUnionValue>()
            .Where(slot => slot is { ActiveCaseType: "Slime", Payload: AIStructValue slime } && AsBool(slime.Fields["live"]))
            .Select(slot => AsStruct(((AIStructValue)slot.Payload!).Fields["body"]))
            .Select(body => ((int X, int Y, int Hp)?)(AsInt(body["x"]), AsInt(body["y"]), AsInt(body["hp"])))
            .MinBy(slime => Math.Abs(slime!.Value.X - hero.X) + Math.Abs(slime.Value.Y - hero.Y));
    }

    // Whether the slime's hit box (Slime.HitLeft, HitTop: 2, 4, 12 by 12) is 8 px inside the sword's box of a hero
    // facing right (StepFoes: 16 px right of him, 16 by 16), so it stays there while it walks on for a press, and off
    // the box the game hurts him by (2, 2, 12 by 12).
    private static bool SlimeInReach(Session session)
    {
        if (Slime(session) is not var (slimeX, slimeY, _))
        {
            return false;
        }

        var (heroX, heroY) = Hero(session);
        return slimeX + 2 < heroX + 24 && heroX + 14 <= slimeX + 2 && slimeY + 4 < heroY + 16 && heroY < slimeY + 16;
    }

    [Fact]
    public async Task The_player_says_a_suggested_phrase_or_types_free_text_and_the_host_receives_the_words()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        session.WalkTo(272, 272);
        var mapBefore = session.BackgroundAboveHud();
        var hudBefore = session.Hud();

        // A talk answered with no text opens straight on the suggested phrases; the game adds ESCRIBIR... last.
        session.Press("select", settle: 8);
        Assert.Equal("Talk", (await host.ReadDialogueStateAsync()).ReqKind);
        await host.ReplyDialogueAsync(text: string.Empty, dialogueOptions: ["Tell me a joke", "Wait here"]);
        session.Step(12);
        AssertScreenText(
            session,
            [
                (1, AIDialogueTop, ">Tell me a joke    "),
                (1, AIDialogueTop + 1, " Wait here         "),
                (1, AIDialogueTop + 2, " ESCRIBIR...       "),
                (1, AIDialogueTop + 3, "                   "),
                (1, AIDialogueTop + 4, "                   "),
                (1, AIDialogueTop + 5, "                   "),
            ],
            blank: (0, AIDialogueTop));

        // Picking a phrase sends the phrase itself, and which phrase it is.
        session.Press("down", settle: 6);
        session.Press("a", settle: 6);
        var picked = await host.ReadDialogueStateAsync();
        Assert.Equal(("WaitingAI", "Said", "Wait here", (byte?)1), (picked.State, picked.ReqKind, picked.Said, picked.SaidOption));

        // A reply with no options closes with A on its last page, asking the host for nothing (#4340).
        await host.ReplyDialogueAsync("I will wait.");
        session.Step(12);
        AssertScreenText(session, [(1, AIDialogueTop, "I will wait.      ")], blank: (0, AIDialogueTop));
        var replyReqSeq = (await host.ReadDialogueStateAsync()).ReqSeq;
        session.Press("a", settle: 12);
        var closed = await host.ReadDialogueStateAsync();
        Assert.Equal(("Closed", replyReqSeq), (closed.State, closed.ReqSeq));
        Assert.False(session.ShowsCoverAtRow(AIDialogueTop), "A on the last page of a reply with no options left the box open.");

        // Talking to her again opens the menu, whose only option, with no phrases, is ESCRIBIR...
        session.Press("select", settle: 8);
        Assert.Equal("Talk", (await host.ReadDialogueStateAsync()).ReqKind);
        await host.ReplyDialogueAsync(text: string.Empty);
        session.Step(12);
        AssertScreenText(
            session,
            [(1, AIDialogueTop, ">ESCRIBIR...       "), (1, AIDialogueTop + 1, "                   ")],
            blank: (0, AIDialogueTop));

        // ESCRIBIR... opens the keyboard over the whole screen, the HUD's rows included.
        session.Press("a", settle: 12);
        Assert.Equal("Typing", (await host.ReadDialogueStateAsync()).State);
        Assert.True(session.ShowsCoverAtRow(0), "The keyboard did not cover the whole playfield.");
        Assert.Equal(0, session.ShownSprites()); // no actor over the keys: the game skips its world draws
        AssertScreenText(
            session,
            [
                (1, KeyboardTop + 2, ">A B C D E F G H  "),
                (1, KeyboardTop + 3, " I J K L M N O P  "),
                (1, KeyboardTop + 4, " Q R S T U V W X  "),
                (1, KeyboardTop + 5, " Y Z . , ! ? '    "),
                (1, KeyboardTop + 6, " ENVIAR           "),
            ],
            blank: (0, KeyboardTop));

        // The D-pad and A type, B deletes the last letter, Start sends.
        TypeOnKeyboard(session, (0, 0), "HI LYRAX");
        session.Press("b", settle: 6);
        AssertScreenText(
            session,
            [(1, KeyboardTop, "HI LYRA           "), (1, KeyboardTop + 1, "                  ")],
            blank: (0, KeyboardTop));
        session.Press("start", settle: 12);
        var typed = await host.ReadDialogueStateAsync();
        Assert.Equal(("WaitingAI", "Said", "HI LYRA", (byte?)255), (typed.State, typed.ReqKind, typed.Said, typed.SaidOption));
        Assert.False(session.ShowsCoverAtRow(0), "Sending did not bring the scene back above the box.");

        await host.ReplyDialogueAsync("Hello, hero!", dialogueOptions: ["Bye"]);
        session.Step(12);
        AssertScreenText(session, [(1, AIDialogueTop, "Hello, hero!      ")], blank: (0, AIDialogueTop));

        // B with no text closes the keyboard and the dialogue: the game comes back as it was.
        session.Press("a", settle: 6);
        Assert.True((await host.ServiceDialogueRequestAsync()).Served);
        session.Step(12);
        session.Press("down", settle: 6);
        AssertScreenText(session, [(1, AIDialogueTop, " Bye               "), (1, AIDialogueTop + 1, ">ESCRIBIR...       ")], blank: (0, AIDialogueTop));
        session.Press("a", settle: 12);
        Assert.Equal("Typing", (await host.ReadDialogueStateAsync()).State);
        session.Press("b", settle: 12);
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.False(session.ShowsCoverAtRow(AIDialogueTop), "Cancelling the keyboard left the scene covered.");
        Assert.Equal(mapBefore, session.BackgroundAboveHud());
        Assert.Equal(hudBefore, session.Hud()); // the keyboard took the HUD's rows from the page, never the HUD (#4284)
        session.Hold("right", 8);
        Assert.True(AsInt(AsStruct(AsStruct(session.ReadState().Resources["player"])["body"])["x"]) > 272, "The hero did not move after the keyboard closed.");
        session.AssertSafe();
    }

    // #4408: a phrase longer than a menu row, up to 36 characters, shows its first 17 and a '>' in the box's right margin;
    // the one the cursor is on scrolls through all its characters, the others stay still, a phrase the cursor leaves shows
    // its start again, and picking it says all of it.
    [Fact]
    public async Task A_phrase_longer_than_its_row_scrolls_while_the_cursor_is_on_it_and_shows_its_start_again_when_it_leaves()
    {
        const string wand = "Where is the wand hidden, my friend?";
        const string cave = "What lies past the cave?";
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        session.WalkTo(272, 272);

        session.Press("select", settle: 8);

        // The ROM's limit reaches the host: a 37th character is refused, naming the limit, and nothing is cut.
        var tooLong = await Assert.ThrowsAnyAsync<ArgumentException>(() => host.ReplyDialogueAsync(text: string.Empty, dialogueOptions: [wand + "!"]));
        Assert.Contains("at most 36 characters", tooLong.Message, StringComparison.Ordinal);
        await host.ReplyDialogueAsync(text: string.Empty, dialogueOptions: [wand, cave]);
        session.Step(12);
        AssertScreenText(
            session,
            [
                (1, AIDialogueTop, ">Where is the wand>"),
                (1, AIDialogueTop + 1, " What lies past th>"),
                (1, AIDialogueTop + 2, " ESCRIBIR...       "),
                (1, AIDialogueTop + 3, "                   "),
            ],
            blank: (0, AIDialogueTop));

        for (var offset = 1; offset <= wand.Length - 17; offset++)
        {
            var shown = ">" + AIRuntimeTests.MenuWindow(wand, offset);
            session.StepUntil(
                () => ScreenTextMismatch(session, [(1, AIDialogueTop, shown)], blank: (0, AIDialogueTop)) is null,
                // Past the first window's hold, 8 frames a character of its 17 (#4607).
                17 * 8 + 8,
                $"The focused phrase never showed '{shown}'.");
            AssertScreenText(session, [(1, AIDialogueTop + 1, " " + AIRuntimeTests.MenuWindow(cave, 0)), (1, AIDialogueTop + 2, " ESCRIBIR...       ")], blank: (0, AIDialogueTop));
        }

        session.Press("down", settle: 6);
        AssertScreenText(session, [(1, AIDialogueTop, " " + AIRuntimeTests.MenuWindow(wand, 0)), (1, AIDialogueTop + 1, ">" + AIRuntimeTests.MenuWindow(cave, 0))], blank: (0, AIDialogueTop));
        session.Press("up", settle: 6);
        session.Press("a", settle: 6);
        var picked = await host.ReadDialogueStateAsync();
        Assert.Equal(("WaitingAI", "Said", wand, (byte?)0), (picked.State, picked.ReqKind, picked.Said, picked.SaidOption));
        session.AssertSafe();
    }

    // #4258: a client of the host answers the phrase the player picks with a reply and a move in the same turn. The move
    // comes back pending while the box is open, and Lyra starts it within 2 frames of the player closing the box, with the
    // host served once a frame as its background loop serves it and no further call.
    [Fact]
    public async Task A_move_made_in_the_turn_that_answers_a_picked_phrase_starts_as_the_player_closes_the_box()
    {
        var session = Session.Start();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.Step(4);
        session.WalkTo(272, 272);

        async Task Serve(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                await session.Clock.DelayAsync(FrameSteppingClock.FrameTime);
                await runtime.ServiceStepAsync();
            }
        }

        // Opens a talk, offers one phrase and picks it: the client then has a Said request to answer.
        async Task PickPhrase(string phrase)
        {
            session.Press("select", settle: 8);
            var talk = await runtime.Session.ReadDialogueStateAsync();
            Assert.Equal(("WaitingAI", "Talk"), (talk.State, talk.ReqKind));
            await runtime.Session.ReplyDialogueAsync(text: string.Empty, dialogueOptions: [phrase]);
            session.Step(12);
            session.Press("a", settle: 6);
            var said = await runtime.Session.ReadDialogueStateAsync();
            Assert.Equal(("WaitingAI", "Said", phrase), (said.State, said.ReqKind, said.Said));
        }

        string LyrasMode() => AsEnumName(AsStruct(session.ReadState().Resources["villager"])["mode"]);

        // Closes the reply's box with B and counts the frames from the dialogue reading Closed to Lyra walking.
        async Task<int> FramesFromCloseToMove()
        {
            Assert.Equal("Stay", LyrasMode());
            session.Hold("b", 2);
            for (var frame = 0; (await runtime.Session.ReadDialogueStateAsync()).State != "Closed"; frame++)
            {
                Assert.True(frame < 30, "B did not close the box.");
                await Serve(1);
            }

            var closedAt = session.Clock.UtcNow;
            while (LyrasMode() != "GoTo")
            {
                Assert.True(session.Clock.UtcNow - closedAt < TimeSpan.FromSeconds(1), "Lyra did not start the move.");
                await Serve(1);
            }

            return (int)Math.Round((session.Clock.UtcNow - closedAt) / FrameSteppingClock.FrameTime);
        }

        // The client wakes with game_wait_event on the picked phrase and answers it with a reply and a move.
        await using var mcp = await McpStdioClient.ServeAsync(runtime, session.Transport);
        var requestId = 0;
        async Task<JsonObject> CallTool(string name, JsonObject arguments)
        {
            var request = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = ++requestId,
                ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = name, ["arguments"] = arguments },
            };
            var result = (await mcp.RequestAsync(request.ToJsonString()))!["result"]!.AsObject();
            Assert.False(result["isError"]!.GetValue<bool>(), result.ToJsonString());
            return result["structuredContent"]!.AsObject();
        }

        await mcp.RequestAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++requestId, ["method"] = "initialize", ["params"] = new JsonObject { ["protocolVersion"] = "2025-06-18" } }.ToJsonString());
        await PickPhrase("Go back!");
        var woken = await CallTool("game_wait_event", new JsonObject { ["timeoutSeconds"] = 1, ["onlyDialogue"] = true });
        Assert.Equal("dialogue", woken["reason"]!.GetValue<string>());
        Assert.Equal("replied", (await CallTool("dialogue_reply", new JsonObject { ["text"] = "Back I go!" }))["status"]!.GetValue<string>());
        Assert.Equal(
            "held",
            (await CallTool("companion_go_to", new JsonObject { ["targetX"] = 224, ["targetY"] = 272 }))["status"]!.GetValue<string>());
        session.Step(12);
        Assert.Equal("ShowingPage", (await runtime.Session.ReadDialogueStateAsync()).State);
        Assert.InRange(await FramesFromCloseToMove(), 0, 2);
        session.AssertSafe();
    }

    // #4345: a client's reply offers phrases with the answer prepared for each, one carrying a move. The player picks that
    // phrase: the host shows its answer within a few frames, with no call of the client between, and Lyra starts its move
    // within 2 frames of the player closing the box. The client's next wait wakes on what the player said.
    [Fact]
    public async Task A_picked_phrase_shows_its_prepared_answer_at_once_and_starts_its_move_as_the_box_closes()
    {
        var session = Session.Start();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.Step(4);
        session.WalkTo(272, 272);

        async Task Serve(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                await session.Clock.DelayAsync(FrameSteppingClock.FrameTime);
                await runtime.ServiceStepAsync();
            }
        }

        string LyrasMode() => AsEnumName(AsStruct(session.ReadState().Resources["villager"])["mode"]);

        var cursor = runtime.CreateEventCursor();
        session.Press("select", settle: 8);
        var talk = await runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(25), onlyDialogue: false);
        Assert.Equal(("dialogue", "Talk"), (talk.Reason, talk.Dialogue!.ReqKind));
        var reply = await CallToolAsync(runtime, "dialogue_reply", new JsonObject
        {
            ["options"] = new JsonArray("Tell a joke", "Show me!"),
            ["answers"] = new JsonArray(
                new JsonObject { ["text"] = "Not now." },
                new JsonObject
                {
                    ["text"] = "This way!",
                    ["move"] = new JsonObject
                    {
                        ["tool"] = "companion_go_to",
                        ["arguments"] = new JsonObject { ["targetX"] = 240, ["targetY"] = 272 },
                    },
                }),
        });
        Assert.Equal("replied", reply["status"]!.GetValue<string>());
        session.Step(12);
        Assert.Equal("ChoosingOption", (await runtime.Session.ReadDialogueStateAsync()).State);

        // The second phrase: down, then A. The answer shows with the host served once a frame and no call of the client.
        session.Press("down", settle: 2);
        session.Press("a", settle: 0);
        var framesToAnswer = 0;
        while ((await runtime.Session.ReadDialogueStateAsync()).State != "ShowingPage")
        {
            Assert.True(framesToAnswer < 30, "The prepared answer did not show.");
            await Serve(1);
            framesToAnswer++;
        }

        Assert.InRange(framesToAnswer, 1, 3);
        Assert.Equal("Stay", LyrasMode());

        // The client's next wait hears what the player said and what they saw, and no request waits for a reply.
        var said = await runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(25), onlyDialogue: false);
        Assert.Equal("said", said.Reason);
        var heard = Assert.Single(said.SyntheticEvents, synthetic => synthetic.Name == "player_said");
        Assert.Contains("Show me!", heard.Reason, StringComparison.Ordinal);
        Assert.Contains("This way!", heard.Reason, StringComparison.Ordinal);
        Assert.False(said.DialoguePending);

        // The player reads the answer, then B closes the box; the answer's move starts within 2 frames.
        session.Step(12);
        session.Hold("b", 2);
        for (var frame = 0; (await runtime.Session.ReadDialogueStateAsync()).State != "Closed"; frame++)
        {
            Assert.True(frame < 30, "B did not close the box.");
            await Serve(1);
        }

        var closedAt = session.Clock.UtcNow;
        while (LyrasMode() != "GoTo")
        {
            Assert.True(session.Clock.UtcNow - closedAt < TimeSpan.FromSeconds(1), "Lyra did not start the prepared move.");
            await Serve(1);
        }

        Assert.InRange((int)Math.Round((session.Clock.UtcNow - closedAt) / FrameSteppingClock.FrameTime), 0, 2);
        session.AssertSafe();
    }

    // #4411: the output budget the runner's command line defaults to fits the largest talk reply the companion's prompt
    // asks for: phrases and answers only, every phrase as long as the host accepts, every answer of 3 pages (the prompt's
    // most) with its own phrases and a move. The host accepts it, and its JSON takes fewer bytes than the budget has
    // tokens; a token is at least one byte, so it fits whatever the tokenizer.
    [Fact]
    public async Task The_runners_default_output_budget_fits_a_talk_reply_with_three_answers_at_the_lengths_the_host_accepts()
    {
        var session = Session.Start();
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.Step(4);
        session.WalkTo(272, 272);
        var cursor = runtime.CreateEventCursor();
        session.Press("select", settle: 8);
        Assert.Equal("dialogue", (await runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(25), onlyDialogue: false)).Reason);

        var dialogue = session.Manifest.Ui!.Dialogue!;
        JsonArray Phrases() => [.. Enumerable.Range(1, dialogue.MaxOptions).Select(n => (JsonNode)$"PHRASE {n} {new string('X', dialogue.OptionChars - 9)}")];
        var answerText = string.Join(' ', Enumerable.Repeat("WORDS", 3 * dialogue.Rows * dialogue.Cols / 6));
        var reply = new JsonObject
        {
            ["options"] = Phrases(),
            ["answers"] = new JsonArray([.. Enumerable.Range(0, dialogue.MaxOptions).Select(_ => (JsonNode)new JsonObject
            {
                ["text"] = answerText,
                ["options"] = Phrases(),
                ["move"] = new JsonObject
                {
                    ["tool"] = "companion_go_to",
                    ["arguments"] = new JsonObject { ["targetX"] = 240, ["targetY"] = 272 },
                },
            })]),
        };

        Assert.Equal("replied", (await CallToolAsync(runtime, "dialogue_reply", reply))["status"]!.GetValue<string>());
        var runnerCommandLine = RunnerCliParser.Parse(["--provider", "anthropic", "--", "retrosharp-ai-mcp"]);
        Assert.True(runnerCommandLine.IsSuccess, runnerCommandLine.Error);
        Assert.InRange(Encoding.UTF8.GetByteCount(reply.ToJsonString()), 0, runnerCommandLine.Options!.MaxOutputTokens);
    }

    // #4359: the host's trace of a talk, a picked phrase and the follow it carries holds each mailbox transaction in order,
    // each line stamped with the ROM's tick of the frame the host wrote it in, the tick a debugger reads from the same RAM.
    [Fact]
    public async Task The_hosts_trace_holds_a_talk_a_picked_phrase_and_its_follow_each_at_its_frame()
    {
        var session = Session.Start();
        var lines = new FrameStampedLines(session.RomTick);
        using var trace = new AIHostTrace(lines);
        await using var runtime = new AIHostRuntime(
            session.Manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot,
            clock: session.Clock, trace: trace);
        await runtime.ConnectAsync();
        session.Step(4);
        session.WalkTo(272, 272);

        async Task Serve(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                await session.Clock.DelayAsync(FrameSteppingClock.FrameTime);
                await runtime.ServiceStepAsync();
            }
        }

        // A client's turn: it wakes on the talk, thinks for 20 frames as the game runs on, and replies; then the second
        // phrase, whose answer the host shows by itself, and the client's next wait, which hears it.
        var cursor = runtime.CreateEventCursor();
        session.Press("select", settle: 8);
        await runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(25), onlyDialogue: false);
        session.Step(20);
        await CallToolAsync(runtime, "dialogue_reply", new JsonObject
        {
            ["options"] = new JsonArray("Tell a joke", "Follow me!"),
            ["answers"] = new JsonArray(
                new JsonObject { ["text"] = "Not now." },
                new JsonObject { ["text"] = "Right behind you!", ["move"] = new JsonObject { ["tool"] = "companion_follow" } }),
        });
        session.Step(12);
        session.Press("down", settle: 2);
        session.Press("a", settle: 0);
        for (var frame = 0; (await runtime.Session.ReadDialogueStateAsync()).State != "ShowingPage"; frame++)
        {
            Assert.True(frame < 30, "The prepared answer did not show.");
            await Serve(1);
        }

        await runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(25), onlyDialogue: false);
        session.Step(20);

        // B closes the box, and Lyra follows.
        session.Hold("b", 2);
        for (var frame = 0; AsEnumName(AsStruct(session.ReadState().Resources["villager"])["mode"]) != "Follow"; frame++)
        {
            Assert.True(frame < 60, "Lyra did not start to follow.");
            await Serve(1);
        }

        // #4402: the game holds the follow as busy while the box is open, and the host sends it again only once the box
        // closes: the follow is three lines, its sending, its hold and the game's answer to the resend. The talk's view
        // (#4462) is read as the dialogue opens.
        var events = string.Join(' ', lines.Lines.Select(line => Label(line.Line)));
        Assert.Equal(
            "request:Talk look reply request:Said reply command:sent command:held command:applied",
            events);
        Assert.All(lines.Lines, line => Assert.Equal(line.Frame, line.Line["tick"]!.GetValue<ushort>()));
        var said = lines.Lines.Select(line => line.Line).Single(line => Label(line) == "request:Said");
        Assert.Equal(("Follow me!", 1), (said["said"]!.GetValue<string>(), said["option"]!.GetValue<int>()));
        Assert.All(
            lines.Lines.Select(line => line.Line).Where(line => Label(line) == "command:sent"),
            sent => Assert.Equal("CompanionActions.Follow", sent["action"]!.GetValue<string>()));
        session.AssertSafe();

        static string Label(JsonObject line) =>
            string.Join(':', new[] { line["event"], line["kind"], line["status"] }.OfType<JsonNode>().Select(node => node.GetValue<string>()));
    }

    // Runs one of the game's tools as a client of its host does.
    private static async Task<JsonObject> CallToolAsync(AIHostRuntime runtime, string tool, JsonObject arguments)
    {
        var catalog = new AIToolCatalog(runtime.Manifest);
        return (await AIToolExecutor.ExecuteAsync(runtime, runtime.CreateEventCursor(), catalog.FindTool(tool)!, arguments, catalog.FindTool)).Payload;
    }

    // The lines a trace writes, each with the ROM's tick when it was written: the frame a debugger's timeline puts it in.
    private sealed class FrameStampedLines(Func<ushort> romTick) : TextWriter
    {
        private readonly StringBuilder line = new();

        public List<(JsonObject Line, ushort Frame)> Lines { get; } = [];

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value == '\n')
            {
                Lines.Add((JsonNode.Parse(line.ToString())!.AsObject(), romTick()));
                line.Clear();
            }
            else if (value != '\r')
            {
                line.Append(value);
            }
        }
    }

    // Types text on AIDialogue's keyboard from the key at cursor.
    private static void TypeOnKeyboard(Session session, (int Row, int Column) cursor, string text)
    {
        foreach (var button in GamePlayer.KeyboardPresses(cursor, text))
        {
            session.Press(button, settle: 2);
        }
    }

    [Fact]
    public async Task Disconnect_while_overlapping_or_in_another_room_never_traps_the_hero()
    {
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        Assert.True(session.IsConnected());

        // 1. Overlap while connected, then let the heartbeat time out (> 180 frames): hero must walk free, not softlock.
        var teleportOverlap = await host.ExecuteActionAsync(
            "CompanionActions",
            "Teleport",
            new Dictionary<string, object?> { ["room"] = "World", ["targetX"] = 288, ["targetY"] = 256 });
        Assert.Equal(AICommandStatus.Applied, teleportOverlap.Status);
        session.Hold("left", 10); // hero at (278, 256), overlapping villager at (288, 256)
        var overlappedX = AsInt(AsStruct(AsStruct(session.ReadState().Resources["player"])["body"])["x"]);
        Assert.InRange(overlappedX, 273, 287);

        session.StopHeartbeat();
        session.Step(200);
        Assert.False(session.IsConnected());

        session.Hold("left", 16);
        var escapedX = AsInt(AsStruct(AsStruct(session.ReadState().Resources["player"])["body"])["x"]);
        Assert.True(escapedX <= 272, $"Hero was trapped by villager after disconnect (stayed at x={escapedX}).");

        // Once clear of her box, offline collision works again so walking right stops at her edge (272).
        session.Hold("right", 24);
        var blockedX = AsInt(AsStruct(AsStruct(session.ReadState().Resources["player"])["body"])["x"]);
        Assert.Equal(272, blockedX);

        // 2. Leave villager in World at coordinates (64, 64), enter Entry, then disconnect: invisible villager must not block.
        await host.ConnectAsync();
        session.Step(4);
        Assert.True(session.IsConnected());
        await host.ExecuteActionAsync(
            "CompanionActions",
            "Teleport",
            new Dictionary<string, object?> { ["room"] = "World", ["targetX"] = 64, ["targetY"] = 64 });
        session.WalkTo(256, 96, keepUnhurt: true);
        session.WalkTo(320, 80, keepUnhurt: true);
        session.WalkIntoDoor(320, 32, "up", expectedRoom: "Entry");

        session.StopHeartbeat();
        session.Step(200);
        Assert.False(session.IsConnected());

        session.WalkTo(64, 64, keepUnhurt: true);
        var entryHero = AsStruct(AsStruct(session.ReadState().Resources["player"])["body"]);
        Assert.Equal(64, AsInt(entryHero["x"]));
        Assert.Equal(64, AsInt(entryHero["y"]));
        session.AssertSafe();
    }

    [Fact]
    public async Task Connected_mode_exposes_live_state_foes_boss_events_actions_busy_rejection_dialogue_and_barks()
    {
        var session = Session.Start();
        var manifest = session.Manifest;

        // Verify world summarizer, companion prompt file, and dynamic MCP tool catalog against the real manifest.
        var worldSummary = TiledWorldSummarizer.Summarize(manifest, AssetRoot);
        Assert.Equal(new[] { "World", "Entry", "WestHall", "Vault", "Hall", "Chasm", "Lair", "House", "Cellar", "Beach" }, worldSummary.Scenes.Select(s => s.Name).ToArray());

        var memoryStore = new EpisodicMemoryStore();
        await using var runtime = new AIHostRuntime(manifest, session.Transport, memoryStore, AssetRoot, clock: session.Clock);
        var prompts = runtime.LoadPrompts();
        var companionPrompt = Assert.Single(prompts);
        Assert.Equal("CompanionActions", companionPrompt.Role);
        Assert.Equal("file", companionPrompt.Kind);
        Assert.Contains("Emberwick", companionPrompt.Text, StringComparison.OrdinalIgnoreCase);

        // AI.ExposePlayer and AI.ExposeCompanion point the host's perception at the hero's body and scene and the villager.
        var perception = manifest.Perception!;
        Assert.Equal(FindFieldAddress(manifest, "player", "body", "x"), perception.Player.X.Address);
        Assert.Equal(FindFieldAddress(manifest, "player", "body", "y"), perception.Player.Y.Address);
        Assert.Equal(FindFieldAddress(manifest, "player", "scene"), perception.Player.Room.Address);
        Assert.Equal(FindFieldAddress(manifest, "villager", "x"), perception.Companion!.X.Address);
        Assert.Equal(FindFieldAddress(manifest, "villager", "room"), perception.Companion.Room.Address);

        var catalog = new AIToolCatalog(manifest);
        var toolNames = catalog.Tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Superset(
            new HashSet<string>(StringComparer.Ordinal)
            {
                "companion_stay",
                "companion_follow",
                "companion_go_to",
                "companion_approach_call",
                "companion_teleport",
                "dialogue_reply",
                "dialogue_preload",
                "hud_bark",
                "game_wait_event",
                "memory_add",
                "memory_clear",
            },
            toolNames);

        // Connect host and verify heartbeat flips AI.IsConnected() and boot emitted its initial event. The game began anew
        // at power on, with no save, before the host attached: the memory of a game before it is archived on the connect.
        memoryStore.Add("A note of the game before this power on.", game: 1, "companion");
        var connectSnap = await runtime.ConnectAsync();
        Assert.Equal(manifest.Protocol.BuildId, connectSnap.BuildId);
        session.Step(4);
        Assert.True(session.IsConnected());
        Assert.True(connectSnap.EventHead >= 1, "Boot did not emit AIEvent.NewGame.");
        Assert.Empty(memoryStore.List());
        Assert.Equal("NewGame", Assert.Single(memoryStore.GetArchives()).Reason);

        // Record an episodic memory entry to verify HeroDied preserves memory while NewGame archives it.
        memoryStore.Add("Met the hero in the meadow.", game: 2, "companion");
        Assert.Single(memoryStore.List());

        // Teleport the companion 36 px west of the hero, in the village, where no foe is near: a fight would refuse
        // the auto-talk (#4271). Then ApproachCall's proactive dialogue, AIDialogue, and AIBark checks.
        var heroBodyNow = AsStruct(AsStruct((await runtime.Session.ReadStateAsync()).Resources["player"])["body"]);
        var heroXNow = AsInt(heroBodyNow["x"]);
        var heroYNow = AsInt(heroBodyNow["y"]);
        await runtime.Session.ExecuteActionAsync(
            "CompanionActions",
            "Teleport",
            new Dictionary<string, object?> { ["room"] = "World", ["targetX"] = heroXNow - 36, ["targetY"] = heroYNow });

        // 1. ApproachCall with preloaded proactive dialogue: companion walks up and opens preloaded message cleanly.
        var preload = await runtime.Session.PreloadDialogueAsync("WATCH THE CAVE!");
        Assert.False(preload.RejectedBusy);
        var approachResult = await runtime.Session.ExecuteActionAsync(
            "CompanionActions",
            "ApproachCall",
            new Dictionary<string, object?> { ["alert"] = true, ["autoTalk"] = true });
        Assert.Equal(AICommandStatus.Applied, approachResult.Status);
        session.Step(60);
        var approached = AsStruct((await runtime.Session.ReadStateAsync()).Resources["villager"]);
        Assert.Equal(("Stay", "Arrived"), (AsEnumName(approached["mode"]), AsEnumName(approached["goal"])));
        var proactiveSnap = await runtime.Session.ReadDialogueStateAsync();
        Assert.Equal("ShowingPage", proactiveSnap.State);
        Assert.Equal("Opened", proactiveSnap.ProactiveResult);
        AssertScreenText(session, [(1, AIDialogueTop, "WATCH THE CAVE!   ")], blank: (0, AIDialogueTop));
        session.Press("b", settle: 12);
        Assert.Equal("Closed", (await runtime.Session.ReadDialogueStateAsync()).State);

        // 2. AIDialogue: mixed-case pages keep their lowercase on screen, multi-page ViewSwap + choice menu + B cancel mid-wait.
        // The box takes the HUD's rows: the HUD hides while it is open and shows again, as it was, when it closes (#4284).
        var hudBefore = session.Hud();
        session.Press("select", settle: 8);
        var talkSnap = await runtime.Session.ReadDialogueStateAsync();
        Assert.Equal("WaitingAI", talkSnap.State);
        Assert.Equal("Talk", talkSnap.ReqKind);

        var reply = await runtime.Session.ReplyDialogueAsync(
            text: string.Empty,
            explicitPages: ["Hold on hero! Cave lies north, past the mill and the dark wood. Mind the bats in there.", "Take the wand east first!"],
            dialogueOptions: ["Lead on!", "Stay here"]);
        Assert.Equal(2, reply.PageCount);
        Assert.Equal(2, reply.OptionCount);
        session.Step(12);

        // Every row of the box is text, 6 of them, the HUD's two included (#4268, #4284): no page counter, no button hints
        // and no HUD.
        AssertScreenText(
            session,
            [
                (1, AIDialogueTop, "Hold on hero! Cave"),
                (1, AIDialogueTop + 1, "lies north, past  "),
                (1, AIDialogueTop + 2, "the mill and the  "),
                (1, AIDialogueTop + 3, "dark wood. Mind   "),
                (1, AIDialogueTop + 4, "the bats in there."),
                (1, AIDialogueTop + 5, "                  "),
            ],
            blank: (0, AIDialogueTop));
        AssertMarkerBlinks(session, "Page 1 of 2");

        // Page 1 -> Page 2 via ViewSwap: the menu follows, so the marker shows.
        session.Press("a", settle: 6);
        Assert.True((await runtime.Session.ServiceDialogueRequestAsync()).Served);
        session.Step(12);
        AssertScreenText(
            session,
            [
                (1, AIDialogueTop, "Take the wand east"),
                (1, AIDialogueTop + 1, "first!            "),
                (1, AIDialogueTop + 3, "                  "),
                (1, AIDialogueTop + 4, "                  "),
            ],
            blank: (0, AIDialogueTop));
        AssertMarkerBlinks(session, "Page 2 of 2, with options");

        // A bark that arrives while the box is open is held: it waits unseen, however long the box stays open past its
        // frames, and shows whole when the box closes (#4399).
        Assert.Equal(AIBarkStatus.Held, (await runtime.Session.ShowBarkAsync("LYRA IS NEAR")).Status);
        session.Step(150);
        AssertScreenText(session, [(1, BarkHudRow, "                  ")], blank: (0, AIDialogueTop));

        // Page 2 -> Menu via ViewSwap.
        session.Press("a", settle: 6);
        Assert.True((await runtime.Session.ServiceDialogueRequestAsync()).Served);
        session.Step(12);
        AssertScreenText(
            session,
            [
                (1, AIDialogueTop, ">Lead on!          "),
                (1, AIDialogueTop + 1, " Stay here         "),
                (1, AIDialogueTop + 2, " ESCRIBIR...       "),
                (1, AIDialogueTop + 3, "                   "),
                (1, AIDialogueTop + 4, "                   "),
                (1, AIDialogueTop + 5, "                   "),
            ],
            blank: (0, AIDialogueTop));

        // Move cursor down, say option 1 -> WaitingAI, then escape mid-wait with B.
        session.Press("down", settle: 6);
        session.Press("a", settle: 6);
        var pickedSnap = await runtime.Session.ReadDialogueStateAsync();
        Assert.Equal("WaitingAI", pickedSnap.State);
        Assert.Equal(("Said", "Stay here"), (pickedSnap.ReqKind, pickedSnap.Said));

        session.Press("b", settle: 12);
        Assert.Equal("Closed", (await runtime.Session.ReadDialogueStateAsync()).State);
        AssertScreenText(session, [(1, BarkHudRow, "LYRA IS NEAR      ")], blank: (0, BarkHudRow));
        Assert.Equal(hudBefore[..(160 * 8)], session.Hud()[..(160 * 8)]);

        // 3. AIBark: a bark sent while the last still shows is refused, so the last stays whole until its frames end (#4273).
        Assert.Equal(AIBarkStatus.RejectedBusy, (await runtime.Session.ShowBarkAsync("WATCH OUT, SLIMES!")).Status);
        session.Step(12);
        AssertScreenText(session, [(1, BarkHudRow, "LYRA IS NEAR      ")], blank: (0, BarkHudRow));
        session.Step(120, keepUnhurt: true);
        AssertScreenText(session, [(1, BarkHudRow, "                  ")], blank: (0, BarkHudRow));

        // Then the next one renders HUD row 1 and auto-clears without pausing hero movement.
        var heroBeforeBark = AsInt(AsStruct(AsStruct((await runtime.Session.ReadStateAsync()).Resources["player"])["body"])["x"]);
        Assert.Equal(AIBarkStatus.Shown, (await runtime.Session.ShowBarkAsync("WATCH OUT, SLIMES!")).Status);
        session.Hold("left", 10);
        var heroDuringBark = AsInt(AsStruct(AsStruct((await runtime.Session.ReadStateAsync()).Resources["player"])["body"])["x"]);
        Assert.True(heroDuringBark < heroBeforeBark, "Hero movement paused while HUD bark was displaying.");
        AssertScreenText(session, [(1, BarkHudRow, "WATCH OUT, SLIMES!")], blank: (0, BarkHudRow));

        // Wait past bark duration -> auto-clears cleanly.
        session.Step(120, keepUnhurt: true);
        AssertScreenText(session, [(1, BarkHudRow, "                  ")], blank: (0, BarkHudRow));

        // 3b. Long AIBark (> 18 cols): shows start while hero moves, refuses overlapping barks as busy mid-scroll, reveals tail, then clears.
        const string longBark = "Watch out for the slime hiding behind the bush!";
        Assert.Equal(AIBarkStatus.Shown, (await runtime.Session.ShowBarkAsync(longBark)).Status);
        session.Step(6, keepUnhurt: true);
        AssertScreenText(session, [(1, BarkHudRow, longBark[..18])], blank: (0, BarkHudRow));
        var heroBeforeScrollBark = AsInt(AsStruct(AsStruct((await runtime.Session.ReadStateAsync()).Resources["player"])["body"])["x"]);
        session.Hold("right", 8);
        var heroDuringScrollBark = AsInt(AsStruct(AsStruct((await runtime.Session.ReadStateAsync()).Resources["player"])["body"])["x"]);
        Assert.True(heroDuringScrollBark > heroBeforeScrollBark, "Hero movement paused while long HUD bark was scrolling.");
        session.Step(70, keepUnhurt: true);
        Assert.Equal(AIBarkStatus.RejectedBusy, (await runtime.Session.ShowBarkAsync("Too soon!")).Status);
        var tail = longBark[^18..];
        for (var waited = 0; waited < 320 && ScreenTextMismatch(session, [(1, BarkHudRow, tail)], blank: (0, BarkHudRow)) is not null; waited++)
        {
            session.Step(1, keepUnhurt: true);
        }

        AssertScreenText(session, [(1, BarkHudRow, tail)], blank: (0, BarkHudRow));
        session.Step(70, keepUnhurt: true);
        AssertScreenText(session, [(1, BarkHudRow, "                  ")], blank: (0, BarkHudRow));

        // 4. Live foes union projection: walk north and east toward the overworld Bat at (384, 96) so it spawns into the
        // foes union pool.
        session.WalkTo(256, 96, keepUnhurt: true);
        session.WalkTo(320, 80, keepUnhurt: true);
        session.Step(10);
        var stateWithFoes = await runtime.Session.ReadStateAsync();
        var foeSlots = AsArray(AsStruct(stateWithFoes.Resources["foes"])["slots"]);
        Assert.Contains(foeSlots, slot =>
        {
            if (slot is not AIUnionValue union || union.Payload is not AIStructValue caseStruct)
            {
                return false;
            }

            var live = caseStruct.Fields.TryGetValue("live", out var liveVal) && AsBool(liveVal);
            var hp = AsInt(AsStruct(caseStruct.Fields["body"])["hp"]);
            return live && hp > 0 && union.ActiveCaseType is "Slime" or "Bat" or "Turret";
        });

        // 5. Scene.IsCovered() busy rejection (pause bag open -> the host holds the command).
        session.Press("start", settle: 8);
        var busyResult = await runtime.Session.ExecuteActionAsync(
            "CompanionActions",
            "GoTo",
            new Dictionary<string, object?> { ["targetX"] = 300, ["targetY"] = 272 });
        Assert.Equal(AICommandStatus.Held, busyResult.Status);
        session.Press("start", settle: 8);

        // 6. CompanionActions: GoTo, Teleport, Follow across room transition.
        var goToResult = await runtime.Session.ExecuteActionAsync(
            "CompanionActions",
            "GoTo",
            new Dictionary<string, object?> { ["targetX"] = 280, ["targetY"] = 272 });
        Assert.Equal(AICommandStatus.Applied, goToResult.Status);
        session.Step(80);
        var afterGoTo = AsStruct((await runtime.Session.ReadStateAsync()).Resources["villager"]);
        Assert.InRange(AsInt(afterGoTo["x"]), 278, 282);
        Assert.Equal("Stay", AsEnumName(afterGoTo["mode"]));

        var teleportResult = await runtime.Session.ExecuteActionAsync(
            "CompanionActions",
            "Teleport",
            new Dictionary<string, object?> { ["room"] = "Lair", ["targetX"] = 64, ["targetY"] = 96 });
        Assert.Equal(AICommandStatus.Applied, teleportResult.Status);
        var afterTeleport = AsStruct((await runtime.Session.ReadStateAsync()).Resources["villager"]);
        Assert.Equal(SceneValue(manifest, "Lair"), AsInt(afterTeleport["room"]));
        Assert.Equal(64, AsInt(afterTeleport["x"]));
        Assert.Equal(96, AsInt(afterTeleport["y"]));

        // BushCut event: the hedge's gate, the bush east of (464, 96), cut once the sections above no longer need the
        // hero unhurt, since the walk to it passes the Bat.
        session.WalkTo(464, 96, keepUnhurt: true);
        session.Hold("right", 4, keepUnhurt: true);
        session.Press("a", settle: 16);
        var pollAfterBush = await runtime.PollAndRecordAsync();
        Assert.Contains(pollAfterBush.Events, ev => ev.Name == "BushCut");

        // Through the gap, the hero opens the wand's chest, at column 34 of row 5 (#4280): the host's world view of the
        // overworld shows every bush cut by the swing as grass, the chest open and every other cell as Tiled drew it.
        // Whether the blade reaches the next column depends on how many updates ran in the 16 settle frames.
        session.WalkTo(480, 96, keepUnhurt: true);
        session.WalkTo(480, 80, keepUnhurt: true);
        session.WalkTo(528, 80, keepUnhurt: true);
        session.Hold("right", 4, keepUnhurt: true);
        var pollAfterChest = await runtime.PollAndRecordAsync();
        Assert.Contains(pollAfterChest.Events, ev => ev.Name == "ChestOpened");
        var cuts = pollAfterBush.Events.Concat(pollAfterChest.Events).Count(ev => ev.Name == "BushCut");
        Assert.InRange(cuts, 1, 2);
        var designedWorld = runtime.GetWorldSummary().Scenes.Single(scene => scene.Name == "World");
        var live = await runtime.ReadWorldAsync();
        var liveWorld = live.Scenes.Single(scene => scene.Name == "World");
        Assert.Equal(
            Enumerable.Range(30, cuts).Select(x => (x, 6, "grass")).Append((34, 5, "chest-open")),
            liveWorld.Changes.Select(change => (change.Column, change.Row, change.Tile)).Order());
        Assert.Equal(designedWorld.Terrain["bush"] - cuts, liveWorld.Terrain["bush"]);
        Assert.Equal(designedWorld.Terrain.Where(entry => entry.Key != "bush"), liveWorld.Terrain.Where(entry => entry.Key != "bush"));
        Assert.All(live.Scenes.Where(scene => scene.Name != "World"), scene => Assert.Empty(scene.Changes));
        session.Press("a", settle: 8); // closes the chest's "WAND!" box
        session.WalkTo(480, 80, keepUnhurt: true);
        session.WalkTo(480, 96, keepUnhurt: true);

        // 7. Follow across cave door + Boss exposure in Lair + HeroDied preserving episodic memory.
        await runtime.Session.ExecuteActionAsync("CompanionActions", "Follow");
        session.WalkTo(320, 96, keepUnhurt: true);
        session.WalkTo(320, 80, keepUnhurt: true);
        session.WalkIntoDoor(320, 32, "up", expectedRoom: "Entry");
        var entryPoll = await runtime.PollAndRecordAsync();
        Assert.Contains(entryPoll.Events, ev => ev.Name == "RoomChanged");
        var entryState = await runtime.Session.ReadStateAsync();
        Assert.Equal("Entry", AsEnumName(AsStruct(entryState.Resources["telemetry"])["room"]));
        // The perceived rooms, the hero's scene and the villager's, hold the value the manifest gives the cave's entry.
        var rooms = await runtime.Session.ReadNodesAsync([perception.Player.Room, perception.Companion.Room]);
        Assert.Equal([SceneValue(manifest, "Entry"), SceneValue(manifest, "Entry")], rooms.Select(AsInt));
        // From the cave, the host sees the overworld's chest open, as the scenes' memory keeps it (#4307); the bushes the
        // swing cut are no remembered cells, so the overworld shows them as Tiled drew them.
        var worldFromCave = (await runtime.ReadWorldAsync()).Scenes.Single(scene => scene.Name == "World");
        Assert.Equal([(34, 5, "chest-open")], worldFromCave.Changes.Select(change => (change.Column, change.Row, change.Tile)));
        Assert.Equal(designedWorld.Terrain, worldFromCave.Terrain);

        // Enter WestHall, take Key #1, unlock Vault for the Power Glove, solve Hall and Chasm for Key #2, unlock Lair,
        // and inspect live Boss HP through AI.Expose("boss").
        void ClearPot(string dir)
        {
            session.Hold(dir, 4, keepUnhurt: true);
            session.Press("a", settle: 4);
            session.Press("a", settle: 20);
        }

        session.WalkTo(96, 112, keepUnhurt: true);
        session.WalkTo(32, 112, keepUnhurt: true);
        session.WalkIntoDoor(0, 112, "left", expectedRoom: "WestHall");
        session.WalkTo(240, 64, keepUnhurt: true);
        session.WalkTo(64, 64, keepUnhurt: true);
        session.WalkTo(64, 32, keepUnhurt: true);
        session.WalkTo(32, 32, keepUnhurt: true);
        var keyPoll = await runtime.PollAndRecordAsync();
        Assert.Contains(keyPoll.Events, ev => ev.Name == "KeyCollected");

        session.WalkTo(64, 32, keepUnhurt: true);
        session.WalkTo(64, 64, keepUnhurt: true);
        session.WalkTo(176, 64, keepUnhurt: true);
        session.WalkTo(176, 16, keepUnhurt: true);
        session.WalkIntoDoor(176, 0, "up", expectedRoom: "Vault");
        var lockPoll = await runtime.PollAndRecordAsync();
        Assert.Contains(lockPoll.Events, ev => ev.Name == "LockOpened");

        // Vault: take the Power Glove, clear tutorial pot, return to Entry via NW shortcut.
        session.WalkTo(80, 64, keepUnhurt: true);
        session.Hold("up", 8, keepUnhurt: true);
        session.Step(12, keepUnhurt: true);
        session.Press("a", settle: 12); // closes the glove chest's box
        session.WalkTo(128, 64, keepUnhurt: true);
        ClearPot("right");
        session.WalkIntoDoor(176, 64, "right", expectedRoom: "Entry");

        // Entry: clear NW shortcut pot, clear east pot, enter Hall.
        session.WalkTo(16, 48, keepUnhurt: true);
        ClearPot("right");
        session.WalkTo(160, 48, keepUnhurt: true);
        session.WalkTo(160, 112, keepUnhurt: true);
        ClearPot("right");
        session.WalkIntoDoor(208, 112, "right", expectedRoom: "Hall");

        // Hall: lift secret pot to expose floor switch, step on it to open north gate, enter Chasm.
        session.WalkTo(272, 80, keepUnhurt: true);
        session.WalkTo(272, 96, keepUnhurt: true);
        ClearPot("down");
        session.WalkTo(272, 112, keepUnhurt: true);
        session.Step(8, keepUnhurt: true);
        session.WalkTo(272, 80, keepUnhurt: true);
        session.WalkTo(240, 80, keepUnhurt: true);
        session.WalkTo(240, 32, keepUnhurt: true);
        session.WalkIntoDoor(240, 0, "up", expectedRoom: "Chasm");

        // Chasm: lure the north-bank bat west to (64, 112) so column 10 is clear, then throw a pot north across the pit
        // into the orb switch at (160, 64) and assert the orb activated.
        session.WalkTo(64, 112, keepUnhurt: true);
        session.Step(40, keepUnhurt: true);
        session.WalkTo(128, 128, keepUnhurt: true);
        session.Hold("right", 4, keepUnhurt: true);
        session.Press("a", settle: 4);
        session.WalkTo(160, 112, keepUnhurt: true);
        session.Hold("up", 4, keepUnhurt: true);
        session.Press("a", settle: 4);
        session.Step(40, keepUnhurt: true);
        var chasm = (await runtime.ReadWorldAsync()).Scenes.Single(scene => scene.Name == "Chasm");
        Assert.Contains(chasm.Changes, change => change.Column == 10 && change.Row == 4);

        // Cross bridge north, collect Key #2, return to Entry via NE shortcut, unlock north door to Lair.
        session.WalkTo(96, 112, keepUnhurt: true);
        session.WalkTo(96, 48, keepUnhurt: true);
        session.WalkTo(176, 48, keepUnhurt: true);
        session.WalkTo(176, 32, keepUnhurt: true);
        session.WalkTo(176, 48, keepUnhurt: true);
        session.WalkTo(96, 48, keepUnhurt: true);
        session.WalkIntoDoor(0, 48, "left", expectedRoom: "Entry");

        session.WalkTo(192, 48, keepUnhurt: true);
        ClearPot("left");
        session.WalkTo(96, 48, keepUnhurt: true);
        ClearPot("up");
        session.WalkTo(96, 16, keepUnhurt: true);
        session.WalkIntoDoor(96, 0, "up", expectedRoom: "Lair");

        // Boss at (96, 32) spawns in Lair; inspect live Boss HP through AI.Expose("boss").
        session.Step(6, keepUnhurt: true);
        var lairState = await runtime.Session.ReadStateAsync();
        var bossSlot = AsStruct(AsArray(AsStruct(lairState.Resources["boss"])["slots"])[0]);
        Assert.True(AsBool(bossSlot["live"]), "Boss did not spawn in Lair.");
        Assert.Equal(6, AsInt(AsStruct(bossSlot["body"])["hp"]));

        // Trigger HeroDied (hero falls to 0 HP -> respawns at last save in Lair door, emitting HeroDied, preserving memory).
        var hpAddr = FindFieldAddress(manifest, "player", "body", "hp");
        session.SetWram(hpAddr, 0);
        session.Step(12, allowTransition: true);
        var deathPoll = await runtime.PollAndRecordAsync();
        Assert.Contains(deathPoll.Events, ev => ev.Name == "HeroDied");
        Assert.Equal(1, AsInt(AsStruct((await runtime.Session.ReadStateAsync()).Resources["telemetry"])["deaths"]));
        // Real AIHostRuntime.PollAndRecordAsync() recorded HeroDied, which starts no new game: memory must stay active.
        Assert.Single(memoryStore.List());
        Assert.Single(memoryStore.GetArchives());

        // Step back through the Lair exit door into Entry so Keep() persists deaths=1 alongside lockOpened,
        // then power-cycle with the battery SRAM and verify exposed telemetry matches the resumed game state.
        session.WalkIntoDoor(96, 144, "down", expectedRoom: "Entry");
        var battery = Assert.IsType<byte[]>(session.Battery);
        var resumed = Session.Start(battery);
        var resumedTelemetry = AsStruct(resumed.ReadState().Resources["telemetry"]);
        Assert.Equal("Entry", AsEnumName(resumedTelemetry["room"]));
        Assert.True(AsBool(resumedTelemetry["lockOpened"]));
        Assert.Equal(1, AsInt(resumedTelemetry["deaths"]));
        resumed.AssertSafe();

        // A fresh playthrough (no save -> dying restarts via NewGame) emits AIEvent.NewGame through AI.EmitNewGame, which
        // the game's manifest marks as starting a new game, so AIHostRuntime archives memory.
        var fresh = Session.Start();
        await using var freshRuntime = new AIHostRuntime(manifest, fresh.Transport, memoryStore, AssetRoot, clock: fresh.Clock);
        await freshRuntime.ConnectAsync();
        Assert.Empty(memoryStore.List());
        Assert.Equal(2, memoryStore.GetArchives().Count);
        memoryStore.Add("Met the hero again.", game: 3, "companion");
        fresh.Step(4);
        Assert.Equal(AIBarkStatus.Shown, (await freshRuntime.Session.ShowBarkAsync("Wand on B")).Status);
        fresh.Step(4);
        AssertScreenText(fresh, [(1, BarkHudRow, "Wand on B         ")], blank: (0, BarkHudRow));
        fresh.SetWram(hpAddr, 0);
        fresh.Step(12, allowTransition: true);
        // The new game loads the overworld with the display off, 12 frames with the house (#4477).
        fresh.StepUntil(() => fresh.DisplayOn, 30, "The new game's overworld does not come in.");
        var newGamePoll = await freshRuntime.PollAndRecordAsync();
        Assert.Contains(newGamePoll.Events, ev => ev is { Name: "NewGame", StartsNewGame: true });
        Assert.Empty(memoryStore.List());
        Assert.Equal(3, memoryStore.GetArchives().Count);

        // The bark of the game before does not stay on the new game's HUD (#4273).
        fresh.Step(4);
        AssertScreenText(fresh, [(1, BarkHudRow, "                  ")], blank: (0, BarkHudRow));
        fresh.AssertSafe();

        session.AssertSafe();
    }

    // #4262: Following walks the hero's own path at his speed, so Lyra goes around the stone block east of the village
    // (tiles 28-33 x 19-23, x 448-543, y 304-383) behind him instead of pressing its west face, and stops 32 steps of path
    // behind him without moving again.
    [Fact]
    public async Task Following_walks_the_heros_path_around_an_obstacle_at_his_speed_and_stops_behind_him()
    {
        var session = Session.Start();
        var manifest = session.Manifest;
        await using var runtime = new AIHostRuntime(manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.Step(4);

        session.WalkTo(416, 336, keepUnhurt: true);
        await Act(runtime, "Teleport", ("room", "World"), ("targetX", 384), ("targetY", 336));
        await Act(runtime, "Follow");
        session.Step(30, keepUnhurt: true);
        Assert.Equal((384, 336), Place(session));

        // Down, east under the block, then up its east face: the straight line from her to him crosses the block. Once on
        // his path she steps only where he stepped, as fast as he does.
        var heroPath = new HashSet<(int X, int Y)> { (416, 336) };
        var lyraPath = new List<(int X, int Y)>();
        void Track(string? button, int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                if (button is null)
                {
                    session.Step(1, keepUnhurt: true);
                }
                else
                {
                    session.Hold(button, 1, keepUnhurt: true);
                }

                var state = session.ReadState();
                var hero = AsStruct(AsStruct(state.Resources["player"])["body"]);
                var villager = AsStruct(state.Resources["villager"]);
                heroPath.Add((AsInt(hero["x"]), AsInt(hero["y"])));
                lyraPath.Add((AsInt(villager["x"]), AsInt(villager["y"])));
            }
        }

        // Keep every frame in the path, including the ones with no movement.
        void FollowTo(string button, int x, int y, int budget)
        {
            for (var frame = 0; frame < budget && Hero(session) != (x, y); frame++)
                Track(button, 1);
            Assert.Equal((x, y), Hero(session));
        }

        Track("down", 64);
        FollowTo("right", 512, 400, 96);
        var (startX, startY) = lyraPath[^1];
        Assert.True(startY == 400, $"Lyra is not on the hero's eastward leg under the block: ({startX}, {startY}).");
        FollowTo("right", 544, 400, 32);
        var (walkedX, walkedY) = lyraPath[^1];
        Assert.True(walkedY == 400 && walkedX - startX == 32, $"Lyra did not walk the hero's path at his speed: ({startX}, 400) -> ({walkedX}, {walkedY}).");
        Assert.Equal("Right", Villager(session).Facing);

        // The hero stops just past the block's corner, 16 px up its east face: she stops 32 steps of his path behind him,
        // at the foot of the block, though the straight line to him is shorter.
        FollowTo("right", 560, 400, 16);
        FollowTo("up", 560, 384, 16);
        Track(null, 60);
        Assert.True(lyraPath[^1].Y == 400 && lyraPath[^1].X >= 540, $"Lyra stopped at {lyraPath[^1]}, not 32 steps of the hero's path behind him.");

        FollowTo("up", 560, 336, 48);
        Track(null, 60);
        Assert.Equal((560, 368), lyraPath[^1]);
        var joined = lyraPath.FindIndex(heroPath.Contains);
        var offPath = lyraPath.Skip(joined).Where(place => !heroPath.Contains(place)).ToList();
        Assert.True(joined >= 0 && offPath.Count == 0, $"Lyra left the hero's path at {string.Join(", ", offPath.Take(4))}.");
        for (var frame = 0; frame < 60; frame++)
        {
            session.Step(1, keepUnhurt: true);
            Assert.Equal((560, 368), Place(session));
        }

        // The hero walks back down into her (48 frames to y 384, keeping her backoff above the south border at y 416):
        // she meets him and backs off him (#4347), instead of retracing his steps north to y 336 or letting him walk over her.
        var northmost = 368;
        for (var frame = 0; frame < 48; frame++)
        {
            session.Hold("down", 1, keepUnhurt: true);
            var (hero, lyra) = (Hero(session), Place(session));
            northmost = Math.Min(northmost, lyra.Y);
            Assert.True(
                Math.Max(Math.Abs(lyra.X - hero.X), Math.Abs(lyra.Y - hero.Y)) >= 16,
                $"Lyra ({lyra.X}, {lyra.Y}) is on the hero ({hero.X}, {hero.Y}).");
        }

        session.Step(30, keepUnhurt: true);
        Assert.True(northmost >= 352, $"Lyra retraced the hero's steps north to y {northmost} when he came back to her.");
        Assert.Equal(16, Place(session).Y - Hero(session).Y);

        Assert.Equal("Follow", Villager(session).Mode);
        session.AssertSafe();
    }

    // #4262: GoTo routes around what blocks the straight line and reports the outcome, Arrived or Blocked, in
    // villager.goal and the CompanionStopped event; Lead walks ahead of the hero, waits when he lags and turns back to
    // following him when he walks away.
    [Fact]
    public async Task GoTo_and_Lead_route_around_obstacles_report_their_outcome_and_never_press_a_wall()
    {
        var session = Session.Start();
        var manifest = session.Manifest;
        await using var runtime = new AIHostRuntime(manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.Step(4, keepUnhurt: true);
        await runtime.PollAndRecordAsync();

        // A point behind the block, seen from its west face: she goes around it and arrives.
        await Act(runtime, "Teleport", ("room", "World"), ("targetX", 416), ("targetY", 336));
        await Act(runtime, "GoTo", ("targetX", 560), ("targetY", 336));
        session.Step(400, keepUnhurt: true);
        var arrived = Villager(session);
        Assert.Equal((560, 336), (arrived.X, arrived.Y));
        Assert.Equal(("Stay", "Arrived"), (arrived.Mode, arrived.Goal));
        Assert.Contains((await runtime.PollAndRecordAsync()).Events, ev => ev.Name == "CompanionStopped" && ev.Arg0 == Goal(manifest, "Arrived"));

        // A point inside the block: she tries, gives up, says so, and then stands still instead of pressing a wall.
        await Act(runtime, "GoTo", ("targetX", 480), ("targetY", 336));
        session.Step(4, keepUnhurt: true);
        Assert.Equal("Left", Villager(session).Facing);
        session.Step(600, keepUnhurt: true);
        var blocked = Villager(session);
        Assert.Equal(("Stay", "Blocked"), (blocked.Mode, blocked.Goal));
        Assert.Contains((await runtime.PollAndRecordAsync()).Events, ev => ev.Name == "CompanionStopped" && ev.Arg0 == Goal(manifest, "Blocked"));
        var gaveUpAt = Place(session);
        session.Step(60, keepUnhurt: true);
        Assert.Equal(gaveUpAt, Place(session));

        // Lead from beside the hero, who stands: she walks ahead and waits once he is 48 px behind, facing him, for as
        // long as he stands, here ten seconds (#4347); once he walks away from her, 96 px, she turns back to following him.
        session.WalkTo(288, 256, keepUnhurt: true);
        await Act(runtime, "Teleport", ("room", "World"), ("targetX", 288), ("targetY", 272));
        await Act(runtime, "Lead", ("targetX", 288), ("targetY", 400));
        session.Step(90, keepUnhurt: true);
        var waiting = Villager(session);
        Assert.True(waiting.Y > 300 && waiting.Y < 312 && waiting.Mode == "Lead", $"Lyra leading did not wait for the hero: ({waiting.X}, {waiting.Y}) {waiting.Mode}.");
        Assert.Equal("Up", waiting.Facing);
        session.Step(600, keepUnhurt: true);
        Assert.Equal(waiting, Villager(session));
        session.WalkTo(288, 224, keepUnhurt: true);
        Assert.Equal(("Lead", "Walking"), (Villager(session).Mode, Villager(session).Goal));
        session.WalkTo(288, 200, keepUnhurt: true);
        var turned = Villager(session);
        Assert.Equal(("Follow", "HeroLeft"), (turned.Mode, turned.Goal));
        Assert.Contains((await runtime.PollAndRecordAsync()).Events, ev => ev.Name == "CompanionStopped" && ev.Arg0 == Goal(manifest, "HeroLeft"));
        session.Step(120, keepUnhurt: true);
        Assert.InRange(Villager(session).Y - 200, 16, 32);

        // Lead again with the hero walking behind her: she stays ahead of him and arrives.
        await Act(runtime, "Lead", ("targetX", 288), ("targetY", 400));
        session.Step(10, keepUnhurt: true);
        session.WalkTo(288, 384, keepUnhurt: true);
        session.Step(30, keepUnhurt: true);
        var led = Villager(session);
        Assert.Equal((288, 400), (led.X, led.Y));
        Assert.Equal(("Stay", "Arrived"), (led.Mode, led.Goal));
        session.AssertSafe();
    }

    // #4311: Lyra walks on her sheet's frames (its Game Boy variant: front walk, back walk, side walks 1 and 2). Walking
    // down she shows the front, and up the back, each alternating with its mirror; walking right the side's two frames,
    // and left the same mirrored; her stride changes every 8 frames she walks. Stopped, she shows her direction's first
    // frame.
    [Fact]
    public async Task Lyra_shows_the_frames_of_the_way_she_walks_on_both_strides_and_her_first_frame_when_she_stops()
    {
        var session = Session.Start();
        await using var runtime = new AIHostRuntime(session.Manifest, session.Transport, new EpisodicMemoryStore(), AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.WalkTo(288, 256, keepUnhurt: true);
        await Act(runtime, "Teleport", ("room", "World"), ("targetX", 320), ("targetY", 240));
        session.Step(4, keepUnhurt: true);

        async Task<(HashSet<(int Frame, bool Flipped)> Walking, int Changes, (int Frame, bool Flipped) Stopped)> Leg(int x, int y)
        {
            await Act(runtime, "GoTo", ("targetX", x), ("targetY", y));
            session.Step(4, keepUnhurt: true);
            var drawn = new List<(int Frame, bool Flipped)>();
            for (var frame = 0; frame < 32; frame++)
            {
                session.Step(1, keepUnhurt: true);
                drawn.Add(LyraDrawn(session));
            }

            session.Step(40, keepUnhurt: true);
            Assert.Equal((x, y), Place(session));
            var changes = drawn.Zip(drawn.Skip(1)).Count(pair => pair.First != pair.Second);
            return ([.. drawn], changes, LyraDrawn(session));
        }

        // A first leg of 40 px leaves her on her second stride when she stops, which her stopped frame does not show.
        var down = await Leg(320, 280);
        var left = await Leg(272, 280);
        var up = await Leg(272, 240);
        var right = await Leg(320, 240);
        // Down and left at once: a step on each axis every frame, the vertical one last, so she faces down, and her stride
        // still changes every 8 frames.
        var diagonal = await Leg(272, 288);

        Assert.Equal([(0, false), (0, true)], down.Walking.Order());
        Assert.Equal([(2, true), (3, true)], left.Walking.Order());
        Assert.Equal([(1, false), (1, true)], up.Walking.Order());
        Assert.Equal([(2, false), (3, false)], right.Walking.Order());
        Assert.Equal([(0, false), (0, true)], diagonal.Walking.Order());
        Assert.All([down.Changes, left.Changes, up.Changes, right.Changes, diagonal.Changes], changes => Assert.InRange(changes, 3, 4));
        Assert.Equal(((0, false), (2, true), (1, false), (2, false), (0, false)), (down.Stopped, left.Stopped, up.Stopped, right.Stopped, diagonal.Stopped));
        session.AssertSafe();
    }

    // The frame of Lyra's sheet the last frame drew, and whether mirrored: the one 16x16 picture of two 8x16 sprites side
    // by side that is a frame of the sheet or its mirror.
    private static (int Frame, bool Flipped) LyraDrawn(Session session)
    {
        var sheet = LyraSheet.Value;
        return Assert.Single(
            from picture in session.ShownPictures()
            from frame in Enumerable.Range(0, sheet.Count)
            from flipped in new[] { false, true }
            where picture.SequenceEqual(flipped ? Mirror(sheet[frame]) : sheet[frame])
            select (frame, flipped));
    }

    private static readonly Lazy<IReadOnlyList<string[]>> LyraSheet = new(() =>
        GameBoySpriteAssetCompiler.Shades(AsepriteFile.Read(TestRepository.Path($"{SampleDirRelative}/assets/sprites/villager.gb.aseprite")).Sheet("villager", "Villager"))
            .Frames.Select(frame => frame.ToArray()).ToArray());

    private static string[] Mirror(string[] rows) => [.. rows.Select(row => new string([.. row.Reverse()]))];

    private static async Task Act(AIHostRuntime runtime, string action, params (string Name, object? Value)[] args)
    {
        var result = await runtime.Session.ExecuteActionAsync("CompanionActions", action, args.ToDictionary(a => a.Name, a => a.Value));
        Assert.Equal(AICommandStatus.Applied, result.Status);
    }

    private static (int X, int Y) Place(Session session)
    {
        var villager = Villager(session);
        return (villager.X, villager.Y);
    }

    private static (int X, int Y, string Mode, string Goal, string Facing) Villager(Session session)
    {
        var villager = AsStruct(session.ReadState().Resources["villager"]);
        return (AsInt(villager["x"]), AsInt(villager["y"]), AsEnumName(villager["mode"]), AsEnumName(villager["goal"]), AsEnumName(villager["facing"]));
    }

    private static byte Goal(AIManifest manifest, string name) =>
        checked((byte)manifest.FindResource("villager")!.Storage.Fields.Single(f => f.Name == "goal").Storage.EnumValues.Single(kv => kv.Value == name).Key);

    // #4254: A held for about two seconds in the bag erases the save and starts a new game, whose NewGame event resets
    // the companion's memory; a short press and a shorter hold leave the bag and the game as they were.
    [Fact]
    public async Task A_held_for_two_seconds_in_the_bag_erases_the_save_and_starts_a_new_game()
    {
        var session = Session.Start();
        var manifest = session.Manifest;
        var memoryStore = new EpisodicMemoryStore();
        await using var runtime = new AIHostRuntime(manifest, session.Transport, memoryStore, AssetRoot, clock: session.Clock);
        await runtime.ConnectAsync();
        session.Step(4);
        var newGame = Progress(session);

        // The cave's door saves the game in Entry; the hero also carries gems the new game does not give.
        session.WalkTo(272, 256, keepUnhurt: true);
        session.WalkTo(256, 96, keepUnhurt: true);
        session.WalkTo(320, 80, keepUnhurt: true);
        session.WalkIntoDoor(320, 32, "up", expectedRoom: "Entry");
        session.SetWram(FindFieldAddress(manifest, "player", "gems"), 7);
        await runtime.PollAndRecordAsync();
        var saved = Progress(session);
        Assert.NotEqual(newGame, saved);

        // A held since before the bag opened, two seconds in all but less in the bag, restarts nothing.
        session.PressWhileHolding("a", 100, "start", settle: 40);
        Assert.True(session.ShowsCoverAtRow(0), "Start did not open the bag.");
        Assert.All(session.Hud(), shade => Assert.Equal(session.ScreenPixel(0, 0), shade)); // the bag hides the HUD (#4284)
        Assert.Equal(saved, Progress(session));
        session.Press("a", settle: 8);
        session.Hold("a", 110);
        session.Step(30);
        Assert.True(session.ShowsCoverAtRow(0), "A short of two seconds closed the bag.");
        Assert.Equal(saved, Progress(session));
        Assert.DoesNotContain((await runtime.PollAndRecordAsync()).Events, ev => ev.StartsNewGame);

        session.Hold("a", 130, allowTransition: true);
        session.Step(30, allowTransition: true);
        Assert.False(session.ShowsCoverAtRow(0), "The new game shows the bag.");
        Assert.Equal(newGame, Progress(session));
        Assert.Contains((await runtime.PollAndRecordAsync()).Events, ev => ev is { Name: "NewGame", StartsNewGame: true });

        // The next power on finds no save and starts a new game, not Entry's.
        var poweredOn = Session.Start(Assert.IsType<byte[]>(session.Battery));
        Assert.Equal(newGame, Progress(poweredOn));
        session.AssertSafe();
        poweredOn.AssertSafe();
    }

    // What the save holds and the new game resets: the hero's room, place, hearts, gems, keys, potions, wand and item,
    // and the telemetry the scenes remember.
    private static string Progress(Session session)
    {
        var state = session.ReadState();
        var player = AsStruct(state.Resources["player"]);
        var body = AsStruct(player["body"]);
        var telemetry = AsStruct(state.Resources["telemetry"]);
        return string.Join(
            ' ',
            AsEnumName(telemetry["room"]),
            AsInt(body["x"]),
            AsInt(body["y"]),
            AsInt(body["hp"]),
            AsInt(player["gems"]),
            AsInt(player["keys"]),
            AsInt(player["potions"]),
            AsBool(player["hasWand"]),
            AsInt(player["item"]),
            AsBool(telemetry["chestOpened"]),
            AsBool(telemetry["lockOpened"]),
            AsBool(telemetry["bossDefeated"]),
            AsInt(telemetry["deaths"]));
    }

    private static ushort FindFieldAddress(AIManifest manifest, string resourceName, params string[] fieldPath)
    {
        var node = manifest.FindResource(resourceName)!.Storage;
        foreach (var segment in fieldPath)
        {
            node = node.Fields.Single(f => f.Name == segment).Storage;
        }

        return node.Address!.Value;
    }

    private const string ServiceToken = "s3cret-token";

    // The service on a free loopback port, with the console it serves as `handheld` to the owner of ServiceToken: it runs
    // the session's ROM, through `transport` when given, else the session's, and its catalog holds the sample's Game Boy
    // bundle, written under `work`. The host writes its trace to `trace` when given.
    private static (AIConsole Console, McpHttpServer Server) Serve(
        Session session, DirectoryInfo work, IEmulatorConnection? transport = null, AIHostTrace? trace = null)
    {
        var gamesDirectory = WriteSampleCatalog(Path.Combine(work.FullName, "games"));
        var games = new McpGameRegistry(gamesDirectory, AIGameCatalog.Load(gamesDirectory));
        var console = new AIConsole(
            games.Catalog,
            transport ?? session.Transport,
            (bundle, memory) => new AIHostRuntime(bundle.Manifest, memory, new EpisodicMemoryStore(), bundle.Root, clock: session.Clock, trace: trace));
        return (console, new McpHttpServer(
            new IPEndPoint(IPAddress.Loopback, 0),
            [new McpServiceUser("owner", ServiceToken, games, new Dictionary<string, AIConsole> { ["handheld"] = console })]));
    }

    private static IReadOnlyDictionary<string, AIValue> AsStruct(AIValue value) =>
        Assert.IsType<AIStructValue>(value).Fields;

    private static IReadOnlyList<AIValue> AsArray(AIValue value) =>
        Assert.IsType<AIArrayValue>(value).Elements;

    // The value a SceneAsset field holds when it names the scene, as the manifest gives it.
    private static int SceneValue(AIManifest manifest, string scene) => manifest.Assets.Scenes.Single(asset => asset.Name == scene).Value;

    private static int AsInt(AIValue value) =>
        checked((int)Assert.IsType<AIScalarValue>(value).RawValue);

    private static bool AsBool(AIValue value) =>
        Assert.IsType<AIScalarValue>(value).BoolValue ?? (Assert.IsType<AIScalarValue>(value).RawValue != 0);

    private static string AsEnumName(AIValue value) =>
        Assert.IsType<AIScalarValue>(value).EnumName ?? throw new InvalidOperationException("Expected enum label.");

    // Plays the game a frame at each look, as a console runs while a host in another process works, until done holds; with
    // asked, only at the looks where it holds, as a console that waits for its host.
    private static void PlayUntil(Session session, Func<bool> done, Func<bool>? asked = null) =>
        Poll.Until(() =>
        {
            if (done())
            {
                return true;
            }

            if (asked?.Invoke() ?? true)
            {
                session.Step(1);
            }

            return false;
        });

    private static void AssertScreenText(Session session, (int Column, int Row, string Text)[] lines, (int Column, int Row) blank)
    {
        var mismatch = ScreenTextMismatch(session, lines, blank);
        Assert.True(mismatch is null, mismatch);
    }

    private static string? ScreenTextMismatch(Session session, (int Column, int Row, string Text)[] lines, (int Column, int Row) blank) =>
        RuntimeTilemapSetCases.TextMismatch(
            session.ScreenPixel,
            session.ScreenRgb,
            lines,
            blank,
            columns: 20,
            font: (TestRepository.File("samples/emberwick-ai/assets/fonts/font.png"), EmberwickAIFontCharacters));

    // Over 40 frames, the more-text marker in the box's last cell, the right margin of its last row (#4268), shows on some
    // and is blank on others.
    private static void AssertMarkerBlinks(Session session, string page)
    {
        var shown = 0;
        var hidden = 0;
        for (var frame = 0; frame < 40; frame++)
        {
            session.Step(1);
            if (ScreenTextMismatch(session, [(19, AIDialogueTop + 5, ">")], blank: (0, AIDialogueTop)) is null) { shown++; }
            if (ScreenTextMismatch(session, [(19, AIDialogueTop + 5, " ")], blank: (0, AIDialogueTop)) is null) { hidden++; }
        }

        Assert.True(shown > 0 && hidden > 0, $"{page}: the marker showed on {shown} frames and was blank on {hidden} of 40.");
    }

    private sealed class Session
    {
        private readonly GameBoyTestCpu cpu;
        private readonly HeadlessMachine machine;
        private readonly AIManifest manifest;
        private readonly ushort heartbeatAddr;
        private readonly ushort playerHurtAddr;
        private byte heartbeatCounter;
        private int frameCounter;
        private bool keepHeartbeatAlive;

        // While a step runs: whether the display may go off, and whether the hero is kept unhurt.
        private bool allowTransition;
        private bool keepUnhurt;

        private Session(GameBoyTestCpu cpu, HeadlessMachine machine, AIManifest manifest)
        {
            this.cpu = cpu;
            this.machine = machine;
            this.manifest = manifest;
            heartbeatAddr = manifest.Protocol.Fields.HostHeartbeat;
            playerHurtAddr = FindFieldAddress(manifest, "player", "hurt");
            Transport = machine.Console(onHostWrite: KeepHeartbeatAlive);
            BusTransport = machine.Console(bus: true, onHostWrite: KeepHeartbeatAlive);
            Player = machine.Player(manifest);
            machine.BeforeFrame = BeforeFrame;
            machine.AfterFrame = AfterFrame;
        }

        public AIManifest Manifest => manifest;

        /// <summary>The player's hand on the game's RAM: the hero, the placed actors, the doors.</summary>
        public GamePlayer Player { get; }

        public HeadlessEmulatorTransport Transport { get; }

        /// <summary><see cref="Transport"/> with the whole CPU bus for <c>READ_CORE_MEMORY</c>, as Gambatte gives it.</summary>
        public HeadlessEmulatorTransport BusTransport { get; }

        public IAIHostClock Clock => machine.Clock;

        /// <summary>The buttons held on the frames that run next.</summary>
        public ISet<string> Held => machine.Held;

        /// <summary>What runs after each frame, as RetroArch answers its network commands between frames.</summary>
        public Action? BetweenFrames { get; set; }

        public byte[]? Battery => cpu.Battery;

        public static Session Start(byte[]? battery = null) =>
            Start(CompiledSample.Build.Rom, CompiledSample.Bundle.Manifest, battery);

        /// <summary>A session running <paramref name="rom"/>, whose RAM <paramref name="manifest"/> describes.</summary>
        public static Session Start(byte[] rom, AIManifest manifest, byte[]? battery = null)
        {
            var (cpu, machine) = HeadlessGame.PowerOn(rom, battery);
            machine.Step(40);
            return new Session(cpu, machine, manifest);
        }

        public AIGameSession CreateHostSession() => new(manifest, Transport, clock: Clock);

        public void StopHeartbeat() => keepHeartbeatAlive = false;

        /// <summary>What a write of the host does: the ROM sees its heartbeat from then on.</summary>
        public void KeepHeartbeatAlive() => keepHeartbeatAlive = true;

        /// <summary>The mailbox's tick, which the ROM advances once a frame.</summary>
        public ushort RomTick()
        {
            var tick = manifest.Protocol.Fields.Tick;
            return (ushort)(cpu.Wram(tick) | cpu.Wram((ushort)(tick + 1)) << 8);
        }

        public bool DisplayOn => (cpu.IoRegister(Lcdc) & 0x80) != 0;

        // BGP, OBP0 and OBP1.
        public byte[] Palettes() => [cpu.IoRegister(0xFF47), cpu.IoRegister(0xFF48), cpu.IoRegister(0xFF49)];

        public IReadOnlyList<IoWrite> IoWrites => cpu.IoWrites;

        public bool IsConnected() => cpu.Wram(manifest.Protocol.Fields.Connected) != 0;

        public byte Wram(ushort address) => cpu.Wram(address);

        public void SetWram(ushort address, byte value) => cpu.SetWram(address, value);

        /// <summary>
        /// The console as RetroArch with Gambatte shows it to a host: its RAM, and the whole CPU bus for
        /// <c>READ_CORE_MEMORY</c>; unlike <see cref="Transport"/>, no write of the host keeps the ROM's heartbeat alive,
        /// so the ROM stays connected only while the host's own heartbeat comes.
        /// </summary>
        public HeadlessEmulatorTransport Console() => machine.Console(bus: true);

        public uint ScreenPixel(int x, int y) => cpu.ShownBackgroundShade(x, y);

        public uint ScreenRgb(int x, int y) => (3 - ScreenPixel(x, y)) * 0x555555;

        public bool ShowsCoverAtRow(int screenRow) => cpu.ShownBackgroundMap(screenRow * 8) == SecondMap;

        // The OAM entries on screen: Y from 1 to 159 and X from 1 to 167.
        public int ShownSprites() =>
            Enumerable.Range(0, 40).Count(entry =>
                cpu.Oam((ushort)(0xFE00 + (entry * 4))) is > 0 and < 160 && cpu.Oam((ushort)(0xFE01 + (entry * 4))) is > 0 and < 168);

        // The 16x16 pictures the last frame drew with two 8x16 sprites side by side on one line, hidden ones apart (a Y
        // of 0), which keep what an earlier frame drew: each pixel's color, '0' where it is transparent, with each
        // sprite's X flip applied.
        public IEnumerable<string[]> ShownPictures()
        {
            var entries = Enumerable.Range(0, 40).Select(entry => (ushort)(0xFE00 + (entry * 4))).ToArray();
            return
                from left in entries
                from right in entries
                where cpu.ShownOam(left) != 0 && cpu.ShownOam(left) == cpu.ShownOam(right) && cpu.ShownOam((ushort)(right + 1)) == cpu.ShownOam((ushort)(left + 1)) + 8
                select Enumerable.Range(0, 16).Select(row => ShownRow(left, row) + ShownRow(right, row)).ToArray();
        }

        // A row of an 8x16 sprite's picture, as ShownPictures reads it.
        private string ShownRow(ushort entry, int row)
        {
            var tile = cpu.ShownOam((ushort)(entry + 2)) & 0xFE;
            var flipped = (cpu.ShownOam((ushort)(entry + 3)) & 0x20) != 0;
            var address = (ushort)(0x8000 + (tile * 16) + (row * 2));
            var low = cpu.Vram(address);
            var high = cpu.Vram((ushort)(address + 1));
            var colors = Enumerable.Range(0, 8).Select(column => (char)('0' + (((high >> (7 - column)) & 1) << 1 | ((low >> (7 - column)) & 1))));
            return new string([.. flipped ? colors.Reverse() : colors]);
        }

        // The HUD's rows as they show, the box's last two while AIDialogue is open.
        public uint[] Hud() =>
            [.. from y in Enumerable.Range(PlayfieldRows * 8, HudRows * 8) from x in Enumerable.Range(0, 160) select cpu.ShownBackgroundShade(x, y)];

        // The sprites of the last frame drawn that show on the screen at a line or below it: their OAM Y less 16, plus
        // their height (LCDC bit 2), passes the line, and their X is on screen.
        public int SpritesReaching(int line)
        {
            var height = (cpu.IoRegister(Lcdc) & 0x04) != 0 ? 16 : 8;
            return Enumerable.Range(0, 40).Count(entry =>
                cpu.ShownOam((ushort)(0xFE00 + (entry * 4))) is var y and > 0 and < 160
                && y - 16 + height > line
                && cpu.ShownOam((ushort)(0xFE01 + (entry * 4))) is > 0 and < 168);
        }

        /// <summary>Puts the hero at a place of his room, facing a way, as #4457's scenes do.</summary>
        public void Place(int x, int y, string facing) => Player.PlaceHero(x, y, facing);

        public void SetWord(ushort address, int value)
        {
            cpu.SetWram(address, (byte)value);
            cpu.SetWram((ushort)(address + 1), (byte)(value >> 8));
        }

        public uint[] BackgroundAboveHud() =>
            [.. from y in Enumerable.Range(0, PlayfieldRows * 8) from x in Enumerable.Range(0, 160) select cpu.BackgroundShade(x, y)];

        public AIStateSnapshot ReadState() =>
            new AIStateReader(manifest, Transport).ReadAllResourcesAsync().GetAwaiter().GetResult();

        public void Step(int frames, bool allowTransition = false, bool keepUnhurt = false)
        {
            var outer = (this.allowTransition, this.keepUnhurt);
            (this.allowTransition, this.keepUnhurt) = (allowTransition, keepUnhurt);
            machine.Step(frames);
            (this.allowTransition, this.keepUnhurt) = outer;
        }

        // Before every frame, a step's or one of the host's waits: the hero kept unhurt, and once the host wrote, its
        // heartbeat every 16 frames, from 1 to 255 and round again.
        private void BeforeFrame()
        {
            if (keepUnhurt)
            {
                cpu.SetWram(playerHurtAddr, 2);
            }

            if (keepHeartbeatAlive && (frameCounter & 15) == 0)
            {
                heartbeatCounter = (byte)((heartbeatCounter % 255) + 1);
                cpu.SetWram(heartbeatAddr, heartbeatCounter);
            }
        }

        // After every frame: what runs between frames, and the display still on unless the step lets it go off.
        private void AfterFrame()
        {
            frameCounter++;
            BetweenFrames?.Invoke();
            if (!allowTransition)
            {
                Assert.True(DisplayOn, "Display went off during gameplay.");
            }
        }

        // Steps, the hero left to the fights and the display allowed off for a fall's respawn, until the condition holds.
        public void StepUntil(Func<bool> condition, int frames, string failure)
        {
            for (var frame = 0; !condition(); frame++)
            {
                Assert.True(frame < frames, failure);
                Step(1, allowTransition: true);
            }
        }

        public void Hold(string button, int frames, bool keepUnhurt = false, bool allowTransition = false)
        {
            cpu.Held.Add(button);
            Step(frames, allowTransition, keepUnhurt);
            cpu.Held.Remove(button);
        }

        public void Press(string button, int settle = 4)
        {
            cpu.Held.Add(button);
            Step(2);
            cpu.Held.Remove(button);
            Step(settle);
        }

        // Holds `held` for some frames, then presses `button` with it still held, and lets both go after `settle` frames.
        public void PressWhileHolding(string held, int before, string button, int settle)
        {
            cpu.Held.Add(held);
            Step(before);
            Press(button, settle);
            cpu.Held.Remove(held);
        }

        public void WalkTo(int targetX, int targetY, bool keepUnhurt = false)
        {
            for (var step = 0; step < 1600; step++)
            {
                var (x, y) = Player.Hero;
                if (x == targetX && y == targetY)
                {
                    return;
                }

                var dir = y != targetY
                    ? (y > targetY ? "up" : "down")
                    : (x > targetX ? "left" : "right");
                cpu.Held.Add(dir);
                Step(1, keepUnhurt: keepUnhurt);
                cpu.Held.Remove(dir);
            }

            Assert.Fail($"Hero failed to reach ({targetX}, {targetY}); stopped at {Player.Hero}.");
        }

        public void WalkIntoDoor(int doorX, int doorY, string direction, string expectedRoom)
        {
            for (var step = 0; step < 600 && Player.Room != expectedRoom; step++)
            {
                var move = Player.DoorStep(doorX, doorY, direction);
                cpu.Held.Add(move);
                Step(1, allowTransition: true, keepUnhurt: true);
                cpu.Held.Remove(move);
            }

            Assert.Equal(expectedRoom, Player.Room);
            Step(20, allowTransition: true);
            Assert.True(DisplayOn, $"Display did not come back on after entering {expectedRoom}.");
        }

        public void AssertSafe()
        {
            Assert.Equal(0, cpu.ResetCount);
            Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
            Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        }
    }

    // A host clock independent of the ROM's frames, as on a live emulator that pauses or runs faster than real time (#4419).
    private sealed class ManualHostClock : IAIHostClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan delta) => UtcNow += delta;

        public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            UtcNow += delay;
            return ValueTask.CompletedTask;
        }
    }
}
