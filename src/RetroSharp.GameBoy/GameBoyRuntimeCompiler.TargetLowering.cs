using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;

namespace RetroSharp.GameBoy;

// Game Boy side of the target lowering port: SDK, world activation, camera and banking.
internal sealed partial class GameBoyRuntimeCompiler : IZ80FamilyTargetLowering
{
    bool IZ80FamilyTargetLowering.TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit)
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitTextSinkCall(call, emit, extensionContext))
            {
                return true;
            }
        }

        return false;
    }

    IReadOnlyList<int>? IZ80FamilyTargetLowering.ResourceOperands(FunctionSyntax function) =>
        SdkResourceDeclarationResolver.TryResolve(function, out var resource, program.ResourceDeclarations)
            ? resource.Declaration.RuntimeOperands : null;

    bool IZ80FamilyTargetLowering.TryEmitCall(FunctionCall call)
    {
        if (Z80FamilyMachineExtensionDispatch.TryEmitCall(machineExtensions, call, extensionContext))
        {
            return true;
        }

        if (TryEmitResourceDeclarationCall(call))
        {
            return true;
        }

        return TryEmitTargetIntrinsic(call);
    }

    bool IZ80FamilyTargetLowering.TryEmitValueCall(FunctionCall call) =>
        Z80FamilyMachineExtensionDispatch.TryEmitValueCall(machineExtensions, call, extensionContext) || TryEmitTargetValueIntrinsic(call);

    bool IZ80FamilyTargetLowering.TryEmitWordValueCall(FunctionCall call) =>
        Z80FamilyMachineExtensionDispatch.TryEmitWordValueCall(machineExtensions, call, extensionContext) || TryEmitTargetValueIntrinsic(call, word: true);

    // A table placed in a switchable bank is read through its generated reader, index in A.
    bool IZ80FamilyTargetLowering.TryEmitPlacedTableByteRead(string label)
    {
        if (!romLayout.TryReadOnlyDataPlacement(label, out _))
        {
            return false;
        }

        builder.JumpAbsolute(0xCD, ReadOnlyDataByteReaderLabel(label)); // CALL nn
        return true;
    }

    void ICallExpansion.EnterForBody(ForSyntax loop) =>
        MachineCallLoweringDispatch.EnterForBody(machineExtensions.Extensions, loop);

    void ICallExpansion.LeaveForBody() =>
        MachineCallLoweringDispatch.LeaveForBody(machineExtensions.Extensions);

    void ICallExpansion.EnterExpandedCall(FunctionCall call, FunctionSyntax function) =>
        MachineCallLoweringDispatch.EnterExpandedCall(machineExtensions.Extensions, call, function);

    void ICallExpansion.LeaveExpandedCall() =>
        MachineCallLoweringDispatch.LeaveExpandedCall(machineExtensions.Extensions);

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

    private bool TryEmitTargetIntrinsic(FunctionCall call)
    {
        if (!program.Functions.TryGetValue(call.Name, out var function) || !function.IsExtern)
        {
            return false;
        }

        var intrinsic = TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics);
        SdkCallReader.RequireArity(call, intrinsic.Arity);
        if (intrinsic.IsPluginOperation)
        {
            return pluginCalls.TryEmitCall(call, function);
        }

        switch (intrinsic.Operation)
        {
            case TargetIntrinsicOperation.WaitVBlank:
                sdkOperationLowerer.EmitWaitFrame();
                return true;
            case TargetIntrinsicOperation.QueueCellWrite:
                sdkOperationLowerer.CellWriteQueue.EmitCellWrite(call, core);
                return true;
            case TargetIntrinsicOperation.FlushCellWrites:
                sdkOperationLowerer.EmitFlushCellWrites();
                return true;
            case TargetIntrinsicOperation.WriteBatteryRamByte:
                batteryRam.EmitWrite(call);
                return true;
            case TargetIntrinsicOperation.WriteBatteryRam:
            case TargetIntrinsicOperation.ReadBatteryRam:
                batteryRam.EmitCopy(function, call, writes: intrinsic.Operation == TargetIntrinsicOperation.WriteBatteryRam);
                return true;
            case TargetIntrinsicOperation.SetSpriteEntry:
                GameBoySpriteEntries.EmitCall(builder, call, core, FrameBoundary.WritesSpriteEntries);
                return true;
            case TargetIntrinsicOperation.UploadTiles:
                GameBoyBankRead.EmitCall(builder, core, program, romLayout, function, call, upload: true);
                return true;
            case TargetIntrinsicOperation.HoldTileUploads:
                core.LoadByteArgument(call.Parameters.Single());
                builder.StoreA(GameBoyRuntimeMemoryLayout.TileUploads.Held);
                return true;
            case TargetIntrinsicOperation.SetScroll:
                GameBoyVBlankScroll.EmitCall(builder, call, core, FrameBoundary);
                return true;
            case TargetIntrinsicOperation.WritePalette:
                GameBoyPaletteWrites.EmitCall(builder, call, core, FrameBoundary);
                return true;
            case TargetIntrinsicOperation.ReadBankByte:
                GameBoyBankRead.EmitCall(builder, core, program, romLayout, function, call);
                return true;
            default:
                throw new NotSupportedException($"Game Boy intrinsic lowering does not support {intrinsic.Operation} yet.");
        }
    }

    private bool TryEmitTargetValueIntrinsic(FunctionCall call, bool word = false)
    {
        if (!program.Functions.TryGetValue(call.Name, out var function) || !function.IsExtern)
        {
            return false;
        }

        var intrinsic = TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics);
        if (intrinsic.IsPluginOperation)
        {
            return word ? pluginCalls.TryEmitWordValueCall(call, function) : pluginCalls.TryEmitValueCall(call, function);
        }

        switch (intrinsic.Operation)
        {
            case TargetIntrinsicOperation.ReadCellWriteRoom:
                sdkOperationLowerer.CellWriteQueue.EmitCellRoomToA();
                break;
            case TargetIntrinsicOperation.ReadPad:
                sdkOperationLowerer.EmitReadPad();
                break;
            case TargetIntrinsicOperation.ReadBatteryRamByte:
                SdkCallReader.RequireArity(call, intrinsic.Arity);
                batteryRam.EmitRead(call);
                break;
            case TargetIntrinsicOperation.ReadPalette:
                GameBoyPaletteWrites.EmitRead(builder, call, core, FrameBoundary);
                break;
            case TargetIntrinsicOperation.ReadBankByte:
                GameBoyBankRead.EmitCall(builder, core, program, romLayout, function, call);
                break;
            default:
                return false;
        }

        return true;
    }

    // A world hit-top row only fits a byte while the world has at most 32 rows.
    void IZ80FamilyTargetLowering.ValidateNarrowing(ExpressionSyntax expression, string destinationType)
    {
        Z80FamilyMachineExtensionDispatch.ValidateNarrowing(machineExtensions, expression, destinationType, extensionContext);
    }

    private bool IsRuntimeReadOnlyDataLabel(string label)
    {
        return program.GeneratedRomTables.Values.Any(table => !table.IsBanked && table.Label == label);
    }

    private static string ReadOnlyDataByteReaderLabel(string label) => $"read_data_{label}";

    internal const string ProgramBankReadOnlyDataByteReaderLabel = "read_program_banked_data_at_hl";

    internal const string BankedMapColumnCopyLabel = "copy_banked_map_column_to_vram";
}
