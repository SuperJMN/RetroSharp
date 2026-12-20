namespace RetroSharp.AI.Runner;

using System.Text.Json.Nodes;

public enum LlmProviderKind
{
    Gemini,
    Anthropic,
    OpenAI,
    Ollama,
    ClaudeCode,
    Codex,
}

public enum LlmMessageRole
{
    User,
    Assistant,
    Tool,
}

public enum LlmFailureKind
{
    HttpError,
    Timeout,
    InvalidResponse,

    /// <summary>A coding-agent CLI the player has not signed in to.</summary>
    NotSignedIn,

    /// <summary>A coding-agent CLI that could not start, failed or ended with no answer.</summary>
    CliError,
}

/// <summary>A runner option or a provider setting that cannot work, such as a missing API key or an invalid URL.</summary>
public sealed class RunnerConfigurationException(string message) : Exception(message);

public sealed class LlmDriverException : Exception
{
    public LlmDriverException(LlmFailureKind failureKind, string message, int? statusCode = null)
        : base(message)
    {
        FailureKind = failureKind;
        StatusCode = statusCode;
    }

    public LlmDriverException(LlmFailureKind failureKind, string message, Exception innerException, int? statusCode = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        StatusCode = statusCode;
    }

    public LlmFailureKind FailureKind { get; }

    public int? StatusCode { get; }
}

/// <summary>
/// A tool the console's MCP endpoint lists (<c>tools/list</c>), as the model is offered it. <paramref name="ReadOnly"/> is
/// its <c>readOnlyHint</c> annotation: the call changes nothing in the game, and its result is all it does (<c>look</c>).
/// </summary>
public sealed record McpTool(string Name, string Description, JsonObject InputSchema, bool ReadOnly = false);

/// <summary>A picture a tool returned, such as <c>look</c>'s: its media type (<c>image/png</c>) and its bytes.</summary>
public sealed record LlmPicture(string MediaType, byte[] Data);

public sealed record LlmToolCall(
    string Id,
    string Name,
    JsonObject Arguments);

/// <summary>A tool call's result as the model gets it: its JSON and the pictures it returned, in order.</summary>
public sealed record LlmToolResult(
    string CallId,
    string ToolName,
    JsonObject Result,
    bool IsError)
{
    public IReadOnlyList<LlmPicture> Pictures { get; init; } = [];
}

/// <summary>
/// A message of the conversation: a user message's text and the pictures that come with it (a wake's view), an
/// assistant's text and calls, or the results of those calls.
/// </summary>
public sealed record LlmMessage(
    LlmMessageRole Role,
    string? Text = null,
    IReadOnlyList<LlmToolCall>? ToolCalls = null,
    IReadOnlyList<LlmToolResult>? ToolResults = null)
{
    public IReadOnlyList<LlmPicture> Pictures { get; init; } = [];
}

public sealed record LlmRequest(
    string SystemPrompt,
    IReadOnlyList<LlmMessage> Messages,
    IReadOnlyList<McpTool> Tools,
    int MaxOutputTokens,
    double? Temperature = null);

public sealed record LlmResponse(
    string? Text,
    IReadOnlyList<LlmToolCall> ToolCalls,
    string? FinishReason = null)
{
    /// <summary>
    /// The input tokens the provider counted for the call, those read from and written to its cache included; null when
    /// it reports none.
    /// </summary>
    public int? InputTokens { get; init; }

    /// <summary>
    /// The input tokens of an Anthropic <c>usage</c> object, as the Messages API and Claude Code's <c>result</c> event
    /// give it: fresh, written to the cache and read from it, together; null without one.
    /// </summary>
    public static int? InputTokensOf(JsonObject? usage) => usage is null
        ? null
        : new[] { "input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens" }
            .Sum(name => usage[name] is JsonValue count && count.TryGetValue<int>(out var tokens) ? tokens : 0);
}

/// <summary>
/// A model the runner calls. Whoever creates a driver disposes it when the runner stops, which ends what the driver
/// keeps between calls, such as a process started ahead of the next call; a driver that keeps nothing does nothing then.
/// </summary>
public interface ILlmDriver : IDisposable
{
    void IDisposable.Dispose()
    {
    }

    string ProviderName { get; }

    string Model { get; }

    /// <summary>
    /// Whether the model takes pictures. The runner sends none to a model that does not, and tells it in the result's
    /// JSON that they were left out: the factory sets it from the provider and <c>--pictures</c>, never from a model's name.
    /// </summary>
    bool SeesPictures { get; }

    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
}
