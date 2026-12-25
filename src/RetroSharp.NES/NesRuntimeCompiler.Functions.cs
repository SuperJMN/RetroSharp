using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.NES.Lowering;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private bool TryEmitResourceDeclarationCall(FunctionCall call)
    {
        if (!program.Functions.TryGetValue(call.Name, out var function)
            || !SdkResourceDeclarationResolver.TryResolve(function, out _, program.ResourceDeclarations))
        {
            return false;
        }

        if (extensionContext is not null)
        {
            foreach (var extension in machineExtensions.Extensions)
            {
                if (extension.TryEmitResourceDeclarationCall(call, extensionContext))
                {
                    return true;
                }
            }
        }

        return true;
    }

    // vblank_cell_write (#3346): the cell at the column, wrapping in its row, and the row of name table 0, dropped past
    // its last, shows the tile from the next frame boundary, through the hardware queue, the machine's own tile.
    private void EmitCellWrite(FunctionCall call)
    {
        if (!program.CellWrites.WritesCells)
        {
            throw new InternalCompilerError("A NES vblank_cell_write was not found before emission.");
        }

        NesCellWriteQueue.EmitStackCellCall(codeBuilder, expressionEmitter, call, NesCellWriteQueue.CellLabel);
    }

    private const string SpriteEntrySetLabel = "nes_sprite_entry_set";

    // sprite_entry_set(index, x, y, tile, attrs) (#3346, #4823): evaluates operands left-to-right, pushing the first
    // four onto the stack and passing attrs in A to the resident routine.
    private void EmitSpriteEntrySet(FunctionCall call)
    {
        if (!program.WritesSpriteEntries)
        {
            throw new InternalCompilerError("A NES sprite_entry_set call was not found before emission.");
        }

        var args = call.Parameters.ToList();
        LoadByteArgument(args[0]);
        PushTemporaryA();
        LoadByteArgument(args[1]);
        PushTemporaryA();
        LoadByteArgument(args[2]);
        PushTemporaryA();
        LoadByteArgument(args[3]);
        PushTemporaryA();
        LoadByteArgument(args[4]);
        builder.CallSubroutine(SpriteEntrySetLabel);
        PopTemporaryA();
        PopTemporaryA();
        PopTemporaryA();
        PopTemporaryA();
    }

    // Resident sprite_entry_set routine: stack holds index ($0107,X), x ($0106,X), y ($0105,X), tile ($0104,X) above
    // the JSR return address and pushed attrs ($0101,X). Writes (y, tile, attrs, x) to $0200 + index * 4; drops index >= 64.
    internal void EmitSpriteEntrySetRoutine()
    {
        if (!program.WritesSpriteEntries)
        {
            return;
        }

        var skip = builder.CreateLabel("nes_sprite_entry_set_skip");
        builder.Label(SpriteEntrySetLabel);
        builder.PushA();
        builder.TransferStackPointerToX();
        builder.LoadAAbsoluteX(0x0107);
        builder.CompareImmediate(64);
        builder.BranchRelative(0xB0, skip); // BCS: index >= 64
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.TransferAToY();
        builder.LoadAAbsoluteX(0x0105);
        builder.StoreAAbsoluteY(NesRuntimeMemoryLayout.Sprite.OamShadow);
        builder.LoadAAbsoluteX(0x0104);
        builder.StoreAAbsoluteY(checked((ushort)(NesRuntimeMemoryLayout.Sprite.OamShadow + 1)));
        builder.LoadAAbsoluteX(0x0101);
        builder.StoreAAbsoluteY(checked((ushort)(NesRuntimeMemoryLayout.Sprite.OamShadow + 2)));
        builder.LoadAAbsoluteX(0x0106);
        builder.StoreAAbsoluteY(checked((ushort)(NesRuntimeMemoryLayout.Sprite.OamShadow + 3)));
        builder.Label(skip);
        builder.PullA();
        builder.Return();
    }

    // Target-owned hardware work for vblank_scroll_set(u8 x, u8 y) on the NES (#3346, #4818): evaluates x then y,
    // wraps y modulo 240 so PPUSCROLL never scrolls into the attribute table, stores the shown scroll shadow (with
    // nametable 0 and active PPUCTRL base), and waits for VBlank to write PPUSCROLL when the program never waits.
    private void EmitVBlankScrollSet(FunctionCall call)
    {
        if (frameScheduler.UsesFrameSignal && !frameScheduler.PublishesVBlankScroll)
        {
            throw new InternalCompilerError("A NES vblank_scroll_set call was not found before emission.");
        }

        var args = call.Parameters.ToArray();
        LoadByteArgument(args[0]);
        PushTemporaryA();
        LoadByteArgument(args[1]);
        var yInRange = builder.CreateLabel("nes_vblank_scroll_y_ok");
        builder.CompareImmediate(240);
        builder.BranchRelative(0x90, yInRange); // BCC: y < 240
        builder.SubtractImmediate(240);         // C is already 1 from CMP
        builder.Label(yInRange);
        builder.StoreAAbsolute(NesRuntimeMemoryLayout.VBlankScroll.Y);
        PopTemporaryA();
        builder.StoreAAbsolute(NesRuntimeMemoryLayout.VBlankScroll.X);
        builder.LoadAImmediate(sdkOperationLowerer.PpuControlBase);
        builder.StoreAAbsolute(NesRuntimeMemoryLayout.VBlankScroll.Control);
        if (!frameScheduler.UsesFrameSignal)
        {
            frameScheduler.EmitAwaitVerticalBlank();
            NesFixedRuntimeEmitter.EmitWriteShownScroll(builder, ScrollSplit);
        }
    }

    // Target-owned hardware work for vblank_palette_write(u8 entry, u8 color) on the NES (#3346, #4825): evaluates the
    // entry then the color, and calls the palette write routine with A = entry, Y = color.
    private void EmitVBlankPaletteWrite(FunctionCall call)
    {
        var args = call.Parameters.ToArray();
        LoadByteArgument(args[0]);
        PushTemporaryA();
        LoadByteArgument(args[1]);
        builder.TransferAToY();
        PopTemporaryA();
        sdkOperationLowerer.EmitPaletteWriteCall();
    }

    // anything else, outside every scope, where no other local ever shares their bytes (#1433). A slot holds a scalar
    // or an enum (SharedBodies).
    private void DeclareSharedBodyParameterSlots()
    {
        var placement = program.SharedBodyPlan.PreferExtendedParameters ? StoragePlacement.Extended : StoragePlacement.Scalar;
        foreach (var body in program.SharedBodyPlan.Bodies)
        {
            foreach (var (slot, type) in body.Variables)
            {
                DeclarePinnedVariable(slot, type, StorageOrigin.Variable, placement);
            }
        }
    }

    private const string SharedBodyPlacementUnitPrefix = "program:shared:";

    /// <summary>The <see cref="NesPrgPlacementUnit"/> name emitted for shared body <paramref name="name"/> in code-banked builds.</summary>
    internal static string SharedBodyPlacementUnitName(string name) => $"{SharedBodyPlacementUnitPrefix}{name}";

    /// <summary>
    /// Emits, once each, the bodies the program shares (<see cref="NesVideoProgram.SharedBodyPlan"/>), which every
    /// call of them enters with its value parameters in their slots. When <paramref name="bankedInR6"/> is
    /// <see langword="true"/>, each body is emitted in its own <see cref="NesPrgResidence.ProgramR6"/> placement unit
    /// so shared bodies live in switchable R6 banks without consuming fixed PRG or pinned R7; otherwise they stay in
    /// the caller's resident/fixed section.
    /// </summary>
    internal void EmitSharedBodies(bool bankedInR6)
    {
        foreach (var body in program.SharedBodyPlan.Bodies)
        {
            var name = body.Name;
            var label = SdkSubroutineBody.Label(name);

            // Every call of the body is emitted by now (SharedBodyPlan.Bodies), so its locals go above the bytes live
            // at each of them and overlap none of a caller's (#1433).
            localStorage.BeginDetachedBody(name);
            using var unit = bankedInR6
                ? builder.EnterPlacementUnit(
                    SharedBodyPlacementUnitName(name),
                    NesPrgResidence.ProgramR6,
                    NesPrgPlacementPhase.Cold)
                : null;
            builder.BeginOwner(name);
            builder.Label(label);
            using (callRecorder.EnterCall(name, 0, NesUserFunctionArguments.None, NesUserFunctionEmission.SharedBody, label))
            {
                try
                {
                    userFunctionCallStack.Add(body.Function.Name);
                    locals.Scopes.PushInlineScope();
                    CompileValues(body.Expand(storageRecorder.Spell));
                    builder.Return();
                }
                finally
                {
                    locals.Scopes.PopScope();
                    localStorage.EndDetachedBody();
                    userFunctionCallStack.Remove(body.Function.Name);
                }
            }
        }

        builder.BeginOwner(BuildReportOwners.Runtime);
        RequireUserRamFits();
    }

    public void ValidateNarrowing(ExpressionSyntax expression, string destinationType) =>
        ForEachExtension((extension, context) => extension.ValidateNarrowing(expression, destinationType, context));
}
