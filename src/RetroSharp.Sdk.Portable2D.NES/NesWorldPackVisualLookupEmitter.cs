namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

internal sealed class NesWorldPackVisualLookupEmitter(Portable2DNesRam.WorldPackRam worldPack)
{
    private Portable2DNesRam.WorldPackBlock Wp => worldPack.State.Required();

    private Portable2DNesRam.WorldPackTablesBlock Tables => worldPack.Tables.Required();

    public void EmitVisualLookup(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesR6PagedPlacement? placement,
        bool optimizeBankedRawAccess,
        string coordinates,
        string fastCoordinates)
    {
        var visualContinue = builder.CreateLabel("worldpack_visual_lookup_continue");
        var visualValidated = builder.CreateLabel("worldpack_visual_lookup_validated");
        var visualIdReady = builder.CreateLabel("worldpack_visual_id_ready");
        var malformed = builder.CreateLabel("worldpack_visual_lookup_malformed");
        var descriptor = plan.Pack.Descriptor;
        var useFastCoordinates = plan.UsesFastLookup;
        var useDirectRawVisualRead = placement is not null && NesWorldPackRuntimeEmitter.SupportsDirectRawVisualRead(plan);

        builder.Label(NesWorldPackRuntimeEmitter.WorldPackVisualLookupLabel);
        builder.CallSubroutine(useFastCoordinates ? fastCoordinates : coordinates);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.BranchRelative(0xF0, visualContinue);
        builder.Return();
        builder.Label(visualContinue);
        builder.CallSubroutine(NesWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpIf(0xF0, visualValidated);
        builder.Return();
        builder.Label(visualValidated);
        if (useDirectRawVisualRead)
        {
            EmitDirectRawVisualRead(builder, hardware, plan, optimizeBankedRawAccess, visualIdReady);
        }
        else
        {
            if (useFastCoordinates)
            {
                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Wp.PlaneKind);
                builder.CallSubroutine(NesWorldPackRuntimeEmitter.FastLoadPlaneDescriptorLabel);
                NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.PlaneOffset0, Wp.SourceOffset0, count: 4);
            }
            else
            {
                new NesWorldPackPrgHelpers(worldPack).EmitLoadChunkTableValue(builder, NesWorldPackRuntimeEmitter.VisualPlaneOffset0Label, Wp.SourceOffset0);
                new NesWorldPackPrgHelpers(worldPack).EmitLoadChunkTableValue(builder, NesWorldPackRuntimeEmitter.VisualPlaneOffset1Label, Wp.SourceOffset1);
                new NesWorldPackPrgHelpers(worldPack).EmitLoadChunkTableValue(builder, NesWorldPackRuntimeEmitter.VisualPlaneOffset2Label, Wp.SourceOffset2);
                new NesWorldPackPrgHelpers(worldPack).EmitLoadChunkTableValue(builder, NesWorldPackRuntimeEmitter.VisualPlaneOffset3Label, Wp.SourceOffset3);
            }
            builder.LoadAAbsolute(Wp.CellIndex);
            if (descriptor.VisualIdBytes == 2)
            {
                builder.ShiftLeftA();
            }

            builder.StoreAAbsolute(Wp.MathResultLow);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Wp.MathResultHigh);
            builder.ClearCarry();
            builder.LoadAAbsolute(Wp.SourceOffset0);
            builder.AddAbsolute(Wp.MathResultLow);
            builder.StoreAAbsolute(Wp.SourceOffset0);
            builder.LoadAAbsolute(Wp.SourceOffset1);
            builder.AddAbsolute(Wp.MathResultHigh);
            builder.StoreAAbsolute(Wp.SourceOffset1);
            builder.LoadAAbsolute(Wp.SourceOffset2);
            builder.AddImmediate(0);
            builder.StoreAAbsolute(Wp.SourceOffset2);
            builder.LoadAAbsolute(Wp.SourceOffset3);
            builder.AddImmediate(0);
            builder.StoreAAbsolute(Wp.SourceOffset3);
            builder.CallSubroutine(NesWorldPackRuntimeEmitter.ReadAdvanceLabel);
            builder.JumpIf(0xB0, malformed);
            builder.StoreAAbsolute(Wp.IdLow);
            if (descriptor.VisualIdBytes == 2)
            {
                builder.CallSubroutine(NesWorldPackRuntimeEmitter.ReadAdvanceLabel);
                builder.JumpIf(0xB0, malformed);
                builder.StoreAAbsolute(Wp.IdHigh);
            }
            else
            {
                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Wp.IdHigh);
            }

            builder.JumpAbsolute(visualIdReady);
        }

        builder.Label(visualIdReady);
        if (useFastCoordinates)
        {
            EmitLoadFastTargetExpansion(builder);
        }
        else
        {
            EmitLoadFixedTargetExpansion(
                builder,
                WorldPackRuntimeGeometry.MetatileCellsOf(descriptor));
        }
        worldPack.Frames.EmitOverrideTargetExpansion(plan.Animations, Wp);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();

        builder.Label(malformed);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Malformed);
        builder.Return();
    }

    private void EmitDirectRawVisualRead(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        bool useBankedCellCache,
        string idReady)
    {
        var cacheMiss = builder.CreateLabel("worldpack_fast_visual_cell_cache_miss");
        var bankReady = builder.CreateLabel("worldpack_fast_visual_bank_ready");
        var addressReady = builder.CreateLabel("worldpack_fast_visual_address_ready");
        var bankRestored = builder.CreateLabel("worldpack_fast_visual_bank_restored");

        if (useBankedCellCache)
        {
            EmitBankedRawVisualCellCacheLookup(builder, plan, cacheMiss, idReady);
            builder.Label(cacheMiss);
        }

        builder.LoadAAbsolute(Wp.CellIndex);
        if (plan.Pack.Descriptor.VisualIdBytes == 2)
        {
            builder.ShiftLeftA();
            builder.StoreAAbsolute(Wp.MathResultLow);
            builder.LoadAImmediate(0);
            builder.AddImmediate(0);
            builder.StoreAAbsolute(Wp.MathResultHigh);
        }
        else
        {
            builder.StoreAAbsolute(Wp.MathResultLow);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Wp.MathResultHigh);
        }

        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastVisualSegmentLabel);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.R6BankTableLabel);
        builder.StoreAAbsolute(Wp.Codec);
        builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
        builder.CompareAbsolute(Wp.Codec);
        builder.JumpIf(0xF0, bankReady);
        builder.PushA();
        builder.LoadAAbsolute(Wp.Codec);
        hardware.EmitMmc3SelectR6FromA();
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(Wp.PlaneKind);
        builder.JumpAbsolute(addressReady);
        builder.Label(bankReady);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.PlaneKind);
        builder.Label(addressReady);

        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastVisualAddressLowLabel);
        builder.ClearCarry();
        builder.AddAbsolute(Wp.MathResultLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastVisualAddressHighLabel);
        builder.AddAbsolute(Wp.MathResultHigh);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(Wp.IdLow);
        if (plan.Pack.Descriptor.VisualIdBytes == 2)
        {
            builder.IncrementY();
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.StoreAAbsolute(Wp.IdHigh);
        }
        else
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Wp.IdHigh);
        }

        builder.LoadAAbsolute(Wp.PlaneKind);
        builder.JumpIf(0xF0, bankRestored);
        builder.PullA();
        hardware.EmitMmc3SelectR6FromA();
        builder.Label(bankRestored);
        if (useBankedCellCache)
        {
            EmitBankedRawVisualCellCacheStore(builder, plan);
        }
        builder.JumpAbsolute(idReady);
    }

    private void EmitBankedRawVisualCellCacheLookup(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        string miss,
        string hit)
    {
        var cache = BankedRawVisualCellCache(plan);
        EmitBankedRawVisualCellCacheIndex(builder);
        builder.LoadAAbsoluteX(cache.ChunkTag);
        builder.JumpIf(0xF0, miss);
        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAAbsolute(Wp.ReadValue);
        builder.LoadAAbsoluteX(cache.ChunkTag);
        builder.CompareAbsolute(Wp.ReadValue);
        builder.JumpIf(0xD0, miss);
        builder.LoadAAbsoluteX(cache.Id);
        builder.StoreAAbsolute(Wp.IdLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.IdHigh);
        builder.JumpAbsolute(hit);
    }

    private void EmitBankedRawVisualCellCacheStore(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan)
    {
        var cache = BankedRawVisualCellCache(plan);
        EmitBankedRawVisualCellCacheIndex(builder);
        builder.LoadAAbsolute(Wp.IdLow);
        builder.StoreAAbsoluteX(cache.Id);
        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAAbsoluteX(cache.ChunkTag);
    }

    private void EmitBankedRawVisualCellCacheIndex(INesCodeBuilder builder)
    {
        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.XorAbsolute(Wp.ChunkIndexLow);
        builder.XorAbsolute(Wp.CellIndex);
        builder.AndImmediate(0x3F);
        builder.TransferAToX();
    }

    private static BankedRawVisualCellCacheLayout BankedRawVisualCellCache(NesWorldPackRuntimePlan plan)
    {
        if (plan.Layout.VisualSlots[0].Length < 64 ||
            plan.Layout.VisualSlots[1].Length < 64)
        {
            throw new InternalCompilerError("NES banked raw visual cell caching requires two 64-byte visual staging slots.");
        }

        return new BankedRawVisualCellCacheLayout(
            plan.Layout.VisualSlots[0].Start,
            plan.Layout.VisualSlots[1].Start);
    }

    private readonly record struct BankedRawVisualCellCacheLayout(ushort Id, ushort ChunkTag);

    private void EmitLoadFixedTargetExpansion(INesCodeBuilder builder, int metatileCells)
    {
        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.IdLow, Wp.MathResultLow, count: 2);
        if ((metatileCells & (metatileCells - 1)) == 0)
        {
            for (var factor = 1; factor < metatileCells; factor <<= 1)
            {
                builder.ClearCarry();
                builder.LoadAAbsolute(Wp.MathResultLow);
                builder.AddAbsolute(Wp.MathResultLow);
                builder.StoreAAbsolute(Wp.MathResultLow);
                builder.LoadAAbsolute(Wp.MathResultHigh);
                builder.AddAbsolute(Wp.MathResultHigh);
                builder.StoreAAbsolute(Wp.MathResultHigh);
            }
        }
        else
        {
            NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.IdLow, Wp.MathCountLow, count: 2);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Wp.MathResultLow);
            builder.StoreAAbsolute(Wp.MathResultHigh);
            new NesWorldPackPrgHelpers(worldPack).EmitAddConstantForCount(builder, metatileCells);
        }

        builder.ClearCarry();
        builder.LoadAAbsolute(Wp.MathResultLow);
        builder.AddAbsolute(Wp.SubcellIndexLow);
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Wp.MathResultHigh);
        builder.AddAbsolute(Wp.SubcellIndexHigh);
        builder.StoreAAbsolute(Wp.MathResultHigh);
        builder.ClearCarry();
        builder.LoadAAbsolute(Wp.MathResultLow);
        builder.AddAbsolute(Wp.MathResultLow);
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Wp.MathResultHigh);
        builder.AddAbsolute(Wp.MathResultHigh);
        builder.StoreAAbsolute(Wp.MathResultHigh);

        NesWorldPackPrgHelpers.EmitLoadPointer(builder, NesWorldPackRuntimeEmitter.TargetExpansionsLabel, Wp.MathResultLow, Wp.MathResultHigh);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(Wp.ResultTile);
        builder.LoadYImmediate(1);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(Wp.ResultMetadata);
    }

    private void EmitLoadFastTargetExpansion(INesCodeBuilder builder)
    {
        builder.LoadAAbsolute(Wp.IdLow);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Wp.IdLow);
        for (var shift = 0; shift < 5; shift++)
        {
            builder.ShiftRightA();
        }
        builder.StoreAAbsolute(Wp.MathResultHigh);
        builder.LoadAAbsolute(Wp.SubcellIndexLow);
        builder.ShiftLeftA();
        builder.StoreAAbsolute(Wp.MathCountLow);
        builder.ClearCarry();
        builder.LoadAAbsolute(Wp.MathResultLow);
        builder.AddAbsolute(Wp.MathCountLow);
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Wp.MathResultHigh);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Wp.MathResultHigh);
        NesWorldPackPrgHelpers.EmitLoadPointer(builder, NesWorldPackRuntimeEmitter.TargetExpansionsLabel, Wp.MathResultLow, Wp.MathResultHigh);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(Wp.ResultTile);
        builder.LoadYImmediate(1);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(Wp.ResultMetadata);
    }
}
