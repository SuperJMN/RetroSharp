using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private ushort VariableAddress(SdkStorageLocation location) => EmitAddress(declarations.ResolveSdkStorage(location).Address);

    private string VariableStorageType(SdkStorageLocation location) => declarations.ResolveSdkStorage(location).Type;
}
