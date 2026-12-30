namespace RetroSharp.Art;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RetroSharp.Sdk.Portable2D;

/// <summary>The answers: one JSON object, with each property and each item of its lists on a line of its own.</summary>
internal static class Json
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static void Write(TextWriter output, object answer)
    {
        var properties = JsonSerializer.SerializeToNode(answer, Options)!.AsObject()
            .Select(property => $"  {JsonSerializer.Serialize(property.Key, Options)}: {(property.Value is JsonArray { Count: > 0 } items && items[0] is JsonObject
                ? $"[\n{string.Join(",\n", items.Select(item => $"    {item!.ToJsonString(Options)}"))}\n  ]"
                : property.Value!.ToJsonString(Options))}");
        output.Write($"{{\n{string.Join(",\n", properties)}\n}}\n");
    }

    public static object Of(SpriteArtProblem problem) => new
    {
        problem.Rule,
        File = Path.GetFileName(problem.SourcePath),
        problem.Tag,
        problem.Frame,
        problem.Layer,
        Values = problem.Values.Length == 0 ? null : problem.Values.ToDictionary(value => JsonNamingPolicy.CamelCase.ConvertName(value.Name), value => value.Value),
        problem.Message,
    };

    public static object Canvas(AsepriteFile file) => new { file.Width, file.Height };

    /// <summary>The box in the canvas; the slice that marks it, or else the canvas. Its corner is the character's origin.</summary>
    public static object Box(AsepriteFile file) => file.Box is { } box
        ? new { X = box.OriginX, Y = box.OriginY, box.Width, box.Height, From = "slice" }
        : new { X = 0, Y = 0, file.Width, file.Height, From = "canvas" };

    public static string Color(PaletteRgb color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    /// <summary>What a command that shows colors says of a console's.</summary>
    public static string? ConsoleColors(Selection selection) => selection.Console is null
        ? null
        : "The colors are the file's. The console's are chosen with every sprite of a game: build one and look at it with retrodebug.";
}
