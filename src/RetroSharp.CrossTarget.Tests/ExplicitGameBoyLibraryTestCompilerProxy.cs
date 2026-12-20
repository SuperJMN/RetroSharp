extern alias targetGameBoy;

namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using static RetroSharp.TestSupport.Portable2DTestLibrary;

// Cross-target tests are also an explicit Portable2D host when exercising GB.
public static partial class ExplicitPortable2DTestHost
{
    public static class GameBoy
    {
        public static byte[] CompileSource(
            string source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null) =>
            targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSource(
                Portable2DFrontend.Instance,
                source, baseDirectory, RegistryOrDefault(sdkLibraryRegistry), ImportsFor(sdkLibraryRegistry, sdkLibraryImports), WithPortable2D(sdkPluginRegistry), Portable2DGameBoyLowering.CreateExtensions());

        public static IReadOnlyList<SpriteDraw> CollectSdkOperations(
            string source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null)
        {
            // The library's extension collects the operations where the target prepares the program's video.
            var program = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.PrepareVideoProgram(
                Portable2DFrontend.Instance,
                source, baseDirectory, RegistryOrDefault(sdkLibraryRegistry), ImportsFor(sdkLibraryRegistry, sdkLibraryImports), WithPortable2D(sdkPluginRegistry),
                machineExtensions: Portable2DGameBoyLowering.CreateExtensions());
            return SdkResourcePresentation.WithDisplayNames(
                Portable2DGameBoyLowering.OperationsOf(program.MachineExtensions).EachOnce(),
                program.ResourceDeclarations);
        }

        public static IReadOnlyList<SdkAudioCall> CollectSdkAudioOperations(
            string source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null)
        {
            // The audio library reads its calls from the prepared program, as the build does.
            var program = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.PrepareVideoProgram(
                Portable2DFrontend.Instance,
                source, baseDirectory, RegistryOrDefault(sdkLibraryRegistry), ImportsFor(sdkLibraryRegistry, sdkLibraryImports), WithPortable2D(sdkPluginRegistry),
                machineExtensions: Portable2DGameBoyLowering.CreateExtensions());
            return SdkAudioOperationCollector.Collect(program.MainBlock, program.Functions, program.TargetIntrinsics, program.ResourceDeclarations);
        }

        internal static targetGameBoy::RetroSharp.GameBoy.GameBoyRomBuildResult CompileSourceWithReport(
            string source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null,
            byte[]? packedWorldOverride = null,
            IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
            IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
            IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null) =>
            targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance,
                source, baseDirectory, RegistryOrDefault(sdkLibraryRegistry), ImportsFor(sdkLibraryRegistry, sdkLibraryImports), WithPortable2D(sdkPluginRegistry),
                packedWorldOverride, generatedRomTablesOverride, assetImports, projectImmutableData, machineExtensions: Portable2DGameBoyLowering.CreateExtensions());

        internal static targetGameBoy::RetroSharp.GameBoy.GameBoyVideoProgram PrepareVideoProgram(
            string source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null,
            IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
            IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
            IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null) =>
            targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.PrepareVideoProgram(
                Portable2DFrontend.Instance,
                source, baseDirectory, RegistryOrDefault(sdkLibraryRegistry), ImportsFor(sdkLibraryRegistry, sdkLibraryImports), WithPortable2D(sdkPluginRegistry),
                generatedRomTablesOverride, assetImports, projectImmutableData, machineExtensions: Portable2DGameBoyLowering.CreateExtensions());
    }
}
