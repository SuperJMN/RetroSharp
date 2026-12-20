namespace RetroSharp.AI.Runner.Tests;

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host.Tests;
using RetroSharp.TestSupport;
using Xunit;

// The providers that make a model call as one run of the player's coding-agent CLI (#4432), each against a stand-in for
// its CLI: a script that records how it was run and answers as the CLI does.
// The stand-ins are /bin/sh scripts.
[UnsupportedOSPlatform("windows")]
public sealed class CodingAgentProviderTests : IDisposable
{
    private const string Reply = "HELLO, I'M PIP!";
    private const string Fallback = "LET'S TALK LATER.";

    private readonly string assetsDir = TestFixtures.CreateTempEmberAssetsDir();
    private readonly StandInCli cli = new();

    public void Dispose()
    {
        Directory.Delete(assetsDir, recursive: true);
        cli.Dispose();
    }

    [Fact]
    public async Task A_talk_gets_the_reply_claude_code_answers_with_the_persona_as_its_system_prompt_and_none_of_the_players_settings()
    {
        cli.Answer(ClaudeResult(isError: false, "\"structured_output\":" + Answer()), exitCode: 0);
        var (ram, turn, runner, _) = await WithApiKeysAsync(ClaudeKeys, () => TalkAsync(new ClaudeCodeLlmDriver(cli.Command, "sonnet")));

        Assert.True(turn.DialogueReplied);
        Assert.False(turn.UsedFallbackDialogue);
        Assert.Equal(Reply, TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18).TrimEnd());

        var args = cli.Arguments();
        Assert.Equal("-p", args[0]);
        Assert.Equal("sonnet", After(args, "--model"));
        Assert.Equal("low", After(args, "--effort"));
        Assert.Equal(("stream-json", "stream-json"), (After(args, "--input-format"), After(args, "--output-format")));
        Assert.Equal(string.Empty, After(args, "--setting-sources"));
        Assert.Equal(string.Empty, After(args, "--tools"));
        Assert.Contains("--strict-mcp-config", args);
        Assert.Contains("--no-session-persistence", args);
        Assert.DoesNotContain("--mcp-config", args);
        AssertOffers(JsonNode.Parse(After(args, "--json-schema"))!.AsObject(), runner);
        AssertPersona(cli.Read(Path.GetFileName(After(args, "--system-prompt-file"))), runner);
        Assert.Equal("2048", cli.Environment("CLAUDE_CODE_MAX_OUTPUT_TOKENS"));
        var prompt = Assert.Single(JsonNode.Parse(cli.Read("stdin"))!["message"]!["content"]!.AsArray())!;
        Assert.Contains("\"reason\":\"dialogue\"", prompt["text"]!.GetValue<string>(), StringComparison.Ordinal);

        // An API key of the player's would bill the run instead of the subscription.
        Assert.All(ClaudeKeys, name => Assert.Null(cli.Environment(name)));
    }

    [Fact]
    public async Task A_talk_gets_the_reply_codex_answers_with_the_persona_as_its_instructions_in_a_codex_home_of_the_runners_own()
    {
        var home = cli.Directory("codex-home");
        cli.Answer(
            """{"type":"thread.started","thread_id":"t1"}""" + "\n" +
            """{"type":"turn.started"}""" + "\n" +
            new JsonObject { ["type"] = "item.completed", ["item"] = new JsonObject { ["id"] = "item_0", ["type"] = "agent_message", ["text"] = Answer() } }.ToJsonString() + "\n" +
            """{"type":"turn.completed","usage":{"input_tokens":5102,"output_tokens":88}}""",
            exitCode: 0);
        var (ram, turn, runner, _) = await WithApiKeysAsync(CodexKeys, () => TalkAsync(new CodexLlmDriver(cli.Command, model: null, home)));

        Assert.True(turn.DialogueReplied);
        Assert.False(turn.UsedFallbackDialogue);
        Assert.Equal(Reply, TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18).TrimEnd());

        var runs = cli.Runs();
        Assert.Equal((string[])["login", "status"], runs[0]);
        var args = runs[1];
        Assert.Equal("exec", args[0]);
        Assert.Equal("-", args[^1]);
        Assert.Contains("--json", args);
        Assert.Contains("--ephemeral", args);
        Assert.Contains("--ignore-rules", args);
        Assert.Equal("read-only", After(args, "--sandbox"));
        Assert.DoesNotContain("--model", args);
        Assert.Contains("features.shell_tool=false", args);
        Assert.Contains("model_reasoning_effort=\"low\"", args);
        Assert.Equal([home, home], Enumerable.Range(0, runs.Count).Select(run => cli.Environment("CODEX_HOME", run)));
        AssertOffers(JsonNode.Parse(cli.Read(Path.GetFileName(After(args, "--output-schema"))))!.AsObject(), runner);
        var instructions = args.Single(arg => arg.StartsWith("model_instructions_file=", StringComparison.Ordinal))["model_instructions_file=".Length..];
        AssertPersona(cli.Read(Path.GetFileName(JsonNode.Parse(instructions)!.GetValue<string>())), runner);
        Assert.Contains("\"reason\":\"dialogue\"", cli.Read("stdin"), StringComparison.Ordinal);
        Assert.All(Enumerable.Range(0, runs.Count), run => Assert.All(CodexKeys, name => Assert.Null(cli.Environment(name, run))));
    }

    // #4461: Claude Code takes a picture in a stream-json user message on stdin: the conversation's text, then each picture
    // as an image block after the line that gives its number, which the look's result names.
    [Fact]
    public async Task Claude_code_gets_a_looks_picture_on_stdin_as_an_image_block_byte_for_byte()
    {
        cli.Answer(ClaudeResult(isError: false, "\"structured_output\":" + Answer()), exitCode: 0);

        using var driver = new ClaudeCodeLlmDriver(cli.Command, "sonnet");
        var response = await driver.CompleteAsync(LlmDriverProviderTests.LookRequest());

        Assert.Equal("dialogue_reply", Assert.Single(response.ToolCalls).Name);
        var args = cli.Arguments();
        Assert.Equal(("stream-json", "stream-json"), (After(args, "--input-format"), After(args, "--output-format")));
        Assert.Contains("--verbose", args);
        var message = Assert.Single(cli.Read("stdin").Split('\n', StringSplitOptions.RemoveEmptyEntries));
        var user = JsonNode.Parse(message)!;
        Assert.Equal(("user", "user"), (user["type"]!.GetValue<string>(), user["message"]!["role"]!.GetValue<string>()));
        var blocks = user["message"]!["content"]!.AsArray();
        Assert.Equal(["text", "text", "image"], blocks.Select(block => block!["type"]!.GetValue<string>()));
        Assert.Contains("\"pictures\":[1]", blocks[0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(LlmDriverProviderTests.Caption.ToJsonString(), blocks[0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("Picture 1:", blocks[1]!["text"]!.GetValue<string>());
        Assert.Equal(("base64", "image/png"), (blocks[2]!["source"]!["type"]!.GetValue<string>(), blocks[2]!["source"]!["media_type"]!.GetValue<string>()));
        Assert.Equal(LlmDriverProviderTests.Png, Convert.FromBase64String(blocks[2]!["source"]!["data"]!.GetValue<string>()));
    }

    // #4462: a wake's picture is numbered like a result's: the [game] entry is followed by the line that names it, and
    // the picture comes after the conversation, to Claude Code as an image block on stdin and to Codex as an --image file.
    [Fact]
    public async Task A_wakes_picture_reaches_claude_code_and_codex_named_by_its_number_byte_for_byte()
    {
        cli.Answer(ClaudeResult(isError: false, "\"structured_output\":" + Answer()), exitCode: 0);
        using (var claude = new ClaudeCodeLlmDriver(cli.Command, "sonnet"))
        {
            await claude.CompleteAsync(LlmDriverProviderTests.WakeRequest());
        }

        var blocks = JsonNode.Parse(Assert.Single(cli.Read("stdin").Split('\n', StringSplitOptions.RemoveEmptyEntries)))!["message"]!["content"]!.AsArray();
        Assert.Equal(["text", "text", "image"], blocks.Select(block => block!["type"]!.GetValue<string>()));
        Assert.Contains("[game]\n" + LlmDriverProviderTests.Wake + "\n{\"pictures\":[1]}", blocks[0]!["text"]!.GetValue<string>().ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal("Picture 1:", blocks[1]!["text"]!.GetValue<string>());
        Assert.Equal(LlmDriverProviderTests.Png, Convert.FromBase64String(blocks[2]!["source"]!["data"]!.GetValue<string>()));

        cli.Answer(
            new JsonObject { ["type"] = "item.completed", ["item"] = new JsonObject { ["id"] = "item_0", ["type"] = "agent_message", ["text"] = Answer() } }.ToJsonString(),
            exitCode: 0);
        await new CodexLlmDriver(cli.Command, model: null, cli.Directory("codex-home")).CompleteAsync(LlmDriverProviderTests.WakeRequest());

        Assert.Equal(LlmDriverProviderTests.Png, cli.ReadBytes(Path.GetFileName(After(cli.Arguments(), "--image"))));
        Assert.Contains("{\"pictures\":[1]}", cli.Read("stdin"), StringComparison.Ordinal);
    }

    // #4461: Codex takes a picture as a file attached with --image; the prompt names it by its number.
    [Fact]
    public async Task Codex_gets_a_looks_picture_as_an_image_file_byte_for_byte()
    {
        cli.Answer(
            new JsonObject { ["type"] = "item.completed", ["item"] = new JsonObject { ["id"] = "item_0", ["type"] = "agent_message", ["text"] = Answer() } }.ToJsonString(),
            exitCode: 0);

        var response = await new CodexLlmDriver(cli.Command, model: null, cli.Directory("codex-home")).CompleteAsync(LlmDriverProviderTests.LookRequest());

        Assert.Equal("dialogue_reply", Assert.Single(response.ToolCalls).Name);
        var args = cli.Arguments();
        Assert.Equal("-", args[^1]);
        var picture = After(args, "--image");
        Assert.Equal(LlmDriverProviderTests.Png, cli.ReadBytes(Path.GetFileName(picture)));
        Assert.Contains("\"pictures\":[1]", cli.Read("stdin"), StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Failures => new()
    {
        { "claude-code", "fails" },
        { "claude-code", "not signed in" },
        { "claude-code", "times out" },
        { "claude-code", "crashes" },
        { "claude-code", "answers arguments that are not JSON" },
        { "codex", "fails" },
        { "codex", "loses its stream" },
        { "codex", "not signed in" },
        { "codex", "times out" },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_cli_that_fails_is_not_signed_in_or_times_out_gives_the_fallback_with_its_reason_logged_once(string provider, string failure)
    {
        string reason;
        switch (provider, failure)
        {
            case ("claude-code", "fails"):
                reason = "You've hit your session limit";
                cli.Answer(ClaudeResult(isError: true, $"\"api_error\":\"rate_limit\",\"result\":\"{reason}\""), exitCode: 1);
                break;
            case ("claude-code", "not signed in"):
                reason = "NotSignedIn";
                cli.Answer(ClaudeResult(isError: true, "\"api_error\":\"no_credential\",\"result\":\"Not logged in · Please run /login\""), exitCode: 1);
                break;
            case ("codex", "fails"):
                reason = "You've hit your usage limit";
                cli.Answer(
                    """{"type":"turn.started"}""" + "\n" +
                    new JsonObject { ["type"] = "turn.failed", ["error"] = new JsonObject { ["message"] = reason } }.ToJsonString(),
                    exitCode: 1);
                break;
            case ("claude-code", "crashes"):
                reason = "exit code 2";
                cli.Answer("Segmentation fault", exitCode: 2);
                break;
            case ("claude-code", "answers arguments that are not JSON"):
                reason = "InvalidResponse";
                cli.Answer(
                    ClaudeResult(isError: false, "\"structured_output\":" + new JsonObject
                    {
                        ["text"] = string.Empty,
                        ["calls"] = new JsonArray(new JsonObject { ["name"] = "dialogue_reply", ["arguments"] = "text: HI" }),
                    }.ToJsonString()),
                    exitCode: 0);
                break;
            case ("codex", "loses its stream"):
                reason = "stream disconnected before completion";
                cli.Answer(
                    """{"type":"turn.started"}""" + "\n" + new JsonObject { ["type"] = "error", ["message"] = reason }.ToJsonString(),
                    exitCode: 1);
                break;
            case ("codex", "not signed in"):
                reason = "NotSignedIn";
                cli.SignedOut();
                break;
            default:
                reason = "Timeout";
                cli.Hang();
                break;
        }

        ILlmDriver driver = provider == "codex"
            ? new CodexLlmDriver(cli.Command, model: null, cli.Directory("codex-home"))
            : new ClaudeCodeLlmDriver(cli.Command, "sonnet");
        var (ram, turn, _, log) = await TalkAsync(driver, TimeSpan.FromSeconds(failure == "times out" ? 2 : 20));

        Assert.True(turn.UsedFallbackDialogue);
        Assert.Equal(Fallback, TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18).TrimEnd());
        Assert.Contains(reason, turn.LlmError, StringComparison.Ordinal);
        Assert.Single(log.Split('\n'), line => line.Contains(reason, StringComparison.Ordinal));
        if (failure == "not signed in")
        {
            Assert.Contains(provider == "codex" ? "codex login" : "claude setup-token", turn.LlmError, StringComparison.Ordinal);
        }

        if (provider == "claude-code")
        {
            // A call that started its own process is not run again: a new one would fail the same way.
            Assert.Single(cli.Prompted);
        }

        if (failure == "times out")
        {
            // The CLI is ended with its call, so no run outlives the turn that started it: a CLI left running sleeps on, and
            // the test hangs.
            cli.WaitUntilEnded();
        }
    }

    private static readonly string[] ClaudeKeys = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"];
    private static readonly string[] CodexKeys = ["CODEX_API_KEY", "OPENAI_API_KEY"];

    // Runs the body with the runner's environment holding the API keys, as a player's who uses the API providers too.
    private static async Task<T> WithApiKeysAsync<T>(IReadOnlyList<string> names, Func<Task<T>> body)
    {
        var before = names.Select(System.Environment.GetEnvironmentVariable).ToList();
        foreach (var name in names)
        {
            System.Environment.SetEnvironmentVariable(name, "sk-a-key-that-bills-per-token");
        }

        try
        {
            return await body();
        }
        finally
        {
            foreach (var (name, value) in names.Zip(before))
            {
                System.Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    private async Task<(InMemoryEmulatorTransport Ram, RunnerTurnResult Turn, AutonomousGameRunner Runner, string Log)> TalkAsync(
        ILlmDriver driver, TimeSpan? timeout = null)
    {
        using var model = driver;
        var manifest = TestFixtures.LoadEmberManifest();
        var ram = TestFixtures.CreateInitializedRam(tick: 40);
        AutonomousGameRunnerTests.OpenRequest(ram, manifest, manifest.Ui!.Dialogue!.RequestKinds.Talk, reqSeq: 1);
        await using var service = await RunnerService.StartAsync(ram, new FakeAIHostClock(), assetsDir);
        var log = new StringWriter();
        var runner = await service.RunnerAsync(driver, new RunnerOptions { LlmTimeout = timeout ?? TimeSpan.FromSeconds(20) }, log);
        var turn = await runner.RunTurnAsync();
        return (ram, turn, runner, log.ToString());
    }

    // Claude Code's result reports the run's usage: its input tokens, fresh, written to the cache and read from it, are the
    // response's.
    [Fact]
    public async Task A_claude_code_answer_carries_the_input_tokens_its_result_reports()
    {
        cli.Answer(
            ClaudeResult(isError: false, "\"usage\":{\"input_tokens\":3,\"cache_creation_input_tokens\":2500,\"cache_read_input_tokens\":9500,\"output_tokens\":380},\"structured_output\":" + Answer()),
            exitCode: 0);
        using var driver = new ClaudeCodeLlmDriver(cli.Command, "sonnet");

        var response = await WithApiKeysAsync(ClaudeKeys, () => driver.CompleteAsync(new LlmRequest("Persona.", [new LlmMessage(LlmMessageRole.User, Text: "{}")], [], 2048)));

        Assert.Equal(12_003, response.InputTokens);
    }

    // #4735: Claude Code spends about 1.8 s starting on a Raspberry Pi before it reads its prompt, so each call starts the
    // next call's process with the same arguments, and the next call writes its prompt to that process.
    [Fact]
    public async Task A_claude_code_call_writes_its_prompt_to_the_process_the_call_before_started()
    {
        cli.Answer(ClaudeResult(isError: false, "\"structured_output\":" + Answer()), exitCode: 0);
        using var driver = new ClaudeCodeLlmDriver(cli.Command, "sonnet");
        await driver.CompleteAsync(Request("Persona.", "FIRST WAKE"));
        var first = cli.Answered;
        var ahead = cli.Waiting(2);

        var response = await driver.CompleteAsync(Request("Persona.", "SECOND WAKE"));

        Assert.Equal("dialogue_reply", Assert.Single(response.ToolCalls).Name);
        Assert.Equal([first, ahead], cli.Prompted);
        Assert.Contains("SECOND WAKE", cli.Read("stdin"), StringComparison.Ordinal);
        Assert.Equal(cli.Read("system-prompt.md", first), cli.Read("system-prompt.md", ahead));
        Assert.Equal(After(cli.Arguments(first), "--json-schema"), After(cli.Arguments(ahead), "--json-schema"));
        cli.Waiting(3);
    }

    public static TheoryData<string> Changes => new() { "system prompt", "tools", "token cap" };

    // A process started ahead holds its system prompt, its answer's schema (the tools' names) and its output cap from its
    // start: a call that asks for others ends it unused and starts its own, so no answer is held to a stale one.
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task A_claude_code_call_with_another_system_prompt_tools_or_token_cap_ends_the_process_started_ahead_and_starts_its_own(string change)
    {
        cli.Answer(ClaudeResult(isError: false, "\"structured_output\":" + Answer()), exitCode: 0);
        using var driver = new ClaudeCodeLlmDriver(cli.Command, "sonnet");
        await driver.CompleteAsync(Request("Persona.", "FIRST WAKE"));
        var ahead = cli.Waiting(2);
        var same = Request("Persona.", "SECOND WAKE");
        var next = change switch
        {
            "system prompt" => same with { SystemPrompt = "Another persona." },
            "tools" => same with { Tools = [new McpTool("look", "Looks.", new JsonObject { ["type"] = "object" }, ReadOnly: true)] },
            _ => same with { MaxOutputTokens = 1024 },
        };

        var response = await driver.CompleteAsync(next);

        Assert.Equal("dialogue_reply", Assert.Single(response.ToolCalls).Name);
        cli.WaitUntilEnded(ahead);
        Assert.DoesNotContain(ahead, cli.Prompted);
        Assert.False(Directory.Exists(cli.Read("cwd", ahead).Trim()), "The process started ahead left its directory behind.");
        Assert.Contains("SECOND WAKE", cli.Read("stdin"), StringComparison.Ordinal);
        Assert.StartsWith(next.SystemPrompt, cli.Read("system-prompt.md"), StringComparison.Ordinal);
        var names = JsonNode.Parse(After(cli.Arguments(), "--json-schema"))!["properties"]!["calls"]!["items"]!["properties"]!["name"]!["enum"]!.AsArray();
        Assert.Equal(next.Tools.Select(tool => tool.Name), names.Select(name => name!.GetValue<string>()));
        Assert.Equal(next.MaxOutputTokens.ToString(System.Globalization.CultureInfo.InvariantCulture), cli.Environment("CLAUDE_CODE_MAX_OUTPUT_TOKENS"));
    }

    // A process started ahead can fail once it is used, after a long wait (a credential or a connection gone stale): the
    // call runs again on the process started during it, and still answers.
    [Fact]
    public async Task A_process_started_ahead_that_fails_gives_way_to_the_next_and_the_call_still_answers()
    {
        cli.Answer(ClaudeResult(isError: false, "\"structured_output\":" + Answer()), exitCode: 0);
        using var driver = new ClaudeCodeLlmDriver(cli.Command, "sonnet");
        await driver.CompleteAsync(Request("Persona.", "FIRST WAKE"));
        var ahead = cli.Waiting(2);
        cli.Crash(ahead);

        var response = await driver.CompleteAsync(Request("Persona.", "SECOND WAKE"));

        Assert.Equal("dialogue_reply", Assert.Single(response.ToolCalls).Name);
        Assert.Equal(3, cli.Prompted.Count);
        Assert.Equal(ahead, cli.Prompted[1]);
        Assert.Contains("SECOND WAKE", cli.Read("stdin"), StringComparison.Ordinal);
    }

    // A failure that is not the wait's, such as a usage limit, fails the process the call starts too: the call runs again
    // once, and then fails with the reason, instead of starting runs until the turn's timeout.
    [Fact]
    public async Task A_call_whose_process_started_ahead_and_the_next_both_fail_fails_with_their_reason()
    {
        cli.Answer(ClaudeResult(isError: false, "\"structured_output\":" + Answer()), exitCode: 0);
        using var driver = new ClaudeCodeLlmDriver(cli.Command, "sonnet");
        await driver.CompleteAsync(Request("Persona.", "FIRST WAKE"));
        cli.Answer(ClaudeResult(isError: true, "\"api_error\":\"rate_limit\",\"result\":\"You've hit your session limit\""), exitCode: 1);

        var failure = await Assert.ThrowsAsync<LlmDriverException>(() => driver.CompleteAsync(Request("Persona.", "SECOND WAKE")));

        Assert.Contains("You've hit your session limit", failure.Message, StringComparison.Ordinal);
        Assert.Equal(3, cli.Prompted.Count);
    }

    // The runner disposes its driver when it stops: the process started ahead ends, and its directory goes with it.
    [Fact]
    public async Task Disposing_the_claude_code_driver_ends_the_process_started_ahead_and_deletes_its_directory()
    {
        cli.Answer(ClaudeResult(isError: false, "\"structured_output\":" + Answer()), exitCode: 0);
        ILlmDriver driver = new ClaudeCodeLlmDriver(cli.Command, "sonnet");
        await driver.CompleteAsync(Request("Persona.", "FIRST WAKE"));
        var ahead = cli.Waiting(2);

        driver.Dispose();

        cli.WaitUntilEnded(ahead);
        Assert.False(Directory.Exists(cli.Read("cwd", ahead).Trim()), "The process started ahead left its directory behind.");
    }

    private static LlmRequest Request(string systemPrompt, string wake) =>
        new(systemPrompt, [new LlmMessage(LlmMessageRole.User, Text: wake)], [], 2048);

    // The answer the runner's schema asks for: a reply to the talk.
    private static string Answer() =>
        new JsonObject
        {
            ["text"] = string.Empty,
            ["calls"] = new JsonArray(new JsonObject { ["name"] = "dialogue_reply", ["arguments"] = new JsonObject { ["text"] = Reply }.ToJsonString() }),
        }.ToJsonString();

    // Claude Code's stream-json output: its first line, and its last, the result.
    private static string ClaudeResult(bool isError, string fields) =>
        """{"type":"system","subtype":"init","model":"claude-sonnet-5-5"}""" + "\n" +
        $$"""{"type":"result","subtype":"success","is_error":{{(isError ? "true" : "false")}},"stop_reason":"end_turn","num_turns":1,{{fields}}}""";

    // The answer's schema names the tools the model is offered, and the system prompt is the runner's, with each tool.
    private static void AssertOffers(JsonObject schema, AutonomousGameRunner runner)
    {
        var names = schema["properties"]!["calls"]!["items"]!["properties"]!["name"]!["enum"]!.AsArray().Select(name => name!.GetValue<string>());
        Assert.Equal(runner.Tools.Select(tool => tool.Name).Order(), names.Order());
    }

    private static void AssertPersona(string systemPrompt, AutonomousGameRunner runner)
    {
        Assert.StartsWith(runner.SystemPrompt, systemPrompt, StringComparison.Ordinal);
        Assert.All(runner.Tools, tool => Assert.Contains(tool.InputSchema.ToJsonString(), systemPrompt, StringComparison.Ordinal));
    }

    private static string After(IReadOnlyList<string> args, string flag)
    {
        var index = args.ToList().IndexOf(flag);
        Assert.True(index >= 0 && index + 1 < args.Count, $"{flag} is not given a value.");
        return args[index + 1];
    }

    // A stand-in for a coding-agent CLI: a script that records each run, in a directory of its own because two runs can
    // start at once (a call's and the next call's), with its arguments, environment, process id, working directory and
    // that directory's files, and the prompt it read on stdin, and answers `login status` and a run with what the test set.
    // The runs that read a prompt are listed in the order they read it.
    private sealed class StandInCli : IDisposable
    {
        private readonly string root = System.IO.Directory.CreateTempSubdirectory("retrosharp-standin-cli-").FullName;

        public StandInCli()
        {
            Command = Path.Combine(root, "cli");
            File.WriteAllText(
                Command,
                $$"""
                #!/bin/sh
                rec="{{root}}"
                run=0
                while ! mkdir "$rec/run-$run" 2>/dev/null; do run=$((run+1)); done
                dir="$rec/run-$run"
                echo $$ > "$dir/pid"
                pwd > "$dir/cwd"
                for arg in "$@"; do printf '%s\0' "$arg"; done > "$dir/args"
                env > "$dir/env"
                cp ./* "$dir/" 2>/dev/null
                : > "$dir/started"
                if [ "$1" = login ]; then
                  if [ -e "$rec/signed-out" ]; then echo 'Not logged in'; exit 1; fi
                  echo 'Logged in using ChatGPT'; exit 0
                fi
                cat > "$dir/stdin.part"
                mv "$dir/stdin.part" "$dir/stdin"
                echo $run >> "$rec/prompted"
                if [ -e "$rec/hang" ]; then exec sleep 600; fi
                if [ -e "$rec/crash-$run" ]; then echo 'Segmentation fault'; exit 2; fi
                cat "$rec/out"
                exit $(cat "$rec/code")
                """.Replace("\r\n", "\n", StringComparison.Ordinal));
            File.SetUnixFileMode(Command, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        public string Command { get; }

        public void Answer(string stdout, int exitCode)
        {
            File.WriteAllText(Path.Combine(root, "out"), stdout + "\n");
            File.WriteAllText(Path.Combine(root, "code"), exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        public void SignedOut() => File.WriteAllText(Path.Combine(root, "signed-out"), string.Empty);

        public void Hang() => File.WriteAllText(Path.Combine(root, "hang"), string.Empty);

        // The run fails as a crash once it reads its prompt.
        public void Crash(int run) => File.WriteAllText(Path.Combine(root, $"crash-{run}"), string.Empty);

        public string Directory(string name) => System.IO.Directory.CreateDirectory(Path.Combine(root, name)).FullName;

        // The runs that read a prompt, in the order they read it.
        public IReadOnlyList<int> Prompted =>
            File.Exists(Path.Combine(root, "prompted"))
                ? [.. File.ReadAllLines(Path.Combine(root, "prompted")).Select(line => int.Parse(line, System.Globalization.CultureInfo.InvariantCulture))]
                : [];

        // The run that read the last prompt.
        public int Answered => Prompted[^1];

        // A file a run (the one that answered by default) recorded or found in its working directory.
        public string Read(string name, int? run = null) => File.ReadAllText(Path.Combine(RunDirectory(run), name));

        public byte[] ReadBytes(string name) => File.ReadAllBytes(Path.Combine(RunDirectory(null), name));

        // Each run's arguments, in the order the runs were numbered: for runs that start one after another.
        public List<string[]> Runs() =>
            [.. Enumerable.Range(0, System.IO.Directory.GetDirectories(root, "run-*").Length).Select(run => Arguments(run))];

        public string[] Arguments(int? run = null) => Read("args", run) is { Length: > 0 } args ? args.TrimEnd('\0').Split('\0') : [];

        // A variable of the environment a run (the one that answered by default) was started with.
        public string? Environment(string name, int? run = null) =>
            Read("env", run).Split('\n').FirstOrDefault(line => line.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];

        // The run that is waiting for a prompt once the runs number count, each started: a process started ahead.
        public int Waiting(int count)
        {
            Poll.Until(() => Enumerable.Range(0, count).All(run => File.Exists(Path.Combine(root, $"run-{run}", "started"))));
            return Assert.Single(Enumerable.Range(0, count).Except(Prompted));
        }

        // Waits until a run's process (the one that answered by default) has ended.
        public void WaitUntilEnded(int? run = null)
        {
            var pid = int.Parse(Read("pid", run).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            Poll.Until(() =>
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    return process.HasExited;
                }
                catch (ArgumentException)
                {
                    return true;
                }
            });
        }

        private string RunDirectory(int? run) => Path.Combine(root, $"run-{run ?? Answered}");

        public void Dispose() => System.IO.Directory.Delete(root, recursive: true);
    }
}
