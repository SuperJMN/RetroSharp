namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed partial class Portable2DNesCamera
{
    /// <summary>
    /// At boot, which zeroed the camera state (its publication <see cref="CameraPublicationStateReady"/>) and the
    /// packed runtime's: no slot selected, and the first frame boundary writes the scroll of the camera at rest, with
    /// the NMI enabled.
    /// </summary>
    public void EmitScrollInitialization()
    {
        if (usePackedColumns)
        {
            builder.LoadAImmediate(NesPackedCameraRuntime.NoSlot);
            builder.StoreAAbsolute(Packed.SelectedSlot);
        }

        EmitInitialBands();
        EmitCaptureCameraScroll();
    }

    internal void EmitConfiguredCameraStart() => EmitCameraStart(ConfiguredCamera());

    internal void EmitCameraRestartRenderStart() =>
        hardware.EmitRenderStart(
            DefersCameraScroll,
            PpuControlBase,
            showsPicture: !setup.HoldsBootDisplay,
            label: builder.CreateLabel("camera_restart_render_start"));

    internal void EmitCameraRestartDropBox() => ScenePage.EmitDropBoxAtRestart();

    internal void EmitCameraRestartCaptureScroll() => EmitCaptureCameraScroll();

    internal void EmitJumpWhileCameraPageShown(string label) => EmitJumpWhilePageShown(label);

    internal void EmitJumpWhileCameraSceneRowsLeft(string label) => EmitJumpWhileSceneRowsLeft(label);

    /// <summary>
    /// The program initializes its camera again after the boot's setup, so it needs <see cref="SdkCameraInit.RestartLabel"/>.
    /// Whether it does is decided in <see cref="SdkCameraInit.Restarts"/>.
    /// </summary>
    internal bool RestartsCamera => CameraRestarts.Count > 0;

    /// <summary>
    /// <see cref="SdkCameraInit.RestartLabel"/>, fixed-resident: at the next vertical blank it turns rendering and the NMI
    /// off and rewinds the animated tiles to the frames the scene's source holds, leaving them running or held as they were.
    /// </summary>
    public void EmitScrollRestartRoutine()
    {
        if (!RestartsCamera)
        {
            return;
        }

        builder.Label(SdkCameraInit.RestartLabel);
        hardware.EmitAwaitVerticalBlank(releasesBootHold: false); // the restart keeps the boot's hold (#2370)
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(0x2001);
        builder.StoreAAbsolute(0x2000);
        if (HasTileAnimation && Background.Image.Runtime.PackedMap is { } map)
        {
            ram.WorldPack.Frames.EmitReset(map.Animations);
        }
        builder.Return();
    }

    /// <summary>
    /// The program's camera at boot: its setup's configuration, so every frame boundary and camera call compiles
    /// against it wherever it stands in the source (#1859), and its start, so every step that runs before a later
    /// initialization finds the camera it sets up (<see cref="SdkCameraInit.Setup"/>). The start writes RAM only, before rendering starts.
    /// </summary>
    public void EmitInitialScroll()
    {
        if (SdkCameraInit.Setup(operations.CameraProgram, operations.CollisionProgram, CameraRules) is { } init)
        {
            var config = ConfigureCamera(init);
            EmitCameraStart(config);
            if (StartsLeft(config) || StartsAbove(config))
            {
                // The boot captured the scroll of the zeroed camera; the first frame boundary writes the start's.
                EmitCaptureCameraScroll();
            }
        }
    }

    // What the camera may name over the world, which an initialization must fit and the camera over the world covers.
    // Four-screen nametables buffer the rows that fit below the stream row; the two visible nametables must hold the
    // whole area. Each camera writes the world's rows from its stream row, while the world's upload put them from the
    // world's own stream row, so the two must be one row (#1608, #1615). A program that packs its worlds streams each of
    // them as one shape, the widest and tallest world's (#2267): its camera covers that shape, and Camera.Follow bounds
    // it to the active world's own size.
    private SdkCameraInitRules CameraRules()
    {
        if (setup.SingleMapWidth is not { } singleWidth || setup.SingleMapHeight is not { } singleHeight)
        {
            throw new InternalCompilerError("The camera reached emission without scene data.");
        }

        var (worldWidth, worldHeight) = setup.PacksWorlds
            ? (setup.PackedWidth!.Value, setup.PackedHeight!.Value)
            : (singleWidth, singleHeight);
        var world = new SdkCameraInitRules(NesTarget.Intrinsics.TargetName, worldWidth, worldHeight)
        {
            WorldRow = setup.WorldStreamY,
            StartsAtWorldRow = true,
        };
        return useFourScreenNametables
            ? world with
            {
                StreamRows = 60,
                ClipsHeight = true,
            }
            : world with { StreamRows = 30 };
    }

    private NesCameraConfig ConfigureCamera(SdkCameraInitCall init)
    {
        var rules = CameraRules();
        // Over a repeating world the camera shows the world's rows, whatever rows the call names.
        if (setup.RepeatsWorldVertically)
        {
            init = SdkVerticalRepeat.Camera(rules, init, Background.StaticSetupPlan.VerticalRepeatAt);
        }

        var (mapWidth, streamY, height) = (init.Width, init.StreamY, init.Height);
        var worldHeight = rules.WorldHeight;
        SdkCameraInit.Require(rules, init);
        if (setup.PacksWorlds)
        {
            (mapWidth, height) = (rules.WorldWidth, worldHeight);
        }

        // The camera names the rows where the name tables show them: from the band row, below the stream row where the
        // image starts above the scene (#3666).
        streamY -= setup.WorldImageStartRow;
        var bufferedHeight = useFourScreenNametables ? Math.Min(height, 60 - streamY) : height;

        if (setup.RepeatsWorldVertically)
        {
            RequireVerticalRepeat(Background.StaticSetupPlan.VerticalRepeatAt, mapWidth, streamY, worldHeight);
        }

        var streamsColumnsOnFourScreen = useFourScreenNametables
            && !usePackedColumns
            && Repetition() == NesRepetitionMode.Repeat
            && !setup.RepeatsWorldVertically
            && NesPackedCameraRuntime.RingColumns % mapWidth != 0;
        var explicitStreamBand = operations.CameraProgram.InitsInCallOrder().Count > 0;
        var config = new NesCameraConfig(mapWidth, worldHeight, streamY, bufferedHeight, useFourScreenNametables, setup.RepeatsWorldVertically, PlayfieldRows, streamsColumnsOnFourScreen, explicitStreamBand);
        cameraConfig = config;
        // A camera that moves vertically is refused over a world taller than the nametables hold; every other camera
        // takes the fixed columns, which hold the rows it shows from the top.
        if (Streaming.StreamsRows)
        {
            config.RequireNoRowStreaming(Background.StaticSetupPlan);
        }

        if (!usePackedColumns && config.CanStreamColumns)
        {
            var rawCommit = NesRawColumnCommit.For(config, setup, Background);
            hardware.RequireRawColumnCommitBudget(
                rawCommit.Cycles,
                rawCommit.Rows,
                rawCommit.AttributeRows,
                $"NES camera over a {config.MapWidth}-column scene kept whole in ROM streaming columns of {config.RawColumnRows} rows");
        }

        // A packed camera's refusals and its lead's column runtime belong to its configuration, so its steps only use
        // them. The camera the program moves horizontally is refused where a step would stream its columns (#3655).
        if (KeepsColumnLead(config))
        {
            RegisterPackedColumnRuntime(config, init.Span);
        }
        else if (usePackedColumns && Streaming.StreamsColumns
                 && config.CanStreamColumns)
        {
            RequireSupportedFourScreenPackedCamera(config, init.Span);
        }

        return config;
    }

    /// <summary>
    /// The camera's start at a world activation's commit, after the commit zeroed the camera's state: the packed
    /// camera's column window at world column 0, and the position left of a scene narrower than the screen (#3602) or
    /// above one shorter than the playfield (#3637) where the camera starts there.
    /// </summary>
    private void EmitActivationCameraStart()
    {
        EmitPackedWindowStart();
        if (cameraConfig is not { } config)
        {
            return;
        }

        if (StartsLeft(config))
        {
            EmitStartLeft(config);
        }

        if (StartsAbove(config))
        {
            EmitStartAbove();
        }
    }

    /// <summary>
    /// Points the packed camera's column window at world column 0, where a world activation's commit leaves the
    /// camera of a program that packs its worlds (#2267); a program whose camera streams no column has none.
    /// </summary>
    private void EmitPackedWindowStart()
    {
        if (usePackedColumns && cameraConfig is { CanStreamColumns: true } config)
        {
            builder.LoadAImmediate(0);
            EmitPackedWindowStart(config);
        }
    }

    // The camera starts on world column 0 with the uploaded nametables holding its first 64 columns. The pending
    // descriptor names a column inside that window, so folding it before the first commit changes nothing. Takes A
    // at 0 and leaves it at 0.
    private void EmitPackedWindowStart(NesCameraConfig config)
    {
        builder.StoreAAbsolute(Packed.ColumnWindowLow);
        builder.StoreAAbsolute(PendingWindowColumn);
        builder.LoadAImmediate(NesPackedCameraRuntime.RingColumns);
        builder.StoreAAbsolute(Packed.ColumnWindowWidth);
        if (KeepsColumnLead(config))
        {
            // The lead fills to the right until the camera crosses a tile (ADR 0015, migration step 6).
            builder.LoadAImmediate(NesPackedCameraRuntime.Positive);
            builder.StoreAAbsolute(Packed.FillDirection);
        }

        builder.LoadAImmediate(0);
    }

    private void EmitCameraStart(NesCameraConfig config)
    {
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(CameraRam.X);
        builder.StoreAZeroPage(CameraRam.TileColumn);
        builder.StoreAZeroPage(CameraRam.TargetColumn);
        builder.StoreAZeroPage(CameraRam.SourceColumn);
        builder.StoreAZeroPage(CameraRam.NewX);
        if (!KeepsXInAByte(config) && !usePackedColumns)
        {
            // RAM holds garbage at power-on, and the walk to a set position carries x's high byte.
            builder.StoreAAbsolute(CameraRam.XHigh);
        }

        if (KeepsColumnWord(config))
        {
            builder.StoreAAbsolute(CameraRam.TileColumnHigh);
            builder.StoreAAbsolute(CameraRam.SourceColumnHigh);
        }

        builder.StoreAAbsolute(CameraRam.PendingStreamFlags);
        if (LeavesOutAMovingAxis)
        {
            // The X target starts at the camera's start, as the boot's RAM clear starts it, so a call that sets the Y alone,
            // whose walk takes the X to that target, leaves the X there, not where a call before the camera's
            // initialization set it (#3609). The Y target needs no start: only a call that sets the Y walks to it.
            builder.StoreAAbsolute(CameraRam.WalkTarget);
            builder.StoreAAbsolute(CameraRam.WalkTargetHigh);
        }

        if (usePackedColumns)
        {
            builder.StoreAAbsolute(CameraRam.XHigh);
            builder.StoreAAbsolute(CameraRam.YHigh);
            builder.StoreAAbsolute(Packed.PendingAxes);
            builder.StoreAAbsolute(Packed.VisibleCameraXLow);
            builder.StoreAAbsolute(Packed.VisibleCameraXHigh);
            builder.StoreAAbsolute(Packed.VisibleCameraYLow);
            builder.StoreAAbsolute(Packed.VisibleCameraYHigh);
            builder.StoreAAbsolute(Packed.VisibleCameraTileColumn);
            if (PublishesVisibleTileColumnHigh)
            {
                builder.StoreAAbsolute(Packed.VisibleCameraTileColumnHigh);
            }

            builder.StoreAAbsolute(Packed.VisibleCameraTileRow);
            if (UsesStaticColumnCommit(config))
            {
                builder.StoreAAbsolute(Packed.ReadyColumns);
            }

            if (PreparesColumnPairs(config))
            {
                // A lead's pair holds both slots until its commit (#1589), and the lead prepares a pair only into two
                // free slots: a camera initialised while a pair is pending drops it with both slots.
                builder.StoreAAbsolute(checked((ushort)(Packed.SlotMetadata(0) + NesPackedCameraRuntime.StateOffset)));
                builder.StoreAAbsolute(checked((ushort)(Packed.SlotMetadata(1) + NesPackedCameraRuntime.StateOffset)));
            }

            if (config.CanStreamColumns)
            {
                EmitPackedWindowStart(config);
            }
        }

        if (useFourScreenNametables)
        {
            builder.StoreAZeroPage(CameraRam.Y);
            builder.StoreAZeroPage(CameraRam.TileRow);
            builder.StoreAZeroPage(CameraRam.NewY);
            if (!KeepsYInAByte(config))
            {
                builder.StoreAAbsolute(CameraRam.YHigh);
            }
        }

        if (StartsLeft(config))
        {
            EmitStartLeft(config);
        }

        if (StartsAbove(config))
        {
            EmitStartAbove();
        }
    }

    // A repeating world fills the four-screen nametables with its rows in turn, so its camera streams
    // no rows: the tile row counts round the 60 rows and the camera Y is a word without end. Its
    // height must divide those rows, and its columns must all stay resident.
    private void RequireVerticalRepeat(SourceSpan at, int mapWidth, int streamY, int worldHeight)
    {
        if (setup.HasCompiledWorlds)
        {
            throw SdkVerticalRepeat.Unsupported("nes", at, "it activates scenes; use a single scene");
        }

        if (usePackedColumns)
        {
            throw SdkVerticalRepeat.Unsupported("nes", at, "Scene.Load packs its data; use at most 32 rows and no animated tiles");
        }

        SdkVerticalRepeat.RequireScene("nes", at, streamY, worldHeight);
        if (NesCameraConfig.FourScreenRows % worldHeight != 0)
        {
            throw SdkVerticalRepeat.Unsupported(
                "nes", at,
                $"its {worldHeight} rows do not divide the {NesCameraConfig.FourScreenRows} rows of the four-screen nametables; use 1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30 or 60 rows");
        }

        var residentColumns = useFourScreenNametables ? 64 : 32;
        var vertical = useFourScreenNametables ? "" : " (64 when the camera also moves vertically)";
        if (mapWidth > residentColumns)
        {
            throw SdkVerticalRepeat.Unsupported(
                "nes", at,
                $"its camera would stream columns of a scene {mapWidth} columns wide, and a repeating scene keeps all its columns in the nametables; use at most {residentColumns} columns{vertical}, or write the rows out instead of repeating them");
        }
    }

    private bool? leavesOutAMovingAxis;

    // Whether a placement of the program leaves out an axis its camera moves on (Camera.SetX, Camera.SetY), so the
    // target a call before a camera initialization stored on that axis would otherwise outlive it: a placement that
    // sets every axis the camera moves on stores every target.
    private bool LeavesOutAMovingAxis => leavesOutAMovingAxis ??=
        operations.CameraProgram.SetPositionsEachOnce()
            .Any(position => (Streaming.MovingAxes & ~position.Sets) != ScrollAxes.None);

    // The NES facts of the camera's step. Its single streaming slot commits one tile edge a frame on each axis, but a
    // camera that keeps a lead of written columns walks horizontally only over columns its window holds (ADR 0015,
    // migration steps 6 to 8), so it crosses two columns a frame, which the lead's pairs refill in one vertical blank
    // where they fit; past the lead it trails at the rate the fill commits columns. A raw column covers the plan's
    // fixed column rows from the stream row (SdkCameraStreamPlan.FixedColumnRows; a packed column stages at most the 60 rows of the nametables).
    // The camera stops where those rows still cover the screen, the end of the band or of the world (#1605, #2110), so
    // the rows under a band or a world shorter than the screen show the world's cells or the empty tile. The walks
    // below keep X in a byte on a narrow world that scrolls, and Y in a byte where its range lies from 0 to 255.
    internal SdkCameraStepPlan CameraStep(NesCameraConfig config) => SdkCameraStepPlan.Create(
        config.Plan,
        config.StreamY,
        Streaming,
        new SdkCameraStepTarget
        {
            HorizontalEdgesPerFrame = KeepsColumnLead(config) ? 2 : 1,
            VerticalEdgesPerFrame = 1,
            ColumnsHoldFixedRows = !config.RepeatsVertically,
            MaximumColumnRows = usePackedColumns ? NesPackedCameraRuntime.MaximumColumnPayloadLength : null,
            XRange = CameraXRange(config),
            YRange = CameraYRange(config),
        });

    // The Y range the camera stands in, which its targets are kept in. Over scenes that do not repeat vertically, the
    // ring holds the tallest whole from row 0 (RequireNoRowStreaming) and the blank tile in its rows below it, up to a
    // HUD split's rows in the scenes' columns (NesScrollSplit.Beside), so the screen shows each scene once from every Y
    // from the one whose top is the ring's first row below the scene and the split, which shows the rows above a scene
    // blank (#3601), to the one whose last line shown, above the HUD or the row the bottom overscan crops, is on the
    // ring's last row above the split, one row higher where the bottom overscan's inset moves the picture down a row; past
    // either end it would show the ring's first rows or the HUD's; under the split, a scene's start above its top row,
    // whose rows past the split's the picture hides (#4096). Among packed scenes the top is the shortest's, the
    // highest the camera starts at (#3637), and the active scene's own top bounds a target after it where the tops differ
    // (EmitKeepYTargetBelowTheActiveTop). Over a scene that repeats, the Y takes any word.
    private (int Smallest, int Largest)? CameraYRange(NesCameraConfig config)
    {
        if (config.RepeatsVertically)
        {
            return null;
        }

        var ring = config.Plan.Ring.Height;
        var (blank, top) = setup.ScrollSplitTopScrollRow is { } splitTop
            ? (setup.ScrollSplitNameTableRow!.Value, SceneStarts().Select(start => start.ScrollRow).Append(splitTop).Min() * SdkCameraStreamPlan.TilePixels)
            : (ring, SceneTopYs(config).Min());
        var shown = Math.Min(
                        config.Plan.PlayfieldRows,
                        setup.ScreenTileHeight - setup.CroppedBottomRows)
                    + config.InsetRows;
        return (Math.Min(0, top), SdkCameraInit.LargestY(blank, shown));
    }

    // The camera's Y fits one byte: a camera that never moves vertically stands at 0 over a scene that does not repeat,
    // and one that moves stays in a range from 0 to 255.
    internal bool KeepsYInAByte(NesCameraConfig config) =>
        Streaming.StreamsRows
            ? CameraYRange(config) is { Smallest: >= 0, Largest: <= byte.MaxValue }
            : !config.RepeatsVertically;

    // The camera's X fits one byte: over scenes that all show once (no Scene.RepeatHorizontally), never reaches left
    // of column 0 (no still-ring signed X, no free walk past edges, no narrow-scene start left of 0), and scrolls at
    // most 255 pixels (width <= 63) (#2297).
    internal bool KeepsXInAByte(NesCameraConfig config) => KeepsXInAByteOf(config, setup, Background);

    private static bool KeepsXInAByteOf(NesCameraConfig config, NesCameraSetupContext setup, Portable2DNesBackgroundSetup background) =>
        !config.Plan.WideScrollX
        && RepetitionOf(setup) == NesRepetitionMode.ShowOnce
        && !KeepsSignedXOverAStillRingOf(config, setup, background)
        && !StreamsPastShownOnceScenesOf(config, setup, background)
        && !(config.CanStreamColumns && background.Scenes.Starts.Any(start => start.ScrollColumn < 0));

    // The widths of the scenes that declare Scene.RepeatHorizontally.
    private static IEnumerable<int> RepeatingSceneWidthsOf(NesCameraSetupContext setup) =>
        setup.CompiledSceneWidths is { } widths && setup.CompiledSceneRepeatsHorizontally is { } repeats
            ? widths.Where((_, index) => repeats[index])
            : setup.SingleMapWidth is { } width && setup.SingleSceneRepeatsHorizontally
                ? [width]
                : [];

    // A repeating scene kept on a static 64-column still ring whose width does not divide 64 (such as packed 33..63
    // column scenes, #4207) holds exact repeated columns only for X in [0, 256]; past 256 the ring wraps modulo 64
    // instead of modulo width (#2297).
    private static bool StillRingRepeatsWithoutWrappingOf(NesCameraConfig config, NesCameraSetupContext setup) =>
        !config.CanStreamColumns
        && RepetitionOf(setup) == NesRepetitionMode.Repeat
        && RepeatingSceneWidthsOf(setup).Any(width => NesPackedCameraRuntime.RingColumns % width != 0);

    // The X range the camera stands in, which its targets are kept in: a still ring's over scenes some of which show
    // once, [0, 256] for a still-ring repeating scene whose width does not divide 64, a byte's over a non-repeating
    // scene that scrolls at most 255 pixels with X kept in a byte, else none (#2297).
    private (int Smallest, int Largest)? CameraXRange(NesCameraConfig config) => CameraXRangeOf(config, setup, Background);

    private static (int Smallest, int Largest)? CameraXRangeOf(NesCameraConfig config, NesCameraSetupContext setup, Portable2DNesBackgroundSetup background) =>
        KeepsSignedXOverAStillRingOf(config, setup, background)
            ? StillRingXRangeOf(config, setup)
            : StillRingRepeatsWithoutWrappingOf(config, setup)
                ? (0, (config.Plan.Ring.Width - config.Plan.Viewport.Width) * SdkCameraStreamPlan.TilePixels)
                : KeepsXInAByteOf(config, setup, background) && (config.CanStreamColumns || config.MapWidth > 32)
                    ? (0, byte.MaxValue)
                    : null;

    internal void EmitApplyCamera()
    {
        var config = ConfiguredCamera();
        var applyLabel = builder.CreateLabel("camera_apply_now");
        var doneLabel = builder.CreateLabel("camera_apply_done");

        builder.LoadAAbsolute(CameraRam.ScrollApplied);
        builder.CompareImmediate(CameraPublicationStateReady);
        builder.BranchRelative(0xF0, applyLabel); // BEQ applyLabel
        builder.JumpAbsolute(doneLabel);

        builder.Label(applyLabel);
        if (DefersCameraScroll)
        {
            // Every frame wait applies the camera in its vertical blank, so an application outside one, such
            // as a camera moved after the frame wait, may run while the picture is drawn (#1575): it writes
            // nothing to the PPU and leaves the edge and the scroll to the next frame wait. It captures the
            // camera as it stands, which the next Draw uses, for that frame wait to show with its sprites.
            EmitCaptureCameraScroll();
        }
        else
        {
            // A program that never waits for a frame applies its camera where the program asks for it, in the next
            // vertical blank, which the application waits for as a frame boundary does: its edges, the redraw queue's
            // drain and its scroll reach the PPU while it draws nothing (#1807). A static band readies its columns
            // before that wait and settles them after the application, as the boundary does around its frame wait
            // (ADR 0015, migration step 5). The plain camera's pending column is staged before it too (#4717).
            var staticColumns = UsesStaticColumnCommit(config);
            if (staticColumns)
            {
                EmitStaticColumnStaging();
            }

            EmitStagePendingCameraColumn();
            if (HasBands)
            {
                EmitCaptureCameraScroll(); // the bands take more than the vertical blank leaves
            }

            hardware.EmitAwaitVerticalBlank();
            EmitCameraApplication(config, RefreshesEnteringAnimatedRuns(config));
            if (staticColumns)
            {
                EmitStaticColumnSettling();
            }
        }

        builder.Label(doneLabel);
    }
}
