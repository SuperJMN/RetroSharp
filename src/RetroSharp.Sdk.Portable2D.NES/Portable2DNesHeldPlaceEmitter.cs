namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The follow camera's place after a world's commit (#1509, #3429): while the commit holds rendering off, the camera
/// does not walk to its target a frame's step at a time. world_place repeats the frame's walk toward the target the
/// last camera_set_position stored, without waiting for a frame, and a camera that keeps a lead writes the columns its
/// fill asks for from the main thread as it goes, since the PPU takes writes at any line while rendering is off. A
/// target whose screen the committed window does not hold is not walked to: the camera jumps to the target's tile
/// column with an empty window there, so the fill writes that screen and nothing on the way. Each call does a bounded
/// share of that work, <see cref="HeldPlaceBudget"/>, so the settle's frames keep coming.
/// </summary>
public static class Portable2DNesHeldPlaceEmitter
{
    public const string PlaceHeldCameraLabel = "nes_camera_place_held";

    /// <summary>
    /// What one call spends, in units of about 1,100 CPU cycles, measured on samples/top-down-rooms and on
    /// NesWorldActivationTests' scenes: a round of the loop spends <see cref="HeldPlaceRowsCost"/> when the camera moved
    /// vertically (8 pixels), <see cref="HeldPlaceColumnsCost"/> when it moved horizontally (16 pixels, some 2,000
    /// cycles), and, when the fill wrote, <see cref="HeldPlaceColumnCost"/> for a column (a prepare of some 2,150
    /// cycles, a commit of some 1,420 and their bookkeeping, some 5,700 in all). A round is charged once it is done, so
    /// a call runs at most one round past its budget: some 23,000 cycles, which leaves the frame's 29,780 room for the
    /// settle's own camera request, frame boundary and music.
    /// </summary>
    internal const byte HeldPlaceBudget = 16;
    internal const byte HeldPlaceRowsCost = 1;
    internal const byte HeldPlaceColumnsCost = 2;
    internal const byte HeldPlaceColumnCost = 5;

    private const string PlaceColumnStepLabel = "nes_camera_place_column";

    /// <summary>
    /// world_place: a call of the routine <see cref="EmitSubroutine"/> emits once, which leaves in A
    /// whether the picture is complete.
    /// </summary>
    internal static void EmitCall(NesLoweringContext context, Portable2DNesCamera? camera)
    {
        if (camera is not { ControlsScroll: true })
        {
            context.Builder.LoadAImmediate(1);
            return;
        }

        camera.MarkHeldPlaceReferenced();
        context.Builder.CallSubroutine(PlaceHeldCameraLabel);
    }

    // The routine: the jump, then rounds of the frame's walk and the lead's fill until the camera stands on its target
    // with nothing left to write, or the call's budget is spent. A = 1 when the window holds the screen, which it does
    // unless a jump emptied it and the fill has not written the screen yet; the follow's settle shows the world once
    // the camera also stands on its target.
    internal static void EmitSubroutine(NesLoweringContext context, Portable2DNesCamera? camera)
    {
        if (camera is not { ControlsScroll: true })
        {
            return;
        }

        var builder = context.Builder;
        var referenced = camera.IsHeldPlaceReferenced;
        builder.MeasureResidentRoutines("scroll and packed-column routines", () =>
        {
            var lead = camera.KeepsColumnLead();
            if (referenced && lead)
            {
                camera.EmitPlaceColumnStepSubroutine(PlaceColumnStepLabel, HeldPlaceColumnCost);
            }

            if (!referenced)
            {
                return;
            }

            var config = camera.ConfiguredCamera();
            var round = builder.CreateLabel("nes_camera_place_round");
            var sameY = builder.CreateLabel("nes_camera_place_same_y");
            var sameX = builder.CreateLabel("nes_camera_place_same_x");
            var exit = builder.CreateLabel("nes_camera_place_exit");
            // The walk's step count, which each walk sets before it reads it, holds a round's cost between walks.
            var cost = camera.CameraRam.WalkSteps;
            var answer = builder.CreateLabel("nes_camera_place_answer");
            builder.Label(PlaceHeldCameraLabel);
            // One call's work a frame: the settle's frame applies the camera, and the first call after it works and leaves
            // the camera's publication ready again, as a camera request does, so a later call before the next frame only
            // answers. The settle calls twice in a frame once the camera stands on its target, and two calls' work is more
            // than a frame's.
            builder.LoadAAbsolute(camera.CameraRam.ScrollApplied);
            builder.CompareImmediate(Portable2DNesCamera.CameraPublicationStateApplied);
            builder.JumpIf(0xD0, answer); // BNE

            if (lead && !camera.KeepsXInAByte(config))
            {
                EmitHeldJump(builder, camera);
            }

            builder.LoadAImmediate(HeldPlaceBudget);
            builder.PushA();
            builder.Label(round);
            builder.LoadAZeroPage(camera.CameraRam.X);
            builder.PushA();
            builder.LoadAZeroPage(camera.CameraRam.Y);
            builder.PushA();
            Portable2DNesCameraEmitter.EmitWalkCameraToTargets(
                context,
                camera,
                movesHorizontally: camera.Streaming.StreamsColumns,
                hasVerticalTarget: camera.Streaming.MovingAxes.HasFlag(ScrollAxes.Vertical));

            // X = the round's cost: a step moves the low byte of its axis.
            builder.LoadXImmediate(0);
            builder.PullA();
            builder.CompareZeroPage(camera.CameraRam.Y);
            builder.BranchRelative(0xF0, sameY); // BEQ
            builder.LoadXImmediate(HeldPlaceRowsCost);
            builder.Label(sameY);
            builder.PullA();
            builder.CompareZeroPage(camera.CameraRam.X);
            builder.BranchRelative(0xF0, sameX); // BEQ
            builder.TransferXToA();
            builder.ClearCarry();
            builder.AddImmediate(HeldPlaceColumnsCost);
            builder.TransferAToX();
            builder.Label(sameX);
            if (lead)
            {
                // One column of the held camera's screen through the shared scene-row stager and committer (#3996).
                builder.TransferXToA();
                builder.PushA();
                builder.CallSubroutine(PlaceColumnStepLabel);
                builder.StoreAAbsolute(cost);
                builder.PullA();
                builder.ClearCarry();
                builder.AddAbsolute(cost);
                builder.TransferAToX();
            }

            builder.TransferXToA();
            builder.JumpIf(0xF0, exit); // BEQ: the camera stands on its target and the fill asks for no column
            builder.StoreAAbsolute(cost);
            builder.PullA();
            builder.SetCarry();
            builder.SubtractAbsolute(cost);
            builder.PushA();
            builder.JumpIf(0xF0, exit); // BEQ: the budget is spent
            builder.JumpIf(0xB0, round); // BCS: some is left
            builder.Label(exit);
            builder.PullA();
            builder.LoadAImmediate(Portable2DNesCamera.CameraPublicationStateReady);
            builder.StoreAAbsolute(camera.CameraRam.ScrollApplied);
            builder.Label(answer);
            if (lead)
            {
                EmitWindowHoldsTheScreen(builder, camera);
            }
            else
            {
                builder.LoadAImmediate(1);
            }

            builder.Return();
        });
    }

    // The jump, for a camera that keeps a lead and its X in a word: to the tile column of the target the last
    // camera_set_position stored, when that column lies ahead of the camera's and the committed window does not hold
    // the screen from it. The window then starts empty at that column and fills to the right, so the fill writes the
    // screen first; the rounds after it walk the pixels left inside the tile. A target behind the camera, or one whose
    // screen the window holds, is walked to, over columns that are written already.
    private static void EmitHeldJump(INesCodeBuilder builder, Portable2DNesCamera camera)
    {
        var jump = builder.CreateLabel("nes_camera_place_jump");
        var place = builder.CreateLabel("nes_camera_place_inside");
        var done = builder.CreateLabel("nes_camera_place_done");
        var low = NesLoweringMemory.Runtime.IndexScratch;
        var high = NesLoweringMemory.Runtime.ExpressionScratch;
        // A camera that keeps its column in a byte leaves the column's high byte as power-on left it.
        var word = camera.KeepsColumnWord();
        // Free between walks, as the routine's cost is.
        var ahead = camera.CameraRam.WalkSteps;

        // The target's tile column, in the scratch pair: the target is a signed word, negative left of a scene the
        // screen shows once, so each shift keeps its sign.
        builder.LoadAAbsolute(camera.CameraRam.WalkTarget);
        builder.StoreAZeroPage(low);
        builder.LoadAAbsolute(camera.CameraRam.WalkTargetHigh);
        for (var shift = 0; shift < 3; shift++)
        {
            builder.CompareImmediate(0x80);
            builder.RotateRightA();
            builder.RotateRightZeroPage(low);
        }

        builder.StoreAZeroPage(high);
        builder.LoadAZeroPage(low);

        // How far ahead of the camera's linear column it lies: not at all, or behind it, is no jump; 256 columns or more is one.
        if (camera.RingColumnDiffersFromTileColumn)
        {
            camera.EmitCameraLinearColumnLowToA();
            builder.LoadAAbsolute(camera.CameraRam.XHigh);
            for (var shift = 0; shift < 3; shift++)
            {
                builder.CompareImmediate(0x80);
                builder.RotateRightA();
            }

            builder.StoreAAbsolute(camera.TrimColumn);
            builder.LoadAZeroPage(low);
            builder.SetCarry();
            builder.SubtractAbsolute(camera.Packed.LinearColumnScratch);
            builder.StoreAAbsolute(ahead);
            builder.LoadAZeroPage(high);
            builder.SubtractAbsolute(camera.TrimColumn);
        }
        else
        {
            builder.SetCarry();
            builder.SubtractZeroPage(camera.CameraRam.TileColumn);
            builder.StoreAAbsolute(ahead);
            builder.LoadAZeroPage(high);
            if (word)
            {
                builder.SubtractAbsolute(camera.CameraRam.TileColumnHigh);
            }
            else
            {
                builder.SubtractImmediate(0);
            }
        }

        builder.JumpIf(0x30, done); // BMI
        builder.JumpIf(0xD0, jump); // BNE
        builder.LoadAAbsolute(ahead);
        builder.JumpIf(0xF0, done); // BEQ

        // The window holds the screen from the target's column when it ends LeadScreenColumns or more past it: its end
        // past the camera's linear column, less the screen, is at least the way to the target.
        camera.EmitWindowColumnsFromCameraToA();
        builder.SetCarry();
        builder.SubtractImmediate(Portable2DNesCamera.LeadScreenColumns);
        builder.JumpIf(0x90, jump); // BCC
        builder.CompareAbsolute(ahead);
        builder.JumpIf(0xB0, done); // BCS

        // A target's column the window holds keeps the window, whose columns from it on are part of its screen: the
        // fill writes the rest. Past the window's end, the window starts again, empty, at the target's column.
        builder.ClearCarry();
        builder.AddImmediate(Portable2DNesCamera.LeadScreenColumns);
        builder.CompareAbsolute(ahead);
        builder.JumpIf(0x90, jump); // BCC: the window ends at or before the target's column
        builder.JumpIf(0xF0, jump); // BEQ
        builder.JumpAbsolute(place);

        builder.Label(jump);
        builder.LoadAZeroPage(low);
        builder.StoreAAbsolute(camera.Packed.ColumnWindowLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(camera.Packed.ColumnWindowWidth);

        builder.Label(place);
        if (camera.RingColumnDiffersFromTileColumn)
        {
            // Keep the linear column for the pixel position below, and wrap the tile column modulo width when repeating.
            builder.LoadAZeroPage(low);
            builder.PushA();
            builder.LoadAZeroPage(high);
            builder.PushA();
            var tileReady = builder.CreateLabel("nes_camera_place_tile_ready");
            if (camera.Repetition() == NesRepetitionMode.ActiveEntry)
            {
                camera.EmitJumpIfActiveSceneShowsOnce(tileReady);
            }

            camera.EmitWrapSignedWordModuloWidthZeroPage(low, high, "nes_camera_place_wrap");
            builder.Label(tileReady);
            builder.LoadAZeroPage(low);
            builder.StoreAZeroPage(camera.CameraRam.TileColumn);
            builder.StoreAAbsolute(camera.Packed.VisibleCameraTileColumn);
            if (word)
            {
                builder.LoadAZeroPage(high);
                builder.StoreAAbsolute(camera.CameraRam.TileColumnHigh);
                builder.StoreAAbsolute(camera.Packed.VisibleCameraTileColumnHigh);
            }

            builder.PullA();
            builder.StoreAZeroPage(high);
            builder.PullA();
            builder.StoreAZeroPage(low);
        }
        else
        {
            builder.LoadAZeroPage(low);
            builder.StoreAZeroPage(camera.CameraRam.TileColumn);
            builder.StoreAAbsolute(camera.Packed.VisibleCameraTileColumn);
            if (word)
            {
                builder.LoadAZeroPage(high);
                builder.StoreAAbsolute(camera.CameraRam.TileColumnHigh);
            }
        }

        builder.LoadAImmediate(NesPackedCameraRuntime.Positive);
        builder.StoreAAbsolute(camera.Packed.FillDirection);

        // The position, on the tile's first pixel.
        for (var shift = 0; shift < 3; shift++)
        {
            builder.ShiftLeftZeroPage(low);
            builder.RotateLeftZeroPage(high);
        }

        builder.LoadAZeroPage(low);
        builder.StoreAZeroPage(camera.CameraRam.X);
        builder.StoreAZeroPage(camera.CameraRam.NewX);
        builder.StoreAAbsolute(camera.Packed.VisibleCameraXLow);
        builder.LoadAZeroPage(high);
        builder.StoreAAbsolute(camera.CameraRam.XHigh);
        builder.StoreAAbsolute(camera.Packed.VisibleCameraXHigh);

        // The last pending descriptor, the column requested for the old position, is no longer a column, so the
        // window's fold skips it when its commit lands, before the fill writes the window there, until the next
        // request replaces it.
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(checked((ushort)(camera.Packed.PendingColumn + NesPackedCameraRuntime.AxisOffset)));
        builder.Label(done);
    }

    // A = 1 when the committed window, folded, holds the screen from the camera's column: it ends the screen's columns
    // past it, or at the world's end. The camera walks only inside the window, so only a jump leaves the screen out of
    // it, and it fills to the right from the camera's column.
    private static void EmitWindowHoldsTheScreen(INesCodeBuilder builder, Portable2DNesCamera camera)
    {
        var complete = builder.CreateLabel("nes_camera_place_complete");
        var end = builder.CreateLabel("nes_camera_place_end");
        var low = NesLoweringMemory.Runtime.IndexScratch;
        camera.EmitCallPackedColumnWindowFold();

        // d: the window's end past the camera's linear tile column.
        camera.EmitWindowColumnsFromCameraToA();
        builder.CompareImmediate(Portable2DNesCamera.LeadScreenColumns);
        builder.JumpIf(0xB0, complete); // BCS: the screen is written

        if (camera.Repetition() != NesRepetitionMode.Repeat)
        {
            var incomplete = builder.CreateLabel("nes_camera_place_incomplete");
            if (camera.Repetition() == NesRepetitionMode.ActiveEntry)
            {
                // A repeating active scene has no right end: it must hold all LeadScreenColumns.
                builder.BitAbsolute(camera.Activation.ActiveShowsOnce);
                builder.BranchRelative(0x10, incomplete); // BPL: active scene repeats
            }

            // Or the window ends at the world's end: the camera's column plus d reaches the world's width. The window ends
            // at or ahead of the camera's column: the jump starts it there, or leaves it where it holds that column, and a
            // camera that does not jump stays within the window.
            builder.ClearCarry();
            builder.AddZeroPage(camera.CameraRam.TileColumn);
            builder.StoreAZeroPage(low);
            if (camera.KeepsColumnWord())
            {
                builder.LoadAAbsolute(camera.CameraRam.TileColumnHigh);
            }
            else
            {
                builder.LoadAImmediate(0);
            }

            builder.AddImmediate(0);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.LoadAZeroPage(low);
            camera.EmitCompareMapWidthLow();
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            camera.EmitSubtractMapWidthHigh();
            builder.JumpIf(0xB0, complete); // BCS: the window's end less the world's width does not borrow
            builder.Label(incomplete);
        }

        builder.LoadAImmediate(0);
        builder.JumpAbsolute(end);
        builder.Label(complete);
        builder.LoadAImmediate(1);
        builder.Label(end);
    }
}
