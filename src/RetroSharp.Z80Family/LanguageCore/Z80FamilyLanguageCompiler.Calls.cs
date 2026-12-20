using System.Globalization;
using System.Text;
using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{
    private void EmitCall(FunctionCall call)
    {
        if (targetLowering.TryEmitCall(call) || TryEmitUserFunction(call))
        {
            return;
        }

        throw UnsupportedCall(call);
    }

    internal void BeginRuntimeIndexedAddressReuse(Z80FamilyIndexedAddressReuse reuse)
    {
        if (runtimeIndexedAddressReuse is not null)
        {
            throw new InternalCompilerError($"{targetName} runtime indexed address reuse scopes cannot be nested.");
        }

        EmitRuntimeIndexedAddressReuseOffset(reuse);
        runtimeIndexedAddressReuse = reuse;
    }

    internal void EndRuntimeIndexedAddressReuse()
    {
        runtimeIndexedAddressReuse = null;
    }
}
