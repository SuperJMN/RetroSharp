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
        targetMasterSystem::RetroSharp.MasterSystem.MasterSystemRomCompiler.CompileSource(
            Portable2DFrontend.Instance,
            source,
            baseDirectory,
            sdkLibraryRegistry,
            sdkLibraryImports,
            sdkPluginRegistry,
            assetImports,
            projectImmutableData,
            profile,
            ResolveExtensions(sdkPluginRegistry, machineExtensions));

    public static MasterSystemCompileResult CompileSourceWithReport(
        SdkProjectSources source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
        MasterSystemProfile? profile = null,
        Action<IReadOnlyList<Diagnostic>>? onFrontendWarnings = null,
        MachineExtensionSet<MasterSystemMachineExtension>? machineExtensions = null) =>
        targetMasterSystem::RetroSharp.MasterSystem.MasterSystemRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            baseDirectory,
            sdkLibraryRegistry,
            sdkLibraryImports,
            sdkPluginRegistry,
            assetImports,
            projectImmutableData,
            profile,
            onFrontendWarnings,
            ResolveExtensions(sdkPluginRegistry, machineExtensions));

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
        Action<IReadOnlyList<Diagnostic>>? onFrontendWarnings = null,
        MachineExtensionSet<MasterSystemMachineExtension>? machineExtensions = null) =>
        targetMasterSystem::RetroSharp.MasterSystem.MasterSystemRomCompiler.CompileSourceWithProgramCapacity(
            Portable2DFrontend.Instance,
            source,
            programCapacity,
            baseDirectory,
            sdkLibraryRegistry,
            sdkLibraryImports,
            sdkPluginRegistry,
            assetImports,
            projectImmutableData,
            profile,
            onFrontendWarnings,
            ResolveExtensions(sdkPluginRegistry, machineExtensions));

    private static MachineExtensionSet<MasterSystemMachineExtension> ResolveExtensions(
        SdkPluginRegistry? sdkPluginRegistry,
        MachineExtensionSet<MasterSystemMachineExtension>? explicitExtensions) =>
        explicitExtensions ?? Portable2DMasterSystemLowering.ForPlugins(sdkPluginRegistry);
}
