namespace RetroSharp.AI.Host.Tests;

using Xunit;

public sealed class AIHostBootstrapTests
{
    // #4423: --memory <dir> keeps each game's episodic memory in a file of its own, named after its bundle, so a game's
    // notes never reach another game's companion.
    [Fact]
    public async Task Opening_the_host_with_a_memory_directory_keeps_each_games_notes_in_a_file_named_after_its_bundle()
    {
        var directory = TestTemp.NewDirectory("host-bootstrap");
        try
        {
            var catalog = Path.Combine(directory.FullName, "catalog");
            TestFixtures.WriteFullGame(Directory.CreateDirectory(Path.Combine(catalog, "ember.gb")).FullName);
            var memory = Path.Combine(directory.FullName, "memory");
            await using var retroArch = new LoopbackRetroArchServer();
            retroArch.WriteHeader(0x0000);
            var given = new AIHostCliOptionsBuilder { CatalogPath = catalog, Port = retroArch.Port, MemoryDirectory = memory }.Build();

            await using var host = AIHostBootstrap.Open(given, new AIHostRuntimeOptions());
            var game = await host.Console.GameAsync();
            game!.Runtime.MemoryStore.Add("The hero met Pip", game: 1);

            Assert.Equal(Path.Combine(memory, "ember.gb.json"), Assert.Single(Directory.GetFiles(memory)));
            Assert.Contains("The hero met Pip", await File.ReadAllTextAsync(Path.Combine(memory, "ember.gb.json")), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // #4465: --frame-port <port> makes the console's connection listen there for the frames its RetroArch posts; without
    // it nothing listens.
    [Fact]
    public async Task Opening_the_host_with_a_frame_port_listens_there_for_the_consoles_posts()
    {
        var directory = TestTemp.NewDirectory("host-bootstrap");
        try
        {
            TestFixtures.WriteFullGame(Directory.CreateDirectory(Path.Combine(directory.FullName, "ember.gb")).FullName);
            await using var retroArch = new LoopbackRetroArchServer();
            var framePort = TestFixtures.FreeTcpPort();

            var given = new AIHostCliOptionsBuilder { CatalogPath = directory.FullName, Port = retroArch.Port, FramePort = framePort }.Build();
            using var http = new HttpClient();

            await using (AIHostBootstrap.Open(given with { FramePort = null }, new AIHostRuntimeOptions()))
            {
                await Assert.ThrowsAsync<HttpRequestException>(() => http.PostAsync($"http://127.0.0.1:{framePort}/", new StringContent("{}")));
            }

            await using var host = AIHostBootstrap.Open(given, new AIHostRuntimeOptions());
            using var answer = await http.PostAsync($"http://127.0.0.1:{framePort}/", new StringContent("{}"));

            Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // #4915: --receive-timeout <ms> is how long the console's connection waits for each answer: a frame its RetroArch
    // never posts is refused once that time has passed, as the refusal says.
    [Fact]
    public async Task Opening_the_host_with_a_receive_timeout_waits_that_long_for_each_answer()
    {
        var directory = TestTemp.NewDirectory("host-bootstrap");
        try
        {
            TestFixtures.WriteFullGame(Directory.CreateDirectory(Path.Combine(directory.FullName, "ember.gb")).FullName);
            // Reproduce a missed first discovery reply even on a warm runner.
            var requests = 0;
            await using var retroArch = new LoopbackRetroArchServer(customHandler: (_, _, _, _) => Task.FromResult(++requests == 1));
            retroArch.WriteHeader(0x0000);
            var given = new AIHostCliOptionsBuilder
            {
                CatalogPath = directory.FullName,
                Port = retroArch.Port,
                AddressingMode = RetroArchAddressingMode.RegionZeroBased,
                FramePort = TestFixtures.FreeTcpPort(),
                ReceiveTimeout = TimeSpan.FromMilliseconds(60),
            }.Build();

            await using var host = AIHostBootstrap.Open(given, new AIHostRuntimeOptions());
            var game = await WaitForGameAsync(host.Console);
            var read = await game.Runtime.Session.ReadFrameAsync();

            Assert.Null(read.Frame);
            Assert.StartsWith($"the RetroArch at 127.0.0.1:{retroArch.Port} posted no frame within 60 ms of AI_SERVICE", read.Refusal, StringComparison.Ordinal);
            Poll.Until(() => retroArch.ReceivedCommands.Contains("AI_SERVICE"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A cold loopback server can miss the short receive deadline during discovery. Ask again only
    // while the mailbox read fails. An answered read with the wrong header is a broken fixture.
    private static async Task<AIConsoleGame> WaitForGameAsync(AIConsole console)
    {
        AIConsoleGame? game;
        while ((game = await console.GameAsync()) is null)
        {
            var recognition = console.Recognition!;
            Assert.True(Assert.Single(recognition.Reads).Error is not null, recognition.ToString());
        }

        return game;
    }
}
