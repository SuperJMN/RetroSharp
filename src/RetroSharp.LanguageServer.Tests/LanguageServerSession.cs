using System.IO.Pipes;
using System.Text.Json.Nodes;
using Xunit;

namespace RetroSharp.LanguageServer.Tests;

internal sealed class FakeHost(CheckReport report) : IWorkspaceHost
{
    public int Checks { get; private set; }

    public IReadOnlyList<string>? LastDefaultTargets { get; private set; }

    /// <summary>The program's files, when the file asked about is not alone.</summary>
    public IReadOnlyList<string>? Sources { get; init; }

    public IReadOnlyList<string> Libraries { get; init; } = [];

    /// <summary>The namespace of each file of a physical layout, by path; a test may change it between requests.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Namespaces { get; set; } = new Dictionary<string, IReadOnlyList<string>>();

    public IReadOnlyList<string> NamespaceRoots { get; init; } = [];

    public WorkspaceLayout ResolveLayout(string sourcePath) =>
        new(sourcePath, WorkspaceLayoutKind.StandaloneSource, Sources ?? [sourcePath], Libraries) { Namespaces = Namespaces, NamespaceRoots = NamespaceRoots };

    public Task<CheckReport> CheckAsync(WorkspaceLayout layout, IReadOnlyList<string> defaultTargets, CancellationToken cancellationToken)
    {
        Checks++;
        LastDefaultTargets = defaultTargets;
        return Task.FromResult(report);
    }
}

internal sealed class Session : IAsyncDisposable
{
    private readonly AnonymousPipeServerStream toServer = new(PipeDirection.Out);
    private readonly AnonymousPipeServerStream fromServer = new(PipeDirection.In);
    private readonly LspTransport client;
    private readonly Task<int> server;
    private int nextId;

    private Session(IWorkspaceHost host, string? version)
    {
        var serverInput = new AnonymousPipeClientStream(PipeDirection.In, toServer.ClientSafePipeHandle);
        var serverOutput = new AnonymousPipeClientStream(PipeDirection.Out, fromServer.ClientSafePipeHandle);
        client = new LspTransport(fromServer, toServer);
        // The server's output closes when it stops, so a read waiting for an answer ends instead of hanging.
        server = Task.Run(async () =>
        {
            await using (serverOutput)
            {
                return await new RetroSharpLanguageServer(serverInput, serverOutput, host, TimeSpan.Zero, version).RunAsync();
            }
        });
    }

    public static async Task<Session> StartAsync(IWorkspaceHost host, string? version = null)
    {
        var session = new Session(host, version);
        var result = await session.SendAsync("initialize", new JsonObject { ["capabilities"] = new JsonObject() }, expectResponse: true);
        session.Capabilities = result!["capabilities"]!.AsObject();
        session.ServerInfo = result["serverInfo"]!.AsObject();
        return session;
    }

    public JsonObject Capabilities { get; private set; } = [];

    public JsonObject ServerInfo { get; private set; } = [];

    public Task OpenAsync(string path) => NotifyAsync("textDocument/didOpen", new JsonObject
    {
        ["textDocument"] = new JsonObject
        {
            ["uri"] = new Uri(path).AbsoluteUri,
            ["languageId"] = "retrosharp",
            ["version"] = 1,
            ["text"] = File.ReadAllText(path),
        },
    });

    /// <summary>Changes the client's buffer without saving it.</summary>
    public Task ChangeAsync(string path, string text) => NotifyAsync("textDocument/didChange", new JsonObject
    {
        ["textDocument"] = new JsonObject { ["uri"] = new Uri(path).AbsoluteUri, ["version"] = 2 },
        ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
    });

    public Task NotifyAsync(string method, JsonObject parameters) =>
        client.WriteAsync(new JsonObject { ["method"] = method, ["params"] = parameters });

    public async Task<JsonArray> NextDiagnosticsAsync() =>
        (await NextAsync("textDocument/publishDiagnostics"))["params"]!["diagnostics"]!.AsArray();

    public async Task<JsonObject> NextAsync(string method)
    {
        while (await client.ReadAsync(CancellationToken.None) is { } message)
        {
            if (message["method"]?.GetValue<string>() == method)
            {
                return message;
            }
        }

        throw new EndOfStreamException($"The server closed before sending {method}.");
    }

    public Task<JsonNode?> RequestAsync(string method, JsonObject parameters) => SendAsync(method, parameters, expectResponse: true);

    public Task<JsonNode?> RequestAsync(string method, string path, JsonObject position) =>
        SendAsync(method, new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = new Uri(path).AbsoluteUri },
            ["position"] = position.DeepClone(),
            ["context"] = new JsonObject { ["includeDeclaration"] = true },
        }, expectResponse: true);

    public async ValueTask DisposeAsync()
    {
        await SendAsync("shutdown", null, expectResponse: true);
        await client.WriteAsync(new JsonObject { ["method"] = "exit" });
        Assert.Equal(0, await server);
        toServer.Dispose();
        fromServer.Dispose();
    }

    private async Task<JsonNode?> SendAsync(string method, JsonObject? parameters, bool expectResponse)
    {
        var id = ++nextId;
        await client.WriteAsync(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters });
        while (expectResponse && await client.ReadAsync(CancellationToken.None) is { } message)
        {
            if (message["id"]?.GetValue<int>() == id)
            {
                return message["result"];
            }
        }

        return null;
    }
}
