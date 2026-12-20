namespace RetroSharp.AI.Runner;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// A model call as one run of Codex (<c>codex exec</c>) on the player's ChatGPT subscription. Codex reads its login, and
/// also the player's global <c>AGENTS.md</c>, skills, plugins and memories, from its home (<c>CODEX_HOME</c>), so the
/// runner's Codex has a home of its own, <paramref name="home"/>, which the player signs in to once. Each call checks
/// the sign-in first (<c>codex login status</c>); the runner's system prompt replaces Codex's instructions, its built-in
/// tools are off, the prompt's pictures are files attached with <c>--image</c>, and the answer is the run's last agent message,
/// constrained to the answer's schema.
/// </summary>
public sealed class CodexLlmDriver(string command = CodexLlmDriver.DefaultCommand, string? model = null, string? home = null)
    : CodingAgentLlmDriver(command)
{
    public const string DefaultCommand = "codex";

    private const string SchemaFile = "answer-schema.json";

    // Codex's built-in tools and features that add to every call's prompt: the runner's model only answers.
    private static readonly string[] FeaturesOff =
    [
        "shell_tool", "unified_exec", "view_image", "apps", "plugins", "multi_agent", "image_generation", "browser_use",
        "computer_use", "goals", "tool_suggest", "skill_search", "sleep_tool", "in_app_browser",
    ];

    /// <summary>The runner's own Codex home: <c>retrosharp-ai-runner/codex</c> in the user's application data.</summary>
    public static string DefaultHome =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "retrosharp-ai-runner", "codex");

    public override string ProviderName => "codex";

    /// <summary>The model the runner asks for, or <c>default</c> for the one Codex picks for the player's plan.</summary>
    public override string Model { get; } = model ?? "default";

    /// <summary>The Codex home the runner's Codex reads its login from, and nothing of the player's.</summary>
    public string Home { get; } = home ?? DefaultHome;

    /// <summary>The API keys <c>codex exec</c> takes over the ChatGPT login.</summary>
    protected override IReadOnlyList<string> Withheld { get; } = ["CODEX_API_KEY", "OPENAI_API_KEY"];

    protected override async Task<(JsonObject Answer, string? FinishReason, int? InputTokens)> AnswerAsync(
        LlmRequest request,
        string systemPrompt,
        JsonObject schema,
        Prompt prompt,
        CancellationToken cancellationToken)
    {
        var workingDirectory = CreateWorkingDirectory(systemPrompt);
        try
        {
            return await AnswerInAsync(workingDirectory, schema, prompt, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DeleteWorkingDirectory(workingDirectory);
        }
    }

    // The call run in its working directory, which holds the system prompt.
    private async Task<(JsonObject Answer, string? FinishReason, int? InputTokens)> AnswerInAsync(
        string workingDirectory,
        JsonObject schema,
        Prompt prompt,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Home);
        var environment = new Dictionary<string, string> { ["CODEX_HOME"] = Home };
        var status = await RunAsync(["login", "status"], string.Empty, workingDirectory, environment, cancellationToken).ConfigureAwait(false);
        if (status.ExitCode != 0)
        {
            throw new LlmDriverException(
                LlmFailureKind.NotSignedIn,
                $"Codex is not signed in for the runner ({Tail(status.Output + status.Error)}): sign in once with `CODEX_HOME=\"{Home}\" codex login` (add --device-auth on a machine with no browser).");
        }

        var schemaPath = Path.Combine(workingDirectory, SchemaFile);
        await File.WriteAllTextAsync(schemaPath, schema.ToJsonString(), cancellationToken).ConfigureAwait(false);

        // Each picture is a file of the run's directory that --image attaches to the prompt, in the prompt's order.
        var images = new List<string>(prompt.Pictures.Count);
        foreach (var (picture, number) in prompt.Pictures.Select((picture, index) => (picture, index + 1)))
        {
            var path = Path.Combine(workingDirectory, $"picture-{number}.{picture.MediaType[(picture.MediaType.IndexOf('/') + 1)..]}");
            await File.WriteAllBytesAsync(path, picture.Data, cancellationToken).ConfigureAwait(false);
            images.AddRange(["--image", path]);
        }

        List<string> arguments =
        [
            "exec",
            .. images,
            "--json",
            "--ephemeral",
            "--skip-git-repo-check",
            "--sandbox", "read-only",
            "--cd", workingDirectory,
            "--ignore-rules",
            "--color", "never",
            "-c", $"model_instructions_file={JsonSerializer.Serialize(Path.Combine(workingDirectory, SystemPromptFile))}",
            "--output-schema", schemaPath,
            "-c", "model_reasoning_effort=\"low\"",
            "-c", "web_search=\"disabled\"",
            .. FeaturesOff.SelectMany(feature => (string[])["-c", $"features.{feature}=false"]),
        ];
        if (model is not null)
        {
            arguments.AddRange(["--model", model]);
        }

        arguments.Add("-");
        var run = await RunAsync(arguments, prompt.Text, workingDirectory, environment, cancellationToken).ConfigureAwait(false);

        // The JSONL of the run: its last agent message is the answer; a failed turn or an error says why there is none.
        string? message = null;
        string? failure = null;
        foreach (var line in run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            JsonObject? item;
            try
            {
                item = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                continue;
            }

            switch (Text(item?["type"]))
            {
                case "item.completed" when Text(item!["item"]?["type"]) == "agent_message":
                    message = Text(item["item"]!["text"]);
                    break;
                case "turn.failed":
                    failure = Text(item!["error"]?["message"]) ?? failure;
                    break;
                case "error":
                    failure = Text(item!["message"]) ?? failure;
                    break;
            }
        }

        if (message is null)
        {
            throw new LlmDriverException(
                LlmFailureKind.CliError,
                $"Codex ended with exit code {run.ExitCode} and no answer: {failure ?? Tail(run.Error)}");
        }

        try
        {
            return (JsonNode.Parse(message) as JsonObject
                ?? throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"Codex answered no JSON object: {Tail(message)}"), null, null);
        }
        catch (JsonException ex)
        {
            throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"Codex answered no JSON object: {Tail(message)}", ex);
        }
    }
}
