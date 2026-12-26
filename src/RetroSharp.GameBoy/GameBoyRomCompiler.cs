using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;

namespace RetroSharp.GameBoy;

public static class GameBoyRomCompiler
{
    public static byte[] CompileSource(
        ITargetFrontend frontend,
        SdkProjectSources source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        MachineExtensionSet<GameBoyMachineExtension>? machineExtensions = null)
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

    internal static GameBoyRomBuildResult CompileSourceWithReport(
        ITargetFrontend frontend,
        SdkProjectSources source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        byte[]? payloadOverride = null,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
        Action<IReadOnlyList<Diagnostic>>? onFrontendWarnings = null,
        MachineExtensionSet<GameBoyMachineExtension>? machineExtensions = null) =>
        CompileSourceWithProgramCapacity(
            frontend,
            source,
            Z80FamilyProgramCapacity.Cartridge,
            baseDirectory,
            sdkLibraryRegistry,
            sdkLibraryImports,
            sdkPluginRegistry,
            payloadOverride,
            generatedRomTablesOverride,
            assetImports,
            projectImmutableData,
            onFrontendWarnings,
            machineExtensions);

    /// <summary>
    /// Compiles with a lowered program capacity, so that a test crosses banks whatever the size of
    /// the generated code (#1298). Games always build with the cartridge's capacity; the command line
    /// calls <see cref="CompileSourceWithReport"/>, whose signature does not mention it.
    /// </summary>
    internal static GameBoyRomBuildResult CompileSourceWithProgramCapacity(
        ITargetFrontend frontend,
        SdkProjectSources source,
        Z80FamilyProgramCapacity programCapacity,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null,
        byte[]? payloadOverride = null,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride = null,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports = null,
        IReadOnlyList<ProjectImmutableDataTable>? projectImmutableData = null,
        Action<IReadOnlyList<Diagnostic>>? onFrontendWarnings = null,
        MachineExtensionSet<GameBoyMachineExtension>? machineExtensions = null)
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
            onFrontendWarnings,
            machineExtensions);
        return SharedBodyCompilation.WhereTheyFit(sharedBodyRoom =>
        {
            var videoProgram = MaterializeVideoProgram(prepared, generatedRomTablesOverride, sharedBodyRoom, machineExtensions);
            RequireSpritesFit(videoProgram);
            return GameBoyRomBuilder.BuildWithReport(videoProgram, payloadOverride, programCapacity) with
            {
                Sidecars = prepared.Sidecars,
                TrackedStorage = prepared.TrackedStorage,
                LibraryStorage = videoProgram.LibraryStorage,
            };
        });
    }

    internal static GameBoyVideoProgram PrepareVideoProgram(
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
        MachineExtensionSet<GameBoyMachineExtension>? machineExtensions = null) =>
        MaterializeVideoProgram(
            PrepareFrontend(
                frontend,
                source,
                baseDirectory,
                sdkLibraryRegistry,
                sdkLibraryImports,
                sdkPluginRegistry,
                assetImports,
                projectImmutableData,
                machineExtensions: machineExtensions),
            generatedRomTablesOverride,
            sharedBodyRoom,
            machineExtensions);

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
        MachineExtensionSet<GameBoyMachineExtension>? machineExtensions = null) =>
        frontend.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = sdkLibraryRegistry,
            LibraryImports = sdkLibraryImports,
            PluginRegistry = sdkPluginRegistry,
            AssetImports = assetImports,
            ProjectImmutableData = projectImmutableData,
            InlineIntrinsicBytes = machineExtensions?.InlineIntrinsicBytes(),
            OnWarnings = onFrontendWarnings,
        }).WithBatteryRamBytes(GameBoyTarget.Capabilities.BatteryRamBytes);

    internal static GameBoyVideoProgram MaterializeVideoProgram(
        IFrontendProgram prepared,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable>? generatedRomTablesOverride,
        SharedBodyRoom sharedBodyRoom,
        MachineExtensionSet<GameBoyMachineExtension>? machineExtensions = null)
    {
        prepared.PrepareExtensions(machineExtensions?.Extensions ?? []);
        var videoProgram = prepared.Locations.Read(() => GameBoyVideoProgram.FromPreparedProgram(
            prepared,
            generatedRomTablesOverride ?? prepared.GeneratedRomTables,
            sharedBodyRoom,
            machineExtensions));
        videoProgram.Locations = prepared.Locations;
        return videoProgram;
    }

    private static void RequireSpritesFit(GameBoyVideoProgram videoProgram)
    {
        foreach (var extension in videoProgram.MachineExtensions.Extensions)
        {
            extension.RequireSpritesFit(videoProgram.ObjectPatterns);
        }
    }
}

internal sealed partial class GameBoyVideoProgram
{
    /// <summary>The language warnings of the program, which the build report lists first.</summary>
    internal IReadOnlyList<Diagnostic> LanguageWarnings { get; private set; } = [];

    internal ProgramLocations Locations { get; set; } = ProgramLocations.None;

    // The registered machine extensions publish their linked storage for tools.
    internal IReadOnlyDictionary<string, RetroSharp.Sdk.Plugin.SdkPluginLinkedStorage> LibraryStorage =>
        Z80FamilyMachineExtensionDispatch.PublishStorage<GameBoyMachineExtension, GameBoyLoweringContext>(
            MachineExtensions,
            new Z80FamilyStoragePublicationContext(
                GameBoySymbolFileProjection.Regions.Single(),
                hasMultiMap: BackgroundImage.Activations is not null,
                hasOriginOffset: BackgroundImage.UsesOriginOffset));

    /// <summary>Whether the program writes shadow OAM entries directly through <c>sprite_entry_set</c> (#4823).</summary>
    internal bool WritesSpriteEntries => writesSpriteEntries ??=
        TargetIntrinsicResolver.Calls(Functions, TargetIntrinsics, TargetIntrinsicOperation.SetSpriteEntry);

    private bool? writesSpriteEntries;

    /// <summary>Whether the program writes background scroll through <c>vblank_scroll_set</c> (#4818).</summary>
    internal bool SetsVBlankScroll => setsVBlankScroll ??=
        TargetIntrinsicResolver.Calls(Functions, TargetIntrinsics, TargetIntrinsicOperation.SetScroll);

    private bool? setsVBlankScroll;

    internal bool UploadsTiles => uploadsTiles ??=
        TargetIntrinsicResolver.Calls(Functions, TargetIntrinsics, TargetIntrinsicOperation.UploadTiles);

    private bool? uploadsTiles;

    /// <summary>Whether the program writes or reads palette registers through <c>vblank_palette_write</c> or <c>vblank_palette_read</c> (#4825, #4952).</summary>
    internal bool WritesPalette => writesPalette ??= TargetIntrinsicResolver.UsesPalette(Functions, TargetIntrinsics);

    private bool? writesPalette;

    /// <summary>Whether the program waits for frames, so it has a frame boundary.</summary>
    internal bool WaitsForFrames => waitsForFrames ??=
        TargetIntrinsicResolver.Calls(Functions, TargetIntrinsics, TargetIntrinsicOperation.WaitVBlank);

    private bool? waitsForFrames;

    internal CellWriteUsage CellWrites => BackgroundImage.CellWrites
        ?? (cellWrites ??= CellWriteUsage.FromIntrinsics(MainBlock, Functions, SharedBodyPlan, ResourceDeclarations, TargetIntrinsics));

    private CellWriteUsage? cellWrites;

    /// <summary>
    /// The tenant of the object pattern memory (<see cref="IGameBoyObjectPatterns"/>): the library that compiles the
    /// program's object art and places it after the background's tiles, or none.
    /// </summary>
    public required IGameBoyObjectPatterns ObjectPatterns { get; init; }

    public int FirstSpriteTile => ObjectPatterns.FirstTile;

    public bool UsesSplitVideoTileRegions => ObjectPatterns.Splits;

    public int SpriteTileCount => ObjectPatterns.TileCount;

    /// <summary>The numbers of the background's tiles beside the program's sprite tiles (#4485).</summary>
    internal GameBoyBackgroundTiles BackgroundTiles => GameBoyBackgroundTiles.Beside(SpriteTileCount);

    public required ProgramFunctions Functions { get; init; }

    public required IReadOnlyDictionary<string, EnumSyntax> Enums { get; init; }

    public required IReadOnlyDictionary<string, StructSyntax> Structs { get; init; }

    /// <summary>What the program's declarations are, which a message spells them by.</summary>
    public required IReadOnlyList<DeclarationSymbol> Declarations { get; init; }

    /// <summary>The group of the storage report each type is in (<see cref="SdkProgramIndex.StorageGroupTypes"/>).</summary>
    public required IReadOnlyDictionary<string, UserStorageGroup> StorageGroupTypes { get; init; }

    /// <summary>The build's ROM tables, those the machine extensions fill from the setup's import among them.</summary>
    public IReadOnlyDictionary<string, CompilerGeneratedRomTable> GeneratedRomTables { get; private set; } = new Dictionary<string, CompilerGeneratedRomTable>();

    public BankReadWork BankReadWork { get; private set; } = BankReadWork.Empty;

    public required BlockSyntax MainBlock { get; init; }

    public required TargetIntrinsicCatalog TargetIntrinsics { get; init; }

    public required SdkResourceDeclarationRegistry ResourceDeclarations { get; init; }

    public required SharedBodyPlan SharedBodyPlan { get; init; }

    /// <summary>What the compiler chose for each void function with two copies or more, named as its author spells it.</summary>
    public required IReadOnlyList<SharedBodyChoice> SharedBodies { get; init; }

    public MachineExtensionSet<GameBoyMachineExtension> MachineExtensions { get; init; } = MachineExtensionSet<GameBoyMachineExtension>.Empty;



    internal static GameBoyVideoProgram FromPreparedProgram(
        IFrontendProgram prepared,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable> generatedRomTables,
        SharedBodyRoom sharedBodyRoom = SharedBodyRoom.All,
        MachineExtensionSet<GameBoyMachineExtension>? machineExtensions = null)
    {
        var programIndex = prepared.ProgramIndex;
        var targetIntrinsics = prepared.TargetIntrinsics;
        var resourceDeclarations = prepared.ResourceDeclarations;
        programIndex.Require();
        var main = programIndex.Main!;
        var functions = programIndex.Functions;
        var enums = programIndex.Enums;
        var structs = programIndex.Structs;
        var (sharedBodyPlan, sharedBodies) = prepared.PlanSharedBodies(
            programIndex,
            new(Z80FamilyWindowedBankingModel.SubroutineCallCycles),
            sharedBodyRoom,
            generatedRomTables.Keys);
        var fullBaseDirectory = Path.GetFullPath(prepared.BaseDirectory ?? Directory.GetCurrentDirectory());
        var extensions = machineExtensions ?? MachineExtensionSet<GameBoyMachineExtension>.Empty;
        GameBoyVideoProgram Build(bool padsAnimatedTiles)
        {
            // A tenant for each run of the setup, which places the patterns as that run's background grows.
            var objectPatterns = extensions.SelectSingleOrDefault(
                extension => extension.CreateObjectPatterns(new GameBoyObjectPatternSetup(
                    main.Block,
                    functions,
                    sharedBodyPlan,
                    targetIntrinsics,
                    resourceDeclarations,
                    fullBaseDirectory,
                    GameBoyObjectPatternWindow.FirstPatternTile)), "Game Boy object patterns")
                ?? new GameBoyNoObjectPatterns(GameBoyObjectPatternWindow.FirstPatternTile);
            var built = new GameBoyVideoProgram
            {
                LanguageWarnings = [.. prepared.Warnings, .. objectPatterns.Warnings],
                ObjectPatterns = objectPatterns,
                Functions = functions,
                Enums = enums,
                Structs = structs,
                Declarations = programIndex.Declarations,
                StorageGroupTypes = programIndex.StorageGroupTypes,
                MainBlock = main.Block,
                TargetIntrinsics = targetIntrinsics,
                ResourceDeclarations = resourceDeclarations,
                SharedBodyPlan = sharedBodyPlan,
                SharedBodies = sharedBodies,
                MachineExtensions = extensions,
            };

            // The background the libraries' static setup lays out beside the object patterns (#4971): blank without one,
            // whose boot loads no background tile.
            var setup = new GameBoyBackgroundSetup(
                fullBaseDirectory,
                objectPatterns,
                padsAnimatedTiles);
            var image = extensions.SelectSingleOrDefault(
                extension => extension.CreateBackgroundImage(setup), "Game Boy background image")
                ?? GameBoyBackgroundImage.Blank;
            built.backgroundImage = image;
            built.LanguageWarnings = [.. built.LanguageWarnings, .. image.Warnings];
            return built;
        }

        // Whether the background splits is known once the setup has loaded every tile, so the setup runs again, with
        // the animated tiles padded, where it splits with one spanning tiles 127 and 128
        // (GameBoyBackgroundSetup.PadsAnimatedTiles).
        var result = Build(padsAnimatedTiles: false);
        if (result.UsesSplitVideoTileRegions && result.BackgroundImage.AnimatedTileSpans(GameBoyBackgroundTiles.SignedHigh))
        {
            result = Build(padsAnimatedTiles: true);
        }

        foreach (var extension in extensions.Extensions)
        {
            extension.ValidateVideo();
        }

        // The tables the libraries' extensions fill from the setup's import, then the tables and the bank reads, which
        // the ROM lays out.
        var tables = new Dictionary<string, CompilerGeneratedRomTable>(generatedRomTables, StringComparer.Ordinal);
        foreach (var table in GameBoyImportedRomTables.FillAll(extensions, prepared.ImportedRomTables, result.BackgroundImage))
        {
            tables.Add(table.FunctionName, table);
        }

        result.GeneratedRomTables = CompilerGeneratedRomTable.Validate(tables, functions, enums);
        result.BankReadWork = BankReadWork.Find(functions, targetIntrinsics, resourceDeclarations, result.GeneratedRomTables, prepared.ImportedRomTables);
        return result;
    }

    private GameBoyBackgroundImage? backgroundImage;

    /// <summary>The background the setup leaves the boot to load, which the ROM reads of it.</summary>
    internal GameBoyBackgroundImage BackgroundImage =>
        backgroundImage ?? throw new InternalCompilerError("The Game Boy reads its background image before the setup has run.");
}
