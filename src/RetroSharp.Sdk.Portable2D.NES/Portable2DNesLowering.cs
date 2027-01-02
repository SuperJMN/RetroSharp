namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;

/// <summary>Portable2D's NES machine-lowering extension wired beside <c>Portable2DPlugin</c>.</summary>
public sealed partial class Portable2DNesExtension : NesMachineExtension, IPortable2DPreparation
{
    /// <summary>The policy of the NES's programs: what its background shows of a map's layers.</summary>
    public static Portable2DFrontend Frontend { get; } = new(new NesLayers());

    private Portable2DPlans plans = null!;

    void IPortable2DPreparation.Prepare(Portable2DPlans value) => plans = value;

    public const string ExtensionId = Portable2DLibrary.PluginId;

    private static readonly IReadOnlyDictionary<string, int> InlineBytes =
        SdkCameraOperations.InlineBytes(setPositionBytes: 600, applyBytes: 50);

    private static readonly IReadOnlyList<NesAbiConstantGroup> AbiGroups =
    [
        new("packed camera", typeof(NesPackedCameraRuntime), [typeof(byte), typeof(ushort), typeof(int)]),
    ];

    private Portable2DNesBackgroundSetup? currentBackground;
    private INesRomDataAllocator? romData;
    private INesRamAllocator? ramAllocator;
    private Portable2DNesRam ram = new(new());
    private Portable2DNesCamera? camera;
    private Portable2DNesTileChanges? tileChanges;
    private Portable2DNesCollision? collision;
    private Portable2DNesTilemapWrites? tilemapWrites;
    private Portable2DNesScenePage? scenePage;
    private Portable2DNesSprites? sprites;
    private Portable2DNesSpriteEffects? spriteEffects;
    private Portable2DNesAudio? audio;
    // Whether the last link attempt took the audio's streams as R7 bank segments.
    private bool banksAudio;

    private Portable2DNesWorldActivationEmitter WorldActivation => new(ram);

    public override string Id => ExtensionId;

    public override IReadOnlyDictionary<string, int> InlineIntrinsicBytes => InlineBytes;

    public override IReadOnlyList<NesAbiConstantGroup> AbiConstantGroups => AbiGroups;

    public override IEnumerable<string> ReportedFixedSymbolLabels =>
    [
        NesWorldPackRuntimeEmitter.WorldPackValidateLabel,
        NesWorldPackRuntimeEmitter.WorldPackVisualLookupLabel,
        NesWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel,
        NesWorldPackRuntimeEmitter.WorldPackReadByteLabel,
        NesWorldPackRuntimeEmitter.WorldPackInitializeLabel,
        NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel,
        NesPackedCameraRuntimeEmitter.WorldPackCommitEdgeLabel,
        NesPackedCameraRuntimeEmitter.WorldPackReleaseReversedEdgeLabel,
        Portable2DNesWorldActivationEmitter.ReadIndexedHelperLabel,
        Portable2DNesWorldActivationEmitter.ReadPointerHelperLabel,
        Portable2DNesHeldPlaceEmitter.PlaceHeldCameraLabel,
        Portable2DNesCamera.ColumnLeadFillLabel,
    ];

    public override void ValidateProgram(NesProgramValidationContext context) =>
        Portable2DNesWorldActivationCommitBudget.RequireFits(context);

    private Portable2DNesSpritePatterns patterns = null!;
    private readonly Dictionary<(SdkProgramIndex, SharedBodyPlan), (Sdk2DProgram Operations, SdkRuntimeTilemapSets Writes)> programs = [];
    private IReadOnlySet<Sdk2DCallSite> restarts = new HashSet<Sdk2DCallSite>();
    private Sdk2DCallReader calls = null!;
    private ProgramFunctions functions = null!;
    private IReadOnlyList<SpriteDraw> draws = [];

    internal Sdk2DProgram Operations { get; private set; } = null!;

    // A move in an arm discarded by helper expansion needs neither camera RAM nor scroll publication.
    private bool HasCamera => SdkCameraInit.HasCamera(Operations.CameraProgram, Operations.CollisionProgram);

    public override INesObjectPatterns CreateObjectPatterns(NesObjectPatternSetup setup)
    {
        programs.Clear();
        return patterns = new Portable2DNesSpritePatterns(setup, plans);
    }

    // The NES places palettes before substituting their values and can change shared bodies or the
    // battery partition on a link retry. Each such plan has its own streams, selected before RAM layout.
    public override CellWriteUsage? SelectProgram(SdkProgramIndex program, SharedBodyPlan sharedBodies, bool switchesMaps)
    {
        functions = program.Functions;
        var key = (program, sharedBodies);
        if (!programs.TryGetValue(key, out var selected))
        {
            var operations = Portable2DAnalysis.CollectProgram(
                program.Main!.Block,
                functions,
                NesTarget.Capabilities,
                sharedBodies,
                patterns.Collection with { Declarations = program.Declarations },
                patterns.FrameRegions,
                plans.Setup);
            selected = (operations, plans.CellWrites(program.Main.Block, functions, patterns.Collection.ResourceDeclarations));
            programs.Add(key, selected);
        }

        Operations = selected.Operations;
        patterns.Select(Operations);
        stepsAnimatedTiles = Tiled.SdkAnimationTimers.HasTimers(program);
        Background.TilemapSets = selected.Writes;
        objectsToHide = patterns.PlanObjects(program.Main!.Block, functions, sharedBodies);
        draws = Operations.EachOnce().ToArray();
        restarts = SdkCameraInit.Restarts(Operations.CameraProgram, switchesMaps);
        return selected.Writes.Queue;
    }

    // A band spans pairs of colour rows and may include the partial row under a scrolling playfield.
    private (int Rows, SourceSpan At)? TransferBand()
    {
        if (Background.TilemapSets.PageBandCall is not { } page)
        {
            return null;
        }

        var playfield = Background.KeptCells.HudTop;
        var (rows, at) = Background.StaticSetupPlan.CoverRows is { } covers ? covers.MostBand(playfield) ?? (0, page) : (playfield - 1, page);
        // A box that covers the HUD's rows too runs its band to the screen's last row (#4283).
        var hud = Background.StaticSetupPlan.CoversHud ? Background.KeptCells.Screen.Height - playfield : 0;
        return (rows + 2 + hud, at);
    }

    public override void EnterForBody(ForSyntax loop) => calls.EnterLoop(loop);

    public override void LeaveForBody() => calls.LeaveLoop();

    public override void EnterExpandedCall(FunctionCall call, FunctionSyntax function) => calls.EnterExpandedCall(call, function);

    public override void LeaveExpandedCall() => calls.LeaveExpandedCall();

    public override IEnumerable<BuildReportSection> ReportSections(INesObjectPatterns objectPatterns, NesScreenSplit? split)
    {
        var background = Background.Image.Runtime;
        var patterns = Portable2DNesSpritePatterns.Of(objectPatterns);
        var hud = patterns.StaticSetup.Hud;
        var sections = BuildReportSections.Of(
            split is not null
                ? hud.Report(
                    "a split of the screen, at screen rows",
                    $"the camera scrolls the map, so the MMC3's scanline interrupt at line {split.Line} shows name-table rows {split.NameTableRow} to {split.NameTableRow + split.Rows - 1}{(split.NameTableColumn == 0 ? "" : " of the right name tables")}, which the scenes leave, "
                    + $"in at most {split.FrameCycles} CPU cycles a frame; the build takes MMC3 for it")
                : hud.Report(),
            patterns.Report(
                background.SpritePalettes,
                map => background.MapOpaqueSpriteEntries.TryGetValue(map, out var count) ? count : null));
        return [.. sections, .. patterns.CharacterReport(), .. patterns.StaticSetup.LayerSections];
    }

    public override NesBackgroundImage? CreateBackgroundImage(NesBackgroundSetup setup)
    {
        currentBackground = Portable2DNesBackgroundSetup.Run(setup);
        return currentBackground.Image;
    }

    /// <summary>The static setup the library ran for the build's background, with what only the library reads of its scenes.</summary>
    internal Portable2DNesBackgroundSetup Background =>
        currentBackground
        ?? throw new InternalCompilerError("Portable2D's NES lowering was asked for before its static setup ran: the run-time compiler takes the extensions of the program it compiles.");

    private Portable2DNesScenes Scenes => Background.Scenes;

    public override INesPackedRuntimePlan CreatePackedRuntimePlan(byte[] bytes, int index)
    {
        var runtime = Background.Image.Runtime;
        var animations = runtime.PackedMap?.Animations ?? runtime.ActivatedMaps?.Animations[index].Plan;
        var start = index == 0 ? runtime.MapBandRow : runtime.ActivatedMaps!.Worlds[index].PackedWorld.BandRow;
        return NesWorldPackRuntimePlan.Create(bytes, stepsAnimatedTiles ? animations : null, start, ram.WorldPack) with
        {
            CollisionRows = () => collision?.CollisionRows,
        };
    }

    public override void AllocateRam(INesRamAllocator allocator, NesRamSetup setup)
    {
        RequireAccessibleFlags(setup);
        ramAllocator = allocator;
        ram = new Portable2DNesRam(ram.WorldPack);
        camera = null;
        tileChanges = null;
        collision = null;
        tilemapWrites = null;
        scenePage = null;
        sprites = null;
        spriteEffects = null;
        audio = null;
        if (Background.UsesAudio)
        {
            ram.ReserveAudio(allocator);
        }

        if (HasCamera)
        {
            ram.ReserveCamera(allocator);
            if (Background.Image.Schedule is { Bands: > 0 } schedule)
            {
                ram.ReserveBands(allocator, schedule, Background.Image.Bands);
            }
        }

        var showsPage = Background.TilemapSets.ShowsPage;
        var stagesColumns = setup.StagesPlainColumns || restarts.Count != 0
            || SdkFrameBoundaryProgram.PublishesPageOf(setup.WaitsForFrames, showsPage);
        ram.WorldPack.Reserve(allocator, setup, stagesColumns);
        if (showsPage)
        {
            ram.ReserveScenePage(allocator);
        }

        ram.ReserveTextCells(allocator, showsPage, Background.KeptCells);
        ram.ReserveSprites(allocator, draws.Count != 0, patterns.RecolorsObjects);
    }

    // A packed map without the streaming runtime can read flags only from a resident grid (#1504).
    private void RequireAccessibleFlags(NesRamSetup setup)
    {
        var runtime = Background.Image.Runtime;
        if (setup.UnavailableFlagGridLimit is not { } limit || !(runtime.CollectsTiles || runtime.SetsTiles)
            || runtime.MapSize is not { } map)
        {
            return;
        }

        var what = runtime.CollectsTiles ? "Scene.Collect collects" : $"{WorldTileChanges.Call} changes";
        var changes = Operations.TileChangeProgram.EachOnce();
        var at = runtime.CollectsTiles
            ? WorldRedrawTarget.CollectCall(changes)
            : WorldRedrawTarget.SetTileCall(changes, Background.Background.SetTileNames);
        throw Diagnostics.Error(
            at,
            DiagnosticCodes.SdkOperationTarget,
            $"{what} tiles of a scene the NES reads through its packed scene runtime without a camera (a scene with background animation, or a program too large for mapper 0); without a camera it reads a packed scene's collision flags only from a resident grid of at most {limit} cells of 8x8, and this scene is {map.Width}x{map.Height}, {map.Width * map.Height} cells. Follow the scene with the camera, or make it smaller.")
            .WithNotes(Background.StaticSetupPlan.SceneNotes(size => size.Width * size.Height > limit));
    }

    public override byte? FirstNameTableShownFlag => ram.ScenePage is { } page ? page.Shown.ZeroPage() : null;

    public override ushort? SplitRowsCoveredFlag => ram.TextCells is { CoversHud: true } cells ? cells.HudPage : null;

    public override NesScrollTable? ScrollTable => ram.ScrollTable;

    // The packed world's direct reads push around the plane kind test and pull only where they pushed.
    public override ushort? StackTrackedFlag => ram.WorldPack.State?.PlaneKind;

    private bool stepsAnimatedTiles;
    private int objectsToHide;

    // Runtime cell writes own the tail. With only a redraw queue the hardware cell slots are also free
    // for the selected tiles, but the queue beyond them must stay at the same address.
    private int TransferCapacity => Background.TilemapSets.Queue.IsUsed
        ? NesLoweringMemory.TransferScratch.SelectedTilesCapacityBesideTilemapWrites
        : Background.Image.Runtime.CollectsTiles || Background.Image.Runtime.SetsTiles
            ? NesLoweringMemory.TransferScratch.SelectedTilesCapacityBesideTilemapWrites + NesCellWriteQueue.Bytes
            : NesLoweringMemory.TransferScratch.SelectedTilesCapacity;

    public override int TransferScratchBytes(bool usesPackedColumns) =>
        Portable2DNesFrames.SelectedTilesTaken(
            stepsAnimatedTiles ? Background.Image.Runtime.Animations : [], usesPackedColumns, TransferCapacity);

    private long TransferCommitCycles(bool packedCamera, int capacity)
    {
        if (!stepsAnimatedTiles) return 0;
        var background = Background.Image.Runtime;
        return Portable2DNesFrames.MaximumCommitCycles(background.PackedMap?.Animations, packedCamera,
            background.ActivatedMaps, background.PackedMap?.AnimatedCollectibles, capacity);
    }

    public override NesOamHold? OamHold => ram.WorldActivation is { } activation
        ? new NesOamHold(activation.NextNameTableChunk, NesMapActivationRam.NoNameTableChunk)
        : null;

    public override IReadOnlyList<(CapacityLimit Limit, int Used)> CapacityLimits => tileChanges?.CapacityLimits ?? [];

    public override IReadOnlyList<string> CapacityNotes => tileChanges?.CapacityNotes ?? [];

    internal static NesCameraSetupContext BuildCameraSetupContext(Portable2DNesImage program, NesVideoSetup? setup)
    {
        var usePackedColumns = setup?.PackedColumns ?? false;
        var worlds = program.Runtime.ActivatedMaps;
        var map = program.Runtime.MapSize;
        return new NesCameraSetupContext(
            useFourScreenNametables: setup?.FourScreens ?? false,
            usePackedColumns: usePackedColumns,
            isPackedWorldPlaced: setup?.PackedPlaced ?? false,
            emitsColumnAnimationTables: setup?.HasTransfers ?? false,
            usesSeparateTables: setup?.SeparateTables ?? false,
            hasStraddlingVisualPlanes: setup?.Straddles ?? false,
            hasCompiledWorlds: worlds is not null,
            packsWorlds: worlds?.PacksWorlds ?? false,
            startsAboveAWorld: worlds?.StartsAboveAWorld ?? false,
            keepsActiveShape: worlds?.KeepsActiveShape ?? false,
            variableWidth: worlds?.VariableWidth ?? false,
            showsOnceVaries: worlds?.ShowsOnceVaries ?? false,
            smallestStillRingXVaries: worlds?.SmallestStillRingXVaries ?? false,
            startVaries: worlds?.StartVaries ?? false,
            startRowVaries: worlds?.StartRowVaries ?? false,
            topVaries: worlds?.TopVaries ?? false,
            holdsDisplay: worlds?.HoldsDisplay ?? false,
            holdsBootDisplay: program.HoldsBootDisplay,
            bootHoldsRendering: program.BootHoldsRendering,
            repeatsWorldVertically: program.Runtime.RepeatsVertically,
            collectsTiles: program.CollectsTiles,
            setsTiles: program.SetsTiles,
            stagesPlainColumns: program.StagesPlainColumns,
            hasScrollSplit: program.Schedule?.Split is not null,
            keepsScroll: program.Schedule is not null,
            needsVisibleTileColumnHigh: program.Runtime.NeedsVisibleTileColumnHigh,
            writesCellPalettes: setup is not null && program.WritesCellPalettes,
            collectFallbackStreamY: setup is null ? 0 : program.Runtime.FirstMap?.BandRow ?? 0,
            playfieldRows: setup is null ? 0 : program.PlayfieldRows,
            worldBandRow: program.Runtime.MapBandRow,
            singleMapWidth: map?.Width,
            singleMapHeight: map?.Height,
            columnAttributeRowCount: program.Runtime.MapColumnAttributes?.Rows.Count,
            compiledSceneWidths: worlds?.Worlds.Select(world => world.Width).ToArray(),
            compiledSceneTopYs: worlds?.Worlds.Select(world => world.TopY).ToArray(),
            compiledPackedVerticalRows: worlds?.Worlds.Select(world => world.PackedWorld.StreamY + world.PackedWorld.Height).ToArray(),
            ppuControlBase: setup?.PpuControl ?? 0x08,
            mapper0BankedStreamingFailure: setup?.BankingFailure ?? (message => new InternalCompilerError(message)),
            singleSceneRepeatsHorizontally: program.Runtime.RepeatsHorizontally,
            stagesPlainCellPalettes: program.StagesPlainCellPalettes,
            usePackedCollision: usePackedColumns && !program.UsesResidentGrid,
            worldStreamY: program.Runtime.MapStreamY,
            worldImageStartRow: program.ImageStartRow,
            packedWidth: worlds is { PacksWorlds: true } ? worlds.PackedWidth : null,
            packedHeight: worlds is { PacksWorlds: true } ? worlds.PackedHeight : null,
            scrollSplitTopScrollRow: program.Schedule?.Split?.TopScrollRow,
            scrollSplitNameTableRow: program.Schedule?.Split?.NameTableRow,
            scrollSplitNameTableColumn: program.Schedule?.Split?.NameTableColumn,
            compiledSceneRepeatsHorizontally: worlds?.Worlds.Select(world => world.RepeatsHorizontally).ToArray(),
            columnAttributeRowOffsets: program.Runtime.MapColumnAttributes?.Rows
                .Select(row => ((byte)row.LowOffset, (byte)row.HighOffset))
                .ToArray(),
            hasDrawnTilesOutsideBand: (streamY, bandRows, ringRows) =>
            {
                bool HasOutside(byte[] nt) => Enumerable.Range(0, ringRows).Any(row =>
                    (row - streamY + ringRows) % ringRows >= bandRows
                    && Enumerable.Range(0, 32).Any(col =>
                    {
                        var off = (row / NesHardwareGeometry.NameTableRows) * 0x800 + (row % NesHardwareGeometry.NameTableRows) * 32 + col;
                        return nt[off] != 0 || (off + 0x400 < nt.Length && nt[off + 0x400] != 0);
                    }));

                return worlds is not null
                    ? worlds.Worlds.Any(world => HasOutside(world.NameTables))
                    : HasOutside(program.NameTables);
            });
    }

    public override INesScrollEmitter CreateScrollEmitter(NesVideoSetup video)
    {
        var program = Background.Image;
        var setup = BuildCameraSetupContext(program, video);
        if (setup.UsePackedColumns)
        {
            ram.ReservePackedCamera(RequireRamAllocator());
        }

        calls = new Sdk2DCallReader(functions, patterns.FrameRegions, patterns.Collection);
        camera = new Portable2DNesCamera(frame, Background, setup, Operations, restarts, calls, ram, RequireRamAllocator());
        PrepareCellRedraws(new NesCellRedrawSetup(
            program.Runtime.CollectedKinds,
            video.Patterns,
            NesTarget.Capabilities.ScreenPixels.Width,
            NesHardwareGeometry.FourScreenRows,
            video.FourScreens,
            video.PackedColumns,
            program.Runtime.RepeatsVertically,
            program.StagesPlainCellPalettes,
            program.WritesCellPalettes,
            program.SetsCellPalettes,
            program.CollectsCellPalettes,
            program.CollectsTiles,
            program.SetsTiles,
            program.Runtime.ActivatedMaps is not null,
            program.Runtime.ActivatedMaps is { HasStartupWorld: false },
            video.PpuControl));
        return camera;
    }

    public override void PrepareLookups(NesVideoSetup video)
    {
        var program = Background.Image;
        var flagQuerySetup = new NesFlagQuerySetup(
            video.Patterns,
            NesTarget.Capabilities.ScreenPixels.Width,
            NesHardwareGeometry.FourScreenRows,
            program.Runtime.RepeatsVertically,
            program.Runtime.ActivatedMaps is { HasStartupWorld: false },
            usePackedCollision: video.PackedColumns && !program.UsesResidentGrid,
            shareRepeatedOperations: video.ShareOperations,
            collectsTiles: program.CollectsTiles,
            setsTiles: program.SetsTiles,
            packedPlan: video.PackedPlan,
            packedPlaced: video.PackedPlaced);
        InitializeFlagQueries(flagQuerySetup);
    }

    private void PrepareCellRedraws(NesCellRedrawSetup setup)
    {
        var activeCamera = RequireCamera();
        if (setup.CollectsTiles || setup.SetsTiles)
        {
            ram.ReserveTileChanges(RequireRamAllocator(), setup.SetsTiles);
        }

        ram.ReserveWorldActivation(RequireRamAllocator(), activeCamera.Setup);

        tileChanges = new Portable2DNesTileChanges(setup, Operations, Scenes, activeCamera, ram);
        activeCamera.AttachTileChanges(tileChanges);
    }

    public override bool EmitCellFlush(NesLoweringContext context) => RequireTileChanges(context).EmitFlush();

    public override void PrepareCellWrites(NesCellWriteSetup setup)
    {
        if (setup.SetsVBlankScroll && Background.TilemapSets.PageBandCall is { } bandCall)
        {
            throw Diagnostics.Error(bandCall, DiagnosticCodes.TargetConstructUnsupported, SdkRuntimeTilemapSets.VBlankScrollUnderBox("the NES"));
        }

        tilemapWrites = new Portable2DNesTilemapWrites(setup, calls, Scenes, RequireCamera());
        RequireCamera().AttachTilemapWrites(tilemapWrites);
        scenePage = new Portable2DNesScenePage(setup, ram, RequireCamera(), RequireTileChanges());
        if (scenePage.ShowsBand)
        {
            ram.ReserveScenePageBand(RequireRamAllocator());
        }

        RequireCamera().AttachScenePage(scenePage);
    }

    public override bool TryEmitResourceDeclarationCall(FunctionCall call, NesLoweringContext context)
    {
        RequireTilemapWrites().EmitResourceDeclarationCall(call, context);
        return true;
    }

    public override bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit, NesLoweringContext context)
    {
        RequireTilemapWrites().EmitTextSinkCall(call, emit, context);
        return true;
    }

    public override void EmitBeforeCellQueueWrite(NesLoweringContext context) =>
        tilemapWrites?.EmitBeforeCellQueueWrite(context);

    public override bool TryEmitCellWriteRoutines(NesLoweringContext context, Action emitQueueRoutines) =>
        tilemapWrites?.TryEmitRoutines(context, emitQueueRoutines) ?? false;

    public override IReadOnlyDictionary<string, SdkPluginLinkedStorage> PublishStorage(NesStoragePublicationContext context)
    {
        var published = new Dictionary<string, SdkPluginLinkedStorage>(WorldStatePublication.Published(
            context.Region,
            context.HasMultiMap ? ram.WorldActivation.Required().ActiveWorld : null,
            Scenes.CollectibleScenes,
            ram.TileChanges?.Count,
            Background.Background.SetTileNames,
            ram.Collectibles?.Bits), StringComparer.Ordinal);
        if (scenePage is { ShowsPage: true } page)
        {
            published[ScreenPublication.PageBandName] = page.Published(context.Region);
        }

        published[ScreenPublication.CameraName] = NesScreenPublication.Published(RequireCamera(), context.Region);
        return published;
    }

    private void InitializeFlagQueries(NesFlagQuerySetup setup)
    {
        var activeTileChanges = RequireTileChanges();
        collision = new Portable2DNesCollision(setup, Operations.CollisionProgram, patterns.StaticSetup.Camera, Scenes.FlagMaps, camera, activeTileChanges, romData, ram, RequireRamAllocator());
        activeTileChanges.AttachCollision(collision);
    }

    public override void EmitFlagQueryRoutines(NesLoweringContext context)
    {
        if (tileChanges is { } activeTileChanges)
        {
            activeTileChanges.AttachLoweringContext(context);
            activeTileChanges.EmitCollectibleRoutines();
        }

        RequireCollision().EmitFlagQueryRoutines(context, camera);
    }

    public override void CollectRomData(NesRomDataContext context)
    {
        romData = context.RomData;
        banksAudio = NesAudioRomData.Collect(Background.Audio, context);
        Portable2DNesWorldActivationEmitter.CollectRomData(context, Background.Image, Background.StaticSetupPlan.ReadsSceneColors);
    }

    public override int DefinePinnedMapLabels(INesCodeBuilder builder, NesResidentMapDataInput data, int startAddress) =>
        NesWorldMapDataEmitter.DefinePinnedWorldLabels(builder, data, Scenes, startAddress);

    public override void EmitPinnedMapData(INesCodeBuilder pinnedBuilder, IReadOnlyDictionary<string, ushort> fixedSymbolAddresses, NesResidentMapDataInput data) =>
        NesWorldMapDataEmitter.EmitPinnedWorldData(pinnedBuilder, fixedSymbolAddresses, data, Scenes);

    public override void EmitFixedMapData(INesCodeBuilder builder, NesResidentMapDataInput data, bool isMmc3) =>
        NesWorldMapDataEmitter.EmitFixedWorldData(builder, data, Scenes, isMmc3);

    public override void EmitBootStateInitialization(NesLoweringContext context)
    {
        tilemapWrites?.EmitBootState(context);
        WorldActivation.EmitBootStateInitialization(context);
        if (tileChanges is { } activeTileChanges)
        {
            activeTileChanges.AttachLoweringContext(context);
            activeTileChanges.EmitCollectibleInitialization();
        }
    }

    public override void EmitLateBootStateInitialization(NesLoweringContext context) =>
        RequireAudio(context)?.EmitBootState();

    public override void EmitBootHoldRelease(NesLoweringContext context) =>
        WorldActivation.EmitBootHoldRelease(context);

    public override bool HasNmiVBlankWork => Background.Image.Runtime.ActivatedMaps is not null;

    public override void EmitNmiVBlankWork(NesLoweringContext context) =>
        WorldActivation.EmitNmiQuantum(context, camera);

    public override void EmitResidentRoutines(NesLoweringContext context)
    {
        var active = RequireCamera();
        active.ConfigureSceneRowsBudget();
        RequireAudio(context)?.EmitRoutines();
        if (active.HasTileAnimation)
        {
            context.Builder.MeasureResidentRoutines("tile animation routines", () =>
                ram.WorldPack.Frames.EmitRoutines(Background.Image.Runtime, ram, TransferCapacity, active.RefreshesAnimatedRuns()));
        }

        Portable2DNesHeldPlaceEmitter.EmitSubroutine(context, camera);
        context.Builder.MeasureResidentRoutines("sprite routines", RequireSprites(context).EmitRoutines);
    }

    public override void EmitPaletteRoutines(NesLoweringContext context) =>
        context.Builder.MeasureResidentRoutines("sprite effect routines", RequireSpriteEffects(context).EmitRoutines);

    public override void EmitResidentData(NesLoweringContext context) =>
        RequireAudio(context)?.EmitData();

    public override void EmitFixedRoutines(NesLoweringContext context) =>
        WorldActivation.EmitHelpers(context, Background.StaticSetupPlan, camera);

    public override void EmitFixedData(NesLoweringContext context) =>
        WorldActivation.EmitFixedData(context, Background.StaticSetupPlan.ReadsSceneColors);

    private INesRamAllocator RequireRamAllocator() =>
        ramAllocator ?? throw new InternalCompilerError("Portable2D NES reserved RAM before the build attempt gave it an allocator.");

    private Portable2DNesCamera RequireCamera() =>
        camera ?? throw new InternalCompilerError("Portable2D NES camera lowering session has not been created.");

    private Portable2DNesTileChanges RequireTileChanges() =>
        tileChanges ?? throw new InternalCompilerError("Portable2D NES tile-change lowering session has not been prepared.");

    private Portable2DNesTileChanges RequireTileChanges(NesLoweringContext context)
    {
        var activeTileChanges = RequireTileChanges();
        activeTileChanges.AttachLoweringContext(context);
        return activeTileChanges;
    }

    // The sprites of the build attempt, over the lowering context its first sprite call brings.
    private Portable2DNesSprites RequireSprites(NesLoweringContext context) =>
        sprites ??= new Portable2DNesSprites(context, calls, draws, RequireCamera(), ram, RequireSpriteEffects(context));

    // The audio driver of the build attempt, over the lowering context its first call brings; null without audio.
    private Portable2DNesAudio? RequireAudio(NesLoweringContext context) =>
        Background.UsesAudio
            ? audio ??= new Portable2DNesAudio(context, Background.Audio, ram, banksAudio, camera?.UsesPackedCamera == true)
            : null;

    // The sprite effects of the build attempt, over the lowering context its first call brings.
    private Portable2DNesSpriteEffects RequireSpriteEffects(NesLoweringContext context) =>
        spriteEffects ??= new Portable2DNesSpriteEffects(context, ram);

    private Portable2DNesScenePage RequireScenePage() =>
        scenePage ?? throw new InternalCompilerError("Portable2D NES page lowering session has not been prepared.");

    private Portable2DNesTilemapWrites RequireTilemapWrites() =>
        tilemapWrites ?? throw new InternalCompilerError("Portable2D NES cell-write lowering session has not been prepared.");

    private Portable2DNesCollision RequireCollision() =>
        collision ?? throw new InternalCompilerError("Portable2D NES collision lowering session has not been initialized.");

    public override void ValidateNarrowing(ExpressionSyntax expression, string destinationType, NesLoweringContext context) =>
        SdkPluginValueCalls.RequireByteHitTop(expression, context.Functions, context.Intrinsics, Background.Image.Runtime.MapSize?.Height, destinationType);

    public override bool TryEmitCall(FunctionCall call, NesLoweringContext context)
    {
        if (!TryResolveExtern(call, context, out var function, out var descriptor))
        {
            return false;
        }

        if (SdkAudioPlayer.TryEmit(function, call, context.Intrinsics, context.ResourceDeclarations, RequireAudio(context)))
        {
            return true;
        }

        if (SdkSpriteOperations.TryEmitCall(function, descriptor, call, context.Intrinsics, context.ResourceDeclarations, () => RequireSprites(context)))
        {
            return true;
        }

        if (SdkSpriteEffectOperations.TryClassify(descriptor, out var effectKind) && effectKind == SdkSpriteEffectOperationKind.ShowLevel)
        {
            RequireSpriteEffects(context).EmitShowLevel(Portable2DAnalysis.ReadEffectByte(call, context.Intrinsics));
            return true;
        }

        if (SdkScenePageOperation.Is(descriptor))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            var page = RequireScenePage();
            page.AttachLoweringContext(context);
            page.EmitCall(call);
            return true;
        }

        if (SdkWorldActivationOperations.TryClassify(descriptor, out var activationKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (activationKind)
            {
                case SdkWorldActivationOperationKind.Commit:
                    WorldActivation.EmitCommitCall(context);
                    return true;
                case SdkWorldActivationOperationKind.BeginActivate:
                    WorldActivation.EmitBeginCall(context, camera, tileChanges, tilemapWrites, function, call);
                    return true;
                case SdkWorldActivationOperationKind.Show:
                    WorldActivation.EmitShowCall(context, camera);
                    return true;
                case SdkWorldActivationOperationKind.Place:
                    Portable2DNesHeldPlaceEmitter.EmitCall(context, camera);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (cameraKind)
            {
                case SdkCameraOperationKind.Init:
                    Portable2DNesCameraEmitter.EmitCameraInit(context, RequireCamera(), call);
                    return true;
                case SdkCameraOperationKind.SetPosition:
                    Portable2DNesCameraEmitter.EmitSetCameraPosition(context, RequireCamera(), call);
                    return true;
                case SdkCameraOperationKind.Apply:
                    RequireCamera().EmitApplyCamera();
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    public override bool TryEmitValueCall(FunctionCall call, NesLoweringContext context)
    {
        if (!TryResolveExtern(call, context, out var function, out var descriptor))
        {
            return false;
        }

        if (SdkSpriteEffectOperations.TryClassify(descriptor, out var effectKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (effectKind)
            {
                // The NES decides SdkSpriteEffectOperationKind.Palette, and Asked where the effects do not show, before
                // it lowers the program (SdkSpriteEffectPalette.Value), so no call of Palette reaches here.
                case SdkSpriteEffectOperationKind.Asked:
                    RequireSpriteEffects(context).EmitReadAsked();
                    return true;
                case SdkSpriteEffectOperationKind.Entry:
                    RequireSpriteEffects(context).EmitEntry();
                    return true;
                case SdkSpriteEffectOperationKind.BaseEntry:
                    RequireSpriteEffects(context).EmitBaseEntry();
                    return true;
                default:
                    return false;
            }
        }

        if (SdkSpriteOperations.TryEmitValueCall(function, descriptor, call, context.Intrinsics, context.ResourceDeclarations, () => RequireSprites(context)))
        {
            return true;
        }

        if (SdkWorldActivationOperations.TryClassify(descriptor, out var activationKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (activationKind)
            {
                case SdkWorldActivationOperationKind.AdvanceActivation:
                    WorldActivation.EmitAdvanceCall(context);
                    return true;
                case SdkWorldActivationOperationKind.Hold:
                    WorldActivation.EmitHoldCall(context);
                    return true;
                case SdkWorldActivationOperationKind.DisplayFrames:
                    WorldActivation.EmitDisplayFramesCall(context);
                    return true;
                case SdkWorldActivationOperationKind.Place:
                    Portable2DNesHeldPlaceEmitter.EmitCall(context, camera);
                    return true;
                case SdkWorldActivationOperationKind.IsActivating:
                    WorldActivation.EmitIsActivatingCall(context);
                    return true;
                case SdkWorldActivationOperationKind.Prepared:
                    WorldActivation.EmitPreparedCall(context);
                    return true;
                case SdkWorldActivationOperationKind.SceneColor:
                    context.Expressions.EmitExpressionToA(Portable2DAnalysis.ReadEffectByte(call, context.Intrinsics));
                    WorldActivation.EmitSceneColor(context);
                    return true;
                case SdkWorldActivationOperationKind.IsActive:
                    WorldActivation.EmitIsActiveCall(context, function, call);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (cameraKind)
            {
                case SdkCameraOperationKind.VerticalScrollMax:
                    Portable2DNesCameraEmitter.EmitVerticalScrollMax(context, RequireCamera(), call.Span);
                    return true;
                case SdkCameraOperationKind.FollowVerticalLimit:
                    Portable2DNesCameraEmitter.EmitFollowVerticalLimit(context, RequireCamera(), call.Span);
                    return true;
                case SdkCameraOperationKind.ReadX:
                    Portable2DNesCameraEmitter.EmitCameraPositionToAx(context, RequireCamera(), isX: true);
                    return true;
                case SdkCameraOperationKind.ReadY:
                    Portable2DNesCameraEmitter.EmitCameraPositionToAx(context, RequireCamera(), isX: false);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkCollisionOperations.TryClassify(descriptor, out var collisionKind))
        {
            switch (collisionKind)
            {
                case SdkCollisionOperationKind.WorldRun:
                case SdkCollisionOperationKind.WorldAabbTiles:
                case SdkCollisionOperationKind.WorldAabbHitTop:
                    RequireCollision().EmitWorldAabb((SdkWorldAabbCall)calls.ReadCollision(call), context);
                    return true;
                case SdkCollisionOperationKind.CameraAabbTiles:
                case SdkCollisionOperationKind.CameraAabbHitTop:
                    RequireCollision().EmitCameraAabb((SdkCameraAabbCall)calls.ReadCollision(call), context, RequireCamera());
                    return true;
                case SdkCollisionOperationKind.WorldTileKindScan:
                    RequireCollision().EmitScanWorldTileKinds((SdkWorldTileKindScanCall)calls.ReadCollision(call), context);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkTileChangeOperations.TryClassify(descriptor, out _))
        {
            var operation = calls.ReadTileChange(call);
            var activeTileChanges = RequireTileChanges(context);
            return SdkTileChangeOperations.Emit(operation, activeTileChanges.EmitCollectWorldTiles, activeTileChanges.EmitSetWorldTile,
                activeTileChanges.EmitReadChangeList, activeTileChanges.EmitReadWorldTileChange);
        }

        return false;
    }

    public override bool TryEmitWordValueCall(FunctionCall call, NesLoweringContext context)
    {
        if (!TryResolveExtern(call, context, out var function, out var descriptor))
        {
            return false;
        }

        if (SdkSpriteOperations.TryEmitValueCall(function, descriptor, call, context.Intrinsics, context.ResourceDeclarations, () => RequireSprites(context)))
        {
            return true;
        }

        if (SdkTileChangeOperations.TryClassify(descriptor, out var read) && read is SdkTileChangeOperationKind.ChangeCell)
            return TryEmitValueCall(call, context);

        if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind))
        {
            SdkCallReader.RequireArity(call, descriptor.Arity);
            switch (cameraKind)
            {
                case SdkCameraOperationKind.ReadX:
                    Portable2DNesCameraEmitter.EmitCameraPositionToAx(context, RequireCamera(), isX: true);
                    return true;
                case SdkCameraOperationKind.ReadY:
                    Portable2DNesCameraEmitter.EmitCameraPositionToAx(context, RequireCamera(), isX: false);
                    return true;
                case SdkCameraOperationKind.FollowVerticalLimit:
                    Portable2DNesCameraEmitter.EmitFollowVerticalLimit(context, RequireCamera(), call.Span);
                    return true;
                default:
                    return false;
            }
        }

        if (SdkCollisionOperations.TryClassify(descriptor, out var collisionKind))
        {
            switch (collisionKind)
            {
                case SdkCollisionOperationKind.WorldAabbHitTop:
                    RequireCollision().EmitWorldAabb((SdkWorldAabbCall)calls.ReadCollision(call), context);
                    return true;
                case SdkCollisionOperationKind.CameraAabbHitTop:
                    RequireCollision().EmitCameraAabb((SdkCameraAabbCall)calls.ReadCollision(call), context, RequireCamera());
                    return true;
                case SdkCollisionOperationKind.WorldTileKindScan:
                    RequireCollision().EmitScanWorldTileKinds((SdkWorldTileKindScanCall)calls.ReadCollision(call), context);
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    private static bool TryResolveExtern(
        FunctionCall call,
        NesLoweringContext context,
        out FunctionSyntax function,
        out TargetIntrinsicDescriptor descriptor)
    {
        if (!context.Functions.TryGetValue(call.Name, out function!) || !function.IsExtern)
        {
            descriptor = null!;
            return false;
        }

        descriptor = TargetIntrinsicResolver.Resolve(function, context.Intrinsics);
        return true;
    }
}

/// <summary>Per-compilation registration entry point for Portable2D's NES lowering assembly.</summary>
public static class Portable2DNesLowering
{
    public static MachineExtensionSet<NesMachineExtension> CreateExtensions() =>
        new([new Portable2DNesExtension()]);

    public static MachineExtensionSet<NesMachineExtension> ForPlugins(SdkPluginRegistry? plugins) =>
        Portable2DLibrary.IsActiveIn(plugins)
            ? CreateExtensions()
            : MachineExtensionSet<NesMachineExtension>.Empty;
}
