extern alias targetGameBoy;

namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using static RetroSharp.TestSupport.Portable2DTestLibrary;

// Test-only host: legacy target suites exercise Portable2D deliberately, so they
// compose it explicitly instead of relying on the generic compiler default.
public static partial class ExplicitPortable2DTestHost
{
    public static class GameBoy
    {
        private static readonly SharedBuilds<targetGameBoy::RetroSharp.GameBoy.GameBoyRomBuildResult> Builds = new();

        public static byte[] CompileSource(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null) =>
            CompileSourceWithReport(source, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry).Rom;

        public static IReadOnlyList<SpriteDraw> CollectSdkOperations(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null)
        {
            // The library's extension collects the operations where the target prepares the program's video.
            var program = PrepareVideoProgram(source, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry);
            return SdkResourcePresentation.WithDisplayNames(
                Portable2DGameBoyLowering.OperationsOf(program.MachineExtensions).EachOnce(),
                program.ResourceDeclarations);
        }

        public static IReadOnlyList<SdkAudioCall> CollectSdkAudioOperations(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null)
        {
            // The audio library reads its calls from the prepared program, as the build does.
            var program = PrepareVideoProgram(source, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry);
            return SdkAudioOperationCollector.Collect(program.MainBlock, program.Functions, program.TargetIntrinsics, program.ResourceDeclarations);
        }

        internal static targetGameBoy::RetroSharp.GameBoy.GameBoyRomBuildResult CompileSourceWithReport(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null,
            byte[]? payloadOverride = null,
            IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
            IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
            IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
            RetroSharp.Z80Family.Z80FamilyProgramCapacity? programCapacity = null,
            IReadOnlyList<targetGameBoy::RetroSharp.GameBoy.Lowering.GameBoyMachineExtension>? machineExtensions = null)
        {
            var (libraries, imports, plugins) = (RegistryOrDefault(sdkLibraryRegistry), ImportsFor(sdkLibraryRegistry, sdkLibraryImports), WithPortable2D(sdkPluginRegistry));
            var capacity = programCapacity ?? RetroSharp.Z80Family.Z80FamilyProgramCapacity.Cartridge;
            var build = Builds.Get(
                SharedFrontend.Key(
                    source, baseDirectory, libraries, imports, plugins, assetImports, projectImmutableData, payloadOverride, generatedRomTablesOverride, capacity, machineExtensions),
                baseDirectory,
                () => targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithProgramCapacity(
                    SharedFrontend.Instance,
                    source,
                    capacity,
                    baseDirectory,
                    libraries,
                    imports,
                    plugins,
                    payloadOverride,
                    generatedRomTablesOverride,
                    assetImports,
                    projectImmutableData,
                    machineExtensions: WithPortable2DExtension(machineExtensions)));
            return build with { Rom = [.. build.Rom] };
        }

        internal static targetGameBoy::RetroSharp.GameBoy.GameBoyVideoProgram PrepareVideoProgram(
            SdkProjectSources source,
            string? baseDirectory,
            SdkLibraryRegistry? sdkLibraryRegistry,
            IReadOnlyList<string>? sdkLibraryImports,
            SdkPluginRegistry? sdkPluginRegistry,
            IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
            IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
            IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
            IReadOnlyList<targetGameBoy::RetroSharp.GameBoy.Lowering.GameBoyMachineExtension>? machineExtensions = null) =>
            targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.PrepareVideoProgram(
                SharedFrontend.Instance,
                source,
                baseDirectory,
                RegistryOrDefault(sdkLibraryRegistry),
                ImportsFor(sdkLibraryRegistry, sdkLibraryImports),
                WithPortable2D(sdkPluginRegistry),
                generatedRomTablesOverride,
                assetImports,
                projectImmutableData,
                machineExtensions: WithPortable2DExtension(machineExtensions));

        // Portable2D's extension, then a test library's own, as a build registers each library's.
        private static MachineExtensionSet<targetGameBoy::RetroSharp.GameBoy.Lowering.GameBoyMachineExtension> WithPortable2DExtension(
            IReadOnlyList<targetGameBoy::RetroSharp.GameBoy.Lowering.GameBoyMachineExtension>? extensions) =>
            new([.. Portable2DGameBoyLowering.CreateExtensions().Extensions, .. extensions ?? []]);
    }
}
