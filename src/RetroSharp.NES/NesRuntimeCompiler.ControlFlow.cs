using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Parser;
using RetroSharp.Sdk;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    public void EnterForBody(ForSyntax loop) =>
        MachineCallLoweringDispatch.EnterForBody(machineExtensions.Extensions, loop);

    public void LeaveForBody() =>
        MachineCallLoweringDispatch.LeaveForBody(machineExtensions.Extensions);

    public void EnterExpandedCall(FunctionCall call, FunctionSyntax function) =>
        MachineCallLoweringDispatch.EnterExpandedCall(machineExtensions.Extensions, call, function);

    public void LeaveExpandedCall() =>
        MachineCallLoweringDispatch.LeaveExpandedCall(machineExtensions.Extensions);

    public bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit)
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
