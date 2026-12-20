namespace RetroSharp.AI.Runner;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Anthropic Messages API HTTP/JSON driver supporting system prompts, tool definitions
/// (<c>input_schema</c>), and <c>tool_use</c>/<c>tool_result</c> blocks. It caches the tools and the system prompt
/// (prompt caching), which the calls of one game send unchanged.
/// </summary>
public sealed class AnthropicLlmDriver : ILlmDriver
{
    public const string DefaultBaseUrl = "https://api.anthropic.com";
    public const string DefaultModel = "claude-sonnet-5-5";
    public const string AnthropicVersionHeaderValue = "2023-06-01";

    private readonly HttpClient httpClient;
    private readonly string apiKey;
    private readonly string endpointUrl;

    public AnthropicLlmDriver(
        HttpClient httpClient,
        string apiKey,
        string model = DefaultModel,
        string baseUrl = DefaultBaseUrl)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new RunnerConfigurationException("Anthropic provider requires an API key (set ANTHROPIC_API_KEY or pass --api-key).");
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new RunnerConfigurationException("Anthropic model name cannot be empty.");
        }

        LlmHttpHelper.ValidateBaseUrl(baseUrl, "anthropic");
        this.httpClient = httpClient;
        this.apiKey = apiKey.Trim();
        Model = model.Trim();

        var trimmedBase = baseUrl.Trim().TrimEnd('/');
        endpointUrl = trimmedBase.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? $"{trimmedBase}/messages"
            : $"{trimmedBase}/v1/messages";
    }

    public string ProviderName => "anthropic";

    public string Model { get; }

    public bool SeesPictures { get; init; } = true;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payload = BuildRequestPayload(request);
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["x-api-key"] = apiKey,
            ["anthropic-version"] = AnthropicVersionHeaderValue,
        };

        var root = await LlmHttpHelper.PostJsonAsync(
            httpClient,
            ProviderName,
            endpointUrl,
            payload,
            headers,
            cancellationToken).ConfigureAwait(false);

        return ParseResponse(root);
    }

    private JsonObject BuildRequestPayload(LlmRequest request)
    {
        var payload = new JsonObject
        {
            ["model"] = Model,
            ["max_tokens"] = request.MaxOutputTokens,
        };

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            payload["system"] = new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = request.SystemPrompt,
            });
        }

        if (request.Temperature is { } temp)
        {
            payload["temperature"] = temp;
        }

        var messages = new JsonArray();
        foreach (var message in request.Messages)
        {
            switch (message.Role)
            {
                case LlmMessageRole.User:
                    // A wake's pictures follow its text.
                    AppendContentBlocks(messages, "user", [new JsonObject { ["type"] = "text", ["text"] = message.Text ?? string.Empty }, .. message.Pictures.Select(ImageBlock)]);
                    break;

                case LlmMessageRole.Assistant:
                    var blocks = new List<JsonObject>();
                    if (!string.IsNullOrEmpty(message.Text))
                    {
                        blocks.Add(new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = message.Text,
                        });
                    }

                    if (message.ToolCalls is not null)
                    {
                        foreach (var call in message.ToolCalls)
                        {
                            blocks.Add(new JsonObject
                            {
                                ["type"] = "tool_use",
                                ["id"] = call.Id,
                                ["name"] = call.Name,
                                ["input"] = call.Arguments.DeepClone(),
                            });
                        }
                    }

                    if (blocks.Count > 0)
                    {
                        AppendContentBlocks(messages, "assistant", blocks);
                    }

                    break;

                case LlmMessageRole.Tool:
                    if (message.ToolResults is { Count: > 0 })
                    {
                        var resultBlocks = new List<JsonObject>(message.ToolResults.Count);
                        foreach (var result in message.ToolResults)
                        {
                            // A result with pictures is a list of blocks: its pictures, then its JSON.
                            var block = new JsonObject
                            {
                                ["type"] = "tool_result",
                                ["tool_use_id"] = result.CallId,
                                ["content"] = result.Pictures.Count == 0
                                    ? result.Result.ToJsonString()
                                    : new JsonArray([
                                        .. result.Pictures.Select(ImageBlock),
                                        new JsonObject { ["type"] = "text", ["text"] = result.Result.ToJsonString() }]),
                            };
                            if (result.IsError)
                            {
                                block["is_error"] = true;
                            }

                            resultBlocks.Add(block);
                        }

                        AppendContentBlocks(messages, "user", resultBlocks);
                    }

                    break;
            }
        }

        payload["messages"] = messages;

        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
            {
                tools.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["input_schema"] = tool.InputSchema.DeepClone(),
                });
            }

            payload["tools"] = tools;
        }

        MarkCachedPrefix(payload);
        return payload;
    }

    /// <summary>A picture as an Anthropic Messages content block, as the API and Claude Code's stream-json input take it.</summary>
    internal static JsonObject ImageBlock(LlmPicture picture) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject
        {
            ["type"] = "base64",
            ["media_type"] = picture.MediaType,
            ["data"] = Convert.ToBase64String(picture.Data),
        },
    };

    // The tools and the system prompt, which a game's calls send unchanged, end with the request's one cache breakpoint:
    // the API caches in the order tools, system, messages, up to it, so each call after the first reads them from the
    // cache. The messages, which change every call, stay out of it.
    private static void MarkCachedPrefix(JsonObject payload)
    {
        var last = (payload["system"] as JsonArray ?? payload["tools"] as JsonArray)?[^1];
        if (last is JsonObject block)
        {
            block["cache_control"] = new JsonObject { ["type"] = "ephemeral" };
        }
    }

    private static void AppendContentBlocks(JsonArray messages, string role, IReadOnlyList<JsonObject> blocks)
    {
        if (messages.Count > 0
            && messages[^1] is JsonObject previous
            && string.Equals(previous["role"]?.GetValue<string>(), role, StringComparison.Ordinal)
            && previous["content"] is JsonArray existingBlocks)
        {
            foreach (var block in blocks)
            {
                existingBlocks.Add(block);
            }

            return;
        }

        var contentArray = new JsonArray();
        foreach (var block in blocks)
        {
            contentArray.Add(block);
        }

        messages.Add(new JsonObject
        {
            ["role"] = role,
            ["content"] = contentArray,
        });
    }

    private static LlmResponse ParseResponse(JsonObject root)
    {
        if (root["content"] is not JsonArray contentBlocks)
        {
            throw new LlmDriverException(LlmFailureKind.InvalidResponse, "Anthropic response contained no content blocks.");
        }

        var finishReason = root["stop_reason"]?.GetValueKind() == JsonValueKind.String
            ? root["stop_reason"]!.GetValue<string>()
            : null;

        var textParts = new List<string>();
        var toolCalls = new List<LlmToolCall>();
        var fallbackIndex = 0;

        foreach (var node in contentBlocks)
        {
            if (node is not JsonObject block)
            {
                continue;
            }

            var blockType = block["type"]?.GetValueKind() == JsonValueKind.String
                ? block["type"]!.GetValue<string>()
                : null;

            if (string.Equals(blockType, "text", StringComparison.Ordinal)
                && block["text"] is JsonValue textVal
                && textVal.TryGetValue<string>(out var text))
            {
                textParts.Add(text);
            }
            else if (string.Equals(blockType, "tool_use", StringComparison.Ordinal)
                && block["name"] is JsonValue nameVal
                && nameVal.TryGetValue<string>(out var toolName)
                && !string.IsNullOrWhiteSpace(toolName))
            {
                var id = block["id"] is JsonValue idVal && idVal.TryGetValue<string>(out var parsedId) && !string.IsNullOrWhiteSpace(parsedId)
                    ? parsedId
                    : $"anthropic_call_{fallbackIndex++}";
                var input = block["input"] is JsonObject inputObj
                    ? inputObj.DeepClone().AsObject()
                    : new JsonObject();
                toolCalls.Add(new LlmToolCall(id, toolName, input));
            }
        }

        var combinedText = textParts.Count > 0 ? string.Join("\n", textParts) : null;
        return new LlmResponse(combinedText, toolCalls, finishReason) { InputTokens = LlmResponse.InputTokensOf(root["usage"] as JsonObject) };
    }
}
