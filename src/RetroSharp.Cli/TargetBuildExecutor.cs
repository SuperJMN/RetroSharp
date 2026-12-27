namespace RetroSharp.Cli;

using System.Diagnostics;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Bundle;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>A file a target build wrote: what it is, such as <c>NES ROM</c>, and where.</summary>
internal sealed record WrittenOutput(string What, string Path)
{
    /// <summary>A line that tells the author there is something to read in it, printed under it.</summary>
    public string? Summary { get; init; }

    /// <summary>Whether it is the build's ROM.</summary>
    public bool IsRom { get; init; }

    /// <summary>The suffix a plugin declared for the sidecar it is, beside the ROM; null for any other output.</summary>
    public string? SidecarSuffix { get; init; }

    public override string ToString() =>
        Summary is null ? $"Wrote {What}: {Path}" : $"Wrote {What}: {Path}{Environment.NewLine}{Summary}";
}

/// <summary>
/// What a target build did: the files it wrote, in order, and, when it failed, why: the errors the compiler words as
/// text, one per element, and the diagnostics of a compile error that carries its own place. <see cref="Warnings"/> are
/// those the build gave before it ended, which the caller places in the program as it places errors.
/// </summary>
internal sealed record TargetBuildResult(bool Failed)
{
    public IReadOnlyList<WrittenOutput> Outputs { get; init; } = [];

    public IReadOnlyList<string> Errors { get; init; } = [];

    public IReadOnlyList<RetroSharp.Core.Diagnostic> Diagnostics { get; init; } = [];

    public IReadOnlyList<RetroSharp.Core.Diagnostic> Warnings { get; init; } = [];
}

/// <summary>
/// Compiles a single <see cref="RetroSharpBuildInput"/> for its target, writes the ROM and any
/// requested sidecars (runtime ABI, symbols, build report), prints a requested capacity report on <c>stdout</c>, and
/// returns what it wrote and how it failed as a <see cref="TargetBuildResult"/>.
/// </summary>
internal static class TargetBuildExecutor
{
    internal static TargetBuildResult Execute(
        RetroSharpBuildInput buildInput,
        RetroSharp.Sdk.CompilerModel.SdkPluginRegistry sdkPluginRegistry,
        TextWriter stdout,
        List<(string Staged, string Final)>? stagedOutputs = null,
        string? finalRomOutputPath = null,
        HashSet<string>? claimedOutputs = null)
    {
        var validationError = ValidationError(buildInput);
        if (validationError is not null)
        {
            return new TargetBuildResult(Failed: true) { Errors = [validationError] };
        }

        var outputs = new List<WrittenOutput>();
        var warnings = new List<RetroSharp.Core.Diagnostic>();
        var claimed = claimedOutputs ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            switch (SupportedTargets.Find(buildInput.Target)?.Id)
            {
                case "md": ExecuteMegaDrive(buildInput, sdkPluginRegistry, outputs, warnings, finalRomOutputPath, claimed); break;
                case "nes": ExecuteNes(buildInput, sdkPluginRegistry, stdout, outputs, warnings, stagedOutputs, finalRomOutputPath, claimed); break;
                case "gb": ExecuteGameBoy(buildInput, sdkPluginRegistry, stdout, outputs, warnings, stagedOutputs, finalRomOutputPath, claimed); break;
                case "sms": ExecuteMasterSystem(buildInput, sdkPluginRegistry, stdout, outputs, warnings, RetroSharp.MasterSystem.MasterSystemProfile.MasterSystem, stagedOutputs, finalRomOutputPath, claimed); break;
                case "gg": ExecuteMasterSystem(buildInput, sdkPluginRegistry, stdout, outputs, warnings, RetroSharp.MasterSystem.MasterSystemProfile.GameGear, stagedOutputs, finalRomOutputPath, claimed); break;
                default: throw new UnreachableException();
            }

            return new TargetBuildResult(Failed: false) { Outputs = outputs, Warnings = warnings };
        }
        catch (Exception ex) when (ex is not UnreachableException)
        {
            return Failure(buildInput, ex, outputs, warnings);
        }
    }

    internal static readonly string CapacityReportTargetsMessage = CapacityReportTargets(
        SupportedTargets.All.Where(target => target.SupportsCapacityReport).Select(target => target.Id).ToArray());

    internal static string UnknownTargetMessage(string target) =>
        $"Unknown target '{target}'. Supported targets: {string.Join(", ", SupportedTargets.Ids)}";

    internal static string? ValidationError(RetroSharpBuildInput buildInput)
    {
        var target = SupportedTargets.Find(buildInput.Target);
        if (buildInput.CapacityReport && target is not { SupportsCapacityReport: true })
        {
            return CapacityReportTargetsMessage;
        }

        if (target is { WritesRuntimeAbi: false } && buildInput.RuntimeAbiOutputPath is not null)
        {
            return $"Runtime ABI sidecars are not supported for target {buildInput.Target} yet.";
        }

        if (target is { WritesSymbols: false } && buildInput.SymbolsOutputPath is not null)
        {
            return $"Symbol sidecars are not supported for target {buildInput.Target} yet.";
        }

        return target is not null ? null : UnknownTargetMessage(buildInput.Target);
    }

    private static string CapacityReportTargets(string[] targets) => targets.Length == 1
        ? $"--capacity-report is only supported for target {targets[0]}."
        : $"--capacity-report is only supported for targets {string.Join(", ", targets[..^1])} and {targets[^1]}.";

    private static void ReplaceWarnings(List<RetroSharp.Core.Diagnostic> warnings, IEnumerable<RetroSharp.Core.Diagnostic> placed)
    {
        warnings.Clear();
        warnings.AddRange(placed);
    }

    private static void ExecuteMegaDrive(
        RetroSharpBuildInput input, SdkPluginRegistry plugins, List<WrittenOutput> outputs,
        List<RetroSharp.Core.Diagnostic> warnings, string? finalRomOutputPath, HashSet<string> claimed)
    {
        var target = SupportedTargets.MegaDrive;
        var (frontend, extension) = BundledSdk.ForMegaDrive(plugins);
        var program = frontend.Prepare(new FrontendRequest(
            input.Sources, MegaDrive.MegaDriveRomCompiler.Intrinsics, MegaDrive.MegaDriveRomCompiler.Capabilities)
        {
            BaseDirectory = input.BaseDirectory,
            BaseLibraryRegistry = SdkRegistryResolver.ResolveLibraries(input.LibraryPaths, includeHostDefault: !input.NoDefaultLibraries),
            LibraryImports = input.LibraryImports,
            PluginRegistry = plugins,
            AssetImports = input.AssetImports,
            ProjectImmutableData = input.ProjectImmutableData,
            OnWarnings = placed => ReplaceWarnings(warnings, placed),
        });
        var result = MegaDrive.MegaDriveRomCompiler.Compile(program, extension);
        if (extension != null) warnings.AddRange(program.Locations.Place(extension.Warnings));
        var path = input.OutputPath ?? BuildOutputWriter.DefaultOutputPath(input, target.RomExtension);
        ClaimOutputPaths(claimed, input, finalRomOutputPath ?? path, program.Sidecars);
        BuildOutputWriter.WriteBytes(path, result.Rom);
        outputs.Add(new WrittenOutput($"{target.DisplayName} ROM", path) { IsRom = true });
        if (input.SymbolsOutputPath is { } symbols)
        {
            BuildOutputWriter.WriteText(symbols, result.SymbolFile());
            outputs.Add(new WrittenOutput($"{target.DisplayName} symbols", symbols));
        }
        if (input.BuildReportOutputPath is { } report)
        {
            BuildOutputWriter.WriteText(report, result.Report(BuildDiagnostics.PlaceStorage(input.PrimaryPath, input.SourcePaths)));
            outputs.Add(new WrittenOutput($"{target.DisplayName} build report", report));
        }
    }

    private static void ExecuteNes(
        RetroSharpBuildInput buildInput,
        RetroSharp.Sdk.CompilerModel.SdkPluginRegistry sdkPluginRegistry,
        TextWriter stdout,
        List<WrittenOutput> outputs,
        List<RetroSharp.Core.Diagnostic> warnings,
        List<(string Staged, string Final)>? stagedOutputs,
        string? finalRomOutputPath,
        HashSet<string> claimedOutputs)
    {
        var sdkLibraryRegistry = SdkRegistryResolver.ResolveLibraries(
            buildInput.LibraryPaths,
            includeHostDefault: !buildInput.NoDefaultLibraries);
        var sdk = BundledSdk.ForNes(sdkPluginRegistry);
        var result = RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            sdk.Frontend,
            buildInput.Sources,
            buildInput.BaseDirectory,
            sdkLibraryRegistry: sdkLibraryRegistry,
            sdkLibraryImports: buildInput.LibraryImports,
            sdkPluginRegistry: sdkPluginRegistry,
            assetImports: buildInput.AssetImports,
            projectImmutableData: buildInput.ProjectImmutableData,
            onFrontendWarnings: placed => ReplaceWarnings(warnings, placed),
            machineExtensions: sdk.Extensions);
        ReplaceWarnings(warnings, result.Report.Locations.Place(result.Report.AssetWarnings.Concat(result.Report.PerformanceWarnings)));
        var outputPath = buildInput.OutputPath ?? BuildOutputWriter.DefaultOutputPath(buildInput, SupportedTargets.Nes.RomExtension);
        var effectiveRomPath = finalRomOutputPath ?? outputPath;
        ClaimOutputPaths(claimedOutputs, buildInput, effectiveRomPath, result.Sidecars);
        var renderedSidecars = RenderPluginSidecars(
            effectiveRomPath,
            SupportedTargets.Nes.Id,
            RetroSharp.NES.NesSymbolFileProjection.RegionsFor(result),
            () => RetroSharp.NES.NesSymbolFileProjection.Symbols(result),
            result.TrackedStorage,
            result.Sidecars,
            result.LibraryStorage);
        BuildOutputWriter.WriteBytes(outputPath, result.Rom);
        outputs.Add(new WrittenOutput($"{SupportedTargets.Nes.DisplayName} ROM", outputPath) { IsRom = true });
        WritePluginSidecars(renderedSidecars, stagedOutputs, outputs);
        if (buildInput.RuntimeAbiOutputPath is not null)
        {
            BuildOutputWriter.WriteText(
                buildInput.RuntimeAbiOutputPath,
                RetroSharp.NES.NesRuntimeAbiProjection.Serialize(result));
            outputs.Add(new WrittenOutput($"{SupportedTargets.Nes.DisplayName} runtime ABI", buildInput.RuntimeAbiOutputPath));
        }
        if (buildInput.SymbolsOutputPath is not null)
        {
            BuildOutputWriter.WriteText(
                buildInput.SymbolsOutputPath,
                RetroSharp.NES.NesSymbolFileProjection.Serialize(result));
            outputs.Add(new WrittenOutput($"{SupportedTargets.Nes.DisplayName} symbols", buildInput.SymbolsOutputPath));
        }
        if (buildInput.BuildReportOutputPath is not null)
        {
            BuildOutputWriter.WriteText(
                buildInput.BuildReportOutputPath,
                RetroSharp.NES.NesBuildReportProjection.Serialize(result, BuildDiagnostics.PlaceStorage(buildInput.PrimaryPath, buildInput.SourcePaths)));
            outputs.Add(new WrittenOutput($"{SupportedTargets.Nes.DisplayName} build report", buildInput.BuildReportOutputPath) { Summary = result.Report.RuntimeArithmetic?.Summary() });
        }
        if (buildInput.CapacityReport)
        {
            var capacity = RetroSharp.NES.NesCapacityReportProjection.Create(result);
            stdout.WriteLine(RetroSharp.NES.NesCapacityReportProjection.Serialize(capacity));
            warnings.AddRange(result.Report.Locations.Place(RetroSharp.NES.NesCapacityReportProjection.WarningMessages(capacity)
                .Select(message => RetroSharp.Core.Diagnostics.Warning(RetroSharp.Core.DiagnosticCodes.CapacityNearLimit, message))));
        }
    }

    private static void ExecuteGameBoy(
        RetroSharpBuildInput buildInput,
        RetroSharp.Sdk.CompilerModel.SdkPluginRegistry sdkPluginRegistry,
        TextWriter stdout,
        List<WrittenOutput> outputs,
        List<RetroSharp.Core.Diagnostic> warnings,
        List<(string Staged, string Final)>? stagedOutputs,
        string? finalRomOutputPath,
        HashSet<string> claimedOutputs)
    {
        var sdkLibraryRegistry = SdkRegistryResolver.ResolveLibraries(
            buildInput.LibraryPaths,
            includeHostDefault: !buildInput.NoDefaultLibraries);
        var sdk = BundledSdk.ForGameBoy(sdkPluginRegistry);
        var result = RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            sdk.Frontend,
            buildInput.Sources,
            buildInput.BaseDirectory,
            sdkLibraryRegistry: sdkLibraryRegistry,
            sdkLibraryImports: buildInput.LibraryImports,
            sdkPluginRegistry: sdkPluginRegistry,
            assetImports: buildInput.AssetImports,
            projectImmutableData: buildInput.ProjectImmutableData,
            onFrontendWarnings: placed => ReplaceWarnings(warnings, placed),
            machineExtensions: sdk.Extensions);
        ReplaceWarnings(warnings, result.Report.Locations.Place(result.Report.Warnings));
        var outputPath = buildInput.OutputPath ?? BuildOutputWriter.DefaultOutputPath(buildInput, SupportedTargets.GameBoy.RomExtension);
        var effectiveRomPath = finalRomOutputPath ?? outputPath;
        ClaimOutputPaths(claimedOutputs, buildInput, effectiveRomPath, result.Sidecars);
        var renderedSidecars = RenderPluginSidecars(
            effectiveRomPath,
            SupportedTargets.GameBoy.Id,
            RetroSharp.GameBoy.GameBoySymbolFileProjection.Regions,
            () => RetroSharp.GameBoy.GameBoySymbolFileProjection.Symbols(result),
            result.TrackedStorage,
            result.Sidecars,
            result.LibraryStorage);
        BuildOutputWriter.WriteBytes(outputPath, result.Rom);
        outputs.Add(new WrittenOutput($"{SupportedTargets.GameBoy.DisplayName} ROM", outputPath) { IsRom = true });
        WritePluginSidecars(renderedSidecars, stagedOutputs, outputs);
        if (buildInput.RuntimeAbiOutputPath is not null)
        {
            BuildOutputWriter.WriteText(
                buildInput.RuntimeAbiOutputPath,
                RetroSharp.GameBoy.GameBoyRuntimeAbiProjection.Serialize(result));
            outputs.Add(new WrittenOutput($"{SupportedTargets.GameBoy.DisplayName} runtime ABI", buildInput.RuntimeAbiOutputPath));
        }
        if (buildInput.SymbolsOutputPath is not null)
        {
            BuildOutputWriter.WriteText(
                buildInput.SymbolsOutputPath,
                RetroSharp.GameBoy.GameBoySymbolFileProjection.Serialize(result));
            outputs.Add(new WrittenOutput($"{SupportedTargets.GameBoy.DisplayName} symbols", buildInput.SymbolsOutputPath));
        }
        if (buildInput.BuildReportOutputPath is not null)
        {
            BuildOutputWriter.WriteText(
                buildInput.BuildReportOutputPath,
                RetroSharp.GameBoy.GameBoyBuildReportProjection.Serialize(result, BuildDiagnostics.PlaceStorage(buildInput.PrimaryPath, buildInput.SourcePaths)));
            outputs.Add(new WrittenOutput($"{SupportedTargets.GameBoy.DisplayName} build report", buildInput.BuildReportOutputPath) { Summary = result.Report.RuntimeArithmetic?.Summary() });
        }
        if (buildInput.CapacityReport)
        {
            var capacity = RetroSharp.GameBoy.GameBoyCapacityReportProjection.Create(result);
            stdout.WriteLine(RetroSharp.GameBoy.GameBoyCapacityReportProjection.Serialize(capacity));
            warnings.AddRange(result.Report.Locations.Place(RetroSharp.GameBoy.GameBoyCapacityReportProjection.WarningMessages(capacity)
                .Select(message => RetroSharp.Core.Diagnostics.Warning(RetroSharp.Core.DiagnosticCodes.CapacityNearLimit, message))));
        }
    }

    // A failed build has no capacity report to print. Saying so keeps a requested report from
    // silently disappearing; the error itself names the exhausted resource when one ran out.
    private static TargetBuildResult Failure(RetroSharpBuildInput buildInput, Exception exception, List<WrittenOutput> outputs, List<RetroSharp.Core.Diagnostic> warnings)
    {
        var diagnostics = exception is RetroSharp.Core.CompilerDiagnosticException diagnosed ? diagnosed.Diagnostics : null;
        IReadOnlyList<string> errors = diagnostics is null ? [exception.Message] : [];
        return new TargetBuildResult(Failed: true)
        {
            Outputs = outputs,
            Errors = buildInput.CapacityReport ? [.. errors, "No capacity report: the build failed."] : errors,
            Diagnostics = diagnostics ?? [],
            Warnings = warnings,
        };
    }

    private static void ExecuteMasterSystem(
        RetroSharpBuildInput buildInput,
        RetroSharp.Sdk.CompilerModel.SdkPluginRegistry sdkPluginRegistry,
        TextWriter stdout,
        List<WrittenOutput> outputs,
        List<RetroSharp.Core.Diagnostic> warnings,
        RetroSharp.MasterSystem.MasterSystemProfile profile,
        List<(string Staged, string Final)>? stagedOutputs,
        string? finalRomOutputPath,
        HashSet<string> claimedOutputs)
    {
        var sdkLibraryRegistry = SdkRegistryResolver.ResolveLibraries(
            buildInput.LibraryPaths,
            includeHostDefault: !buildInput.NoDefaultLibraries);
        var sdk = BundledSdk.ForMasterSystem(sdkPluginRegistry);
        var result = RetroSharp.MasterSystem.MasterSystemRomCompiler.CompileSourceWithReport(
            sdk.Frontend,
            buildInput.Sources,
            buildInput.BaseDirectory,
            sdkLibraryRegistry: sdkLibraryRegistry,
            sdkLibraryImports: buildInput.LibraryImports,
            sdkPluginRegistry: sdkPluginRegistry,
            assetImports: buildInput.AssetImports,
            projectImmutableData: buildInput.ProjectImmutableData,
            profile: profile,
            onFrontendWarnings: placed => ReplaceWarnings(warnings, placed),
            machineExtensions: sdk.Extensions);
        ReplaceWarnings(warnings, result.Locations.Place(result.Warnings));
        var outputPath = buildInput.OutputPath ?? BuildOutputWriter.DefaultOutputPath(buildInput, profile.RomExtension);
        var effectiveRomPath = finalRomOutputPath ?? outputPath;
        ClaimOutputPaths(claimedOutputs, buildInput, effectiveRomPath, result.Sidecars);
        var renderedSidecars = RenderPluginSidecars(
            effectiveRomPath,
            profile.Id,
            RetroSharp.MasterSystem.MasterSystemSymbolFileProjection.Regions,
            () => RetroSharp.MasterSystem.MasterSystemSymbolFileProjection.Symbols(result),
            result.TrackedStorage,
            result.Sidecars,
            result.LibraryStorage);
        BuildOutputWriter.WriteBytes(outputPath, result.Rom);
        outputs.Add(new WrittenOutput($"{profile.DisplayName} ROM", outputPath) { IsRom = true });
        WritePluginSidecars(renderedSidecars, stagedOutputs, outputs);
        if (buildInput.SymbolsOutputPath is not null)
        {
            BuildOutputWriter.WriteText(
                buildInput.SymbolsOutputPath,
                RetroSharp.MasterSystem.MasterSystemSymbolFileProjection.Serialize(result));
            outputs.Add(new WrittenOutput($"{profile.DisplayName} symbols", buildInput.SymbolsOutputPath));
        }
        if (buildInput.BuildReportOutputPath is not null)
        {
            BuildOutputWriter.WriteText(
                buildInput.BuildReportOutputPath,
                RetroSharp.MasterSystem.MasterSystemBuildReportProjection.Serialize(result, profile, BuildDiagnostics.PlaceStorage(buildInput.PrimaryPath, buildInput.SourcePaths)));
            outputs.Add(new WrittenOutput($"{profile.DisplayName} build report", buildInput.BuildReportOutputPath) { Summary = result.RuntimeArithmetic?.Summary() });
        }
        if (buildInput.CapacityReport)
        {
            var capacity = RetroSharp.MasterSystem.MasterSystemCapacityReportProjection.Create(result, profile);
            stdout.WriteLine(RetroSharp.MasterSystem.MasterSystemCapacityReportProjection.Serialize(capacity));
            warnings.AddRange(result.Locations.Place(RetroSharp.MasterSystem.MasterSystemCapacityReportProjection.WarningMessages(capacity)
                .Select(message => RetroSharp.Core.Diagnostics.Warning(RetroSharp.Core.DiagnosticCodes.CapacityNearLimit, message))));
        }
    }

    private static void ClaimOutputPaths(
        HashSet<string> claimedOutputs,
        RetroSharpBuildInput buildInput,
        string effectiveRomPath,
        IReadOnlyList<SdkDeclaredSidecar> sidecars)
    {
        Claim(effectiveRomPath, "ROM", sidecarOwner: null);
        if (buildInput.RuntimeAbiOutputPath is not null)
        {
            Claim(buildInput.RuntimeAbiOutputPath, "--runtime-abi-out", sidecarOwner: null);
        }

        if (buildInput.SymbolsOutputPath is not null)
        {
            Claim(buildInput.SymbolsOutputPath, "--symbols-out", sidecarOwner: null);
        }

        if (buildInput.BuildReportOutputPath is not null)
        {
            Claim(buildInput.BuildReportOutputPath, "--build-report-out", sidecarOwner: null);
        }

        foreach (var sidecar in sidecars)
        {
            Claim(BuildOutputWriter.SidecarOutputPath(effectiveRomPath, sidecar.Suffix), $"sidecar '{sidecar.Suffix}'", sidecar.Owner);
        }

        void Claim(string path, string what, string? sidecarOwner)
        {
            if (claimedOutputs.Add(Path.GetFullPath(path)))
            {
                return;
            }

            if (sidecarOwner is not null)
            {
                SdkPluginHooks.Contract(
                    sidecarOwner,
                    () => throw new SdkPluginContractException($"Output path '{path}' for {what} collides with another build output."));
            }

            throw new OutputPathCollisionException(
                $"Multiple outputs resolve to the same path '{path}'. Specify distinct output paths or build one target with --target.");
        }
    }

    private static IReadOnlyList<(string Suffix, string FinalPath, SdkPluginSidecar Content)> RenderPluginSidecars(
        string effectiveRomPath,
        string targetId,
        IReadOnlyList<SdkPluginMemoryRegion> regions,
        Func<IReadOnlyDictionary<string, ushort>> buildSymbols,
        SdkTrackedStorageBindings trackedStorage,
        IReadOnlyList<SdkDeclaredSidecar> sidecars,
        IReadOnlyDictionary<string, SdkPluginLinkedStorage> libraryStorage) =>
        [
            .. SdkTrackedStorageResolver.RenderSidecars(
                targetId,
                Path.GetFileName(effectiveRomPath),
                regions,
                buildSymbols,
                trackedStorage,
                sidecars,
                libraryStorage)
                .Select(entry => (entry.Suffix, BuildOutputWriter.SidecarOutputPath(effectiveRomPath, entry.Suffix), entry.Content)),
        ];

    // Writes each sidecar, a file of text or a directory of files, staged when the build stages its outputs.
    private static void WritePluginSidecars(
        IReadOnlyList<(string Suffix, string FinalPath, SdkPluginSidecar Content)> renderedSidecars,
        List<(string Staged, string Final)>? stagedOutputs,
        List<WrittenOutput> outputs)
    {
        foreach (var (suffix, finalSidecarPath, content) in renderedSidecars)
        {
            var path = finalSidecarPath;
            if (stagedOutputs is not null)
            {
                path = finalSidecarPath + ".retrosharp-stage-" + Guid.NewGuid().ToString("N");
                stagedOutputs.Add((path, finalSidecarPath));
            }

            if (content.Files is { } files)
            {
                // Every copy is read, through InputFiles, before the directory is replaced, which may hold one.
                BuildOutputWriter.ReplaceDirectory(path, [.. files.Select(file => (file.Path, file.Source is { } source
                    ? RetroSharp.Core.InputFiles.ReadAllBytes(source)
                    : BuildOutputWriter.Utf8.GetBytes(file.Text!)))]);
            }
            else
            {
                BuildOutputWriter.WriteText(path, content.Text!);
            }

            outputs.Add(new WrittenOutput($"{suffix} sidecar", finalSidecarPath) { SidecarSuffix = suffix });
        }
    }

    private sealed class OutputPathCollisionException(string message) : Exception(message);
}
