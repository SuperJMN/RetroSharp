using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{
    internal ushort VariableAddress(SdkStorageLocation location) => EmitAddress(declarations.ResolveSdkStorage(location).Address);

    /// <summary>Where the bytes of the storage a value names lie (<see cref="LocalDeclarations.StorageRuns"/>).</summary>
    internal IReadOnlyList<(int Address, int Length)> StorageRuns(RetroSharp.Parser.ExpressionSyntax storage, string type) =>
        declarations.StorageRuns(storage, type);

    private string VariableStorageType(SdkStorageLocation location) => declarations.ResolveSdkStorage(location).Type;

    /// <summary>Whether the storage <paramref name="location"/> names holds a word.</summary>
    internal bool IsSdkWordStorage(SdkStorageLocation location) => RetroSharp.Sdk.LocalStorageTypes.IsWordBackedType(VariableStorageType(location));
}
