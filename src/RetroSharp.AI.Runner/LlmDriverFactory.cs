namespace RetroSharp.AI.Runner;


public static class LlmDriverFactory
{
    public static ILlmDriver Create(
        RunnerCliOptions options,
        HttpClient httpClient,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(httpClient);

        var readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;

        // Ollama's default model, llama3.2, takes no pictures; every other provider's default does. --pictures says it for
        // another model: the runner never guesses it from a model's name.
        var sees = options.Pictures ?? options.Provider != LlmProviderKind.Ollama;
        return options.Provider switch
        {
            LlmProviderKind.Gemini => new GeminiLlmDriver(
                httpClient,
                apiKey: ResolveApiKey(options.ApiKey, "GEMINI_API_KEY", readEnv)
                    ?? throw new RunnerConfigurationException("Missing GEMINI_API_KEY environment variable (or --api-key) for --provider gemini."),
                model: string.IsNullOrWhiteSpace(options.Model) ? GeminiLlmDriver.DefaultModel : options.Model,
                baseUrl: string.IsNullOrWhiteSpace(options.BaseUrl) ? GeminiLlmDriver.DefaultBaseUrl : options.BaseUrl) { SeesPictures = sees },

            LlmProviderKind.Anthropic => new AnthropicLlmDriver(
                httpClient,
                apiKey: ResolveApiKey(options.ApiKey, "ANTHROPIC_API_KEY", readEnv)
                    ?? throw new RunnerConfigurationException("Missing ANTHROPIC_API_KEY environment variable (or --api-key) for --provider anthropic."),
                model: string.IsNullOrWhiteSpace(options.Model) ? AnthropicLlmDriver.DefaultModel : options.Model,
                baseUrl: string.IsNullOrWhiteSpace(options.BaseUrl) ? AnthropicLlmDriver.DefaultBaseUrl : options.BaseUrl) { SeesPictures = sees },

            LlmProviderKind.OpenAI => CreateOpenAIDriver(options, httpClient, readEnv, sees),

            LlmProviderKind.Ollama => new OpenAICompatibleLlmDriver(
                httpClient,
                providerName: "ollama",
                model: string.IsNullOrWhiteSpace(options.Model) ? OpenAICompatibleLlmDriver.DefaultOllamaModel : options.Model,
                baseUrl: string.IsNullOrWhiteSpace(options.BaseUrl) ? OpenAICompatibleLlmDriver.DefaultOllamaBaseUrl : options.BaseUrl,
                apiKey: string.IsNullOrWhiteSpace(options.ApiKey) ? null : options.ApiKey.Trim()) { SeesPictures = sees },

            LlmProviderKind.ClaudeCode => new ClaudeCodeLlmDriver(model: CliOnly(options, "claude-code").Model ?? ClaudeCodeLlmDriver.DefaultModel) { SeesPictures = sees },

            LlmProviderKind.Codex => new CodexLlmDriver(model: CliOnly(options, "codex").Model) { SeesPictures = sees },

            _ => throw new RunnerConfigurationException($"Unsupported LLM provider '{options.Provider}'."),
        };
    }

    private static OpenAICompatibleLlmDriver CreateOpenAIDriver(
        RunnerCliOptions options,
        HttpClient httpClient,
        Func<string, string?> readEnv,
        bool sees)
    {
        var customBaseUrl = !string.IsNullOrWhiteSpace(options.BaseUrl);
        var baseUrl = customBaseUrl ? options.BaseUrl! : OpenAICompatibleLlmDriver.DefaultOpenAIBaseUrl;
        var model = string.IsNullOrWhiteSpace(options.Model) ? OpenAICompatibleLlmDriver.DefaultOpenAIModel : options.Model;
        var apiKey = ResolveApiKey(options.ApiKey, "OPENAI_API_KEY", readEnv);

        if (!customBaseUrl && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new RunnerConfigurationException(
                "Missing OPENAI_API_KEY environment variable (or --api-key) for --provider openai (pass --base-url for a keyless local endpoint).");
        }

        return new OpenAICompatibleLlmDriver(httpClient, "openai", model, baseUrl, apiKey) { SeesPictures = sees };
    }

    // A provider that runs the player's CLI takes no API key, URL or temperature: one given would be ignored.
    private static RunnerCliOptions CliOnly(RunnerCliOptions options, string provider)
    {
        var unused = (options.ApiKey, options.BaseUrl, options.Temperature) switch
        {
            ({ }, _, _) => "--api-key",
            (_, { }, _) => "--base-url",
            (_, _, { }) => "--temperature",
            _ => null,
        };
        return unused is null
            ? options
            : throw new RunnerConfigurationException(
                $"{unused} does not apply to --provider {provider}: it runs the CLI you signed in to with your subscription, which takes none.");
    }

    private static string? ResolveApiKey(string? explicitKey, string envVarName, Func<string, string?> readEnv)
    {
        if (!string.IsNullOrWhiteSpace(explicitKey))
        {
            return explicitKey.Trim();
        }

        var envValue = readEnv(envVarName);
        return string.IsNullOrWhiteSpace(envValue) ? null : envValue.Trim();
    }
}
