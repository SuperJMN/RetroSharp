namespace RetroSharp.Cli;

/// <summary>
/// Parsed top-level command-line options accepted by <see cref="CliRunner"/>. Replaces the
/// anonymous tuple that used to be repeated across several method signatures.
/// </summary>
/// <param name="PluginPaths">The SDK plugin packages, by path, in the order requested.</param>
internal sealed record CliOptions(
    string? InputPath,
    string? OutputPath,
    string? RuntimeAbiOutputPath,
    string? SymbolsOutputPath,
    string? Target,
    IReadOnlyList<string> LibraryPaths,
    IReadOnlyList<string> PluginPaths,
    bool WorldBudgetReport = false,
    bool CapacityReport = false,
    bool NoDefaultLibraries = false,
    bool LockedMode = false,
    bool NoRestore = false,
    bool Offline = false,
    bool Restore = false,
    bool SdkPluginDiagnostics = false,
    string? BuildReportOutputPath = null,
    string? InputsOutputPath = null)
{
    /// <summary>
    /// The options given that write or print what one ROM's build gives, by name: what <c>check</c> and
    /// <c>--world-budget-report</c>, which build no ROM, refuse, and what a build of several targets refuses.
    /// </summary>
    public IReadOnlyList<string> RomOutputs =>
    [
        .. new (string Option, bool Given)[]
        {
            ("--out", OutputPath is not null),
            ("--runtime-abi-out", RuntimeAbiOutputPath is not null),
            ("--symbols-out", SymbolsOutputPath is not null),
            ("--build-report-out", BuildReportOutputPath is not null),
            ("--inputs-out", InputsOutputPath is not null),
            ("--capacity-report", CapacityReport),
        }.Where(option => option.Given).Select(option => option.Option),
    ];
}
