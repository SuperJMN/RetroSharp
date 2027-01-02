namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

internal static class GameBoyPackedCameraRuntime
{
    internal const int SlotMetadataBytes = 10;

    // The packed camera's prepare/commit slots, which PackedCameraBlock declares one right after the other, so
    // SlotMetadata below reaches one by its number, and the slot of the bands' columns after them, in a program with bands.
    internal const int SlotCount = 2;

    internal const int BandSlot = SlotCount;

    internal const int StateOffset = 0;
    internal const int AxisOffset = 1;
    internal const int DirectionOffset = 2;
    internal const int WorldEdgeLowOffset = 3;
    internal const int WorldEdgeHighOffset = 4;
    internal const int TargetOffset = 5;
    internal const int TargetStartOffset = 6;
    internal const int OrthogonalLowOffset = 7;
    internal const int OrthogonalHighOffset = 8;
    internal const int PayloadLengthOffset = 9;

    // Game Boy validates only the edge identity against the live camera before a commit, and its
    // column/row plane path copies a fixed-length buffer run whose iterator wraps at the world's
    // extent.
    internal static PackedCameraSlotMap SlotMap { get; } = PackedCameraSlotMap.Create(
        "Game Boy",
        SlotMetadataBytes,
        new Dictionary<PackedCameraSlotField, int>
        {
            [PackedCameraSlotField.State] = StateOffset,
            [PackedCameraSlotField.Axis] = AxisOffset,
            [PackedCameraSlotField.Direction] = DirectionOffset,
            [PackedCameraSlotField.WorldEdgeLow] = WorldEdgeLowOffset,
            [PackedCameraSlotField.WorldEdgeHigh] = WorldEdgeHighOffset,
            [PackedCameraSlotField.Target] = TargetOffset,
            [PackedCameraSlotField.TargetStart] = TargetStartOffset,
            [PackedCameraSlotField.OrthogonalLow] = OrthogonalLowOffset,
            [PackedCameraSlotField.OrthogonalHigh] = OrthogonalHighOffset,
            [PackedCameraSlotField.PayloadLength] = PayloadLengthOffset,
        },
        PackedCameraSlotValidation.Identity,
        PackedCameraEdgeIteration.WrapAtWorldExtent);

    // State/axis/direction/sentinel values are the shared packed-camera protocol
    // vocabulary in RetroSharp.Sdk.Portable2D.PackedCameraStateProtocol; only the offsets and
    // slot size above are Game Boy specific.
    internal const byte Empty = PackedCameraStateProtocol.Empty;
    internal const byte Requested = PackedCameraStateProtocol.Requested;
    internal const byte Preparing = PackedCameraStateProtocol.Preparing;
    internal const byte Resident = PackedCameraStateProtocol.Resident;
    internal const byte Released = PackedCameraStateProtocol.Released;

    internal const byte Column = PackedCameraStateProtocol.Column;
    internal const byte Row = PackedCameraStateProtocol.Row;
    internal const byte Negative = PackedCameraStateProtocol.Negative;
    internal const byte Positive = PackedCameraStateProtocol.Positive;
    internal const byte NoSlot = PackedCameraStateProtocol.NoSlot;

    // Fields a validated slot copies back into staging before its commit, in emission order. The
    // axis is already known from the validation and the orthogonal position is not needed to commit.
    internal static IReadOnlyList<PackedCameraSlotField> CommitReadBackFields { get; } =
    [
        PackedCameraSlotField.Target,
        PackedCameraSlotField.TargetStart,
        PackedCameraSlotField.WorldEdgeLow,
        PackedCameraSlotField.WorldEdgeHigh,
        PackedCameraSlotField.Direction,
        PackedCameraSlotField.PayloadLength,
    ];

    // The WRAM byte that stages each slot field between a request and its slot.
    internal static ushort StagingAddress(Portable2DGameBoyRam.PackedCameraBlock packed, PackedCameraSlotField field) =>
        field switch
        {
            PackedCameraSlotField.Axis => packed.CommitAxis,
            PackedCameraSlotField.Direction => packed.CommitDirection,
            PackedCameraSlotField.WorldEdgeLow => packed.CommitWorldEdgeLow,
            PackedCameraSlotField.WorldEdgeHigh => packed.CommitWorldEdgeHigh,
            PackedCameraSlotField.Target => packed.CommitTarget,
            PackedCameraSlotField.TargetStart => packed.CommitTargetStart,
            PackedCameraSlotField.OrthogonalLow => packed.IteratorLow,
            PackedCameraSlotField.OrthogonalHigh => packed.IteratorHigh,
            PackedCameraSlotField.PayloadLength => packed.PayloadRemaining,
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, "The slot state is not staged."),
        };

    internal static ushort SlotMetadata(Portable2DGameBoyRam.PackedCameraBlock packed, int slot)
    {
        if (slot is < 0 or > BandSlot)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        return checked((ushort)(packed.Slot0 + (slot * SlotMetadataBytes)));
    }
}

internal static class GameBoyPackedCameraRuntimeEmitter
{
    internal const string WorldPackWaitOutsideVBlankLabel = "worldpack_wait_outside_vblank";
    internal const string WorldPackWaitIfInVBlankLabel = "worldpack_wait_if_in_vblank";
    internal const string WorldPackObserveFrameWrapLabel = "worldpack_observe_frame_wrap";

    // A row's plane copy must start before this line, in the active display. The copy over an active world takes
    // about 4,600 T-cycles (about 10 lines, #1925). Started on the line before this one, it ends on line 138: 9 lines
    // before the commit window (PackedCommitWindowLastLine) and 6 before the vertical blank.
    // The same line also gates the LY classification of the packed "safe active" wait (classify, waitForVBlank and
    // waitForSafeActive), so retuning the row-plane budget moves that wait too.
    internal const byte SafeRowPlaneScanlineEnd = 128;

    internal static void EmitWaitOutsideVBlank(IZ80FamilyCodeBuilder builder)
    {
        builder.JumpAbsolute(0xCD, WorldPackWaitOutsideVBlankLabel);
    }

    internal static void EmitWaitIfInVBlank(IZ80FamilyCodeBuilder builder, IGameBoyHardwarePrimitives hardware)
    {
        var safe = builder.CreateLabel("packed_world_decode_element_safe");
        hardware.LoadHighRamA(0x44); // LY
        builder.CompareImmediate(143);
        builder.JumpAbsolute(0xDA, safe);
        builder.JumpAbsolute(0xCD, WorldPackWaitIfInVBlankLabel);
        builder.Label(safe);
    }

    internal static void EmitWaitForSafeRleCriticalWork(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.PackedCameraBlock packed)
    {
        var wait = builder.CreateLabel("packed_world_critical_guard_wait");
        var done = builder.CreateLabel("packed_world_critical_guard_done");
        builder.LoadA(packed.WaitAudioEnabled);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, wait); // JP NZ,wait: the full guard observes frame wraps for audio.
        hardware.LoadHighRamA(0x40); // LCDC
        builder.AndImmediate(0x80);
        builder.JumpAbsolute(0xCA, done); // JP Z,done when LCD timing is inactive.
        hardware.LoadHighRamA(0x44); // LY
        builder.CompareImmediate(SafeRowPlaneScanlineEnd);
        builder.JumpAbsolute(0xDA, done); // JP C,done on the safe active-display fast path.
        builder.Label(wait);
        EmitWaitOutsideVBlank(builder);
        builder.Label(done);
    }

    internal static void EmitWaitForSafeRowPlaneCopy(IZ80FamilyCodeBuilder builder, IGameBoyHardwarePrimitives hardware)
    {
        var done = builder.CreateLabel("packed_world_row_plane_guard_done");
        hardware.LoadHighRamA(0x40); // LCDC
        builder.AndImmediate(0x80);
        builder.JumpAbsolute(0xCA, done);
        hardware.LoadHighRamA(0x44); // LY
        builder.CompareImmediate(SafeRowPlaneScanlineEnd);
        builder.JumpAbsolute(0xDA, done);
        EmitWaitOutsideVBlank(builder);
        builder.Label(done);
    }

    internal static void EmitWaitOutsideVBlankRoutine(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.PackedCameraBlock packed)
    {
        var lcdDisabled = builder.CreateLabel("packed_world_lcd_disabled");
        var firstObservation = builder.CreateLabel("packed_world_first_ly_observation");
        var wrapped = builder.CreateLabel("packed_world_ly_wrapped");
        var wrappedWithoutAudio = builder.CreateLabel("packed_world_wrap_without_audio");
        var classify = builder.CreateLabel("packed_world_classify_ly");
        var waitForVBlank = builder.CreateLabel("packed_world_wait_for_vblank");
        var inVBlank = builder.CreateLabel("packed_world_in_vblank");
        var waitForSafeActive = builder.CreateLabel("packed_world_wait_for_safe_active");
        var audioAlreadyTicked = builder.CreateLabel("packed_world_audio_already_ticked");
        var safeActive = builder.CreateLabel("packed_world_safe_active");
        builder.Label(WorldPackWaitOutsideVBlankLabel);
        builder.Emit(0xF5); // PUSH AF; the guard is transparent to callers when LCD timing is inactive.
        hardware.LoadHighRamA(0x40); // LCDC
        builder.AndImmediate(0x80);
        builder.JumpAbsolute(0xCA, lcdDisabled);
        builder.Emit(0xF1); // POP AF
        builder.Emit(0xC5); // PUSH BC; callers may own byte/element counters in BC.
        hardware.LoadHighRamA(0x44); // LY
        builder.StoreA(packed.CurrentLy);
        builder.LoadA(packed.LastObservedLyValid);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, firstObservation);
        builder.LoadA(packed.LastObservedLy);
        builder.LoadBFromA();
        builder.LoadA(packed.CurrentLy);
        builder.CompareB();
        builder.JumpAbsolute(0xDA, wrapped); // JP C: current LY wrapped below the previous observation.
        builder.JumpAbsolute(classify);

        builder.Label(firstObservation);
        builder.LoadAImmediate(1);
        builder.StoreA(packed.LastObservedLyValid);
        builder.JumpAbsolute(classify);

        builder.Label(wrapped);
        builder.LoadA(packed.WaitAudioEnabled);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, wrappedWithoutAudio);
        builder.LoadA(packed.WaitAudioTicked);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, wrappedWithoutAudio);
        builder.JumpAbsolute(0xCD, Portable2DGameBoyAudio.WaitAudioTickLabel);
        builder.Label(wrappedWithoutAudio);
        builder.LoadAImmediate(0);
        builder.StoreA(packed.WaitAudioTicked);

        builder.Label(classify);
        builder.LoadA(packed.CurrentLy);
        builder.StoreA(packed.LastObservedLy);
        builder.CompareImmediate(SafeRowPlaneScanlineEnd);
        builder.JumpAbsolute(0xDA, safeActive); // JP C,safeActive

        builder.Label(waitForVBlank);
        hardware.LoadHighRamA(0x44);
        builder.StoreA(packed.CurrentLy);
        builder.CompareImmediate(SafeRowPlaneScanlineEnd);
        builder.JumpAbsolute(0xDA, inVBlank); // JP C: LY wrapped after the entry read, so this frame's VBlank has passed.
        builder.CompareImmediate(144);
        builder.JumpAbsolute(0xDA, waitForVBlank); // LY 128-143: wait for this frame's VBlank.
        builder.Label(inVBlank);
        builder.LoadA(packed.WaitAudioEnabled);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, waitForSafeActive);
        builder.LoadA(packed.WaitAudioTicked);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, audioAlreadyTicked);
        builder.LoadAImmediate(1);
        builder.StoreA(packed.WaitAudioTicked);
        builder.JumpAbsolute(0xCD, Portable2DGameBoyAudio.WaitAudioTickLabel);
        builder.Label(audioAlreadyTicked);
        builder.Label(waitForSafeActive);
        hardware.LoadHighRamA(0x44);
        builder.StoreA(packed.CurrentLy);
        builder.CompareImmediate(SafeRowPlaneScanlineEnd);
        builder.JumpAbsolute(0xD2, waitForSafeActive); // Wait through VBlank and the guard band.
        builder.Label(safeActive);
        builder.LoadA(packed.CurrentLy);
        builder.StoreA(packed.LastObservedLy);
        builder.LoadAImmediate(0);
        builder.StoreA(packed.WaitAudioTicked);
        builder.Emit(0xC1); // POP BC
        builder.Emit(0xC9); // RET
        builder.Label(lcdDisabled);
        builder.Emit(0xF1); // POP AF
        builder.Emit(0xC9); // RET
    }

    internal static void EmitObserveFrameWrapRoutine(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.PackedCameraBlock packed)
    {
        var initialize = builder.CreateLabel("packed_world_observe_initialize");
        var store = builder.CreateLabel("packed_world_observe_store");
        var done = builder.CreateLabel("packed_world_observe_done");
        builder.Label(WorldPackObserveFrameWrapLabel);
        builder.Emit(0xF5); // PUSH AF
        builder.Emit(0xC5); // PUSH BC
        builder.LoadA(packed.WaitAudioEnabled);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, done);
        hardware.LoadHighRamA(0x40); // LCDC
        builder.AndImmediate(0x80);
        builder.JumpAbsolute(0xCA, done);
        hardware.LoadHighRamA(0x44); // LY
        builder.StoreA(packed.CurrentLy);
        builder.LoadA(packed.LastObservedLyValid);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, initialize);
        builder.LoadA(packed.LastObservedLy);
        builder.LoadBFromA();
        builder.LoadA(packed.CurrentLy);
        builder.CompareB();
        builder.JumpAbsolute(0xD2, store); // JP NC: LY has not wrapped.
        builder.LoadA(packed.WaitAudioTicked);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, store);
        builder.JumpAbsolute(0xCD, Portable2DGameBoyAudio.WaitAudioTickLabel);
        builder.JumpAbsolute(store);
        builder.Label(initialize);
        builder.LoadAImmediate(1);
        builder.StoreA(packed.LastObservedLyValid);
        builder.Label(store);
        builder.LoadA(packed.CurrentLy);
        builder.StoreA(packed.LastObservedLy);
        builder.Label(done);
        builder.Emit(0xC1); // POP BC
        builder.Emit(0xF1); // POP AF
        builder.Emit(0xC9); // RET
    }

    internal static void EmitWaitIfInVBlankRoutine(IZ80FamilyCodeBuilder builder, IGameBoyHardwarePrimitives hardware, bool enablePackedAudioService)
    {
        var wait = builder.CreateLabel("packed_world_wait_while_in_vblank");
        var done = builder.CreateLabel("packed_world_wait_if_in_vblank_done");
        builder.Label(WorldPackWaitIfInVBlankLabel);
        builder.Emit(0xF5); // PUSH AF
        hardware.LoadHighRamA(0x40); // LCDC
        builder.AndImmediate(0x80);
        builder.JumpAbsolute(0xCA, done);
        hardware.LoadHighRamA(0x44); // LY
        builder.CompareImmediate(143); // Leave one scanline for the current decode element.
        builder.JumpAbsolute(0xDA, done);
        builder.Label(wait);
        hardware.LoadHighRamA(0x44);
        builder.CompareImmediate(144);
        builder.JumpAbsolute(0xD2, wait);
        if (enablePackedAudioService)
        {
            builder.JumpAbsolute(0xCD, WorldPackObserveFrameWrapLabel);
        }

        builder.Label(done);
        builder.Emit(0xF1); // POP AF
        builder.Emit(0xC9); // RET
    }
}
