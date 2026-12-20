namespace RetroSharp.GameBoy;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

internal static class GameBoySymbolFileProjection
{
    internal static IReadOnlyList<SdkPluginMemoryRegion> Regions { get; } =
    [
        new SdkPluginMemoryRegion(GameBoyRuntimeMemoryLayout.Wram.Name, GameBoyRuntimeMemoryLayout.Wram.Start, GameBoyRuntimeMemoryLayout.Wram.Length),
    ];
    internal static string Serialize(GameBoyRomBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return SymbolFileProjection.SerializeSymbols("Game Boy", CollectSymbols(result), result.Report.FunctionEntries);
    }

    internal static IReadOnlyDictionary<string, ushort> Symbols(GameBoyRomBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return SymbolFileProjection.ResolveSymbols("Game Boy", CollectSymbols(result));
    }

    private static IEnumerable<(string Name, ushort Address)> CollectSymbols(GameBoyRomBuildResult result) =>
        GameBoyRuntimeMemoryLayout.Map.Symbols()
            .Concat(result.Report.LibraryRamSymbols)
            .Concat(result.Report.UserVariables.Select(
                variable => (Name: variable.Name, Address: variable.Address)));
}
