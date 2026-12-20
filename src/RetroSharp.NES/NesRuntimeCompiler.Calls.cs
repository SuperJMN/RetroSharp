using System.Globalization;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private bool TryEmitTargetIntrinsic(FunctionCall call)
    {
        if (TryEmitExtensionCall(call))
        {
            return true;
        }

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
                EmitCellWrite(call);
                return true;
            case TargetIntrinsicOperation.FlushCellWrites:
                sdkOperationLowerer.EmitFlushCellWrites();
                return true;
            case TargetIntrinsicOperation.WriteBatteryRam:
            case TargetIntrinsicOperation.ReadBatteryRam:
                EmitBatteryRamCopy(function, call, writes: intrinsic.Operation == TargetIntrinsicOperation.WriteBatteryRam);
                return true;
            case TargetIntrinsicOperation.WriteBatteryRamByte:
                EmitBatteryRamWrite(call);
                return true;
            case TargetIntrinsicOperation.SetSpriteEntry:
                EmitSpriteEntrySet(call);
                return true;
            case TargetIntrinsicOperation.SetScroll:
                EmitVBlankScrollSet(call);
                return true;
            case TargetIntrinsicOperation.WritePalette:
                EmitVBlankPaletteWrite(call);
                return true;
            case TargetIntrinsicOperation.ReadBankByte:
                EmitBankRead(function, call);
                return true;
            default:
                throw new NotSupportedException($"NES intrinsic lowering does not support {intrinsic.Operation} yet.");
        }
    }

    public void EmitValueCallToA(FunctionCall call)
    {
        if (!TryEmitTargetValueIntrinsic(call) && !TryEmitUserValueFunction(call))
        {
            throw UnsupportedCall(call);
        }
    }

    // A word intrinsic leaves its low byte in A and its high byte in X; a byte one, its value in A.
    private bool TryEmitTargetValueIntrinsic(FunctionCall call, bool word = false)
    {
        if (TryEmitExtensionValueCall(call))
        {
            return true;
        }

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
                sdkOperationLowerer.EmitCellRoomToA();
                break;
            case TargetIntrinsicOperation.ReadPad:
                sdkOperationLowerer.EmitReadPadToA();
                break;
            case TargetIntrinsicOperation.ReadBatteryRamByte:
                SdkCallReader.RequireArity(call, intrinsic.Arity);
                EmitBatteryRamRead(call);
                break;
            case TargetIntrinsicOperation.ReadPalette:
                SdkCallReader.RequireArity(call, intrinsic.Arity);
                EmitExpressionToA(call.Parameters.Single());
                sdkOperationLowerer.EmitPaletteReadToA();
                break;
            case TargetIntrinsicOperation.ReadBankByte:
                EmitBankRead(function, call);
                break;
            default:
                return false;
        }

        return true;
    }

    private void EmitBankRead(FunctionSyntax function, FunctionCall call) =>
        NesBankRead.EmitCall(
            builder,
            program,
            romDataAllocator,
            multiBankReadPlacements,
            isMmc3,
            (expression, zeroPageAddress, targetType) => EmitWordExpressionToStorage(expression, zeroPageAddress, targetType),
            function,
            call);

    private bool TryEmitExtensionCall(FunctionCall call)
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitCall(call, extensionContext))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryEmitExtensionValueCall(FunctionCall call)
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitValueCall(call, extensionContext))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryEmitExtensionWordValueCall(FunctionCall call)
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitWordValueCall(call, extensionContext))
            {
                return true;
            }
        }

        return false;
    }

}
