namespace RetroSharp.Cli.Tests;

using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// <c>retrosharp debug install</c> against fake <c>claude</c>, <c>codex</c> and <c>dnx</c> executables that
/// record their arguments, with the PATH, environment and directory handed to the command, never the process's.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class DebugInstallTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("retrosharp-debug-");
    private readonly string bin;
    private readonly string project;
    private readonly string log;

    public DebugInstallTests()
    {
        bin = Directory.CreateDirectory(Path.Combine(root.FullName, "bin")).FullName;
        project = Directory.CreateDirectory(Path.Combine(root.FullName, "game")).FullName;
        log = Path.Combine(root.FullName, "calls.log");
        File.WriteAllText(Path.Combine(project, "game.retrosharp.json"), """{ "targets": ["gb", "nes"] }""");
    }

    public void Dispose() => root.Delete(recursive: true);

    [Theory]
    [InlineData("claude", "--scope user ")]
    [InlineData("codex", "")]
    public void The_agent_gets_the_servers_of_the_games_targets_with_its_own_command(string agent, string scope)
    {
        Install("dnx", agent);

        var result = Run("install");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
        [
            $"{agent} mcp add {scope}gameboy-debug -- dnx Zafiro.GameBoy.Debug.Mcp --yes -- --command-port 0",
            $"{agent} mcp add {scope}nes-debug -- dnx Zafiro.Nes.Debug.Mcp --yes",
        ], Calls().Where(call => call.StartsWith($"{agent} mcp add")));
    }

    [Fact]
    public void A_session_variable_picks_the_agent_over_the_commands_on_the_path()
    {
        Install("dnx", "claude", "codex");

        var result = Run(["install"], new Dictionary<string, string> { ["CLAUDECODE"] = "1" });

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(Calls(), call => call.StartsWith("claude mcp add"));
        Assert.DoesNotContain(Calls(), call => call.StartsWith("codex"));
    }

    [Fact]
    public void Running_it_again_registers_nothing_and_needs_no_new_session()
    {
        Install("dnx", "claude");
        var first = Run("install");
        var before = Calls().Count(call => call.Contains(" add "));

        var result = Run("install");

        Assert.Contains("Start a new session", first.Output);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(before, Calls().Count(call => call.Contains(" add ")));
        Assert.Contains("gameboy-debug: already registered", result.Output);
        Assert.Contains("nothing needs to change", result.Output);
        Assert.DoesNotContain("Start a new session", result.Output);
    }

    [Fact]
    public void Cursor_gets_its_file_merged_with_the_servers_it_already_has()
    {
        Install("dnx");
        Directory.CreateDirectory(Path.Combine(project, ".cursor"));
        var file = Path.Combine(project, ".cursor", "mcp.json");
        File.WriteAllText(file, """{ "mcpServers": { "other": { "command": "x" } } }""");

        var result = Run("install");

        Assert.Equal(0, result.ExitCode);
        var servers = JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!.AsObject();
        Assert.Equal(["other", "gameboy-debug", "nes-debug"], servers.Select(server => server.Key));
        Assert.Equal(["Zafiro.GameBoy.Debug.Mcp", "--yes", "--", "--command-port", "0"], servers["gameboy-debug"]!["args"]!.AsArray().Select(argument => argument!.GetValue<string>()));
        Assert.Equal(["Zafiro.Nes.Debug.Mcp", "--yes"], servers["nes-debug"]!["args"]!.AsArray().Select(argument => argument!.GetValue<string>()));
    }

    [Fact]
    public void A_complete_cursor_file_is_left_untouched_when_another_agent_registers()
    {
        Install("dnx", "claude");
        Directory.CreateDirectory(Path.Combine(project, ".cursor"));
        var file = Path.Combine(project, ".cursor", "mcp.json");
        const string content = """
            // mine
            { "mcpServers": { "gameboy-debug": { "command": "x" }, "nes-debug": { "command": "y" } } }
            """;
        File.WriteAllText(file, content);

        var result = Run("install");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(content, File.ReadAllText(file));
        Assert.Contains(Calls(), call => call.StartsWith("claude mcp add"));
        Assert.Contains("Start a new session", result.Output);
    }

    [Fact]
    public void A_malformed_cursor_file_fails_before_any_agent_registers_and_does_not_blame_the_sandbox()
    {
        Install("dnx", "claude");
        Directory.CreateDirectory(Path.Combine(project, ".cursor"));
        File.WriteAllText(Path.Combine(project, ".cursor", "mcp.json"), """{ "mcpServers": [] }""");

        var result = Run("install");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("mcp.json", result.Error);
        Assert.DoesNotContain("sandbox", result.Error);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("claude"));
    }

    [Fact]
    public void Without_dnx_it_fails_naming_the_SDK_and_registers_nothing()
    {
        Install("claude");

        var result = Run("install");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(".NET 10 SDK", result.Error);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("claude"));
    }

    [Fact]
    public void When_the_agent_cannot_write_its_configuration_the_error_asks_for_approval()
    {
        Install("dnx", "claude");
        File.WriteAllText(Path.Combine(bin, "fail"), "");

        var result = Run("install");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("approve", result.Error);
        Assert.Contains("read-only configuration", result.Error);
    }

    [Fact]
    public void A_target_without_a_server_is_an_error_and_registers_nothing()
    {
        Install("dnx", "claude");
        File.WriteAllText(Path.Combine(project, "game.retrosharp.json"), """{ "targets": ["gb", "foo"] }""");

        var result = Run("install");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("foo", result.Error);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("claude"));
    }

    [Fact]
    public void A_malformed_project_is_placed_and_registers_nothing()
    {
        Install("dnx", "claude");
        File.WriteAllText(Path.Combine(project, "game.retrosharp.json"), """{ "targets": 5 }""");

        var result = Run("install");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("game.retrosharp.json:1:", result.Error);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("claude"));
    }

    [Fact]
    public void A_manifest_named_retrosharp_json_is_found()
    {
        Install("dnx", "claude");
        File.Delete(Path.Combine(project, "game.retrosharp.json"));
        File.WriteAllText(Path.Combine(project, "retrosharp.json"), """{ "targets": ["nes"] }""");

        var result = Run("install");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["claude mcp add --scope user nes-debug -- dnx Zafiro.Nes.Debug.Mcp --yes"], Calls().Where(call => call.StartsWith("claude mcp add")));
    }

    [Theory]
    [InlineData("install", "--agent")]
    [InlineData("install", "--agent", "--other")]
    public void An_agent_option_without_a_value_says_it_requires_one(params string[] args)
    {
        var result = Run(args);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--agent requires a value.", result.Error);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("install", "--help")]
    public void Help_prints_the_usage_to_the_output(params string[] args)
    {
        var result = Run(args);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Usage: retrosharp debug install", result.Output);
    }

    [Fact]
    public void On_Windows_the_commands_are_found_with_their_extension_and_servers_start_through_cmd()
    {
        foreach (var file in new[] { "dnx.cmd", "claude.exe" }) File.WriteAllText(Path.Combine(bin, file), "");
        var calls = new List<string>();
        var host = new DebugCommand.Host(
            name => name switch { "PATH" => bin, "PATHEXT" => ".exe;.cmd", _ => null }, // lower case: this test may run on a case-sensitive file system
            project,
            (file, arguments) =>
            {
                calls.Add($"{Path.GetFileName(file)} {string.Join(' ', arguments)}");
                return new DebugCommand.ProcessResult(arguments.Contains("get") ? 1 : 0, "");
            },
            IsWindows: true);

        using var error = new StringWriter();
        var exitCode = DebugCommand.Run(["install"], new StringWriter(), error, host);

        Assert.Equal(0, exitCode);
        Assert.Contains("claude.exe mcp add --scope user gameboy-debug -- cmd /c dnx Zafiro.GameBoy.Debug.Mcp --yes -- --command-port 0", calls);
    }

    private void Install(params string[] tools)
    {
        foreach (var tool in tools)
        {
            var path = Path.Combine(bin, tool);
            var script = tool == "dnx"
                ? $"#!/bin/sh\necho \"dnx $*\" >> \"{log}\"\n"
                : "#!/bin/sh\n" +
                  $"echo \"{tool} $*\" >> \"{log}\"\n" +
                  $"if [ \"$2\" = get ]; then grep -q -e \"^{tool} mcp add .* $3 -- \" \"{log}\"; exit $?; fi\n" +
                  "if [ \"$2\" = add ] && [ -e \"${0%/*}/fail\" ]; then echo 'read-only configuration' >&2; exit 1; fi\n";
            File.WriteAllText(path, script);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private (int ExitCode, string Output, string Error) Run(params string[] args) => Run(args, null);

    private (int ExitCode, string Output, string Error) Run(string[] args, Dictionary<string, string>? environment)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var host = new DebugCommand.Host(name => name == "PATH" ? bin : environment?.GetValueOrDefault(name), project, DebugCommand.StartProcess);
        var exitCode = DebugCommand.Run(args, output, error, host);
        return (exitCode, output.ToString(), error.ToString());
    }

    private string[] Calls() => File.Exists(log) ? File.ReadAllLines(log) : [];
}
