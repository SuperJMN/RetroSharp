namespace RetroSharp.AI.Mcp.Tests;

using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.AI.Mcp;
using RetroSharp.TestSupport;
using Xunit;

// The service's HTTP transport (#4394): each test starts an McpHttpServer on a free loopback port over consoles whose
// RAM is in memory, and speaks to it as an MCP client does.
public sealed class McpHttpServerTests
{
    private const string Token = "s3cret-token";

    private static readonly IPEndPoint Loopback = new(IPAddress.Loopback, 0);

    [Fact]
    public async Task A_request_without_the_token_or_with_a_wrong_one_gets_401_and_reaches_no_console()
    {
        await using var handheld = new Machine();
        await using var server = new McpHttpServer(Loopback, [Owner(("handheld", handheld.Console))]);
        var address = await server.StartAsync();
        using var trusted = await McpHttpClient.OpenAsync(address, "handheld", Token);
        handheld.Ram.ResetReadCount();

        foreach (var token in (string?[])[null, "wrong", Token[..^1], Token + "x"])
        {
            // The session is a real one: only the token is missing or wrong.
            using var client = new McpHttpClient(address, "handheld", token) { SessionId = trusted.SessionId };
            using var listed = await client.SendAsync(HttpMethod.Post, McpHttpClient.Message("tools/list", id: 1));
            Assert.Equal(HttpStatusCode.Unauthorized, listed.StatusCode);
            Assert.Equal("Bearer", listed.Headers.WwwAuthenticate.Single().Scheme);
            Assert.Empty(await listed.Content.ReadAsStringAsync());
            using var opened = await client.InitializeAsync();
            Assert.Equal(HttpStatusCode.Unauthorized, opened.StatusCode);
            Assert.Null(client.SessionId);
            using var streamed = await client.SendAsync(HttpMethod.Get);
            Assert.Equal(HttpStatusCode.Unauthorized, streamed.StatusCode);
        }

        Assert.Equal(0, handheld.Ram.ReadCallCount);
        Assert.Contains("companion_follow", await trusted.ToolNamesAsync());
        Assert.True(handheld.Ram.ReadCallCount > 0, "The request with the token did not read the console: the test no longer shows that the others did not.");
        Assert.Throws<AIConfigurationException>(() => new McpHttpServer(Loopback, [Owner() with { Token = " " }]));
    }

    // What the multiplexer's test showed of two role clients sharing one transport owner, as two sessions of the console's
    // endpoint.
    [Fact]
    public async Task Two_sessions_with_different_roles_on_one_consoles_endpoint_each_see_their_tools_and_share_its_commands()
    {
        await using var handheld = new Machine();
        await using var server = new McpHttpServer(Loopback, [Owner(("handheld", handheld.Console))]);
        var address = await server.StartAsync();
        using var companion = await McpHttpClient.OpenAsync(address, "handheld", Token, "CompanionActions");
        using var boss = await McpHttpClient.OpenAsync(address, "handheld", Token, "BossTactician");

        var companionTools = await companion.ToolNamesAsync();
        Assert.Contains("companion_move_to", companionTools);
        Assert.Contains("companion_follow", companionTools);
        Assert.Contains("game_wait_event", companionTools);
        Assert.Contains("memory_add", companionTools);
        Assert.DoesNotContain("boss_tactician_set_tactic", companionTools);
        var bossTools = await boss.ToolNamesAsync();
        Assert.Contains("boss_tactician_set_tactic", bossTools);
        Assert.DoesNotContain("companion_move_to", bossTools);

        // The other role's tool is refused; each role's own commands take the next sequence number of the one game.
        var refused = await companion.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = "boss_tactician_set_tactic",
            ["arguments"] = new JsonObject { ["aggression"] = 1, ["bias"] = 0 },
        });
        Assert.Equal(-32602, refused["error"]!["code"]!.GetValue<int>());
        var followed = await companion.CallToolAsync("companion_follow");
        Assert.Equal(("applied", 1), (followed["status"]!.GetValue<string>(), followed["commandSeq"]!.GetValue<int>()));
        var tactic = await boss.CallToolAsync("boss_tactician_set_tactic", new JsonObject { ["aggression"] = 500, ["bias"] = -10 });
        Assert.Equal(("applied", 2), (tactic["status"]!.GetValue<string>(), tactic["commandSeq"]!.GetValue<int>()));

        // A role no game of the catalog has opens no session.
        using var stranger = new McpHttpClient(address, "handheld", Token);
        using var unknown = await stranger.InitializeAsync("InvalidRole");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Null(stranger.SessionId);
        Assert.Contains("InvalidRole", JsonNode.Parse(await unknown.Content.ReadAsStringAsync())!["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_one_console_unreachable_the_other_keeps_answering_and_the_first_serves_its_game_when_it_appears()
    {
        await using var handheld = new Machine { Reachable = false };
        await using var pc = new Machine();
        await using var server = new McpHttpServer(Loopback, [Owner(("handheld", handheld.Console), ("pc", pc.Console))]);
        var address = await server.StartAsync();
        using var onHandheld = await McpHttpClient.OpenAsync(address, "handheld", Token);
        using var onPc = await McpHttpClient.OpenAsync(address, "pc", Token);

        // The handheld is off: its endpoint says so, and lists no tools.
        Assert.Empty(await onHandheld.ToolNamesAsync());
        var off = await onHandheld.ReadResourceAsync("game://state");
        Assert.False(off["connected"]!.GetValue<bool>());
        Assert.Contains(Machine.Unreachable, off["recognition"]!.GetValue<string>(), StringComparison.Ordinal);
        var refused = await onHandheld.RequestAsync("tools/call", new JsonObject { ["name"] = "companion_follow" });
        Assert.Contains(Machine.Unreachable, refused["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);

        // The PC answers meanwhile.
        Assert.Contains("companion_follow", await onPc.ToolNamesAsync());
        Assert.Equal("applied", (await onPc.CallToolAsync("companion_follow"))["status"]!.GetValue<string>());

        // The handheld appears: the same session, on the same server, is served its game.
        handheld.Reachable = true;
        Assert.Contains("companion_follow", await onHandheld.ToolNamesAsync());
        Assert.Equal("applied", (await onHandheld.CallToolAsync("companion_follow"))["status"]!.GetValue<string>());
        Assert.Equal(1, handheld.Ram.ReadByte(TestFixtures.CmdSeqAddress));
        Assert.Equal(1, pc.Ram.ReadByte(TestFixtures.CmdSeqAddress));
    }

    [Fact]
    public async Task A_session_is_its_consoles_and_ends_with_DELETE_or_after_an_idle_hour()
    {
        await using var handheld = new Machine();
        await using var pc = new Machine();
        var clock = new FakeAIHostClock();
        await using var server = new McpHttpServer(Loopback, [Owner(("handheld", handheld.Console), ("pc", pc.Console))], clock);
        var address = await server.StartAsync();

        async Task<HttpStatusCode> Lists(McpHttpClient client)
        {
            using var response = await client.SendAsync(HttpMethod.Post, McpHttpClient.Message("tools/list", id: 1));
            return response.StatusCode;
        }

        async Task<HttpStatusCode> Sends(McpHttpClient client, HttpMethod method)
        {
            using var response = await client.SendAsync(method);
            return response.StatusCode;
        }

        // Only a console's endpoint is there, and it takes the three methods of the transport.
        using var first = await McpHttpClient.OpenAsync(address, "handheld", Token);
        using (var elsewhere = new McpHttpClient(address, "nobody", Token))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.InitializeAsync()).StatusCode);
        }

        Assert.Equal(HttpStatusCode.MethodNotAllowed, await Sends(first, HttpMethod.Put));

        // A request names its session, which is one of the console its URL names.
        using var nameless = new McpHttpClient(address, "handheld", Token);
        Assert.Equal(HttpStatusCode.BadRequest, await Lists(nameless));
        using var invented = new McpHttpClient(address, "handheld", Token) { SessionId = "0123456789abcdef" };
        Assert.Equal(HttpStatusCode.NotFound, await Lists(invented));
        using var crossed = new McpHttpClient(address, "pc", Token) { SessionId = first.SessionId };
        Assert.Equal(HttpStatusCode.NotFound, await Lists(crossed));
        Assert.Equal(HttpStatusCode.NotFound, await Sends(crossed, HttpMethod.Get));
        Assert.Equal(HttpStatusCode.NotFound, await Sends(crossed, HttpMethod.Delete));
        Assert.Equal(HttpStatusCode.OK, await Lists(first));

        // A notification is accepted with no body; a message that is not JSON-RPC is refused with its error.
        using (var accepted = await first.SendAsync(HttpMethod.Post, McpHttpClient.Message("notifications/initialized")))
        {
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            Assert.Empty(await accepted.Content.ReadAsStringAsync());
        }

        using (var malformed = await first.SendAsync(HttpMethod.Post, "{ not json"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
            Assert.Equal(-32700, JsonNode.Parse(await malformed.Content.ReadAsStringAsync())!["error"]!["code"]!.GetValue<int>());
        }

        // A session in use is kept: an hour counts from its last request.
        clock.Advance(McpHttpServer.SessionIdleLimit - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, await Lists(first));
        clock.Advance(TimeSpan.FromMinutes(2));
        using var second = await McpHttpClient.OpenAsync(address, "handheld", Token);
        Assert.Equal(HttpStatusCode.OK, await Lists(first));

        // DELETE ends a session.
        Assert.Equal(HttpStatusCode.OK, await Sends(second, HttpMethod.Delete));
        Assert.Equal(HttpStatusCode.NotFound, await Lists(second));
        Assert.Equal(HttpStatusCode.OK, await Lists(first));

        // A session nothing used for an hour is dropped when another opens.
        clock.Advance(McpHttpServer.SessionIdleLimit);
        Assert.Equal(HttpStatusCode.OK, (await second.InitializeAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await Lists(first));
        Assert.Equal(HttpStatusCode.OK, await Lists(second));
    }

    [Fact]
    public async Task The_notification_stream_tells_a_session_that_the_consoles_game_changed()
    {
        await using var handheld = new Machine { Reachable = false };
        await using var server = new McpHttpServer(Loopback, [Owner(("handheld", handheld.Console))]);
        var address = await server.StartAsync();
        using var client = await McpHttpClient.OpenAsync(address, "handheld", Token);
        Assert.Empty(await client.ToolNamesAsync());

        using var stream = await client.SendAsync(HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        Assert.Equal("text/event-stream", stream.Content.Headers.ContentType?.MediaType);
        using (var another = await client.SendAsync(HttpMethod.Get))
        {
            Assert.Equal(HttpStatusCode.Conflict, another.StatusCode);
        }

        // The console's game starts: the request that finds it is answered, and the stream says the lists changed.
        handheld.Reachable = true;
        Assert.Contains("companion_follow", await client.ToolNamesAsync());
        using var events = new StreamReader(await stream.Content.ReadAsStreamAsync());
        Assert.Equal("notifications/tools/list_changed", (await McpHttpClient.ReadEventAsync(events))!["method"]!.GetValue<string>());
        Assert.Equal("notifications/resources/list_changed", (await McpHttpClient.ReadEventAsync(events))!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_waiting_request_keeps_its_response_open_while_others_are_answered_and_ends_with_none_when_cancelled()
    {
        var enteredDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var handheld = new Machine(new BlockingDelayClock(enteredDelay, cancelObserved));
        await using var server = new McpHttpServer(Loopback, [Owner(("handheld", handheld.Console))]);
        var address = await server.StartAsync();
        using var client = await McpHttpClient.OpenAsync(address, "handheld", Token);

        var waiting = client.SendAsync(HttpMethod.Post, McpHttpClient.Message(
            "tools/call",
            new JsonObject { ["name"] = "game_wait_event", ["arguments"] = new JsonObject { ["timeoutSeconds"] = 60.0 } },
            id: 99));
        await enteredDelay.Task;
        Assert.NotNull((await client.RequestAsync("ping"))["result"]);
        Assert.False(waiting.IsCompleted, "The wait was answered before it ended.");

        using (var cancelled = await client.SendAsync(
            HttpMethod.Post,
            McpHttpClient.Message("notifications/cancelled", new JsonObject { ["requestId"] = 99 })))
        {
            Assert.Equal(HttpStatusCode.Accepted, cancelled.StatusCode);
        }

        await cancelObserved.Task;
        using var ended = await waiting;
        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        using var events = new StreamReader(await ended.Content.ReadAsStreamAsync());
        Assert.Null(await McpHttpClient.ReadEventAsync(events));
    }

    // #4429: a user registers a game through the API, and its consoles serve it with no restart; another user neither sees
    // it nor gets it on its consoles, and a request with no user's token changes nothing.
    [Fact]
    public async Task A_game_a_user_registers_is_served_on_its_consoles_alone_until_it_removes_it()
    {
        using var data = new TempDirectory();
        var ownerGames = McpGameRegistry.Open(data.Path("owner"), TextWriter.Null);
        var guestGames = McpGameRegistry.Open(data.Path("guest"), TextWriter.Null);
        await using var handheld = new Machine(catalog: ownerGames.Catalog);
        await using var pc = new Machine(catalog: guestGames.Catalog);
        await using var server = new McpHttpServer(
            Loopback,
            [User("owner", Token, ownerGames, ("handheld", handheld.Console)), User("guest", "guest-token", guestGames, ("pc", pc.Console))]);
        var address = await server.StartAsync();
        using var onHandheld = await McpHttpClient.OpenAsync(address, "handheld", Token);
        using var onPc = await McpHttpClient.OpenAsync(address, "pc", "guest-token");
        using var owner = new McpGamesClient(address, Token);
        using var guest = new McpGamesClient(address, "guest-token");

        // Both consoles run the game's ROM, which no user registered yet.
        Assert.Empty(await onHandheld.ToolNamesAsync());
        Assert.Equal(
            "No game of the catalog runs on the console: the catalog holds no game.",
            (await onHandheld.ReadResourceAsync("game://state"))["recognition"]!.GetValue<string>());
        var bundle = data.Path("ember.gb");
        TestFixtures.WriteFullGame(Directory.CreateDirectory(bundle).FullName);

        // The owner registers it: its handheld serves it on the next request, and the guest's PC does not.
        using (var registered = await owner.RegisterAsync("ember.gb", bundle))
        {
            Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
            Assert.Equal("0x4215", JsonNode.Parse(await registered.Content.ReadAsStringAsync())!["buildId"]!.GetValue<string>());
        }

        Assert.Equal<string[]>(["ember.gb"], await owner.NamesAsync());
        Assert.Contains("game_wait_event", await onHandheld.ToolNamesAsync());
        Assert.Equal("ember.gb", (await onHandheld.ReadResourceAsync("game://state"))["romFileName"]!.GetValue<string>());
        Assert.Empty(await guest.NamesAsync());
        Assert.Empty(await onPc.ToolNamesAsync());

        // Without the token or with a wrong one, nothing is registered, listed or removed.
        var files = Files(ownerGames.Root);
        foreach (var token in (string?[])[null, "wrong", Token + "x"])
        {
            using var stranger = new McpGamesClient(address, token);
            using var registered = await stranger.RegisterAsync("ember.sms", bundle);
            using var listed = await stranger.ListAsync();
            using var removed = await stranger.RemoveAsync("ember.gb");
            Assert.Equal(
                (HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized),
                (registered.StatusCode, listed.StatusCode, removed.StatusCode));
        }

        Assert.Equal<string[]>(["ember.gb"], await owner.NamesAsync());
        Assert.Equal(files, Files(ownerGames.Root));
        Assert.Contains("game_wait_event", await onHandheld.ToolNamesAsync());

        // The guest reaches neither the owner's console nor its game.
        using (var crossed = new McpHttpClient(address, "handheld", "guest-token"))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await crossed.InitializeAsync()).StatusCode);
        }

        using (var removedByGuest = await guest.RemoveAsync("ember.gb"))
        {
            Assert.Equal(HttpStatusCode.NotFound, removedByGuest.StatusCode);
        }

        Assert.Contains("game_wait_event", await onHandheld.ToolNamesAsync());

        // The owner removes it: the handheld serves no game, and its directory goes.
        using (var removed = await owner.RemoveAsync("ember.gb"))
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        Assert.Empty(await owner.NamesAsync());
        Assert.Empty(await onHandheld.ToolNamesAsync());
        Assert.Empty(Directory.GetFileSystemEntries(ownerGames.Root));

        // What the user registered is on disk: a registry opened on its directory, as a restarted service, holds it, and
        // not what a registration cut short left there.
        using (var registered = await owner.RegisterAsync("ember.gb", bundle))
        {
            Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        }

        var left = Path.Combine(ownerGames.Root, ".ember.sms.incoming");
        Directory.CreateDirectory(left);
        Assert.Equal(["ember.gb"], McpGameRegistry.Open(ownerGames.Root, TextWriter.Null).Catalog.Bundles.Select(game => game.Name));
        Assert.False(Directory.Exists(left), "A restarted service kept what a registration cut short left.");
    }

    public static TheoryData<string, Func<string, byte[]>, string> RefusedBundles => new()
    {
        { "ember.gb", _ => "not a zip archive"u8.ToArray(), "the body is not one" },
        { "ember.gb", bundle => ArchiveWith(bundle, "../escaped.md"), "The archive holds '../escaped.md', which is outside the bundle." },
        { "ember.gb", bundle => ArchiveNaming(bundle, "../director.md"), "names '../director.md', which is outside it" },
        { "ember.gb", bundle => ArchiveWithout(bundle, "entry.tmj"), "names 'entry.tmj', which it does not hold" },
        { "ember.gb", bundle => ArchiveWith(bundle, "game.ai.json/escaped.md"), "The archive holds 'game.ai.json/escaped.md', which cannot be written in the bundle" },
        { "ember.sms", McpGamesClient.Archive, "share the buildId 0x4215" },
        { "-ember.gb", McpGamesClient.Archive, "A game's name is letters, digits" },
    };

    // A refused registration, a new game's or a rebuild's, leaves the user's games and their directory as they were, and
    // its console serving the build it served.
    [Theory]
    [MemberData(nameof(RefusedBundles))]
    public async Task A_refused_bundle_leaves_the_users_games_as_they_were_and_the_answer_says_why(string name, Func<string, byte[]> body, string reason)
    {
        using var data = new TempDirectory();
        var games = McpGameRegistry.Open(data.Path("owner"), TextWriter.Null);
        await using var handheld = new Machine(catalog: games.Catalog);
        await using var server = new McpHttpServer(Loopback, [User("owner", Token, games, ("handheld", handheld.Console))]);
        var address = await server.StartAsync();
        using var owner = new McpGamesClient(address, Token);
        var bundle = data.Path("ember.gb");
        TestFixtures.WriteFullGame(Directory.CreateDirectory(bundle).FullName);
        using (var registered = await owner.RegisterAsync("ember.gb", bundle))
        {
            Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        }

        using var client = await McpHttpClient.OpenAsync(address, "handheld", Token);
        Assert.Contains("game_wait_event", await client.ToolNamesAsync());
        var served = handheld.Console.Game!.Bundle;
        var files = Files(games.Root);

        using var refused = await owner.RegisterAsync(name, body(bundle));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains(reason, await McpGamesClient.ErrorAsync(refused), StringComparison.Ordinal);
        Assert.Equal<string[]>(["ember.gb"], await owner.NamesAsync());
        Assert.Equal(files, Files(games.Root));
        Assert.Same(served, Assert.Single(games.Catalog.Bundles));
        Assert.Same(served, (await handheld.Console.GameAsync())!.Bundle);
    }

    public static TheoryData<string, Action<string>> UnloadableGames => new()
    {
        {
            "Manifest property 'maxChars' must be a 32-bit integer.",
            directory => WriteGame(directory, manifest =>
            {
                manifest["protocol"]!["buildId"] = 0x4216;
                manifest["ui"]!["bark"]!.AsObject().Remove("maxChars");
            })
        },
        { "it holds no game.ai.json", directory => File.Delete(Path.Combine(WriteGame(directory, _ => { }), AIGameBundle.ManifestFileName)) },
        { "share the buildId 0x4215", directory => WriteGame(directory, _ => { }) },
    };

    // #4610: a stored game the service cannot hold, such as one an older build registered, does not stop it: the service
    // starts on the user's other games, logs the game it skipped and why, lists it as unreadable, and takes a new build of
    // it as it takes any other.
    [Theory]
    [MemberData(nameof(UnloadableGames))]
    public async Task A_stored_game_the_service_cannot_hold_is_logged_and_listed_until_a_new_build_replaces_it(string reason, Action<string> writeStale)
    {
        using var data = new TempDirectory();
        var root = Directory.CreateDirectory(data.Path("owner")).FullName;
        WriteGame(Path.Combine(root, "ember.gb"), _ => { });
        writeStale(Path.Combine(root, "emberwick-ai.gb"));
        using var log = new StringWriter();
        var games = McpGameRegistry.Open(root, log);
        await using var handheld = new Machine(catalog: games.Catalog);
        await using var server = new McpHttpServer(Loopback, [User("owner", Token, games, ("handheld", handheld.Console))]);
        var address = await server.StartAsync();
        using var owner = new McpGamesClient(address, Token);

        Assert.Equal("ember.gb", (await handheld.Console.GameAsync())!.Bundle.Name);
        Assert.Contains("'emberwick-ai.gb'", log.ToString(), StringComparison.Ordinal);
        Assert.Contains(reason, log.ToString(), StringComparison.Ordinal);
        Assert.Equal<string[]>(["ember.gb"], await owner.NamesAsync());
        var unreadable = Assert.Single(await owner.UnreadableAsync());
        Assert.StartsWith("emberwick-ai.gb: ", unreadable, StringComparison.Ordinal);
        Assert.Contains(reason, unreadable, StringComparison.Ordinal);

        using (var registered = await owner.RegisterAsync("emberwick-ai.gb", WriteGame(data.Path("rebuilt"), manifest => manifest["protocol"]!["buildId"] = 0x4216)))
        {
            Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        }

        Assert.Equal<string[]>(["ember.gb", "emberwick-ai.gb"], await owner.NamesAsync());
        Assert.Empty(await owner.UnreadableAsync());
        using var restarted = new StringWriter();
        Assert.Equal(["ember.gb", "emberwick-ai.gb"], McpGameRegistry.Open(root, restarted).Catalog.Bundles.Select(game => game.Name));
        Assert.Empty(restarted.ToString());
    }

    // #4610: the user removes a stored game the service cannot hold as it removes any other.
    [Fact]
    public async Task A_stored_game_the_service_cannot_hold_is_removed_with_its_directory()
    {
        using var data = new TempDirectory();
        var root = Directory.CreateDirectory(data.Path("owner")).FullName;
        WriteGame(Path.Combine(root, "ember.gb"), _ => { });
        WriteGame(Path.Combine(root, "emberwick-ai.gb"), _ => { });
        var games = McpGameRegistry.Open(root, TextWriter.Null);
        await using var handheld = new Machine(catalog: games.Catalog);
        await using var server = new McpHttpServer(Loopback, [User("owner", Token, games, ("handheld", handheld.Console))]);
        var address = await server.StartAsync();
        using var owner = new McpGamesClient(address, Token);
        Assert.True(
            await owner.NamesAsync() is ["ember.gb"] && await owner.UnreadableAsync() is [var stale] && stale.StartsWith("emberwick-ai.gb: ", StringComparison.Ordinal),
            "The setup no longer leaves emberwick-ai.gb unreadable beside ember.gb, so the removal no longer removes an unreadable game.");

        using (var removed = await owner.RemoveAsync("emberwick-ai.gb"))
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        using (var again = await owner.RemoveAsync("emberwick-ai.gb"))
        {
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        }

        Assert.Equal<string[]>(["ember.gb"], await owner.NamesAsync());
        Assert.Empty(await owner.UnreadableAsync());
        Assert.Equal(["ember.gb"], Directory.GetDirectories(root).Select(Path.GetFileName));
    }

    // Writes the full game in the directory, its manifest changed by edit, and returns the directory.
    private static string WriteGame(string directory, Action<JsonObject> edit)
    {
        var manifest = TestFixtures.WriteFullGame(Directory.CreateDirectory(directory).FullName);
        var json = JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
        edit(json);
        File.WriteAllText(manifest, json.ToJsonString());
        return directory;
    }

    // The bundle's archive with one more entry, named entry.
    private static byte[] ArchiveWith(string bundle, string entry)
    {
        using var archive = new MemoryStream();
        archive.Write(McpGamesClient.Archive(bundle));
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write("Escaped.");
        }

        return archive.ToArray();
    }

    // The archive of a copy of the bundle whose manifest names its prompt by path.
    private static byte[] ArchiveNaming(string bundle, string path)
    {
        using var copy = new TempDirectory();
        CopyDirectory(bundle, copy.Path("bundle"));
        var manifest = Path.Combine(copy.Path("bundle"), AIGameBundle.ManifestFileName);
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"prompts/director.md\"", $"\"{path}\"", StringComparison.Ordinal));
        return McpGamesClient.Archive(copy.Path("bundle"));
    }

    // The archive of a copy of the bundle without one of its files.
    private static byte[] ArchiveWithout(string bundle, string file)
    {
        using var copy = new TempDirectory();
        CopyDirectory(bundle, copy.Path("bundle"));
        File.Delete(Path.Combine(copy.Path("bundle"), file));
        return McpGamesClient.Archive(copy.Path("bundle"));
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    // Every file under the directory, with its content.
    private static string[] Files(string directory) =>
        [.. Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(file => $"{Path.GetRelativePath(directory, file)}:{Convert.ToBase64String(File.ReadAllBytes(file))}")];

    // The one user of a test that registers no game, whose consoles each have their own catalog.
    private static McpServiceUser Owner(params (string Name, AIConsole Console)[] consoles) =>
        User("owner", Token, new McpGameRegistry(Path.Combine(Path.GetTempPath(), $"retrosharp-ai-no-games-{Guid.NewGuid():N}"), new AIGameCatalog([])), consoles);

    private static McpServiceUser User(string name, string token, McpGameRegistry games, params (string Name, AIConsole Console)[] consoles) =>
        new(name, token, games, consoles.ToDictionary(console => console.Name, console => console.Console));

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("retrosharp-ai-games-");

        public string Path(string name) => System.IO.Path.Combine(directory.FullName, name);

        public void Dispose() => directory.Delete(recursive: true);
    }

    // A console whose RAM is in memory, running the Ember game, whose ROM applies each command at once; while it is not
    // Reachable, reading it fails as a RetroArch that does not answer.
    private sealed class Machine : IAsyncDisposable
    {
        public const string Unreachable = "The console does not answer.";

        public Machine(IAIHostClock? clock = null, AIGameCatalog? catalog = null)
        {
            TestFixtures.InitializeValidMailbox(Ram, tick: 20);
            catalog ??= new AIGameCatalog([new AIGameBundle(Path.GetTempPath(), McpTestFixtures.LoadManifest())]);
            var gameClock = clock ?? new FakeAIHostClock
            {
                OnDelay = _ =>
                {
                    Ram.WriteByte(TestFixtures.CmdResultAddress, 1);
                    Ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, Ram.ReadByte(TestFixtures.CmdSeqAddress));
                },
            };
            Console = new AIConsole(
                catalog,
                new Link(this),
                (bundle, memory) => new AIHostRuntime(
                    bundle.Manifest,
                    memory,
                    new EpisodicMemoryStore(clock: gameClock),
                    bundle.Root,
                    sessionOptions: new AIGameSessionOptions { CommandPollInterval = TimeSpan.FromMilliseconds(5) },
                    clock: gameClock),
                clock: gameClock);
        }

        public InMemoryEmulatorTransport Ram { get; } = new();

        public AIConsole Console { get; }

        public bool Reachable { get; set; } = true;

        public async ValueTask DisposeAsync()
        {
            await Console.DisposeAsync();
            await Ram.DisposeAsync();
        }

        private sealed class Link(Machine machine) : IEmulatorConnection, IEmulatorMemoryTransport
        {
            public IReadOnlyList<AIGameMemory> Memories(AIManifest manifest) => [new("bus", this)];

            public Task<string> PingAsync(CancellationToken cancellationToken = default) => Answering().PingAsync(cancellationToken);

            public Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default) =>
                Answering().ReadRamAsync(cpuAddress, length, cancellationToken);

            public Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
                Answering().WriteRamAsync(cpuAddress, data, cancellationToken);

            public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default) =>
                Answering().ReadBusAsync(ranges, cancellationToken);

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;

            private InMemoryEmulatorTransport Answering() => machine.Reachable ? machine.Ram : throw new AITransportException(Unreachable);
        }
    }
}
