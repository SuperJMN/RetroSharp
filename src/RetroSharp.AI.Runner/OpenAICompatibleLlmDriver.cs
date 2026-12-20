namespace RetroSharp.AI.Runner;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// OpenAI Chat Completions HTTP/JSON driver covering OpenAI, OpenRouter, vLLM, LM Studio,
/// and Ollama's OpenAI-compatible <c>/v1/chat/completions</c> endpoint.
/// </summary>
public sealed class OpenAICompatibleLlmDriver : ILlmDriver
{
    public const string DefaultOpenAIBaseUrl = "https://api.openai.com/v1";
    public const string DefaultOpenAIModel = "gpt-4o-mini";
    public const string DefaultOllamaBaseUrl = "http://127.0.0.1:11434/v1";
    public const string DefaultOllamaModel = "llama3.2";

    private readonly HttpClient httpClient;
    private readonly string? apiKey;
    private readonly string endpointUrl;

    public OpenAICompatibleLlmDriver(
        HttpClient httpClient,
        string providerName,
        string model,
        string baseUrl,
        string? apiKey = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        if (string.IsNullOrWhiteSpace(providerName))
        {
            throw new RunnerConfigurationException("Provider name cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new RunnerConfigurationException($"Model name for provider '{providerName}' cannot be empty.");
        }

        LlmHttpHelper.ValidateBaseUrl(baseUrl, providerName);
        this.httpClient = httpClient;
        ProviderName = providerName.Trim();
        Model = model.Trim();
        this.apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();

        var trimmedBase = baseUrl.Trim().TrimEnd('/');
        endpointUrl = trimmedBase.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? trimmedBase
            : $"{trimmedBase}/chat/completions";
    }

    public string ProviderName { get; }

    public string Model { get; }

    public bool SeesPictures { get; init; } = true;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payload = BuildRequestPayload(request);
        Dictionary<string, string>? headers = null;
        if (apiKey is not null)
        {
            headers = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Authorization"] = $"Bearer {apiKey}",
            };
        }

        var root = await LlmHttpHelper.PostJsonAsync(
            httpClient,
            ProviderName,
            endpointUrl,
            payload,
            headers,
            cancellationToken).ConfigureAwait(false);

        return ParseResponse(root);
    }

    // A picture as a part of a user message's content: an image_url data URL.
    private static JsonNode ImagePart(LlmPicture picture) => new JsonObject
    {
        ["type"] = "image_url",
        ["image_url"] = new JsonObject { ["url"] = $"data:{picture.MediaType};base64,{Convert.ToBase64String(picture.Data)}" },
    };

    private JsonObject BuildRequestPayload(LlmRequest request)
    {
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = request.SystemPrompt,
            });
        }

        foreach (var message in request.Messages)
        {
            switch (message.Role)
            {
                case LlmMessageRole.User:
                    // A wake's pictures follow its text, as parts of its content.
                    messages.Add(new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = message.Pictures.Count == 0
                            ? message.Text ?? string.Empty
                            : new JsonArray([
                                new JsonObject { ["type"] = "text", ["text"] = message.Text ?? string.Empty },
                                .. message.Pictures.Select(ImagePart)]),
                    });
                    break;

                case LlmMessageRole.Assistant:
                    var assistant = new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = message.Text,
                    };

                    if (message.ToolCalls is { Count: > 0 })
                    {
                        var callsArray = new JsonArray();
                        foreach (var call in message.ToolCalls)
                        {
                            callsArray.Add(new JsonObject
                            {
                                ["id"] = call.Id,
                                ["type"] = "function",
                                ["function"] = new JsonObject
                                {
                                    ["name"] = call.Name,
                                    ["arguments"] = call.Arguments.ToJsonString(),
                                },
                            });
                        }

                        assistant["tool_calls"] = callsArray;
                    }

                    messages.Add(assistant);
                    break;

                case LlmMessageRole.Tool:
                    if (message.ToolResults is not null)
                    {
                        foreach (var result in message.ToolResults)
                        {
                            messages.Add(new JsonObject
                            {
                                ["role"] = "tool",
                                ["tool_call_id"] = result.CallId,
                                ["content"] = result.Result.ToJsonString(),
                            });
                        }

                        // A tool message takes text: the pictures follow in a user message, each after the call it came from.
                        var pictured = message.ToolResults.Where(result => result.Pictures.Count > 0).ToList();
                        if (pictured.Count > 0)
                        {
                            messages.Add(new JsonObject
                            {
                                ["role"] = "user",
                                ["content"] = new JsonArray([.. pictured.SelectMany(result => (IEnumerable<JsonNode>)[
                                    new JsonObject { ["type"] = "text", ["text"] = LlmHttpHelper.PicturesOf(result) },
                                    .. result.Pictures.Select(ImagePart)])]),
                            });
                        }
                    }

                    break;
            }
        }

        var payload = new JsonObject
        {
            ["model"] = Model,
            ["max_tokens"] = request.MaxOutputTokens,
            ["messages"] = messages,
        };

        if (request.Temperature is { } temp)
        {
            payload["temperature"] = temp;
        }

        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
            {
                tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = tool.InputSchema.DeepClone(),
                    },
                });
            }

            payload["tools"] = tools;
            payload["tool_choice"] = "auto";
        }

        return payload;
    }

    private LlmResponse ParseResponse(JsonObject root)
    {
        if (root["choices"] is not JsonArray choices || choices.Count == 0 || choices[0] is not JsonObject first)
        {
            throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"Provider '{ProviderName}' response contained no choices.");
        }

        var finishReason = first["finish_reason"]?.GetValueKind() == JsonValueKind.String
            ? first["finish_reason"]!.GetValue<string>()
            : null;

        if (first["message"] is not JsonObject message)
        {
            throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"Provider '{ProviderName}' choice contained no message.");
        }

        var text = message["content"] is JsonValue textVal && textVal.TryGetValue<string>(out var contentText)
            ? contentText
            : null;

        var toolCalls = new List<LlmToolCall>();
        if (message["tool_calls"] is JsonArray calls)
        {
            var index = 0;
            foreach (var node in calls)
            {
                if (node is not JsonObject callObj || callObj["function"] is not JsonObject fnObj)
                {
                    continue;
                }

                if (fnObj["name"] is not JsonValue nameVal || !nameVal.TryGetValue<string>(out var fnName) || string.IsNullOrWhiteSpace(fnName))
                {
                    continue;
                }

                var id = callObj["id"] is JsonValue idVal && idVal.TryGetValue<string>(out var parsedId) && !string.IsNullOrWhiteSpace(parsedId)
                    ? parsedId
                    : $"openai_call_{index++}";

                var arguments = ParseArguments(fnObj["arguments"], fnName);
                toolCalls.Add(new LlmToolCall(id, fnName, arguments));
            }
        }

        return new LlmResponse(text, toolCalls, finishReason);
    }

    private JsonObject ParseArguments(JsonNode? node, string toolName)
    {
        if (node is null)
        {
            return new JsonObject();
        }

        if (node is JsonObject obj)
        {
            return obj.DeepClone().AsObject();
        }

        if (node is JsonValue val && val.TryGetValue<string>(out var rawJson))
        {
            if (string.IsNullOrWhiteSpace(rawJson))
            {
                return new JsonObject();
            }

            try
            {
                var parsed = JsonNode.Parse(rawJson);
                if (parsed is JsonObject parsedObj)
                {
                    return parsedObj;
                }
            }
            catch (JsonException ex)
            {
                throw new LlmDriverException(
                    LlmFailureKind.InvalidResponse,
                    $"Provider '{ProviderName}' returned invalid JSON arguments for tool '{toolName}': {ex.Message}",
                    ex);
            }

            throw new LlmDriverException(
                LlmFailureKind.InvalidResponse,
                $"Provider '{ProviderName}' returned non-object JSON arguments for tool '{toolName}'.");
        }

        throw new LlmDriverException(
            LlmFailureKind.InvalidResponse,
            $"Provider '{ProviderName}' returned unsupported arguments format for tool '{toolName}'.");
    }
}
