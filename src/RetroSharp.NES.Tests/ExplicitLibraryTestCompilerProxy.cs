extern alias targetNes;

namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using static RetroSharp.TestSupport.Portable2DTestLibrary;

// Test-only host: legacy target suites exercise Portable2D deliberately, so they
// compose it explicitly instead of relying on the generic compiler default.
public static partial class ExplicitPortable2DTestHost
{
    public static class Nes
    {
        public static byte[] CompileSource(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null) =>
            targetNes::RetroSharp.NES.NesRomCompiler.CompileSource(
                Portable2DFrontend.Instance,
                source, baseDirectory, RegistryOrDefault(sdkLibraryRegistry), ImportsFor(sdkLibraryRegistry, sdkLibraryImports), WithPortable2D(sdkPluginRegistry), Portable2DNesLowering.CreateExtensions());

        public static IReadOnlyList<SpriteDraw> CollectSdkOperations(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null)
        {
            var program = PrepareVideoProgram(source, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry).VideoProgram;
            return SdkResourcePresentation.WithDisplayNames(OperationsOf(program).EachOnce(), program.ResourceDeclarations);
        }

        internal static Sdk2DProgram OperationsOf(targetNes::RetroSharp.NES.NesVideoProgram program) =>
            program.MachineExtensions.Extensions.OfType<Portable2DNesExtension>().Single().Operations;

        public static IReadOnlyList<SdkAudioCall> CollectSdkAudioOperations(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null)
        {
            // The audio library reads its calls from the prepared program, as the build does.
            var program = PrepareVideoProgram(source, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry).VideoProgram;
            return SdkAudioOperationCollector.Collect(program.MainBlock, program.Functions, program.TargetIntrinsics, program.ResourceDeclarations);
        }

        internal static targetNes::RetroSharp.NES.NesRomBuildResult CompileSourceWithReport(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null,
            byte[]? packedWorldOverride = null,
            IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
            bool shareRepeatedSdkOperations = true,
            IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
            IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
            targetNes::RetroSharp.NES.NesProgramCapacity? programCapacity = null,
            RuntimeRamRange? userLocalsOverride = null) =>
            targetNes::RetroSharp.NES.NesRomCompiler.Compile(
                Portable2DFrontend.Instance,
                source,
                Options(baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry) with
                {
                    AssetImports = assetImports,
                    ProjectImmutableData = projectImmutableData,
                    GeneratedRomTablesOverride = generatedRomTablesOverride,
                    Build = new targetNes::RetroSharp.NES.NesRomBuildOptions
                    {
                        PayloadOverride = packedWorldOverride,
                        ShareRepeatedSdkOperations = shareRepeatedSdkOperations,
                        ProgramCapacity = userLocalsOverride is { } localsOverride
                            ? (programCapacity ?? targetNes::RetroSharp.NES.NesProgramCapacity.Cartridge) with { UserLocalsOverride = localsOverride }
                            : (programCapacity ?? targetNes::RetroSharp.NES.NesProgramCapacity.Cartridge),
                    },
                });

        internal static byte[] CompileSourceForMmc3TvromTests(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null) =>
            CompileSourceForMmc3TvromTestsWithReport(
                source, baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry).Rom;

        internal static targetNes::RetroSharp.NES.NesRomBuildResult CompileSourceForMmc3TvromTestsWithReport(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null,
            byte[]? packedWorldOverride = null) =>
            targetNes::RetroSharp.NES.NesRomCompiler.Compile(
                Portable2DFrontend.Instance,
                source,
                Options(baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry) with
                {
                    Build = new targetNes::RetroSharp.NES.NesRomBuildOptions
                    {
                        ForcedCartridgeProfile = targetNes::RetroSharp.NES.NesCartridgeProfile.Mmc3Tvrom,
                        ForcedProgramLinkMode = targetNes::RetroSharp.NES.NesProgramLinkMode.Fixed,
                        PayloadOverride = packedWorldOverride,
                    },
                });

        internal static targetNes::RetroSharp.NES.NesRomBuildResult CompileSourceForMmc3TvromCodeBankTestsWithReport(
            SdkProjectSources source,
            string? baseDirectory = null,
            SdkLibraryRegistry? sdkLibraryRegistry = null,
            IReadOnlyList<string>? sdkLibraryImports = null,
            SdkPluginRegistry? sdkPluginRegistry = null,
            byte[]? packedWorldOverride = null,
            int mmc3PrgBankCount = targetNes::RetroSharp.NES.NesCartridgeLayout.Mmc3SmallestPrgBankCount,
            targetNes::RetroSharp.NES.NesProgramCapacity? programCapacity = null) =>
            targetNes::RetroSharp.NES.NesRomCompiler.Compile(
                Portable2DFrontend.Instance,
                source,
                Options(baseDirectory, sdkLibraryRegistry, sdkLibraryImports, sdkPluginRegistry) with
                {
                    Build = new targetNes::RetroSharp.NES.NesRomBuildOptions
                    {
                        ForcedCartridgeProfile = targetNes::RetroSharp.NES.NesCartridgeProfile.Mmc3Tvrom,
                        ForcedProgramLinkMode = targetNes::RetroSharp.NES.NesProgramLinkMode.BankedR6,
                        Mmc3PrgBankCount = mmc3PrgBankCount,
                        PayloadOverride = packedWorldOverride,
                        ProgramCapacity = programCapacity ?? targetNes::RetroSharp.NES.NesProgramCapacity.Cartridge,
                    },
                });

        internal static (targetNes::RetroSharp.NES.NesVideoProgram VideoProgram, PreparedTargetProgram FrontendProgram) PrepareVideoProgram(
            SdkProjectSources source,
            string? baseDirectory,
            SdkLibraryRegistry? sdkLibraryRegistry,
            IReadOnlyList<string>? sdkLibraryImports,
            SdkPluginRegistry? sdkPluginRegistry,
            IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
            IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
            IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null)
        {
            var (video, frontend) = targetNes::RetroSharp.NES.NesRomCompiler.PrepareVideoProgram(
                Portable2DFrontend.Instance,
                source, baseDirectory, RegistryOrDefault(sdkLibraryRegistry), ImportsFor(sdkLibraryRegistry, sdkLibraryImports), WithPortable2D(sdkPluginRegistry),
                generatedRomTablesOverride, assetImports, projectImmutableData, machineExtensions: Portable2DNesLowering.CreateExtensions());
            return (video, (PreparedTargetProgram)frontend);
        }

        // The source inputs, with Portable2D composed explicitly.
        private static targetNes::RetroSharp.NES.NesCompileOptions Options(
            string? baseDirectory,
            SdkLibraryRegistry? sdkLibraryRegistry,
            IReadOnlyList<string>? sdkLibraryImports,
            SdkPluginRegistry? sdkPluginRegistry) =>
            new()
            {
                BaseDirectory = baseDirectory,
                SdkLibraryRegistry = RegistryOrDefault(sdkLibraryRegistry),
                SdkLibraryImports = ImportsFor(sdkLibraryRegistry, sdkLibraryImports),
                SdkPluginRegistry = WithPortable2D(sdkPluginRegistry),
                MachineExtensions = Portable2DNesLowering.CreateExtensions(),
            };
    }
}
