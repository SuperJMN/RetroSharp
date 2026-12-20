namespace RetroSharp.Cli;

/// <summary>
/// The JSON shape of a `*.retrosharp.json` project manifest, deserialized as-is by
/// <see cref="ProjectManifestReader"/>.
/// </summary>
internal sealed record RetroSharpProjectManifest
{
    public string? Target { get; init; }
    public string[]? Targets { get; init; }
    public string? Output { get; init; }
    public string? OutputPath { get; init; }
    public Dictionary<string, string>? Outputs { get; init; }
    public string[]? Sources { get; init; }
    public string[]? LibraryPaths { get; init; }
    public string[]? Libraries { get; init; }
    public Dictionary<string, string>? PackageDependencies { get; init; }
    public Dictionary<string, string>? SdkDependencies { get; init; }
    public Dictionary<string, string>? LocalOverrides { get; init; }
    public bool AllowLocalOverridesInLockedMode { get; init; }
    public string[]? PackageSources { get; init; }
    public Dictionary<string, string[]>? PackageSourceMappings { get; init; }
    public RetroSharpProjectResource[]? Resources { get; init; }
    public RetroSharpProjectImmutableData[]? ImmutableData { get; init; }
    public string? RootNamespace { get; init; }
    public string? SourceRoot { get; init; }
    public string? NamespaceMode { get; init; }

    /// <summary>The manifest as read, which locates the errors about what it declares.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public RetroSharp.Core.SourceFile File { get; init; } = null!;
}

/// <summary>A project-owned JSON artifact containing immutable byte tables.</summary>
internal sealed record RetroSharpProjectImmutableData
{
    public string? Name { get; init; }
    public string? Path { get; init; }
}

internal sealed record RetroSharpProjectResource
{
    public string? Name { get; init; }
    public string? Importer { get; init; }
    public string? Path { get; init; }
}
