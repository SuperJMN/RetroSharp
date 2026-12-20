namespace RetroSharp.GameBoy;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

internal static class GameBoyBuildReportProjection
{
    internal static string Serialize(GameBoyRomBuildResult result, Func<CompilerStorageSlot, CompilerStorageSlot>? placeStorage = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        var report = result.Report;
        var codeNames = report.CodeSymbols.Select(symbol => symbol.Name).ToHashSet(StringComparer.Ordinal);
        return BuildReportProjection.Serialize(
            "gb",
            report.SelectedProfile,
            result.Rom,
            report.Segments.Select(segment => new BuildReportSegment(
                segment.Owner,
                segment.Bank,
                segment.CpuAddress,
                segment.Length)),
            report.CodeSymbols
                .Select(symbol => new BuildReportSymbol(symbol.Name, symbol.Bank, symbol.Address))
                .Concat(report.FixedSymbols
                    .Where(symbol => !codeNames.Contains(symbol.Key))
                    .Select(symbol => new BuildReportSymbol(symbol.Key, null, symbol.Value))),
            report.CodeOwners,
            report.CodeMarks,
            report.CpuWork,
            report.RuntimeArithmetic,
            report.CompilerStorage,
            placeStorage,
            report.Fonts,
            [
                .. report.ExtensionSections,
                .. report.BatteryRam is { } batteryRam ? [batteryRam.ToSection()] : Array.Empty<BuildReportSection>(),
                .. SharedBodyCompilation.ReportSection(report.SharedBodies),
                .. BuildReportBankCut.ReportSection(report.BankCuts),
                .. ReservedRamBlock.ReportSection(report.LibraryRam),
            ],
            report.Functions);
    }
}
