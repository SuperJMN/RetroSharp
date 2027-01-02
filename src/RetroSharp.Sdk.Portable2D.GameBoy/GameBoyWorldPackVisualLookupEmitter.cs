namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal static class GameBoyWorldPackVisualLookupEmitter
{
    // The packed column of the world, which its request agrees on (SdkCameraStreamPlan.ColumnRows): its payload's cells
    // and its slack rows. In a world lower than the payload it stops at the world's last row instead of wrapping onto
    // its first (#2047), unless the camera stands above or below the scene, where the rows outside it are blank (#3644).
    // The camera's row cursors count the tilemap rows, so a world that starts at tilemap row `rowPadding` is that much
    // taller to them (#2093).
    private static (byte Length, int SlackRows) PackedColumn(int worldHeight, int rowPadding, bool blanksRowsPastScene)
    {
        var height = worldHeight + rowPadding;
        var plan = Portable2DGameBoyCamera.CameraStreamPlanFor(
            Portable2DGameBoyCamera.BackgroundBuffer.Width,
            height,
            Math.Min(height, Portable2DGameBoyCamera.BackgroundBuffer.Height),
            cameraLeavesWorld: blanksRowsPastScene);
        var (rows, slack) = plan.ColumnRows(GameBoyWorldPackRuntimeEmitter.DiagonalColumnRowSlack);
        return (checked((byte)(rows + (2 * slack))), slack);
    }

    private const string VisualLookupBankedGroup = "world-pack visual lookup";
    private const string EdgePreparationBankedGroup = "world-pack edge preparation";

    public static void EmitVisualRuntime(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        GameBoyWorldPackDecoderLabels decoders,
        bool enableStagedCamera)
    {
        var ram = plan.RequireRam();
        var wp = ram.WorldPackState.Required();
        var descriptor = plan.Pack.Descriptor;
        GameBoyWorldPackDecoderEmitter.EmitPlaneDecodeEntry(
            builder,
            GameBoyWorldPackRuntimeEmitter.WorldPackVisualDecodeLabel,
            plan,
            planeOffset: 0,
            plan.Layout.VisualSlots,
            decoders.Raw,
            decoders.Rle,
            enableStagedCamera);
        EmitVisualLookup(
            builder,
            hardware,
            plan,
            layout,
            decoders.Raw,
            decoders.Rle,
            enableStagedCamera);
        GameBoyWorldPackDecoderEmitter.EmitRawDecoder(
            builder,
            hardware,
            wp,
            descriptor.VisualIdBytes,
            descriptor.VisualMetatileCount,
            decoders.Raw,
            decoders.ReadSourceByte,
            decoders.Success,
            decoders.Malformed,
            layout.UsesBankedPayload,
            enableStagedCamera);
        GameBoyWorldPackDecoderEmitter.EmitRleDecoder(
            builder,
            hardware,
            ram,
            descriptor.VisualIdBytes,
            descriptor.VisualMetatileCount,
            decoders.Rle,
            decoders.ReadSourceByte,
            decoders.Success,
            decoders.Malformed,
            layout.UsesBankedPayload,
            enableStagedCamera);
        GameBoyWorldPackDecoderEmitter.EmitReadSourceByte(builder, hardware, wp, decoders.ReadSourceByte, layout.UsesBankedPayload, enableStagedCamera);
        GameBoyWorldPackDecoderEmitter.EmitDecodeReturns(builder, hardware, wp, decoders.Success, decoders.Malformed, layout.UsesBankedPayload, enableStagedCamera);
    }

    public static void EmitVisualLookup(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        string rawDecoder,
        string rleDecoder,
        bool enableStagedCamera)
    {
        var entryLabel = enableStagedCamera
            ? GameBoyWorldPackRuntimeEmitter.WorldPackVisualEdgeLookupLabel
            : builder.CreateLabel("worldpack_visual_lookup_body");
        var stubReturnStatus = builder.CreateLabel("worldpack_visual_lookup_stub_return_status");
        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackVisualLookupLabel);
        builder.Emit(0xD5); // PUSH DE
        builder.PushHl();
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.LoadAFromB();
        builder.PopHl();
        builder.Emit(0xD1); // POP DE
        builder.LoadBFromA();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, stubReturnStatus);
        builder.CallBanked(entryLabel);
        builder.Emit(0xC9);
        builder.Label(stubReturnStatus);
        builder.LoadAImmediate(0);
        builder.Emit(0xC9);

        if (!enableStagedCamera)
        {
            builder.BankedRoutine(
                () => EmitUnstagedVisualLookupBody(builder, hardware, plan, layout, rawDecoder, rleDecoder, entryLabel),
                VisualLookupBankedGroup);
            return;
        }

        builder.BankedRoutine(() =>
        {
            var ram = plan.RequireRam();
            var wp = ram.WorldPackState.Required();
            var packed = ram.PackedCamera.Required();
            var bounds = builder.CreateLabel("worldpack_visual_lookup_bounds");
            var returnStatus = builder.CreateLabel("worldpack_visual_lookup_return_status");
            var decodeChunk = builder.CreateLabel("worldpack_visual_lookup_decode_chunk");
            var decodeReady = builder.CreateLabel("worldpack_visual_lookup_decode_ready");
            var cacheUpdated = builder.CreateLabel("worldpack_visual_lookup_cache_updated");
            var chunkReady = builder.CreateLabel("worldpack_visual_lookup_chunk_ready");
            var touchCache = builder.CreateLabel("worldpack_visual_lookup_touch_cache");
            var cacheGroup = builder.CreateLabel("worldpack_visual_lookup_cache_group");
            var cacheGroupProtected = builder.CreateLabel("worldpack_visual_lookup_cache_group_protected");
            var recordCacheGroup = builder.CreateLabel("worldpack_visual_lookup_record_cache_group");
            var loadSlotRowGroup = builder.CreateLabel("worldpack_visual_lookup_load_slot_row_group");
            var loadSlotColumnGroup = builder.CreateLabel("worldpack_visual_lookup_load_slot_column_group");
            var compareSlotPendingGroup = builder.CreateLabel("worldpack_visual_lookup_compare_slot_pending");
            var slotSelected = builder.CreateLabel("worldpack_visual_lookup_slot_selected");
            var cacheChecks = Enumerable.Range(0, plan.Layout.VisualSlots.Count)
                .Select(index => builder.CreateLabel($"worldpack_visual_lookup_check_slot_{index}"))
                .ToArray();
            var cacheHits = Enumerable.Range(0, plan.Layout.VisualSlots.Count)
                .Select(index => builder.CreateLabel($"worldpack_visual_lookup_slot_{index}_hit"))
                .ToArray();
            var cacheChoices = Enumerable.Range(0, plan.Layout.VisualSlots.Count)
                .Select(index => builder.CreateLabel($"worldpack_visual_lookup_choose_slot_{index}"))
                .ToArray();
            var cacheUpdates = Enumerable.Range(0, plan.Layout.VisualSlots.Count)
                .Select(index => builder.CreateLabel($"worldpack_visual_lookup_update_slot_{index}"))
                .ToArray();
            var descriptor = plan.Pack.Descriptor;
            builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackVisualEdgeLookupLabel);
        GameBoyWorldPackSm83Helpers.EmitStoreLookupCoordinates(builder, wp);
        GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, wp.ScratchXLow, wp.ScratchXHigh, 0, descriptor.HardwareWidth, bounds);
        GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, wp.ScratchYLow, wp.ScratchYHigh, 0, descriptor.HardwareHeight, bounds);
        GameBoyWorldPackSm83Helpers.EmitPrepareLookupState(
            builder,
            plan,
            enableStagedCamera,
            guardLookupState: false);
        builder.LoadA(wp.ScratchXLow);
        builder.StoreA(packed.PendingVisualChunkLow);
        builder.LoadA(wp.ScratchXHigh);
        builder.StoreA(packed.PendingVisualChunkHigh);
        for (var slot = 0; slot < plan.Layout.VisualSlots.Count; slot++)
        {
            var next = slot + 1 < cacheChecks.Length ? cacheChecks[slot + 1] : decodeChunk;
            builder.Label(cacheChecks[slot]);
            builder.LoadA(VisualCacheValidAddress(packed, slot));
            builder.CompareImmediate(1);
            builder.JumpAbsolute(0xC2, next);
            builder.LoadA(VisualCacheChunkLowAddress(packed, slot));
            builder.LoadBFromA();
            builder.LoadA(packed.PendingVisualChunkLow);
            builder.CompareB();
            builder.JumpAbsolute(0xC2, next);
            builder.LoadA(VisualCacheChunkHighAddress(packed, slot));
            builder.LoadBFromA();
            builder.LoadA(packed.PendingVisualChunkHigh);
            builder.CompareB();
            builder.JumpAbsolute(0xCA, cacheHits[slot]);
            builder.JumpAbsolute(next);
        }

        builder.Label(decodeChunk);
        GameBoyPackedCameraRuntimeEmitter.EmitWaitOutsideVBlank(builder);
        if (enableStagedCamera)
        {
            builder.LoadA(packed.PendingVisualChunkLow);
            builder.LoadEFromA();
            builder.LoadA(packed.PendingVisualChunkHigh);
            builder.LoadDFromA();
            builder.JumpAbsolute(0xCD, cacheGroup);
        }
        for (var slot = 0; slot < plan.Layout.VisualSlots.Count; slot++)
        {
            builder.LoadA(VisualCacheValidAddress(packed, slot));
            builder.CompareImmediate(1);
            builder.JumpAbsolute(0xC2, cacheChoices[slot]);
        }

        if (enableStagedCamera)
        {
            // Preserve chunks on the row/column still being prepared and the last
            // opposite-axis group. The stale same-axis group is the preferred victim;
            // replacing either protected group creates a decode cascade on traversal.
            var pass1Loop = builder.CreateLabel("worldpack_visual_lookup_evict_pass1");
            var pass1ProtectColumn = builder.CreateLabel("worldpack_visual_lookup_protect_column");
            var pass1CheckProtected = builder.CreateLabel("worldpack_visual_lookup_check_protected");
            var pass1Next = builder.CreateLabel("worldpack_visual_lookup_evict_pass1_next");
            builder.XorA();
            builder.StoreA(packed.VisualSelectedSlot);
            builder.Label(pass1Loop);
            builder.JumpAbsolute(0xCD, compareSlotPendingGroup);
            builder.JumpAbsolute(0xCA, pass1Next);
            builder.LoadA(packed.CommitAxis);
            builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
            builder.JumpAbsolute(0xCA, pass1ProtectColumn);
            builder.LoadA(packed.VisualSelectedSlot);
            builder.JumpAbsolute(0xCD, loadSlotRowGroup);
            builder.JumpAbsolute(pass1CheckProtected);
            builder.Label(pass1ProtectColumn);
            builder.LoadA(packed.VisualSelectedSlot);
            builder.JumpAbsolute(0xCD, loadSlotColumnGroup);
            builder.Label(pass1CheckProtected);
            builder.JumpAbsolute(0xCD, cacheGroupProtected);
            builder.CompareImmediate(0);
            builder.JumpAbsolute(0xCA, slotSelected);
            builder.Label(pass1Next);
            builder.LoadA(packed.VisualSelectedSlot);
            builder.IncrementA();
            builder.StoreA(packed.VisualSelectedSlot);
            builder.CompareImmediate(plan.Layout.VisualSlots.Count);
            builder.JumpAbsolute(0xDA, pass1Loop);

            // When the current row/column plus the last opposite-axis group occupy
            // all six slots, keep the current traversal intact and evict one member
            // of the opposite group. That produces one future miss instead of a
            // same-edge decode cascade.
            var pass2Loop = builder.CreateLabel("worldpack_visual_lookup_evict_pass2");
            builder.XorA();
            builder.StoreA(packed.VisualSelectedSlot);
            builder.Label(pass2Loop);
            builder.JumpAbsolute(0xCD, compareSlotPendingGroup);
            builder.JumpAbsolute(0xC2, slotSelected);
            builder.LoadA(packed.VisualSelectedSlot);
            builder.IncrementA();
            builder.StoreA(packed.VisualSelectedSlot);
            builder.CompareImmediate(plan.Layout.VisualSlots.Count);
            builder.JumpAbsolute(0xDA, pass2Loop);
        }

        if (enableStagedCamera)
        {
            for (var slot = 0; slot < plan.Layout.VisualSlots.Count; slot++)
            {
                builder.LoadA(VisualCacheAgeAddress(packed, slot));
                builder.CompareImmediate(plan.Layout.VisualSlots.Count - 1);
                builder.JumpAbsolute(0xCA, cacheChoices[slot]);
            }
        }
        else
        {
            builder.LoadA(packed.VisualReplacementNext);
            for (var slot = 1; slot < plan.Layout.VisualSlots.Count; slot++)
            {
                builder.CompareImmediate(slot);
                builder.JumpAbsolute(0xCA, cacheChoices[slot]);
            }
        }

        builder.JumpAbsolute(cacheChoices[0]);
        if (enableStagedCamera)
        {
            builder.Label(slotSelected);
            builder.LoadA(packed.VisualSelectedSlot);
            for (var slot = 1; slot < plan.Layout.VisualSlots.Count; slot++)
            {
                builder.CompareImmediate(slot);
                builder.JumpAbsolute(0xCA, cacheChoices[slot]);
            }

            builder.JumpAbsolute(cacheChoices[0]);
        }
        for (var slot = 0; slot < plan.Layout.VisualSlots.Count; slot++)
        {
            builder.Label(cacheChoices[slot]);
            builder.LoadAImmediate(slot);
            builder.StoreA(packed.VisualSelectedSlot);
            builder.LoadAImmediate((slot + 1) % plan.Layout.VisualSlots.Count);
            builder.StoreA(packed.VisualReplacementNext);
            builder.LoadDe(plan.Layout.VisualSlots[slot].Start);
            builder.JumpAbsolute(decodeReady);
        }

        builder.Label(decodeReady);
        builder.Emit(0xD5); // PUSH DE; source preparation uses DE.
        builder.LoadA(packed.PendingVisualChunkLow);
        builder.StoreA(wp.ScratchXLow);
        builder.LoadA(packed.PendingVisualChunkHigh);
        builder.StoreA(wp.ScratchXHigh);
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackLoadVisualPlaneLabel);
        builder.Emit(0xD1); // POP DE
        GameBoyWorldPackDecoderEmitter.EmitSetValidationOnly(builder, wp, validationOnly: false);
        GameBoyWorldPackDecoderEmitter.EmitCallSelectedDecoder(builder, wp, rawDecoder, rleDecoder, returnStatus);
        builder.LoadAFromB();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, returnStatus);
        builder.LoadA(packed.VisualSelectedSlot);
        for (var slot = 1; slot < plan.Layout.VisualSlots.Count; slot++)
        {
            builder.CompareImmediate(slot);
            builder.JumpAbsolute(0xCA, cacheUpdates[slot]);
        }

        builder.JumpAbsolute(cacheUpdates[0]);
        for (var slot = 0; slot < plan.Layout.VisualSlots.Count; slot++)
        {
            builder.Label(cacheUpdates[slot]);
            builder.LoadA(packed.PendingVisualChunkLow);
            builder.StoreA(VisualCacheChunkLowAddress(packed, slot));
            builder.LoadA(packed.PendingVisualChunkHigh);
            builder.StoreA(VisualCacheChunkHighAddress(packed, slot));
            builder.LoadAImmediate(1);
            builder.StoreA(VisualCacheValidAddress(packed, slot));
            builder.JumpAbsolute(cacheUpdated);
        }

        builder.Label(cacheUpdated);
        if (enableStagedCamera)
        {
            builder.LoadA(packed.VisualSelectedSlot);
            builder.LoadEFromA();
            builder.LoadDImmediate(0);
            builder.LoadBc((ushort)Portable2DGameBoyRam.PackedCameraBlock.VisualCacheSlotCount);
            foreach (var axis in new[] { VisualGroupAxis.Row(packed), VisualGroupAxis.Column(packed) })
            {
                builder.LoadHl(axis.CacheLowStart);
                builder.AddHlDe();
                builder.LoadA(axis.PendingLow);
                builder.StoreHlA();
                builder.AddHlBc();
                builder.LoadA(axis.PendingHigh);
                builder.StoreHlA();
            }

            builder.JumpAbsolute(0xCD, touchCache);
        }

        builder.JumpAbsolute(chunkReady);

        for (var slot = 0; slot < plan.Layout.VisualSlots.Count; slot++)
        {
            builder.Label(cacheHits[slot]);
            builder.LoadAImmediate(slot);
            builder.StoreA(packed.VisualSelectedSlot);
            builder.JumpAbsolute(chunkReady);
        }

        builder.Label(chunkReady);
        if (enableStagedCamera)
        {
            builder.JumpAbsolute(0xCD, recordCacheGroup);
        }
        var skipEdgeReuse = builder.CreateLabel("worldpack_visual_skip_edge_reuse");
        builder.LoadA(packed.EdgePreparationBankSession);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, skipEdgeReuse);
        builder.LoadA(packed.VisualSelectedSlot);
        builder.StoreA(packed.EdgeVisualSlot);
        builder.LoadAImmediate(1);
        builder.StoreA(packed.EdgeReuseReady);
        builder.Label(skipEdgeReuse);
        var standardExpansion = builder.CreateLabel("worldpack_visual_standard_expansion");
        var expansionDone = builder.CreateLabel("worldpack_visual_expansion_done");
        var edgeExpansionMalformed = builder.CreateLabel("worldpack_visual_edge_expansion_malformed");
        builder.LoadA(packed.EdgePreparationBankSession);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, standardExpansion);
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackVisualEdgeExpansionLabel);
        builder.StoreA(wp.ScratchReadByte);
        builder.LoadAFromB();
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpAbsolute(0xC2, returnStatus);
        builder.LoadA(wp.ScratchReadByte);
        builder.JumpAbsolute(expansionDone);
        builder.Label(standardExpansion);
        EmitVisualExpansionLookup(builder, hardware, plan, layout, enableStagedCamera, edgeExpansionMalformed);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Label(expansionDone);
        builder.Emit(0xC9);
        builder.Label(bounds);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.BoundsError);
        builder.Emit(0xC9);
        builder.Label(returnStatus);
        builder.LoadAImmediate(0);
        builder.Emit(0xC9);

        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackVisualEdgeExpansionLabel);
        EmitEdgeVisualExpansionLookup(builder, hardware, plan, layout, edgeExpansionMalformed);
        builder.Emit(0xC9);
        builder.Label(edgeExpansionMalformed);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Malformed);
        builder.Emit(0xC9);

        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackVisualEdgeContinueLabel);
        var newMetatile = builder.CreateLabel("worldpack_visual_edge_new_metatile");
        builder.LoadA(packed.EdgeSameMetatile);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, newMetatile);
        builder.LoadA(packed.EdgeExpansionAddressLow);
        builder.LoadLFromA();
        builder.LoadA(packed.EdgeExpansionAddressHigh);
        builder.LoadHFromA();
        if (layout.UsesBankedPayload)
        {
            builder.LoadA(packed.EdgeExpansionBank);
            builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackReadBankedByteLabel);
        }
        else
        {
            builder.LoadAFromHl();
        }

        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Emit(0xC9);
        builder.Label(newMetatile);
        builder.LoadA(packed.EdgeCellIndex);
        builder.StoreA(wp.ScratchCellIndex);
        builder.LoadA(packed.EdgeSubcellY);
        builder.LoadCFromA();
        builder.Emit(0x06, 0x00); // LD B,0
        GameBoyWorldPackSm83Helpers.EmitMultiplyBcByConstantToHl(builder, descriptor.MetatileWidth);
        builder.LoadA(packed.EdgeSubcellX);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        builder.LoadAFromL();
        builder.StoreA(wp.ScratchSubcellIndex);
        builder.LoadAFromH();
        builder.StoreA(wp.ScratchSubcellIndexHigh);
        builder.LoadA(packed.EdgeVisualSlot);
        builder.StoreA(packed.VisualSelectedSlot);
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackVisualEdgeExpansionLabel);
        builder.Emit(0xC9);

        if (enableStagedCamera)
        {
            builder.Label(touchCache);
            EmitTouchSelectedVisualCacheSlot(builder, packed, plan.Layout.VisualSlots.Count);

            builder.Label(cacheGroup);
            EmitVisualCacheEdgeGroup(builder, wp, packed, descriptor.ChunkColumns);

            builder.Label(cacheGroupProtected);
            EmitIsVisualCacheGroupProtected(builder, packed);

            builder.Label(recordCacheGroup);
            EmitRecordSelectedVisualCacheGroup(builder, packed);

            EmitSlotGroupHelpers(builder, packed, loadSlotRowGroup, loadSlotColumnGroup, compareSlotPendingGroup);
        }
        }, VisualLookupBankedGroup);
    }

    public static void EmitEdgeVisualExpansionLookup(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        string malformed)
    {
        var ram = plan.RequireRam();
        var wp = ram.WorldPackState.Required();
        var packed = ram.PackedCamera.Required();
        var descriptor = plan.Pack.Descriptor;
        builder.LoadA(wp.ScratchCellIndex);
        if (descriptor.VisualIdBytes == 2)
        {
            builder.AddAFromA();
        }

        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        EmitLoadSelectedVisualSlotAddress(builder, packed, plan.Layout.VisualSlots, "worldpack_edge_expansion");
        builder.AddHlDe();
        builder.Emit(0x4E); // LD C,(HL)
        if (descriptor.VisualIdBytes == 2)
        {
            builder.IncrementHl();
            builder.Emit(0x46); // LD B,(HL)
        }
        else
        {
            builder.Emit(0x06, 0x00); // LD B,0
        }

        GameBoyWorldPackSm83Helpers.EmitJumpIfIdOutsideRange(builder, descriptor.VisualIdBytes, descriptor.VisualMetatileCount, malformed);

        var metatileCells = WorldPackRuntimeGeometry.MetatileCellsOf(descriptor);
        GameBoyWorldPackSm83Helpers.EmitMultiplyBcByConstantToHl(builder, metatileCells);
        builder.LoadA(wp.ScratchSubcellIndex);
        builder.LoadEFromA();
        builder.LoadA(wp.ScratchSubcellIndexHigh);
        builder.LoadDFromA();
        builder.AddHlDe();

        if (layout.PackBase is { } placement)
        {
            var expansionLength = plan.Geometry.TargetExpansionLength;
            var first = layout.TranslateOffset(checked((int)descriptor.TargetExpansionsOffset));
            var last = layout.TranslateOffset(checked((int)descriptor.TargetExpansionsOffset + expansionLength - 1));
            if (first.Bank != last.Bank)
            {
                EmitVisualExpansionLookup(builder, hardware, plan, layout, enableStagedCamera: true, malformed);
                builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
                return;
            }

            builder.LoadDe(first.Address);
            builder.AddHlDe();
            builder.LoadAImmediate(first.Bank);
            builder.StoreA(wp.ScratchSourceBank);
            EmitRememberEdgeExpansionAddress(builder, wp, packed, banked: true);
            builder.LoadAImmediate(first.Bank);
            builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackReadBankedByteLabel);
            builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
            return;
        }

        builder.LoadDe(checked((ushort)descriptor.TargetExpansionsOffset));
        builder.AddHlDe();
        builder.LoadDe(hardware.PayloadLabel);
        builder.AddHlDe();
        EmitRememberEdgeExpansionAddress(builder, wp, packed, banked: false);
        builder.LoadAFromHl();
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
    }

    private static void EmitUnstagedVisualLookupBody(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        string rawDecoder,
        string rleDecoder,
        string entryLabel)
    {
        var wp = plan.RequireRam().WorldPackState.Required();
        var bounds = builder.CreateLabel("worldpack_visual_lookup_bounds");
        var returnStatus = builder.CreateLabel("worldpack_visual_lookup_return_status");
        var malformedExpansion = builder.CreateLabel("worldpack_visual_lookup_malformed_expansion");
        var descriptor = plan.Pack.Descriptor;
        builder.Label(entryLabel);
        GameBoyWorldPackSm83Helpers.EmitStoreLookupCoordinates(builder, wp);
        GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, wp.ScratchXLow, wp.ScratchXHigh, 0, descriptor.HardwareWidth, bounds);
        GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, wp.ScratchYLow, wp.ScratchYHigh, 0, descriptor.HardwareHeight, bounds);
        GameBoyWorldPackSm83Helpers.EmitPrepareLookupState(builder, plan, enableStagedCamera: false, guardLookupState: false);
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackLoadVisualPlaneLabel);
        builder.LoadDe(plan.Layout.VisualSlots[0].Start);
        GameBoyWorldPackDecoderEmitter.EmitSetValidationOnly(builder, wp, validationOnly: false);
        GameBoyWorldPackDecoderEmitter.EmitCallSelectedDecoder(builder, wp, rawDecoder, rleDecoder, returnStatus);
        builder.LoadAFromB();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, returnStatus);
        EmitVisualExpansionLookup(builder, hardware, plan, layout, enableStagedCamera: false, malformedExpansion);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Emit(0xC9);
        builder.Label(bounds);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.BoundsError);
        builder.Emit(0xC9);
        builder.Label(returnStatus);
        builder.LoadAImmediate(0);
        builder.Emit(0xC9);
        builder.Label(malformedExpansion);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Malformed);
        builder.Emit(0xC9);
    }

    public static void EmitVisualExpansionLookup(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        bool enableStagedCamera,
        string malformed)
    {
        var ram = plan.RequireRam();
        var wp = ram.WorldPackState.Required();
        var packed = enableStagedCamera ? ram.PackedCamera.Required() : null;
        var descriptor = plan.Pack.Descriptor;
        builder.LoadA(wp.ScratchCellIndex);
        if (descriptor.VisualIdBytes == 2)
        {
            builder.AddAFromA();
        }

        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        if (packed is not null)
        {
            EmitLoadSelectedVisualSlotAddress(builder, packed, plan.Layout.VisualSlots, "worldpack_visual_expansion");
        }
        else
        {
            builder.LoadHl(plan.Layout.VisualSlots[0].Start);
        }
        builder.AddHlDe();
        builder.Emit(0x4E); // LD C,(HL)
        if (descriptor.VisualIdBytes == 2)
        {
            builder.IncrementHl();
            builder.Emit(0x46); // LD B,(HL)
        }
        else
        {
            builder.Emit(0x06, 0x00); // LD B,0
        }

        GameBoyWorldPackSm83Helpers.EmitJumpIfIdOutsideRange(builder, descriptor.VisualIdBytes, descriptor.VisualMetatileCount, malformed);

        builder.LoadHl(0);
        var metatileCells = WorldPackRuntimeGeometry.MetatileCellsOf(descriptor);
        builder.XorA();
        builder.StoreA(wp.ScratchYLow); // high byte of the 24-bit pack-relative expansion offset
        builder.LoadDe(checked((ushort)metatileCells));
        var multiplyLoop = builder.CreateLabel("worldpack_visual_expansion_multiply");
        var multiplyDone = builder.CreateLabel("worldpack_visual_expansion_multiply_done");
        builder.Label(multiplyLoop);
        builder.LoadAFromD();
        builder.Emit(0xB3); // OR E
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, multiplyDone);
        builder.AddHlBc();
        GameBoyWorldPackSm83Helpers.EmitIncrementScratchOnCarry(builder, wp.ScratchYLow);
        builder.Emit(0x1B); // DEC DE
        builder.JumpAbsolute(multiplyLoop);
        builder.Label(multiplyDone);

        builder.LoadDe((ushort)(descriptor.TargetExpansionsOffset & 0xFFFF));
        builder.AddHlDe();
        GameBoyWorldPackSm83Helpers.EmitIncrementScratchOnCarry(builder, wp.ScratchYLow);
        builder.LoadA(wp.ScratchYLow);
        builder.AddAImmediate((int)((descriptor.TargetExpansionsOffset >> 16) & 0xFF));
        builder.StoreA(wp.ScratchYLow);
        builder.LoadA(wp.ScratchSubcellIndex);
        builder.LoadEFromA();
        builder.LoadA(wp.ScratchSubcellIndexHigh);
        builder.LoadDFromA();
        builder.AddHlDe();
        GameBoyWorldPackSm83Helpers.EmitIncrementScratchOnCarry(builder, wp.ScratchYLow);

        if (layout.PackBase is { } placement)
        {
            builder.LoadDe(checked((ushort)(placement.Address - 0x4000)));
            builder.AddHlDe();
            GameBoyWorldPackSm83Helpers.EmitIncrementScratchOnCarry(builder, wp.ScratchYLow);
            builder.LoadA(wp.ScratchYLow);
            builder.AddAFromA();
            builder.AddAFromA();
            builder.LoadBFromA();
            builder.LoadAFromH();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.ShiftRightLogicalA();
            builder.AddAFromB();
            builder.AddAImmediate(placement.Bank);
            builder.StoreA(wp.ScratchSourceBank);
            builder.LoadAFromH();
            builder.AndImmediate(0x3F);
            builder.OrImmediate(0x40);
            builder.LoadHFromA();
            if (packed is not null)
            {
                EmitRememberEdgeExpansionAddress(builder, wp, packed, banked: true);
            }

            builder.LoadA(wp.ScratchSourceBank);
            builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackReadBankedByteLabel);
        }
        else
        {
            builder.LoadDe(hardware.PayloadLabel);
            builder.AddHlDe();
            if (packed is not null)
            {
                EmitRememberEdgeExpansionAddress(builder, wp, packed, banked: false);
            }

            builder.LoadAFromHl();
        }
    }

    public static void EmitLoadSelectedVisualSlotAddress(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        IReadOnlyList<RuntimeRamRange> slots,
        string labelPrefix)
    {
        var selected = Enumerable.Range(1, slots.Count - 1)
            .Select(index => builder.CreateLabel($"{labelPrefix}_slot_{index}"))
            .ToArray();
        var ready = builder.CreateLabel($"{labelPrefix}_slot_ready");
        builder.LoadA(packed.VisualSelectedSlot);
        for (var slot = 1; slot < slots.Count; slot++)
        {
            builder.CompareImmediate(slot);
            builder.JumpAbsolute(0xCA, selected[slot - 1]);
        }

        builder.LoadHl(slots[0].Start);
        builder.JumpAbsolute(ready);
        for (var slot = 1; slot < slots.Count; slot++)
        {
            builder.Label(selected[slot - 1]);
            builder.LoadHl(slots[slot].Start);
            builder.JumpAbsolute(ready);
        }

        builder.Label(ready);
    }

    internal static ushort VisualCacheValidAddress(Portable2DGameBoyRam.PackedCameraBlock packed, int slot) => slot switch
    {
        0 => packed.VisualCacheValid,
        1 => packed.VisualCache1Valid,
        2 => packed.VisualCache2Valid,
        3 => packed.VisualCache3Valid,
        4 => packed.VisualCache4Valid,
        5 => packed.VisualCache5Valid,
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    };

    internal static ushort VisualCacheChunkLowAddress(Portable2DGameBoyRam.PackedCameraBlock packed, int slot) => slot switch
    {
        0 => packed.VisualCacheChunkLow,
        1 => packed.VisualCache1ChunkLow,
        2 => packed.VisualCache2ChunkLow,
        3 => packed.VisualCache3ChunkLow,
        4 => packed.VisualCache4ChunkLow,
        5 => packed.VisualCache5ChunkLow,
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    };

    internal static ushort VisualCacheChunkHighAddress(Portable2DGameBoyRam.PackedCameraBlock packed, int slot) => slot switch
    {
        0 => packed.VisualCacheChunkHigh,
        1 => packed.VisualCache1ChunkHigh,
        2 => packed.VisualCache2ChunkHigh,
        3 => packed.VisualCache3ChunkHigh,
        4 => packed.VisualCache4ChunkHigh,
        5 => packed.VisualCache5ChunkHigh,
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    };

    internal static ushort VisualCacheAgeAddress(Portable2DGameBoyRam.PackedCameraBlock packed, int slot)
    {
        if (slot < 0 || slot >= Portable2DGameBoyRam.PackedCameraBlock.VisualCacheSlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        return checked((ushort)(packed.VisualCache0Age + slot));
    }

    // The addresses a group axis (a world-pack edge's column group or row group) keeps in the visual cache.
    private readonly record struct VisualGroupAxis(
        ushort PendingHigh, ushort PendingLow, ushort LastValid, ushort LastHigh, ushort LastLow, ushort CacheLowStart, ushort CacheHighStart)
    {
        internal static VisualGroupAxis Column(Portable2DGameBoyRam.PackedCameraBlock packed) =>
            new(packed.VisualPendingColumnGroupHigh, packed.VisualPendingColumnGroupLow, packed.VisualLastColumnGroupValid, packed.VisualLastColumnGroupHigh, packed.VisualLastColumnGroupLow, packed.VisualCacheColumnGroupLowStart, packed.VisualCacheColumnGroupHighStart);

        internal static VisualGroupAxis Row(Portable2DGameBoyRam.PackedCameraBlock packed) =>
            new(packed.VisualPendingRowGroupHigh, packed.VisualPendingRowGroupLow, packed.VisualLastRowGroupValid, packed.VisualLastRowGroupHigh, packed.VisualLastRowGroupLow, packed.VisualCacheRowGroupLowStart, packed.VisualCacheRowGroupHighStart);
    }

    // Local helpers inside the visual-lookup banked group for reading and comparing per-slot row/column groups.
    // Both low/high tables are laid out contiguously with stride VisualCacheSlotCount.
    private static void EmitSlotGroupHelpers(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        string loadSlotRowGroup,
        string loadSlotColumnGroup,
        string compareSlotPendingGroup)
    {
        var rowAxis = VisualGroupAxis.Row(packed);
        var columnAxis = VisualGroupAxis.Column(packed);
        var stride = Portable2DGameBoyRam.PackedCameraBlock.VisualCacheSlotCount;
        if (rowAxis.CacheHighStart - rowAxis.CacheLowStart != stride
            || columnAxis.CacheHighStart - columnAxis.CacheLowStart != stride)
        {
            throw new RetroSharp.Core.InternalCompilerError("Visual cache row/column group low and high tables must be separated by VisualCacheSlotCount.");
        }

        var loadCommon = builder.CreateLabel("worldpack_visual_lookup_load_slot_group");
        builder.Label(loadSlotRowGroup);
        builder.LoadHl(rowAxis.CacheLowStart);
        builder.JumpRelative(0x18, loadCommon);
        builder.Label(loadSlotColumnGroup);
        builder.LoadHl(columnAxis.CacheLowStart);
        builder.Label(loadCommon);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        builder.LoadEFromHl();
        builder.LoadBc((ushort)stride);
        builder.AddHlBc();
        builder.LoadDFromHl();
        builder.Emit(0xC9);

        var compareRowAxis = builder.CreateLabel("worldpack_visual_lookup_compare_row_axis");
        var compareDo = builder.CreateLabel("worldpack_visual_lookup_compare_do");
        builder.Label(compareSlotPendingGroup);
        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        builder.JumpAbsolute(0xCA, compareRowAxis);
        builder.LoadA(packed.VisualSelectedSlot);
        builder.JumpAbsolute(0xCD, loadSlotColumnGroup);
        builder.LoadA(columnAxis.PendingHigh);
        builder.LoadCFromA();
        builder.LoadA(columnAxis.PendingLow);
        builder.JumpAbsolute(compareDo);
        builder.Label(compareRowAxis);
        builder.LoadA(packed.VisualSelectedSlot);
        builder.JumpAbsolute(0xCD, loadSlotRowGroup);
        builder.LoadA(rowAxis.PendingHigh);
        builder.LoadCFromA();
        builder.LoadA(rowAxis.PendingLow);
        builder.Label(compareDo);
        builder.LoadBFromA();
        builder.LoadAFromD();
        builder.Emit(0xB9); // CP C
        builder.Emit(0xC0); // RET NZ
        builder.LoadAFromE();
        builder.CompareB();
        builder.Emit(0xC9);
    }

    private static void EmitTouchSelectedVisualCacheSlot(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        int slotCount)
    {
        var maximumAge = checked((byte)(slotCount - 1));
        for (var slot = 0; slot < slotCount; slot++)
        {
            var skip = builder.CreateLabel($"worldpack_visual_touch_skip_slot_{slot}");
            builder.LoadA(packed.VisualSelectedSlot);
            builder.CompareImmediate(slot);
            builder.JumpAbsolute(0xCA, skip);
            builder.LoadA(VisualCacheAgeAddress(packed, slot));
            builder.CompareImmediate(maximumAge);
            builder.JumpAbsolute(0xCA, skip);
            builder.Emit(0x3C); // INC A
            builder.StoreA(VisualCacheAgeAddress(packed, slot));
            builder.Label(skip);
        }

        var selectedSlots = Enumerable.Range(1, slotCount - 1)
            .Select(index => builder.CreateLabel($"worldpack_visual_touch_selected_slot_{index}"))
            .ToArray();
        builder.LoadA(packed.VisualSelectedSlot);
        for (var slot = 1; slot < slotCount; slot++)
        {
            builder.CompareImmediate(slot);
            builder.JumpAbsolute(0xCA, selectedSlots[slot - 1]);
        }

        builder.XorA();
        builder.StoreA(VisualCacheAgeAddress(packed, 0));
        builder.Emit(0xC9);
        for (var slot = 1; slot < slotCount; slot++)
        {
            builder.Label(selectedSlots[slot - 1]);
            builder.XorA();
            builder.StoreA(VisualCacheAgeAddress(packed, slot));
            builder.Emit(0xC9);
        }
    }

    private static void EmitVisualCacheEdgeGroup(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        int chunkColumns)
    {
        GameBoyWorldPackSm83Helpers.EmitDivideDeByConstant(builder, chunkColumns, wp.ScratchPacketCount);
        builder.LoadAFromE();
        builder.StoreA(packed.VisualPendingRowGroupLow);
        builder.LoadAFromD();
        builder.StoreA(packed.VisualPendingRowGroupHigh);
        builder.LoadA(wp.ScratchPacketCount);
        builder.StoreA(packed.VisualPendingColumnGroupLow);
        builder.XorA();
        builder.StoreA(packed.VisualPendingColumnGroupHigh);
        builder.Emit(0xC9);
    }

    private static void EmitIsVisualCacheGroupProtected(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.PackedCameraBlock packed)
    {
        var protectColumn = builder.CreateLabel("worldpack_visual_protect_column_group");
        var compare = builder.CreateLabel("worldpack_visual_compare_protected_group");
        var notProtected = builder.CreateLabel("worldpack_visual_group_not_protected");
        var done = builder.CreateLabel("worldpack_visual_group_protection_done");
        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        builder.JumpAbsolute(0xCA, protectColumn);
        EmitLoadLastVisualGroupIfValid(builder, VisualGroupAxis.Row(packed), notProtected);
        builder.JumpAbsolute(compare);

        builder.Label(protectColumn);
        EmitLoadLastVisualGroupIfValid(builder, VisualGroupAxis.Column(packed), notProtected);

        builder.Label(compare);
        builder.LoadBFromA();
        builder.LoadAFromE();
        builder.CompareB();
        builder.JumpAbsolute(0xC2, notProtected);
        builder.LoadAImmediate(1);
        builder.JumpAbsolute(done);
        builder.Label(notProtected);
        builder.XorA();
        builder.Label(done);
        builder.Emit(0xC9);
    }

    // Leaves A = the axis's last group's low byte when it is valid and its high byte equals D; else jumps.
    private static void EmitLoadLastVisualGroupIfValid(IZ80FamilyCodeBuilder builder, VisualGroupAxis axis, string notValid)
    {
        builder.LoadA(axis.LastValid);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, notValid);
        builder.LoadA(axis.LastHigh);
        builder.LoadBFromA();
        builder.LoadAFromD();
        builder.CompareB();
        builder.JumpAbsolute(0xC2, notValid);
        builder.LoadA(axis.LastLow);
    }

    private static void EmitRecordSelectedVisualCacheGroup(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.PackedCameraBlock packed)
    {
        var row = builder.CreateLabel("worldpack_visual_record_row_group");
        var done = builder.CreateLabel("worldpack_visual_record_group_done");
        builder.LoadA(packed.VisualSelectedSlot);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        builder.JumpAbsolute(0xCA, row);
        EmitRecordVisualCacheGroup(builder, VisualGroupAxis.Column(packed));
        builder.JumpAbsolute(done);
        builder.Label(row);
        EmitRecordVisualCacheGroup(builder, VisualGroupAxis.Row(packed));
        builder.Label(done);
        builder.Emit(0xC9);
    }

    private static void EmitRecordVisualCacheGroup(IZ80FamilyCodeBuilder builder, VisualGroupAxis axis)
    {
        builder.LoadHl(axis.CacheLowStart);
        builder.AddHlDe();
        builder.LoadAFromHl();
        builder.StoreA(axis.LastLow);
        builder.LoadHl(axis.CacheHighStart);
        builder.AddHlDe();
        builder.LoadAFromHl();
        builder.StoreA(axis.LastHigh);
        builder.LoadAImmediate(1);
        builder.StoreA(axis.LastValid);
    }

    private static void EmitRememberEdgeExpansionAddress(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        bool banked)
    {
        var done = builder.CreateLabel("worldpack_expansion_address_not_needed");
        builder.LoadA(packed.EdgePreparationBankSession);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, done);
        builder.LoadAFromL();
        builder.StoreA(packed.EdgeExpansionAddressLow);
        builder.LoadAFromH();
        builder.StoreA(packed.EdgeExpansionAddressHigh);
        if (banked)
        {
            builder.LoadA(wp.ScratchSourceBank);
        }
        else
        {
            builder.XorA();
        }

        builder.StoreA(packed.EdgeExpansionBank);
        builder.Label(done);
    }

    // Bank-0 leaf copiers that select the compiled column-plane bank, copy a block into WRAM staging, and restore
    // ActualVisibleBank so the banked worldpack_prepare_edge routine never switches banks over itself.
    public static void EmitPlaneCopyRoutines(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        bool rowsWrapAtActiveWorld,
        bool blanksRowsPastScene)
    {
        if (layout.ColumnPlane is not { } placement)
        {
            return;
        }

        var ram = plan.RequireRam();
        var wp = ram.WorldPackState.Required();
        var packed = ram.PackedCamera.Required();
        var columnPlaneCopy = plan.ColumnRegions.Any(region => ColumnPlaneHoldsColumnEdge(region.Columns.Height, plan.Pack.Descriptor.HardwareHeight, blanksRowsPastScene));
        var rowPlaneCopy = plan.ColumnRegions.Any(region => RowPlaneHoldsRowEdge(region.Columns.Width));
        if (columnPlaneCopy)
        {
            // Input: HL = source in column plane, DE = WRAM destination, B = byte count (> 0).
            // Output: HL += B, DE += B, B = 0. Preserves C. Restores ActualVisibleBank.
            builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackColumnPlaneCopyBlockLabel);
            builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackWaitIfInVBlankLabel);
            builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
            builder.PushAf();
            builder.LoadAImmediate(placement.Bank);
            hardware.EmitSelectRomBankFromA(builder);
            EmitColumnPlaneBlockCopy(builder, "worldpack_column_plane_copy_loop");
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder);
            builder.Emit(0xC9);
        }

        var rowPlaneActiveWrap = rowPlaneCopy && rowsWrapAtActiveWorld && plan.ColumnRegions.Any(region => RowPlaneHoldsRowEdge(region.Columns.Width) && region.Columns.RepeatsHorizontally);
        var rowPlaneBlockCopy = rowPlaneCopy && (!rowsWrapAtActiveWorld || plan.ColumnRegions.Any(region => RowPlaneHoldsRowEdge(region.Columns.Width) && !region.Columns.RepeatsHorizontally));
        if (rowPlaneActiveWrap)
        {
            // Input: HL = start source in column plane, DE = WRAM destination, BC = column height stride,
            // PayloadRemaining = cell count (> 0), TileScratch = cells until world edge, EdgeValidWidth = world width,
            // WorldPack.ScratchXLow/High = plane address of the world's first column for this row.
            // Output: DE += PayloadRemaining, PayloadRemaining = 0. Restores ActualVisibleBank.
            builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyActiveWorldLabel);
            builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackWaitIfInVBlankLabel);
            builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
            builder.PushAf();
            builder.LoadAImmediate(placement.Bank);
            hardware.EmitSelectRomBankFromA(builder);
            var wrapLoop = builder.CreateLabel("worldpack_row_plane_world_cell");
            var cellCounted = builder.CreateLabel("worldpack_row_plane_world_cell_counted");
            builder.Label(wrapLoop);
            builder.LoadAFromHl();
            builder.Emit(0x12); // LD (DE),A
            builder.Emit(0x13); // INC DE
            builder.AddHlBc();
            builder.LoadA(packed.TileScratch);
            builder.Emit(0x3D); // DEC A
            builder.StoreA(packed.TileScratch);
            builder.JumpAbsolute(0xC2, cellCounted);
            builder.LoadA(wp.ScratchXLow);
            builder.LoadLFromA();
            builder.LoadA(wp.ScratchXHigh);
            builder.LoadHFromA();
            builder.LoadA(packed.EdgeValidWidth);
            builder.StoreA(packed.TileScratch);
            builder.Label(cellCounted);
            builder.LoadA(packed.PayloadRemaining);
            builder.Emit(0x3D); // DEC A
            builder.StoreA(packed.PayloadRemaining);
            builder.JumpAbsolute(0xC2, wrapLoop);
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder);
            builder.Emit(0xC9);
        }

        if (rowPlaneBlockCopy)
        {
            // Input: HL = start source in column plane, DE = WRAM destination, BC = column height stride,
            // PayloadRemaining = cell count (> 0).
            // Output: DE += PayloadRemaining, PayloadRemaining = 0. Preserves BC. Restores ActualVisibleBank.
            builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyBlockLabel);
            builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackWaitIfInVBlankLabel);
            builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
            builder.PushAf();
            builder.LoadAImmediate(placement.Bank);
            hardware.EmitSelectRomBankFromA(builder);
            EmitRowPlaneBlockCopy(builder, packed, "worldpack_row_plane_copy_loop");
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder);
            builder.Emit(0xC9);
        }
    }

    public static void EmitEdgePreparationRuntime(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        bool enablePackedAudioService,
        bool rowsWrapAtActiveWorld,
        GameBoySceneShownOnce? shownOnce,
        bool blanksRowsPastScene)
    {
        builder.BankedRoutine(() =>
        {
        var ram = plan.RequireRam();
        var packed = ram.PackedCamera.Required();
        var selectSlot0 = builder.CreateLabel("worldpack_edge_select_slot_0");
        var selectSlot1 = builder.CreateLabel("worldpack_edge_select_slot_1");
        var prepare = builder.CreateLabel("worldpack_edge_prepare");
        var fullLookup = builder.CreateLabel("worldpack_edge_full_lookup");
        var rowLookup = builder.CreateLabel("worldpack_edge_row_lookup");
        var lookup = builder.CreateLabel("worldpack_edge_lookup");
        var inspectLookup = builder.CreateLabel("worldpack_edge_inspect_lookup");
        var validationFailed = builder.CreateLabel("worldpack_edge_validation_failed");
        var lookupFailed = builder.CreateLabel("worldpack_edge_lookup_failed");
        var failed = builder.CreateLabel("worldpack_edge_failed");
        var loop = builder.CreateLabel("worldpack_edge_prepare_loop");
        var success = builder.CreateLabel("worldpack_edge_prepare_success");
        var noSlot = builder.CreateLabel("worldpack_edge_no_slot");
        var setSlotState = builder.CreateLabel("worldpack_edge_set_slot_state");
        var storeSlotPayloadLength = builder.CreateLabel("worldpack_edge_store_slot_payload_length");
        var storeSlotRowHigh = builder.CreateLabel("worldpack_edge_store_slot_row_high");
        var slots = plan.Layout.EdgeSlots.Count;

        void SetSelectedSlotState(byte state)
        {
            builder.LoadAImmediate(state);
            builder.JumpAbsolute(0xCD, setSlotState);
        }

        void StoreSelectedSlotPayloadLength() =>
            builder.JumpAbsolute(0xCD, storeSlotPayloadLength);

        if (slots > GameBoyPackedCameraRuntime.BandSlot)
        {
            // A band's column never waits for the slots of the scene's column and row.
            builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackPrepareBandEdgeLabel);
            EmitSelectEdgeSlot(builder, packed, plan.Layout.EdgeSlots[GameBoyPackedCameraRuntime.BandSlot], GameBoyPackedCameraRuntime.BandSlot);
            builder.JumpAbsolute(prepare);
        }

        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel);
        EmitJumpIfSlotAvailable(builder, packed.Slot0, selectSlot0);
        EmitJumpIfSlotAvailable(builder, packed.Slot1, selectSlot1);
        builder.JumpAbsolute(noSlot);

        builder.Label(selectSlot0);
        EmitSelectEdgeSlot(builder, packed, plan.Layout.EdgeSlots[0], 0);
        builder.JumpAbsolute(prepare);

        builder.Label(selectSlot1);
        EmitSelectEdgeSlot(builder, packed, plan.Layout.EdgeSlots[1], 1);

        builder.Label(prepare);
        builder.LoadAImmediate(1);
        builder.StoreA(packed.EdgePreparationBankSession);
        builder.XorA();
        builder.StoreA(packed.EdgeReuseReady);
        SetSelectedSlotState(GameBoyPackedCameraRuntime.Requested);
        EmitWriteSelectedSlotMetadata(builder, packed, slots);
        SetSelectedSlotState(GameBoyPackedCameraRuntime.Preparing);
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.LoadAFromB();
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpAbsolute(0xC2, validationFailed);
        var rowPadding = plan.RowPadding;
        // The edge window: over a band with padding rows above the scene, and where the rows outside the scene are blank,
        // whose columns' cells outside it the per-cell preparation blanks instead (columnWindowed is the window's column).
        var columnWindowed = rowPadding > 0 && !blanksRowsPastScene;
        var column = PackedColumn(plan.Pack.Descriptor.HardwareHeight, rowPadding, blanksRowsPastScene);
        var paddedRowDone = rowPadding > 0 ? builder.CreateLabel("worldpack_edge_padded_row_done") : success;
        if (shownOnce is not null)
        {
            EmitBlankColumnOutsideScene(builder, packed, column.Length, shownOnce, storeSlotPayloadLength, success);
        }

        if (rowPadding > 0 || blanksRowsPastScene)
        {
            EmitPaddedEdgeWindow(builder, packed, plan.Pack.Descriptor, rowPadding, column, blanksRowsPastScene, storeSlotPayloadLength, storeSlotRowHigh, success, paddedRowDone);
        }

        if (layout.ColumnPlane is { } columnPlanePlacement)
        {
            EmitPlanePreparation(
                builder,
                hardware,
                ram,
                plan.Pack.Descriptor,
                plan.ColumnRegions,
                columnPlanePlacement,
                enablePackedAudioService,
                rowsWrapAtActiveWorld,
                rowPadding,
                column.Length,
                columnWindowed,
                blanksRowsPastScene,
                storeSlotPayloadLength,
                success,
                failed);
        }

        GameBoyPackedCameraRuntimeEmitter.EmitWaitOutsideVBlank(builder);

        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        var rowLength = builder.CreateLabel("worldpack_edge_row_length");
        var lengthReady = builder.CreateLabel("worldpack_edge_length_ready");
        builder.JumpAbsolute(0xCA, rowLength);
        builder.LoadAImmediate(column.Length);
        if (columnWindowed)
        {
            // The window left the cells to prepare in PayloadRemaining.
            StoreSelectedSlotPayloadLength();
            builder.JumpAbsolute(loop);
        }

        builder.JumpAbsolute(lengthReady);
        builder.Label(rowLength);
        builder.LoadAImmediate((byte)GameBoyWorldPackRuntimeEmitter.RowPayloadTiles);
        builder.Label(lengthReady);
        builder.StoreA(packed.PayloadRemaining);
        StoreSelectedSlotPayloadLength();

        builder.Label(loop);
        if (enablePackedAudioService)
        {
            var skipAudioObservation = builder.CreateLabel("worldpack_edge_skip_audio_observation");
            builder.LoadA(packed.PayloadRemaining);
            builder.AndImmediate(0x03);
            builder.JumpAbsolute(0xC2, skipAudioObservation);
            builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackObserveFrameWrapLabel);
            builder.Label(skipAudioObservation);
        }

        var storeTile = builder.CreateLabel("worldpack_edge_store_tile");
        if (shownOnce is not null || blanksRowsPastScene)
        {
            // A row's cell outside a scene the screen shows once, and a column's cell above or below a scene whose rows
            // outside it are blank, is the blank tile, and the next cell inside it looks its metatile up afresh. The
            // column's iterator then counts the world's rows as a signed word (EmitPaddedEdgeWindow), which a row above
            // the world, read unsigned, is past.
            var cell = builder.CreateLabel("worldpack_edge_cell_in_scene");
            var blankCell = builder.CreateLabel("worldpack_edge_cell_outside_scene");
            var columnCell = blanksRowsPastScene ? builder.CreateLabel("worldpack_edge_column_cell") : cell;
            builder.LoadA(packed.CommitAxis);
            builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
            if (shownOnce is not null)
            {
                builder.JumpAbsolute(0xC2, columnCell);
                shownOnce.EmitJumpIfWordOutside(
                    builder,
                    packed.IteratorLow,
                    packed.IteratorHigh,
                    blankCell);
                builder.JumpAbsolute(cell);
            }
            else
            {
                builder.JumpAbsolute(0xCA, cell);
            }

            if (blanksRowsPastScene)
            {
                builder.Label(columnCell);
                GameBoyWorldPackSm83Helpers.EmitJumpIfWordAtLeast(
                    builder,
                    packed.IteratorLow,
                    packed.IteratorHigh,
                    plan.Pack.Descriptor.HardwareHeight,
                    blankCell);
                builder.JumpAbsolute(cell);
            }

            builder.Label(blankCell);
            builder.XorA();
            builder.StoreA(packed.EdgeReuseReady);
            builder.JumpAbsolute(storeTile);
            builder.Label(cell);
        }

        builder.LoadA(packed.EdgeReuseReady);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, fullLookup);
        EmitTryAdvanceEdgeLookupState(builder, plan, fullLookup);
        builder.CallBanked(GameBoyWorldPackRuntimeEmitter.WorldPackVisualEdgeContinueLabel);
        builder.JumpAbsolute(inspectLookup);

        builder.Label(fullLookup);
        builder.XorA();
        builder.StoreA(packed.EdgeSameMetatile);
        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        builder.JumpAbsolute(0xCA, rowLookup);

        builder.LoadA(packed.CommitWorldEdgeLow);
        builder.LoadEFromA();
        builder.LoadA(packed.CommitWorldEdgeHigh);
        builder.LoadDFromA();
        builder.LoadA(packed.IteratorLow);
        builder.LoadLFromA();
        builder.LoadA(packed.IteratorHigh);
        builder.LoadHFromA();
        builder.JumpAbsolute(lookup);

        builder.Label(rowLookup);
        builder.LoadA(packed.IteratorLow);
        builder.LoadEFromA();
        builder.LoadA(packed.IteratorHigh);
        builder.LoadDFromA();
        builder.LoadA(packed.CommitWorldEdgeLow);
        builder.LoadLFromA();
        builder.LoadA(packed.CommitWorldEdgeHigh);
        builder.LoadHFromA();

        builder.Label(lookup);
        builder.CallBanked(GameBoyWorldPackRuntimeEmitter.WorldPackVisualEdgeLookupLabel);
        builder.Label(inspectLookup);
        builder.Emit(0xF5); // PUSH AF; status inspection must preserve the tile byte.
        builder.LoadAFromB();
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpAbsolute(0xC2, lookupFailed);
        builder.Emit(0xF1); // POP AF
        builder.Label(storeTile);
        builder.StoreA(packed.TileScratch);
        builder.LoadA(packed.DestinationLow);
        builder.LoadLFromA();
        builder.LoadA(packed.DestinationHigh);
        builder.LoadHFromA();
        builder.LoadA(packed.TileScratch);
        builder.StoreHlA();
        builder.IncrementHl();
        builder.LoadAFromL();
        builder.StoreA(packed.DestinationLow);
        builder.LoadAFromH();
        builder.StoreA(packed.DestinationHigh);

        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        var incrementColumnIterator = builder.CreateLabel("worldpack_edge_increment_column_iterator");
        var iteratorIncremented = builder.CreateLabel("worldpack_edge_iterator_incremented");
        builder.JumpAbsolute(0xC2, incrementColumnIterator);
        // A row's cells wrap at the world's extent, except over a scene the screen shows once, whose cells past it the
        // preparation stages blank instead (shownOnce): over worlds that activate, while the active one shows once,
        // worldpack_iterator_advance_in_world steps it as a word (camera_active_world_local_column).
        GameBoyPackedCameraRuntime.SlotMap.RequireEdgeIteration(PackedCameraEdgeIteration.WrapAtWorldExtent, "per-cell edge preparation");
        if (rowsWrapAtActiveWorld)
        {
            EmitAdvanceRowIteratorInActiveWorld(builder, 1);
        }
        else if (shownOnce is not null)
        {
            // The columns of a scene the screen shows once do not count round at its width.
            GameBoyWorldPackSm83Helpers.EmitIncrementWordCounter(
                builder,
                packed.IteratorLow,
                packed.IteratorHigh);
        }
        else
        {
            GameBoyWorldPackSm83Helpers.EmitIncrementIteratorModulo(builder, packed, plan.Pack.Descriptor.HardwareWidth);
        }

        builder.JumpAbsolute(iteratorIncremented);
        builder.Label(incrementColumnIterator);
        if (blanksRowsPastScene)
        {
            // A column's rows do not count round where the rows outside the scene are blank.
            GameBoyWorldPackSm83Helpers.EmitIncrementWordCounter(
                builder,
                packed.IteratorLow,
                packed.IteratorHigh);
        }
        else
        {
            GameBoyWorldPackSm83Helpers.EmitIncrementIteratorModulo(builder, packed, plan.Pack.Descriptor.HardwareHeight);
        }

        builder.Label(iteratorIncremented);

        builder.LoadA(packed.PayloadRemaining);
        builder.SubtractAImmediate(1);
        builder.StoreA(packed.PayloadRemaining);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, loop);
        builder.JumpAbsolute(success);

        builder.Label(lookupFailed);
        builder.Emit(0xF1); // POP AF
        builder.JumpAbsolute(failed);
        builder.Label(validationFailed);
        builder.Label(failed);
        SetSelectedSlotState(GameBoyPackedCameraRuntime.Released);
        EmitEndEdgePreparationBankSession(builder, packed);
        builder.LoadAImmediate(GameBoyPackedCameraRuntime.NoSlot);
        builder.Emit(0xC9); // RET

        builder.Label(success);
        if (rowPadding > 0)
        {
            // A row's lookup read the world's row; the edge lists that follow count the tilemap's.
            builder.LoadA(packed.CommitAxis);
            builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
            builder.JumpAbsolute(0xC2, paddedRowDone);
            builder.LoadA(packed.CommitWorldEdgeLow);
            builder.AddAImmediate(rowPadding);
            builder.StoreA(packed.CommitWorldEdgeLow);
            builder.Label(paddedRowDone);
        }

        if (enablePackedAudioService)
        {
            builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackObserveFrameWrapLabel);
        }

        SetSelectedSlotState(GameBoyPackedCameraRuntime.Resident);
        EmitEndEdgePreparationBankSession(builder, packed);
        builder.LoadA(packed.SelectedSlot);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Emit(0xC9); // RET

        builder.Label(noSlot);
        builder.LoadAImmediate(GameBoyPackedCameraRuntime.NoSlot);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Miss);
        builder.Emit(0xC9); // RET
        EmitSelectedSlotByteHelper(builder, packed, slots, setSlotState, GameBoyPackedCameraRuntime.StateOffset);
        EmitSelectedSlotByteHelper(builder, packed, slots, storeSlotPayloadLength, GameBoyPackedCameraRuntime.PayloadLengthOffset);
        if (blanksRowsPastScene)
        {
            EmitSelectedSlotByteHelper(builder, packed, slots, storeSlotRowHigh, GameBoyPackedCameraRuntime.WorldEdgeHighOffset);
        }

        if (rowsWrapAtActiveWorld)
        {
            EmitIteratorInActiveWorldRoutine(builder, packed);
        }
        }, EdgePreparationBankedGroup);
    }

    // A wrapped column copy reads its second block, the payload minus the first block, from the column's base, and that
    // block has to stay inside the column of a world of `height` rows (#1065). The copy starts at most the slack rows
    // above the world's first, round its last, or at the first in worlds that the screen holds whole. Where the rows
    // outside the scene are blank there is no second block.
    internal static bool ColumnPlaneHoldsColumnEdge(int height, int tallestHeight, bool blanksRowsPastScene)
    {
        var (length, slackRows) = PackedColumn(tallestHeight, rowPadding: 0, blanksRowsPastScene);
        return blanksRowsPastScene || length - (slackRows == 0 ? height : slackRows) <= height;
    }

    // The row copy goes on from the world's first column at its right edge, which a payload that starts past the last
    // start whose payload fits crosses once; that start exists only in a world of at least one payload of columns
    // (#1065).
    private static bool RowPlaneHoldsRowEdge(int hardwareWidth) =>
        hardwareWidth >= GameBoyWorldPackRuntimeEmitter.RowPayloadTiles;

    // Copies a column or row edge from the plane where the plane holds it, and otherwise falls
    // through to the per-cell preparation. The choice per axis is made at compile time.
    // A world that starts at tilemap row `rowPadding` is streamed by cursors that count tilemap rows. A column of a
    // camera that streams no rows then starts above the world: its cells there are the empty tile, and it reads the
    // world's rows from the first (the iterator), PayloadRemaining of them. A row above the world is all empty tiles;
    // one inside it reads the world's row, which success counts in tilemap rows again (#2093). Runs before the plane
    // preparation, which then sees world coordinates only.
    // Where the rows outside the scene are blank (blanksRowsPastScene, #3644), a row's word is signed, and one above the
    // world or past its last row is all empty tiles. A column has no window there: its start, a signed word the request
    // stages above the camera's top row, counts the world's rows from here on, and the plane preparation and the
    // per-cell one blank its cells outside the world.
    private static void EmitPaddedEdgeWindow(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        WorldPackDescriptor descriptor,
        int rowPadding,
        (byte Length, int SlackRows) column,
        bool blanksRowsPastScene,
        string storeSlotPayloadLength,
        string storeSlotRowHigh,
        string success,
        string rowDone)
    {
        var row = builder.CreateLabel("worldpack_padded_row");
        var afterWindow = builder.CreateLabel("worldpack_padded_after_window");
        var inWorldRow = builder.CreateLabel("worldpack_padded_row_in_world");
        var emptyRow = builder.CreateLabel("worldpack_padded_row_empty");

        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        if (blanksRowsPastScene)
        {
            // The column's start, less the padding rows above the world.
            var rowsAbove = rowPadding;
            if (rowsAbove == 0)
            {
                builder.JumpAbsolute(0xC2, afterWindow);
            }
            else
            {
                builder.JumpAbsolute(0xCA, row);
                builder.LoadA(packed.IteratorLow);
                builder.SubtractAImmediate(rowsAbove);
                builder.StoreA(packed.IteratorLow);
                builder.LoadA(packed.IteratorHigh);
                builder.SbcAImmediate(0);
                builder.StoreA(packed.IteratorHigh);
                builder.JumpAbsolute(afterWindow);
            }
        }
        else
        {
            builder.JumpAbsolute(0xCA, row);

            // Column. A camera that streams no rows stands at Y 0 (a Y other than 0 moves it vertically), so a column
            // starts its slack rows above tilemap row 0, above the world: its first rowPadding and slack cells are
            // empty, the world's rows from its first follow, as many as the column and the world hold, and the cells
            // past them are empty too.
            var blank = Math.Min(rowPadding + column.SlackRows, column.Length);
            var world = Math.Min(column.Length - blank, descriptor.HardwareHeight);
            builder.XorA();
            builder.StoreA(packed.IteratorLow);
            builder.LoadAImmediate((byte)world);
            builder.StoreA(packed.PayloadRemaining);
            builder.LoadAImmediate(column.Length);
            builder.LoadCFromA();
            EmitZeroFillStagedPayload(builder, packed, "worldpack_padded_column_fill");
            if (world > 0)
            {
                // The fill left HL past the column's cells: the world's rows go after the blank ones.
                builder.LoadDe(unchecked((ushort)(blank - column.Length)));
                builder.AddHlDe();
                builder.LoadAFromL();
                builder.StoreA(packed.DestinationLow);
                builder.LoadAFromH();
                builder.StoreA(packed.DestinationHigh);
                builder.JumpAbsolute(afterWindow);
            }
            else
            {
                builder.LoadAFromC();
                builder.JumpAbsolute(0xCD, storeSlotPayloadLength);
                builder.JumpAbsolute(success);
            }
        }

        // Row.
        builder.Label(row);
        if (blanksRowsPastScene)
        {
            // A row word above the world, read unsigned, is past it too.
            GameBoyWorldPackSm83Helpers.EmitJumpIfWordAtLeast(
                builder,
                packed.CommitWorldEdgeLow,
                packed.CommitWorldEdgeHigh,
                descriptor.HardwareHeight + rowPadding,
                emptyRow);
        }

        if (rowPadding > 0)
        {
            builder.LoadA(packed.CommitWorldEdgeLow);
            builder.CompareImmediate(rowPadding);
            builder.JumpAbsolute(0xD2, inWorldRow);
        }
        else
        {
            builder.JumpAbsolute(afterWindow);
        }

        builder.Label(emptyRow);
        if (blanksRowsPastScene)
        {
            // A row's slot is known by its word's low byte (GameBoySdkOperationLowerer.EmitValidatePackedSlot): one above
            // the world keeps it, no row near it sharing it.
            builder.XorA();
            builder.JumpAbsolute(0xCD, storeSlotRowHigh);
        }

        builder.LoadAImmediate((byte)GameBoyWorldPackRuntimeEmitter.RowPayloadTiles);
        builder.LoadCFromA();
        EmitZeroFillStagedPayload(builder, packed, "worldpack_padded_row_fill");
        builder.LoadAFromC();
        builder.JumpAbsolute(0xCD, storeSlotPayloadLength);
        builder.JumpAbsolute(rowDone);
        if (rowPadding > 0)
        {
            builder.Label(inWorldRow);
            builder.SubtractAImmediate(rowPadding);
            builder.StoreA(packed.CommitWorldEdgeLow);
        }

        builder.Label(afterWindow);
    }

    // A column outside a scene the screen shows once is the blank tile in every cell it carries.
    private static void EmitBlankColumnOutsideScene(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        byte columnLength,
        GameBoySceneShownOnce shownOnce,
        string storeSlotPayloadLength,
        string success)
    {
        var inside = builder.CreateLabel("worldpack_edge_in_scene");
        var outside = builder.CreateLabel("worldpack_edge_column_outside_scene");
        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        builder.JumpAbsolute(0xCA, inside);
        shownOnce.EmitJumpIfWordOutside(
            builder,
            packed.CommitWorldEdgeLow,
            packed.CommitWorldEdgeHigh,
            outside);
        builder.JumpAbsolute(inside);
        builder.Label(outside);
        builder.Emit(0x0E, columnLength); // LD C,length
        EmitZeroFillStagedPayload(builder, packed, "worldpack_edge_column_outside_scene_fill");
        builder.LoadAFromC();
        builder.JumpAbsolute(0xCD, storeSlotPayloadLength);
        builder.JumpAbsolute(success);
        builder.Label(inside);
    }

    // Zeroes the C staged cells from the slot's payload start, the empty tile; keeps B and C.
    private static void EmitZeroFillStagedPayload(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        string name)
    {
        var loop = builder.CreateLabel(name);
        builder.LoadA(packed.DestinationLow);
        builder.LoadLFromA();
        builder.LoadA(packed.DestinationHigh);
        builder.LoadHFromA();
        builder.LoadAFromC();
        builder.LoadDFromA();
        builder.Label(loop);
        builder.XorA();
        builder.StoreHlA();
        builder.IncrementHl();
        builder.Emit(0x15); // DEC D
        builder.JumpAbsolute(0xC2, loop);
    }

    // Each world's part of the plane (GameBoyPlaneRegion) is copied from by code of its own height and width, chosen
    // by the column the edge lies in (a column) or the row's first column (a row); the columns that pad the worlds
    // apart, the rows below a world's own height and a world that cannot use the plane go to the generic preparation
    // (a single world's cells outside it are a bounds error).
    private static void EmitPlanePreparation(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam ram,
        WorldPackDescriptor descriptor,
        IReadOnlyList<GameBoyPlaneRegion> regions,
        GameBoyBankedLocation placement,
        bool enablePackedAudioService,
        bool rowsWrapAtActiveWorld,
        int rowPadding,
        byte columnLength,
        bool columnWindowed,
        bool blanksRowsPastScene,
        string storeSlotPayloadLength,
        string success,
        string failed)
    {
        var packed = ram.PackedCamera.Required();
        var columnPlaneCopy = regions.Any(region => ColumnPlaneHoldsColumnEdge(region.Columns.Height, descriptor.HardwareHeight, blanksRowsPastScene));
        var rowPlaneCopy = regions.Any(region => RowPlaneHoldsRowEdge(region.Columns.Width));
        if (!columnPlaneCopy && !rowPlaneCopy)
        {
            return;
        }

        var genericPreparation = builder.CreateLabel("worldpack_edge_generic_preparation");
        var rowPlane = builder.CreateLabel("worldpack_row_plane_preparation");
        var columnPlaneBounds = builder.CreateLabel("worldpack_column_plane_bounds");
        var rowPlaneBounds = builder.CreateLabel("worldpack_row_plane_bounds");
        if (rowsWrapAtActiveWorld && regions.Count > 1)
        {
            // The plane serves the active world: before any activation the camera walks the composite, which no one
            // region holds.
            builder.LoadA(ram.WorldActivation.Required().ActiveWorld);
            builder.CompareImmediate(0);
            builder.JumpAbsolute(0xCA, genericPreparation);
        }

        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Column);
        if (columnPlaneCopy)
        {
            builder.JumpAbsolute(0xC2, rowPlaneCopy ? rowPlane : genericPreparation);
            for (var index = 0; index < regions.Count; index++)
            {
                var world = regions[index].Columns;
                var last = index == regions.Count - 1;
                var nextWorld = last ? (regions.Count == 1 ? columnPlaneBounds : genericPreparation) : builder.CreateLabel("worldpack_column_plane_next_world");
                GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(
                    builder,
                    packed.CommitWorldEdgeLow,
                    packed.CommitWorldEdgeHigh,
                    world.OriginX,
                    world.OriginX + world.Width,
                    nextWorld);
                if (!ColumnPlaneHoldsColumnEdge(world.Height, descriptor.HardwareHeight, blanksRowsPastScene))
                {
                    builder.JumpAbsolute(genericPreparation);
                }
                else
                {
                    if (blanksRowsPastScene)
                    {
                        EmitJumpUnlessPlaneHoldsColumn(builder, packed, world, columnLength, genericPreparation);
                    }
                    else
                    {
                        EmitStartRowInWorld(builder, packed, descriptor, world, rowPadding, genericPreparation, columnPlaneBounds);
                    }

                    builder.LoadAImmediate(columnLength);
                    if (!columnWindowed)
                    {
                        builder.StoreA(packed.PayloadRemaining);
                    }

                    builder.JumpAbsolute(0xCD, storeSlotPayloadLength);
                    if (blanksRowsPastScene)
                    {
                        EmitBlankCellsAboveWorld(builder, packed);
                    }

                    EmitColumnPlaneCopy(
                        builder,
                        packed,
                        regions[index],
                        placement,
                        enablePackedAudioService,
                        columnWindowed,
                        blanksRowsPastScene,
                        success);
                }

                if (!last)
                {
                    builder.Label(nextWorld);
                }
            }

            builder.Label(columnPlaneBounds);
            builder.Emit(0x06, (byte)WorldPackRuntimeResult.BoundsError);
            builder.JumpAbsolute(failed);
        }
        else
        {
            builder.JumpAbsolute(0xCA, genericPreparation);
        }

        if (rowPlaneCopy)
        {
            builder.Label(rowPlane);
            for (var index = 0; index < regions.Count; index++)
            {
                var world = regions[index].Columns;
                var last = index == regions.Count - 1;
                var nextWorld = last ? (regions.Count == 1 ? rowPlaneBounds : genericPreparation) : builder.CreateLabel("worldpack_row_plane_next_world");
                GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(
                    builder,
                    packed.CommitWorldEdgeLow,
                    packed.CommitWorldEdgeHigh,
                    0,
                    world.Height,
                    nextWorld);
                // Over worlds that activate the row is the active world's, wherever the iterator last stood.
                // A scene that shows once copies every row from the plane too (zero-filling any cells left of OriginX
                // or past OriginX + Width) so approaching or crossing either edge stays at full plane speed (#3901).
                if (rowsWrapAtActiveWorld)
                {
                    var activation = ram.WorldActivation.Required();
                    GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(
                        builder,
                        activation.OriginTileXLow,
                        activation.OriginTileXHigh,
                        world.OriginX,
                        world.OriginX + 1,
                        nextWorld);
                }

                if (!RowPlaneHoldsRowEdge(world.Width))
                {
                    builder.JumpAbsolute(genericPreparation);
                }
                else
                {
                    if (world.RepeatsHorizontally && !rowsWrapAtActiveWorld)
                    {
                        GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(
                            builder,
                            packed.IteratorLow,
                            packed.IteratorHigh,
                            world.OriginX,
                            world.OriginX + world.Width,
                            nextWorld);
                    }

                    builder.LoadAImmediate((byte)GameBoyWorldPackRuntimeEmitter.RowPayloadTiles);
                    builder.StoreA(packed.PayloadRemaining);
                    builder.JumpAbsolute(0xCD, storeSlotPayloadLength);
                    EmitRowPlaneCopy(
                        builder,
                        hardware,
                        ram,
                        regions[index],
                        placement,
                        enablePackedAudioService,
                        rowsWrapAtActiveWorld,
                        success);
                }

                if (!last)
                {
                    builder.Label(nextWorld);
                }
            }

            if (regions.Count == 1)
            {
                builder.Label(rowPlaneBounds);
                builder.Emit(0x06, (byte)WorldPackRuntimeResult.BoundsError);
                builder.JumpAbsolute(failed);
            }
        }

        builder.Label(genericPreparation);
    }

    // The column request's start row counts round the composite's height (rows are the same in every world, and a
    // column steps back the diagonal slack from the camera's top row), the plane holds each world at its own height.
    // Translates the start row into the world's: a row inside it stays, a row in the slack above counts from its
    // last row, and a row in the padding below it is no cell of the world (the generic preparation shows the
    // padding). A world as tall as the composite has no padding, and a start outside it is a bounds error.
    private static void EmitStartRowInWorld(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        WorldPackDescriptor descriptor,
        GameBoyPackedWorldColumns world,
        int rowPadding,
        string genericPreparation,
        string bounds)
    {
        var low = packed.IteratorLow;
        var high = packed.IteratorHigh;
        var composite = descriptor.HardwareHeight;
        if (rowPadding > 0 || world.Height >= composite)
        {
            GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, low, high, 0, world.Height, bounds);
            return;
        }

        var aboveWorld = builder.CreateLabel("worldpack_column_plane_start_row_outside");
        var inWorld = builder.CreateLabel("worldpack_column_plane_start_row_in_world");
        GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, low, high, 0, world.Height, aboveWorld);
        builder.JumpAbsolute(inWorld);
        builder.Label(aboveWorld);
        GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(
            builder,
            low,
            high,
            composite - GameBoyWorldPackRuntimeEmitter.DiagonalColumnRowSlack,
            composite,
            genericPreparation);
        var shift = composite - world.Height;
        builder.LoadA(low);
        builder.SubtractAImmediate(shift & 0xFF);
        builder.StoreA(low);
        builder.LoadA(high);
        builder.SbcAImmediate(shift >> 8);
        builder.StoreA(high);
        builder.Label(inWorld);
    }

    // Where the rows outside the scene are blank (#3644) the column's start is a signed world row (EmitPaddedEdgeWindow),
    // and the plane serves a column that reaches into the world: the cells it copies from the world's rows, and blank
    // cells above them (EmitBlankCellsAboveWorld) and below them (the copy's second block). A world lower than the
    // payload copies one block from its first row, which holds the rest of a column that starts above it only while
    // that rest is no lower than the world. A column wholly above or below the world takes the generic preparation.
    private static void EmitJumpUnlessPlaneHoldsColumn(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        GameBoyPackedWorldColumns world,
        byte columnLength,
        string genericPreparation)
    {
        var low = packed.IteratorLow;
        var high = packed.IteratorHigh;
        var aboveCells = world.Height >= GameBoyWorldPackRuntimeEmitter.MaximumColumnPayloadTiles
            ? columnLength - 1
            : columnLength - world.Height;
        var below = builder.CreateLabel("worldpack_column_plane_start_not_above");
        var holds = builder.CreateLabel("worldpack_column_plane_holds_column");
        builder.LoadA(high);
        builder.IncrementA();
        builder.JumpRelative(0x20, below); // JR NZ: the start lies in the world's rows or below them
        builder.LoadA(low);
        builder.CompareImmediate(256 - aboveCells);
        builder.JumpAbsolute(0xDA, genericPreparation); // JP C
        builder.JumpRelative(0x18, holds); // JR
        builder.Label(below);
        GameBoyWorldPackSm83Helpers.EmitJumpIfWordAtLeast(builder, low, high, world.Height, genericPreparation);
        builder.Label(holds);
    }

    // A column that starts above the world: its cells there are the blank tile, and the copy takes the rest, PayloadRemaining
    // less those, from the world's first row.
    private static void EmitBlankCellsAboveWorld(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.PackedCameraBlock packed)
    {
        var low = packed.IteratorLow;
        var high = packed.IteratorHigh;
        var inWorld = builder.CreateLabel("worldpack_column_plane_starts_in_world");
        builder.LoadA(high);
        builder.IncrementA();
        builder.JumpAbsolute(0xC2, inWorld); // JP NZ
        builder.LoadA(low);
        builder.Emit(0x2F); // CPL
        builder.IncrementA();
        builder.LoadCFromA();
        builder.LoadA(packed.PayloadRemaining);
        builder.SubtractAFromC();
        builder.StoreA(packed.PayloadRemaining);
        builder.XorA();
        builder.StoreA(low);
        builder.StoreA(high);
        EmitZeroFillStagedPayload(builder, packed, "worldpack_column_plane_blank_above");
        builder.LoadAFromL();
        builder.StoreA(packed.DestinationLow);
        builder.LoadAFromH();
        builder.StoreA(packed.DestinationHigh);
        builder.Label(inWorld);
    }

    // HL = the plane address of the region's column named by the two bytes at columnLow and columnHigh (a map column,
    // counted from the region's world origin).
    private static void EmitPlaneColumnBase(
        IZ80FamilyCodeBuilder builder,
        GameBoyPlaneRegion region,
        GameBoyBankedLocation placement,
        ushort columnLow,
        ushort columnHigh)
    {
        builder.LoadA(columnLow);
        builder.LoadCFromA();
        builder.LoadA(columnHigh);
        builder.LoadBFromA();
        if (region.Columns.OriginX != 0)
        {
            builder.LoadAFromC();
            builder.SubtractAImmediate(region.Columns.OriginX & 0xFF);
            builder.LoadCFromA();
            builder.LoadAFromB();
            builder.SbcAImmediate(region.Columns.OriginX >> 8);
            builder.LoadBFromA();
        }

        GameBoyWorldPackSm83Helpers.EmitMultiplyBcByConstantToHl(builder, region.Columns.Height);
        builder.LoadDe(checked((ushort)(placement.Address + region.Offset)));
        builder.AddHlDe();
    }

    private static void EmitColumnPlaneCopy(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        GameBoyPlaneRegion region,
        GameBoyBankedLocation placement,
        bool enablePackedAudioService,
        bool windowedInWorld,
        bool blanksPastWorld,
        string success)
    {
        var hardwareHeight = region.Columns.Height;
        var noWrap = builder.CreateLabel("worldpack_column_plane_no_wrap");
        var wraps = builder.CreateLabel("worldpack_column_plane_wraps");
        var countsReady = builder.CreateLabel("worldpack_column_plane_counts_ready");
        var noSecondBlock = builder.CreateLabel("worldpack_column_plane_no_second_block");
        var copied = builder.CreateLabel("worldpack_column_plane_copied");
        var maximumPayloadTiles = GameBoyWorldPackRuntimeEmitter.MaximumColumnPayloadTiles;
        var lastNonWrappingStartRow = Math.Max(0, hardwareHeight - maximumPayloadTiles);

        EmitPlaneColumnBase(
            builder,
            region,
            placement,
            packed.CommitWorldEdgeLow,
            packed.CommitWorldEdgeHigh);
        builder.PushHl(); // Column base for the optional wrapped second block.
        builder.LoadA(packed.IteratorLow);
        builder.LoadEFromA();
        builder.LoadA(packed.IteratorHigh);
        builder.LoadDFromA();
        builder.AddHlDe();

        if (enablePackedAudioService)
        {
            builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackObserveFrameWrapLabel);
        }

        if (windowedInWorld)
        {
            // The padded window holds only cells inside the column, so there is no second block.
            builder.JumpAbsolute(noWrap);
        }
        else if (hardwareHeight < maximumPayloadTiles)
        {
            builder.JumpAbsolute(wraps);
        }
        else
        {
            builder.LoadA(packed.IteratorHigh);
            builder.CompareImmediate(lastNonWrappingStartRow >> 8);
            builder.JumpAbsolute(0xDA, noWrap);
            builder.JumpAbsolute(0xC2, wraps);
            builder.LoadA(packed.IteratorLow);
            builder.CompareImmediate(lastNonWrappingStartRow & 0xFF);
            builder.JumpAbsolute(0xDA, noWrap);
            builder.JumpAbsolute(0xCA, noWrap);
        }

        builder.Label(wraps);
        builder.LoadA(packed.IteratorLow);
        builder.LoadCFromA();
        builder.LoadAImmediate(hardwareHeight & 0xFF);
        builder.SubtractAFromC();
        builder.LoadBFromA();
        builder.LoadA(packed.PayloadRemaining);
        builder.SubtractB();
        builder.LoadCFromA();
        builder.JumpAbsolute(countsReady);

        builder.Label(noWrap);
        builder.LoadA(packed.PayloadRemaining);
        builder.LoadBFromA();
        builder.Emit(0x0E, 0);  // LD C,0: no wrapped second block.
        builder.Label(countsReady);
        builder.LoadA(packed.DestinationLow);
        builder.LoadEFromA();
        builder.LoadA(packed.DestinationHigh);
        builder.LoadDFromA();
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackColumnPlaneCopyBlockLabel);

        builder.LoadAFromC();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, noSecondBlock);
        builder.PopHl();
        if (blanksPastWorld)
        {
            // The cells past the world's last row are the blank tile, where the rows outside the scene are (#3644).
            var blank = builder.CreateLabel("worldpack_column_plane_blank_below");
            builder.XorA();
            builder.Label(blank);
            builder.Emit(0x12); // LD (DE),A
            builder.Emit(0x13); // INC DE
            builder.Emit(0x0D); // DEC C
            builder.JumpRelative(0x20, blank); // JR NZ
            builder.JumpAbsolute(copied);
        }
        else
        {
            if (enablePackedAudioService)
            {
                builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackObserveFrameWrapLabel);
            }

            builder.LoadAFromC();
            builder.LoadBFromA();
            builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackColumnPlaneCopyBlockLabel);
            builder.JumpAbsolute(copied);
        }

        builder.Label(noSecondBlock);
        builder.PopHl();
        builder.Label(copied);
        EmitAdvancePlaneIterator(builder, packed, "column", "height", null, hardwareHeight, hardwareHeight);
        builder.XorA();
        builder.StoreA(packed.PayloadRemaining);
        builder.LoadAFromE();
        builder.StoreA(packed.DestinationLow);
        builder.LoadAFromD();
        builder.StoreA(packed.DestinationHigh);
        builder.JumpAbsolute(success);
    }

    private static void EmitRowPlaneCopy(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam ram,
        GameBoyPlaneRegion region,
        GameBoyBankedLocation placement,
        bool enablePackedAudioService,
        bool rowsWrapAtActiveWorld,
        string success)
    {
        var packed = ram.PackedCamera.Required();
        var hardwareWidth = region.Columns.Width;
        var hardwareHeight = region.Columns.Height;
        var repeats = region.Columns.RepeatsHorizontally;
        var payloadTiles = GameBoyWorldPackRuntimeEmitter.RowPayloadTiles;
        var copied = builder.CreateLabel("worldpack_row_plane_copied");
        if (!repeats)
        {
            // A scene that shows once copies from the column plane with blank tiles (0) outside [OriginX, OriginX + Width).
            // Since RowPlaneHoldsRowEdge guarantees hardwareWidth >= payloadTiles, a row crosses at most one edge (#3901).
            GameBoyPackedCameraRuntimeEmitter.EmitWaitForSafeRowPlaneCopy(builder, hardware);
            if (enablePackedAudioService)
            {
                builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackObserveFrameWrapLabel);
            }

            EmitShownOnceRowPlaneCopy(builder, packed, region, placement, hardwareWidth, hardwareHeight, payloadTiles, copied);
        }
        else
        {
            if (rowsWrapAtActiveWorld)
            {
                EmitActiveWorldRowSetup(builder, ram, region, placement, payloadTiles);
            }

            EmitRowPlaneSource(
                builder,
                packed,
                region,
                placement,
                packed.IteratorLow,
                packed.IteratorHigh);

            GameBoyPackedCameraRuntimeEmitter.EmitWaitForSafeRowPlaneCopy(builder, hardware);
            if (enablePackedAudioService)
            {
                builder.JumpAbsolute(0xCD, GameBoyPackedCameraRuntimeEmitter.WorldPackObserveFrameWrapLabel);
            }

            builder.LoadA(packed.DestinationLow);
            builder.LoadEFromA();
            builder.LoadA(packed.DestinationHigh);
            builder.LoadDFromA();
            builder.LoadBc(checked((ushort)hardwareHeight));

            if (rowsWrapAtActiveWorld)
            {
                // A row copies the active world's columns, counting round its edge as many times as it crosses it. The
                // world's cells all lie inside the plane, so no row reaches the map's edge (EmitActiveWorldRowSetup).
                builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyActiveWorldLabel);
            }
            else
            {
                // A row that runs past the map's right edge goes on from its first column: the scene repeats, and a camera
                // left of its origin or past its width shows both ends at once (#3597).
                var lastWholeStart = region.Columns.OriginX + hardwareWidth - payloadTiles;
                var straight = builder.CreateLabel("worldpack_row_plane_straight");
                var toEdge = builder.CreateLabel("worldpack_row_plane_to_edge");
                builder.LoadA(packed.IteratorHigh);
                builder.CompareImmediate(lastWholeStart >> 8);
                builder.JumpAbsolute(0xDA, straight);
                builder.JumpAbsolute(0xC2, toEdge);
                builder.LoadA(packed.IteratorLow);
                builder.CompareImmediate(lastWholeStart & 0xFF);
                builder.JumpAbsolute(0xDA, straight);
                builder.JumpAbsolute(0xCA, straight);

                builder.Label(toEdge);
                builder.LoadA(packed.IteratorLow);
                builder.Emit(0x2F); // CPL
                builder.Emit(0x3C); // INC A: minus the start column
                builder.AddAImmediate((region.Columns.OriginX + hardwareWidth) & 0xFF);
                builder.StoreA(packed.PayloadRemaining);

                // TileScratch = the cells left for the second block, the payload less the cells up to the edge. The edge
                // preparation's own scratch is free here: the plane copy reads no lookup.
                builder.Emit(0x2F); // CPL
                builder.Emit(0x3C); // INC A
                builder.AddAImmediate(payloadTiles);
                builder.StoreA(packed.TileScratch);
                builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyBlockLabel);

                // HL = the row's cell in the region's first column.
                builder.PushDe();
                builder.LoadHl(checked((ushort)(placement.Address + region.Offset)));
                builder.LoadA(packed.CommitWorldEdgeLow);
                builder.LoadEFromA();
                builder.LoadA(packed.CommitWorldEdgeHigh);
                builder.LoadDFromA();
                builder.AddHlDe();
                builder.PopDe();
                builder.LoadA(packed.TileScratch);
                builder.StoreA(packed.PayloadRemaining);
                builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyBlockLabel);
                builder.JumpAbsolute(copied);

                builder.Label(straight);
                builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyBlockLabel);
            }
        }

        builder.Label(copied);
        builder.XorA();
        builder.StoreA(packed.PayloadRemaining);

        if (!repeats)
        {
            // Advance the iterator without wrapping.
            var step = rowsWrapAtActiveWorld ? payloadTiles : RowStepTiles;
            builder.LoadA(packed.IteratorLow);
            builder.AddAImmediate(step);
            builder.StoreA(packed.IteratorLow);
            builder.LoadA(packed.IteratorHigh);
            builder.AdcAImmediate(0);
            builder.StoreA(packed.IteratorHigh);
        }
        else if (rowsWrapAtActiveWorld)
        {
            builder.PushDe();
            EmitAdvanceRowIteratorInActiveWorld(builder, payloadTiles);
            builder.PopDe();
        }
        else
        {
            var world = region.Columns;
            EmitAdvancePlaneIterator(builder, packed, "row", "width", RowStepTiles, world.OriginX + world.Width, world.Width);
        }

        builder.LoadAFromE();
        builder.StoreA(packed.DestinationLow);
        builder.LoadAFromD();
        builder.StoreA(packed.DestinationHigh);
        builder.JumpAbsolute(success);
    }

    // Copies `payloadTiles` cells of a row from a non-repeating world's column plane into Destination, writing blank
    // tiles (0) for columns left of OriginX or at/past OriginX + hardwareWidth. Leaves DE at Destination + payloadTiles
    // and jumps to `copied`. Since RowPlaneHoldsRowEdge guarantees hardwareWidth >= payloadTiles, a row crosses at most
    // one edge (#3901).
    private static void EmitShownOnceRowPlaneCopy(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        GameBoyPlaneRegion region,
        GameBoyBankedLocation placement,
        int hardwareWidth,
        int hardwareHeight,
        int payloadTiles,
        string copied)
    {
        var leftSide = builder.CreateLabel("worldpack_row_plane_once_left");
        var checkRight = builder.CreateLabel("worldpack_row_plane_once_check_right");
        var rightEdge = builder.CreateLabel("worldpack_row_plane_once_right");
        var inside = builder.CreateLabel("worldpack_row_plane_once_inside");
        var allBlank = builder.CreateLabel("worldpack_row_plane_once_all_blank");

        // HL = Iterator - OriginX (signed 16-bit).
        builder.LoadA(packed.IteratorLow);
        if (region.Columns.OriginX != 0)
        {
            builder.SubtractAImmediate(region.Columns.OriginX & 0xFF);
        }

        builder.LoadLFromA();
        builder.LoadA(packed.IteratorHigh);
        if (region.Columns.OriginX != 0)
        {
            builder.SbcAImmediate(region.Columns.OriginX >> 8);
        }

        builder.LoadHFromA();

        // DE = Destination.
        builder.LoadA(packed.DestinationLow);
        builder.LoadEFromA();
        builder.LoadA(packed.DestinationHigh);
        builder.LoadDFromA();

        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpAbsolute(0xC2, leftSide); // JP NZ: rel < 0

        // rel >= 0: compare HL against lastWholeStart = hardwareWidth - payloadTiles.
        var lastWholeStart = hardwareWidth - payloadTiles;
        builder.LoadAFromH();
        builder.CompareImmediate(lastWholeStart >> 8);
        builder.JumpAbsolute(0xDA, inside); // JP C: HL < lastWholeStart
        builder.JumpAbsolute(0xC2, checkRight); // JP NZ: HL > lastWholeStart
        builder.LoadAFromL();
        builder.CompareImmediate(lastWholeStart & 0xFF);
        builder.JumpAbsolute(0xDA, inside); // JP C
        builder.JumpAbsolute(0xCA, inside); // JP Z

        builder.Label(checkRight);
        builder.LoadAFromH();
        builder.CompareImmediate(hardwareWidth >> 8);
        builder.JumpAbsolute(0xDA, rightEdge); // JP C: rel < hardwareWidth
        builder.JumpAbsolute(0xC2, allBlank); // JP NZ: rel >= hardwareWidth
        builder.LoadAFromL();
        builder.CompareImmediate(hardwareWidth & 0xFF);
        builder.JumpAbsolute(0xD2, allBlank); // JP NC: rel >= hardwareWidth

        // Right edge: copy run = hardwareWidth - rel tiles from plane(Iterator, row), then zero-fill after = payloadTiles - run.
        builder.Label(rightEdge);
        builder.LoadAImmediate(hardwareWidth & 0xFF);
        builder.Emit(0x95); // SUB L
        builder.StoreA(packed.PayloadRemaining);
        builder.Emit(0x2F); // CPL
        builder.IncrementA();
        builder.AddAImmediate(payloadTiles);
        builder.StoreA(packed.TileScratch);
        builder.PushDe();
        EmitRowPlaneSource(
            builder,
            packed,
            region,
            placement,
            packed.IteratorLow,
            packed.IteratorHigh);
        builder.PopDe();
        builder.LoadBc(checked((ushort)hardwareHeight));
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyBlockLabel);
        builder.LoadA(packed.TileScratch);
        builder.LoadBFromA();
        EmitZeroFillDeLoop(builder, "worldpack_row_plane_once_right_blank");
        builder.JumpAbsolute(copied);

        // Entirely inside [0, hardwareWidth - payloadTiles]: straight plane copy of payloadTiles cells.
        builder.Label(inside);
        builder.PushDe();
        EmitRowPlaneSource(
            builder,
            packed,
            region,
            placement,
            packed.IteratorLow,
            packed.IteratorHigh);
        builder.PopDe();
        builder.LoadBc(checked((ushort)hardwareHeight));
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyBlockLabel);
        builder.JumpAbsolute(copied);

        // Left side (rel < 0): reaches scene only if H == 0xFF and L + payloadTiles > 0x100.
        builder.Label(leftSide);
        builder.LoadAFromH();
        builder.IncrementA();
        builder.JumpAbsolute(0xC2, allBlank); // JP NZ: rel <= -256
        builder.LoadAFromL();
        builder.AddAImmediate(payloadTiles);
        builder.JumpAbsolute(0xD2, allBlank); // JP NC: rel < -payloadTiles
        builder.JumpAbsolute(0xCA, allBlank); // JP Z: rel == -payloadTiles
        builder.StoreA(packed.PayloadRemaining); // run = payloadTiles + rel
        builder.Emit(0x2F); // CPL
        builder.IncrementA();
        builder.AddAImmediate(payloadTiles);
        builder.LoadBFromA(); // before = payloadTiles - run
        EmitZeroFillDeLoop(builder, "worldpack_row_plane_once_left_blank");
        builder.PushDe();
        builder.LoadHl(checked((ushort)(placement.Address + region.Offset)));
        builder.LoadA(packed.CommitWorldEdgeLow);
        builder.LoadEFromA();
        builder.LoadA(packed.CommitWorldEdgeHigh);
        builder.LoadDFromA();
        builder.AddHlDe();
        builder.PopDe();
        builder.LoadBc(checked((ushort)hardwareHeight));
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackRowPlaneCopyBlockLabel);
        builder.JumpAbsolute(copied);

        // Entirely outside [0, hardwareWidth): zero-fill payloadTiles cells.
        builder.Label(allBlank);
        builder.Emit(0x06, checked((byte)payloadTiles)); // LD B,payloadTiles
        EmitZeroFillDeLoop(builder, "worldpack_row_plane_once_all_blank_loop");
    }

    // Writes B blank tiles (0) to (DE), advancing DE. Changes A and B.
    private static void EmitZeroFillDeLoop(IZ80FamilyCodeBuilder builder, string labelPrefix)
    {
        var loop = builder.CreateLabel(labelPrefix);
        builder.XorA();
        builder.Label(loop);
        builder.Emit(0x12); // LD (DE),A
        builder.Emit(0x13); // INC DE
        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x20, loop); // JR NZ
    }

    // HL = the plane address of the row's cell in the column named by the two bytes at columnLow and columnHigh.
    private static void EmitRowPlaneSource(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        GameBoyPlaneRegion region,
        GameBoyBankedLocation placement,
        ushort columnLow,
        ushort columnHigh)
    {
        EmitPlaneColumnBase(builder, region, placement, columnLow, columnHigh);
        builder.LoadA(packed.CommitWorldEdgeLow);
        builder.LoadEFromA();
        builder.LoadA(packed.CommitWorldEdgeHigh);
        builder.LoadDFromA();
        builder.AddHlDe();
    }

    // Over worlds that activate (#1786) a row's columns count round the active world's (camera_active_world_column_from).
    // Leaves TileScratch = the cells up to and including the world's last column when the row crosses it, else 255, EdgeValidWidth =
    // the cells of a pass over the world (at most 255, more than a row holds), and the plane address of the world's
    // first column in WorldPack.ScratchXLow/High, for the bank-0 copy helper to count round to. The edge preparation's
    // own scratch is free here: the plane copy reads no lookup.
    private static void EmitActiveWorldRowSetup(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam ram,
        GameBoyPlaneRegion region,
        GameBoyBankedLocation placement,
        int payloadTiles)
    {
        var wp = ram.WorldPackState.Required();
        var packed = ram.PackedCamera.Required();
        var activation = ram.WorldActivation.Required();
        var wideWorld = builder.CreateLabel("worldpack_row_world_wide");
        var widthStored = builder.CreateLabel("worldpack_row_world_width_stored");
        var inside = builder.CreateLabel("worldpack_row_world_inside");
        var cellsStored = builder.CreateLabel("worldpack_row_world_cells_stored");

        // HL = the iterator's column from the world's origin counted round its width; DE = the width, or before any
        // activation the map's.
        builder.LoadA(packed.IteratorLow);
        builder.LoadLFromA();
        builder.LoadA(packed.IteratorHigh);
        builder.LoadHFromA();
        builder.LoadA(activation.OriginTileXLow);
        builder.LoadEFromA();
        builder.LoadA(activation.OriginTileXHigh);
        builder.LoadDFromA();
        builder.JumpAbsolute(0xCD, Portable2DGameBoyCamera.ActiveWorldColumnFromLabel); // CALL
        builder.LoadAFromD();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, wideWorld);
        builder.LoadAFromE();
        builder.JumpAbsolute(widthStored);
        builder.Label(wideWorld);
        builder.LoadAImmediate(255);
        builder.Label(widthStored);
        builder.StoreA(packed.EdgeValidWidth);

        // HL = the cells from the iterator to the world's end.
        builder.LoadAFromE();
        builder.Emit(0x95); // SUB L
        builder.LoadLFromA();
        builder.LoadAFromD();
        builder.Emit(0x9C); // SBC A,H
        builder.LoadHFromA();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, inside);
        builder.LoadAFromL();
        builder.CompareImmediate(payloadTiles);
        builder.JumpAbsolute(0xDA, cellsStored); // The row crosses the world's end.
        builder.Label(inside);
        builder.LoadAImmediate(255);
        builder.Label(cellsStored);
        builder.StoreA(packed.TileScratch);

        EmitRowPlaneSource(
            builder,
            packed,
            region,
            placement,
            activation.OriginTileXLow,
            activation.OriginTileXHigh);
        builder.LoadAFromL();
        builder.StoreA(wp.ScratchXLow);
        builder.LoadAFromH();
        builder.StoreA(wp.ScratchXHigh);
    }

    // Copies PayloadRemaining cells of a row from HL, a plane column apart (BC), counting down in memory
    // because the copy holds every register pair.
    private static void EmitRowPlaneBlockCopy(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        string labelPrefix)
    {
        var loop = builder.CreateLabel(labelPrefix);
        builder.Label(loop);
        builder.LoadAFromHl();
        builder.Emit(0x12); // LD (DE),A
        builder.Emit(0x13); // INC DE
        builder.AddHlBc();
        builder.LoadA(packed.PayloadRemaining);
        builder.Emit(0x3D); // DEC A
        builder.StoreA(packed.PayloadRemaining);
        builder.JumpAbsolute(0xC2, loop);
    }

    private static void EmitColumnPlaneBlockCopy(IZ80FamilyCodeBuilder builder, string labelPrefix)
    {
        var loop = builder.CreateLabel(labelPrefix);
        builder.Label(loop);
        builder.LoadAFromHl();
        builder.Emit(0x12); // LD (DE),A
        builder.IncrementHl();
        builder.Emit(0x13); // INC DE
        builder.Emit(0x05); // DEC B
        builder.JumpAbsolute(0xC2, loop);
    }

    private const int RowStepTiles = GameBoyWorldPackRuntimeEmitter.RowPayloadTiles - (2 * GameBoyWorldPackRuntimeEmitter.DiagonalRowColumnSlack);

    // Steps the iterator `step` (the payload still to copy when null), then, at or past `limit`, subtracts `span`
    // to wrap it round the world.
    private static void EmitAdvancePlaneIterator(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        string axis,
        string spanName,
        int? step,
        int limit,
        int span)
    {
        GameBoyPackedCameraRuntime.SlotMap.RequireEdgeIteration(PackedCameraEdgeIteration.WrapAtWorldExtent, $"{axis} plane copy");
        var subtractSpan = builder.CreateLabel($"worldpack_{axis}_plane_iterator_subtract_{spanName}");
        var ready = builder.CreateLabel($"worldpack_{axis}_plane_iterator_ready");
        var iteratorLow = packed.IteratorLow;
        var iteratorHigh = packed.IteratorHigh;
        if (step is { } immediate)
        {
            builder.LoadA(iteratorLow);
            builder.AddAImmediate(immediate);
        }
        else
        {
            builder.LoadA(packed.PayloadRemaining);
            builder.LoadBFromA();
            builder.LoadA(iteratorLow);
            builder.AddAFromB();
        }

        builder.StoreA(iteratorLow);
        builder.LoadA(iteratorHigh);
        builder.AdcAImmediate(0);
        builder.StoreA(iteratorHigh);
        builder.CompareImmediate(limit >> 8);
        builder.JumpAbsolute(0xDA, ready);
        builder.JumpAbsolute(0xC2, subtractSpan);
        builder.LoadA(iteratorLow);
        builder.CompareImmediate(limit & 0xFF);
        builder.JumpAbsolute(0xDA, ready);
        builder.Label(subtractSpan);
        builder.LoadA(iteratorLow);
        builder.SubtractAImmediate(span & 0xFF);
        builder.StoreA(iteratorLow);
        builder.LoadA(iteratorHigh);
        builder.SbcAImmediate(span >> 8);
        builder.StoreA(iteratorHigh);
        builder.Label(ready);
    }

    private const string IteratorInActiveWorldLabel = "worldpack_iterator_in_world";
    private const string AdvanceIteratorInActiveWorldLabel = "worldpack_iterator_advance_in_world";

    // Over worlds that activate (#1786) a row's columns count round the active world's, as the camera's do
    // (camera_active_world_column): the iterator steps `step` columns (worldpack_iterator_advance_in_world). Changes A,
    // DE and HL.
    private static void EmitAdvanceRowIteratorInActiveWorld(IZ80FamilyCodeBuilder builder, int step)
    {
        builder.LoadDe(checked((ushort)step));
        builder.JumpAbsolute(0xCD, AdvanceIteratorInActiveWorldLabel); // CALL
    }

    // worldpack_iterator_in_world: HL = the column DE past the iterator, counted round the active world's
    // (camera_active_world_column), with NZ when it counted round. Keeps BC.
    // worldpack_iterator_advance_in_world steps the iterator DE columns, which never carry it past the world's last,
    // and at the world's end starts it again from its origin, where the lookup the edge reuses no longer holds.
    private static void EmitIteratorInActiveWorldRoutine(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.PackedCameraBlock packed)
    {
        builder.Label(AdvanceIteratorInActiveWorldLabel);
        builder.JumpAbsolute(0xCD, IteratorInActiveWorldLabel); // CALL
        builder.LoadAFromL();
        builder.StoreA(packed.IteratorLow);
        builder.LoadAFromH();
        builder.StoreA(packed.IteratorHigh);
        builder.Emit(0xC8); // RET Z: it did not count round
        builder.XorA();
        builder.StoreA(packed.EdgeReuseReady);
        builder.Emit(0xC9); // RET

        builder.Label(IteratorInActiveWorldLabel);
        builder.LoadA(packed.IteratorLow);
        builder.LoadLFromA();
        builder.LoadA(packed.IteratorHigh);
        builder.LoadHFromA();
        builder.AddHlDe();
        builder.PushHl();
        builder.JumpAbsolute(0xCD, Portable2DGameBoyCamera.ActiveWorldColumnLabel); // CALL
        builder.PopDe();
        builder.LoadAFromL();
        builder.Emit(0xAB); // XOR E
        builder.LoadEFromA();
        builder.LoadAFromH();
        builder.Emit(0xAA); // XOR D
        builder.Emit(0xB3); // OR E
        builder.Emit(0xC9); // RET
    }

    private readonly record struct EdgeAxis(
        string Name, ushort Subcell, ushort Local, ushort ValidExtent, int MetatileSize, ushort? CellStride, int ExpansionDelta);

    private static void EmitTryAdvanceEdgeLookupState(
        IZ80FamilyCodeBuilder builder,
        GameBoyWorldPackRuntimePlan plan,
        string fullLookup)
    {
        var packed = plan.RequireRam().PackedCamera.Required();
        var descriptor = plan.Pack.Descriptor;
        var advanceColumn = builder.CreateLabel("worldpack_edge_advance_column");
        var ready = builder.CreateLabel("worldpack_edge_advance_ready");

        builder.LoadA(packed.CommitAxis);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Row);
        builder.JumpAbsolute(0xC2, advanceColumn);
        EmitAdvanceEdgeAxis(
            builder,
            packed,
            new EdgeAxis(
                "row", packed.EdgeSubcellX, packed.EdgeLocalX, packed.EdgeValidWidth, descriptor.MetatileWidth, null, 1),
            fullLookup,
            ready,
            fallsIntoReady: false);
        builder.Label(advanceColumn);
        EmitAdvanceEdgeAxis(
            builder,
            packed,
            new EdgeAxis(
                "column", packed.EdgeSubcellY, packed.EdgeLocalY, packed.EdgeValidHeight, descriptor.MetatileHeight, packed.EdgeValidWidth, descriptor.MetatileWidth),
            fullLookup,
            ready,
            fallsIntoReady: true);
        builder.Label(ready);
    }

    // The edge's next cell: within its metatile (expansion address stepped) or, past it, the next metatile along the
    // edge, unless the lookup state ran out (full lookup). The last axis's chunk label falls into `ready`.
    private static void EmitAdvanceEdgeAxis(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        EdgeAxis axis,
        string fullLookup,
        string ready,
        bool fallsIntoReady)
    {
        var withinMetatile = builder.CreateLabel($"worldpack_edge_{axis.Name}_within_metatile");
        var withinChunk = builder.CreateLabel($"worldpack_edge_{axis.Name}_within_chunk");
        builder.LoadA(axis.Subcell);
        builder.AddAImmediate(1);
        builder.CompareImmediate(axis.MetatileSize);
        builder.JumpAbsolute(0xDA, withinMetatile);
        builder.XorA();
        builder.StoreA(axis.Subcell);
        builder.LoadA(axis.Local);
        builder.AddAImmediate(1);
        builder.LoadBFromA();
        builder.LoadA(axis.ValidExtent);
        builder.CompareB();
        builder.JumpAbsolute(0xCA, fullLookup);
        builder.LoadAFromB();
        builder.StoreA(axis.Local);
        builder.LoadA(packed.EdgeCellIndex);
        if (axis.CellStride is { } stride)
        {
            builder.LoadBFromA();
            builder.LoadA(stride);
            builder.AddAFromB();
        }
        else
        {
            builder.AddAImmediate(1);
        }

        builder.StoreA(packed.EdgeCellIndex);
        builder.XorA();
        builder.StoreA(packed.EdgeSameMetatile);
        builder.JumpAbsolute(withinChunk);

        builder.Label(withinMetatile);
        builder.StoreA(axis.Subcell);
        builder.LoadAImmediate(1);
        builder.StoreA(packed.EdgeSameMetatile);
        EmitAdvanceEdgeExpansionAddress(builder, packed, axis.ExpansionDelta);
        builder.JumpAbsolute(ready);
        builder.Label(withinChunk);
        if (!fallsIntoReady)
        {
            builder.JumpAbsolute(ready);
        }
    }

    private static void EmitAdvanceEdgeExpansionAddress(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        int delta)
    {
        var done = builder.CreateLabel("worldpack_edge_expansion_advanced");
        var wrapBank = builder.CreateLabel("worldpack_edge_expansion_wrap_bank");
        builder.LoadA(packed.EdgeExpansionAddressLow);
        builder.AddAImmediate(delta);
        builder.StoreA(packed.EdgeExpansionAddressLow);
        builder.LoadA(packed.EdgeExpansionAddressHigh);
        builder.AdcAImmediate(0);
        builder.StoreA(packed.EdgeExpansionAddressHigh);
        builder.CompareImmediate(0x80);
        builder.JumpAbsolute(0xCA, wrapBank);
        builder.JumpAbsolute(done);
        builder.Label(wrapBank);
        builder.LoadA(packed.EdgeExpansionBank);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, done);
        builder.Emit(0x3C); // INC A
        builder.StoreA(packed.EdgeExpansionBank);
        builder.LoadAImmediate(0x40);
        builder.StoreA(packed.EdgeExpansionAddressHigh);
        builder.Label(done);
    }

    private static void EmitEndEdgePreparationBankSession(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.PackedCameraBlock packed)
    {
        builder.XorA();
        builder.StoreA(packed.EdgePreparationBankSession);
    }

    internal static void EmitJumpIfSlotAvailable(IZ80FamilyCodeBuilder builder, ushort metadata, string available)
    {
        builder.LoadA(checked((ushort)(metadata + GameBoyPackedCameraRuntime.StateOffset)));
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Empty);
        builder.JumpAbsolute(0xCA, available);
        builder.CompareImmediate(GameBoyPackedCameraRuntime.Released);
        builder.JumpAbsolute(0xCA, available);
    }

    private static void EmitSelectEdgeSlot(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        RuntimeRamRange payload,
        byte slot)
    {
        builder.LoadAImmediate(slot);
        builder.StoreA(packed.SelectedSlot);
        builder.LoadAImmediate(payload.Start & 0xFF);
        builder.StoreA(packed.DestinationLow);
        builder.LoadAImmediate(payload.Start >> 8);
        builder.StoreA(packed.DestinationHigh);
    }

    // `emit` for the slot that SelectedSlot names, with the address of its metadata, each one left through `done`. Changes A.
    private static void EmitForSelectedSlot(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        int slots,
        Action<ushort> emit,
        Action done)
    {
        var others = Enumerable.Range(1, slots - 1).Select(slot => (Slot: slot, Label: builder.CreateLabel($"worldpack_edge_slot_{slot}"))).ToArray();
        builder.LoadA(packed.SelectedSlot);
        foreach (var (slot, label) in others)
        {
            builder.CompareImmediate(slot);
            builder.JumpAbsolute(0xCA, label);
        }

        emit(packed.Slot0);
        foreach (var (slot, label) in others)
        {
            done();
            builder.Label(label);
            emit(GameBoyPackedCameraRuntime.SlotMetadata(packed, slot));
        }
    }

    private static void EmitWriteSelectedSlotMetadata(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.PackedCameraBlock packed, int slots)
    {
        var slotMap = GameBoyPackedCameraRuntime.SlotMap;
        var fields = slotMap.InSlotOrder(
            PackedCameraSlotSchema.DescriptorFields.Where(field => field != PackedCameraSlotField.PayloadLength)).ToArray();
        var firstOffset = slotMap.OffsetOf(fields[0]);
        var copy = builder.CreateLabel("worldpack_edge_write_metadata_copy");
        EmitForSelectedSlot(
            builder,
            packed,
            slots,
            metadata => builder.LoadHl(checked((ushort)(metadata + firstOffset))),
            () => builder.JumpAbsolute(copy));
        builder.Label(copy);
        var offset = firstOffset;
        foreach (var field in fields)
        {
            var fieldOffset = slotMap.OffsetOf(field);
            while (offset < fieldOffset)
            {
                builder.IncrementHl();
                offset++;
            }

            builder.LoadA(GameBoyPackedCameraRuntime.StagingAddress(packed, field));
            builder.StoreAToHlIncrement();
            offset++;
        }
    }

    // Local helper inside EmitEdgePreparationRuntime: stores A at the selected slot's `offset`, preserving all other registers.
    private static void EmitSelectedSlotByteHelper(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.PackedCameraBlock packed,
        int slots,
        string label,
        int offset)
    {
        builder.Label(label);
        builder.PushAf();
        EmitForSelectedSlot(
            builder,
            packed,
            slots,
            metadata =>
            {
                builder.PopAf();
                builder.StoreA(checked((ushort)(metadata + offset)));
            },
            builder.Return);
        builder.Return();
    }
}
