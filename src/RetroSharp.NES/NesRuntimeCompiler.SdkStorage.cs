using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private ushort VariableAddress(SdkStorageLocation location) => location is ArgumentStorage a ? EmitAddress(a.Address) : EmitAddress(locals.Declarations.ResolveSdkStorage(location).Address);

    private string VariableStorageType(SdkStorageLocation location) => location is ArgumentStorage a ? a.Type : locals.Declarations.ResolveSdkStorage(location).Type;
}
