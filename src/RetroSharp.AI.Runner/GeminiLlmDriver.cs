namespace RetroSharp.AI.Runner;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Google Generative Language API (Gemini) HTTP/JSON driver supporting system instructions,
/// multi-turn contents, and function declarations with recursive schema sanitization.
/// </summary>
public sealed class GeminiLlmDriver : ILlmDriver
{
    public const string DefaultBaseUrl = "https://generativelanguage.googleapis.com";
    public const string DefaultModel = "gemini-2.5-flash";

    private readonly HttpClient httpClient;
    private readonly string apiKey;
    private readonly string endpointUrl;

    public GeminiLlmDriver(
        HttpClient httpClient,
        string apiKey,
        string model = DefaultModel,
        string baseUrl = DefaultBaseUrl)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new RunnerConfigurationException("Gemini provider requires an API key (set GEMINI_API_KEY or pass --api-key).");
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new RunnerConfigurationException("Gemini model name cannot be empty.");
        }

        LlmHttpHelper.ValidateBaseUrl(baseUrl, "gemini");
        this.httpClient = httpClient;
        this.apiKey = apiKey.Trim();
        Model = model.Trim();

        var trimmedBase = baseUrl.Trim().TrimEnd('/');
        var prefix = trimmedBase.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase)
            ? trimmedBase
            : $"{trimmedBase}/v1beta";
        endpointUrl = $"{prefix}/models/{Uri.EscapeDataString(Model)}:generateContent";
    }

    public string ProviderName => "gemini";

    public string Model { get; }

    public bool SeesPictures { get; init; } = true;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payload = BuildRequestPayload(request);
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["x-goog-api-key"] = apiKey,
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

    private static JsonObject BuildRequestPayload(LlmRequest request)
    {
        var payload = new JsonObject();

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            payload["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = request.SystemPrompt }),
            };
        }

        var contents = new JsonArray();
        foreach (var message in request.Messages)
        {
            switch (message.Role)
            {
                case LlmMessageRole.User:
                    // A wake's pictures follow its text.
                    AppendParts(contents, "user", [new JsonObject { ["text"] = message.Text ?? string.Empty }, .. message.Pictures.Select(InlineData)]);
                    break;

                case LlmMessageRole.Assistant:
                    var modelParts = new List<JsonObject>();
                    if (!string.IsNullOrEmpty(message.Text))
                    {
                        modelParts.Add(new JsonObject { ["text"] = message.Text });
                    }

                    if (message.ToolCalls is not null)
                    {
                        foreach (var call in message.ToolCalls)
                        {
                            modelParts.Add(new JsonObject
                            {
                                ["functionCall"] = new JsonObject
                                {
                                    ["name"] = call.Name,
                                    ["args"] = call.Arguments.DeepClone(),
                                },
                            });
                        }
                    }

                    if (modelParts.Count > 0)
                    {
                        AppendParts(contents, "model", modelParts);
                    }

                    break;

                case LlmMessageRole.Tool:
                    if (message.ToolResults is { Count: > 0 })
                    {
                        var responseParts = new List<JsonObject>(message.ToolResults.Count);
                        foreach (var result in message.ToolResults)
                        {
                            responseParts.Add(new JsonObject
                            {
                                ["functionResponse"] = new JsonObject
                                {
                                    ["name"] = result.ToolName,
                                    ["response"] = result.Result.DeepClone(),
                                },
                            });
                        }

                        // A functionResponse takes JSON: the pictures follow in the same user content, each after the call
                        // it came from.
                        foreach (var result in message.ToolResults.Where(result => result.Pictures.Count > 0))
                        {
                            responseParts.Add(new JsonObject { ["text"] = LlmHttpHelper.PicturesOf(result) });
                            responseParts.AddRange(result.Pictures.Select(InlineData));
                        }

                        AppendParts(contents, "user", responseParts);
                    }

                    break;
            }
        }

        payload["contents"] = contents;

        if (request.Tools.Count > 0)
        {
            var declarations = new JsonArray();
            foreach (var tool in request.Tools)
            {
                declarations.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = SanitizeSchemaForGemini(tool.InputSchema),
                });
            }

            payload["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = declarations,
            });
        }

        var generationConfig = new JsonObject
        {
            ["maxOutputTokens"] = request.MaxOutputTokens,
        };
        if (request.Temperature is { } temp)
        {
            generationConfig["temperature"] = temp;
        }

        payload["generationConfig"] = generationConfig;
        return payload;
    }

    // A picture as a part of a user content: inline data, base64.
    private static JsonObject InlineData(LlmPicture picture) => new()
    {
        ["inlineData"] = new JsonObject { ["mimeType"] = picture.MediaType, ["data"] = Convert.ToBase64String(picture.Data) },
    };

    private static void AppendParts(JsonArray contents, string role, IReadOnlyList<JsonObject> parts)
    {
        if (contents.Count > 0
            && contents[^1] is JsonObject previous
            && string.Equals(previous["role"]?.GetValue<string>(), role, StringComparison.Ordinal)
            && previous["parts"] is JsonArray existingParts)
        {
            foreach (var part in parts)
            {
                existingParts.Add(part);
            }

            return;
        }

        var partsArray = new JsonArray();
        foreach (var part in parts)
        {
            partsArray.Add(part);
        }

        contents.Add(new JsonObject
        {
            ["role"] = role,
            ["parts"] = partsArray,
        });
    }

    private static JsonNode SanitizeSchemaForGemini(JsonNode schema)
    {
        if (schema is JsonObject obj)
        {
            var cleaned = new JsonObject();
            foreach (var kv in obj)
            {
                if (string.Equals(kv.Key, "additionalProperties", StringComparison.Ordinal))
                {
                    continue;
                }

                cleaned[kv.Key] = kv.Value is null ? null : SanitizeSchemaForGemini(kv.Value);
            }

            return cleaned;
        }

        if (schema is JsonArray arr)
        {
            var cleaned = new JsonArray();
            foreach (var item in arr)
            {
                cleaned.Add(item is null ? null : SanitizeSchemaForGemini(item));
            }

            return cleaned;
        }

        return schema.DeepClone();
    }

    private static LlmResponse ParseResponse(JsonObject root)
    {
        if (root["candidates"] is not JsonArray candidates || candidates.Count == 0 || candidates[0] is not JsonObject first)
        {
            throw new LlmDriverException(LlmFailureKind.InvalidResponse, "Gemini response contained no candidates.");
        }

        var finishReason = first["finishReason"]?.GetValueKind() == JsonValueKind.String
            ? first["finishReason"]!.GetValue<string>()
            : null;

        var textParts = new List<string>();
        var toolCalls = new List<LlmToolCall>();

        if (first["content"] is JsonObject content && content["parts"] is JsonArray parts)
        {
            var callIndex = 0;
            foreach (var node in parts)
            {
                if (node is not JsonObject part)
                {
                    continue;
                }

                if (part["text"] is JsonValue textVal && textVal.TryGetValue<string>(out var text))
                {
                    textParts.Add(text);
                }

                if (part["functionCall"] is JsonObject callObj
                    && callObj["name"] is JsonValue nameVal
                    && nameVal.TryGetValue<string>(out var fnName)
                    && !string.IsNullOrWhiteSpace(fnName))
                {
                    var args = callObj["args"] is JsonObject argsObj
                        ? argsObj.DeepClone().AsObject()
                        : new JsonObject();
                    toolCalls.Add(new LlmToolCall($"gemini_call_{callIndex++}", fnName, args));
                }
            }
        }

        var combinedText = textParts.Count > 0 ? string.Join("\n", textParts) : null;
        return new LlmResponse(combinedText, toolCalls, finishReason);
    }
}
