namespace RetroSharp.AI.Runner;

using System.Globalization;

/// <summary>
/// The runner's options: the console's server is the service's endpoint, <paramref name="McpEndpoint"/>, or a local server
/// the runner starts, <paramref name="ServerCommand"/>, its command line and arguments.
/// </summary>
public sealed record RunnerCliOptions(
    Uri? McpEndpoint,
    string[]? ServerCommand,
    string? TokenFile,
    LlmProviderKind Provider,
    string? Model,
    string? BaseUrl,
    string? ApiKey,
    double IdleSeconds,
    double LlmTimeoutSeconds,
    string? FallbackText,
    int MaxOutputTokens,
    double? Temperature,
    bool ShowHelp,
    bool? Pictures = null)
{
    /// <summary>The environment variable that holds the token of the console's user when no <c>--token-file</c> is given.</summary>
    public const string TokenVariable = "RETROSHARP_AI_MCP_TOKEN";

    /// <summary>
    /// The bearer token of the console's user: the content of <see cref="TokenFile"/>, or without one the value of
    /// <see cref="TokenVariable"/> in <paramref name="environment"/>; with neither, or an empty one, a configuration error.
    /// </summary>
    public string ResolveToken(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (TokenFile is not null)
        {
            if (!File.Exists(TokenFile))
            {
                throw new RunnerConfigurationException($"Token file '{Path.GetFullPath(TokenFile)}' does not exist.");
            }

            return File.ReadAllText(TokenFile).Trim() is { Length: > 0 } token
                ? token
                : throw new RunnerConfigurationException($"Token file '{Path.GetFullPath(TokenFile)}' is empty.");
        }

        return environment(TokenVariable)?.Trim() is { Length: > 0 } variable
            ? variable
            : throw new RunnerConfigurationException($"No token: pass --token-file <file> or set {TokenVariable}.");
    }

    /// <summary>How the runner plays: its heartbeat, its model's timeout and limits, and its fallback line.</summary>
    public RunnerOptions RunnerOptions() => new()
    {
        IdleInterval = TimeSpan.FromSeconds(IdleSeconds),
        LlmTimeout = TimeSpan.FromSeconds(LlmTimeoutSeconds),
        MaxOutputTokens = MaxOutputTokens,
        Temperature = Temperature,
        FallbackDialogueText = FallbackText ?? new RunnerOptions().FallbackDialogueText,
    };

    /// <summary>
    /// The client of the console's server: of the local server over stdio, which it starts, or of the service's endpoint
    /// with its token (<see cref="ResolveToken"/>).
    /// </summary>
    public McpConsoleClient CreateClient(HttpClient http, Func<string, string?> environment) =>
        ServerCommand is [var command, .. var arguments]
            ? new McpStdioConsoleClient(command, arguments)
            : new McpHttpConsoleClient(http, McpEndpoint!, ResolveToken(environment));
}

public sealed record RunnerCliParseResult(RunnerCliOptions? Options, string? Error)
{
    public bool IsSuccess => Options is not null && Error is null;
}

public static class RunnerCliParser
{
    public static string UsageText =>
        """
        Usage:
          retrosharp-ai-runner --provider <claude-code|codex|gemini|anthropic|openai|ollama> [options] -- <server command line>
          retrosharp-ai-runner --provider <claude-code|codex|gemini|anthropic|openai|ollama> [options] --mcp <url>

        The console's server, one of:
          -- <command> [args...]     A local server the runner starts and talks to over stdio, such as
                                     retrosharp-ai-mcp --catalog <dir> [--port <port> --addressing bus]
                                     [--role <actor>]: everything after -- is its command line.
          --mcp <url>                A console's MCP endpoint of the service ('retrosharp-ai-mcp serve'):
                                     http://<host>:<port>/consoles/<name>/mcp, with ?role=<actor> to play
                                     one actor's tools.

        Options:
          --token-file <file>        File that holds the console user's bearer token (otherwise reads
                                     RETROSHARP_AI_MCP_TOKEN); --mcp only.
          --provider <name>          The model (required): claude-code or codex, a run of that CLI on your
                                     Claude or ChatGPT subscription, or gemini|anthropic|openai|ollama, an
                                     API with a key.
          --model <name>             Model name (defaults: sonnet, Codex's default for your plan,
                                     gemini-2.5-flash, claude-sonnet-5-5, gpt-4o-mini, llama3.2).
          --base-url <url>           Override provider API base URL (e.g. OpenRouter, vLLM, LM Studio, Ollama).
          --api-key <key>            Override API key (otherwise reads GEMINI_API_KEY, ANTHROPIC_API_KEY,
                                     or OPENAI_API_KEY; Ollama uses --api-key only when supplied).
                                     --base-url, --api-key and --temperature are for the APIs only.
          --idle-secs <seconds>      Idle heartbeat interval in seconds (default: 25).
          --llm-timeout-secs <secs>  Per-turn LLM timeout in seconds, from its first model call to the end of its last (default: 20).
          --fallback-text <text>     Dialogue line committed when the LLM fails while the player waits on a reply
                                     (default: LET'S TALK LATER.).
          --max-tokens <n>           Maximum LLM output tokens per model call (default: 2048).
          --temperature <n>          Optional LLM sampling temperature (0..2).
          --pictures <on|off>        Whether the model takes the pictures a tool returns, such as look's
                                     (default: on, off for ollama); off sends the caption alone.
          -h, --help                 Show this help text.
        """;

    public static RunnerCliParseResult Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        Uri? endpoint = null;
        string[]? serverCommand = null;
        string? tokenFile = null;
        LlmProviderKind? provider = null;
        string? model = null;
        string? baseUrl = null;
        string? apiKey = null;
        string? fallbackText = null;
        var idleSeconds = 25.0;
        var llmTimeoutSeconds = 20.0;
        var maxTokens = new RunnerOptions().MaxOutputTokens;
        double? temperature = null;
        bool? pictures = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                serverCommand = args[(i + 1)..];
                break;
            }

            if (arg is "-h" or "--help")
            {
                return new RunnerCliParseResult(
                    new RunnerCliOptions(
                        null, null, null, LlmProviderKind.Gemini, null, null, null,
                        idleSeconds, llmTimeoutSeconds, null, maxTokens, temperature,
                        ShowHelp: true),
                    Error: null);
            }

            switch (arg)
            {
                case "--mcp":
                    if (!TryReadValue(args, ref i, "--mcp", out var rawEndpoint, out var errEndpoint))
                    {
                        return Fail(errEndpoint!);
                    }

                    if (!TryParseHttpUrl(rawEndpoint!, out endpoint))
                    {
                        return Fail($"Invalid --mcp '{rawEndpoint}'. Expected an absolute http:// or https:// URL, such as http://192.168.1.10:8080/consoles/handheld/mcp.");
                    }

                    break;

                case "--token-file":
                    if (!TryReadValue(args, ref i, "--token-file", out tokenFile, out var errTokenFile))
                    {
                        return Fail(errTokenFile!);
                    }

                    break;

                case "--provider":
                    if (!TryReadValue(args, ref i, "--provider", out var rawProvider, out var errProvider))
                    {
                        return Fail(errProvider!);
                    }

                    if (!TryParseProvider(rawProvider!, out var parsedProvider))
                    {
                        return Fail($"Invalid --provider '{rawProvider}'. Expected one of: claude-code, codex, gemini, anthropic, openai, ollama.");
                    }

                    provider = parsedProvider;
                    break;

                case "--model":
                    if (!TryReadValue(args, ref i, "--model", out model, out var errModel))
                    {
                        return Fail(errModel!);
                    }

                    break;

                case "--base-url":
                    if (!TryReadValue(args, ref i, "--base-url", out baseUrl, out var errBaseUrl))
                    {
                        return Fail(errBaseUrl!);
                    }

                    if (!TryParseHttpUrl(baseUrl!, out _))
                    {
                        return Fail($"Invalid --base-url '{baseUrl}'. Expected an absolute http:// or https:// URL.");
                    }

                    break;

                case "--api-key":
                    if (!TryReadValue(args, ref i, "--api-key", out apiKey, out var errApiKey))
                    {
                        return Fail(errApiKey!);
                    }

                    break;

                case "--fallback-text":
                    if (!TryReadValue(args, ref i, "--fallback-text", out fallbackText, out var errFallback))
                    {
                        return Fail(errFallback!);
                    }

                    break;

                case "--idle-secs":
                    if (!TryReadPositiveDouble(args, ref i, "--idle-secs", out idleSeconds, out var errIdle))
                    {
                        return Fail(errIdle!);
                    }

                    break;

                case "--llm-timeout-secs":
                    if (!TryReadPositiveDouble(args, ref i, "--llm-timeout-secs", out llmTimeoutSeconds, out var errTimeout))
                    {
                        return Fail(errTimeout!);
                    }

                    break;

                case "--max-tokens":
                    if (!TryReadValue(args, ref i, "--max-tokens", out var rawMaxTokens, out var errMaxTokens))
                    {
                        return Fail(errMaxTokens!);
                    }

                    if (!int.TryParse(rawMaxTokens, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxTokens) || maxTokens <= 0)
                    {
                        return Fail($"Invalid --max-tokens value '{rawMaxTokens}'. Expected a positive integer.");
                    }

                    break;

                case "--temperature":
                    if (!TryReadValue(args, ref i, "--temperature", out var rawTemp, out var errTemp))
                    {
                        return Fail(errTemp!);
                    }

                    if (!double.TryParse(rawTemp, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedTemp)
                        || double.IsNaN(parsedTemp) || double.IsInfinity(parsedTemp)
                        || parsedTemp < 0.0 || parsedTemp > 2.0)
                    {
                        return Fail($"Invalid --temperature value '{rawTemp}'. Expected a number between 0 and 2.");
                    }

                    temperature = parsedTemp;
                    break;

                case "--pictures":
                    if (!TryReadValue(args, ref i, "--pictures", out var rawPictures, out var errPictures))
                    {
                        return Fail(errPictures!);
                    }

                    pictures = rawPictures switch
                    {
                        "on" => true,
                        "off" => false,
                        _ => null,
                    };
                    if (pictures is null)
                    {
                        return Fail($"Invalid --pictures '{rawPictures}'. Expected on or off.");
                    }

                    break;

                default:
                    return Fail($"Unknown argument '{arg}'. Pass --help to see valid options.");
            }
        }

        switch (endpoint, serverCommand)
        {
            case (null, null):
                return Fail("Missing the console's server: -- <command line> of a local server, or --mcp <url> of the service.");
            case (not null, not null):
                return Fail("Give the console's server one way: -- <command line> of a local server, or --mcp <url> of the service.");
            case (null, []):
                return Fail("Missing the local server's command line after --.");
            case (null, _) when tokenFile is not null:
                return Fail("--token-file is the token of the console's user, for --mcp: a local server takes none.");
        }

        if (provider is null)
        {
            return Fail("Missing required --provider <claude-code|codex|gemini|anthropic|openai|ollama> option.");
        }

        return new RunnerCliParseResult(
            new RunnerCliOptions(
                McpEndpoint: endpoint,
                ServerCommand: serverCommand,
                TokenFile: tokenFile,
                Provider: provider.Value,
                Model: model,
                BaseUrl: baseUrl,
                ApiKey: apiKey,
                IdleSeconds: idleSeconds,
                LlmTimeoutSeconds: llmTimeoutSeconds,
                FallbackText: fallbackText,
                MaxOutputTokens: maxTokens,
                Temperature: temperature,
                ShowHelp: false,
                Pictures: pictures),
            Error: null);
    }

    private static bool TryParseHttpUrl(string raw, out Uri? uri) =>
        Uri.TryCreate(raw.Trim(), UriKind.Absolute, out uri)
        && (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private static bool TryReadValue(string[] args, ref int index, string flag, out string? value, out string? error)
    {
        if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            value = null;
            error = $"Missing value for {flag}.";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }

    private static bool TryReadPositiveDouble(string[] args, ref int index, string flag, out double value, out string? error)
    {
        value = 0;
        if (!TryReadValue(args, ref index, flag, out var raw, out error))
        {
            return false;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
        {
            error = $"Invalid {flag} value '{raw}'. Expected a positive number.";
            return false;
        }

        return true;
    }

    private static bool TryParseProvider(string raw, out LlmProviderKind provider)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "gemini":
                provider = LlmProviderKind.Gemini;
                return true;
            case "anthropic":
                provider = LlmProviderKind.Anthropic;
                return true;
            case "openai":
                provider = LlmProviderKind.OpenAI;
                return true;
            case "ollama":
                provider = LlmProviderKind.Ollama;
                return true;
            case "claude-code":
                provider = LlmProviderKind.ClaudeCode;
                return true;
            case "codex":
                provider = LlmProviderKind.Codex;
                return true;
            default:
                provider = LlmProviderKind.Gemini;
                return false;
        }
    }

    private static RunnerCliParseResult Fail(string error) => new(Options: null, Error: error);
}
