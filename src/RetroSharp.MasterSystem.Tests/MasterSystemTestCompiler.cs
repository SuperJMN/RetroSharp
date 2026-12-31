extern alias targetMasterSystem;

namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.Z80Family;

// Test-only proxy: wires Portable2D's Master System lowering extension beside Portable2DPlugin
// whenever the test supplies Portable2DPlugin (and leaves it absent when Portable2D is omitted).
internal static class MasterSystemRomCompiler
{
    private static readonly SharedBuilds<MasterSystemCompileResult> Builds = new();

    public static byte[] CompileSource(
        SdkProjectSources source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
        MasterSystemProfile? profile = null,
        MachineExtensionSet<MasterSystemMachineExtension>? machineExtensions = null) =>
        CompileSourceWithReport(
            source, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry, assetImports, projectImmutableData, profile, machineExtensions).Rom;

    public static MasterSystemCompileResult CompileSourceWithReport(
        SdkProjectSources source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
        MasterSystemProfile? profile = null,
        MachineExtensionSet<MasterSystemMachineExtension>? machineExtensions = null) =>
        CompileSourceWithProgramCapacity(
            source, Z80FamilyProgramCapacity.Cartridge, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry, assetImports, projectImmutableData,
            profile, machineExtensions);

    internal static MasterSystemCompileResult CompileSourceWithProgramCapacity(
        SdkProjectSources source,
        Z80FamilyProgramCapacity programCapacity,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
        MasterSystemProfile? profile = null,
        MachineExtensionSet<MasterSystemMachineExtension>? machineExtensions = null)
    {
        // Without its locations and its sprite patterns' tenant, which hold the program's whole syntax.
        var build = Builds.Get(
            SharedFrontend.Key(
                source, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry, assetImports, projectImmutableData,
                programCapacity, profile ?? MasterSystemProfile.MasterSystem, machineExtensions),
            baseDirectory,
            () => targetMasterSystem::RetroSharp.MasterSystem.MasterSystemRomCompiler.CompileSourceWithProgramCapacity(
                SharedFrontend.Instance,
                source,
                programCapacity,
                baseDirectory,
                sdkLibraryRegistry,
                sdkLibraryImports,
                sdkPluginRegistry,
                assetImports,
                projectImmutableData,
                profile,
                machineExtensions: machineExtensions ?? Portable2DMasterSystemLowering.ForPlugins(sdkPluginRegistry)) with
            {
                Locations = ProgramLocations.None,
                ObjectPatterns = new MasterSystemNoObjectPatterns(),
            });
        return build with { Rom = [.. build.Rom] };
    }
}
