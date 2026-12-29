namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;

/// <summary>
/// A project-declared asset whose path and contents have already been resolved by the host.
/// </summary>
public sealed record SdkPluginAssetImportRequest
{
    private readonly byte[] bytes;

    public SdkPluginAssetImportRequest(
        string ResourceId,
        string AssetId,
        string DeclaredPath,
        string ResolvedPath,
        byte[] Bytes)
    {
        this.ResourceId = ResourceId;
        this.AssetId = AssetId;
        this.DeclaredPath = DeclaredPath;
        this.ResolvedPath = ResolvedPath;
        bytes = Bytes.ToArray();
    }

    /// <summary>The importer selected by the author in the project manifest.</summary>
    public SourceSpan ImporterLocation { get; init; } = SourceSpan.Program;

    public string ResourceId { get; }

    public string AssetId { get; }

    public string DeclaredPath { get; }

    public string ResolvedPath { get; }

    public byte[] Bytes => bytes.ToArray();
}
