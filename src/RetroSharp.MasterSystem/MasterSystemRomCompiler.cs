namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;

/// <summary>A compiled Master System ROM and the warnings about what its assets and input lost.</summary>
public sealed record MasterSystemCompileResult(byte[] Rom, IReadOnlyList<Diagnostic> Warnings)
{
    /// <summary>Where the warnings that no line causes go.</summary>
    public ProgramLocations Locations { get; init; } = ProgramLocations.None;

    /// <summary>The post-link sidecars declared by plugin analyzers in the kept analysis run.</summary>
    internal IReadOnlyList<SdkDeclaredSidecar> Sidecars { get; init; } = [];

    /// <summary>The RAM the libraries' lowering keeps and publishes for tools, by name (SdkPluginLinkedOutput.LibraryStorage).</summary>
    internal IReadOnlyDictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage> LibraryStorage { get; init; } = new Dictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage>();

    internal SdkTrackedStorageBindings TrackedStorage { get; init; } = SdkTrackedStorageBindings.Empty;

    // Where the program's variables live, for runtime oracles.
    internal IReadOnlyList<MasterSystemRuntimeUserVariable> UserVariables { get; init; } = [];

    // The tenant of the sprite patterns, which knows the sprite art as the sprite pattern table lays it out, for runtime oracles.
    internal IMasterSystemObjectPatterns ObjectPatterns { get; init; } = new MasterSystemNoObjectPatterns();

    /// <summary>The runtime multiply, divide and shift loops the program emits, priced at their worst case.</summary>
    internal RuntimeArithmeticReport? RuntimeArithmetic { get; init; }

    /// <summary>The locals the compiler allocated for constructs it declared storage for.</summary>
    internal IReadOnlyList<CompilerStorageSlot> CompilerStorage { get; init; } = [];

    /// <summary>The glyphs each font loads for the setup's prints, and their bytes.</summary>
    internal IReadOnlyList<BuildReportFont> Fonts { get; init; } = [];

    /// <summary>The sections the machine extensions add to the build report, which lists them as they are.</summary>
    internal IReadOnlyList<BuildReportSection> ExtensionSections { get; init; } = [];

    /// <summary>The scenes whose tiles show in the sprite palette (#4157).</summary>

    /// <summary>The cartridge RAM the build selected for a program that saves, and what it keeps there; null without one.</summary>
    internal BatteryRamUse? BatteryRam { get; init; }

    /// <summary>What the compiler chose for each void function with two copies or more: one shared body, or why not.</summary>
    internal IReadOnlyList<SharedBodyChoice> SharedBodies { get; init; } = [];

    // Where its labels sit in its code, for the build report.
    internal MasterSystemCodeMap? CodeMap { get; init; }

    // The user-local reserve's high-water mark, for the capacity report.
    internal int UserLocalBytes { get; init; }

    // The bytes allocated from the second user RAM region (user-storage), for the capacity report.
    internal int UserStorageBytes { get; init; }

    // The user-storage reserve left once the libraries reserved their RAM blocks from its start, for the capacity report.
    internal RuntimeRamRange UserStorageRange { get; init; } = MasterSystemRuntimeMemoryLayout.UserStorage;

    // The RAM blocks the libraries reserved, each under the library that reserved it, for the capacity and build reports.
    internal IReadOnlyList<ReservedRamBlock> LibraryRam { get; init; } = [];

    // The debugger symbols of the libraries' RAM blocks, for the symbol file.
    internal IReadOnlyList<(string Name, ushort Address)> LibraryRamSymbols { get; init; } = [];

    // The runtime ABI addresses of the libraries' RAM blocks' named offsets.
    internal IReadOnlyList<RuntimeAbiAddress> LibraryRamAbiAddresses { get; init; } = [];

    // What each variable is for, by its name, for the capacity report.
    internal IReadOnlyDictionary<string, StorageOrigin> StorageOrigins { get; init; } = new Dictionary<string, StorageOrigin>(StringComparer.Ordinal);

    // The limits the libraries' state holds the program to, with what it uses, for the capacity report.
    internal IReadOnlyList<(CapacityLimit Limit, int Used)> LibraryCapacityLimits { get; init; } = [];

    // What the capacity report says of the libraries' state.
    internal IReadOnlyList<string> LibraryCapacityNotes { get; init; } = [];
}

public static class MasterSystemRomCompiler
{
    public static byte[] CompileSource(
        ITargetFrontend frontend,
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
            frontend,
            source,
            baseDirectory,
            sdkLibraryRegistry,
            sdkLibraryImports,
            sdkPluginRegistry,
            assetImports,
            projectImmutableData,
            profile,
            machineExtensions: machineExtensions).Rom;

    public static MasterSystemCompileResult CompileSourceWithReport(
        ITargetFrontend frontend,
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
        CompileSourceWithProgramCapacity(
            frontend,
            source,
            Z80FamilyProgramCapacity.Cartridge,
            baseDirectory,
            sdkLibraryRegistry,
            sdkLibraryImports,
            sdkPluginRegistry,
            assetImports,
            projectImmutableData,
            profile,
            onFrontendWarnings,
            machineExtensions);

    /// <summary>
    /// Compiles with a lowered program capacity, so that a test crosses banks whatever the size of
    /// the generated code (#1298). Games always build with the cartridge's capacity.
    /// </summary>
    internal static MasterSystemCompileResult CompileSourceWithProgramCapacity(
        ITargetFrontend frontend,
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
        MachineExtensionSet<MasterSystemMachineExtension>? machineExtensions = null)
    {
        profile ??= MasterSystemProfile.MasterSystem;
        var prepared = frontend.Prepare(new FrontendRequest(
            source,
            profile.Intrinsics,
            profile.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = sdkLibraryRegistry,
            LibraryImports = sdkLibraryImports,
            PluginRegistry = sdkPluginRegistry,
            AssetImports = assetImports,
            ProjectImmutableData = projectImmutableData,
            InlineIntrinsicBytes = machineExtensions?.InlineIntrinsicBytes(),
            OnWarnings = onFrontendWarnings,
        }).WithBatteryRamBytes(profile.Capabilities.BatteryRamBytes);
        // The static setup is materialized for each attempt: the program's operations plan sprites and the camera in it.
        var normal = SharedBodyCompilation.WhereTheyFit(room => Compile(room, 0));
        // Try the lower price only if projected savings can cross
        // the next cartridge boundary. The linker decides whether they did.
        if (normal.CodeMap?.BytesToSmallerRom is not int excess ||
            normal.SharedBodies.Sum(choice => choice.CompactSaving()) < excess)
        {
            return normal;
        }
        // Try the largest saving first when it can cover the whole
        // gap. Keep smaller hot helpers inline if this suffices.
        var largest = normal.SharedBodies.Max(choice => choice.CompactSaving());
        if (largest >= excess && TrySmaller(checked((int)largest)) is { } focused)
        {
            return focused;
        }
        return TrySmaller(0) ?? normal;

        MasterSystemCompileResult? TrySmaller(int minimumSaving)
        {
            try
            {
                var compact = Compile(SharedBodyRoom.Compact, minimumSaving);
                return compact.Rom.Length < normal.Rom.Length ? compact : null;
            }
            catch (CompilerDiagnosticException failure) when (failure.Diagnostics.All(d =>
                d.Code is DiagnosticCodes.TargetCapacityExceeded or DiagnosticCodes.TargetLinkError))
            {
                // A different resource may run out on this attempt.
                // Keep the remaining choices, including the ordinary build.
                return null;
            }
        }

        MasterSystemCompileResult Compile(SharedBodyRoom sharedBodyRoom, int minimumSaving)
        {
            var index = prepared.ProgramIndex;
            index.Require();
            var main = index.Main!.Block;
            var targetIntrinsics = prepared.TargetIntrinsics;
            var (sharedBodyPlan, sharedBodies) = prepared.PlanSharedBodies(
                index,
                new(Z80FamilyWindowedBankingModel.SubroutineCallCycles),
                sharedBodyRoom,
                prepared.GeneratedRomTables.Keys, minimumSaving);
            var program = new Z80FamilyLanguageProgram(
                index.Functions,
                index.Enums,
                index.Structs,
                prepared.GeneratedRomTables,
                targetIntrinsics,
                sharedBodyPlan,
                index.Declarations,
                index.StorageGroupTypes);
            var extensions = machineExtensions ?? MachineExtensionSet<MasterSystemMachineExtension>.Empty;
            prepared.PrepareExtensions(extensions.Extensions);
            // A tenant for each attempt, which places the sprite patterns before the scenes take the sprite palette's free
            // entries (#4157).
            var objectPatterns = extensions.SelectSingleOrDefault(
                extension => extension.CreateObjectPatterns(new MasterSystemObjectPatternSetup(
                    main,
                    program.Functions,
                    program.SharedBodyPlan,
                    targetIntrinsics,
                    prepared.ResourceDeclarations,
                    prepared.BaseDirectory,
                    profile)), "Master System object patterns")
                ?? new MasterSystemNoObjectPatterns();
            // The background the libraries' static setup lays out beside the object patterns: blank without one.
            var backgroundSetup = new MasterSystemBackgroundSetup(profile, prepared.BaseDirectory, objectPatterns);
            var background = prepared.Locations.Read(() => extensions.SelectSingleOrDefault(
                extension => extension.CreateBackgroundImage(backgroundSetup), "Master System background image")
                ?? MasterSystemBackgroundImage.Blank(profile));
            if (prepared.ImportedRomTables.Count != 0)
            {
                var tables = new Dictionary<string, CompilerGeneratedRomTable>(prepared.GeneratedRomTables, StringComparer.Ordinal);
                foreach (var table in prepared.ImportedRomTables)
                {
                    var owner = extensions.Extensions.SingleOrDefault(extension => extension.Id == table.Library);
                    if (owner is null) continue;
                    SdkPluginHooks.Contract($"The {profile.DisplayName} machine extension '{owner.Id}'", () =>
                    {
                        if (owner.FillImportedRomTable(table) is { } bytes)
                        {
                            tables.Add(table.Name, table.Fill(bytes));
                        }
                    });
                }

                program = program with { GeneratedRomTables = tables };
            }

            var runtimeWarnings = new List<Diagnostic>();
            var setup = new MasterSystemRuntimeSetup(profile, background, objectPatterns, runtimeWarnings.Add);
            // After the overlay's setup: the sprites it takes leave fewer for the draws (#3241).
            foreach (var extension in extensions.Extensions)
            {
                extension.RequireSpritesFit(objectPatterns);
            }
            var rom = MasterSystemRomBuilder.Build(program, prepared.ResourceDeclarations, setup, main, programCapacity, out var emission, machineExtensions, prepared.ImportedRomTables);
            return new MasterSystemCompileResult(rom, [
                .. prepared.Warnings,
                .. objectPatterns.Warnings,
                .. background.Warnings,
                .. runtimeWarnings,
            ])
            {
                Locations = prepared.Locations,
                Sidecars = prepared.Sidecars,
                TrackedStorage = prepared.TrackedStorage,
                LibraryStorage = Z80FamilyMachineExtensionDispatch.PublishStorage<MasterSystemMachineExtension, MasterSystemLoweringContext>(
                    machineExtensions,
                    new Z80FamilyStoragePublicationContext(
                        MasterSystemSymbolFileProjection.Regions.Single(),
                        hasMultiMap: background.ActivatesMaps)),
                UserVariables = emission.UserVariables,
                ObjectPatterns = objectPatterns,
                RuntimeArithmetic = RuntimeArithmeticReport.Create(emission.ArithmeticSequences, MasterSystemRuntimeArithmeticCosts.Table),
                CompilerStorage = emission.CompilerStorage,
                Fonts = background.Fonts,
                ExtensionSections = [.. extensions.Extensions.SelectMany(extension => extension.ReportSections(objectPatterns))],
                SharedBodies = sharedBodies,
                CodeMap = emission.CodeMap,
                UserLocalBytes = emission.UserLocalBytes,
                UserStorageBytes = emission.UserStorageBytes,
                UserStorageRange = emission.UserStorageRange,
                LibraryRam = emission.LibraryRam,
                LibraryRamSymbols = emission.LibraryRamSymbols,
                LibraryRamAbiAddresses = emission.LibraryRamAbiAddresses,
                StorageOrigins = emission.StorageOrigins,
                BatteryRam = emission.BatteryRam,
                LibraryCapacityLimits = emission.LibraryCapacityLimits,
                LibraryCapacityNotes = emission.LibraryCapacityNotes,
            };
        }
    }
}
