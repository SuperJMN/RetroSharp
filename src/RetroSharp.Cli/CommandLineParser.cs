namespace RetroSharp.Cli;

/// <summary>
/// Parses the top-level RetroSharp CLI arguments (target, output paths, library/plugin lists,
/// and report flags) into a <see cref="CliOptions"/>.
/// </summary>
internal static class CommandLineParser
{
    /// <summary>What every command line error points to, so a wrong option always says where the valid ones are.</summary>
    internal const string HelpPointer = "Run `retrosharp --help` for the commands and options.";

    internal static string WithHelp(string message) => $"{message} {HelpPointer}";

    /// <summary>Parses <paramref name="args"/>; a command line error becomes a one-line <paramref name="error"/> that names the help.</summary>
    internal static bool TryParse(string[] args, out CliOptions options, out string error)
    {
        try
        {
            options = Parse(args);
            error = "";
            return true;
        }
        catch (ArgumentException ex)
        {
            options = null!;
            error = WithHelp(ex.Message);
            return false;
        }
    }

    /// <summary>The value of the option at <paramref name="i"/>: the next word, which must not look like another option (a negative number is a value).</summary>
    internal static string NextValue(string[] args, ref int i)
    {
        if (i + 1 >= args.Length || args[i + 1] is ['-', not (>= '0' and <= '9'), ..] or ['-'])
            throw new ArgumentException($"{args[i]} requires a value.");
        return args[++i];
    }

    internal static CliOptions Parse(string[] args)
    {
        string? inputPath = null;
        string? outputPath = null;
        string? runtimeAbiOutputPath = null;
        string? symbolsOutputPath = null;
        string? buildReportOutputPath = null;
        string? inputsOutputPath = null;
        string? target = null;
        var libraryPaths = new List<string>();
        var pluginPaths = new List<string>();
        var noDefaultLibraries = false;
        var worldBudgetReport = false;
        var capacityReport = false;
        var lockedMode = false;
        var noRestore = false;
        var offline = false;
        var restore = false;
        var sdkPluginDiagnostics = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--target":
                    target = NextValue(args, ref i).ToLowerInvariant();
                    break;
                case "--out":
                case "-o":
                    outputPath = NextValue(args, ref i);
                    break;
                case "--lib-path":
                    libraryPaths.Add(NextValue(args, ref i));
                    break;
                case "--runtime-abi-out":
                    runtimeAbiOutputPath = NextValue(args, ref i);
                    break;
                case "--symbols-out":
                    symbolsOutputPath = NextValue(args, ref i);
                    break;
                case "--build-report-out":
                    buildReportOutputPath = NextValue(args, ref i);
                    break;
                case "--inputs-out":
                    inputsOutputPath = NextValue(args, ref i);
                    break;
                case "--sdk-plugin-path":
                    pluginPaths.Add(NextValue(args, ref i));
                    break;
                case "--no-default-libraries":
                    noDefaultLibraries = true;
                    break;
                case "--locked-mode":
                    lockedMode = true;
                    break;
                case "--no-restore":
                    noRestore = true;
                    break;
                case "--offline":
                    offline = true;
                    break;
                case "--restore":
                    restore = true;
                    break;
                case "--sdk-plugin-diagnostics":
                    sdkPluginDiagnostics = true;
                    break;
                case "--world-budget-report":
                    worldBudgetReport = true;
                    break;
                case "--capacity-report":
                    capacityReport = true;
                    break;
                default:
                    if (args[i].StartsWith("-", StringComparison.Ordinal))
                    {
                        throw new ArgumentException($"Unknown option '{args[i]}'.");
                    }

                    inputPath ??= args[i];
                    break;
            }
        }

        return new CliOptions(
            inputPath,
            outputPath,
            runtimeAbiOutputPath,
            symbolsOutputPath,
            target,
            libraryPaths,
            pluginPaths,
            worldBudgetReport,
            capacityReport,
            noDefaultLibraries,
            lockedMode,
            noRestore,
            offline,
            restore,
            sdkPluginDiagnostics,
            buildReportOutputPath,
            inputsOutputPath);
    }
}
