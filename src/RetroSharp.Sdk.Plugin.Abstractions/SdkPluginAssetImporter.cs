namespace RetroSharp.Sdk.Plugin;

/// <summary>Target-neutral input supplied to a plugin asset importer.</summary>
public sealed record SdkPluginAssetImportContext
{
    private readonly byte[] bytes;

    public SdkPluginAssetImportContext(string ResourceId, string AssetId, string DeclaredPath, string ResolvedPath, byte[] Bytes)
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

/// <summary>One immutable byte table contributed by a plugin asset importer.</summary>
public sealed record SdkPluginAssetImportTable
{
    private readonly byte[] bytes;

    public SdkPluginAssetImportTable(string FunctionName, byte[] Bytes)
    {
        this.FunctionName = FunctionName;
        bytes = Bytes.ToArray();
    }

    public string FunctionName { get; }
    public byte[] Bytes => bytes.ToArray();
}

/// <summary>Target-neutral source and immutable ROM tables produced by one imported asset.</summary>
public sealed record SdkPluginAssetImportResult
{
    public SdkPluginAssetImportResult(string GeneratedSource, IReadOnlyList<SdkPluginAssetImportTable> Tables)
    {
        this.GeneratedSource = GeneratedSource;
        this.Tables = Array.AsReadOnly(Tables.ToArray());
    }

    public string GeneratedSource { get; }
    public IReadOnlyList<SdkPluginAssetImportTable> Tables { get; }
}
