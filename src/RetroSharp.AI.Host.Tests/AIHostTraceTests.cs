namespace RetroSharp.AI.Host.Tests;

using System.Text.Json.Nodes;
using Xunit;

public sealed class AIHostTraceTests
{
    // #4359: each transaction the session commits or sees is a line with the ROM's tick of its moment and the host's time:
    // a preload, the page and the menu it serves, a bark shown and one refused, a command the game never answers, a bark
    // cleared, a reloaded state and the request it holds again.
    [Fact]
    public async Task Each_transaction_is_a_line_with_the_roms_tick_of_its_moment()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: true));
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 100);
        var written = new StringWriter();
        using var trace = new AIHostTrace(written);
        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock(), trace: trace);
        await session.ConnectAsync();

        await session.PreloadDialogueAsync(string.Empty, explicitPages: ["Watch out ahead!", "Slimes!"], dialogueOptions: ["Go", "Wait"]);
        ram.WriteUInt16(TestFixtures.TickAddress, 101);
        ViewSwap(ram, reqSeq: 1, arg: 1);
        await session.ServiceDialogueRequestAsync();
        ram.WriteUInt16(TestFixtures.TickAddress, 102);
        ViewSwap(ram, reqSeq: 2, arg: 255);
        await session.ServiceDialogueRequestAsync();

        ram.WriteUInt16(TestFixtures.TickAddress, 103);
        await session.ShowBarkAsync("Slimes!");
        await session.ShowBarkAsync("Boss ahead!");
        ram.WriteUInt16(TestFixtures.TickAddress, 104);
        await session.ExecuteActionAsync(
            "CompanionActions", "MoveTo", new Dictionary<string, object?> { ["tx"] = 1, ["delta"] = 0, ["sprint"] = false, ["dir"] = "North" });
        ram.WriteUInt16(TestFixtures.TickAddress, 105);
        await session.ClearBarkAsync();
        ram.WriteUInt16(TestFixtures.TickAddress, 50);
        await session.PollAsync();

        // The reloaded state is from before the menu was served: its menu request is a request again.
        ram.WriteByte(TestFixtures.DlgRespSeqAddress, 1);
        ram.WriteUInt16(TestFixtures.TickAddress, 51);
        await session.ReadDialogueStateAsync();

        var lines = written.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
        Assert.Equal(
            [
                ("preload", 100), ("request:ViewSwap", 101), ("view:page", 101), ("request:ViewSwap", 102), ("view:menu", 102),
                ("bark:shown", 103), ("bark:rejected_busy", 103), ("command:sent", 104), ("command:timeout", 104), ("bark:cleared", 105),
                ("resync", 50), ("request:ViewSwap", 51),
            ],
            lines.Select(line => (Label(line), line["tick"]?.GetValue<int>())));
        Assert.Equal(("WATCH OUT AHEAD! SLIMES!", 2), (lines[0]["text"]!.GetValue<string>(), lines[0]["pages"]!.GetValue<int>()));
        Assert.Equal(1, lines[2]["page"]!.GetValue<int>());
        Assert.Equal("CompanionActions.MoveTo", lines[7]["action"]!.GetValue<string>());
        Assert.Equal("tick jumped backward (104 -> 50)", lines[10]["reason"]!.GetValue<string>());

        // The command waited out its timeout on the host's clock, which the wall time shows.
        Assert.Equal("2026-12-03T12:00:00.0000000Z", lines[0]["wall"]!.GetValue<string>());
        Assert.InRange(Wall(lines[8]) - Wall(lines[7]), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.1));

        static string Label(JsonObject line) =>
            string.Join(':', new[] { line["event"], line["kind"], line["status"], line["view"] }.OfType<JsonNode>().Select(node => node.GetValue<string>()));

        static DateTimeOffset Wall(JsonObject line) => DateTimeOffset.Parse(line["wall"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
    }

    // #4461: a look is a line, stamped with the tick of the host's last mailbox read, with the form it took and, when the
    // look got no picture, why (here neither the console nor the scene's map gives one, #4464): a talk's request, the
    // look and the reply then read in order on one timeline.
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "Nothing says where the screen of a 'gb' game stands in its scene, so no picture of it is placed. The map of scene 'Village' has no layer the manifest names as the one its scene is drawn from.")]
    public async Task A_look_is_a_line_with_its_form_and_why_its_picture_is_missing(bool describesScreen, string? missing)
    {
        var assets = TestFixtures.CreateTempEmberAssetsDir();
        try
        {
            var manifest = TestFixtures.LoadEmberManifest(includePerception: true, includeScreen: describesScreen);
            await using var ram = TestFixtures.CreateInitializedRam(tick: 77);
            var written = new StringWriter();
            using var trace = new AIHostTrace(written);
            await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(), assets, clock: new FakeAIHostClock(), trace: trace);
            await runtime.Session.ConnectAsync();

            await runtime.LookAsync(new AILookRequest(AILookForm.Around));

            var line = JsonNode.Parse(Assert.Single(written.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)))!.AsObject();
            Assert.Equal(("look", 77, "around"), (line["event"]!.GetValue<string>(), line["tick"]!.GetValue<int>(), line["view"]!.GetValue<string>()));
            Assert.Equal(missing, line["missing"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(assets, recursive: true);
        }
    }

    // --trace <file>: the host opened with a trace path writes its lines to that file, emptied first; before the host has
    // verified the mailbox, a line has no tick.
    [Fact]
    public async Task Opening_the_host_with_a_trace_file_writes_its_lines_there()
    {
        var directory = TestTemp.NewDirectory("host-trace");
        try
        {
            var catalog = Path.Combine(directory.FullName, "catalog");
            TestFixtures.WriteFullGame(Directory.CreateDirectory(Path.Combine(catalog, "ember.gb")).FullName);
            var tracePath = Path.Combine(directory.FullName, "trace.jsonl");
            await File.WriteAllTextAsync(tracePath, "an older run\n");
            await using var retroArch = new LoopbackRetroArchServer();
            retroArch.WriteHeader(0x0000);
            var given = new AIHostCliOptionsBuilder { CatalogPath = catalog, Port = retroArch.Port, TracePath = tracePath }.Build();

            await using (var host = AIHostBootstrap.Open(given, new AIHostRuntimeOptions()))
            {
                var game = await host.Console.GameAsync();
                await game!.Runtime.Session.PreloadDialogueAsync("Hello there.");
            }

            var line = JsonNode.Parse(Assert.Single(await File.ReadAllLinesAsync(tracePath)))!.AsObject();
            Assert.Equal((null, "preload", "HELLO THERE."), (line["tick"], line["event"]!.GetValue<string>(), line["text"]!.GetValue<string>()));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // The ROM's ViewSwap request for a page, or for the menu (255): kind and arg, then reqSeq last.
    private static void ViewSwap(InMemoryEmulatorTransport ram, byte reqSeq, byte arg)
    {
        ram.WriteByte(TestFixtures.DlgStateAddress, 2);
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 3);
        ram.WriteByte(TestFixtures.DlgReqArgAddress, arg);
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, reqSeq);
    }
}
