using RetroSharp.LanguageServer;

namespace RetroSharp.Cli;

public static class CliRunner
{
    private const string DebugHint = "Play and inspect ROMs with retrodebug. See `retrodebug --help` and `retrosharp guide debug`.";

    public static int Run(string[] args) => Run(args, Console.Out, Console.Error, !Console.IsErrorRedirected);

    /// <param name="stderrIsTerminal">Whether <paramref name="stderr"/> is a terminal; decided once at the console entry point.
    /// It defaults to true so tests that capture output see what a person sees.</param>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, bool stderrIsTerminal = true)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("No source file has been specified");
            return 1;
        }

        if (args.Length == 1 && (args[0] == "--help" || args[0] == "-h"))
        {
            stdout.WriteLine("retrosharp [--restore|--locked-mode|--no-restore|--offline] [--lib-path path] <source.rcs|retrosharp.json>");
            stdout.WriteLine($"Build options: --target {string.Join('|', SupportedTargets.Ids)}, --out|-o path, --symbols-out path, --runtime-abi-out path, --build-report-out path, --inputs-out path, --sdk-plugin-path path, --no-default-libraries, --world-budget-report, --capacity-report, --sdk-plugin-diagnostics");
            stdout.WriteLine("NuGet source libraries use packageDependencies; source+plugin SDKs use sdkDependencies. Both require packageSources and exact versions.");
            stdout.WriteLine("retrosharp deps add|update|remove|restore|inspect <retrosharp.json> [package id] [exact version] [--sdk] [--offline] [--locked-mode]");
            stdout.WriteLine("retrosharp templates list|show <template>|create <template> --name <name> --output <directory>");
            stdout.WriteLine("retrosharp check [--json] [--target target] [--lib-path path] <source.rcs|retrosharp.json>  compiles every target without writing outputs");
            stdout.WriteLine("retrosharp targets  prints the targets as JSON: each id, name, ROM extension and the sidecars its builds can write");
            stdout.WriteLine("retrosharp guide [topic]  prints the documentation for making games: start, language, sdk, examples, debug");
            stdout.WriteLine("retrosharp lsp  serves the Language Server Protocol over stdin/stdout");
            stdout.WriteLine("Project localOverrides replace a source package or complete source+plugin SDK relative to the project; locked mode requires allowLocalOverridesInLockedMode in that project.");
            stdout.WriteLine(DebugHint);
            stdout.WriteLine("If you are an AI agent, start with `retrosharp guide`.");
            return 0;
        }

        if (args.Length == 1 && args[0] == "--version")
        {
            stdout.WriteLine(ProductVersion.Current);
            return 0;
        }

        if (args[0] == "guide")
            return GuideCommand.Run(args[1..], stdout, stderr);

        if (args[0] == "templates")
            return TemplateCommands.Run(args[1..], stdout, stderr);

        if (args[0] == "deps")
            return DependencyCommands.Run(args[1..], stdout, stderr);

        if (args[0] == "targets")
            return TargetsCommand.Run(stdout);

        if (args[0] == "check")
            return CheckCommand.Run(args[1..], stdout, stderr);

        if (args[0] == "lsp")
            return LanguageServerCommand.Run(args[1..], stdout, stderr);

        if (!CommandLineParser.TryParse(args, out var options, out var parseError))
        {
            stderr.WriteLine(parseError);
            return 1;
        }

        if (options.InputPath is null)
        {
            stderr.WriteLine("No source file has been specified");
            return 1;
        }

        if (options.WorldBudgetReport)
        {
            return WorldBudgetReportCommand.Execute(options, stdout, stderr);
        }

        return Build(options, stdout, stderr, stderrIsTerminal);
    }

    private static int Build(CliOptions options, TextWriter stdout, TextWriter stderr, bool stderrIsTerminal)
    {
        // Every file the build reads from here on, the project itself included, is a file the ROM is built from.
        using var reads = options.InputsOutputPath is null ? null : RetroSharp.Core.InputFiles.Record();
        IReadOnlyList<RetroSharpBuildInput> buildInputs;
        try
        {
            buildInputs = ProjectBuildInputResolver.Resolve(options);
        }
        catch (Exception ex)
        {
            BuildDiagnostics.WriteCommandFailure(ex, options.InputPath!, stderr);
            return 1;
        }

        RetroSharp.Sdk.CompilerModel.SdkPluginRegistry? sdkPluginRegistry = null;
        var stagedOutputs = new List<(string Staged, string Final)>();
        // The record's path is claimed first, so a ROM or sidecar that names it fails before anything is written.
        var claimedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (options.InputsOutputPath is not null) claimedOutputs.Add(Path.GetFullPath(options.InputsOutputPath));
        var completed = new List<(TargetBuildResult Result, RetroSharpBuildInput Input)>();
        try
        {
            foreach (var buildInput in buildInputs)
            {
                if (sdkPluginRegistry is null)
                {
                    var validationError = TargetBuildExecutor.ValidationError(buildInput);
                    if (validationError is not null)
                    {
                        stderr.WriteLine(validationError);
                        return 1;
                    }

                    WarnAboutPluginPaths(options, stderr);
                    try
                    {
                        sdkPluginRegistry = ResolveSdkPluginRegistry(buildInput);
                    }
                    catch (Exception ex)
                    {
                        stderr.WriteLine(options.SdkPluginDiagnostics ? ex.ToString() : ex.Message);
                        return 1;
                    }
                }

                var executedInput = buildInput;
                string? finalOutput = null;
                if (buildInputs.Count > 1)
                {
                    // An unknown target fails validation before anything is written; the fallback only names its staged path.
                    finalOutput = buildInput.OutputPath ?? BuildOutputWriter.DefaultOutputPath(buildInput,
                        (SupportedTargets.Find(buildInput.Target) ?? SupportedTargets.GameBoy).RomExtension);
                    var staged = finalOutput + ".retrosharp-stage-" + Guid.NewGuid().ToString("N");
                    stagedOutputs.Add((staged, finalOutput));
                    executedInput = buildInput with { OutputPath = staged };
                }

                var result = TargetBuildExecutor.Execute(
                    executedInput,
                    sdkPluginRegistry,
                    stdout,
                    buildInputs.Count > 1 ? stagedOutputs : null,
                    finalOutput,
                    claimedOutputs);
                if (result.Failed)
                {
                    BuildDiagnostics.Write(result, buildInput.PrimaryPath, stderr);
                    return 1;
                }

                completed.Add((finalOutput is null ? result : result with
                {
                    Outputs = result.Outputs.Select(output => output.Path == executedInput.OutputPath ? output with { Path = finalOutput } : output).ToArray(),
                }, buildInput));
            }

            if (reads is not null)
            {
                // --inputs-out builds a single target, so the files read are those of its one ROM.
                BuildInputsRecord.Write(options.InputsOutputPath!, reads.Paths, Environment.CurrentDirectory);
                var (built, input) = completed[^1];
                completed[^1] = (built with { Outputs = [.. built.Outputs, new WrittenOutput("build inputs", options.InputsOutputPath!)] }, input);
            }

            foreach (var (staged, final) in stagedOutputs)
            {
                BuildOutputWriter.MoveIntoPlace(staged, final);
            }
            foreach (var (result, input) in completed) BuildDiagnostics.Write(result, input.PrimaryPath, stderr);
            if (!stderrIsTerminal)
            {
                stderr.WriteLine(DebugHint);
                foreach (var (result, input) in completed)
                {
                    var rom = result.Outputs.Single(output => output.IsRom).Path;
                    var symbols = input.SymbolsOutputPath is { } path ? $" --symbols {Quote(path)}" : "";
                    stderr.WriteLine($"retrodebug open {Quote(rom)}{symbols} --system {SupportedTargets.Find(input.Target)!.Id}");
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            foreach (var (staged, _) in stagedOutputs)
                BuildOutputWriter.Remove(staged);
        }
    }

    // Quote paths for a POSIX shell or PowerShell so filenames stay literal.
    private static string Quote(string path) =>
        "'" + path.Replace("'", OperatingSystem.IsWindows() ? "''" : "'\\''") + "'";

    /// <summary>
    /// Warns when the command line names plugin assemblies. The plugins of SDK dependencies and local overrides come
    /// from the project itself and need no warning.
    /// </summary>
    internal static void WarnAboutPluginPaths(CliOptions options, TextWriter stderr)
    {
        if (options.PluginPaths.Count > 0)
        {
            stderr.WriteLine(
                "warning: --sdk-plugin-path loads trusted code into the compiler process; " +
                "plugins can execute arbitrary code.");
        }
    }

    /// <summary>Loads the SDK plugins of a build unit and checks them against the restored SDK packages.</summary>
    internal static RetroSharp.Sdk.CompilerModel.SdkPluginRegistry ResolveSdkPluginRegistry(RetroSharpBuildInput buildInput)
    {
        var sdkPluginRegistry = SdkRegistryResolver.ResolvePlugins(
            buildInput.PluginPaths,
            includeHostPortable2D: !buildInput.NoDefaultLibraries);
        foreach (var package in buildInput.RestoredSdkPackages ?? [])
        {
            if (!sdkPluginRegistry.TryResolve(package.Id, out var descriptor) ||
                descriptor.Version != package.Version ||
                descriptor.SourcePackage.ImportPath != package.ImportPath)
                throw new InvalidOperationException($"Restored SDK '{package.Id} {package.Version}' from '{package.ManifestPath}' has source import '{package.ImportPath}' that does not match its activated descriptor identity/version/import. Rebuild one coherent SDK package.");
        }

        return sdkPluginRegistry;
    }
}
