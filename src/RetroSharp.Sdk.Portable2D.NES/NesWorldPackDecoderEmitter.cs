namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.CompilerModel;

using RetroSharp.NES.Lowering;

internal sealed class NesWorldPackDecoderEmitter(Portable2DNesRam.WorldPackRam worldPack)
{
    private Portable2DNesRam.WorldPackBlock Wp => worldPack.State.Required();

    private Portable2DNesRam.WorldPackTablesBlock Tables => worldPack.Tables.Required();

    public void EmitReadByte(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesR6PagedPlacement? placement,
        bool usesSeparateTables = false)
    {
        var pointerLow = NesLoweringMemory.Runtime.IndexScratch;
        var pointerHigh = NesLoweringMemory.Runtime.ExpressionScratch;
        var inBounds = builder.CreateLabel("worldpack_read_in_bounds");
        var boundsError = builder.CreateLabel("worldpack_read_bounds_error");

        builder.Label(NesWorldPackRuntimeEmitter.WorldPackReadByteLabel);
        if (placement is not null)
        {
            builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
            builder.PushA();
            for (var index = 0; index < 4; index++)
            {
                builder.LoadAAbsolute((ushort)(Wp.SourceOffset0 + index));
                builder.PushA();
            }
        }

        new NesWorldPackPrgHelpers(worldPack).EmitOffsetBoundsCheck(builder, plan.Pack.Descriptor.PackLength, inBounds, boundsError);

        builder.Label(inBounds);
        if (placement is not null)
        {
            builder.LoadAAbsolute(Wp.SourceOffset1);
            for (var shift = 0; shift < 5; shift++)
            {
                builder.ShiftRightA();
            }
            builder.TransferAToX();
            builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.R6BankTableLabel);
            hardware.EmitMmc3SelectR6FromA();
            new NesWorldPackPrgHelpers(worldPack).RestoreSourceOffsetFromStack(builder);

            builder.LoadAAbsolute(Wp.SourceOffset0);
            builder.StoreAZeroPage(pointerLow);
            builder.LoadAAbsolute(Wp.SourceOffset1);
            builder.AndImmediate(0x1F);
            builder.OrImmediate(0x80);
            builder.StoreAZeroPage(pointerHigh);
        }
        else
        {
            builder.ClearCarry();
            builder.LoadAImmediateLabelLowByte(hardware.InlinePackLabel);
            builder.AddAbsolute(Wp.SourceOffset0);
            builder.StoreAZeroPage(pointerLow);
            builder.LoadAImmediateLabelHighByte(hardware.InlinePackLabel);
            builder.AddAbsolute(Wp.SourceOffset1);
            builder.StoreAZeroPage(pointerHigh);
        }

        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(pointerLow);
        builder.StoreAAbsolute(Wp.ReadValue);
        if (placement is not null)
        {
            builder.PullA();
            hardware.EmitMmc3SelectR6FromA();
        }
        builder.LoadAAbsolute(Wp.ReadValue);
        builder.ClearCarry();
        builder.Return();

        builder.Label(boundsError);
        if (placement is not null)
        {
            new NesWorldPackPrgHelpers(worldPack).RestoreSourceOffsetFromStack(builder);
            builder.PullA();
            hardware.EmitMmc3SelectR6FromA();
        }
        builder.LoadAImmediate(0);
        builder.SetCarry();
        builder.Return();

        // In multi-scene packed builds, R6BankTableLabel is defined at RAM ActivePackBanks and populated on activation.
        if (placement is not null && !usesSeparateTables)
        {
            builder.Label(NesWorldPackRuntimeEmitter.R6BankTableLabel);
            builder.Emit(placement.Segments.Select(segment => checked((byte)segment.PhysicalBank)).ToArray());
        }
    }

    // Reads the byte at the source offset and advances it; carry set when the offset is out of the pack.
    public void EmitReadAdvance(INesCodeBuilder builder)
    {
        builder.Label(NesWorldPackRuntimeEmitter.ReadAdvanceLabel);
        builder.CallSubroutine(NesWorldPackRuntimeEmitter.WorldPackReadByteLabel);
        var readAdvanceDone = builder.CreateLabel("worldpack_read_advance_done");
        builder.BranchRelative(0xB0, readAdvanceDone);
        builder.StoreAAbsolute(Wp.ReadValue);
        new NesWorldPackPrgHelpers(worldPack).EmitIncrementSourceOffset(builder, readAdvanceDone);
        builder.Label(readAdvanceDone);
        builder.LoadAAbsolute(Wp.ReadValue);
        builder.Return();
    }

    public void EmitFastPlaneDescriptorReader(INesCodeBuilder builder)
    {
        var visual = builder.CreateLabel("worldpack_fast_descriptor_visual");
        var baseReady = builder.CreateLabel("worldpack_fast_descriptor_base_ready");

        builder.Label(NesWorldPackRuntimeEmitter.FastLoadPlaneDescriptorLabel);
        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        for (var shift = 0; shift < 6; shift++)
        {
            builder.ShiftRightA();
        }
        builder.StoreAAbsolute(Wp.MathResultHigh);

        builder.LoadAAbsolute(Wp.PlaneKind);
        builder.JumpIf(0xF0, visual);
        NesWorldPackPrgHelpers.EmitLoadPointer(builder, NesWorldPackRuntimeEmitter.FastCollisionPlaneDescriptorsLabel, Wp.MathResultLow, Wp.MathResultHigh);
        builder.JumpAbsolute(baseReady);
        builder.Label(visual);
        NesWorldPackPrgHelpers.EmitLoadPointer(builder, NesWorldPackRuntimeEmitter.FastVisualPlaneDescriptorsLabel, Wp.MathResultLow, Wp.MathResultHigh);
        builder.Label(baseReady);

        builder.LoadYImmediate(0);
        for (var index = 0; index < NesWorldPackRuntimeEmitter.FastPlaneDescriptorBytesPerChunk; index++)
        {
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.StoreAAbsoluteY(Wp.PlaneOffset0);
            if (index < NesWorldPackRuntimeEmitter.FastPlaneDescriptorBytesPerChunk - 1)
            {
                builder.IncrementY();
            }
        }
        builder.Return();
    }
}
