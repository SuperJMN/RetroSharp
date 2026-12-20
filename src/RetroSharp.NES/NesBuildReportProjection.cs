namespace RetroSharp.NES;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

internal static class NesBuildReportProjection
{
    internal static string Serialize(NesRomBuildResult result, Func<CompilerStorageSlot, CompilerStorageSlot>? placeStorage = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        var report = result.Report;
        return BuildReportProjection.Serialize(
            "nes",
            report.SelectedProfile,
            result.Rom,
            report.Segments.Select(segment => new BuildReportSegment(
                segment.Owner,
                segment.PhysicalBank,
                segment.CpuAddress,
                segment.Length)),
            report.FixedSymbols
                .Where(symbol => !report.CodeSymbols.ContainsKey(symbol.Key))
                .Select(symbol => new BuildReportSymbol(symbol.Key, null, symbol.Value))
                .Concat(report.CodeSymbols
                    .Concat(report.BankedSymbols.Where(symbol => !report.CodeSymbols.ContainsKey(symbol.Key)))
                    .Select(symbol => new BuildReportSymbol(
                        symbol.Key,
                        symbol.Value.PhysicalBank,
                        symbol.Value.CpuAddress))),
            report.CodeOwners,
            [],
            report.CpuWork,
            report.RuntimeArithmetic,
            report.CompilerStorage,
            placeStorage,
            report.Fonts,
            [
                .. report.ExtensionSections,
                .. report.BatteryRam is { } batteryRam ? [batteryRam.ToSection()] : Array.Empty<BuildReportSection>(),
                .. report.PrgRam is { } prgRam ? [prgRam.ToSection()] : Array.Empty<BuildReportSection>(),
                .. ReservedRamBlock.ReportSection(report.Libraries.Ram),
                .. SharedBodyCompilation.ReportSection(report.SharedBodies),
            ],
            report.Functions);
    }
}
