namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>One drawn sprite asset's residency classification and tile cost in the build report (#4569).</summary>
public sealed record BuildReportSpriteAsset(
    string Name,
    string Residency,
    int Tiles,
    IReadOnlyList<string>? Scenes = null,
    IReadOnlyList<string>? KeptResidentBy = null);

/// <summary>Per-scene sprite tile and sprite palette breakdown in the build report (#4569).</summary>
public sealed record BuildReportSpriteScene(
    string Scene,
    int ResidentTiles,
    int SceneTiles,
    int PagedBufferTiles,
    int RoomLeft,
    int PaletteEntries,
    int PaletteCapacity,
    IReadOnlyList<string> SceneAssets);

/// <summary>
/// The build report's <c>sprites</c> section (#4569, roadmap #4565): whole-program sprite tile summary, per-asset
/// residency classification (with the draw keeping each resident asset resident), and per-scene tile/palette breakdown.
/// </summary>
public sealed record BuildReportSprites(
    int WindowTiles,
    int ResidentTiles,
    int PagedBufferTiles,
    int TotalTiles,
    IReadOnlyList<BuildReportSpriteAsset> Assets,
    IReadOnlyList<BuildReportSpriteScene> Scenes)
{
    public BuildReportSection ToSection() => new("sprites", this);
}
