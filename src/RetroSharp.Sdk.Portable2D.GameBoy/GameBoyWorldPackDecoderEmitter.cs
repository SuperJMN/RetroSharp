namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Core;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed record GameBoyWorldPackDecoderLabels(
    string Raw,
    string Rle,
    string ReadSourceByte,
    string Success,
    string Malformed);

internal static class GameBoyWorldPackDecoderEmitter
{
    public static GameBoyWorldPackDecoderLabels CreateDecoderLabels(IZ80FamilyCodeBuilder builder, string planeName) =>
        new(
            builder.CreateLabel($"worldpack_{planeName}_raw_decoder"),
            builder.CreateLabel($"worldpack_{planeName}_rle_decoder"),
            builder.CreateLabel($"worldpack_{planeName}_read_source_byte"),
            builder.CreateLabel($"worldpack_{planeName}_decode_success"),
            builder.CreateLabel($"worldpack_{planeName}_decode_malformed"));

    public static void EmitPlaneDecodeEntry(
        IZ80FamilyCodeBuilder builder,
        string entryLabel,
        GameBoyWorldPackRuntimePlan plan,
        int planeOffset,
        IReadOnlyList<RuntimeRamRange> slots,
        string rawDecoder,
        string rleDecoder,
        bool enableStagedCamera)
    {
        var ram = plan.RequireRam();
        var wp = ram.WorldPackState.Required();
        var bounds = builder.CreateLabel("worldpack_decode_bounds");
        var miss = builder.CreateLabel("worldpack_decode_miss");
        var returnStatus = builder.CreateLabel("worldpack_decode_return_status");
        builder.Label(entryLabel);
        if (planeOffset == 1)
        {
            builder.XorA();
            builder.StoreA(wp.Cache0Valid);
            builder.StoreA(wp.Cache1Valid);
        }

        if (enableStagedCamera)
        {
            var packed = ram.PackedCamera.Required();
            GameBoyPackedCameraRuntimeEmitter.EmitWaitOutsideVBlank(builder);
            if (planeOffset == 0)
            {
                builder.LoadAImmediate(0);
                for (var slot = 0; slot < plan.Layout.VisualSlots.Count; slot++)
                {
                    builder.StoreA(GameBoyWorldPackVisualLookupEmitter.VisualCacheValidAddress(packed, slot));
                }
            }
        }
        builder.Emit(0xC5); // PUSH BC
        builder.PushHl();
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.LoadAFromB();
        builder.PopHl();
        builder.Emit(0xC1); // POP BC
        builder.LoadBFromA();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, returnStatus);
        builder.LoadAFromL();
        builder.StoreA(wp.ScratchXLow);
        builder.LoadAFromH();
        builder.StoreA(wp.ScratchXHigh);
        builder.LoadAFromC();
        builder.StoreA(wp.ScratchPacketCount);
        builder.LoadA(wp.ScratchPacketCount);
        builder.CompareImmediate(2);
        builder.JumpAbsolute(0xD2, bounds);

        GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, wp.ScratchXLow, wp.ScratchXHigh, 0, plan.Pack.Chunks.Count, miss);
        EmitLoadSlotDestination(builder, wp, slots);
        builder.Emit(0xD5); // PUSH DE; source preparation uses DE as arithmetic scratch
        builder.JumpAbsolute(
            0xCD,
            planeOffset == 0
                ? GameBoyWorldPackRuntimeEmitter.WorldPackLoadVisualPlaneLabel
                : GameBoyWorldPackRuntimeEmitter.WorldPackLoadCollisionPlaneLabel);
        builder.Emit(0xD1); // POP DE
        EmitSetValidationOnly(builder, wp, validationOnly: false);
        EmitCallSelectedDecoder(builder, wp, rawDecoder, rleDecoder, returnStatus);
        builder.Emit(0xC9);
        builder.Label(bounds);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.BoundsError);
        builder.Emit(0xC9);
        builder.Label(miss);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Miss);
        builder.Emit(0xC9);
        builder.Label(returnStatus);
        builder.LoadAImmediate(0);
        builder.Emit(0xC9);
    }

    // Bank-0 routine with visual (offset 0) and collision (offset 6) entry points.
    // Input: WorldPack.ScratchXLow/High = chunk index.
    // Output: HL = plane source address, C = decoded elements, ScratchStoredRemaining, ScratchPacketCount (codec),
    // ScratchSourceBank. Restores ActualVisibleBank; clobbers A, B, DE, ScratchReadByte, ScratchXLow/High, ScratchYLow.
    public static void EmitLoadPlaneRoutines(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam ram,
        GameBoyPayloadLocation layout,
        string runtimeDirectory,
        bool enableStagedCamera)
    {
        var wp = ram.WorldPackState.Required();
        var common = builder.CreateLabel("worldpack_load_plane_common");
        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackLoadVisualPlaneLabel);
        builder.XorA();
        builder.JumpRelative(0x18, common); // JR common
        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackLoadCollisionPlaneLabel);
        builder.LoadAImmediate(6);
        builder.Label(common);
        builder.StoreA(wp.ScratchReadByte);
        if (enableStagedCamera)
        {
            GameBoyPackedCameraRuntimeEmitter.EmitWaitOutsideVBlank(builder);
        }

        var directory = layout.Directory;
        EmitRuntimeDirectoryPointer(builder, wp, runtimeDirectory, directory, entryOffset: 0);
        builder.LoadA(wp.ScratchReadByte);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        if (directory is { } bankedDirectory)
        {
            // The directory sits in a switchable bank: map it for the six reads below, then restore the bank
            // the caller had mapped, which the decoders save and restore in turn.
            builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
            builder.PushAf();
            builder.LoadAImmediate(bankedDirectory.Bank);
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        }

        builder.LoadAFromHlIncrement(); // LD A,(HL+): offset low
        builder.StoreA(wp.ScratchXLow);
        builder.LoadAFromHlIncrement(); // offset middle
        builder.StoreA(wp.ScratchXHigh);
        builder.LoadAFromHlIncrement(); // offset high
        builder.StoreA(wp.ScratchYLow);
        builder.LoadAFromHlIncrement(); // stored bytes
        builder.StoreA(wp.ScratchStoredRemaining);
        builder.LoadAFromHlIncrement(); // decoded elements
        builder.LoadCFromA();
        builder.LoadAFromHl(); // codec
        builder.StoreA(wp.ScratchPacketCount);
        if (directory is not null)
        {
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        }

        if (layout.PackBase is { } placement)
        {
            builder.LoadA(wp.ScratchXLow);
            builder.LoadLFromA();
            builder.LoadA(wp.ScratchXHigh);
            builder.LoadHFromA();
            builder.LoadDe(checked((ushort)(placement.Address - 0x4000)));
            builder.AddHlDe();
            builder.LoadA(wp.ScratchYLow);
            builder.AdcAImmediate(0);
            builder.StoreA(wp.ScratchYLow);
            builder.LoadAFromH();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.LoadBFromA();
            builder.LoadA(wp.ScratchYLow);
            builder.AddAFromA();
            builder.AddAFromA();
            builder.AddAFromB();
            builder.AddAImmediate(placement.Bank);
            builder.StoreA(wp.ScratchSourceBank);
            builder.LoadAFromH();
            builder.AndImmediate(0x3F);
            builder.OrImmediate(0x40);
            builder.LoadHFromA();
        }
        else
        {
            builder.LoadHl(hardware.PayloadLabel);
            builder.LoadA(wp.ScratchXLow);
            builder.LoadEFromA();
            builder.LoadA(wp.ScratchXHigh);
            builder.LoadDFromA();
            builder.AddHlDe();
            builder.LoadAImmediate(0);
            builder.StoreA(wp.ScratchSourceBank);
        }

        builder.Emit(0xC9); // RET
    }

    public static void EmitCallSelectedDecoder(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        string rawDecoder,
        string rleDecoder,
        string malformedReturn)
    {
        var rle = builder.CreateLabel("worldpack_decode_select_rle");
        var done = builder.CreateLabel("worldpack_decode_select_done");
        builder.LoadA(wp.ScratchPacketCount);
        builder.CompareImmediate((byte)WorldPackCodec.Raw);
        builder.JumpAbsolute(0xC2, rle);
        builder.JumpAbsolute(0xCD, rawDecoder);
        builder.JumpAbsolute(done);
        builder.Label(rle);
        builder.CompareImmediate((byte)WorldPackCodec.ElementRle);
        builder.JumpAbsolute(0xC2, malformedReturn);
        builder.JumpAbsolute(0xCD, rleDecoder);
        builder.Label(done);
    }

    public static void EmitRuntimeDirectoryPointer(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        string runtimeDirectory,
        GameBoyBankedLocation? bankedDirectory,
        int entryOffset)
    {
        builder.LoadA(wp.ScratchXHigh);
        builder.LoadBFromA();
        builder.LoadA(wp.ScratchXLow);
        builder.LoadCFromA();
        builder.Emit(0x60); // LD H,B
        builder.Emit(0x69); // LD L,C
        for (var shift = 0; shift < 4; shift++)
        {
            builder.Emit(0x29); // ADD HL,HL; 16-byte runtime-directory entries.
        }

        if (bankedDirectory is { } dir)
        {
            builder.LoadDe(checked((ushort)(dir.Address + entryOffset)));
            builder.AddHlDe();
            return;
        }

        builder.LoadDe(runtimeDirectory);
        builder.AddHlDe();
        if (entryOffset != 0)
        {
            builder.LoadDe(checked((ushort)entryOffset));
            builder.AddHlDe();
        }
    }

    public static void EmitLoadSlotDestination(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        IReadOnlyList<RuntimeRamRange> slots)
    {
        var second = builder.CreateLabel("worldpack_decode_second_slot");
        var ready = builder.CreateLabel("worldpack_decode_slot_ready");
        builder.LoadA(wp.ScratchPacketCount);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, second);
        builder.LoadDe(slots[0].Start);
        builder.JumpAbsolute(ready);
        builder.Label(second);
        builder.LoadDe(slots[1].Start);
        builder.Label(ready);
    }

    public static (byte Bank, ushort Address, bool InlineLabel) ResolveSource(
        GameBoyPayloadLocation layout,
        uint relativeOffset)
    {
        if (layout.PackBase is { } placement)
        {
            var far = layout.TranslateOffset(checked((int)relativeOffset));
            return (far.Bank, far.Address, false);
        }

        if (relativeOffset > ushort.MaxValue)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Inline Game Boy WorldPack relative offset {relativeOffset} exceeds the fixed 16-bit address space.");
        }

        return (0, 0, true);
    }

    public static void EmitRawDecoder(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        int idBytes,
        int idCount,
        string label,
        string readSourceByte,
        string success,
        string malformed,
        bool banked,
        bool enableStagedCamera)
    {
        if (enableStagedCamera)
        {
            EmitValidatedStagedRawDecoder(builder, hardware, wp, idBytes, idCount, label, success, malformed, banked);
            return;
        }

        var loop = builder.CreateLabel("worldpack_raw_loop");
        builder.Label(label);
        EmitBeginDecode(builder, hardware, wp, banked, enableStagedCamera: false);
        builder.Label(loop);
        builder.LoadAFromC();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, success);
        EmitReadAndValidateId(builder, wp, idBytes, idCount, readSourceByte, malformed);
        EmitWriteDecodedId(builder, wp, idBytes, enableStagedCamera: false);

        builder.Emit(0x0D); // DEC C
        builder.JumpAbsolute(loop);
    }

    public static void EmitValidatedStagedRawDecoder(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        int idBytes,
        int idCount,
        string label,
        string success,
        string malformed,
        bool banked)
    {
        var loop = builder.CreateLabel("worldpack_staged_raw_loop");
        var secondHalf = builder.CreateLabel("worldpack_staged_raw_second_half");
        var secondLoop = builder.CreateLabel("worldpack_staged_raw_second_loop");
        var done = builder.CreateLabel("worldpack_staged_raw_done");
        builder.Label(label);
        GameBoyPackedCameraRuntimeEmitter.EmitWaitOutsideVBlank(builder);
        EmitBeginDecode(builder, hardware, wp, banked, enableStagedCamera: true);
        builder.LoadAFromC();
        builder.Emit(0xCB, 0x3F); // SRL A
        builder.LoadBFromA();

        void EmitElement()
        {
            if (idBytes == 1)
            {
                builder.LoadAFromHl();
                builder.IncrementHl();
                if (idCount < 256)
                {
                    builder.CompareImmediate(idCount);
                    builder.JumpAbsolute(0xD2, malformed);
                }

                builder.Emit(0x12); // LD (DE),A
                builder.Emit(0x13); // INC DE
                if (banked)
                {
                    EmitAdvanceSourceBankIfNeeded(builder, hardware, wp);
                }
            }
            else
            {
                EmitReadSafeStagedByte(builder, hardware, wp, wp.ScratchXLow, banked, malformed, trackStoredBytes: false);
                EmitReadSafeStagedByte(builder, hardware, wp, wp.ScratchXHigh, banked, malformed, trackStoredBytes: false);
                EmitValidateSafeStagedId(builder, wp, idBytes, idCount, malformed);
                EmitWriteSafeStagedId(builder, wp, idBytes);
            }
        }

        builder.Label(loop);
        builder.LoadAFromC();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, done);
        EmitElement();
        builder.Emit(0x0D); // DEC C
        builder.Emit(0x05); // DEC B
        builder.JumpAbsolute(0xC2, loop);

        builder.Label(secondHalf);
        GameBoyPackedCameraRuntimeEmitter.EmitWaitIfInVBlank(builder, hardware);
        builder.Label(secondLoop);
        builder.LoadAFromC();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, done);
        EmitElement();
        builder.Emit(0x0D); // DEC C
        builder.JumpAbsolute(secondLoop);

        builder.Label(done);
        builder.XorA();
        builder.StoreA(wp.ScratchStoredRemaining);
        builder.JumpAbsolute(success);
    }

    public static void EmitAdvanceSourceBankIfNeeded(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        bool waitOutsideVBlank = true)
    {
        var noCross = builder.CreateLabel("worldpack_raw_no_cross");
        builder.LoadAFromH();
        builder.CompareImmediate(0x80);
        builder.JumpAbsolute(0xC2, noCross);
        builder.LoadHImmediate(0x40);
        builder.LoadA(wp.ScratchSourceBank);
        builder.Emit(0x3C); // INC A
        builder.StoreA(wp.ScratchSourceBank);
        hardware.EmitSelectRomBankFromA(builder, waitOutsideVBlank);
        builder.Label(noCross);
    }

    public static void EmitRleDecoder(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam ram,
        int idBytes,
        int idCount,
        string label,
        string readSourceByte,
        string success,
        string malformed,
        bool banked,
        bool enableStagedCamera)
    {
        var wp = ram.WorldPackState.Required();
        if (enableStagedCamera)
        {
            EmitSafeStagedRleDecoder(builder, hardware, ram, idBytes, idCount, label, success, malformed, banked);
            return;
        }

        var packetLoop = builder.CreateLabel("worldpack_rle_packet");
        var runPacket = builder.CreateLabel("worldpack_rle_run");
        var literalLoop = builder.CreateLabel("worldpack_rle_literal_loop");
        var runLoop = builder.CreateLabel("worldpack_rle_run_loop");
        var packetDone = builder.CreateLabel("worldpack_rle_packet_done");

        builder.Label(label);
        EmitBeginDecode(builder, hardware, wp, banked, enableStagedCamera: false);
        builder.Label(packetLoop);
        builder.LoadAFromC();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, success);
        EmitRequireStoredByte(builder, wp, malformed);
        builder.JumpAbsolute(0xCD, readSourceByte);
        builder.StoreA(wp.ScratchReadByte);
        builder.AndImmediate(0x80);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, runPacket);

        builder.LoadA(wp.ScratchReadByte);
        builder.AddAImmediate(1);
        builder.StoreA(wp.ScratchPacketCount);
        EmitRequirePacketFits(builder, wp, malformed);
        builder.Label(literalLoop);
        builder.LoadA(wp.ScratchPacketCount);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, packetDone);
        EmitReadAndValidateId(builder, wp, idBytes, idCount, readSourceByte, malformed);
        EmitWriteDecodedId(builder, wp, idBytes, enableStagedCamera: false);

        builder.Emit(0x0D); // DEC C
        builder.LoadA(wp.ScratchPacketCount);
        builder.DecrementA();
        builder.StoreA(wp.ScratchPacketCount);
        builder.JumpAbsolute(literalLoop);

        builder.Label(runPacket);
        builder.LoadA(wp.ScratchReadByte);
        builder.AndImmediate(0x7F);
        builder.AddAImmediate(3);
        builder.StoreA(wp.ScratchPacketCount);
        EmitRequirePacketFits(builder, wp, malformed);
        EmitReadAndValidateId(builder, wp, idBytes, idCount, readSourceByte, malformed);

        builder.Label(runLoop);
        builder.LoadA(wp.ScratchPacketCount);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, packetDone);
        EmitWriteDecodedId(builder, wp, idBytes, enableStagedCamera: false);

        builder.Emit(0x0D); // DEC C
        builder.LoadA(wp.ScratchPacketCount);
        builder.DecrementA();
        builder.StoreA(wp.ScratchPacketCount);
        builder.JumpAbsolute(runLoop);

        builder.Label(packetDone);
        builder.JumpAbsolute(packetLoop);
    }

    public static void EmitSafeStagedRleDecoder(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam ram,
        int idBytes,
        int idCount,
        string label,
        string success,
        string malformed,
        bool banked)
    {
        var wp = ram.WorldPackState.Required();
        var packed = ram.PackedCamera.Required();
        var packetLoop = builder.CreateLabel("worldpack_staged_rle_packet");
        var runPacket = builder.CreateLabel("worldpack_staged_rle_run");
        var literalLoop = builder.CreateLabel("worldpack_staged_rle_literal_loop");
        var runLoop = builder.CreateLabel("worldpack_staged_rle_run_loop");
        var packetDone = builder.CreateLabel("worldpack_staged_rle_packet_done");
        var done = builder.CreateLabel("worldpack_staged_rle_done");

        builder.Label(label);
        GameBoyPackedCameraRuntimeEmitter.EmitWaitForSafeRleCriticalWork(builder, hardware, packed);
        EmitBeginDecode(builder, hardware, wp, banked, enableStagedCamera: true);
        builder.Label(packetLoop);
        builder.LoadAFromC();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, done);
        GameBoyPackedCameraRuntimeEmitter.EmitWaitForSafeRleCriticalWork(builder, hardware, packed);
        EmitReadSafeStagedByte(builder, hardware, wp, wp.ScratchPacketCount, banked, malformed, trackStoredBytes: true);
        builder.LoadA(wp.ScratchPacketCount);
        builder.AndImmediate(0x80);
        builder.JumpAbsolute(0xC2, runPacket);

        builder.LoadA(wp.ScratchPacketCount);
        builder.AddAImmediate(1);
        builder.LoadBFromA();
        EmitRequireRegisterPacketFits(builder, malformed);
        builder.Label(literalLoop);
        EmitReadSafeStagedId(builder, hardware, wp, idBytes, idCount, banked, malformed, trackStoredBytes: true);
        EmitWriteSafeStagedId(builder, wp, idBytes);
        builder.Emit(0x0D); // DEC C
        builder.Emit(0x05); // DEC B
        builder.JumpAbsolute(0xC2, literalLoop);
        builder.JumpAbsolute(packetDone);

        builder.Label(runPacket);
        builder.LoadA(wp.ScratchPacketCount);
        builder.AndImmediate(0x7F);
        builder.AddAImmediate(3);
        builder.LoadBFromA();
        EmitRequireRegisterPacketFits(builder, malformed);
        EmitReadSafeStagedId(builder, hardware, wp, idBytes, idCount, banked, malformed, trackStoredBytes: true);
        builder.Label(runLoop);
        EmitWriteSafeStagedId(builder, wp, idBytes);
        builder.Emit(0x0D); // DEC C
        builder.Emit(0x05); // DEC B
        builder.JumpAbsolute(0xC2, runLoop);

        builder.Label(packetDone);
        builder.JumpAbsolute(packetLoop);

        builder.Label(done);
        builder.JumpAbsolute(success);
    }

    public static void EmitRequireRegisterPacketFits(IZ80FamilyCodeBuilder builder, string malformed)
    {
        builder.LoadAFromC();
        builder.CompareB();
        builder.JumpAbsolute(0xDA, malformed); // JP C when remaining decoded IDs < packet count
    }

    public static void EmitReadSafeStagedId(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        int idBytes,
        int idCount,
        bool banked,
        string malformed,
        bool trackStoredBytes)
    {
        EmitReadSafeStagedByte(builder, hardware, wp, wp.ScratchXLow, banked, malformed, trackStoredBytes);
        if (idBytes == 2)
        {
            EmitReadSafeStagedByte(builder, hardware, wp, wp.ScratchXHigh, banked, malformed, trackStoredBytes);
        }

        EmitValidateSafeStagedId(builder, wp, idBytes, idCount, malformed);
    }

    public static void EmitReadSafeStagedByte(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        ushort destination,
        bool banked,
        string malformed,
        bool trackStoredBytes)
    {
        if (trackStoredBytes)
        {
            builder.LoadA(wp.ScratchStoredRemaining);
            builder.CompareImmediate(0);
            builder.JumpAbsolute(0xCA, malformed);
            builder.DecrementA();
            builder.StoreA(wp.ScratchStoredRemaining);
        }

        builder.LoadAFromHl();
        builder.IncrementHl();
        builder.StoreA(destination);

        if (banked)
        {
            EmitAdvanceSourceBankIfNeeded(builder, hardware, wp);
        }
    }

    public static void EmitValidateSafeStagedId(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        int idBytes,
        int idCount,
        string malformed)
    {
        if (idBytes == 1)
        {
            if (idCount < 256)
            {
                builder.LoadA(wp.ScratchXLow);
                builder.CompareImmediate(idCount);
                builder.JumpAbsolute(0xD2, malformed);
            }

            return;
        }

        var highIsLower = builder.CreateLabel("worldpack_staged_id_high_lower");
        var highMatches = builder.CreateLabel("worldpack_staged_id_high_matches");
        builder.LoadA(wp.ScratchXHigh);
        builder.CompareImmediate((idCount >> 8) & 0xFF);
        builder.JumpAbsolute(0xDA, highIsLower);
        builder.JumpAbsolute(0xCA, highMatches);
        builder.JumpAbsolute(malformed);
        builder.Label(highMatches);
        builder.LoadA(wp.ScratchXLow);
        builder.CompareImmediate(idCount & 0xFF);
        builder.JumpAbsolute(0xD2, malformed);
        builder.Label(highIsLower);
    }

    public static void EmitWriteSafeStagedId(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.WorldPackStateBlock wp, int idBytes)
    {
        builder.LoadA(wp.ScratchXLow);
        builder.Emit(0x12); // LD (DE),A
        builder.Emit(0x13); // INC DE
        if (idBytes == 2)
        {
            builder.LoadA(wp.ScratchXHigh);
            builder.Emit(0x12);
            builder.Emit(0x13);
        }
    }

    public static void EmitBeginDecode(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        bool banked,
        bool enableStagedCamera)
    {
        if (!banked)
        {
            return;
        }

        builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
        builder.PushAf();
        builder.LoadA(wp.ScratchSourceBank);
        hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
    }

    public static void EmitReadSourceByte(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        string label,
        bool banked,
        bool enableStagedCamera)
    {
        var noCross = builder.CreateLabel("worldpack_read_no_cross");
        builder.Label(label);
        builder.LoadAFromHl();
        builder.StoreA(wp.ScratchReadByte);
        builder.IncrementHl();
        builder.LoadA(wp.ScratchStoredRemaining);
        builder.DecrementA();
        builder.StoreA(wp.ScratchStoredRemaining);
        if (banked)
        {
            builder.LoadAFromH();
            builder.CompareImmediate(0x80);
            builder.JumpAbsolute(0xC2, noCross);
            builder.LoadHImmediate(0x40);
            builder.LoadA(wp.ScratchSourceBank);
            builder.Emit(0x3C); // INC A
            builder.StoreA(wp.ScratchSourceBank);
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
            builder.Label(noCross);
        }

        builder.LoadA(wp.ScratchReadByte);
        builder.Emit(0xC9);
    }

    public static void EmitDecodeReturns(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        string success,
        string malformed,
        bool banked,
        bool enableStagedCamera)
    {
        var successReturn = builder.CreateLabel("worldpack_decode_success_return");
        var malformedReturn = builder.CreateLabel("worldpack_decode_malformed_return");
        builder.Label(success);
        builder.LoadA(wp.ScratchStoredRemaining);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, malformed);
        builder.JumpAbsolute(successReturn);
        builder.Label(malformed);
        builder.JumpAbsolute(malformedReturn);

        builder.Label(successReturn);
        if (banked)
        {
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        }

        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Emit(0xC9);

        builder.Label(malformedReturn);
        if (banked)
        {
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        }

        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Malformed);
        builder.Emit(0xC9);
    }

    public static void EmitRequireStoredByte(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.WorldPackStateBlock wp, string malformed)
    {
        builder.LoadA(wp.ScratchStoredRemaining);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, malformed);
    }

    public static void EmitRequirePacketFits(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.WorldPackStateBlock wp, string malformed)
    {
        builder.LoadA(wp.ScratchPacketCount);
        builder.LoadBFromA();
        builder.LoadAFromC();
        builder.CompareB();
        builder.JumpAbsolute(0xDA, malformed); // JP C when remaining < packet count
    }

    public static void EmitReadAndValidateId(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        int idBytes,
        int idCount,
        string readSourceByte,
        string malformed)
    {
        EmitRequireStoredByte(builder, wp, malformed);
        builder.JumpAbsolute(0xCD, readSourceByte);
        builder.StoreA(wp.ScratchXLow);
        if (idBytes == 2)
        {
            EmitRequireStoredByte(builder, wp, malformed);
            builder.JumpAbsolute(0xCD, readSourceByte);
            builder.StoreA(wp.ScratchXHigh);
            var highIsLower = builder.CreateLabel("worldpack_id_high_lower");
            var highMatches = builder.CreateLabel("worldpack_id_high_matches");
            builder.LoadA(wp.ScratchXHigh);
            builder.CompareImmediate((idCount >> 8) & 0xFF);
            builder.JumpAbsolute(0xDA, highIsLower);
            builder.JumpAbsolute(0xCA, highMatches);
            builder.JumpAbsolute(malformed);
            builder.Label(highMatches);
            builder.LoadA(wp.ScratchXLow);
            builder.CompareImmediate(idCount & 0xFF);
            builder.JumpAbsolute(0xD2, malformed);
            builder.Label(highIsLower);
        }
        else if (idCount < 256)
        {
            builder.LoadA(wp.ScratchXLow);
            builder.CompareImmediate(idCount);
            builder.JumpAbsolute(0xD2, malformed);
        }
    }

    public static void EmitWriteDecodedId(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.WorldPackStateBlock wp, int idBytes, bool enableStagedCamera)
    {
        var done = builder.CreateLabel("worldpack_decode_skip_validation_write");
        builder.LoadA(wp.ScratchYHigh);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, done);
        builder.LoadA(wp.ScratchXLow);
        builder.Emit(0x12); // LD (DE),A
        builder.Emit(0x13); // INC DE
        if (idBytes == 2)
        {
            builder.LoadA(wp.ScratchXHigh);
            builder.Emit(0x12);
            builder.Emit(0x13);
        }

        builder.Label(done);
    }

    public static void EmitSetValidationOnly(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.WorldPackStateBlock wp, bool validationOnly)
    {
        builder.LoadAImmediate(validationOnly ? 1 : 0);
        builder.StoreA(wp.ScratchYHigh);
    }
}
