namespace RetroSharp.AI.Mcp;

using RetroSharp.AI.Host;

public sealed record AIMcpResourceDescriptor(
    string Uri,
    string Name,
    string Description,
    string MimeType);

/// <summary>
/// Dynamic MCP resource and tool catalog generated from a loaded <see cref="AIManifest"/>
/// with optional single-actor <c>--role</c> filtering. Tool naming and JSON schemas are delegated to
/// <see cref="AIToolCatalog"/> in <c>RetroSharp.AI.Host</c>.
/// </summary>
public sealed class AIMcpCatalog
{
    private readonly AIToolCatalog toolCatalog;
    private readonly IReadOnlyList<AIMcpResourceDescriptor> resources;

    public AIMcpCatalog(AIManifest manifest, string? roleFilter = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        toolCatalog = new AIToolCatalog(manifest, roleFilter, includeWaitEvent: true);
        resources = BuildResources(manifest);
    }

    public AIManifest Manifest => toolCatalog.Manifest;

    public AIActorDefinition? ActiveRole => toolCatalog.ActiveRole;

    public IReadOnlyList<AIMcpResourceDescriptor> Resources => resources;

    public IReadOnlyList<AIToolDescriptor> Tools => toolCatalog.Tools;

    public AIToolDescriptor? FindTool(string name) => toolCatalog.FindTool(name);

    public bool IsOtherRoleTool(string name) => toolCatalog.IsOtherRoleTool(name);

    private static IReadOnlyList<AIMcpResourceDescriptor> BuildResources(AIManifest manifest)
    {
        var list = new List<AIMcpResourceDescriptor>(4 + manifest.Resources.Count)
        {
            new(
                Uri: "game://state",
                Name: "Live Game State",
                Description: $"Live decoded state of all AI.Expose resources, connection status, and dialogue state for {manifest.RomFileName}.",
                MimeType: "application/json"),
        };

        foreach (var resource in manifest.Resources)
        {
            list.Add(new AIMcpResourceDescriptor(
                Uri: $"game://state/{resource.Name}",
                Name: $"Resource: {resource.Name}",
                Description: $"Live decoded value of exposed resource '{resource.Name}' ({resource.Storage.Type}).",
                MimeType: "application/json"));
        }

        list.Add(new AIMcpResourceDescriptor(
            Uri: "game://world",
            Name: "Tiled World Maps",
            Description: "Parsed Tiled .tmj maps, dimensions, doors, triggers, and object properties.",
            MimeType: "application/json"));

        list.Add(new AIMcpResourceDescriptor(
            Uri: "game://prompts",
            Name: "Cartridge Prompts",
            Description: "Author-supplied lore, rules, and persona descriptions from AI.Describe.",
            MimeType: "application/json"));

        list.Add(new AIMcpResourceDescriptor(
            Uri: "game://memory",
            Name: "Episodic Memory",
            Description: "Persistent episodic memory of the game being played (its notes, its lasting memories and the opinion of the player) and archived playthrough histories.",
            MimeType: "application/json"));

        return list;
    }
}
