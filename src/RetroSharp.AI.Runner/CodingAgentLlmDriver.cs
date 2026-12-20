namespace RetroSharp.AI.Runner;

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>
/// A model call made as one non-interactive run of the player's own coding-agent CLI, signed in with the player's
/// subscription: the request's system prompt, with each tool's name, description and input schema, replaces the CLI's own;
/// the conversation is its prompt, with the pictures its results returned, numbered in it; and the answer is the CLI's
/// structured output against one schema,
/// <c>{ "text": string, "calls": [ { "name": string, "arguments": string } ] }</c>, each call's arguments its JSON object
/// written as a string. Each run has an empty working directory of its own, deleted after it, and a cancelled call ends
/// the CLI's process tree. Disposing the driver ends what it keeps between calls.
/// </summary>
public abstract class CodingAgentLlmDriver(string command) : ILlmDriver
{
    /// <summary>The file of the run's working directory that holds its system prompt.</summary>
    protected const string SystemPromptFile = "system-prompt.md";

    private const int ErrorTailLength = 600;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public abstract string ProviderName { get; }

    public abstract string Model { get; }

    public bool SeesPictures { get; init; } = true;

    /// <summary>The CLI's executable, a name on <c>PATH</c> or a path.</summary>
    protected string Command { get; } = command;

    /// <summary>
    /// The variables of the runner's environment that its runs do not get: an API key the CLI would take over the
    /// player's subscription, billing each token to it.
    /// </summary>
    protected abstract IReadOnlyList<string> Withheld { get; }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (answer, finishReason, inputTokens) = await AnswerAsync(request, BuildSystemPrompt(request), BuildAnswerSchema(request.Tools), BuildPrompt(request.Messages), cancellationToken).ConfigureAwait(false);
        return ParseAnswer(answer, finishReason) with { InputTokens = inputTokens };
    }

    /// <summary>
    /// Runs the CLI with <paramref name="systemPrompt"/> in place of its own and <paramref name="prompt"/> and its pictures,
    /// and returns its structured answer against <paramref name="schema"/> and its finish reason and the input tokens the
    /// CLI reports for the run (null when it reports none), or fails as an <see cref="LlmDriverException"/>.
    /// </summary>
    protected abstract Task<(JsonObject Answer, string? FinishReason, int? InputTokens)> AnswerAsync(
        LlmRequest request,
        string systemPrompt,
        JsonObject schema,
        Prompt prompt,
        CancellationToken cancellationToken);

    /// <summary>A new empty directory for a run, holding <paramref name="systemPrompt"/> as its <see cref="SystemPromptFile"/>.</summary>
    protected static string CreateWorkingDirectory(string systemPrompt)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-ai-runner-").FullName;
        File.WriteAllText(Path.Combine(directory, SystemPromptFile), systemPrompt, Utf8NoBom);
        return directory;
    }

    /// <summary>Deletes a run's directory, leaving what cannot be deleted.</summary>
    protected static void DeleteWorkingDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Starts <see cref="Command"/> with <paramref name="arguments"/> in <paramref name="workingDirectory"/>, waiting for
    /// its input. The runner's environment is the run's, with <paramref name="environment"/> set over it and the variables
    /// of <see cref="Withheld"/> left out. A command that cannot start fails as <see cref="LlmFailureKind.CliError"/>.
    /// </summary>
    protected CliProcess Start(IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        var info = new ProcessStartInfo(Command)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var name in Withheld)
        {
            info.Environment.Remove(name);
        }

        foreach (var (name, value) in environment)
        {
            info.Environment[name] = value;
        }

        try
        {
            return new CliProcess(Process.Start(info) ?? throw new LlmDriverException(LlmFailureKind.CliError, $"Could not start '{Command}'."));
        }
        catch (Win32Exception ex)
        {
            throw new LlmDriverException(LlmFailureKind.CliError, $"Could not start '{Command}' ({ex.Message}): is it installed and on PATH?", ex);
        }
    }

    /// <summary>
    /// Starts <see cref="Command"/> as <see cref="Start"/> does and runs it to its end with <paramref name="input"/>.
    /// </summary>
    protected async Task<CliRun> RunAsync(
        IReadOnlyList<string> arguments,
        string input,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken)
    {
        using var process = Start(arguments, workingDirectory, environment);
        return await process.RunAsync(input, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The last characters of a CLI's output, trimmed, for an error's message.</summary>
    protected static string Tail(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length > ErrorTailLength ? "..." + trimmed[^ErrorTailLength..] : trimmed;
    }

    /// <summary>A JSON string's value, or null for any other node.</summary>
    protected static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string BuildSystemPrompt(LlmRequest request)
    {
        var sb = new StringBuilder(request.SystemPrompt.TrimEnd());
        sb.AppendLine();
        sb.AppendLine();
        sb.AppendLine("## Answer format");
        sb.AppendLine("You act on the game only through your answer, a JSON object that the output schema gives:");
        sb.AppendLine("- `text`: what you say in plain words, or empty when your calls say it all.");
        sb.AppendLine("- `calls`: the tool calls to run, in order, each with the tool's `name` and its `arguments`: the JSON object its input schema accepts, written as a string, such as \"{\\\"text\\\":\\\"HI!\\\"}\".");
        sb.AppendLine("You run nothing yourself: the game runs your calls and sends you back what each returned.");
        sb.AppendLine();
        sb.AppendLine("## Tools");
        foreach (var tool in request.Tools)
        {
            sb.AppendLine($"### {tool.Name}");
            sb.AppendLine(tool.Description.Trim());
            sb.AppendLine($"Input schema: {tool.InputSchema.ToJsonString()}");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    // The conversation, oldest first: each wake of the game, each answer of the model in the answer's own shape, and the
    // results of its calls; a wake's and a result's pictures are numbered in its "pictures", in the order they are attached.
    private static Prompt BuildPrompt(IReadOnlyList<LlmMessage> messages)
    {
        var pictures = new List<LlmPicture>();
        var sb = new StringBuilder();
        sb.Append("The conversation so far, oldest first. A [game] entry is what woke you, with your recent memory; a [you] entry is your answer; a [results] entry is what the game returned for that answer's calls. Answer the last entry.");
        if (messages.Any(message => message.Pictures.Count > 0 || message.ToolResults?.Any(result => result.Pictures.Count > 0) == true))
        {
            sb.Append(" An entry's or a result's \"pictures\" are the numbers of the pictures that came with it, attached after the conversation in that order.");
        }

        JsonArray Number(IReadOnlyList<LlmPicture> attached)
        {
            var numbers = new JsonArray([.. Enumerable.Range(pictures.Count + 1, attached.Count).Select(number => (JsonNode)number)]);
            pictures.AddRange(attached);
            return numbers;
        }

        sb.AppendLine();
        foreach (var message in messages)
        {
            sb.AppendLine();
            switch (message.Role)
            {
                case LlmMessageRole.User:
                    sb.AppendLine("[game]");
                    sb.AppendLine(message.Text);
                    if (message.Pictures.Count > 0)
                    {
                        sb.AppendLine(new JsonObject { ["pictures"] = Number(message.Pictures) }.ToJsonString());
                    }

                    break;
                case LlmMessageRole.Assistant:
                    sb.AppendLine("[you]");
                    sb.AppendLine(new JsonObject
                    {
                        ["text"] = message.Text ?? string.Empty,
                        ["calls"] = new JsonArray([.. (message.ToolCalls ?? []).Select(call => (JsonNode)new JsonObject
                        {
                            ["name"] = call.Name,
                            ["arguments"] = call.Arguments.ToJsonString(),
                        })]),
                    }.ToJsonString());
                    break;
                case LlmMessageRole.Tool:
                    sb.AppendLine("[results]");
                    sb.AppendLine(new JsonArray([.. (message.ToolResults ?? []).Select(result =>
                    {
                        var entry = new JsonObject
                        {
                            ["name"] = result.ToolName,
                            ["isError"] = result.IsError,
                            ["result"] = result.Result.DeepClone(),
                        };
                        if (result.Pictures.Count > 0)
                        {
                            entry["pictures"] = Number(result.Pictures);
                        }

                        return (JsonNode)entry;
                    })]).ToJsonString());
                    break;
            }
        }

        return new Prompt(sb.ToString(), pictures);
    }

    private static JsonObject BuildAnswerSchema(IReadOnlyList<McpTool> tools) =>
        new()
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("text", "calls"),
            ["properties"] = new JsonObject
            {
                ["text"] = new JsonObject { ["type"] = "string", ["description"] = "What you say in plain words, or empty." },
                ["calls"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "The tool calls to run, in order.",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new JsonArray("name", "arguments"),
                        ["properties"] = new JsonObject
                        {
                            ["name"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. tools.Select(tool => (JsonNode)tool.Name)]) },
                            ["arguments"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The tool's arguments: the JSON object its input schema accepts, written as a string.",
                            },
                        },
                    },
                },
            },
        };

    private LlmResponse ParseAnswer(JsonObject answer, string? finishReason)
    {
        var text = Text(answer["text"]) is { } said && !string.IsNullOrWhiteSpace(said) ? said : null;
        if (answer["calls"] is not JsonArray calls)
        {
            throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"{ProviderName} answered no calls: {Tail(answer.ToJsonString())}");
        }

        var toolCalls = new List<LlmToolCall>(calls.Count);
        foreach (var node in calls)
        {
            if (node is not JsonObject call || Text(call["name"]) is not { } name || Text(call["arguments"]) is not { } arguments)
            {
                throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"{ProviderName} answered a call without a name and arguments: {Tail(node?.ToJsonString() ?? "null")}");
            }

            JsonObject parsed;
            try
            {
                parsed = JsonNode.Parse(arguments) as JsonObject
                    ?? throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"{ProviderName} answered arguments of '{name}' that are not a JSON object: {Tail(arguments)}");
            }
            catch (System.Text.Json.JsonException ex)
            {
                throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"{ProviderName} answered arguments of '{name}' that are not JSON: {Tail(arguments)}", ex);
            }

            toolCalls.Add(new LlmToolCall($"call_{toolCalls.Count + 1}", name, parsed));
        }

        return new LlmResponse(text, toolCalls, finishReason);
    }

    /// <summary>A CLI's run that ended: its exit code, stdout and stderr.</summary>
    protected sealed record CliRun(int ExitCode, string Output, string Error);

    /// <summary>
    /// A started process of the CLI, waiting for its input; disposing it kills its process tree unless it has ended.
    /// </summary>
    protected sealed class CliProcess : IDisposable
    {
        private readonly Process process;
        private readonly Task<string> output;
        private readonly Task<string> error;

        internal CliProcess(Process process)
        {
            this.process = process;
            output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        }

        /// <summary>
        /// Writes <paramref name="input"/> to the process's stdin, closes it and returns its exit code, stdout and stderr
        /// once it ends; a cancelled run kills the process tree.
        /// </summary>
        public async Task<CliRun> RunAsync(string input, CancellationToken cancellationToken)
        {
            try
            {
                try
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // The CLI ended before it read its prompt: its exit code and output say why.
                }

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A process that has ended already is left as it is.
                process.Kill(entireProcessTree: true);
                throw;
            }

            return new CliRun(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }

        public void Dispose()
        {
            process.Kill(entireProcessTree: true);
            process.Dispose();
        }
    }

    /// <summary>
    /// The conversation as the CLI reads it: its <paramref name="Text"/>, and the <paramref name="Pictures"/> its results
    /// returned, which the text numbers from 1 in this order.
    /// </summary>
    protected sealed record Prompt(string Text, IReadOnlyList<LlmPicture> Pictures);
}
