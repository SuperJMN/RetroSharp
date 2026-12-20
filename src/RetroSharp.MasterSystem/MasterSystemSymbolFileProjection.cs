namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

internal static class MasterSystemSymbolFileProjection
{
    internal static IReadOnlyList<SdkPluginMemoryRegion> Regions { get; } =
    [
        new SdkPluginMemoryRegion("RAM", MasterSystemRuntimeMemoryLayout.Ram.Start, MasterSystemRuntimeMemoryLayout.Ram.Length),
    ];
    internal static string Serialize(MasterSystemCompileResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return SymbolFileProjection.SerializeSymbols("Master System", CollectSymbols(result), result.CodeMap?.FunctionEntries() ?? []);
    }

    internal static IReadOnlyDictionary<string, ushort> Symbols(MasterSystemCompileResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return SymbolFileProjection.ResolveSymbols("Master System", CollectSymbols(result));
    }

    private static IEnumerable<(string Name, ushort Address)> CollectSymbols(MasterSystemCompileResult result) =>
        MasterSystemRuntimeMemoryLayout.Map.Symbols()
            .Concat(result.LibraryRamSymbols)
            .Concat(result.UserVariables.Select(
                variable => (Name: variable.Name, Address: variable.Address)));
}
