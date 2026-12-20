namespace RetroSharp.Cli;

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using RetroSharp.Core;

/// <summary>
/// <c>retrosharp debug install</c>: registers the debugging MCP servers of the game's targets in the agent
/// that runs it, so a new session has them. The packages themselves are fetched by <c>dnx</c> on first use.
/// </summary>
internal static class DebugCommand
{
    private const string Usage = "Usage: retrosharp debug install [--agent claude|codex|cursor] [retrosharp.json]";

    /// <summary>A debugging server: the name it is registered under, its package and the arguments the package's command takes.</summary>
    internal sealed record Server(string Name, string Package, params string[] Arguments);

    // The Game Boy server also serves the RetroArch network-command protocol on a loopback UDP port for any external
    // client. Port 0 lets the OS pick a free one, which get_command_endpoint reports: every session starts its own
    // server, and a fixed port would make the second fail to start or pair a client with another session's emulator.
    private static readonly Server GameBoy = new("gameboy-debug", "Zafiro.GameBoy.Debug.Mcp", "--command-port", "0");
    private static readonly Server Nes = new("nes-debug", "Zafiro.Nes.Debug.Mcp");
    private static readonly Server MasterSystem = new("sms-debug", "Zafiro.MasterSystem.Debug.Mcp");

    private static readonly string[] Agents = ["claude", "codex", "cursor"];

    // Variables each agent's sessions set; the first agent with one set is the one running the command.
    private static readonly (string Agent, string[] Variables)[] SessionVariables =
    [
        ("claude", ["CLAUDECODE"]),
        ("codex", ["CODEX_THREAD_ID", "CODEX_SANDBOX", "CODEX_CI"]),
        ("cursor", ["CURSOR_AGENT", "CURSOR_TRACE_ID"]),
    ];

    /// <summary>What the command needs from the machine, so tests do not touch the process environment.</summary>
    internal sealed record Host(Func<string, string?> Environment, string Directory, Func<string, string[], ProcessResult> Run, bool IsWindows = false)
    {
        /// <summary>The real machine: its environment, current directory and processes.</summary>
        internal static Host Real => new(System.Environment.GetEnvironmentVariable, System.IO.Directory.GetCurrentDirectory(), StartProcess, OperatingSystem.IsWindows());

        /// <summary>Finds a command on the PATH; on Windows with each PATHEXT extension (dnx is dnx.cmd), elsewhere by its bare name.</summary>
        internal string? Find(string executable)
        {
            var names = IsWindows
                ? (Environment("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(extension => executable + extension).ToArray()
                : [executable];
            return (Environment("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .SelectMany(directory => names.Select(name => Path.Combine(directory, name))).FirstOrDefault(File.Exists);
        }

        /// <summary>The command and arguments that start a server: dnx runs its package and hands it the arguments after <c>--</c>. Agents spawn it without a shell and on Windows dnx is a .cmd launcher, so it goes through cmd.</summary>
        internal (string Command, string[] Arguments) ServerCommand(Server server)
        {
            string[] arguments = server.Arguments is [] ? [] : ["--", .. server.Arguments];
            string[] dnx = ["dnx", server.Package, "--yes", .. arguments];
            return IsWindows ? ("cmd", ["/c", .. dnx]) : (dnx[0], dnx[1..]);
        }
    }

    /// <summary>A finished process: its exit code and what it wrote (stderr, or stdout when stderr is empty).</summary>
    internal sealed record ProcessResult(int ExitCode, string Output);

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr) => Run(args, stdout, stderr, Host.Real);

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, Host host)
    {
        if (args.Any(argument => argument is "--help" or "-h"))
        {
            stdout.WriteLine(Usage);
            return 0;
        }

        if (args.Length == 0 || args[0] != "install")
        {
            stderr.WriteLine(Usage);
            return 1;
        }

        string? forced = null;
        string? projectPath = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--agent")
            {
                try
                {
                    forced = CommandLineParser.NextValue(args, ref i);
                }
                catch (ArgumentException ex)
                {
                    stderr.WriteLine($"{ex.Message} {Usage}");
                    return 1;
                }
            }
            else if (!args[i].StartsWith('-') && projectPath is null) projectPath = args[i];
            else
            {
                stderr.WriteLine($"Unexpected argument '{args[i]}'. {Usage}");
                return 1;
            }
        }

        if (forced is not null && !Agents.Contains(forced))
        {
            stderr.WriteLine($"Unknown agent '{forced}'. Use --agent claude, codex or cursor.");
            return 1;
        }

        // All preflight before any write.
        if (host.Find("dnx") is not { } dnx || host.Run(dnx, ["--help"]).ExitCode != 0)
        {
            stderr.WriteLine("`dnx` is not available: the debugging MCP servers run with it, and it comes with the .NET 10 SDK. Install the .NET 10 SDK and run the command again. Nothing was registered.");
            return 1;
        }

        IReadOnlyList<string>? targets;
        try
        {
            targets = ProjectTargets(host, projectPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CompilerDiagnosticException)
        {
            BuildDiagnostics.WriteCommandFailure(ex, projectPath ?? "", stderr);
            return 1;
        }

        var (servers, unknown) = ServersFor(targets);
        if (unknown.Count > 0)
        {
            stderr.WriteLine($"No debugging server for target(s): {string.Join(", ", unknown)}. Nothing was registered.");
            return 1;
        }

        var agents = forced is not null ? [forced] : DetectAgents(host);
        if (agents.Count == 0)
        {
            stderr.WriteLine("No agent was detected (no Claude Code or Codex session, no `claude` or `codex` command, no .cursor directory). Run it again with --agent claude, codex or cursor, or register the servers by hand: see `retrosharp guide debug`.");
            return 1;
        }

        if (agents.Contains("cursor") && CheckCursor(host) is { } cursorError)
        {
            stderr.WriteLine(cursorError);
            return 1;
        }

        var added = 0;
        foreach (var agent in agents)
        {
            var (result, agentAdded) = agent == "cursor" ? RegisterCursor(host, servers, stdout, stderr) : RegisterWithCli(host, agent, servers, stdout, stderr);
            added += agentAdded;
            if (result != 0) return result;
        }

        stdout.WriteLine(added > 0 ? "Start a new session to load them." : "Everything was already registered; nothing needs to change.");
        return 0;
    }

    /// <summary>The targets the game's project declares, or none when there is no project or it declares none.</summary>
    private static IReadOnlyList<string>? ProjectTargets(Host host, string? projectPath)
    {
        if (projectPath is null)
        {
            var plain = Path.Combine(host.Directory, "retrosharp.json");
            var manifests = System.IO.Directory.GetFiles(host.Directory, "*.retrosharp.json").Concat(File.Exists(plain) ? [plain] : []).ToArray();
            projectPath = manifests.FirstOrDefault(m => Path.GetFileName(m) == "game.retrosharp.json") ?? (manifests.Length == 1 ? manifests[0] : null);
            if (projectPath is null) return null;
        }
        else if (!File.Exists(Path.GetFullPath(projectPath, host.Directory)))
        {
            throw new IOException($"Project '{projectPath}' does not exist.");
        }

        return ProjectManifestReader.ReadManifest(Path.GetFullPath(projectPath, host.Directory)).Targets;
    }

    /// <summary>The servers of <paramref name="targets"/> (every server without targets), and the targets that have none.</summary>
    private static (IReadOnlyList<Server> Servers, IReadOnlyList<string> Unknown) ServersFor(IReadOnlyList<string>? targets)
    {
        if (targets is not { Count: > 0 }) return ([GameBoy, Nes, MasterSystem], []);
        var mapped = targets.Select(name => (Name: name, Server: SupportedTargets.Find(name)?.Id switch
        {
            "gb" => GameBoy,
            "nes" => Nes,
            "sms" or "gg" => MasterSystem,
            _ => null,
        })).ToArray();
        return (mapped.Where(target => target.Server is not null).Select(target => target.Server!).Distinct().ToArray(),
            mapped.Where(target => target.Server is null).Select(target => target.Name).ToArray());
    }

    private static IReadOnlyList<string> DetectAgents(Host host)
    {
        var inSession = SessionVariables.Where(s => s.Variables.Any(v => !string.IsNullOrEmpty(host.Environment(v)))).Select(s => s.Agent).ToArray();
        if (inSession.Length > 0) return [inSession[0]];
        return Agents.Where(agent => agent == "cursor" ? System.IO.Directory.Exists(Path.Combine(host.Directory, ".cursor")) : host.Find(agent) is not null).ToArray();
    }

    private static (int Result, int Added) RegisterWithCli(Host host, string agent, IReadOnlyList<Server> servers, TextWriter stdout, TextWriter stderr)
    {
        var added = 0;
        var executable = host.Find(agent);
        if (executable is null)
        {
            stderr.WriteLine($"The `{agent}` command is not on the PATH. Nothing was registered.");
            return (1, added);
        }

        foreach (var server in servers)
        {
            if (host.Run(executable, ["mcp", "get", server.Name]).ExitCode == 0)
            {
                stdout.WriteLine($"{server.Name}: already registered in {agent}");
                continue;
            }

            string[] scope = agent == "claude" ? ["--scope", "user"] : [];
            var (command, arguments) = host.ServerCommand(server);
            var add = host.Run(executable, ["mcp", "add", .. scope, server.Name, "--", command, .. arguments]);
            if (add.ExitCode != 0)
            {
                stderr.WriteLine($"{server.Name}: `{agent} mcp add` failed. If the output below says it could not write its configuration, the cause is likely the sandbox: ask the user to approve running `retrosharp debug install` outside it.");
                if (add.Output.Length > 0) stderr.WriteLine(add.Output);
                return (1, added);
            }

            added++;
            stdout.WriteLine($"{server.Name}: registered in {agent}");
        }

        return (0, added);
    }

    private static string CursorFile(Host host) => Path.Combine(host.Directory, ".cursor", "mcp.json");

    /// <summary>
    /// Reads Cursor's file (an empty object when it does not exist); throws <see cref="JsonException"/> when it is not
    /// JSON or not of the shape Cursor reads, as <see cref="JsonSerializer"/> does for a value of the wrong shape.
    /// </summary>
    private static JsonObject ReadCursor(string path)
    {
        if (!File.Exists(path)) return new JsonObject { ["mcpServers"] = new JsonObject() };
        var root = JsonNode.Parse(InputFiles.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new JsonException("it is not a JSON object.");
        if (root["mcpServers"] is not null and not JsonObject) throw new JsonException("\"mcpServers\" is not a JSON object.");
        root["mcpServers"] ??= new JsonObject();
        return root;
    }

    private const string Sandbox = "Ask the user to approve running `retrosharp debug install` outside the sandbox.";

    /// <summary>Preflight: a malformed Cursor file is reported before anything is registered. Returns the error, or null.</summary>
    private static string? CheckCursor(Host host)
    {
        var path = CursorFile(host);
        try
        {
            ReadCursor(path);
            return null;
        }
        catch (JsonException ex)
        {
            return $"Cannot read '{path}': {ex.Message} Fix the file and run `retrosharp debug install` again. Nothing was registered.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Could not read '{path}': {ex.Message} {Sandbox} Nothing was registered.";
        }
    }

    private static (int Result, int Added) RegisterCursor(Host host, IReadOnlyList<Server> servers, TextWriter stdout, TextWriter stderr)
    {
        var path = CursorFile(host);
        try
        {
            var root = ReadCursor(path);
            var registered = (JsonObject)root["mcpServers"]!;
            var added = new List<string>();
            foreach (var server in servers)
            {
                if (registered.ContainsKey(server.Name))
                {
                    stdout.WriteLine($"{server.Name}: already registered in cursor");
                    continue;
                }

                var (command, arguments) = host.ServerCommand(server);
                registered[server.Name] = new JsonObject { ["command"] = command, ["args"] = new JsonArray(arguments.Select(argument => (JsonNode)argument).ToArray()) };
                added.Add(server.Name);
            }

            if (added.Count > 0)
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
                foreach (var name in added) stdout.WriteLine($"{name}: registered in cursor");
            }

            return (0, added.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"Could not update '{path}': {ex.Message} {Sandbox}");
            return (1, 0);
        }
        catch (JsonException ex)
        {
            stderr.WriteLine($"Cannot read '{path}': {ex.Message} Fix the file and run `retrosharp debug install` again.");
            return (1, 0);
        }
    }

    internal static ProcessResult StartProcess(string file, string[] arguments)
    {
        var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info)!;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            var text = error.Result.Trim();
            return new ProcessResult(process.ExitCode, text.Length > 0 ? text : output.Result.Trim());
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new ProcessResult(127, "");
        }
    }
}
