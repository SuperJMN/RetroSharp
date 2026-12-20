namespace RetroSharp.Timeline;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// One step of a timeline: <see cref="Hold"/> holds buttons for some frames, <see cref="Call"/> calls a host tool by
/// the name the MCP server and the runner give it.
/// </summary>
internal abstract record TimelineStep
{
    /// <summary>The logical buttons a step holds, as the test machines name them.</summary>
    internal static readonly IReadOnlySet<string> ButtonNames =
        new HashSet<string>(["up", "down", "left", "right", "a", "b", "start", "select"], StringComparer.Ordinal);

    internal sealed record Hold(int Frames, IReadOnlyList<string> Buttons) : TimelineStep;

    internal sealed record Call(string Tool, JsonObject Arguments) : TimelineStep;

    internal static IReadOnlyList<TimelineStep> Load(string path) => Parse(File.ReadAllText(path), path);

    internal static IReadOnlyList<TimelineStep> Parse(string json, string origin)
    {
        JsonNode? document;
        try
        {
            document = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"{origin}: {exception.Message}");
        }

        if (document is not JsonArray array)
        {
            throw new InvalidDataException($"{origin}: the timeline is a JSON array of steps.");
        }

        return [.. array.Select((node, index) => Step(node, $"{origin}: step {index + 1}"))];
    }

    private static TimelineStep Step(JsonNode? node, string where)
    {
        if (node is not JsonObject step)
        {
            throw new InvalidDataException($"{where} is not an object.");
        }

        if (step["call"] is { } call)
        {
            if (step.Count > 2 || (step.Count == 2 && !step.ContainsKey("arguments")))
            {
                throw new InvalidDataException($"{where}: a call step has only \"call\" and \"arguments\".");
            }

            return new Call(
                call.GetValueKind() == JsonValueKind.String ? call.GetValue<string>() : throw new InvalidDataException($"{where}: \"call\" names a tool."),
                step["arguments"] switch
                {
                    null => [],
                    JsonObject arguments => (JsonObject)arguments.DeepClone(),
                    _ => throw new InvalidDataException($"{where}: \"arguments\" is an object."),
                });
        }

        if (step.Any(property => property.Key is not ("frames" or "buttons")))
        {
            throw new InvalidDataException($"{where}: a step holds \"frames\" and \"buttons\", or makes a \"call\".");
        }

        var frames = step["frames"] is JsonValue value && value.TryGetValue<int>(out var count) && count > 0
            ? count
            : throw new InvalidDataException($"{where}: \"frames\" is a positive number.");
        var buttons = step["buttons"] switch
        {
            null => [],
            JsonArray names => names.Select(name => name?.GetValueKind() == JsonValueKind.String ? name.GetValue<string>() : "").ToArray(),
            _ => throw new InvalidDataException($"{where}: \"buttons\" is an array of button names."),
        };
        var unknown = buttons.Where(button => !ButtonNames.Contains(button)).ToArray();
        if (unknown.Length != 0)
        {
            throw new InvalidDataException($"{where}: unknown buttons {string.Join(", ", unknown.Select(button => $"'{button}'"))}; use {string.Join(", ", ButtonNames)}.");
        }

        return new Hold(frames, buttons);
    }
}
