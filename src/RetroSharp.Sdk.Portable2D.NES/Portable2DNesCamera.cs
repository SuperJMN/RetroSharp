namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's per-build NES camera, column streaming, scene-rows, and packed column runtime session,
/// operating over <see cref="NesCameraSetupContext"/>, <see cref="INesCodeBuilder"/>,
/// <see cref="INesHardwarePrimitives"/>, and <see cref="NesLoweringMemory"/>.
/// </summary>
internal sealed partial class Portable2DNesCamera : INesScrollEmitter
{
    private const string PackedColumnRequestSubroutineLabel = "nes_packed_column_request";
    private const string PackedColumnCommittedSubroutineLabel = "nes_packed_column_committed";
    internal const string PackedColumnWindowFoldSubroutineLabel = "nes_packed_column_window_fold";
    private const string CameraIncrementTileSubroutineLabel = "nes_camera_increment_tile";
    private const string CameraDecrementTileSubroutineLabel = "nes_camera_decrement_tile";
    private const string PublishVisibleCameraXSubroutineLabel = "nes_publish_visible_camera_x";
    private const string PublishVisibleCameraYSubroutineLabel = "nes_publish_visible_camera_y";
    private const string CaptureCameraScrollSubroutineLabel = "nes_camera_capture_scroll";

    internal const byte CameraPublicationStateReady = 0;
    internal const byte CameraPublicationStateApplied = 1;
    internal const byte PendingCameraStreamNone = 0;
    internal const byte PendingCameraStreamColumn = 1;

    private readonly NesCameraSetupContext setup;

    private readonly Portable2DNesRam ram;
    private readonly INesRamAllocator ramAllocator;
    private Portable2DNesTileChanges? tileChanges;
    private Portable2DNesTilemapWrites? tilemapWrites;
    private Portable2DNesScenePage? scenePage;
    private NesLoweringContext? loweringContext;
    private NesCameraConfig? cameraConfig;
    private bool heldPlaceReferenced;
    private bool packedColumnRequestSubroutineReferenced;
    private bool cameraIncrementTileSubroutineReferenced;
    private bool cameraDecrementTileSubroutineReferenced;
    private bool publishVisibleCameraXSubroutineReferenced;
    private bool publishVisibleCameraYSubroutineReferenced;
    private bool captureCameraScrollSubroutineReferenced;

    private NesPackedColumnCommit? packedColumnCommit;
    private NesPackedColumnCommit? appliedColumnCommit;
    private readonly SortedSet<int> staticColumnCommits = [];
    private NesPackedBlankColumns packedBlankColumns;
    private bool packedTracksWindowColumn;
    private NesPackedWrappedAttributes? packedWrappedAttributes;
    private string? columnPairFoldLabel;
    private bool packedCameraRuntimeEmitted;

    private readonly Sdk2DProgram operations;
    internal Sdk2DCallReader Calls { get; }
    internal IReadOnlySet<Sdk2DCallSite> CameraRestarts { get; }

    internal Portable2DNesBackgroundSetup Background { get; }
    internal SdkCameraStreamingFeatures Streaming => Background.CameraStreaming;

    internal Portable2DNesFrame Frame { get; }

    internal Portable2DNesCamera(
        Portable2DNesFrame frame,
        Portable2DNesBackgroundSetup background,
        NesCameraSetupContext setup,
        Sdk2DProgram operations,
        IReadOnlySet<Sdk2DCallSite> restarts,
        Sdk2DCallReader calls,
        Portable2DNesRam ram,
        INesRamAllocator ramAllocator)
    {
        Frame = frame;
        Background = background;
        this.operations = operations;
        CameraRestarts = restarts;
        Calls = calls;
        this.setup = setup ?? throw new ArgumentNullException(nameof(setup));
        this.ram = ram ?? throw new ArgumentNullException(nameof(ram));
        this.ramAllocator = ramAllocator ?? throw new ArgumentNullException(nameof(ramAllocator));
    }

    /// <summary>The camera's bytes, for code that only runs in a program with a camera.</summary>
    internal Portable2DNesRam.CameraState CameraRam => ram.CameraRam;

    private Portable2DNesRam.TileChangeScratchBlock Col => ram.TileChangeScratch.Required();

    /// <summary>The packed camera's state, for code that only runs in a program whose camera streams through it.</summary>
    internal Portable2DNesRam.PackedCameraBlock Packed => ram.PackedCamera.Required();

    private Portable2DNesRam.RedrawQueueBlock Redraws => ram.RedrawQueue.Required();

    private Portable2DNesRam.TileChangesBlock Tc => ram.TileChanges.Required();

    /// <summary>The state of the activated worlds, for code that only runs in a program that activates them.</summary>
    internal Portable2DNesRam.WorldActivationBlock Activation => ram.WorldActivation.Required();

    internal Portable2DNesWorldActivationEmitter WorldActivation => new(ram);

    /// <summary>The state of the scene rows the camera writes again, for code that only runs once it needs them.</summary>
    internal Portable2DNesRam.SceneRowsBlock Rows => ram.SceneRows.Required();

    /// <summary>The byte that counts the queued redraws, which a camera that starts again empties; null in a program that changes no tile.</summary>
    internal ushort? QueuedRedrawsAddress => ram.RedrawQueue?.QueueCount;

    internal NesCameraSetupContext Setup => setup;

    internal void AttachTilemapWrites(Portable2DNesTilemapWrites target) =>
        tilemapWrites = target ?? throw new ArgumentNullException(nameof(target));

    private Portable2DNesTilemapWrites RequireTilemapWrites() =>
        tilemapWrites ?? throw new InternalCompilerError("Portable2D NES camera read the kept cells before the cell writes were prepared.");

    internal void AttachScenePage(Portable2DNesScenePage page)
    {
        scenePage = page ?? throw new ArgumentNullException(nameof(page));
        ReserveSceneRowsIfNeeded();
    }

    private void ReserveSceneRowsIfNeeded()
    {
        if (NeedsSceneRowsEngine)
        {
            ram.ReserveSceneRows(ramAllocator, keepsTarget: !usePackedColumns);
        }
    }

    /// <summary>The page behind Scene.Cover, which the camera holds its scene's writes for and writes the scene back after.</summary>
    internal Portable2DNesScenePage ScenePage =>
        scenePage ?? throw new InternalCompilerError("Portable2D NES camera asked for the page before the cell writes were prepared.");

    internal void AttachTileChanges(Portable2DNesTileChanges target) =>
        tileChanges = target ?? throw new ArgumentNullException(nameof(target));

    private Portable2DNesTileChanges RequireTileChanges() =>
        tileChanges ?? throw new InternalCompilerError("Portable2DNesCamera was asked to reach tile changes before PrepareCellRedraws ran.");

    internal NesCameraConfig? CameraConfig => cameraConfig;

    internal bool StreamsColumns => Streaming.StreamsColumns;

    internal bool UsesPackedCamera => usePackedColumns;

    internal NesBackgroundReaderKind BackgroundReader => Reader;

    internal bool WrapsAtActiveWidth => WrapsAtActiveWorldWidth;

    internal bool PreparesColumnPairs() => cameraConfig is { } config && PreparesColumnPairs(config);

    internal ushort TrimSideAddress => TrimSide;

    private NesPackedWholeColumnPrepareEmitter WholeColumnPrepare => new(Packed, ram.WorldPack);

    internal NesStagedSlotLayout StagedSlotLayout => new(
        NesPackedCameraRuntime.SlotCount,
        Packed.SlotMetadata,
        NesPackedCameraRuntime.StateOffset,
        NesPackedCameraRuntime.AxisOffset,
        NesPackedCameraRuntime.WorldEdgeLowOffset,
        NesPackedCameraRuntime.WorldEdgeHighOffset,
        NesPackedCameraRuntime.TargetOffset,
        NesPackedCameraRuntime.PayloadLengthOffset,
        NesPackedCameraRuntime.Resident,
        NesPackedCameraRuntime.Column,
        NesPackedCameraRuntime.AttributeStagingOffset,
        NesPackedWholeColumnPrepareEmitter.WrappedBlockHalvesLabel,
        WholeColumnPrepare.WrappedRightColumnLow,
        WholeColumnPrepare.WrappedRightColumnHigh,
        WholeColumnPrepare.WrappedLeftColumnLow,
        WholeColumnPrepare.WrappedLeftColumnHigh);

    private NesLoweringContext Context =>
        loweringContext ?? throw new InternalCompilerError("Portable2DNesCamera lowering context has not been attached.");

    private INesCodeBuilder builder => Context.Builder;

    private INesHardwarePrimitives hardware => Context.Hardware;

    private NesVideoServices video => Context.Video;

    private bool useFourScreenNametables => setup.UseFourScreenNametables;

    private bool usePackedColumns => setup.UsePackedColumns;

    private bool usePackedCollision => setup.UsePackedCollision;

    private bool ShowsPage => ScenePage.ShowsPage;

    private bool ShowsBand => ScenePage.ShowsBand;

    private bool SavesScenePrints => ScenePage.SavesScenePrints;

    private bool PagesHud => ScenePage.PagesHud;

    private bool WideTextCells => ram.TextCells?.IsWide ?? false;

    /// <summary>The run-time prints' cells, in a program that prints at run time.</summary>
    internal Portable2DNesRam.TextCellsBlock? TextCells => ram.TextCells;

    private Portable2DNesRam.TextCellsBlock Cells => ram.TextCells.Required();

    private bool WritesCellPalettes => setup.WritesCellPalettes;

    private bool PatchesPackedColumns => RequireTileChanges().PatchesPackedColumns;

    internal bool ChangesTiles => Frame.Boundary.Has(SdkFrameBoundaryJob.TileChangeDrain);

    private bool CollectsTiles => setup.CollectsTiles;

    private bool SetsTiles => setup.SetsTiles;

    internal bool CollectStreamsColumns => cameraConfig is { CanStreamColumns: true };

    internal int CollectRows => cameraConfig is { } config
        ? usePackedColumns ? config.PackedColumnRows : config.RawColumnRows
        : SdkCameraStreamPlan.SeededRows(
            setup.UseFourScreenNametables ? NesHardwareGeometry.FourScreenRows : NesHardwareGeometry.NameTableRows,
            setup.SingleMapHeight ?? 0,
            setup.CollectFallbackStreamY,
            repeats: false);

    internal int CollectStreamY => cameraConfig is { } config ? config.StreamY : setup.CollectFallbackStreamY;

    private int PlayfieldRows => setup.PlayfieldRows;

    private byte PpuControlBase => setup.PpuControlBase;

    internal bool HasTileAnimation => Frame.Boundary.Has(SdkFrameBoundaryJob.TileAnimation);

    // The band of the scene's rows a box writes: the page's answer, as the camera's.
    private bool HasSceneRows => ShowsBand;

    private const byte PageOpening = Portable2DNesScenePage.PageOpening;

    private const byte CellPrinted = Portable2DNesTextCells.CellPrinted;

    private const string PageWriteHudLabel = Portable2DNesScenePage.WriteHudLabel;

    private string CollectDrainLabel => Portable2DNesTileChanges.CollectDrainLabel;

    private string CollectEdgeListSourceLabel => Portable2DNesTileChanges.CollectEdgeListSourceLabel;

    private string CollectEdgeReleaseLabel => Portable2DNesTileChanges.CollectEdgeReleaseLabel;

    private string CollectFindListLabel => Portable2DNesTileChanges.CollectFindListLabel;

    private string CollectPatchSlotsLabel => Portable2DNesTileChanges.CollectPatchSlotsLabel;

    private string SetTilePatchLabel => Portable2DNesTileChanges.SetTilePatchLabel;

    private string CellPaletteStageLabel => Portable2DNesTileChanges.CellPaletteStageLabel;

    private const string TextRowFirstLabel = Portable2DNesTextCells.TextRowFirstLabel;

    private const string TextRowCountLabel = Portable2DNesTextCells.TextRowCountLabel;

    private const string TextRowSlotLabel = Portable2DNesTextCells.TextRowSlotLabel;

    private const string TextRowSlotLowLabel = Portable2DNesTextCells.TextRowSlotLowLabel;

    private const string TextRowSlotHighLabel = Portable2DNesTextCells.TextRowSlotHighLabel;

    private void EmitExpressionToA(ExpressionSyntax expression) => Context.Expressions.EmitExpressionToA(expression);

    private void EmitCollectibleEdgeList() => RequireTileChanges().EmitCollectibleEdgeList();

    private void EmitForgetColumnPrints(Action loadColumnToA) => ScenePage.EmitForgetColumnPrints(loadColumnToA);

    private void EmitDecodeEdgeListNameRow(ushort address) => RequireTileChanges().EmitDecodeEdgeListNameRow(address);

    private void EmitShiftRightTwoToSubColumn(ushort low, ushort? high, bool zeroPageLow) =>
        RequireTileChanges().EmitShiftRightTwoToSubColumn(low, high, zeroPageLow);

    private void EmitLoadTextSlot(ushort baseAddress) => RequireTilemapWrites().TextCells(Context).EmitLoadTextSlot(baseAddress);

    private void EmitJumpWhilePageShown(string label) => ScenePage.EmitJumpWhileShown(label);

    /// <summary>Jumps to <paramref name="label"/> while a scene activation is pending, whose upload replaces every name table.</summary>
    internal void EmitJumpWhileActivating(string label)
    {
        if (setup.HasCompiledWorlds)
        {
            builder.LoadAAbsolute(Activation.NextNameTableChunk);
            builder.CompareImmediate(NesMapActivationRam.NoNameTableChunk);
            builder.JumpIf(0xD0, label); // BNE: a scene activation is pending
        }
    }

    private void EmitRestScroll() => hardware.EmitCornerScroll();

    private void EmitWriteHudRowsSubroutine() => ScenePage.EmitWriteHudRowsSubroutine();

    private NesBackgroundReaderKind Reader =>
        cameraConfig is not { } config ? NesBackgroundReaderKind.Image
        : KeepsColumnLead(config) ? NesBackgroundReaderKind.Lead
        : !usePackedColumns && config.CanStreamColumns ? NesBackgroundReaderKind.PlainColumns
        : NesBackgroundReaderKind.Image;

    internal NesCameraConfig ConfiguredCamera() =>
        cameraConfig ?? throw new InternalCompilerError("NES camera was read before camera_init configured it.");

    public bool ControlsScroll => cameraConfig.HasValue;



    public void EmitStaticTransfer(string? idle)
    {
        if (!HasTileAnimation) return;
        if (idle is not null) ram.WorldPack.Frames.EmitJumpUnlessCommitOwnsTheBlank(RefreshesAnimatedRuns(), idle);
        builder.CallSubroutine(Portable2DNesFrames.CommitLabel);
    }

    internal bool KeepsColumnWordForQueries => KeepsColumnWord();

    internal bool ImageStartsLeftForQueries => ImageStartsLeft;

    internal bool WrapsAtActiveWorldWidthForQueries => WrapsAtActiveWorldWidth;

    internal int WidestSceneForQueries => WidestScene();

    internal NesRepetitionMode RepetitionForQueries => Repetition();

    internal bool CameraBoxesLeaveTheScenesFor(NesCameraConfig config) => CameraBoxesLeaveTheScenes(config);

    internal (int First, int Last)? CameraColumnBoundsFor(NesCameraConfig config) => CameraColumns(config);

    internal void EmitJumpIfActiveSceneShowsOnceForQueries(string showsOnceLabel) => EmitJumpIfActiveSceneShowsOnce(showsOnceLabel);

    internal void EmitWidthOperandForQueries(int width, bool high, Action<int> immediate, Action<ushort> absolute) =>
        EmitWidthOperand(width, high, immediate, absolute);

    public bool PreparesPackedColumns => packedColumnCommit is not null;

    internal string? CollectibleQueueFilterLabel { get; set; }

    internal string? ColumnPairFoldLabel
    {
        get => columnPairFoldLabel;
        set
        {
            if (packedCameraRuntimeEmitted)
            {
                throw new InternalCompilerError("The lead's column pairs were configured after the packed camera runtime that stages and settles them was emitted.");
            }

            columnPairFoldLabel = value;
        }
    }


    public void AttachLoweringContext(NesLoweringContext context)
    {
        loweringContext = context ?? throw new ArgumentNullException(nameof(context));
        RequireTileChanges().AttachLoweringContext(context);
        ScenePage.AttachLoweringContext(context);
        ram.WorldPack.Frames = new Portable2DNesFrames(context);
    }

    internal int VerticalScrollMaxBandRows()
    {
        var world = cameraConfig is null ? SdkCameraInit.World(CameraRules()) : null;
        return cameraConfig is { } config ? CameraStep(config).BandRows : world!.StreamY + world.Height;
    }

    internal IReadOnlyList<int>? PackedWorldVerticalRows() =>
        cameraConfig is not null && setup.PacksWorlds
            ? setup.CompiledPackedVerticalRows
            : null;

    internal void MarkHeldPlaceReferenced()
    {
        heldPlaceReferenced = true;
        ReserveSceneRowsIfNeeded();
    }

    internal bool IsHeldPlaceReferenced => heldPlaceReferenced;

    internal void EmitCallPackedColumnWindowFold()
    {
        packedColumnRequestSubroutineReferenced = true;
        builder.CallSubroutine(PackedColumnWindowFoldSubroutineLabel);
    }

    internal void EmitCompareMapWidthLow() =>
        EmitWidthOperand(ConfiguredCamera().MapWidth, high: false, builder.CompareImmediate, builder.CompareAbsolute);

    internal void EmitSubtractMapWidthHigh() =>
        EmitWidthOperand(ConfiguredCamera().MapWidth, high: true, builder.SubtractImmediate, builder.SubtractAbsolute);

    internal void EmitWrapSignedWordModuloWidthZeroPage(byte low, byte high, string prefix) =>
        EmitWrapSignedWordModuloWidth(low, high, ConfiguredCamera().MapWidth, lowIsZeroPage: true, prefix, highIsZeroPage: true);

    internal bool UsesStaticColumnCommit(NesCameraConfig config) => StaticColumnCommitOf(config) is not null;

    private NesPackedColumnCommit? StaticColumnCommitOf(NesCameraConfig config)
    {
        if (!usePackedColumns || config.ColumnCommit is not { } commit || !config.CanStreamColumns)
        {
            return null;
        }

        RequireOneColumnCommit(commit);
        appliedColumnCommit = commit;
        return commit;
    }

    private void RequireOneColumnCommit(NesPackedColumnCommit commit)
    {
        foreach (var known in new[] { packedColumnCommit, appliedColumnCommit })
        {
            if (known is { } shape && shape != commit)
            {
                throw new InternalCompilerError($"NES packed camera column commit was configured inconsistently: {shape} versus {commit}.");
            }
        }
    }

    private void ConfigurePackedColumnBand(
        NesCameraConfig config,
        NesPackedBlankColumns blankColumns,
        bool tracksWindowColumn = false,
        NesPackedWrappedAttributes? wrappedAttributes = null)
    {
        if (config.ColumnCommit is not { } commit)
        {
            return;
        }

        hardware.RequirePackedColumnBandBudget(commit, $"NES camera column commit of {config.PackedColumnRows} rows");
        RequireOneColumnCommit(commit);
        packedColumnCommit = commit;
        packedBlankColumns = blankColumns;
        packedTracksWindowColumn = tracksWindowColumn;
        packedWrappedAttributes = wrappedAttributes;
    }

    private bool CommitsColumnBesideDrain(NesCameraConfig config) =>
        StaticColumnCommitOf(config) is { } commit
        && hardware.VideoSafeSharing(commit).ColumnBesideDrain;

    private bool CommitsTwoColumns(NesCameraConfig config) =>
        StaticColumnCommitOf(config) is { } commit
        && hardware.VideoSafeSharing(commit).TwoColumns;

    public void EmitStaticColumnStagingIfUsed()
    {
        if (cameraConfig is { } config && UsesStaticColumnCommit(config))
        {
            EmitStaticColumnStaging();
        }
    }

    private void EmitStaticColumnStaging() =>
        builder.CallSubroutine(NesPackedCameraRuntimeEmitter.StageStaticColumnsLabel);

    public void EmitStaticColumnSettlingIfUsed()
    {
        if (cameraConfig is { } config && UsesStaticColumnCommit(config))
        {
            EmitStaticColumnSettling();
        }
    }

    private void EmitStaticColumnSettling()
    {
        var settled = builder.CreateLabel("nes_packed_static_columns_settled");
        builder.LoadAAbsolute(Packed.ReadyColumns);
        builder.BranchRelative(0xF0, settled); // BEQ: no column was readied
        builder.CallSubroutine(NesPackedCameraRuntimeEmitter.SettleStaticColumnsLabel);
        builder.Label(settled);
    }

    public void EmitCameraApplication() =>
        EmitCameraApplication(ConfiguredCamera(), RefreshesAnimatedRuns());

    private void EmitCameraApplication(NesCameraConfig config, bool refreshesAnimation)
    {
        var staticCommit = StaticColumnCommitOf(config);
        var staticBand = staticCommit is not null;
        var sharing = staticCommit is { } band
            ? hardware.VideoSafeSharing(band)
            : default;
        string? cameraTransfer = null;
        string? publish = null;
        if (HasTileAnimation)
        {
            cameraTransfer = builder.CreateLabel("nes_camera_apply_transfer");
            publish = builder.CreateLabel("nes_camera_apply_publish");
            ram.WorldPack.Frames.EmitJumpUnlessCommitOwnsTheBlank(refreshesAnimation, cameraTransfer);
            builder.CallSubroutine(Portable2DNesFrames.CommitLabel);
            if (sharing.ColumnBesideUpload)
            {
                var noColumn = builder.CreateLabel("nes_camera_apply_animation_no_column");
                builder.LoadAAbsolute(Packed.ReadyColumns);
                builder.JumpIf(0xF0, noColumn); // BEQ: no column is ready
                EmitStaticColumnCommit(columns: 1);
                builder.Label(noColumn);
            }

            EmitRestoreScroll(config, lastWrite: true);
            builder.JumpAbsolute(publish);
            builder.Label(cameraTransfer);
        }

        if (usePackedColumns)
        {
            string? published = null;
            if (ChangesTiles && staticBand)
            {
                var commit = builder.CreateLabel("nes_packed_camera_commit");
                published = builder.CreateLabel("nes_packed_camera_published");
                builder.Emit(
                    0x2C,
                    (byte)(Packed.DrainWait & 0xFF),
                    (byte)(Packed.DrainWait >> 8)); // BIT drain wait
                builder.JumpIf(0x10, commit); // BPL: the queue does not drain in this vertical blank
                RequireTileChanges().EmitCollectibleDrain();
                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Packed.DrainWait);
                if (sharing.ColumnBesideDrain)
                {
                    var noColumn = builder.CreateLabel("nes_packed_camera_drain_no_column");
                    builder.LoadAAbsolute(Packed.ReadyColumns);
                    builder.JumpIf(0xF0, noColumn); // BEQ: no column is ready
                    EmitStaticColumnCommit(columns: 1);
                    builder.JumpAbsolute(published);
                    builder.Label(noColumn);
                }

                builder.LoadAAbsolute(Packed.PendingAxes);
                builder.StoreAAbsolute(CameraRam.PendingStreamFlags);
                builder.JumpAbsolute(published);
                builder.Label(commit);
            }
            else if (ChangesTiles)
            {
                var commit = builder.CreateLabel("nes_packed_camera_commit");
                published = builder.CreateLabel("nes_packed_camera_published");
                builder.LoadAAbsolute(Packed.PendingAxes);
                builder.JumpIf(0xD0, commit); // BNE: an edge is pending
                builder.StoreAAbsolute(CameraRam.PendingStreamFlags);
                RequireTileChanges().EmitCollectibleDrain();
                builder.JumpAbsolute(published);
                builder.Label(commit);
            }

            if (staticBand)
            {
                EmitStaticColumnCommit(sharing.TwoColumns ? hardware.MaximumStaticColumnsPerVerticalBlank : 1);
                if (HasSceneRows)
                {
                    EmitSceneRowsCommitCall();
                }
            }
            else
            {
                EmitBeginPackedCameraCommit(staticColumnsLabel: null);
                EmitPublishCommittedPackedCameraColumn();
                if (HasSceneRows)
                {
                    EmitSceneRowsCommitCall();
                }
            }

            if (published is not null)
            {
                builder.Label(published);
            }
        }
        else
        {
            RequireTileChanges().EmitCollectibleDrain();
            EmitRawPendingCameraCommit(config);
            if (HasSceneRows)
            {
                EmitSceneRowsCommitCall();
            }
        }

        EmitRestoreScroll(config, lastWrite: true);
        if (publish is not null)
        {
            builder.Label(publish);
        }

        builder.LoadAImmediate(CameraPublicationStateApplied);
        builder.StoreAAbsolute(CameraRam.ScrollApplied);
    }

    private void EmitStaticColumnCommit(int columns)
    {
        staticColumnCommits.Add(columns);
        EmitBeginPackedCameraCommit(NesPackedCameraRuntimeEmitter.CommitStaticColumnsLabel(columns));
        EmitPublishCommittedPackedCameraColumn();
    }

    private void EmitRawPendingCameraCommit(NesCameraConfig config)
    {
        if (!config.CanStreamColumns)
        {
            return;
        }

        var commitLabel = builder.CreateLabel("nes_camera_commit_pending");
        var doneLabel = builder.CreateLabel("nes_camera_commit_done");

        builder.LoadAAbsolute(CameraRam.PendingStreamFlags);
        builder.AndImmediate(PendingCameraStreamColumn);
        builder.CompareImmediate(PendingCameraStreamNone);
        builder.BranchRelative(0xD0, commitLabel);
        builder.JumpAbsolute(doneLabel);

        builder.Label(commitLabel);
        EmitPendingCameraColumn(config);

        builder.Label(doneLabel);
    }

    internal void EmitPackedCameraRuntime(
        NesWorldPackRuntimePlan runtimePlan,
        bool emitsColumnAnimationTables,
        bool usesSeparateTables,
        bool hasStraddlingVisualPlanes)
    {
        ArgumentNullException.ThrowIfNull(runtimePlan);
        packedCameraRuntimeEmitted = true;
        new NesPackedCameraRuntimeEmitter(Packed).Emit(
            builder,
            hardware,
            runtimePlan,
            packedColumnCommit ?? appliedColumnCommit,
            PreparesPackedColumns,
            packedBlankColumns,
            ram.WorldActivation,
            new NesStaticColumnCommitRoutines(
                staticColumnCommits.ToArray(),
                ChangesTiles ? Redraws.QueueCount : null,
                CollectibleQueueFilterLabel,
                ColumnPairFoldLabel,
                packedTracksWindowColumn),
            emitsColumnAnimationTables,
            packedWrappedAttributes,
            usesSeparateTables,
            hasStraddlingVisualPlanes);
    }

    public void EmitColumnLeadAndRequestSubroutines()
    {
        EmitColumnLeadSubroutines();
        if (packedColumnRequestSubroutineReferenced)
        {
            EmitPackedColumnRequestSubroutine();
        }
    }

    public void EmitColumnAndScrollRoutines()
    {
        if (cameraIncrementTileSubroutineReferenced)
        {
            EmitIncrementCameraTileSubroutine();
        }

        if (cameraDecrementTileSubroutineReferenced)
        {
            EmitDecrementCameraTileSubroutine();
        }

        if (publishVisibleCameraXSubroutineReferenced)
        {
            EmitPublishVisibleCameraXSubroutine();
        }

        if (publishVisibleCameraYSubroutineReferenced)
        {
            EmitPublishVisibleCameraYSubroutine();
        }

        if (captureCameraScrollSubroutineReferenced)
        {
            EmitCaptureCameraScrollSubroutine();
        }
    }

    internal void EmitSceneRowsColumnTransfer() => EmitSceneRowsCommitCall();

    void INesScrollEmitter.EmitRestoreScroll(bool lastWrite) => EmitRestoreScroll(ConfiguredCamera(), lastWrite);

    /// <summary>A = the ring row the screen row at <paramref name="scratch"/> shows under the configured camera.</summary>
    internal void EmitRingRowOfScreenRow(ushort scratch) => EmitRingRowOfScreenRow(ConfiguredCamera(), scratch);

}
