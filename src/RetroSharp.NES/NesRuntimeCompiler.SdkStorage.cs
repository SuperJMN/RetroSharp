using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private ushort VariableAddress(SdkStorageLocation location) => EmitAddress(location switch
    {
        ArgumentStorage argument => argument.Address,
        KnownArgument => throw new InternalCompilerError("A value the compiler worked out has no address; load it through an SDK expression."),
        _ => locals.Declarations.ResolveSdkStorage(location).Address,
    });

    private string VariableStorageType(SdkStorageLocation location) =>
        location is ArgumentStorage argument ? argument.Type
        : location is KnownArgument known ? known.Type
        : locals.Declarations.ResolveSdkStorage(location).Type;
}
