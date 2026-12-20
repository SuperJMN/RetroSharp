namespace RetroSharp.Sdk.CompilerModel;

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

    public string ResourceId { get; }

    public string AssetId { get; }

    public string DeclaredPath { get; }

    public string ResolvedPath { get; }

    public byte[] Bytes => bytes.ToArray();
}
