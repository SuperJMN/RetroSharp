namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed partial class Portable2DGameBoyCamera
{
    private bool UsesPackedWorldRuntime => setup.UsesPackedWorldRuntime;

    internal readonly record struct GameBoyCameraConfig(int MapWidth, int StreamY, int StreamHeight, int SourceHeight, SdkCameraStreamPlan Plan);

    private const byte PendingStreamNone = 0;
    private const byte PendingStreamColumn = 1;
    private const byte PendingStreamRow = 2;
    private const byte PendingStreamQueued = 1;
    private const byte PendingStreamSingle = 1;
    private const byte PendingStreamDouble = 2;
    // Columns from the camera's left tile to its leading column: the columns the cursors hold.
    internal static int ResidentColumns => RingPlan.Columns.LeadingEdge + 1;

    // The camera's ring and edges as the plan states them, whatever the world: the world here is the buffer itself.
    internal static SdkCameraStreamPlan RingPlan => CameraStreamPlanFor(BackgroundBuffer.Width, BackgroundBuffer.Height, BackgroundBuffer.Height);

    private const int VisibleScreenTileHeight = 18;
    private const int BackgroundTileMapWidth = 32;
    private const int BackgroundTileMapHeight = 32;
    // Diagonal vertical-motion refill lives in Portable2D.GameBoy (Portable2DGameBoyCameraEmitter).
    // Prefetch the next column edge two pixels into each tile, so the freshly revealed column is
    // already resident and the camera never has to stall at the tile boundary.
    private const byte DiagonalColumnPrefetchFineOffset = 4;

    internal void EmitSetupCameraStart() => EmitCameraStart(SetupCamera());

    internal void EmitRestartRedrawColumns()
    {
        var config = SetupCamera();
        var left = -CameraStart.Over(config.MapWidth, config.StreamHeight, config.StreamY).ImageColumn; // the scene's first column's tilemap column
        RequireTileChanges().EmitCollectibleRedrawColumns(
            Math.Min(BackgroundTileMapWidth, config.MapWidth),
            left == 0 ? null : () => builder.AddAImmediate(left));
    }

    /// <summary>
    /// The program initializes its camera again after the boot's setup, so it needs <see cref="SdkCameraInit.RestartLabel"/>.
    /// Whether it does is decided in <see cref="SdkCameraInit.Restarts"/>.
    /// </summary>
    internal bool RestartsCamera => CameraRestarts.Count > 0;

    internal PackedCameraColumnsInfo? PackedCameraColumns()
    {
        if (!usesPackedCameraRuntime || !Streaming.StreamsDiagonally)
        {
            return null;
        }

        var config = SetupCamera();
        var columns = config.Plan.Columns;
        return new PackedCameraColumnsInfo(
            ColumnWord(config),
            ResidentColumns,
            columns.NextLeading,
            columns.NextTrailing,
            columns.RingCells,
            columns.RingCell(columns.NextTrailing));
    }

    // Keeps HL.
    private void StoreHl(ushort low, ushort? high)
    {
        builder.LoadAFromL();
        builder.StoreA(low);
        if (high is { } highAddress)
        {
            builder.LoadAFromH();
            builder.StoreA(highAddress);
        }
    }

    // L = the byte at `low`, and H the byte at `high` when there is one; H is kept otherwise.
    private void LoadHl(ushort low, ushort? high)
    {
        builder.LoadA(low);
        builder.LoadLFromA();
        if (high is { } highAddress)
        {
            builder.LoadA(highAddress);
            builder.LoadHFromA();
        }
    }

    /// <summary>
    /// <see cref="SdkCameraInit.RestartLabel"/>, in the fixed bank. It turns the LCD off from a vertical blank, copies the
    /// boot's tilemap again, where a tilemap in a switchable bank maps it and then the bank the caller runs from, and
    /// puts the scroll and the scroll the frame boundary publishes back at the boot's (0, 0), so no frame shows the old
    /// camera's scroll over the boot's screen.
    /// </summary>
    internal void EmitCameraRestartRoutine()
    {
        if (!RestartsCamera)
        {
            return;
        }

        builder.Label(SdkCameraInit.RestartLabel);
        hardware.LoadHighRamA(0x40); // LCDC
        hardware.EmitWaitForVBlankWhileShown("camera_restart");
        builder.XorA();
        hardware.StoreHighRamA(0x40); // LCDC: off
        var banked = setup.IsTileMapBanked;
        if (banked)
        {
            builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
            builder.Emit(0xF5); // PUSH AF
        }

        hardware.EmitStartupTilemapCopy(builder.CreateLabel("camera_restart_copy_tilemap"));
        if (banked)
        {
            builder.Emit(0xF1); // POP AF
            hardware.EmitSelectRomBankFromA();
        }

        hardware.EmitBootScroll(setup.PublishesScroll, CameraStart.BootScrollX, CameraStart.BootScrollY);
        builder.Emit(0xC9); // RET
    }

    private IReadOnlySet<Sdk2DCallSite>? cameraRestarts;

    internal IReadOnlySet<Sdk2DCallSite> CameraRestarts =>
        cameraRestarts ??= SdkCameraInit.Restarts(operations.CameraProgram, setup.MultiMap is not null);

    private SdkCameraInitCall? cameraSetup;
    private bool cameraSetupRead;

    /// <summary>
    /// The camera the boot sets up: the program's first initialization, or the camera over its world in a program that
    /// uses the camera and names none, or null when it never uses one (<see cref="SdkCameraInit.Setup"/>).
    /// </summary>
    internal SdkCameraInitCall? CameraSetup
    {
        get
        {
            if (!cameraSetupRead)
            {
                cameraSetup = SdkCameraInit.Setup(operations.CameraProgram, operations.CollisionProgram, CameraRules);
                cameraSetupRead = true;
            }

            return cameraSetup;
        }
    }

    /// <summary>
    /// The program's camera before Main: its setup's configuration, so a camera call compiles against it wherever it
    /// stands in the source (#1859), and its start, so no step that runs before a later initialization reads camera RAM
    /// the boot left undefined (<see cref="SdkCameraInit.Setup"/>). The start writes RAM only.
    /// </summary>
    internal void EmitCameraSetup()
    {
        if (CameraSetup is not null)
        {
            EmitCameraStart(SetupCamera());
        }
        else if (setup.MultiMap is null)
        {
            // A program with no camera over a scene narrower or shorter than the screen still has its camera at the start,
            // which Camera.X, Camera.Y and Sprite.DrawWorld read (#3626, #3636); under activation each commit stores it.
            if (CameraStart.StartsLeft)
            {
                expressions.EmitStoreSplitWordImmediate(
                    Cam.XLow,
                    Cam.XHigh,
                    CameraStart.OneScene.Column * 8 & 0xFFFF);
            }

            if (CameraStart.OneScene.Row != 0)
            {
                expressions.EmitStoreSplitWordImmediate(
                    Cam.YLow,
                    Cam.YHigh,
                    CameraStart.OneScene.Row * 8 & 0xFFFF);
            }
        }
    }

    // What the camera may name over the world, which an initialization must fit and the camera over the world covers: the
    // stream row is one of the 32 tilemap rows, and the rows below it that do not fit are streamed when the program
    // streams rows. The world's rows start at its stream row, or at row 0 when it repeats vertically.
    private SdkCameraInitRules CameraRules()
    {
        if (setup.MapColumnHeight == 0)
        {
            throw new InternalCompilerError("The camera reached emission without scene data.");
        }

        return new SdkCameraInitRules(background.TargetName, setup.MapDataStride, setup.MapColumnHeight)
        {
            WorldRow = setup.MapRowPadding,
            StreamRows = 32,
            ClipsHeight = ProgramQueuesRowStreaming(),
        };
    }

    // The camera an initialization sets up (SetupCamera). Over a repeating world it shows the world's rows, whatever rows
    // the call names.
    private GameBoyCameraConfig CameraConfigFor(SdkCameraInitCall init)
    {
        var rules = CameraRules();
        if (setup.RepeatsWorldVertically)
        {
            init = SdkVerticalRepeat.Camera(rules, init, background.StaticSetup.VerticalRepeatAt);
        }

        // Check the written band first. Activated worlds stream the whole composite from row zero.
        if (setup.MultiMap is not null)
        {
            var size = background.CompositeWorld!.Size;
            SdkCameraInit.Require(rules with { ClipsHeight = true }, init.WithSceneSources(size.WidthAt, size.HeightAt));
            init = new SdkCameraInitCall(size.Width, 0, size.Height).WithSceneSources(size.WidthAt, size.HeightAt);
        }

        SdkCameraInit.Require(rules, init);
        var (mapWidth, y, requestedHeight) = init;

        if (setup.RepeatsWorldVertically)
        {
            RequireVerticalRepeat(background.StaticSetup.VerticalRepeatAt, y);
        }

        return new GameBoyCameraConfig(mapWidth, y, requestedHeight, setup.MapColumnHeight, CreateCameraStreamPlan(mapWidth, y, requestedHeight));
    }

    // The tilemap row of the band's first row at the camera's start, before the ring wraps it: a packed band the call
    // starts below the rows above the world begins that far lower, and an image that holds the camera's start below its
    // top row lower by the rows above the scene it shows.
    private int StartBandRow(GameBoyCameraConfig config) =>
        (usesPackedCameraRuntime ? Math.Max(0, config.StreamY - setup.MapRowPadding) : 0) - CameraStart.OneScene.ImageRow;

    private void EmitCameraStart(GameBoyCameraConfig config)
    {
        var plan = config.Plan;
        if (CameraWalksActiveWorld)
        {
            EmitActiveWorldCameraStartColumns(config);
        }
        else
        {
            EmitMapCameraStartColumns(config);
        }

        // The camera's Y at its start: 0, or above the program's one scene where it is shorter than the playfield (#3636),
        // or above the active world, by its start row in RAM (#3662).
        var startsInRam = CameraWalksActiveWorld && CameraStart.RowInRam;
        var startY = CameraStart.OneScene.Row * 8;
        if (startsInRam)
        {
            CameraStart.EmitActiveStartYToHl(builder);
            StoreHl(Cam.YLow, Cam.YHigh);
            builder.XorA();
        }
        else
        {
            builder.LoadAImmediate(startY & 0xFF);
            builder.StoreA(Cam.YLow);
            if (startY != 0)
            {
                builder.LoadAImmediate(startY >> 8 & 0xFF);
            }

            builder.StoreA(Cam.YHigh);
            if (startY != 0)
            {
                builder.XorA();
            }
        }

        builder.StoreA(Cam.FineY);
        if (usesPackedCameraRuntime)
        {
            EmitInitializePackedCameraRuntime();
        }

        // Animation arbitration inspects both queue families. Clear both because
        // unused DMG WRAM does not have a defined power-on value.
        builder.LoadAImmediate(0);
        builder.StoreA(Stream.PendingStreamKind);
        builder.StoreA(Ext.PendingStreamCount);
        builder.StoreA(Stream.PendingDiagonalColumnKind);
        builder.StoreA(Ext.PendingDiagonalColumnCount);
        builder.StoreA(Stream.PendingDiagonalRowKind);
        builder.StoreA(Ext.PendingDiagonalRowCount);
        if (QueuesDiagonalEdges)
        {
            if (usesPackedCameraRuntime)
            {
                builder.StoreA(Packed.DiagonalColumnPrefetchLatch);
                builder.StoreA(Packed.DiagonalVerticalMotionCountdown);
                builder.StoreA(Packed.DiagonalRowPrefetchLatch);
            }

            if (CameraStep(config).EdgesTakeTurns)
            {
                builder.LoadAImmediate(PendingStreamColumn);
                builder.StoreA(Stream.PendingDiagonalNextStreamKind);
            }
        }

        // A row is written after the camera steps onto it, so the row cursors rest on the edges the
        // last steps brought into view. The cursors count the camera's tilemap rows, which the map data follows,
        // padded with the rows above the world (the packed camera's prepare reads those rows as empty, #2093). A packed
        // band the call starts below those rows begins that far lower, and an image that holds the camera's start below
        // its top row lower by the rows above the scene it shows (SdkCameraStart.ImageRow, #3636). A camera
        // that streams rows starts them at its start row, which SCY shows (SdkCameraStart.ScrollRow, #3651). Over the
        // active world the start row is its own, from RAM, and its first row lies at a tilemap row of its own.
        var rows = plan.Rows;
        var bandRow = StartBandRow(config);
        var (top, bottom) = (CameraStart.OneScene.ScrollRow + rows.TrailingEdge, CameraStart.OneScene.ScrollRow + rows.LeadingEdge);
        EmitStartRingRowToA(top);
        builder.StoreA(Cam.TopBackgroundRow);
        EmitStartRingRowToA(bottom);
        builder.StoreA(Cam.BottomBackgroundRow);
        if (BlanksRowsPastScene)
        {
            // The source rows are words that never count round (#3640).
            EmitStartSourceRowToA(top);
            builder.StoreA(Cam.TopSourceRow);
            EmitStartSourceRowToA(bottom);
            builder.StoreA(Cam.BottomSourceRow);
        }
        else
        {
            builder.LoadAImmediate(rows.SourceCell(rows.TrailingEdge));
            builder.StoreA(Cam.TopSourceRow);
            builder.LoadAImmediate(rows.SourceCell(rows.LeadingEdge));
            builder.StoreA(Cam.BottomSourceRow);
        }

        EmitRowWordsStarted(builder, CameraWalksActiveWorld ? null : top);

        EmitCollectibleCameraInit(config);
        EmitResetBands();

        // The tile map row that shows a row from the camera's start. Without row streaming that start is the scene's first
        // row, wherever the image holds it.
        void EmitStartRingRowToA(int row)
        {
            if (!CameraWalksActiveWorld || (BlanksRowsPastScene && !startsInRam))
            {
                builder.LoadAImmediate(rows.RingCell(bandRow + row));
                return;
            }

            if (BlanksRowsPastScene)
            {
                builder.LoadA(Activation.StartRow);
            }
            else
            {
                EmitActiveFirstRowToA();
            }

            builder.AddAImmediate(row);
            builder.AndImmediate(rows.RingCells - 1);
        }

        // The scene's row there.
        void EmitStartSourceRowToA(int row)
        {
            if (!CameraWalksActiveWorld)
            {
                builder.LoadAImmediate(row & 0xFF);
                return;
            }

            EmitActiveFirstRowToA();
            builder.Emit(0x2F); // CPL
            builder.AddAImmediate(row + 1);
        }

        // The active scene's first row, in rows from the camera's start.
        void EmitActiveFirstRowToA()
        {
            builder.LoadA(Activation.StreamY);
            if (startsInRam)
            {
                builder.LoadBFromA();
                builder.LoadA(Activation.StartRow);
                builder.LoadCFromA();
                builder.LoadAFromB();
                builder.SubtractAFromC();
            }
        }
    }

    // The camera's columns at the active world's start (GameBoyCameraStart), with its source columns counted round that
    // world's (#1510): a camera that starts after a world activates, as Camera.Follow does, walks that world. The world's
    // origin is 32 columns apart from the others', so the tilemap columns are those of the map's first column.
    private void EmitActiveWorldCameraStartColumns(GameBoyCameraConfig config)
    {
        var plan = config.Plan;
        ushort? Wide(ushort high) => ColumnWord(config) ? high : null;
        if (CameraStart.InRam)
        {
            // The start's column, and its X, eight pixels a column from the map's first.
            CameraStart.EmitActiveStartColumnToHl(builder);
            StoreHl(Cam.ScreenLeftColumn, Wide(Ext.ScreenLeftColumnHigh));
            builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times
            StoreHl(Cam.XLow, Cam.XHigh);
            builder.XorA();
            builder.StoreA(Cam.FineX);
        }
        else
        {
            EmitCopyWord(
                Activation.OriginPixelXLow,
                Activation.OriginPixelXHigh,
                Cam.XLow,
                Cam.XHigh);
            builder.XorA();
            builder.StoreA(Cam.FineX);
            EmitLoadColumnToHl(Activation.OriginTileXLow, Wide(Activation.OriginTileXHigh));
            StoreHl(Cam.ScreenLeftColumn, Wide(Ext.ScreenLeftColumnHigh));
        }

        var columns = plan.Columns;
        CameraStart.EmitRingColumns(builder, columns, CameraStart.InRam ? null : 0);
        EmitStartSourceColumn(columns.NextLeading, Cam.RightSourceColumn, Wide(Ext.RightSourceColumnHigh));
        EmitStartSourceColumn(columns.NextTrailing, Cam.LeftSourceColumn, Wide(Ext.LeftSourceColumnHigh));
    }

    // The source column `offset` columns past the camera's, counted round the active world's.
    private void EmitStartSourceColumn(int offset, ushort low, ushort? high)
    {
        EmitLoadColumnToHl(Cam.ScreenLeftColumn, high is null ? null : Ext.ScreenLeftColumnHigh);
        builder.LoadDe(unchecked((ushort)offset));
        builder.AddHlDe();
        EmitCallActiveWorldColumn();
        StoreHl(low, high);
    }

    // The camera's start over the program's one scene. The start column (GameBoyCameraStart) is left of a scene the
    // screen shows once, whose columns are the world columns themselves, signed words (ColumnWord); else the map's first.
    private void EmitMapCameraStartColumns(GameBoyCameraConfig config)
    {
        var plan = config.Plan;
        var start = CameraStart.OneScene.Column;
        List<(ushort Address, int Value)> position =
        [
            (Cam.XLow, start * 8),
            (Cam.XHigh, start * 8 >> 8),
            (Cam.FineX, 0),
            (Cam.ScreenLeftColumn, start),
        ];
        if (ColumnWord(config))
        {
            position.Add((Ext.ScreenLeftColumnHigh, start >> 8));
        }

        // A loads a byte only where it differs from the last one stored.
        int? loaded = null;
        foreach (var (address, value) in position)
        {
            if (loaded != (value & 0xFF))
            {
                loaded = value & 0xFF;
                builder.LoadAImmediate(loaded.Value);
            }

            builder.StoreA(address);
        }

        var columns = plan.Columns;
        CameraStart.EmitRingColumns(builder, columns, start);
        int Source(int offset) => ShowsSceneOnce ? (start + offset) & 0xFFFF : columns.SourceCell(start + offset);
        if (!ColumnWord(config))
        {
            builder.LoadAImmediate(Source(columns.NextLeading));
            builder.StoreA(Cam.RightSourceColumn);
            builder.LoadAImmediate(Source(columns.NextTrailing));
            builder.StoreA(Cam.LeftSourceColumn);
        }
        else
        {
            expressions.EmitStoreSplitWordImmediate(
                Cam.RightSourceColumn,
                Ext.RightSourceColumnHigh,
                Source(columns.NextLeading));
            expressions.EmitStoreSplitWordImmediate(
                Cam.LeftSourceColumn,
                Ext.LeftSourceColumnHigh,
                Source(columns.NextTrailing));
        }
    }

    // A repeating world streams its rows from the camera's own cursors, which wrap at its height,
    // into the 32-row tilemap the boot filled with its rows in turn. A packed world prepares edges
    // inside its extent and an activated world changes height, so neither repeats.
    private void RequireVerticalRepeat(SourceSpan at, int streamY)
    {
        if (setup.MultiMap is not null)
        {
            throw SdkVerticalRepeat.Unsupported("gb", at, "it activates scenes; use a single scene");
        }

        if (usesPackedCameraRuntime)
        {
            throw SdkVerticalRepeat.Unsupported(
                "gb", at,
                $"Scene.Load packs its data; use a scene up to {SdkWorldSetShape.ByteMapRows} rows and {byte.MaxValue} columns without animated tiles");
        }

        SdkVerticalRepeat.RequireScene("gb", at, streamY, setup.MapColumnHeight);
    }

    internal static readonly Size2D BackgroundBuffer = new(BackgroundTileMapWidth, BackgroundTileMapWidth);

    // The 32x32 background tilemap streams columns and rows. The band keeps the rows from its
    // start to the bottom of the tilemap; a taller world streams the rest as rows.
    internal SdkCameraStreamPlan CreateCameraStreamPlan(int mapWidth, int streamY, int requestedHeight) =>
        CameraStreamPlanFor(
            mapWidth,
            setup.CameraWorldHeight + setup.MapRowPadding,
            Math.Min(requestedHeight, BackgroundBuffer.Height - streamY),
            setup.RepeatsWorldVertically,
            PlayfieldRows,
            BlanksRowsPastScene);

    internal static SdkCameraStreamPlan CameraStreamPlanFor(
        int mapWidth,
        int mapHeight,
        int streamHeight,
        bool repeatsVertically = false,
        int? playfieldRows = null,
        bool cameraLeavesWorld = false) =>
        SdkCameraStreamPlan.Create(
            mapWidth,
            mapHeight,
            streamHeight,
            GameBoyTarget.Capabilities.ScreenTiles,
            BackgroundBuffer,
            bufferStreamsRows: true,
            repeatsVertically: repeatsVertically,
            playfieldRows: playfieldRows,
            cameraLeavesWorld: cameraLeavesWorld);

    internal void EmitPlacingBothCameraAxesForSetup() => EmitPlacingBothCameraAxes(SetupCamera());

    // A packed camera that moves both axes walks toward targets of its own, which the row prefetch reads: the row the
    // walk will bring into view is prepared ahead of it, where the camera streams rows.
    // Only a call that places both axes ages the "recent vertical motion" countdown, once a frame. The vertical walk
    // refreshes it whenever the camera actually scrolls vertically, so
    // the horizontal column prefetch fires after vertical motion until the countdown runs out. A program that moves
    // the axes in separate calls never ages it, so after a vertical step the prefetch stays armed: only CPU cost,
    // as an early edge decode, never a video write outside the vertical blank.
    private void EmitPlacingBothCameraAxes(GameBoyCameraConfig config)
    {
        if (usesPackedCameraRuntime && Streaming.StreamsRows)
        {
            EmitPrefetchPackedDiagonalRow(config);
        }

        if (usesPackedCameraRuntime)
        {
            var ageDone = builder.CreateLabel("packed_camera_vertical_motion_age_done");
            builder.LoadA(Packed.DiagonalVerticalMotionCountdown);
            builder.CompareImmediate(0);
            builder.JumpAbsolute(0xCA, ageDone);
            builder.SubtractAImmediate(1);
            builder.StoreA(Packed.DiagonalVerticalMotionCountdown);
            builder.Label(ageDone);
        }
    }

    internal void EmitApplyCamera()
    {
        // The unpacked camera's commit copies what it staged, before any vertical blank this application waits for.
        EmitStageCall();

        // A program that never waits for a frame applies its camera in the next vertical blank, as a frame wait would:
        // its scroll, its edges and the drain after them start from the blank's first line (#1807), and a loop that
        // applies its camera so applies it at most once a frame. The packed camera's commit of a waiting edge waits
        // for that vertical blank itself, once its edges are prepared (EmitPackedCommitRoutine).
        if (!setup.WaitsForFrames)
        {
            if (HasBands)
            {
                EmitCopyWord(Cam.XLow, Cam.XHigh, Packed.VisibleCameraXLow, Packed.VisibleCameraXHigh);
                EmitPublishCameraScroll();
                builder.Call(Portable2DGameBoyPicture.ComposeLabel);
                builder.Call(BandFrameLabel);
            }

            EmitUnlessDisplayHeld(() =>
            {
                var commitWaits = builder.CreateLabel("camera_apply_commit_waits");
                if (usesPackedCameraRuntime)
                {
                    EmitJumpIfCameraEdgeWaits(commitWaits);
                }

                hardware.EmitWaitVBlank(builder.CreateLabel("camera_apply_vblank"), frameBoundary: true);
                builder.Label(commitWaits);
            });
        }

        if (usesPackedCameraRuntime)
        {
            EmitApplyPackedCamera();
        }
        else
        {
            EmitApplyUnpackedCamera();
        }

        // Where it applies its camera, a program runs the vertical blank's jobs after the edges (EmitVBlankJobs), in the
        // vertical blank the application entered, if any. The packed camera's application in a program that waits for
        // frames enters none: its frame wait commits the edges and runs the jobs after them.
        if (!(usesPackedCameraRuntime && setup.WaitsForFrames))
        {
            EmitVBlankJobs();
        }
    }

    private void EmitApplyUnpackedCamera()
    {
        // The scroll is known before any edge streams. Publish X first, so that a program without
        // frame waits writes it at the start of the VBlank whatever the edge copy costs; a program
        // with them keeps it for the next frame wait (EmitStoreCameraScroll). Y is stored after the
        // commit, which a queued row can hold back (#1898). An edge the rest of the VBlank cannot
        // hold waits for a later one (see EmitCommitPendingEdges).
        if (QueuesDiagonalEdges)
        {
            // A simultaneous diagonal crossing drains one axis per VBlank. Keep both hardware
            // coordinates on the last fully resident viewport until the other edge is committed;
            // publishing both logical coordinates here would expose the still-pending edge for
            // one retained frame (most visibly when moving up/left).
            var publish = builder.CreateLabel("camera_apply_diagonal_publish");
            var hold = builder.CreateLabel("camera_apply_diagonal_hold");
            builder.LoadA(Stream.PendingDiagonalColumnKind);
            builder.CompareImmediate(PendingStreamNone);
            builder.JumpAbsolute(0xCA, publish); // JP Z,publish
            builder.LoadA(Stream.PendingDiagonalRowKind);
            builder.CompareImmediate(PendingStreamNone);
            builder.JumpAbsolute(0xC2, hold); // JP NZ,hold: both edges pending
            builder.Label(publish);
            EmitPublishCameraScroll();
            builder.Label(hold);
        }
        else
        {
            CameraStart.EmitScrollXToA(builder);
            EmitStoreCameraScroll(GameBoyLoweringMemory.VBlankScroll.X, 0x43);
        }

        // Commit the columns and rows the camera's walk queued while this VBlank still holds them; an edge it does not
        // hold commits first in the next frame wait (EmitFrameWaitCommit). This replaces the per-crossing extra
        // WaitVBlank, so a scrolling frame no longer costs two VBlanks for a single audio update.
        // A camera that never moves queues none, so its program has no commit.
        if (CommitsUnpackedCamera)
        {
            builder.JumpAbsolute(0xCD, CommitLabel); // CALL
        }

        if (QueuesDiagonalEdges)
        {
            return;
        }

        // A row the commit left queued (the VBlank had no room for it) is one the new vertical scroll
        // reveals, so the scroll keeps its last value until a later VBlank writes it (#1898). The Y store
        // follows the commit and is not part of the edge's T-cycle bound; it rests on the room check's
        // rounding slack of about a scanline, which is not measured.
        if (ProgramQueuesRowStreaming())
        {
            var rowWaits = builder.CreateLabel("camera_apply_row_waits");
            builder.LoadA(Stream.PendingStreamKind);
            builder.CompareImmediate(PendingStreamRow);
            builder.JumpAbsolute(0xCA, rowWaits); // JP Z,rowWaits
            builder.LoadA(Cam.YLow);
            EmitStoreCameraScroll(GameBoyLoweringMemory.VBlankScroll.Y, 0x42);
            builder.Label(rowWaits);
            return;
        }

        CameraStart.EmitScrollYToA(builder);
        EmitStoreCameraScroll(GameBoyLoweringMemory.VBlankScroll.Y, 0x42);
    }

    private void EmitPublishCameraScroll()
    {
        CameraStart.EmitScrollXToA(builder);
        EmitStoreCameraScroll(GameBoyLoweringMemory.VBlankScroll.X, 0x43);
        CameraStart.EmitScrollYToA(builder);
        EmitStoreCameraScroll(GameBoyLoweringMemory.VBlankScroll.Y, 0x42);
    }

    // A = the camera's scroll on one axis. A program that waits for frames keeps it in the scroll shadow, and
    // the next frame wait writes it right after it publishes the sprites drawn with this camera, so the
    // background never leads them by a camera step (#1566). The edges the unpacked camera's Apply streams are
    // written a vertical blank before that scroll shows them, while the spare tilemap columns and rows hold them;
    // the packed camera's are written by that frame wait, after the scroll, in the same vertical blank (#2089).
    private void EmitStoreCameraScroll(ushort shadow, byte register)
    {
        if (PublishesCameraScroll)
        {
            builder.StoreA(shadow);
        }
        else
        {
            hardware.StoreHighRamA(register);
        }
    }
}
