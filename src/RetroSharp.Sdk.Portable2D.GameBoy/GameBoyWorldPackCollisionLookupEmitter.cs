namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal static class GameBoyWorldPackCollisionLookupEmitter
{
    public static void EmitCollisionRuntime(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        GameBoyWorldPackRuntimePlan plan,
        GameBoyPayloadLocation layout,
        string profileBytes,
        GameBoyWorldPackDecoderLabels decoders,
        bool enableStagedCamera,
        bool readsCollisionRows)
    {
        var ram = plan.RequireRam();
        var wp = ram.WorldPackState.Required();
        var query = ram.CollisionQuery.Required();
        var validation = ram.WorldPackValidation.Required();
        var lookupBounds = builder.CreateLabel("worldpack_collision_lookup_bounds");
        var lookupReturnStatus = builder.CreateLabel("worldpack_collision_lookup_return_status");
        var lookupMalformed = builder.CreateLabel("worldpack_collision_lookup_malformed");
        var cellMiss = builder.CreateLabel("worldpack_collision_cell_miss");
        var checkCache1 = builder.CreateLabel("worldpack_collision_check_cache_1");
        var cache0 = builder.CreateLabel("worldpack_collision_cache_0");
        var cache1 = builder.CreateLabel("worldpack_collision_cache_1");
        var selectSlot = builder.CreateLabel("worldpack_collision_select_slot");
        var selectSlot0 = builder.CreateLabel("worldpack_collision_select_slot_0");
        var selectSlot1 = builder.CreateLabel("worldpack_collision_select_slot_1");
        var rawDirect = builder.CreateLabel("worldpack_collision_raw_direct");
        var rleDecode = builder.CreateLabel("worldpack_collision_rle_decode");
        var rleDecoded = builder.CreateLabel("worldpack_collision_rle_decoded");
        var publishSlot1 = builder.CreateLabel("worldpack_collision_publish_slot_1");
        var idReady = builder.CreateLabel("worldpack_collision_id_ready");
        var descriptor = plan.Pack.Descriptor;
        var hasRleCollisionPlane = plan.Pack.Chunks.Any(
            chunk => chunk.Directory.CollisionCodec == WorldPackCodec.ElementRle);

        GameBoyWorldPackDecoderEmitter.EmitPlaneDecodeEntry(
            builder,
            GameBoyWorldPackRuntimeEmitter.WorldPackCollisionDecodeLabel,
            plan,
            planeOffset: 1,
            plan.Layout.CollisionSlots,
            decoders.Raw,
            decoders.Rle,
            enableStagedCamera);

        if (layout.FlagPlane is { } collisionPlanePlacement)
        {
            EmitCompiledCollisionLookup(builder, hardware, validation, plan.CollisionRegions, collisionPlanePlacement);
            if (readsCollisionRows)
            {
                // Only a program that walks the rows of a box of cells (world_box_walk) calls it.
                EmitCompiledCollisionAddress(builder, plan.CollisionRegions, collisionPlanePlacement);
            }
        }

        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel);
        builder.LoadA(wp.CellValid);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, cellMiss);
        GameBoyWorldPackSm83Helpers.EmitJumpIfRegisterDoesNotMatch(builder, 'E', wp.CellXLow, cellMiss);
        GameBoyWorldPackSm83Helpers.EmitJumpIfRegisterDoesNotMatch(builder, 'D', wp.CellXHigh, cellMiss);
        GameBoyWorldPackSm83Helpers.EmitJumpIfRegisterDoesNotMatch(builder, 'L', wp.CellYLow, cellMiss);
        GameBoyWorldPackSm83Helpers.EmitJumpIfRegisterDoesNotMatch(builder, 'H', wp.CellYHigh, cellMiss);
        builder.LoadA(wp.CellResult);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Emit(0xC9);

        builder.Label(cellMiss);
        if (plan.Layout.CollisionMemoTable is { } collisionMemoTable)
        {
            GameBoyWorldPackSm83Helpers.EmitJumpIfRegisterWordAtOrAbove(builder, 'D', 'E', descriptor.HardwareWidth, lookupBounds);
            GameBoyWorldPackSm83Helpers.EmitJumpIfRegisterWordAtOrAbove(builder, 'H', 'L', descriptor.HardwareHeight, lookupBounds);
            EmitTryCollisionMemoTableLookup(builder, wp, collisionMemoTable, profileBytes);
            builder.LoadAFromE();
            builder.StoreA(query.QueryXLow);
            builder.LoadAFromD();
            builder.StoreA(query.QueryXHigh);
            builder.LoadAFromL();
            builder.StoreA(query.QueryYLow);
            builder.LoadAFromH();
            builder.StoreA(query.QueryYHigh);
        }
        else
        {
            GameBoyWorldPackSm83Helpers.EmitStoreLookupCoordinates(builder, wp);
            GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.ScratchXLow, query.QueryXLow);
            GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.ScratchXHigh, query.QueryXHigh);
            GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.ScratchYLow, query.QueryYLow);
            GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.ScratchYHigh, query.QueryYHigh);
            GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, wp.ScratchXLow, wp.ScratchXHigh, 0, descriptor.HardwareWidth, lookupBounds);
            GameBoyWorldPackSm83Helpers.EmitJumpIfWordOutside(builder, wp.ScratchYLow, wp.ScratchYHigh, 0, descriptor.HardwareHeight, lookupBounds);
        }

        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.LoadAFromB();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, lookupReturnStatus);

        if (plan.Layout.CollisionMemoTable is not null)
        {
            EmitPrepareFastCollisionLookupState(builder, wp, query, descriptor);
        }
        else
        {
            GameBoyWorldPackSm83Helpers.EmitPrepareLookupState(
                builder,
                plan,
                enableStagedCamera,
                guardLookupState: false);
        }
        GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.ScratchXLow, wp.PendingChunkLow);
        GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.ScratchXHigh, wp.PendingChunkHigh);

        builder.LoadA(wp.Cache0Valid);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, checkCache1);
        GameBoyWorldPackSm83Helpers.EmitJumpIfBytesDiffer(
            builder,
            wp.Cache0ChunkLow,
            wp.PendingChunkLow,
            checkCache1);
        GameBoyWorldPackSm83Helpers.EmitJumpIfBytesDiffer(
            builder,
            wp.Cache0ChunkHigh,
            wp.PendingChunkHigh,
            checkCache1);
        builder.JumpAbsolute(cache0);

        builder.Label(checkCache1);
        builder.LoadA(wp.Cache1Valid);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, selectSlot);
        GameBoyWorldPackSm83Helpers.EmitJumpIfBytesDiffer(
            builder,
            wp.Cache1ChunkLow,
            wp.PendingChunkLow,
            selectSlot);
        GameBoyWorldPackSm83Helpers.EmitJumpIfBytesDiffer(
            builder,
            wp.Cache1ChunkHigh,
            wp.PendingChunkHigh,
            selectSlot);
        builder.JumpAbsolute(cache1);

        builder.Label(selectSlot);
        builder.LoadA(wp.Cache0Valid);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, selectSlot0);
        builder.LoadA(wp.Cache1Valid);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, selectSlot1);
        builder.LoadA(wp.ReplacementNext);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, selectSlot0);
        builder.JumpAbsolute(selectSlot1);

        builder.Label(selectSlot0);
        builder.XorA();
        builder.StoreA(query.SelectedSlot);
        builder.JumpAbsolute(rawDirect);
        builder.Label(selectSlot1);
        builder.LoadAImmediate(1);
        builder.StoreA(query.SelectedSlot);

        builder.Label(rawDirect);
        builder.JumpAbsolute(0xCD, GameBoyWorldPackRuntimeEmitter.WorldPackLoadCollisionPlaneLabel);
        builder.LoadA(wp.ScratchPacketCount);
        builder.CompareImmediate((byte)WorldPackCodec.Raw);
        var loadRaw = builder.CreateLabel("worldpack_collision_load_raw");
        builder.JumpAbsolute(0xCA, loadRaw);
        builder.CompareImmediate((byte)WorldPackCodec.ElementRle);
        builder.JumpAbsolute(0xCA, rleDecode);
        builder.JumpAbsolute(lookupMalformed);

        builder.Label(loadRaw);
        if (plan.Layout.CollisionMemoTable is not null)
        {
            GameBoyWorldPackSm83Helpers.EmitIncrementWordCounter(
                builder,
                wp.DecodeCountLow,
                wp.DecodeCountHigh);
            EmitInvalidateSelectedCollisionSlot(builder, wp, query);
            EmitLoadSelectedCollisionSlotDestination(builder, query, plan.Layout.CollisionSlots);
            GameBoyWorldPackDecoderEmitter.EmitSetValidationOnly(builder, wp, validationOnly: false);
            builder.JumpAbsolute(0xCD, decoders.Raw);
            builder.LoadAFromB();
            builder.CompareImmediate(0);
            builder.JumpAbsolute(0xC2, lookupReturnStatus);
            builder.JumpAbsolute(rleDecoded);
        }
        else
        {
            EmitLoadRawCollisionId(builder, hardware, wp, descriptor, layout, lookupMalformed, enableStagedCamera);
            builder.JumpAbsolute(idReady);
        }

        builder.Label(rleDecode);
        GameBoyWorldPackSm83Helpers.EmitIncrementWordCounter(
            builder,
            wp.DecodeCountLow,
            wp.DecodeCountHigh);
        EmitInvalidateSelectedCollisionSlot(builder, wp, query);
        EmitLoadSelectedCollisionSlotDestination(builder, query, plan.Layout.CollisionSlots);
        GameBoyWorldPackDecoderEmitter.EmitSetValidationOnly(builder, wp, validationOnly: false);
        builder.JumpAbsolute(0xCD, decoders.Rle);
        builder.LoadAFromB();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, lookupReturnStatus);

        builder.Label(rleDecoded);
        builder.LoadA(query.SelectedSlot);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xCA, publishSlot1);
        builder.LoadAImmediate(1);
        builder.StoreA(wp.Cache0Valid);
        GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.PendingChunkLow, wp.Cache0ChunkLow);
        GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.PendingChunkHigh, wp.Cache0ChunkHigh);
        builder.LoadAImmediate(1);
        builder.StoreA(wp.ReplacementNext);
        builder.JumpAbsolute(cache0);

        builder.Label(publishSlot1);
        builder.LoadAImmediate(1);
        builder.StoreA(wp.Cache1Valid);
        GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.PendingChunkLow, wp.Cache1ChunkLow);
        GameBoyWorldPackSm83Helpers.CopyByte(builder, wp.PendingChunkHigh, wp.Cache1ChunkHigh);
        builder.XorA();
        builder.StoreA(wp.ReplacementNext);
        builder.JumpAbsolute(cache1);

        builder.Label(cache0);
        builder.XorA();
        builder.StoreA(query.SelectedSlot);
        EmitLoadSelectedCollisionId(builder, wp, query, descriptor, plan.Layout.CollisionSlots);
        builder.JumpAbsolute(idReady);
        builder.Label(cache1);
        builder.LoadAImmediate(1);
        builder.StoreA(query.SelectedSlot);
        EmitLoadSelectedCollisionId(builder, wp, query, descriptor, plan.Layout.CollisionSlots);

        builder.Label(idReady);
        builder.LoadA(wp.ScratchXLow);
        builder.LoadCFromA();
        if (descriptor.CollisionIdBytes == 2)
        {
            builder.LoadA(wp.ScratchXHigh);
            builder.LoadBFromA();
        }
        else
        {
            builder.Emit(0x06, 0x00); // LD B,0
        }

        GameBoyWorldPackSm83Helpers.EmitJumpIfIdOutsideRange(builder, descriptor.CollisionIdBytes, descriptor.CollisionProfileCount, lookupMalformed);
        EmitCollisionProfileLookupFromScratchId(builder, plan, profileBytes);
        builder.StoreA(wp.CellResult);
        if (plan.Layout.CollisionMemoTable is { } collisionMemoTableForPublish)
        {
            EmitPublishCollisionMemoTable(builder, wp, query, collisionMemoTableForPublish);
        }

        EmitPublishExactCollisionCellAndReturnSuccess(builder, wp, query);
        builder.Label(lookupBounds);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.BoundsError);
        builder.Emit(0xC9);
        builder.Label(lookupReturnStatus);
        builder.LoadAImmediate(0);
        builder.Emit(0xC9);
        builder.Label(lookupMalformed);
        builder.LoadAImmediate(0);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Malformed);
        builder.Emit(0xC9);

        GameBoyWorldPackDecoderEmitter.EmitRawDecoder(
            builder,
            hardware,
            wp,
            descriptor.CollisionIdBytes,
            descriptor.CollisionProfileCount,
            decoders.Raw,
            decoders.ReadSourceByte,
            decoders.Success,
            decoders.Malformed,
            layout.UsesBankedPayload,
            enableStagedCamera);
        if (hasRleCollisionPlane)
        {
            GameBoyWorldPackDecoderEmitter.EmitRleDecoder(
                builder,
                hardware,
                ram,
                descriptor.CollisionIdBytes,
                descriptor.CollisionProfileCount,
                decoders.Rle,
                decoders.ReadSourceByte,
                decoders.Success,
                decoders.Malformed,
                layout.UsesBankedPayload,
                enableStagedCamera);
        }
        else
        {
            builder.Label(decoders.Rle);
            builder.JumpAbsolute(decoders.Malformed);
        }
        GameBoyWorldPackDecoderEmitter.EmitReadSourceByte(builder, hardware, wp, decoders.ReadSourceByte, layout.UsesBankedPayload, enableStagedCamera);
        GameBoyWorldPackDecoderEmitter.EmitDecodeReturns(builder, hardware, wp, decoders.Success, decoders.Malformed, layout.UsesBankedPayload, enableStagedCamera);
    }

    // A = the flags of the packed world's cell at column DE and row HL, read from the compiled plane: from the part of
    // the world whose columns hold DE (GameBoyPlaneRegion), 0 with a bounds error past every world's columns
    // or rows.
    public static void EmitCompiledCollisionLookup(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackValidationBlock validation,
        IReadOnlyList<GameBoyPlaneRegion> regions,
        GameBoyBankedLocation placement)
    {
        var bounds = builder.CreateLabel("worldpack_compiled_collision_bounds");
        var read = builder.CreateLabel("worldpack_compiled_collision_read");
        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionLookupLabel);
        builder.LoadA(validation.ValidationState);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xC2, GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel);
        for (var index = 0; index < regions.Count; index++)
        {
            var last = index == regions.Count - 1;
            var nextWorld = last ? bounds : builder.CreateLabel("worldpack_compiled_collision_next_world");
            EmitRegionCellAddress(builder, regions[index], placement, nextWorld, bounds);
            if (!last)
            {
                builder.JumpAbsolute(read);
                builder.Label(nextWorld);
            }
        }

        builder.Label(read);
        GameBoyPackedCameraRuntimeEmitter.EmitWaitIfInVBlank(builder, hardware);
        builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank);
        builder.PushAf();
        builder.LoadAImmediate(placement.Bank);
        hardware.EmitSelectRomBankFromA(builder);
        builder.LoadAFromHl();
        builder.LoadCFromA();
        builder.PopAf();
        hardware.EmitSelectRomBankFromA(builder);
        builder.LoadAFromC();
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success, 0xC9);

        builder.Label(bounds);
        builder.XorA();
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.BoundsError, 0xC9);
    }

    // DE = a column and HL = a row of the packed world: when the region's columns hold DE, HL = the address of the
    // cell in the compiled plane; else a jump to nextWorld. A row past the region's rows, or a column in the padding
    // before its origin, jumps to bounds. Clobbers A, BC and DE.
    private static void EmitRegionCellAddress(
        IZ80FamilyCodeBuilder builder,
        GameBoyPlaneRegion region,
        GameBoyBankedLocation placement,
        string nextWorld,
        string bounds)
    {
        var (world, offset) = (region.Columns, region.Offset);
        GameBoyWorldPackSm83Helpers.EmitJumpIfRegisterWordAtOrAbove(builder, 'D', 'E', world.OriginX + world.Width, nextWorld);
        GameBoyWorldPackSm83Helpers.EmitJumpIfRegisterWordAtOrAbove(builder, 'H', 'L', world.Height, bounds);

        if (world.OriginX == 0)
        {
            builder.PushHl();
            builder.LoadAFromE();
            builder.LoadCFromA();
            builder.LoadAFromD();
            builder.LoadBFromA();
        }
        else
        {
            // BC = the column in the world; a column before its origin pads the worlds apart.
            builder.LoadAFromE();
            builder.SubtractAImmediate(world.OriginX & 0xFF);
            builder.LoadCFromA();
            builder.LoadAFromD();
            builder.Emit(0xDE, (byte)(world.OriginX >> 8)); // SBC A,origin high
            builder.LoadBFromA();
            builder.JumpAbsolute(0xDA, bounds); // JP C,bounds
            builder.PushHl();
        }

        GameBoyWorldPackSm83Helpers.EmitMultiplyBcByConstantToHl(builder, world.Height);
        builder.Emit(0xD1); // POP DE: hardware Y
        builder.AddHlDe();
        builder.LoadDe(checked((ushort)(placement.Address + offset)));
        builder.AddHlDe();
    }

    // DE = a column and HL = a row of the packed world: HL = the address of the cell in the compiled plane and BC =
    // the bytes from a cell to the one a column on in its row, the height of its region, with carry clear; carry set
    // past every world's columns or rows. The walk of a box of cells (world_box_walk, #3703, #3757) reads its rows
    // in place from it, in the plane's bank and while the pack is validated, as the lookup reads a cell.
    public static void EmitCompiledCollisionAddress(
        IZ80FamilyCodeBuilder builder,
        IReadOnlyList<GameBoyPlaneRegion> regions,
        GameBoyBankedLocation placement)
    {
        var bounds = builder.CreateLabel("worldpack_compiled_collision_address_bounds");
        builder.Label(GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionAddressLabel);
        for (var index = 0; index < regions.Count; index++)
        {
            var nextWorld = index == regions.Count - 1 ? bounds : builder.CreateLabel("worldpack_compiled_collision_address_next_world");
            EmitRegionCellAddress(builder, regions[index], placement, nextWorld, bounds);
            builder.LoadBc(checked((ushort)regions[index].Columns.Height));
            builder.Emit(0xB7, 0xC9); // OR A; RET: carry clear
            if (index != regions.Count - 1)
            {
                builder.Label(nextWorld);
            }
        }

        builder.Label(bounds);
        builder.Emit(0x37, 0xC9); // SCF; RET
    }

    public static void EmitPrepareFastCollisionLookupState(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        Portable2DGameBoyRam.CollisionQueryBlock query,
        WorldPackDescriptor descriptor)
    {
        // SupportsCollisionMemoTable guarantees 2x2 metatiles, 8x8 chunks,
        // twenty chunk columns, one-byte IDs, and the four-cell clipped tail.
        builder.LoadA(query.QueryYLow);
        builder.AndImmediate(0x01);
        builder.AddAFromA();
        builder.LoadBFromA();
        builder.LoadA(query.QueryXLow);
        builder.AndImmediate(0x01);
        builder.AddAFromB();
        builder.StoreA(wp.ScratchSubcellIndex);
        builder.XorA();
        builder.StoreA(wp.ScratchSubcellIndexHigh);

        builder.LoadA(query.QueryXLow);
        builder.LoadEFromA();
        builder.LoadA(query.QueryXHigh);
        builder.LoadDFromA();
        for (var shift = 0; shift < 4; shift++)
        {
            GameBoyWorldPackSm83Helpers.EmitShiftRightDe(builder);
        }

        builder.LoadAFromE();
        builder.StoreA(wp.ScratchSourceBank); // Reduced-path alias: chunk X, not a ROM bank.

        builder.LoadA(query.QueryYLow);
        for (var shift = 0; shift < 4; shift++)
        {
            builder.ShiftRightLogicalA();
        }

        builder.AddAFromA();
        builder.AddAFromA();
        builder.LoadBFromA();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AddAFromB();
        builder.LoadBFromA();
        builder.LoadA(wp.ScratchSourceBank);
        builder.AddAFromB();
        builder.StoreA(wp.ScratchXLow);
        builder.XorA();
        builder.StoreA(wp.ScratchXHigh);

        builder.LoadA(query.QueryYLow);
        builder.ShiftRightLogicalA();
        builder.AndImmediate(0x07);
        builder.StoreA(wp.ScratchStoredRemaining); // Reduced-path alias: local metatile Y.
        builder.LoadA(query.QueryXLow);
        builder.ShiftRightLogicalA();
        builder.AndImmediate(0x07);
        builder.StoreA(wp.ScratchYHigh); // Reduced-path alias: local metatile X.

        var clippedWidth = builder.CreateLabel("worldpack_fast_collision_clipped_width");
        var cellReady = builder.CreateLabel("worldpack_fast_collision_cell_ready");
        builder.LoadA(wp.ScratchSourceBank);
        builder.CompareImmediate(descriptor.ChunkColumns - 1);
        builder.JumpAbsolute(0xCA, clippedWidth);
        builder.LoadA(wp.ScratchStoredRemaining);
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.JumpAbsolute(cellReady);
        builder.Label(clippedWidth);
        builder.LoadA(wp.ScratchStoredRemaining);
        builder.AddAFromA();
        builder.AddAFromA();
        builder.Label(cellReady);
        builder.LoadBFromA();
        builder.LoadA(wp.ScratchYHigh);
        builder.AddAFromB();
        builder.StoreA(wp.ScratchCellIndex);
    }

    public static void EmitTryCollisionMemoTableLookup(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        RuntimeRamRange memoTable,
        string profileBytes)
    {
        var miss = builder.CreateLabel("worldpack_collision_memo_table_miss");
        // Most platformer probes revisit a nearby cell. Keep that path in registers;
        // only a miss needs to materialize the decoder's query and exact-cell state.
        builder.Emit(0xD5, 0xE5, 0x7B); // PUSH DE; PUSH HL; LD A,E
        builder.AndImmediate(0xFE);
        builder.LoadCFromA();
        builder.LoadAFromL();
        builder.AndImmediate(0xFE);
        builder.AddAFromA();
        builder.Emit(0x82); // ADD A,D
        builder.OrImmediate(0x80);
        builder.LoadBFromA();
        builder.LoadAFromL();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AndImmediate(0x38);
        builder.LoadEFromA();
        builder.Emit(0x79); // LD A,C
        builder.ShiftRightLogicalA();
        builder.AndImmediate(0x07);
        builder.Emit(0x83); // ADD A,E
        builder.LoadEFromA();
        builder.AddAFromA();
        builder.Emit(0x83); // ADD A,E
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(memoTable.Start);
        builder.AddHlDe();
        builder.LoadAFromHl();
        builder.Emit(0xB9); // CP C
        builder.JumpAbsolute(0xC2, miss);
        builder.IncrementHl();
        builder.LoadAFromHl();
        builder.CompareB();
        builder.JumpAbsolute(0xC2, miss);
        builder.IncrementHl();
        builder.LoadAFromHl();
        builder.Emit(0x4F); // LD C,A
        builder.LoadA(wp.MemoHitCount);
        builder.Emit(0x3C); // INC A
        builder.StoreA(wp.MemoHitCount);
        builder.Emit(0xE1, 0xD1); // POP HL; POP DE: original hardware cell
        builder.LoadAFromL();
        builder.AndImmediate(1);
        builder.AddAFromA();
        builder.LoadBFromA();
        builder.LoadAFromE();
        builder.AndImmediate(1);
        builder.AddAFromB();
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadAFromC(); // Cached metatile profile, not one subcell's flags.
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        builder.Emit(0x29, 0x29); // ADD HL,HL twice
        builder.AddHlDe();
        builder.LoadDe(profileBytes);
        builder.AddHlDe();
        builder.LoadAFromHl();
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success, 0xC9);
        builder.Label(miss);
        builder.Emit(0xE1, 0xD1); // POP HL; POP DE
    }

    public static void EmitPublishExactCollisionCellAndReturnSuccess(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        Portable2DGameBoyRam.CollisionQueryBlock query)
    {
        GameBoyWorldPackSm83Helpers.CopyByte(builder, query.QueryXLow, wp.CellXLow);
        GameBoyWorldPackSm83Helpers.CopyByte(builder, query.QueryXHigh, wp.CellXHigh);
        GameBoyWorldPackSm83Helpers.CopyByte(builder, query.QueryYLow, wp.CellYLow);
        GameBoyWorldPackSm83Helpers.CopyByte(builder, query.QueryYHigh, wp.CellYHigh);
        builder.LoadAImmediate(1);
        builder.StoreA(wp.CellValid);
        builder.LoadA(wp.CellResult);
        builder.Emit(0x06, (byte)WorldPackRuntimeResult.Success);
        builder.Emit(0xC9);
    }

    public static void EmitPublishCollisionMemoTable(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        Portable2DGameBoyRam.CollisionQueryBlock query,
        RuntimeRamRange memoTable)
    {
        EmitLoadCollisionMemoTablePointer(builder, query, memoTable);
        builder.LoadA(query.QueryXLow);
        builder.AndImmediate(0xFE);
        builder.StoreHlA();
        builder.IncrementHl();
        EmitLoadCollisionMemoHighTag(builder, query);
        builder.StoreHlA();
        builder.IncrementHl();
        builder.LoadA(wp.ScratchXLow);
        builder.StoreHlA();
    }

    public static void EmitLoadCollisionMemoTablePointer(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.CollisionQueryBlock query,
        RuntimeRamRange memoTable)
    {
        builder.LoadA(query.QueryYLow);
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AndImmediate(0x38);
        builder.LoadBFromA();
        builder.LoadA(query.QueryXLow);
        builder.ShiftRightLogicalA();
        builder.AndImmediate(0x07);
        builder.AddAFromB();
        builder.LoadBFromA();
        builder.AddAFromA();
        builder.AddAFromB();
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(memoTable.Start);
        builder.AddHlDe();
    }

    public static void EmitLoadCollisionMemoHighTag(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.CollisionQueryBlock query)
    {
        builder.LoadA(query.QueryYLow);
        builder.AndImmediate(0xFE);
        builder.AddAFromA();
        builder.LoadBFromA();
        builder.LoadA(query.QueryXHigh);
        builder.AddAFromB();
        builder.OrImmediate(0x80);
    }

    public static void EmitLoadSelectedCollisionSlotDestination(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.CollisionQueryBlock query,
        IReadOnlyList<RuntimeRamRange> slots)
    {
        var slot1 = builder.CreateLabel("worldpack_collision_destination_slot_1");
        var ready = builder.CreateLabel("worldpack_collision_destination_ready");
        builder.LoadA(query.SelectedSlot);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xCA, slot1);
        builder.LoadDe(slots[0].Start);
        builder.JumpAbsolute(ready);
        builder.Label(slot1);
        builder.LoadDe(slots[1].Start);
        builder.Label(ready);
    }

    public static void EmitInvalidateSelectedCollisionSlot(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        Portable2DGameBoyRam.CollisionQueryBlock query)
    {
        var slot1 = builder.CreateLabel("worldpack_collision_invalidate_slot_1");
        var ready = builder.CreateLabel("worldpack_collision_invalidate_ready");
        builder.LoadA(query.SelectedSlot);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xCA, slot1);
        builder.XorA();
        builder.StoreA(wp.Cache0Valid);
        builder.JumpAbsolute(ready);
        builder.Label(slot1);
        builder.XorA();
        builder.StoreA(wp.Cache1Valid);
        builder.Label(ready);
    }

    public static void EmitLoadSelectedCollisionId(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        Portable2DGameBoyRam.CollisionQueryBlock query,
        WorldPackDescriptor descriptor,
        IReadOnlyList<RuntimeRamRange> slots)
    {
        var slot1 = builder.CreateLabel("worldpack_collision_id_slot_1");
        var ready = builder.CreateLabel("worldpack_collision_id_slot_ready");
        builder.LoadA(wp.ScratchCellIndex);
        if (descriptor.CollisionIdBytes == 2)
        {
            builder.AddAFromA();
        }

        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadA(query.SelectedSlot);
        builder.CompareImmediate(1);
        builder.JumpAbsolute(0xCA, slot1);
        builder.LoadHl(slots[0].Start);
        builder.JumpAbsolute(ready);
        builder.Label(slot1);
        builder.LoadHl(slots[1].Start);
        builder.Label(ready);
        builder.AddHlDe();
        builder.LoadAFromHl();
        builder.StoreA(wp.ScratchXLow);
        if (descriptor.CollisionIdBytes == 2)
        {
            builder.IncrementHl();
            builder.LoadAFromHl();
            builder.StoreA(wp.ScratchXHigh);
        }
        else
        {
            builder.XorA();
            builder.StoreA(wp.ScratchXHigh);
        }
    }

    public static void EmitLoadRawCollisionId(
        IZ80FamilyCodeBuilder builder,
        IGameBoyHardwarePrimitives hardware,
        Portable2DGameBoyRam.WorldPackStateBlock wp,
        WorldPackDescriptor descriptor,
        GameBoyPayloadLocation layout,
        string malformed,
        bool enableStagedCamera)
    {
        GameBoyWorldPackDecoderEmitter.EmitBeginDecode(builder, hardware, wp, layout.UsesBankedPayload, enableStagedCamera);
        builder.LoadA(wp.ScratchCellIndex);
        if (descriptor.CollisionIdBytes == 2)
        {
            builder.AddAFromA();
        }

        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        if (layout.UsesBankedPayload)
        {
            GameBoyWorldPackDecoderEmitter.EmitAdvanceSourceBankIfNeeded(builder, hardware, wp, enableStagedCamera);
        }

        builder.LoadAFromHl();
        builder.StoreA(wp.ScratchXLow);
        if (descriptor.CollisionIdBytes == 2)
        {
            builder.IncrementHl();
            if (layout.UsesBankedPayload)
            {
                GameBoyWorldPackDecoderEmitter.EmitAdvanceSourceBankIfNeeded(builder, hardware, wp, enableStagedCamera);
            }

            builder.LoadAFromHl();
            builder.StoreA(wp.ScratchXHigh);
        }
        else
        {
            builder.XorA();
            builder.StoreA(wp.ScratchXHigh);
        }

        GameBoyWorldPackDecoderEmitter.EmitValidateSafeStagedId(
            builder,
            wp,
            descriptor.CollisionIdBytes,
            descriptor.CollisionProfileCount,
            malformed);
        if (layout.UsesBankedPayload)
        {
            builder.PopAf();
            hardware.EmitSelectRomBankFromA(builder, enableStagedCamera);
        }
    }

    public static void EmitCollisionProfileLookupFromScratchId(
        IZ80FamilyCodeBuilder builder,
        GameBoyWorldPackRuntimePlan plan,
        string profileBytes)
    {
        var wp = plan.RequireRam().WorldPackState.Required();
        var descriptor = plan.Pack.Descriptor;
        builder.LoadA(wp.ScratchXLow);
        builder.LoadCFromA();
        if (descriptor.CollisionIdBytes == 2)
        {
            builder.LoadA(wp.ScratchXHigh);
            builder.LoadBFromA();
        }
        else
        {
            builder.Emit(0x06, 0x00); // LD B,0
        }

        builder.LoadHl(0);
        var metatileCells = WorldPackRuntimeGeometry.MetatileCellsOf(descriptor);
        for (var index = 0; index < metatileCells; index++)
        {
            builder.AddHlBc();
        }

        builder.LoadDe(profileBytes);
        builder.AddHlDe();
        builder.LoadA(wp.ScratchSubcellIndex);
        builder.LoadEFromA();
        builder.LoadA(wp.ScratchSubcellIndexHigh);
        builder.LoadDFromA();
        builder.AddHlDe();
        builder.LoadAFromHl();
    }
}
