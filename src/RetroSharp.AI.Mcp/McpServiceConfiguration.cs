namespace RetroSharp.AI.Mcp;

using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using RetroSharp.AI.Host;

/// <summary>
/// A console of the service: its <paramref name="Name"/>, the <paramref name="User"/> whose games it plays, and the IP
/// address and port of its RetroArch's network commands.
/// </summary>
public sealed record McpServiceConsole(string Name, string User, string Address, int Port, int? FramePort = null);

/// <summary>A user of the service: its <paramref name="Name"/>, and the bearer <paramref name="Token"/> its calls carry.</summary>
public sealed record McpServiceAccount(string Name, string Token);

/// <summary>
/// The configuration of <c>retrosharp-ai-mcp serve</c>: where the service listens, the directory of its data, its users and
/// its consoles. Each user keeps under the data directory the games it registered (<see cref="GamesDirectoryOf"/>) and
/// the memory of its consoles (<see cref="ConnectionOf"/>).
/// </summary>
public sealed record McpServiceConfiguration(
    IPEndPoint Listen,
    string DataDirectory,
    IReadOnlyList<McpServiceAccount> Users,
    IReadOnlyList<McpServiceConsole> Consoles)
{
    /// <summary>The directory of the games <paramref name="user"/> registered, <c>&lt;data&gt;/&lt;user&gt;/games</c>.</summary>
    public string GamesDirectoryOf(McpServiceAccount user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Path.Combine(DataDirectory, user.Name, "games");
    }

    /// <summary>
    /// The options of the host of <paramref name="console"/>: its RetroArch, and its own directory of its user's data,
    /// <c>&lt;data&gt;/&lt;user&gt;/memory/&lt;console&gt;</c>, where each of its games keeps its memory.
    /// </summary>
    public AIHostConnectionOptions ConnectionOf(McpServiceConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);
        return new AIHostCliOptionsBuilder
        {
            Host = console.Address,
            Port = console.Port,
            FramePort = console.FramePort,
            MemoryDirectory = Path.Combine(DataDirectory, console.User, "memory", console.Name),
        }.Build();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Reads the JSON file at <paramref name="path"/>, whose paths are relative to it. Each user's token is the content of
    /// the file its <c>tokenFile</c> names: a user with none, or an empty one, is no configuration.
    /// </summary>
    public static McpServiceConfiguration Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = Path.GetFullPath(path);
        if (!File.Exists(file))
        {
            throw new AIConfigurationException($"Service configuration '{file}' does not exist.");
        }

        FileModel? read;
        try
        {
            read = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(file), JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new AIConfigurationException($"Service configuration '{file}' is not valid: {ex.Message}", ex);
        }

        if (read is null)
        {
            throw new AIConfigurationException($"Service configuration '{file}' is not valid: it holds no object.");
        }

        AIConfigurationException Invalid(string what) => new($"Service configuration '{file}': {what}");
        string Rooted(string relative) => Path.GetFullPath(relative, Path.GetDirectoryName(file)!);

        if (!IPEndPoint.TryParse(read.Listen ?? string.Empty, out var listen) || listen.Port == 0)
        {
            throw Invalid($"'listen' must be an IP address and a port, such as \"0.0.0.0:8080\"; read '{read.Listen}'.");
        }

        if (string.IsNullOrWhiteSpace(read.Data))
        {
            throw Invalid("'data' must name the directory that keeps each user's games and memory.");
        }

        var users = new List<McpServiceAccount>();
        foreach (var user in read.Users ?? [])
        {
            if (!IsName(user.Name))
            {
                throw Invalid($"a user's 'name' must be letters, digits, '-' and '_'; read '{user.Name}'.");
            }

            if (users.Any(other => string.Equals(other.Name, user.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw Invalid($"two users are named '{user.Name}'.");
            }

            if (string.IsNullOrWhiteSpace(user.TokenFile))
            {
                throw Invalid($"user '{user.Name}' needs a 'tokenFile', the file that holds the bearer token of its calls.");
            }

            var tokenPath = Rooted(user.TokenFile);
            if (!File.Exists(tokenPath))
            {
                throw Invalid($"the token file '{tokenPath}' of user '{user.Name}' does not exist.");
            }

            var token = File.ReadAllText(tokenPath).Trim();
            if (token.Length == 0)
            {
                throw Invalid($"the token file '{tokenPath}' of user '{user.Name}' is empty: the service takes no call without a bearer token.");
            }

            if (users.FirstOrDefault(other => other.Token == token) is { } same)
            {
                throw Invalid($"users '{same.Name}' and '{user.Name}' have the same token, which must say which of them calls.");
            }

            users.Add(new McpServiceAccount(user.Name!, token));
        }

        if (users.Count == 0)
        {
            throw Invalid("'users' must list at least one user, each with its 'name' and 'tokenFile'.");
        }

        var consoles = new List<McpServiceConsole>();
        foreach (var console in read.Consoles ?? [])
        {
            if (!IsName(console.Name))
            {
                throw Invalid($"a console's 'name' must be letters, digits, '-' and '_'; read '{console.Name}'.");
            }

            if (consoles.Any(other => string.Equals(other.Name, console.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw Invalid($"two consoles are named '{console.Name}'.");
            }

            if (users.FirstOrDefault(user => user.Name == console.User) is not { } owner)
            {
                throw Invalid($"console '{console.Name}' needs as 'user' one of the users, whose games it plays; read '{console.User}'.");
            }

            // An IP address, not a name: a name that does not resolve while its console is off would stop the service.
            if (!IPAddress.TryParse(console.Address, out var address))
            {
                throw Invalid($"console '{console.Name}' needs as 'address' the IP address of its RetroArch, such as \"192.168.1.40\"; read '{console.Address}'.");
            }

            if (console.Port is <= 0 or > 65535)
            {
                throw Invalid($"console '{console.Name}' has the port {console.Port}; expected 1 to 65535.");
            }

            if (console.FramePort is <= 0 or > 65535)
            {
                throw Invalid($"console '{console.Name}' has the frame port {console.FramePort}; expected 1 to 65535.");
            }

            if (console.FramePort is { } framePort && (framePort == listen.Port || consoles.FirstOrDefault(other => other.FramePort == framePort) is not null))
            {
                throw Invalid($"console '{console.Name}' has the frame port {framePort}, which the service or another console listens on: each console's RetroArch posts its frames to a port of its own.");
            }

            consoles.Add(new McpServiceConsole(console.Name!, owner.Name, address.ToString(), console.Port, console.FramePort));
        }

        if (consoles.Count == 0)
        {
            throw Invalid("'consoles' must list at least one console.");
        }

        return new McpServiceConfiguration(listen, Rooted(read.Data), users, consoles);
    }

    // A user's or a console's name, which names a directory of the data and a console's endpoint.
    private static bool IsName(string? name) =>
        !string.IsNullOrEmpty(name) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private sealed record FileModel(string? Listen, string? Data, List<UserModel>? Users, List<ConsoleModel>? Consoles);

    private sealed record UserModel(string? Name, string? TokenFile);

    private sealed record ConsoleModel(string? Name, string? User, string? Address, int Port = 55355, int? FramePort = null);
}
