namespace RetroSharp.AI.Runner;

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// A model call as one run of Claude Code (<c>claude -p</c>) on the player's own sign-in: their Claude subscription, or
/// the token <c>claude setup-token</c> prints in <c>CLAUDE_CODE_OAUTH_TOKEN</c>. The run loads none of the player's
/// settings (<c>CLAUDE.md</c>, hooks, plugins, permissions), MCP servers or built-in tools, and the runner's system prompt
/// replaces Claude Code's; the prompt is a stream-json user message, which carries its pictures, and the answer is the
/// <c>result</c> line's <c>structured_output</c>. It runs at low effort, with no thinking, as
/// the API drivers do: on Emberwick AI, thinking took a talk's reply from 3.9-4.3 s to 6.4-9.5 s. Each call starts the
/// next call's process, which waits for its prompt on stdin; disposing the driver ends it, and a process whose stdin
/// closes with no prompt, as when the runner is killed, ends by itself.
/// </summary>
public sealed class ClaudeCodeLlmDriver(string command = ClaudeCodeLlmDriver.DefaultCommand, string model = ClaudeCodeLlmDriver.DefaultModel)
    : CodingAgentLlmDriver(command), IDisposable
{
    public const string DefaultCommand = "claude";

    /// <summary>Claude Code's alias of its current Sonnet model, which kept Lyra's rules where Haiku did not (#4404).</summary>
    public const string DefaultModel = "sonnet";

    public override string ProviderName => "claude-code";

    public override string Model { get; } = model;

    /// <summary>The API credentials Claude Code takes over the subscription's login and its <c>CLAUDE_CODE_OAUTH_TOKEN</c>.</summary>
    protected override IReadOnlyList<string> Withheld { get; } = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"];

    // The process started for the next call, waiting for its prompt, or null.
    private Started? ahead;

    /// <summary>Ends the process started ahead of the next call and deletes its directory.</summary>
    public void Dispose() => Interlocked.Exchange(ref ahead, null)?.Dispose();

    protected override async Task<(JsonObject Answer, string? FinishReason, int? InputTokens)> AnswerAsync(
        LlmRequest request,
        string systemPrompt,
        JsonObject schema,
        Prompt prompt,
        CancellationToken cancellationToken)
    {
        // The prompt is one user message on stdin (stream-json), which takes pictures: the conversation's text, then each
        // picture after the line that gives its number. The run's output is a JSON line per event, the last its result.
        var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt.Text });
        foreach (var (picture, number) in prompt.Pictures.Select((picture, index) => (picture, index + 1)))
        {
            content.Add(new JsonObject { ["type"] = "text", ["text"] = $"Picture {number}:" });
            content.Add(AnthropicLlmDriver.ImageBlock(picture));
        }

        var message = new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
        }.ToJsonString() + "\n";

        for (var attempt = 1; ; attempt++)
        {
            var (run, startedAhead) = Take(systemPrompt, schema, request.MaxOutputTokens);
            using (run)
            {
                // Claude Code takes about 1.8 s to start on a Raspberry Pi before it reads its prompt (#4735): the next
                // call's process starts now, beside this one, and waits for that call's prompt.
                Keep(Launch(systemPrompt, schema, request.MaxOutputTokens));
                try
                {
                    return Answer(await run.Process.RunAsync(message, cancellationToken).ConfigureAwait(false));
                }
                catch (LlmDriverException ex) when (startedAhead && attempt == 1 && ex.FailureKind is LlmFailureKind.CliError or LlmFailureKind.NotSignedIn)
                {
                    // A process that waited for its prompt can fail once it gets it, its credential or connection gone
                    // stale in the wait: the call runs again, once, on the process it just started, so a failure that is
                    // not the wait's, such as a usage limit, costs one run more. A process the call started itself would
                    // fail again the same way, and an invalid answer is the model's.
                }
            }
        }
    }

    // The process started ahead when it runs with what this call needs, or else a new one. A process reads its system
    // prompt, which holds each tool and so the answer's schema, and its output cap when it starts: one started for others
    // would answer by stale ones.
    private (Started Process, bool StartedAhead) Take(string systemPrompt, JsonObject schema, int maxOutputTokens)
    {
        if (Interlocked.Exchange(ref ahead, null) is { } started)
        {
            if (started.SystemPrompt == systemPrompt && started.MaxOutputTokens == maxOutputTokens)
            {
                return (started, true);
            }

            started.Dispose();
        }

        return (Launch(systemPrompt, schema, maxOutputTokens), false);
    }

    // Keeps a process for the next call, ending the one kept before.
    private void Keep(Started next) => Interlocked.Exchange(ref ahead, next)?.Dispose();

    // Starts Claude Code in a new directory that holds the system prompt.
    private Started Launch(string systemPrompt, JsonObject schema, int maxOutputTokens)
    {
        var directory = CreateWorkingDirectory(systemPrompt);
        try
        {
            var process = Start(
                [
                    "-p",
                    "--model", Model,
                    "--effort", "low",
                    "--input-format", "stream-json",
                    "--output-format", "stream-json",
                    "--verbose",
                    "--json-schema", schema.ToJsonString(),
                    "--system-prompt-file", Path.Combine(directory, SystemPromptFile),
                    "--setting-sources", string.Empty,
                    "--strict-mcp-config",
                    "--tools", string.Empty,
                    "--no-session-persistence",
                ],
                directory,
                new Dictionary<string, string>
                {
                    ["CLAUDE_CODE_MAX_OUTPUT_TOKENS"] = maxOutputTokens.ToString(CultureInfo.InvariantCulture),
                });
            return new Started(directory, systemPrompt, maxOutputTokens, process);
        }
        catch (LlmDriverException)
        {
            DeleteWorkingDirectory(directory);
            throw;
        }
    }

    // The answer of a run that ended, or why there is none.
    private static (JsonObject Answer, string? FinishReason, int? InputTokens) Answer(CliRun run)
    {
        var result = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Event)
            .LastOrDefault(item => Text(item?["type"]) == "result");

        if (result?["is_error"] is JsonValue isError && isError.TryGetValue<bool>(out var failed) && failed)
        {
            var reason = Text(result["result"]) ?? Tail(run.Error);
            throw Text(result["api_error"]) == "no_credential"
                ? new LlmDriverException(
                    LlmFailureKind.NotSignedIn,
                    $"Claude Code is not signed in ({reason}): sign in with `claude`, or set CLAUDE_CODE_OAUTH_TOKEN to the token `claude setup-token` prints.")
                : new LlmDriverException(LlmFailureKind.CliError, $"Claude Code failed: {reason}");
        }

        if (run.ExitCode != 0 || result is null)
        {
            throw new LlmDriverException(
                LlmFailureKind.CliError,
                $"Claude Code ended with exit code {run.ExitCode}: {Tail(run.Error.Length > 0 ? run.Error : run.Output)}");
        }

        return result["structured_output"] is JsonObject answer
            ? (answer, Text(result["stop_reason"]), LlmResponse.InputTokensOf(result["usage"] as JsonObject))
            : throw new LlmDriverException(LlmFailureKind.InvalidResponse, $"Claude Code answered no structured output: {Tail(Text(result["result"]) ?? run.Output)}");
    }

    // A line of the run's output as a JSON object, or null for any other line.
    private static JsonObject? Event(string line)
    {
        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A process of Claude Code started in a directory of its own, with the system prompt that directory holds and the
    // output cap it was started with. Disposing it ends the process and deletes the directory.
    private sealed record Started(string Directory, string SystemPrompt, int MaxOutputTokens, CliProcess Process) : IDisposable
    {
        public void Dispose()
        {
            Process.Dispose();
            DeleteWorkingDirectory(Directory);
        }
    }
}
