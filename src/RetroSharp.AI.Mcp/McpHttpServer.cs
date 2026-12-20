namespace RetroSharp.AI.Mcp;

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RetroSharp.AI.Host;

/// <summary>
/// A user of the service: its <paramref name="Name"/>, the bearer <paramref name="Token"/> its calls carry, the
/// <paramref name="Games"/> it registered and its <paramref name="Consoles"/>, by name, which play those games: each
/// console's catalog is <paramref name="Games"/>' <see cref="McpGameRegistry.Catalog"/>.
/// </summary>
public sealed record McpServiceUser(string Name, string Token, McpGameRegistry Games, IReadOnlyDictionary<string, AIConsole> Consoles);

/// <summary>
/// The service's HTTP API, for several users, each told by the bearer token its requests carry. A user's games are at
/// <c>/games</c>: <c>GET /games</c> lists them, and apart those stored that it cannot hold
/// (<see cref="McpGameRegistry.Unreadable"/>), <c>PUT /games/&lt;name&gt;</c> registers the zip archive of a game bundle
/// its body carries (<see cref="McpGameRegistry.RegisterAsync"/>), answering <c>400</c> with the reason when it is
/// refused, and <c>DELETE /games/&lt;name&gt;</c> removes one. Over the MCP streamable HTTP transport (MCP 2025-06-18),
/// the game each of its consoles runs is served at <c>/consoles/&lt;name&gt;/mcp</c>; another user's console is not
/// found. A request with no user's token gets <c>401</c> and reaches nothing. A client opens a session there with
/// <c>initialize</c>, scoped to the actor role the URL's <c>?role=</c> names, and names it in <c>Mcp-Session-Id</c> from
/// then on: a POST of a request is answered with an event stream holding its one response, kept open while the call runs
/// (a <c>game_wait_event</c>, up to its timeout) and ended with none when the request is cancelled; a GET streams the
/// session's list-change notifications; a DELETE ends the session. A session nothing used for
/// <see cref="SessionIdleLimit"/> is dropped when another opens.
/// </summary>
public sealed class McpHttpServer : IAsyncDisposable
{
    public static readonly TimeSpan SessionIdleLimit = TimeSpan.FromHours(1);

    private const string SessionHeader = "Mcp-Session-Id";

    private readonly IReadOnlyList<(McpServiceUser User, byte[] Token)> users;
    private readonly IAIHostClock clock;
    private readonly ConcurrentDictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource stopping = new();
    private readonly WebApplication app;

    /// <summary>
    /// A server of <paramref name="users"/> that will listen on <paramref name="listen"/> (port 0 takes a free one) and
    /// answer only requests carrying a user's token, which cannot be empty. The users and their consoles are as
    /// <see cref="McpServiceConfiguration.Load"/> checks them: each user's token its own, each console's name.
    /// </summary>
    public McpHttpServer(IPEndPoint listen, IReadOnlyList<McpServiceUser> users, IAIHostClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(listen);
        ArgumentNullException.ThrowIfNull(users);
        if (users.FirstOrDefault(user => string.IsNullOrWhiteSpace(user.Token)) is { } tokenless)
        {
            throw new AIConfigurationException($"The service does not start without a bearer token for user '{tokenless.Name}'.");
        }

        this.users = [.. users.Select(user => (user, Encoding.UTF8.GetBytes(user.Token)))];
        this.clock = clock ?? SystemAIHostClock.Instance;

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel => kestrel.Listen(listen));
        builder.Services.AddSingleton<IHostLifetime, OwnersLifetime>();
        app = builder.Build();
        app.Run(HandleAsync);
    }

    /// <summary>Starts listening and returns the address it listens on.</summary>
    public async Task<Uri> StartAsync(CancellationToken cancellationToken = default)
    {
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        return new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    }

    /// <summary>Cancels the requests and streams still open, and stops listening.</summary>
    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        await app.StopAsync().ConfigureAwait(false);
        await app.DisposeAsync().ConfigureAwait(false);
        stopping.Dispose();
    }

    // The process that owns the server takes its signals: the host's own lifetime would take SIGINT and SIGTERM from it,
    // and stop listening where the process is asked to end.
    private sealed class OwnersLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // A client's session on one console; ended is cancelled when a DELETE or the idle limit ends it.
    private sealed class Session(string id, string console, McpSession mcp, DateTimeOffset opened)
    {
        private readonly CancellationTokenSource ended = new();
        private readonly object sync = new();
        private int open;
        private DateTimeOffset lastUsed = opened;
        private bool streaming;
        private bool over;

        public string Id => id;

        public string Console => console;

        public McpSession Mcp => mcp;

        public CancellationToken Ended => ended.Token;

        public void End()
        {
            lock (sync)
            {
                over = true;
            }

            ended.Cancel();
        }

        // Ends the session when nothing is open on it and nothing used it since the time; false when it goes on.
        public bool EndIfIdleSince(DateTimeOffset time)
        {
            lock (sync)
            {
                if (open != 0 || lastUsed > time)
                {
                    return false;
                }

                over = true;
            }

            ended.Cancel();
            return true;
        }

        // Opens a request or a stream on the session, until Leave; false when the session ended.
        public bool TryEnter()
        {
            lock (sync)
            {
                if (over)
                {
                    return false;
                }

                open++;
                return true;
            }
        }

        public void Leave(DateTimeOffset now)
        {
            lock (sync)
            {
                open--;
                lastUsed = now;
            }
        }

        // Takes the session's one notification stream; false when another GET holds it.
        public bool TryStream()
        {
            lock (sync)
            {
                return !streaming && (streaming = true);
            }
        }

        public void EndStream()
        {
            lock (sync)
            {
                streaming = false;
            }
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        if (Caller(request) is not { } user)
        {
            response.StatusCode = StatusCodes.Status401Unauthorized;
            response.Headers.WWWAuthenticate = "Bearer";
            return;
        }

        switch (request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            case ["consoles", var name, "mcp"] when user.Consoles.TryGetValue(name, out var console):
                await ServeConsoleAsync(context, name, console).ConfigureAwait(false);
                break;
            case ["games"]:
                await ServeGamesAsync(context, user).ConfigureAwait(false);
                break;
            case ["games", var game]:
                await ServeGameAsync(context, user, game).ConfigureAwait(false);
                break;
            default:
                response.StatusCode = StatusCodes.Status404NotFound;
                break;
        }
    }

    // GET /games: the user's games its consoles serve, and those stored that the service cannot hold, with the reason.
    private static async Task ServeGamesAsync(HttpContext context, McpServiceUser user)
    {
        if (!HttpMethods.IsGet(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            context.Response.Headers.Allow = "GET";
            return;
        }

        await WriteJsonAsync(
            context.Response,
            StatusCodes.Status200OK,
            new JsonObject
            {
                ["games"] = new JsonArray([.. user.Games.Catalog.Bundles.OrderBy(bundle => bundle.Name, StringComparer.Ordinal).Select(Describe)]),
                ["unreadable"] = new JsonArray([.. user.Games.Unreadable.Select(game => new JsonObject { ["name"] = game.Key, ["error"] = game.Value })]),
            }).ConfigureAwait(false);
    }

    // PUT /games/<name> registers the bundle the body carries; DELETE /games/<name> removes the game.
    private async Task ServeGameAsync(HttpContext context, McpServiceUser user, string name)
    {
        var request = context.Request;
        var response = context.Response;
        using var call = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping.Token);
        if (HttpMethods.IsPut(request.Method))
        {
            AIGameBundle registered;
            try
            {
                registered = await user.Games.RegisterAsync(name, request.Body, call.Token).ConfigureAwait(false);
            }
            catch (AIHostException ex)
            {
                await WriteJsonAsync(response, StatusCodes.Status400BadRequest, new JsonObject { ["error"] = ex.Message }).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(response, StatusCodes.Status200OK, Describe(registered)).ConfigureAwait(false);
        }
        else if (HttpMethods.IsDelete(request.Method))
        {
            response.StatusCode = await user.Games.RemoveAsync(name, call.Token).ConfigureAwait(false)
                ? StatusCodes.Status204NoContent
                : StatusCodes.Status404NotFound;
        }
        else
        {
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            response.Headers.Allow = "PUT, DELETE";
        }
    }

    private static JsonObject Describe(AIGameBundle bundle) => new()
    {
        ["name"] = bundle.Name,
        ["romFileName"] = bundle.Manifest.RomFileName,
        ["target"] = bundle.Manifest.Target,
        ["buildId"] = $"0x{bundle.Manifest.Protocol.BuildId:X4}",
    };

    private async Task ServeConsoleAsync(HttpContext context, string name, AIConsole console)
    {
        var request = context.Request;
        var response = context.Response;
        if (HttpMethods.IsPost(request.Method))
        {
            await PostAsync(context, name, console).ConfigureAwait(false);
        }
        else if (HttpMethods.IsGet(request.Method))
        {
            await StreamAsync(context, name).ConfigureAwait(false);
        }
        else if (HttpMethods.IsDelete(request.Method))
        {
            if (await FindSessionAsync(context, name).ConfigureAwait(false) is { } session)
            {
                sessions.TryRemove(session.Id, out _);
                session.End();
                session.Leave(clock.UtcNow);
            }
        }
        else
        {
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            response.Headers.Allow = "GET, POST, DELETE";
        }
    }

    // The user whose token the request carries, compared with every user's in fixed time; null for none.
    private McpServiceUser? Caller(HttpRequest request)
    {
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var given)
            || !string.Equals(given.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var presented = Encoding.UTF8.GetBytes(given.Parameter ?? string.Empty);
        McpServiceUser? caller = null;
        foreach (var (user, token) in users)
        {
            if (CryptographicOperations.FixedTimeEquals(presented, token))
            {
                caller = user;
            }
        }

        return caller;
    }

    private async Task PostAsync(HttpContext context, string name, AIConsole console)
    {
        var request = context.Request;
        var response = context.Response;
        string body;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(context.RequestAborted).ConfigureAwait(false);
        }

        var message = McpJsonRpcEnvelope.Parse(body);
        if (message.Kind == McpEnvelopeKind.Error)
        {
            await WriteJsonAsync(response, StatusCodes.Status400BadRequest, message.ErrorResponse!).ConfigureAwait(false);
            return;
        }

        Session? session;
        if (message is { Kind: McpEnvelopeKind.Request, Method: "initialize" } && !request.Headers.ContainsKey(SessionHeader))
        {
            try
            {
                session = Open(name, console, request.Query["role"].ToString() is { Length: > 0 } role ? role : null);
            }
            catch (AIConfigurationException ex)
            {
                await WriteJsonAsync(
                    response,
                    StatusCodes.Status400BadRequest,
                    McpSessionHandler.CreateErrorResponse(message.Id, -32602, ex.Message)).ConfigureAwait(false);
                return;
            }

            response.Headers[SessionHeader] = session.Id;
            session.TryEnter();
        }
        else
        {
            session = await FindSessionAsync(context, name).ConfigureAwait(false);
            if (session is null)
            {
                return;
            }
        }

        try
        {
            using var call = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, session.Ended, stopping.Token);
            var answer = await session.Mcp.HandleAsync(message, call.Token).ConfigureAwait(false);
            if (message.Kind == McpEnvelopeKind.Notification)
            {
                response.StatusCode = StatusCodes.Status202Accepted;
                return;
            }

            response.ContentType = "text/event-stream";
            if (answer is not null)
            {
                await WriteEventAsync(response, answer, context.RequestAborted).ConfigureAwait(false);
            }
        }
        finally
        {
            session.Leave(clock.UtcNow);
        }
    }

    private async Task StreamAsync(HttpContext context, string name)
    {
        var response = context.Response;
        if (await FindSessionAsync(context, name).ConfigureAwait(false) is not { } session)
        {
            return;
        }

        if (!session.TryStream())
        {
            session.Leave(clock.UtcNow);
            response.StatusCode = StatusCodes.Status409Conflict;
            return;
        }

        using var streamed = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, session.Ended, stopping.Token);
        try
        {
            // The changes from here on, before the client sees the stream open.
            var changes = session.Mcp.ListChangesAsync(streamed.Token);
            response.ContentType = "text/event-stream";
            await response.Body.FlushAsync(streamed.Token).ConfigureAwait(false);
            await foreach (var notification in changes.ConfigureAwait(false))
            {
                await WriteEventAsync(response, notification, streamed.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (streamed.IsCancellationRequested)
        {
        }
        finally
        {
            session.EndStream();
            session.Leave(clock.UtcNow);
        }
    }

    // Opens a session on a console, dropping the sessions nothing used for the idle limit.
    private Session Open(string name, AIConsole console, string? role)
    {
        var now = clock.UtcNow;
        foreach (var (id, idle) in sessions)
        {
            if (idle.EndIfIdleSince(now - SessionIdleLimit))
            {
                sessions.TryRemove(id, out _);
            }
        }

        var session = new Session(
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            name,
            new McpSession(new McpSessionHandler(console, role)),
            now);
        sessions[session.Id] = session;
        return session;
    }

    // The session a request names, of the console its URL names, entered until the caller leaves it; otherwise null, with the response saying why: 400 when
    // it names none, and 404 when the session is not there, on which a client initializes again.
    private async Task<Session?> FindSessionAsync(HttpContext context, string name)
    {
        var id = context.Request.Headers[SessionHeader].ToString();
        if (sessions.TryGetValue(id, out var session) && session.Console == name && session.TryEnter())
        {
            return session;
        }

        await WriteJsonAsync(
            context.Response,
            id.Length == 0 ? StatusCodes.Status400BadRequest : StatusCodes.Status404NotFound,
            McpSessionHandler.CreateErrorResponse(
                id: null,
                -32600,
                id.Length == 0
                    ? $"The request names no session: send 'initialize' first and its {SessionHeader} header from then on."
                    : $"No session '{id}' on console '{name}': send 'initialize' again.")).ConfigureAwait(false);
        return null;
    }

    private static Task WriteJsonAsync(HttpResponse response, int status, JsonObject body)
    {
        response.StatusCode = status;
        response.ContentType = "application/json";
        return response.WriteAsync(body.ToJsonString());
    }

    private static async Task WriteEventAsync(HttpResponse response, JsonObject message, CancellationToken cancellationToken)
    {
        await response.WriteAsync($"event: message\ndata: {message.ToJsonString()}\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
