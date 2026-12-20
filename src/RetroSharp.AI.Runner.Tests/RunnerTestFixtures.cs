namespace RetroSharp.AI.Runner.Tests;

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.AI.Mcp;

internal sealed record CapturedHttpRequest(
    HttpMethod Method,
    Uri RequestUri,
    IReadOnlyDictionary<string, string> Headers,
    JsonObject? JsonBody);

internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> responder;

    public StubHttpMessageHandler(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        this.responder = responder;
    }

    public List<CapturedHttpRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var rawBody = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value);
        }

        JsonObject? jsonBody = null;
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            jsonBody = JsonNode.Parse(rawBody) as JsonObject;
        }

        Requests.Add(new CapturedHttpRequest(
            request.Method,
            request.RequestUri!,
            headers,
            jsonBody));

        return await responder(request, rawBody, cancellationToken).ConfigureAwait(false);
    }

    public static HttpResponseMessage JsonResponse(string json, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
}

/// <summary>
/// The service the runner plays through: an <see cref="McpHttpServer"/> on a free loopback port that serves one console,
/// <c>console</c>, whose RAM is in memory and whose catalog holds the given manifests (the Ember manifest by default), each
/// game with the assets of the given root, the memory <see cref="Memory"/> and the host's clock. <see cref="Reachable"/>
/// false makes the console's RetroArch stop answering.
/// </summary>
internal sealed class RunnerService : IAsyncDisposable
{
    public const string Token = "runner-token";
    public const string Unreachable = "The console does not answer.";

    private readonly HttpClient http = new();
    private readonly List<McpConsoleClient> clients = [];
    private McpHttpServer server;
    private Uri? address;

    private RunnerService(
        InMemoryEmulatorTransport ram,
        IAIHostClock clock,
        string assetsRoot,
        IReadOnlyList<AIManifest> manifests,
        EpisodicMemoryStore? memory,
        AIHostRuntimeOptions? options)
    {
        Ram = ram;
        Memory = memory ?? new EpisodicMemoryStore(clock: clock);
        Console = new AIConsole(
            new AIGameCatalog([.. manifests.Select(manifest => new AIGameBundle(Path.Combine(assetsRoot, manifest.RomFileName), manifest))]),
            new Link(this),
            (bundle, transport) => new AIHostRuntime(
                bundle.Manifest,
                transport,
                Memory,
                assetsRoot,
                runtimeOptions: options,
                sessionOptions: new AIGameSessionOptions { CommandPollInterval = TimeSpan.FromMilliseconds(5) },
                clock: clock),
            clock: clock);
        server = Server(port: 0);
    }

    public InMemoryEmulatorTransport Ram { get; }

    public EpisodicMemoryStore Memory { get; }

    public AIConsole Console { get; }

    public bool Reachable { get; set; } = true;

    public static async Task<RunnerService> StartAsync(
        InMemoryEmulatorTransport ram,
        IAIHostClock clock,
        string assetsRoot,
        AIManifest? manifest = null,
        EpisodicMemoryStore? memory = null,
        AIHostRuntimeOptions? options = null,
        IReadOnlyList<AIManifest>? catalog = null)
    {
        var service = new RunnerService(ram, clock, assetsRoot, catalog ?? [manifest ?? TestFixtures.LoadEmberManifest()], memory, options);
        service.address = await service.server.StartAsync();
        return service;
    }

    /// <summary>Stops the service and starts it again on its address: it knows none of the sessions it had.</summary>
    public async Task RestartAsync()
    {
        await server.DisposeAsync();
        server = Server(address!.Port);
        await server.StartAsync();
    }

    /// <summary>The runtime of the game the console serves.</summary>
    public async Task<AIHostRuntime> RuntimeAsync() => (await Console.GameAsync())!.Runtime;

    /// <summary>A client of the console's endpoint, scoped to <paramref name="role"/> when given, which the service disposes.</summary>
    public McpConsoleClient Client(string? role = null)
    {
        var client = new McpHttpConsoleClient(http, new Uri(address!, $"consoles/console/mcp{(role is null ? string.Empty : $"?role={role}")}"), Token);
        clients.Add(client);
        return client;
    }

    /// <summary>A runner of the game the console serves.</summary>
#pragma warning disable RS0030 // A test's stepped clock (SteppedTimeProvider), which reads no time.
    public async Task<AutonomousGameRunner> RunnerAsync(
        ILlmDriver driver, RunnerOptions? options = null, TextWriter? log = null, string? role = null, TimeProvider? time = null) =>
#pragma warning restore RS0030
        await AutonomousGameRunner.OpenAsync(Client(role), driver, options, log, time) ?? throw new InvalidOperationException("The console serves no game.");

    public async ValueTask DisposeAsync()
    {
        foreach (var client in clients)
        {
            await client.DisposeAsync();
        }

        await server.DisposeAsync();
        await Console.DisposeAsync();
        http.Dispose();
    }

    private McpHttpServer Server(int port) =>
        new(
            new IPEndPoint(IPAddress.Loopback, port),
            [new McpServiceUser("owner", Token, new McpGameRegistry(Path.Combine(Path.GetTempPath(), $"retrosharp-ai-runner-games-{Guid.NewGuid():N}"), Console.Catalog), new Dictionary<string, AIConsole> { ["console"] = Console })]);

    private sealed class Link(RunnerService service) : IEmulatorConnection, IEmulatorMemoryTransport
    {
        public IReadOnlyList<AIGameMemory> Memories(AIManifest manifest) => [new("bus", this)];

        public Task<string> PingAsync(CancellationToken cancellationToken = default) => Answering().PingAsync(cancellationToken);

        public Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default) =>
            Answering().ReadRamAsync(cpuAddress, length, cancellationToken);

        public Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
            Answering().WriteRamAsync(cpuAddress, data, cancellationToken);

        public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default) =>
            Answering().ReadBusAsync(ranges, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private InMemoryEmulatorTransport Answering() => service.Reachable ? service.Ram : throw new AITransportException(Unreachable);
    }
}

/// <summary>A log that completes <see cref="Seen"/> once it is written a line holding <paramref name="text"/>.</summary>
internal sealed class LineWriter(string text) : StringWriter
{
    private readonly TaskCompletionSource seen = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Seen => seen.Task;

    public override void WriteLine(string? value)
    {
        lock (this)
        {
            base.WriteLine(value);
        }

        if (value?.Contains(text, StringComparison.Ordinal) == true)
        {
            seen.TrySetResult();
        }
    }

    public override string ToString()
    {
        lock (this)
        {
            return base.ToString();
        }
    }
}
