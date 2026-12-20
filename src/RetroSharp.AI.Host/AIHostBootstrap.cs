namespace RetroSharp.AI.Host;

using System.Globalization;

/// <summary>
/// Shared game catalog (<see cref="AIGameCatalog"/>), transport, memory, role, fallback-reply and trace options used by
/// the standalone <c>RetroSharp.AI</c> host CLI (<c>retrosharp-ai-mcp</c>). A
/// <paramref name="MemoryDirectory"/> keeps each game's episodic memory in a file of its own there, named after its bundle
/// (<c>&lt;bundle&gt;.json</c>), and none keeps it in memory; a null <paramref name="FallbackDialogueText"/> keeps
/// <see cref="AIHostRuntimeOptions.FallbackDialogueText"/>'s, and a <paramref name="TracePath"/> writes the host's
/// <see cref="AIHostTrace"/> there. A <paramref name="FramePort"/> is the port the host listens on for the frames the
/// console's RetroArch posts (<see cref="RetroArchUdpOptions.FramePort"/>); with none, a look reads no frame. A
/// <paramref name="ReceiveTimeout"/> is how long the connection waits for each answer
/// (<see cref="RetroArchUdpOptions.ReceiveTimeout"/>, zero for no deadline, as for a console that a debugger or a test
/// steps); null keeps the connection's.
/// </summary>
public sealed record AIHostConnectionOptions(
    string? CatalogPath,
    string Transport,
    string Host,
    int Port,
    RetroArchAddressingMode AddressingMode,
    string? MemoryDirectory,
    string? Role,
    string? FallbackDialogueText = null,
    string? TracePath = null,
    int? FramePort = null,
    TimeSpan? ReceiveTimeout = null);

/// <summary>
/// Mutable accumulator for parsing the shared host CLI flags alongside tool-specific flags.
/// </summary>
public sealed class AIHostCliOptionsBuilder
{
    public string? CatalogPath { get; set; }

    public string Transport { get; set; } = "retroarch";

    public string Host { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 55355;

    public RetroArchAddressingMode AddressingMode { get; set; } = RetroArchAddressingMode.Auto;

    public string? MemoryDirectory { get; set; }

    public string? Role { get; set; }

    public string? FallbackDialogueText { get; set; }

    public string? TracePath { get; set; }

    public int? FramePort { get; set; }

    public TimeSpan? ReceiveTimeout { get; set; }

    public AIHostConnectionOptions Build() =>
        new(CatalogPath, Transport, Host, Port, AddressingMode, MemoryDirectory, Role, FallbackDialogueText, TracePath, FramePort, ReceiveTimeout);
}

public static class AIHostCliOptionParser
{
    public static bool TryParseSharedFlag(
        string[] args,
        ref int index,
        AIHostCliOptionsBuilder builder,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(builder);

        error = null;
        var arg = args[index];
        switch (arg)
        {
            case "--catalog":
                if (!TryReadValue(args, ref index, "--catalog", out var catalogPath, out error))
                {
                    return true;
                }

                builder.CatalogPath = catalogPath;
                return true;

            case "--transport":
                if (!TryReadValue(args, ref index, "--transport", out var rawTransport, out error))
                {
                    return true;
                }

                builder.Transport = rawTransport!.Trim().ToLowerInvariant();
                return true;

            case "--host":
                if (!TryReadValue(args, ref index, "--host", out var rawHost, out error))
                {
                    return true;
                }

                builder.Host = rawHost!.Trim();
                return true;

            case "--port":
                if (!TryReadValue(args, ref index, "--port", out var rawPort, out error))
                {
                    return true;
                }

                if (!int.TryParse(rawPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port is <= 0 or > 65535)
                {
                    error = $"Invalid --port value '{rawPort}'. Expected an integer between 1 and 65535.";
                    return true;
                }

                builder.Port = port;
                return true;

            case "--frame-port":
                if (!TryReadValue(args, ref index, "--frame-port", out var rawFramePort, out error))
                {
                    return true;
                }

                if (!int.TryParse(rawFramePort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var framePort) || framePort is <= 0 or > 65535)
                {
                    error = $"Invalid --frame-port value '{rawFramePort}'. Expected an integer between 1 and 65535.";
                    return true;
                }

                builder.FramePort = framePort;
                return true;

            case "--receive-timeout":
                if (!TryReadValue(args, ref index, "--receive-timeout", out var rawTimeout, out error))
                {
                    return true;
                }

                if (!int.TryParse(rawTimeout, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds))
                {
                    error = $"Invalid --receive-timeout value '{rawTimeout}'. Expected a whole number of milliseconds, 0 for no deadline.";
                    return true;
                }

                builder.ReceiveTimeout = TimeSpan.FromMilliseconds(milliseconds);
                return true;

            case "--addressing":
                if (!TryReadValue(args, ref index, "--addressing", out var rawAddressing, out error))
                {
                    return true;
                }

                if (!RetroArchAddressingModes.TryParse(rawAddressing!, out var addressing))
                {
                    error = $"Invalid --addressing value '{rawAddressing}'. Expected {RetroArchAddressingModes.ExpectedList}.";
                    return true;
                }

                builder.AddressingMode = addressing;
                return true;

            case "--memory":
                if (!TryReadValue(args, ref index, "--memory", out var memoryDirectory, out error))
                {
                    return true;
                }

                builder.MemoryDirectory = memoryDirectory;
                return true;

            case "--role":
                if (!TryReadValue(args, ref index, "--role", out var role, out error))
                {
                    return true;
                }

                builder.Role = role;
                return true;

            case "--fallback-text":
                if (!TryReadValue(args, ref index, "--fallback-text", out var fallbackText, out error))
                {
                    return true;
                }

                builder.FallbackDialogueText = fallbackText;
                return true;

            case "--trace":
                if (!TryReadValue(args, ref index, "--trace", out var tracePath, out error))
                {
                    return true;
                }

                builder.TracePath = tracePath;
                return true;

            default:
                return false;
        }
    }

    public static bool ValidateStandalone(AIHostConnectionOptions options, string missingCatalogMessage, out string? error)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.CatalogPath))
        {
            error = missingCatalogMessage;
            return false;
        }

        if (!string.Equals(options.Transport, "retroarch", StringComparison.Ordinal))
        {
            error = $"Unsupported --transport '{options.Transport}'. Supported transports: retroarch.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.Host))
        {
            error = "--host cannot be empty.";
            return false;
        }

        error = null;
        return true;
    }

    public static bool TryReadValue(string[] args, ref int index, string flag, out string? value, out string? error)
    {
        if (index + 1 >= args.Length)
        {
            value = null;
            error = $"Missing value for {flag}.";
            return false;
        }

        index++;
        value = args[index];
        if (string.IsNullOrWhiteSpace(value))
        {
            error = $"Value for {flag} cannot be empty.";
            return false;
        }

        error = null;
        return true;
    }
}

/// <summary>
/// Owns a bootstrapped <see cref="AIConsole"/>, the <see cref="RetroArchUdpConnection"/> it reaches its console through,
/// and the host's trace.
/// </summary>
public sealed class OpenedAIConsole : IAsyncDisposable
{
    private readonly RetroArchUdpConnection connection;
    private readonly AIHostTrace? trace;

    internal OpenedAIConsole(AIConsole console, RetroArchUdpConnection connection, AIHostTrace? trace)
    {
        Console = console;
        this.connection = connection;
        this.trace = trace;
    }

    public AIConsole Console { get; }

    public async ValueTask DisposeAsync()
    {
        await Console.DisposeAsync().ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
        trace?.Dispose();
    }
}

/// <summary>
/// Shared host bootstrap that opens the <see cref="AIConsole"/> of the RetroArch the options name, whose games each get
/// their own episodic memory, on the game catalog <c>--catalog</c> names (<see cref="AIGameCatalog.Load"/>) or on one
/// loaded already, which several consoles share.
/// </summary>
public static class AIHostBootstrap
{
    /// <summary>
    /// Opens the console, whose games' runtimes take <paramref name="runtimeOptions"/>, the CLI's own (its log prefix, its
    /// untaken bound), and the fallback text the command line gives, if any.
    /// </summary>
    public static OpenedAIConsole Open(
        AIHostConnectionOptions options,
        AIHostRuntimeOptions runtimeOptions,
        TextWriter? logWriter = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.CatalogPath))
        {
            throw new AIConfigurationException("Missing required --catalog <dir> option.");
        }

        return Open(AIGameCatalog.Load(options.CatalogPath), options, runtimeOptions, logWriter);
    }

    /// <summary>Opens the console the options name on <paramref name="catalog"/>, whatever catalog they name.</summary>
    public static OpenedAIConsole Open(
        AIGameCatalog catalog,
        AIHostConnectionOptions options,
        AIHostRuntimeOptions runtimeOptions,
        TextWriter? logWriter = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(runtimeOptions);
        var gameOptions = runtimeOptions with { FallbackDialogueText = options.FallbackDialogueText ?? runtimeOptions.FallbackDialogueText };
        var trace = options.TracePath is { } tracePath ? AIHostTrace.Open(tracePath) : null;
        var connection = new RetroArchUdpConnection(new RetroArchUdpOptions
        {
            Host = options.Host,
            Port = options.Port,
            AddressingMode = options.AddressingMode,
            FramePort = options.FramePort,
            ReceiveTimeout = options.ReceiveTimeout ?? new RetroArchUdpOptions().ReceiveTimeout,
        });

        var console = new AIConsole(
            catalog,
            connection,
            (bundle, memory) => new AIHostRuntime(
                bundle.Manifest,
                memory,
                new EpisodicMemoryStore(options.MemoryDirectory is { } directory ? Path.Combine(directory, bundle.Name + ".json") : null),
                bundle.Root,
                runtimeOptions: gameOptions,
                logWriter: logWriter,
                trace: trace),
            gameOptions,
            logWriter: logWriter);

        return new OpenedAIConsole(console, connection, trace);
    }
}
