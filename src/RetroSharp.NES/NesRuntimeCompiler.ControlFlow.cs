using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Parser;
using RetroSharp.Sdk;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private void EnterForBody(ForSyntax loop) =>
        MachineCallLoweringDispatch.EnterForBody(machineExtensions.Extensions, loop);

    private void LeaveForBody() =>
        MachineCallLoweringDispatch.LeaveForBody(machineExtensions.Extensions);

    private void EnterExpandedCall(FunctionCall call, FunctionSyntax function) =>
        MachineCallLoweringDispatch.EnterExpandedCall(machineExtensions.Extensions, call, function);

    private void LeaveExpandedCall() =>
        MachineCallLoweringDispatch.LeaveExpandedCall(machineExtensions.Extensions);

    private bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit)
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
}
