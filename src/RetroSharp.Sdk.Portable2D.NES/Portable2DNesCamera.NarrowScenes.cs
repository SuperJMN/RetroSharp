namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

// The screen shows a scene narrower than itself once, with the empty tile beside it (#3522): the camera's column does
// not count round at such a scene's width, and its boxes find nothing outside it.
internal sealed partial class Portable2DNesCamera
{
    // The widest scene the camera shows: the scene's own width, which the camera's band may be narrower than,
    // or the widest of the scenes the program activates.
    private int WidestScene() =>
        (setup.CompiledSceneWidths is { } widths ? widths
        : setup.SingleMapWidth is { } width ? [width]
        : Enumerable.Empty<int>()).Max();

    // The widths of the scenes that show once horizontally (do not declare Scene.RepeatHorizontally).
    private static IEnumerable<int> ShownOnceSceneWidthsOf(NesCameraSetupContext setup) =>
        setup.CompiledSceneWidths is { } widths && setup.CompiledSceneRepeatsHorizontally is { } repeats
            ? widths.Where((_, index) => !repeats[index])
            : setup.SingleMapWidth is { } width && !setup.SingleSceneRepeatsHorizontally
                ? [width]
                : [];

    // Where the camera starts over the scenes it shows, as its description says (NesBackgroundWorld.StartOver): the
    // activation plan's worlds, or the one scene's; none in a program without a scene (Portable2DNesScenes.Starts).
    private IEnumerable<SdkCameraStart> SceneStarts() => Background.Scenes.Starts;

    // Whether the image of a scene shows it from a start left of its column 0, under a camera no call moves horizontally,
    // which stands at the name tables' column 0 (#3611): what reads the camera as a world position adds the start.
    internal bool ImageStartsLeft => SceneStarts().Any(start => start.ImageColumn < 0);

    // The start column of a camera that starts left of a scene (StartsLeft, #3602) or whose image holds a start left of
    // one (ImageStartsLeft, #3611): the scenes' one start, left of column 0, or none where the packed scenes' starts differ
    // (NesActivatedMaps.StartVaries) and the activation keeps the active scene's in RAM.
    internal int? ConstantStartColumn => setup.PacksWorlds && setup.StartVaries ? null : SceneStarts().First().Column;

    // The start column as an instruction's operand: the one start, a signed byte, or the active scene's in RAM.
    internal void EmitStartColumnOperand(Action<int> immediate, Action<ushort> absolute)
    {
        if (ConstantStartColumn is { } start)
        {
            immediate(start & 0xFF);
        }
        else
        {
            absolute(Activation.StartColumn);
        }
    }

    // A = the start column, or the low byte of its X in pixels.
    private void EmitStartColumnToA(bool pixels)
    {
        if (pixels && ConstantStartColumn is { } start)
        {
            builder.LoadAImmediate(start * 8 & 0xFF);
            return;
        }

        EmitStartColumnOperand(builder.LoadAImmediate, builder.LoadAAbsolute);
        for (var shift = 0; pixels && shift < 3; shift++)
        {
            builder.ShiftLeftA();
        }
    }

    // A = the high byte of the start column, and of its X in pixels, a start at most 16 columns left: $FF left of column
    // 0, which the one start is, else 0. Keeps the carry.
    internal void EmitStartColumnSignToA()
    {
        if (ConstantStartColumn is not null)
        {
            builder.LoadAImmediate(0xFF);
            return;
        }

        var done = builder.CreateLabel("nes_start_column_sign_done");
        builder.LoadAAbsolute(Activation.StartColumn);
        builder.BranchRelative(0xF0, done); // BEQ: a start of 0
        builder.LoadAImmediate(0xFF);
        builder.Label(done);
    }

    // A = the name-table column that shows world column A of a scene the name tables hold whole: the column less the
    // image's start column (#3611), a world column under 32 then showing in 0 to 47.
    internal void EmitWorldColumnToImageColumn()
    {
        if (!ImageStartsLeft)
        {
            return;
        }

        builder.SetCarry();
        EmitStartColumnOperand(builder.SubtractImmediate, builder.SubtractAbsolute);
    }

    // How the program's scenes show past their right edge: each its own way when the program mixes scenes that declare
    // Scene.RepeatHorizontally with scenes that do not (WorldActivation.ActiveShowsOnce), otherwise all repeat or all
    // show once (#3902, #4016).
    internal NesRepetitionMode Repetition() => RepetitionOf(setup);

    internal static NesRepetitionMode RepetitionOf(NesCameraSetupContext setup) =>
        setup.HasCompiledWorlds
            ? (setup.ShowsOnceVaries ? NesRepetitionMode.ActiveEntry
               : setup.CompiledSceneRepeatsHorizontally![0] ? NesRepetitionMode.Repeat
               : NesRepetitionMode.ShowOnce)
        : setup.SingleSceneRepeatsHorizontally ? NesRepetitionMode.Repeat
        : NesRepetitionMode.ShowOnce;

    // A camera that streams no columns, moves horizontally, and may reach left of column 0 (either via a free
    // placement or a centred narrow-scene start), over scenes some of which show once, keeps its X a signed word:
    // its ring holds each scene whole, and empty columns beside one shown once, which show it once from every X of the
    // range CameraStep keeps it in (#3522, #3612, #3902). A vertical-only camera or a follow over scenes at least as
    // wide as the screen stays at X >= 0 and skips the signed-word machinery.
    internal bool KeepsSignedXOverAStillRing(NesCameraConfig config) => KeepsSignedXOverAStillRingOf(config, setup, Background);

    private static bool KeepsSignedXOverAStillRingOf(NesCameraConfig config, NesCameraSetupContext setup, Portable2DNesBackgroundSetup background) =>
        !config.CanStreamColumns
        && RepetitionOf(setup) != NesRepetitionMode.Repeat
        && background.CameraStreaming.ScrollsBeforeOrigin(ScrollAxes.Horizontal);

    // The camera X a still ring of 64 columns shows its scenes once from: the narrowest shown-once scene's width less
    // the ring, so the ring's empty columns fill the screen left of that scene, up to the X whose screen starts at the
    // ring's 32nd column. Where scenes have different left bounds, EmitKeepXTargetInActiveStillRing clamps each target
    // to the active scene's own SmallestStillRingX (#3612, #3902).
    private (int Smallest, int Largest) StillRingXRange(NesCameraConfig config) => StillRingXRangeOf(config, setup);

    private static (int Smallest, int Largest) StillRingXRangeOf(NesCameraConfig config, NesCameraSetupContext setup)
    {
        var ring = config.Plan.Ring.Width;
        var narrowestShownOnce = ShownOnceSceneWidthsOf(setup).Min();
        return ((narrowestShownOnce - ring) * 8, (ring - config.Plan.Viewport.Width) * 8);
    }

    // Keeps the X target at or right of the active scene's smallest still-ring X, when scenes on a still ring have
    // different left bounds (NesActivatedMaps.SmallestStillRingXVaries, #3612, #3902).
    internal void EmitKeepXTargetInActiveStillRing(NesCameraConfig config)
    {
        if (!KeepsSignedXOverAStillRing(config) || !setup.SmallestStillRingXVaries)
        {
            return;
        }

        var done = builder.CreateLabel("nes_camera_target_in_still_ring");
        var clamp = builder.CreateLabel("nes_camera_target_to_still_ring_left");
        // SmallestX is 0 or negative: a target >= 0 is always inside; a negative target is left of a 0 bound, and
        // compares with a negative bound as unsigned words.
        builder.LoadAAbsolute(CameraRam.WalkTargetHigh);
        builder.BranchRelative(0x10, done); // BPL: target >= 0
        builder.LoadAAbsolute(Activation.SmallestXHigh);
        builder.BranchRelative(0x10, clamp); // BPL: bound is 0
        builder.LoadAAbsolute(CameraRam.WalkTarget);
        builder.CompareAbsolute(Activation.SmallestXLow);
        builder.LoadAAbsolute(CameraRam.WalkTargetHigh);
        builder.SubtractAbsolute(Activation.SmallestXHigh);
        builder.BranchRelative(0xB0, done); // BCS: target >= bound
        builder.Label(clamp);
        builder.LoadAAbsolute(Activation.SmallestXLow);
        builder.StoreAAbsolute(CameraRam.WalkTarget);
        builder.LoadAAbsolute(Activation.SmallestXHigh);
        builder.StoreAAbsolute(CameraRam.WalkTargetHigh);
        builder.Label(done);
    }

    // The camera starts left of a scene narrower than the screen, which then shows centred (#3524, #3602), as the
    // program's camera says (SdkCameraStreamingFeatures.StartOver, #3620): a camera whose scroll shows that start,
    // and whose X range reaches left of column 0, the still ring's past every start (#3612) and the lead's without end.
    // One whose image holds the start (ImageStartsLeft, #3611, #3631) stands at the name tables' column 0, so the HUD
    // and the text and tiles a program writes stay at fixed name table columns.
    private bool StartsLeft(NesCameraConfig config) => StartsLeftOf(config, setup, Background);

    private static bool StartsLeftOf(NesCameraConfig config, NesCameraSetupContext setup, Portable2DNesBackgroundSetup background) =>
        background.Scenes.Starts.Any(start => start.ScrollColumn < 0) && CameraXRangeOf(config, setup, background) is not { Smallest: >= 0 };

    // Whether the configured camera starts left of a scene narrower than the screen (#3602).
    private bool CameraStartsLeft => cameraConfig is { } config && StartsLeft(config);

    // The camera's position at its start, over the zeros EmitCameraStart stores, for a camera that starts left: its tile
    // column and its X, a signed word, with its target where a call may leave the X out (#3609). The start column is
    // the scenes' one start, or the active scene's, which its activation keeps in RAM where the packed scenes' starts
    // differ (NesActivatedMaps.StartVaries). The packed camera's column window stays at world column 0: the
    // image the boot or the activation uploaded holds world columns 0 to 63 in the ring, a scene that shows once and
    // blank columns, and the columns left of 0 that the screen shows are blank too, from which the lead fills as after a
    // walk there.
    private void EmitStartLeft(NesCameraConfig config)
    {
        EmitStartColumnToA(pixels: false);
        builder.StoreAZeroPage(CameraRam.TileColumn);
        if (usePackedColumns)
        {
            builder.StoreAAbsolute(Packed.VisibleCameraTileColumn);
        }

        EmitStartColumnToA(pixels: true);
        builder.StoreAZeroPage(CameraRam.X);
        builder.StoreAZeroPage(CameraRam.NewX);
        StoreStartX(packed => packed.VisibleCameraXLow, CameraRam.WalkTarget);

        // The high bytes are the column's sign.
        EmitStartColumnSignToA();
        builder.StoreAAbsolute(CameraRam.XHigh);
        StoreStartX(packed => packed.VisibleCameraXHigh, CameraRam.WalkTargetHigh);
        if (KeepsColumnWord(config))
        {
            builder.StoreAAbsolute(CameraRam.TileColumnHigh);
            if (usePackedColumns && PublishesVisibleTileColumnHigh)
            {
                builder.StoreAAbsolute(Packed.VisibleCameraTileColumnHigh);
            }
        }

        // The packed camera's visible X and the X target take A too.
        void StoreStartX(Func<Portable2DNesRam.PackedCameraBlock, ushort> visible, ushort target)
        {
            if (usePackedColumns)
            {
                builder.StoreAAbsolute(visible(Packed));
            }

            if (LeavesOutAMovingAxis)
            {
                builder.StoreAAbsolute(target);
            }
        }
    }

    // Jumps to label when the active scene shows once, in a program whose scenes show each their own way.
    internal void EmitJumpIfActiveSceneShowsOnce(string label)
    {
        builder.BitAbsolute(Activation.ActiveShowsOnce);
        builder.BranchRelative(0x30, label); // BMI label
    }

    // A streaming camera that may walk past a non-repeating scene's edges onto blank columns: only a program with a
    // free horizontal camera placement can step outside [0, width - viewport]; a follow camera stays inside wide
    // non-repeating scenes and holds narrow scenes at their centred start (#3540, #3902).
    private bool StreamsPastShownOnceScenes(NesCameraConfig config) => StreamsPastShownOnceScenesOf(config, setup, Background);

    internal static bool StreamsPastShownOnceScenesOf(NesCameraConfig config, NesCameraSetupContext setup, Portable2DNesBackgroundSetup background) =>
        config.CanStreamColumns
        && RepetitionOf(setup) != NesRepetitionMode.Repeat
        && background.CameraStreaming.MovesFreely(ScrollAxes.Horizontal);

    // A packed camera that keeps a lead and may walk past a non-repeating scene's edges onto blank columns (#3540, #3902).
    private bool WalksPastShownOnceScenes(NesCameraConfig config) =>
        KeepsColumnLead(config) && StreamsPastShownOnceScenes(config);

    // Packed column preparation stages blank columns outside [0, PackedWidth) when the camera either walks freely past
    // a shown-once scene's edges or rewrites the scene across a narrow centred scene whose screen starts left of column 0
    // (Scene.Cover / Scene.Uncover, camera restart, #4541).
    private bool StagesBlankLeadColumns(NesCameraConfig config) =>
        WalksPastShownOnceScenes(config)
        || (KeepsColumnLead(config)
            && Repetition() != NesRepetitionMode.Repeat
            && StartsLeft(config)
            && NeedsSceneWrite);

    private NesPackedBlankColumns PackedBlankColumns(NesCameraConfig config) =>
        !StagesBlankLeadColumns(config) ? NesPackedBlankColumns.None
        : Repetition() == NesRepetitionMode.ShowOnce ? NesPackedBlankColumns.Always
        : NesPackedBlankColumns.ActiveScene;

    // A raw column-streaming camera that may walk past a non-repeating scene's edges onto blank columns (#3902).
    private bool RawStreamsPastShownOnceScene(NesCameraConfig config) =>
        !usePackedColumns && StreamsPastShownOnceScenes(config);

    // Whether raw column attribute streaming must guard against a wrapped column whose ring block is shared with an
    // odd-width scene's last visible columns (#1563, #3902).
    private bool ChecksWrappedColumnAttributes(NesCameraConfig config) => ChecksWrappedColumnAttributesOf(config, setup);

    internal static bool ChecksWrappedColumnAttributesOf(NesCameraConfig config, NesCameraSetupContext setup) =>
        RepetitionOf(setup) != NesRepetitionMode.ShowOnce
        && config.MapWidth % NesPackedCameraRuntime.AttributeBlockColumns != 0;

    // Whether packed column-lead repeating scenes have a width that is not a multiple of 4 columns, so ring attribute
    // blocks straddle the wrap seam or shift by 2 columns and must merge left/right halves on the main thread (#1563, #4035).
    internal bool SplitsWrappedAttributes =>
        Repetition() != NesRepetitionMode.ShowOnce
        && RepeatingSceneWidthsOf(setup).Any(width => width % NesPackedCameraRuntime.AttributeBlockColumns != 0);

    // The camera keeps its tile column a word: over a scene wider than 255 columns, and as a signed word, which a
    // negative X takes below 0, where it may stream past a shown-once scene's ends or start left of a narrow scene.
    internal bool KeepsColumnWord(NesCameraConfig config) => KeepsColumnWordOf(config, setup, Background);

    internal static bool KeepsColumnWordOf(NesCameraConfig config, NesCameraSetupContext setup, Portable2DNesBackgroundSetup background) =>
        config.Plan.WideColumnCursor
        || StreamsPastShownOnceScenesOf(config, setup, background)
        || (config.CanStreamColumns && StartsLeftOf(config, setup, background));

    internal bool KeepsColumnWord() => cameraConfig is { } config && KeepsColumnWord(config);

    // The columns the camera stands at, for SdkCameraBoxColumn: none where it keeps its column a word; over a still ring
    // that shows scenes once, those of the X range it is kept in, at most 64 either side of column 0, so that a camera
    // over scenes that all show once always has a byte column; else from the scenes' leftmost start, column 0 or left
    // of it (#3611), to the last of the camera's width.
    private (int First, int Last)? CameraColumns(NesCameraConfig config)
    {
        if (KeepsColumnWord(config))
        {
            return null;
        }

        var start = Math.Min(0, SceneStarts().Min(start => start.Column));
        if (!KeepsSignedXOverAStillRing(config))
        {
            return (start, config.MapWidth - 1);
        }

        var (smallest, largest) = StillRingXRange(config);
        return (Math.Min(start, smallest / SdkAabbProbePlan.TileSize), largest / SdkAabbProbePlan.TileSize);
    }

    // Whether a camera box can find its column outside every scene, so it needs an exit for it: over non-repeating
    // scenes (except wide packed scenes where WorldPackCollisionLookup checks 16-bit bounds directly), and over mixed
    // scenes that use raw flag tables or stream past a shown-once scene's ends with width <= 255 (#3522, #3540, #3902).
    private bool CameraBoxesLeaveTheScenes(NesCameraConfig config) =>
        Repetition() switch
        {
            NesRepetitionMode.ShowOnce => !usePackedCollision || !config.Plan.WideColumnCursor,
            NesRepetitionMode.ActiveEntry => !usePackedCollision || (!config.Plan.WideColumnCursor && WalksPastShownOnceScenes(config)),
            _ => false,
        };

    // The camera's column steps past the active scene's ends without counting round when the screen shows it once, in a
    // program whose scenes show each their own way: a jump to the step that does not wrap.
    private void EmitKeepColumnPastAnActiveSceneShownOnce(string noWrapLabel)
    {
        if (setup.ShowsOnceVaries)
        {
            EmitJumpIfActiveSceneShowsOnce(noWrapLabel);
        }
    }
}
