namespace RetroSharp.AI.Runner.Tests;

using RetroSharp.AI.Host.Tests;
using Xunit;

public sealed class RunnerCliAndPromptTests
{
    // The system prompt, built from what the console's endpoint serves: the persona, the world's maps, the rules, and
    // the tools of the runner's role, with the characters of the boxes in their descriptions.
    [Fact]
    public async Task The_system_prompt_holds_the_endpoints_persona_world_and_tools_of_the_role_but_the_wait()
    {
        var assetsDir = TestFixtures.CreateTempEmberAssetsDir();
        try
        {
            await using var service = await RunnerService.StartAsync(TestFixtures.CreateInitializedRam(), new FakeAIHostClock(), assetsDir);
            var runner = await service.RunnerAsync(new StubLlmDriver((_, _) => Task.FromResult(new LlmResponse(null, [])))!, role: "CompanionActions");

            var prompt = runner.SystemPrompt;
            Assert.Contains("'ember.gb' (target: gb)", prompt, StringComparison.Ordinal);
            Assert.Contains("Active role scope: CompanionActions.", prompt, StringComparison.Ordinal);
            Assert.Contains("You are Pip, a helpful 8-bit companion.", prompt, StringComparison.Ordinal);
            Assert.Contains("Emberwick rests beside the Whispering Woods.", prompt, StringComparison.Ordinal);
            Assert.Contains("NorthGate", prompt, StringComparison.Ordinal);

            // Each room by the terrain its map has and lacks, and the value a room field holds for it.
            Assert.Contains("- Scene 'Village' (value 0,", prompt, StringComparison.Ordinal);
            Assert.Contains("  - has: tree (20 tiles), water (6 tiles); lacks: house, rock", prompt, StringComparison.Ordinal);

            var tools = runner.Tools.Select(tool => tool.Name).ToArray();
            Assert.DoesNotContain("game_wait_event", tools);
            Assert.DoesNotContain("boss_tactician_set_tactic", tools);
            Assert.Superset(new HashSet<string> { "companion_move_to", "companion_follow", "dialogue_reply", "hud_bark", "memory_add" }, tools.ToHashSet());
            string Description(string name) => runner.Tools.Single(tool => tool.Name == name).Description;
            Assert.Contains("3x18", Description("dialogue_reply"), StringComparison.Ordinal);
            Assert.All(
                ["dialogue_reply", "dialogue_preload", "hud_bark"],
                name => Assert.Contains("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> ", Description(name), StringComparison.Ordinal));

            // A pending Said request instructs recording notable player-typed facts with memory_add in the same turn,
            // while skipping trivial banter or commands.
            var saidRule = Assert.Single(
                prompt.Split('\n'),
                line => line.Contains("A pending `Said` request", StringComparison.Ordinal));
            Assert.Contains("memory_add", saidRule, StringComparison.Ordinal);
            Assert.Contains("dialogue_reply", saidRule, StringComparison.Ordinal);
            Assert.Contains("same turn", saidRule, StringComparison.Ordinal);
            Assert.Contains("trivial banter", saidRule, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(assetsDir, recursive: true);
        }
    }

    [Fact]
    public void Cli_parser_parses_the_endpoint_providers_and_flags_and_rejects_invalid_inputs()
    {
        const string Endpoint = "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions";
        var help = RunnerCliParser.Parse(["--help"]);
        Assert.True(help.IsSuccess);
        Assert.True(help.Options!.ShowHelp);
        Assert.Contains("--mcp", RunnerCliParser.UsageText, StringComparison.Ordinal);

        var full = RunnerCliParser.Parse(
        [
            "--mcp", Endpoint,
            "--token-file", "token",
            "--provider", "ollama",
            "--model", "qwen2.5:7b",
            "--base-url", "http://127.0.0.1:11434/v1",
            "--idle-secs", "15.5",
            "--llm-timeout-secs", "12",
            "--fallback-text", "ONE SEC!",
            "--max-tokens", "256",
            "--temperature", "0.5",
        ]);
        Assert.True(full.IsSuccess, full.Error);
        var opts = full.Options!;
        Assert.Equal(new Uri(Endpoint), opts.McpEndpoint);
        Assert.Equal("token", opts.TokenFile);
        Assert.Equal(LlmProviderKind.Ollama, opts.Provider);
        Assert.Equal("qwen2.5:7b", opts.Model);
        Assert.Equal("http://127.0.0.1:11434/v1", opts.BaseUrl);
        Assert.Equal(15.5, opts.IdleSeconds);
        Assert.Equal(12.0, opts.LlmTimeoutSeconds);
        Assert.Equal("ONE SEC!", opts.FallbackText);
        Assert.Equal(256, opts.MaxOutputTokens);
        Assert.Equal(0.5, opts.Temperature);

        // #4431: the local server's command line, after --, in place of --mcp: the rest is the server's, its own --help
        // included.
        var local = RunnerCliParser.Parse(["--provider", "ollama", "--", "retrosharp-ai-mcp", "--catalog", "bin/catalog", "--help"]);
        Assert.True(local.IsSuccess, local.Error);
        Assert.False(local.Options!.ShowHelp);
        Assert.Null(local.Options.McpEndpoint);
        Assert.Equal((string[])["retrosharp-ai-mcp", "--catalog", "bin/catalog", "--help"], local.Options.ServerCommand);
        Assert.Null(opts.ServerCommand);

        // Missing required flags, both ways to the server, a token for the local one, an empty command line
        Assert.False(RunnerCliParser.Parse(["--provider", "gemini"]).IsSuccess);
        Assert.False(RunnerCliParser.Parse(["--mcp", Endpoint]).IsSuccess);
        Assert.False(RunnerCliParser.Parse(["--", "retrosharp-ai-mcp", "--catalog", "bin/catalog"]).IsSuccess);
        Assert.False(RunnerCliParser.Parse(["--mcp", Endpoint, "--provider", "ollama", "--", "retrosharp-ai-mcp"]).IsSuccess);
        Assert.False(RunnerCliParser.Parse(["--token-file", "token", "--provider", "ollama", "--", "retrosharp-ai-mcp"]).IsSuccess);
        Assert.False(RunnerCliParser.Parse(["--provider", "ollama", "--"]).IsSuccess);

        // Invalid values, and the options of the embedded host the runner no longer has
        foreach (string[] extra in (string[][])[
            ["--provider", "unknown"], ["--mcp", "ftp://bad"], ["--base-url", "ftp://bad"], ["--idle-secs", "0"], ["--llm-timeout-secs", "-1"],
            ["--max-tokens", "0"], ["--temperature", "3.0"], ["--catalog", "catalog"], ["--port", "55355"], ["--unknown"]])
        {
            Assert.False(RunnerCliParser.Parse(["--mcp", Endpoint, "--provider", "openai", .. extra]).IsSuccess, string.Join(' ', extra));
        }
    }

    // #4431: the local server is the runner's child and ends only on an error of its own, which its stderr prints: the runner
    // then ends with exit code 1, instead of waiting for it as for a service.
    [Fact]
    public async Task The_runner_ends_with_exit_code_1_when_its_local_server_ends()
    {
        var missing = Path.Combine(TestTemp.Root, "no-catalog");

        var exit = await Program.Main(
            ["--provider", "ollama", "--", "dotnet", typeof(RetroSharp.AI.Mcp.Program).Assembly.Location, "--catalog", missing]);

        Assert.Equal(1, exit);
    }

    [Fact]
    public void The_token_is_the_files_content_or_else_the_variables_and_is_required()
    {
        var file = Path.Combine(TestTemp.NewDirectory("runner-token").FullName, "token");
        try
        {
            File.WriteAllText(file, " s3cret-token\n");
            static RunnerCliOptions Options(params string[] extra) =>
                RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "ollama", .. extra]).Options!;
            string? Variable(string name) => name == RunnerCliOptions.TokenVariable ? "from-variable" : null;

            Assert.Equal("s3cret-token", Options("--token-file", file).ResolveToken(Variable));
            Assert.Equal("from-variable", Options().ResolveToken(Variable));
            Assert.Throws<RunnerConfigurationException>(() => Options().ResolveToken(_ => " "));
            Assert.Throws<RunnerConfigurationException>(() => Options("--token-file", file + ".missing").ResolveToken(Variable));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
