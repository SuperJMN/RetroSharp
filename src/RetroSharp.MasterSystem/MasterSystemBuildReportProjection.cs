namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;

// The backend does not report its segments or frame cost yet: the report carries the ROM-level
// facts, which let a build diff compare sizes and hashes, where each code label runs, and the
// runtime arithmetic loops the program emits, the locals the compiler allocated and what it chose for each
// function with two copies or more.
internal static class MasterSystemBuildReportProjection
{
    internal static string Serialize(
        MasterSystemCompileResult result,
        MasterSystemProfile profile,
        Func<CompilerStorageSlot, CompilerStorageSlot>? placeStorage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(profile);

        var symbols = result.CodeMap?.Symbols().Select(symbol => new BuildReportSymbol(symbol.Name, symbol.Bank, symbol.Address)) ?? [];
        return BuildReportProjection.Serialize(
            profile.Id,
            null,
            result.Rom,
            [],
            symbols,
            result.CodeMap?.CodeOwners() ?? [],
            [],
            null,
            result.RuntimeArithmetic,
            result.CompilerStorage,
            placeStorage,
            result.Fonts,
            [
                .. result.ExtensionSections,
                .. result.BatteryRam is { } batteryRam ? [batteryRam.ToSection()] : Array.Empty<BuildReportSection>(),
                .. SharedBodyCompilation.ReportSection(result.SharedBodies),
                .. BuildReportBankCut.ReportSection(result.CodeMap?.BankCuts ?? []),
                .. ReservedRamBlock.ReportSection(result.LibraryRam),
            ],
            result.CodeMap?.FunctionCosts());
    }
}
