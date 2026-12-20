using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

public static class NesRomCompiler
{
    public static byte[] CompileSource(
        ITargetFrontend frontend,
        SdkProjectSources source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null)
    {
        return CompileSourceWithReport(
            frontend,
            source,
            baseDirectory,
            sdkLibraryRegistry,
            sdkLibraryImports,
            sdkPluginRegistry,
            machineExtensions: machineExtensions).Rom;
    }

    /// <summary>The command line's entry: games always build with the automatic cartridge and its capacity.</summary>
    internal static NesRomBuildResult CompileSourceWithReport(
        ITargetFrontend frontend,
        SdkProjectSources source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
        Action<IReadOnlyList<Diagnostic>>? onFrontendWarnings = null,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null) =>
        Compile(frontend, source, new NesCompileOptions
        {
            BaseDirectory = baseDirectory,
            SdkLibraryRegistry = sdkLibraryRegistry,
            SdkLibraryImports = sdkLibraryImports,
            SdkPluginRegistry = sdkPluginRegistry,
            AssetImports = assetImports,
            ProjectImmutableData = projectImmutableData,
            OnFrontendWarnings = onFrontendWarnings,
            MachineExtensions = machineExtensions,
        });

    /// <summary>
    /// Compiles a source with every input in <paramref name="options"/>, the test-only build knobs
    /// among them (a forced cartridge, a lowered program capacity, a replaced world).
    /// </summary>
    internal static NesRomBuildResult Compile(ITargetFrontend frontend, SdkProjectSources source, NesCompileOptions options)
    {
        var sharedBodyCallCycles = options.Build.ForcedProgramLinkMode is NesProgramLinkMode.BankedR6
            ? NesPrgLinker.FarCallCycles
            : LanguageFrontend.PlainCallCycles;
        var machineExtensions = options.MachineExtensions ?? options.Build.MachineExtensions;
        var prepared = PrepareFrontend(
            frontend,
            source,
            options.BaseDirectory,
            options.SdkLibraryRegistry,
            options.SdkLibraryImports,
            options.SdkPluginRegistry,
            options.AssetImports,
            options.ProjectImmutableData,
            options.OnFrontendWarnings,
            machineExtensions);
        var videoProgram = MaterializeVideoProgram(
            prepared,
            options.GeneratedRomTablesOverride,
            SharedBodyRoom.All,
            sharedBodyCallCycles,
            machineExtensions);

        videoProgram.StreamsColumnsAtRuntime = videoProgram.BackgroundImage.StreamsMap;

        return SharedBodyCompilation.WhereTheyFit(sharedBodyRoom =>
        {
            videoProgram.ReplanSharedBodies(sharedBodyRoom, sharedBodyCallCycles, videoProgram.BatteryRamBytes);
            return NesRomBuilder.BuildWithReport(
                videoProgram,
                options.Build with
                {
                    UseFourScreenNametables = videoProgram.BackgroundImage.UploadsFourNameTables,
                    MachineExtensions = machineExtensions,
                }) with
            {
                Sidecars = prepared.Sidecars,
                TrackedStorage = prepared.TrackedStorage,
            };
        });
    }

    internal static (NesVideoProgram VideoProgram, IFrontendProgram FrontendProgram) PrepareVideoProgram(
        ITargetFrontend frontend,
        SdkProjectSources source,
        string? baseDirectory,
        SdkLibraryRegistry? sdkLibraryRegistry,
        IReadOnlyList<string>? sdkLibraryImports,
        SdkPluginRegistry? sdkPluginRegistry,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
        SharedBodyRoom sharedBodyRoom = SharedBodyRoom.All,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null)
    {
        var prepared = PrepareFrontend(
            frontend,
            source,
            baseDirectory,
            sdkLibraryRegistry,
            sdkLibraryImports,
            sdkPluginRegistry,
            assetImports,
            projectImmutableData,
            machineExtensions: machineExtensions);
        return (MaterializeVideoProgram(prepared, generatedRomTablesOverride, sharedBodyRoom, machineExtensions: machineExtensions), prepared);
    }

    private static IFrontendProgram PrepareFrontend(
        ITargetFrontend frontend,
        SdkProjectSources source,
        string? baseDirectory,
        SdkLibraryRegistry? sdkLibraryRegistry,
        IReadOnlyList<string>? sdkLibraryImports,
        SdkPluginRegistry? sdkPluginRegistry,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData,
        Action<IReadOnlyList<Diagnostic>>? onFrontendWarnings = null,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null) =>
        frontend.Prepare(new FrontendRequest(
            source,
            NesTarget.Intrinsics,
            NesTarget.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = sdkLibraryRegistry,
            LibraryImports = sdkLibraryImports,
            PluginRegistry = sdkPluginRegistry,
            AssetImports = assetImports,
            ProjectImmutableData = projectImmutableData,
            InlineIntrinsicBytes = machineExtensions?.InlineIntrinsicBytes(),
            OnWarnings = onFrontendWarnings,
        });

    internal static NesVideoProgram MaterializeVideoProgram(
        IFrontendProgram prepared,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride,
        SharedBodyRoom sharedBodyRoom,
        int sharedBodyCallCycles = LanguageFrontend.PlainCallCycles,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null)
    {
        prepared.PrepareExtensions(machineExtensions?.Extensions ?? []);
        var videoProgram = prepared.Locations.Read(() => NesVideoProgram.FromPreparedProgram(
            prepared,
            generatedRomTablesOverride ?? prepared.GeneratedRomTables,
            sharedBodyRoom,
            sharedBodyCallCycles,
            machineExtensions));
        videoProgram.Locations = prepared.Locations;
        return videoProgram;
    }
}

/// <summary>
/// What a NES compile takes besides the source: where its libraries, plugins, assets and
/// project data come from, and the test-only knobs games never set.
/// </summary>
internal sealed record NesCompileOptions
{
    public string? BaseDirectory { get; init; }

    public SdkLibraryRegistry? SdkLibraryRegistry { get; init; }

    public IReadOnlyList<string>? SdkLibraryImports { get; init; }

    public SdkPluginRegistry? SdkPluginRegistry { get; init; }

    public IReadOnlyList<SdkPluginAssetImportRequest>? AssetImports { get; init; }

    public IReadOnlyList<ProjectImmutableDataTable>? ProjectImmutableData { get; init; }

    public Action<IReadOnlyList<Diagnostic>>? OnFrontendWarnings { get; init; }

    public MachineExtensionSet<NesMachineExtension>? MachineExtensions { get; init; }

    /// <summary>Test-only: replaces the ROM tables the frontend generated.</summary>
    public IReadOnlyDictionary<string, CompilerGeneratedRomTable>? GeneratedRomTablesOverride { get; init; }

    /// <summary>
    /// Test-only builder knobs: the cartridge, program capacity, world override and probe. The
    /// compiler decides the nametable layout itself, whatever these say.
    /// </summary>
    public NesRomBuildOptions Build { get; init; } = new();
}
