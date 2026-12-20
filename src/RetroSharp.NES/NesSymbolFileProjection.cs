namespace RetroSharp.NES;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

internal static class NesSymbolFileProjection
{
    internal static SdkPluginMemoryRegion RamRegion { get; } =
        new("RAM", NesRuntimeMemoryLayout.Ram.Start, NesRuntimeMemoryLayout.Ram.Length);

    internal static SdkPluginMemoryRegion PrgRamRegion { get; } =
        new("PRG-RAM", NesRuntimeMemoryLayout.PrgRam.Start, NesRuntimeMemoryLayout.PrgRam.Length);

    private static IReadOnlyList<SdkPluginMemoryRegion> Regions { get; } = [RamRegion];

    internal static IReadOnlyList<SdkPluginMemoryRegion> RegionsFor(NesRomBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Report.PrgRam is not null
            ? [RamRegion, PrgRamRegion]
            : Regions;
    }
    internal static string Serialize(NesRomBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return SymbolFileProjection.SerializeSymbols("NES", CollectSymbols(result), result.Report.FunctionEntries);
    }

    internal static IReadOnlyDictionary<string, ushort> Symbols(NesRomBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return SymbolFileProjection.ResolveSymbols("NES", CollectSymbols(result));
    }

    private static IEnumerable<(string Name, ushort Address)> CollectSymbols(NesRomBuildResult result) =>
        NesRuntimeMemoryLayout.Map.Symbols()
            .Concat(result.Report.Libraries.RamSymbols)
            .Concat(result.Report.RuntimeRegions.Select(
                region => (Name: region.Name, Address: region.Start)))
            .Concat(result.Report.UserVariables.Select(
                variable => (Name: variable.Name, Address: variable.Address)));
}
