namespace RetroSharp.AI.Measure;

using System.Text;
using System.Text.Json.Nodes;
using RetroSharp.AI.Runner;

/// <summary>A model call the runner made: how long it took, and the input tokens the provider counted, when it says.</summary>
public sealed record MeasuredCall(double Seconds, int? InputTokens);

/// <summary>The runner's driver, measured: each call's time on <paramref name="time"/> and the input tokens its response reports.</summary>
public sealed class MeasuredDriver(ILlmDriver driver, TimeProvider time) : ILlmDriver
{
    public List<MeasuredCall> Calls { get; } = [];

    /// <summary>The clock the measurement reads.</summary>
    public TimeProvider Time => time;

    public string ProviderName => driver.ProviderName;

    public string Model => driver.Model;

    public bool SeesPictures => driver.SeesPictures;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        var start = time.GetTimestamp();
        LlmResponse? response = null;
        try
        {
            response = await driver.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            return response;
        }
        finally
        {
            Calls.Add(new MeasuredCall(time.GetElapsedTime(start).TotalSeconds, response?.InputTokens));
        }
    }
}

/// <summary>
/// The service's answers to the runner's waits as they were before a talk carried its view (#4462): the handler of the
/// runner's MCP client takes the <c>view</c> out of each <c>game_wait_event</c> result and its picture out of the
/// result's content, so the runner builds its wake with no view and the model sees the screen only through <c>look</c>.
/// </summary>
public sealed class WithoutWakeView(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private const string WaitTool = "game_wait_event";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var waits = request.Content is { } sent
            && JsonNode.Parse(await sent.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) is JsonObject call
            && call["method"]?.GetValue<string>() == "tools/call"
            && call["params"]?["name"]?.GetValue<string>() == WaitTool;
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!waits)
        {
            return response;
        }

        // The answer is an event stream, whose data field (the field's name, a colon and its value) is a JSON-RPC message,
        // or the message itself.
        var media = response.Content.Headers.ContentType?.MediaType ?? "application/json";
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var answer = media == "text/event-stream"
            ? string.Join('\n', body.Split('\n').Select(line => line.Split(':', 2) is ["data", var data] ? $"data: {WithoutView(data)}" : line))
            : WithoutView(body);
        response.Content = new StringContent(answer, Encoding.UTF8, media);
        return response;
    }

    // A wait's result with its payload's view taken out and its content the payload's text alone, as a result with no
    // picture is (McpSessionHandler.ToolResult).
    private static string WithoutView(string message)
    {
        if (JsonNode.Parse(message) is not JsonObject { } answer || answer["result"] is not JsonObject { } result || result["structuredContent"] is not JsonObject { } payload)
        {
            return message;
        }

        payload.Remove("view");
        result["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() });
        return answer.ToJsonString();
    }
}
