namespace RetroSharp.GameBoy;

using RetroSharp.Sdk.CompilerModel;

internal static class GameBoyRuntimeAbiProjection
{
    internal static string Serialize(GameBoyRomBuildResult result) =>
        RuntimeAbiProjection.Serialize(
            "gb",
            GameBoyRuntimeMemoryLayout.Map,
            result.AbiConstantGroups
                .SelectMany(group => RuntimeAbiProjection.Constants(group.GroupName, group.ConstantsType, [.. group.MemberTypes])),
            Array.Empty<object>(),
            result.Report.UserVariables,
            result.Rom,
            result.Report.LibraryRam,
            result.Report.LibraryRamAbiAddresses);
}
