namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>An un-scoped sprite draw site that keeps a sprite asset <see cref="SpriteResidency.Resident"/> (#4569).</summary>
public sealed record SpriteResidentDraw(SourceSpan Span, string EnclosingFunction)
{
    /// <summary>Formats this draw site deterministically for build reports and overflow diagnostics.</summary>
    public string Format()
    {
        var location = FormatSpan(Span);
        if (location is not null && !string.IsNullOrEmpty(EnclosingFunction))
        {
            return $"{location} ({EnclosingFunction})";
        }

        return location ?? (string.IsNullOrEmpty(EnclosingFunction) ? "<unknown>" : EnclosingFunction);
    }

    private static string? FormatSpan(SourceSpan span)
    {
        if (span.Document is not { } file)
        {
            return null;
        }

        var position = file.PositionOf(span.Start);
        return $"{Path.GetFileName(file.Path)}:{position.Line + 1}";
    }
}

/// <summary>Planned residency classification and provenance for one drawn sprite asset (#4569, #4571).</summary>
public sealed record SpriteAssetResidency(
    string Symbol,
    SpriteResidency Residency,
    IReadOnlyList<string> Scenes,
    IReadOnlyList<SpriteResidentDraw> KeptResidentBy,
    int MaxConcurrentInstances = 1,
    IReadOnlyList<SpriteResidentDraw>? MultiInstanceDraws = null);

/// <summary>
/// Runtime active-scene guard emitted before a <see cref="SpriteResidency.Scene"/> draw site that is not already
/// statically dominated by <c>Scene.IsActive(...)</c> (#4569).
/// </summary>
public sealed record SpriteSceneDrawGuard(IReadOnlyList<string> AllowedScenes);

/// <summary>Structured Tiled spawn-pool fact published by <c>Portable2DSpawns</c> for residency inference (#4569).</summary>
public sealed record TiledSpawnPoolFact(
    IReadOnlyList<string> StoragePath,
    IReadOnlyDictionary<string, IReadOnlySet<string>> ScenesByActorType)
{
    /// <summary>Reconstructs all Tiled-filled pool facts from plugin-declared facts.</summary>
    public static IReadOnlyList<TiledSpawnPoolFact> FromFacts(IEnumerable<SdkDeclaredFact> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var pools = new Dictionary<int, List<string>>();
        var cases = new Dictionary<int, Dictionary<string, HashSet<string>>>();

        foreach (var fact in facts)
        {
            switch (fact.Name)
            {
                case Portable2DIds.SpawnPoolFactId when fact.ResolvedSymbols.Count > 0:
                    pools[fact.Value] = [.. fact.ResolvedSymbols];
                    cases.TryAdd(fact.Value, new Dictionary<string, HashSet<string>>(StringComparer.Ordinal));
                    break;
                case Portable2DIds.SpawnPoolSceneActorFactId when fact.ResolvedSymbols is [var scene, var actorType]:
                {
                    if (!cases.TryGetValue(fact.Value, out var byActor))
                    {
                        byActor = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                        cases[fact.Value] = byActor;
                    }

                    if (!byActor.TryGetValue(actorType, out var scenes))
                    {
                        scenes = new HashSet<string>(StringComparer.Ordinal);
                        byActor[actorType] = scenes;
                    }

                    scenes.Add(scene);
                    break;
                }
            }
        }

        return pools
            .OrderBy(pair => pair.Key)
            .Select(pair => new TiledSpawnPoolFact(
                pair.Value,
                cases.GetValueOrDefault(pair.Key, [])
                    .ToDictionary(
                        entry => entry.Key,
                        entry => (IReadOnlySet<string>)entry.Value,
                        StringComparer.Ordinal)))
            .ToArray();
    }
}

/// <summary>
/// Whole-program per-scene sprite residency plan inferred strictly from SDK-owned facts:
/// (1) <c>pool.SpawnLayer</c> / <c>pool.SpawnWindow</c> actor sets and (2) draws dominated by
/// <c>if (Scene.IsActive(S))</c> (#4569, roadmap #4565). Everything else remains <see cref="SpriteResidency.Resident"/>.
/// </summary>
public sealed class SpriteResidencyPlan
{
    public static SpriteResidencyPlan Empty { get; } = new(
        [],
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, SpriteAssetResidency>(StringComparer.Ordinal),
        new Dictionary<Sdk2DCallSite, SpriteSceneDrawGuard>());

    internal SpriteResidencyPlan(
        IReadOnlyList<string> declaredScenes,
        IReadOnlyDictionary<string, string> sceneNames,
        IReadOnlyDictionary<string, SpriteAssetResidency> assets,
        IReadOnlyDictionary<Sdk2DCallSite, SpriteSceneDrawGuard> drawGuards)
    {
        DeclaredScenes = declaredScenes;
        SceneNames = sceneNames;
        Assets = assets;
        DrawGuards = drawGuards;
    }

    /// <summary>Canonical <c>SceneAsset</c> symbols declared by the program, in declaration order.</summary>
    public IReadOnlyList<string> DeclaredScenes { get; }

    /// <summary>Display name of each declared <c>SceneAsset</c> symbol.</summary>
    public IReadOnlyDictionary<string, string> SceneNames { get; }

    /// <summary>Residency classification and provenance for every reachable drawn <c>SpriteAsset</c> symbol.</summary>
    public IReadOnlyDictionary<string, SpriteAssetResidency> Assets { get; }

    /// <summary>Returns the planned residency for <paramref name="symbol"/>, defaulting absent assets to <see cref="SpriteResidency.Resident"/>.</summary>
    public SpriteResidency ResidencyOf(string symbol) =>
        Assets.TryGetValue(symbol, out var entry) ? entry.Residency : SpriteResidency.Resident;

    /// <summary>
    /// Per-draw-site safe draw guards for <see cref="SpriteResidency.Scene"/> draws not already statically dominated
    /// by <c>Scene.IsActive(...)</c>. Resident draws never appear here (0 overhead).
    /// </summary>
    public IReadOnlyDictionary<Sdk2DCallSite, SpriteSceneDrawGuard> DrawGuards { get; }

    /// <summary>Returns the runtime draw guard required at <paramref name="site"/>, or <see langword="null"/> if none is needed.</summary>
    public SpriteSceneDrawGuard? GuardFor(Sdk2DCallSite site) =>
        DrawGuards.GetValueOrDefault(site);

    /// <summary>Display name for declared scene <paramref name="sceneSymbol"/>.</summary>
    public string SceneDisplayName(string sceneSymbol) =>
        SceneNames.GetValueOrDefault(sceneSymbol, sceneSymbol);

    /// <summary>Computes the whole-program sprite residency plan and safe draw guards over <paramref name="mainBlock"/>.</summary>
    internal static SpriteResidencyPlan Analyze(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        Sdk2DCollectionOptions options,
        IReadOnlyList<SdkResourceHandle> declaredScenes,
        IReadOnlyList<TiledSpawnPoolFact> tiledSpawnPools,
        bool hasSceneActivations,
        Sdk2DFrameRegionSummary frameRegions) =>
        Portable2DAnalysis.AnalyzeSpriteResidency(
            mainBlock,
            functions,
            capabilities,
            options,
            declaredScenes,
            tiledSpawnPools,
            hasSceneActivations,
            frameRegions);
}
