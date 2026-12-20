namespace RetroSharp.AI.Mcp;

using RetroSharp.AI.Host;

/// <summary>
/// Options of the <c>deploy</c> verb: the built ROM whose bundle is registered, and optionally the device folder it is
/// copied or pushed to.
/// </summary>
public sealed record McpDeployOptions(string RomPath, string? DeviceFolder = null, bool Adb = false);

/// <summary>
/// The options of <c>retrosharp-ai-mcp</c>, which serves one console over stdio; with
/// <paramref name="ServeConfigurationPath"/>, the <c>serve</c> verb, or with <paramref name="Deploy"/>, the
/// <c>deploy</c> verb, each leaving the other options at their defaults.
/// </summary>
public sealed record McpCliOptions(
    AIHostConnectionOptions Connection,
    bool ShowHelp,
    string? ServeConfigurationPath = null,
    McpDeployOptions? Deploy = null);

public sealed record McpCliParseResult(McpCliOptions? Options, string? Error)
{
    public bool IsSuccess => Options is not null && Error is null;
}

public static class McpCliParser
{
    public static string UsageText =>
        """
        Usage:
          retrosharp-ai-mcp --catalog <dir> [options]
          retrosharp-ai-mcp serve <config.json>
          retrosharp-ai-mcp deploy [--adb <folder> | --copy-to <folder>] <rom>

        Options:
          --catalog <dir>          The game catalog: a directory of game bundles, such as the
                                   <rom>.ai-catalog the build writes beside a ROM, whose game the
                                   console runs is served (required).
          --transport <name>       Emulator transport: retroarch (default: retroarch).
          --host <host>            RetroArch UDP host (default: 127.0.0.1).
          --port <port>            RetroArch UDP port (default: 55355).
          --addressing <mode>      RetroArch addressing mode: auto|bus|region|core-memory (default: auto).
          --frame-port <port>      Listen on this TCP port for the frames RetroArch's AI Service posts
                                   (its ai_service_url names this host and port), so that a look shows
                                   the screen of a console that gives no video memory.
          --receive-timeout <ms>   How long to wait for each RetroArch answer before taking it as
                                   lost; 0 waits with no deadline, for an emulator paused in a
                                   debugger or stepped by a test (default: 800).
          --memory <dir>           Directory of persistent episodic memory: one JSON file per game,
                                   <bundle>.json.
          --role <actor>           Filter actor tools to one declared IAIActor role.
          --fallback-text <text>   Dialogue line committed when no client takes the player's request
                                   within 10 s (default: LET'S TALK LATER.).
          --trace <file>           Write a JSON-lines trace of each mailbox transaction, stamped with the
                                   ROM's tick and the wall time, to <file>.
          -h, --help               Show this help text.

        serve: runs the service, which serves each console's game over HTTP MCP, at /consoles/<name>/mcp,
        to requests that carry the bearer token of the console's user, who registers games at /games/<name>.
          <config.json>            The service's configuration: "listen" (an IP address and a port), "data"
                                   (the directory of each user's games and memory), "users" (each a "name"
                                   and the "tokenFile" that holds its token) and "consoles" (each a "name",
                                   its "user", the IP "address" of its RetroArch and its "port", 55355 by
                                   default, and optionally "framePort", the port of its own the service
                                   listens on for the frames its RetroArch's AI Service posts).

        deploy: registers the AI game bundle beside <rom> (<rom>.ai-catalog/<rom file name>/) with the
        service at $RETROSHARP_AI_SERVICE (token in $RETROSHARP_AI_MCP_TOKEN), and sends the ROM to a
        device when asked.
          --adb <folder>           Push the ROM with adb to <folder> on the Android device adb reaches.
          --copy-to <folder>       Copy the ROM into an existing <folder> on this machine.
          <rom>                    The built ROM whose bundle is beside it (required).
        """;

    public static McpCliParseResult Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args is ["serve", .. var serveArgs])
        {
            return serveArgs switch
            {
                ["-h" or "--help"] => Parsed(showHelp: true),
                [var path] when !path.StartsWith('-') => Parsed(showHelp: false, serve: path),
                _ => Fail("serve needs <config.json>, the service's configuration file, and takes no option."),
            };
        }

        if (args is ["deploy", .. var deployArgs])
        {
            return ParseDeploy(deployArgs);
        }

        var shared = new AIHostCliOptionsBuilder();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                return Parsed(showHelp: true);
            }

            if (!AIHostCliOptionParser.TryParseSharedFlag(args, ref i, shared, out var sharedError))
            {
                return Fail($"Unknown argument '{arg}'. Pass --help to see valid options.");
            }

            if (sharedError is not null)
            {
                return Fail(sharedError);
            }
        }

        var connection = shared.Build();
        if (!AIHostCliOptionParser.ValidateStandalone(connection, "Missing required --catalog <dir> option.", out var validationError))
        {
            return Fail(validationError!);
        }

        return new McpCliParseResult(new McpCliOptions(connection, ShowHelp: false), Error: null);
    }

    private static McpCliParseResult ParseDeploy(string[] args)
    {
        string? romPath = null;
        string? deviceFolder = null;
        var adb = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                return Parsed(showHelp: true);
            }

            if (arg is "--adb" or "--copy-to")
            {
                if (deviceFolder is not null)
                {
                    return Fail("deploy sends the ROM to one device: give --adb or --copy-to once.");
                }

                if (!AIHostCliOptionParser.TryReadValue(args, ref i, arg, out var folder, out var error))
                {
                    return Fail(error!);
                }

                deviceFolder = folder;
                adb = arg == "--adb";
                continue;
            }

            if (arg.StartsWith('-'))
            {
                return Fail($"Unknown deploy option '{arg}'. Pass --help to see valid options.");
            }

            if (romPath is not null)
            {
                return Fail($"Unexpected argument '{arg}': deploy takes one ROM.");
            }

            romPath = arg;
        }

        if (string.IsNullOrWhiteSpace(romPath))
        {
            return Fail("deploy needs <rom>, the built ROM whose bundle is beside it.");
        }

        return Parsed(showHelp: false, deploy: new McpDeployOptions(romPath, deviceFolder, adb));
    }

    // The options of a verb, or of --help: no console of its own.
    private static McpCliParseResult Parsed(bool showHelp, string? serve = null, McpDeployOptions? deploy = null) =>
        new(new McpCliOptions(new AIHostCliOptionsBuilder().Build(), showHelp, serve, deploy), Error: null);

    private static McpCliParseResult Fail(string error) => new(Options: null, Error: error);
}
