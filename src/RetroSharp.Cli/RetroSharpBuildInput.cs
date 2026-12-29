namespace RetroSharp.Cli;

/// <summary>
/// A single resolved build unit: the author's project compiled for one target. A plain source file
/// resolves to exactly one <see cref="RetroSharpBuildInput"/>; a multi-target project manifest
/// resolves to one per declared target.
/// </summary>
/// <param name="PluginPaths">The SDK plugin packages, by path, in the order requested.</param>
internal sealed record RetroSharpBuildInput(
    RetroSharp.Sdk.SdkProjectSources Sources,
    string? BaseDirectory,
    string Target,
    string? OutputPath,
    string? RuntimeAbiOutputPath,
    string? SymbolsOutputPath,
    IReadOnlyList<string> LibraryPaths,
    IReadOnlyList<string> LibraryImports,
    string PrimaryPath,
    IReadOnlyList<string> PluginPaths,
    IReadOnlyList<RetroSharp.Sdk.CompilerModel.SdkPluginAssetImportRequest> AssetImports,
    bool CapacityReport,
    IReadOnlyList<RetroSharp.Sdk.CompilerModel.ProjectImmutableDataTable>? ProjectImmutableData = null,
    bool NoDefaultLibraries = false,
    IReadOnlyList<RestoredSdkPackage>? RestoredSdkPackages = null,
    string? BuildReportOutputPath = null)
{
    /// <summary>A restore reads the selected libraries before any plugin runs. Reuse those trees on each target.</summary>
    internal RetroSharp.Sdk.SdkLibraryRegistry? RestoredRegistry { get; init; }

    internal RetroSharp.Sdk.SdkLibraryRegistry Libraries =>
        RestoredRegistry ?? SdkRegistryResolver.ResolveLibraries(LibraryPaths, includeHostDefault: !NoDefaultLibraries);

    /// <summary>The program's own source files, in project order.</summary>
    public IReadOnlyList<string> SourcePaths => Sources.Files.Select(file => file.Path).ToArray();
}
