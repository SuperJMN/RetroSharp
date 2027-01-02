namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's Game Boy camera commit, column/row streaming, narrow/short-scene handling, and staged edge
/// lowering over <see cref="GameBoyLoweringContext"/> and <see cref="IGameBoyHardwarePrimitives"/>.
/// </summary>
internal sealed partial class Portable2DGameBoyCamera
{
    private readonly GameBoyCameraSetupContext setup;
    private readonly Sdk2DProgram operations;
    private readonly Portable2DGameBoyRam ram;
    private readonly Portable2DGameBoyBackgroundSetup background;
    private readonly bool usesPackedCameraRuntime;
    private GameBoyLoweringContext? loweringContext;
    private Portable2DGameBoyTileChanges? tileChanges;

    internal Portable2DGameBoyCamera(
        GameBoyCameraSetupContext setup,
        Sdk2DProgram operations,
        Portable2DGameBoyRam ram,
        Portable2DGameBoyBackgroundSetup background,
        Portable2DGameBoyFrame frame)
    {
        this.operations = operations ?? throw new ArgumentNullException(nameof(operations));
        this.background = background ?? throw new ArgumentNullException(nameof(background));
        this.setup = setup ?? throw new ArgumentNullException(nameof(setup));
        this.ram = ram ?? throw new ArgumentNullException(nameof(ram));
        usesPackedCameraRuntime = frame.Packed;
        CommitsPackedCamera = frame.CommitsPackedCamera;
        CommitsUnpackedCamera = frame.CommitsUnpackedCamera;
        var boundary = frame.Boundary;
        bands = background.Bands;
        PublishesCameraScroll = boundary.PublishesCameraScroll || HasBands;
        ChangesTiles = boundary.Has(SdkFrameBoundaryJob.TileChangeDrain);

        if (setup.MultiMap is not null || setup.HoldsDisplay || setup.HoldsBootDisplay)
        {
            ram.ReserveWorldActivation(setup.Ram);
        }

        var needsCamera = operations.CameraProgram.EachOnce().Count > 0
            || setup.MultiMap is not null
            || usesPackedCameraRuntime
            || PublishesCameraScroll
            || operations.CollisionProgram.HasCameraQueries
            || ChangesTiles
            || CameraStart.StartsLeft
            || CameraStart.OneScene.Row != 0;
        if (needsCamera)
        {
            var needsRowWords = BlanksRowsPastScene || (usesPackedCameraRuntime && Streaming.StreamsRows);
            ram.ReserveCamera(setup.Ram, needsRowWords);
        }

        if (usesPackedCameraRuntime)
        {
            ram.ReservePackedCamera(setup.Ram, HasBands);
        }

        if (bands is not null)
        {
            ram.ReserveBands(setup.Ram, bands.MostBands, bands.Cells);
        }

        if (StagesUnpackedColumns)
        {
            ram.ReserveUnpackedStagedEdges(setup.Ram);
        }
    }

    private Portable2DGameBoyRam.CameraBlock Cam => ram.Camera.Required();

    private Portable2DGameBoyRam.CameraStreamingBlock Stream => ram.CameraStreaming.Required();

    private Portable2DGameBoyRam.CameraRowWordsBlock RowWords => ram.CameraRowWords.Required();

    private Portable2DGameBoyRam.ExtendedCameraStreamingBlock Ext => ram.ExtendedCameraStreaming.Required();

    private Portable2DGameBoyRam.UnpackedStagedEdgesBlock StagedEdges => ram.UnpackedStagedEdges.Required();

    private Portable2DGameBoyRam.PackedCameraBlock Packed => ram.PackedCamera.Required();

    private Portable2DGameBoyRam.WorldActivationBlock Activation => ram.WorldActivation.Required();

    internal void AttachTileChanges(Portable2DGameBoyTileChanges value) => tileChanges = value;

    private Portable2DGameBoyTileChanges RequireTileChanges() =>
        tileChanges ?? throw new InternalCompilerError("Portable2DGameBoyCamera requires Portable2DGameBoyTileChanges.");

    internal GameBoyMultiMapDescriptor? MultiMap => setup.MultiMap;

    internal SdkCameraStreamingFeatures Streaming => background.StaticSetup.Camera;

    internal GameBoyCameraSetupContext Setup => setup;

    internal bool ChangesTiles { get; }

    internal bool PublishesCameraScroll { get; }

    internal bool UsesPackedCameraRuntime => usesPackedCameraRuntime;

    internal bool CameraStartRowInRam => CameraStart.RowInRam;

    internal bool CameraStartImageHoldsStartRow => CameraStart.ImageHoldsStartRow;

    internal ushort ColumnFirstSourceRowAddress => ColumnFirstSourceRow;

    internal ushort ColumnFirstTilemapRowAddress => ColumnFirstTilemapRow;

    internal ushort ColumnRowCountAddress => ColumnRowCount;

    internal void EmitJumpIfActiveSceneShowsOnce(string showsOnce) =>
        GameBoySceneShownOnce.EmitJumpIfActiveSceneShowsOnce(builder, Activation, showsOnce);

    internal void EmitLessActiveStart(ushort startAddress) =>
        GameBoyCameraStart.EmitLessActiveStart(builder, startAddress);

    internal void EmitWorldColumnToImageColumn() =>
        CameraStart.EmitWorldColumnToImageColumn(builder);

    private GameBoyLoweringContext Context =>
        loweringContext ?? throw new InternalCompilerError("Portable2DGameBoyCamera was used before AttachLoweringContext ran.");

    private IZ80FamilyCodeBuilder builder => Context.Builder;

    private IGameBoyHardwarePrimitives hardware => Context.Hardware;

    private IZ80FamilyExpressionEmitter expressions => Context.Expressions;

    private GameBoyVideoServices video => Context.Video;

    internal bool CollectStreamsRows => ChangesTiles && background.StreamsRowsOverChangedTiles;

    private int PlayfieldRows => setup.PlayfieldRows;

    internal int PlayfieldRowsForQueries => PlayfieldRows;

    private int NarrowestWorldColumns => setup.MultiMap!.Maps.Min(world => world.Width);

    public void AttachLoweringContext(GameBoyLoweringContext context)
    {
        loweringContext = context ?? throw new ArgumentNullException(nameof(context));
        tileChanges?.AttachLoweringContext(context);
    }

    internal bool HasFixedRoutines =>
        UsesMapColumnCopyRoutine || BlanksRowsPastScene || CommitsUnpackedCamera || CommitsPackedCamera
        || CameraWalksActiveWorld || RestartsCamera || HasBands;

    internal bool HasCameraSetup => CameraSetup is not null;

    internal bool HasShownOnceScene => ShownOnceScene is not null;

    internal int? ShownOnceSingleWidth => ShownOnceScene?.Width;

    internal bool SetupUsesColumnWord => ColumnWord(SetupCamera());

    internal (int First, int Last)? SetupCameraColumnBounds => CameraColumns(SetupCamera());

    internal GameBoyCameraConfig SetupCameraRuntimeConfig => SetupCamera();

    internal void EmitJumpIfHlOutsideShownOnce(string outside) =>
        (ShownOnceScene ?? throw new InternalCompilerError("No shown-once scene is active.")).EmitJumpIfHlOutside(builder, outside);

    internal int BootScrollX => CameraStart.BootScrollX;

    internal int BootScrollY => CameraStart.BootScrollY;

    internal void EmitCameraRoutines()
    {
        EmitBankedMapRowCopyHelper();
        EmitMapColumnCopyRoutine();
        EmitRowsPastSceneRoutines();
        EmitCommitRoutine();
        EmitPackedCommitRoutine();
        EmitActiveWorldColumnRoutine();
        EmitBandRoutines();
    }

    internal (int StreamY, int Height) CameraBandStreamYAndHeight()
    {
        if (CameraSetup is null)
        {
            var world = SdkCameraInit.World(CameraRules());
            return (world.StreamY, world.Height);
        }

        var camera = SetupCamera();
        return (camera.StreamY, camera.StreamHeight);
    }

    internal static int PackedCommitEdgeTCycles(SdkCameraStreamingFeatures features, bool packed, Portable2DGameBoyBandScenes? bands)
    {
        if (bands is not null)
        {
            // At the camera's four pixels a frame no band comes into two columns.
            return PackedCommitVBlankEntryTCycles + BandCellsTCycleBound(bands.ColumnCells);
        }

        var axis = features.StreamsColumns || !features.StreamsRows ? GameBoyPackedCameraRuntime.Column : GameBoyPackedCameraRuntime.Row;
        return PackedCommitVBlankEntryTCycles + PackedEdgeCopyTCycleBound(axis, QueuesBothAxes(features, packed));
    }

    // CALL packed_camera_commit when an edge of the packed camera waits, then JP committed, if any; with no edge
    // waiting, it goes on after this.
    internal void EmitCallCommitIfEdgeWaits(string? committed)
    {
        var waits = builder.CreateLabel("camera_edge_waits");
        var none = builder.CreateLabel("camera_edge_none");
        EmitJumpIfCameraEdgeWaits(waits);
        builder.JumpAbsolute(none);
        builder.Label(waits);
        builder.JumpAbsolute(0xCD, PackedCommitLabel); // CALL
        if (committed is not null)
        {
            builder.JumpAbsolute(committed);
        }

        builder.Label(none);
    }

    // The kinds of the edges the program's camera queues: a column's and a row's apart when it queues them apart (always packed).
    private ushort[] CameraEdgeKinds =>
        QueuesDiagonalEdges
            ? [Stream.PendingDiagonalColumnKind, Stream.PendingDiagonalRowKind]
            : [Stream.PendingStreamKind];

    private void EmitJumpIfCameraEdgeWaits(string waits)
    {
        foreach (var edge in CameraEdgeKinds)
        {
            builder.LoadA(edge);
            builder.CompareImmediate(PendingStreamNone);
            builder.JumpAbsolute(0xC2, waits); // JP NZ
        }

        if (HasBands)
        {
            builder.LoadA(Bands.Count);
            builder.OrAFromA();
            builder.JumpAbsolute(0xC2, waits); // JP NZ
        }
    }

    private void EmitCollectibleCameraInit(GameBoyCameraConfig config)
    {
        if (!ChangesTiles)
        {
            return;
        }

        var streams = config.Plan.CanStreamColumns || ShownOnceScene is not null;
        var columnRows = streams
            ? VisibleWorldStreamColumnRows(config)
            : Math.Min(config.StreamHeight, BackgroundTileMapWidth - config.StreamY);
        RequireTileChanges().EmitCollectibleCameraInit(streams, columnRows, config.MapWidth);
    }

    private void EmitCollectibleEdgeList(ushort targetColumn, ushort sourceColumn, ushort? sourceHigh) =>
        tileChanges?.EmitCollectibleEdgeList(targetColumn, sourceColumn, sourceHigh);

    private void EmitCollectibleEdgeFree(ushort sourceColumn, ushort? sourceHigh) =>
        tileChanges?.EmitCollectibleEdgeFree(sourceColumn, sourceHigh);

    private void EmitCollectiblePatchSlots() => tileChanges?.EmitCollectiblePatchSlots();

    private void EmitCollectibleRowList(ushort targetRow, ushort sourceRow) =>
        tileChanges?.EmitCollectibleRowList(targetRow, sourceRow);

    private void EmitCollectiblePackedRowList(ushort targetRow, ushort sourceRow) =>
        tileChanges?.EmitCollectiblePackedRowList(targetRow, sourceRow);

    private void EmitCollectibleRowFree(ushort sourceRow) => tileChanges?.EmitCollectibleRowFree(sourceRow);

    private void EmitFrameWaitPublication() => video.EmitFrameWaitPublication();

    private void EmitUnlessDisplayHeld(Action wait, Action? held = null) => video.EmitUnlessDisplayHeld(wait, held);

    private void EmitVBlankJobs() => video.EmitVBlankJobs();

    private void EmitRequireVBlankRoom(int edgeTCycleBound, string noRoom) =>
        hardware.EmitRequireVBlankRoom(edgeTCycleBound, noRoom);

    private int LatestSafeEdgeStartLine(int edgeTCycleBound) =>
        hardware.LatestSafeEdgeStartLine(edgeTCycleBound);

    internal sealed record PackedCameraColumnsInfo(
        bool ColumnWord,
        int ResidentColumns,
        int NextLeading,
        int NextTrailing,
        int RingCells,
        int RingCellNextTrailing);
}
