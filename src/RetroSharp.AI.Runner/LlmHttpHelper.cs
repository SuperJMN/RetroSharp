namespace RetroSharp.AI.Runner;

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class LlmHttpHelper
{
    /// <summary>
    /// The text that comes before a result's pictures where an API takes them in a user message, apart from the result
    /// (OpenAI's chat completions, Gemini): which call returned them.
    /// </summary>
    public static string PicturesOf(LlmToolResult result) =>
        $"{result.ToolName} ({result.CallId}) returned {(result.Pictures.Count == 1 ? "this picture" : "these pictures")}:";

    public static Uri ValidateBaseUrl(string baseUrl, string providerName)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)
            || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new RunnerConfigurationException(
                $"Invalid base URL '{baseUrl}' for provider '{providerName}'. Expected an absolute http:// or https:// URL.");
        }

        return uri;
    }

    public static async Task<JsonObject> PostJsonAsync(
        HttpClient httpClient,
        string providerName,
        string endpointUrl,
        JsonObject payload,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };

        if (headers is not null)
        {
            foreach (var header in headers)
            {
                message.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new LlmDriverException(
                LlmFailureKind.HttpError,
                $"HTTP request to '{providerName}' failed: {ex.Message}",
                ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LlmDriverException(
                LlmFailureKind.Timeout,
                $"HTTP request to '{providerName}' timed out.",
                ex);
        }

        using (response)
        {
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new LlmDriverException(
                    LlmFailureKind.HttpError,
                    $"Failed reading response body from '{providerName}': {ex.Message}",
                    ex,
                    (int)response.StatusCode);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new LlmDriverException(
                    LlmFailureKind.Timeout,
                    $"Timed out reading response body from '{providerName}'.",
                    ex,
                    (int)response.StatusCode);
            }

            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                var preview = body.Length > 300 ? body[..300] + "..." : body;
                throw new LlmDriverException(
                    LlmFailureKind.HttpError,
                    $"Provider '{providerName}' returned HTTP {status} ({response.ReasonPhrase}): {preview}",
                    statusCode: status);
            }

            JsonNode? parsed;
            try
            {
                parsed = JsonNode.Parse(body);
            }
            catch (JsonException ex)
            {
                throw new LlmDriverException(
                    LlmFailureKind.InvalidResponse,
                    $"Provider '{providerName}' returned malformed JSON: {ex.Message}",
                    ex);
            }

            if (parsed is not JsonObject root)
            {
                throw new LlmDriverException(
                    LlmFailureKind.InvalidResponse,
                    $"Provider '{providerName}' returned a non-object JSON payload.");
            }

            return root;
        }
    }
}
