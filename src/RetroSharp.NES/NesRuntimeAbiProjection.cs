namespace RetroSharp.NES;

using RetroSharp.Sdk.CompilerModel;

internal static class NesRuntimeAbiProjection
{
    internal static string Serialize(NesRomBuildResult result) =>
        RuntimeAbiProjection.Serialize(
            "nes",
            NesRuntimeMemoryLayout.Map,
            result.AbiConstantGroups
                .SelectMany(group => RuntimeAbiProjection.Constants(group.GroupName, group.ConstantsType, [.. group.MemberTypes])),
            result.Report.RuntimeRegions,
            result.Report.UserVariables,
            result.Rom,
            result.Report.Libraries.Ram,
            result.Report.Libraries.RamAddresses);
}
