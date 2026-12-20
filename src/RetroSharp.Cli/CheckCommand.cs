using System.Text.Json;
using RetroSharp.LanguageServer;

namespace RetroSharp.Cli;

/// <summary>
/// <c>retrosharp check</c>: compiles a source file or project for each of its targets exactly as a build
/// would, but writes no ROM or sidecar, and reports every target's errors and warnings. <c>--json</c>
/// prints the report as one JSON object, the form the language server reads. Both forms carry each diagnostic
/// at the place the compiler gave it (a syntax error, in the author's file where it was read,
/// <c>SdkProjectSources.Read</c>); an error without one has no position.
/// </summary>
internal static class CheckCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var report = Check(args.Where(argument => argument != "--json").ToArray(), stderr);
        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
        }
        else
        {
            WriteText(report, stdout, stderr);
        }

        return report.Failed() ? 1 : 0;
    }

    private static CheckReport Check(string[] args, TextWriter stderr)
    {
        string? inputPath = null;
        IReadOnlyList<RetroSharpBuildInput> buildInputs;
        RetroSharp.Sdk.CompilerModel.SdkPluginRegistry sdkPluginRegistry;
        try
        {
            if (!CommandLineParser.TryParse(args, out var options, out var parseError))
            {
                return new CheckReport([], parseError);
            }

            if (options.InputPath is null)
            {
                return new CheckReport([], "No source file has been specified");
            }

            inputPath = options.InputPath;

            if (options.RomOutputs.Count > 0 || options.WorldBudgetReport)
            {
                return new CheckReport([], "check writes no outputs or reports; remove the output and report options.");
            }

            buildInputs = ProjectBuildInputResolver.Resolve(options);
            var validationError = buildInputs.Select(TargetBuildExecutor.ValidationError).FirstOrDefault(error => error is not null);
            if (validationError is not null)
            {
                return new CheckReport([], validationError);
            }

            CliRunner.WarnAboutPluginPaths(options, stderr);
            sdkPluginRegistry = CliRunner.ResolveSdkPluginRegistry(buildInputs[0]);
        }
        catch (RetroSharp.Core.CompilerDiagnosticException ex)
        {
            return new CheckReport([], null) { Diagnostics = ex.Diagnostics.Select(diagnostic => CheckDiagnostic.From(diagnostic, inputPath)).ToArray() };
        }
        catch (Exception ex)
        {
            return new CheckReport([], ex.Message);
        }

        return new CheckReport(buildInputs.Select(buildInput => CheckTarget(buildInput, sdkPluginRegistry)).ToArray(), null);
    }

    private static TargetCheck CheckTarget(RetroSharpBuildInput buildInput, RetroSharp.Sdk.CompilerModel.SdkPluginRegistry sdkPluginRegistry)
    {
        var scratch = Directory.CreateTempSubdirectory("retrosharp-check-");
        try
        {
            var unwritten = buildInput with
            {
                OutputPath = Path.Combine(scratch.FullName, "check.rom"),
                RuntimeAbiOutputPath = null,
                SymbolsOutputPath = null,
                BuildReportOutputPath = null,
                CapacityReport = false,
            };
            var result = TargetBuildExecutor.Execute(unwritten, sdkPluginRegistry, TextWriter.Null);
            return new TargetCheck(buildInput.Target, result.Errors)
            {
                Diagnostics = result.Warnings.Concat(result.Diagnostics).Select(diagnostic => CheckDiagnostic.From(diagnostic, buildInput.PrimaryPath)).ToArray(),
            };
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Writes each compiler warning and error once, where the compiler placed it; one that only some targets report
    /// names them (<see cref="CheckReport.TargetDiagnostics"/>), as in the language server.
    /// </summary>
    private static void WriteText(CheckReport report, TextWriter stdout, TextWriter stderr)
    {
        if (report.Error is not null)
        {
            stderr.WriteLine(report.Error);
        }

        BuildDiagnostics.Write(report.Diagnostics, stderr);

        var targetDiagnostics = report.TargetDiagnostics().ToArray();
        BuildDiagnostics.Write(targetDiagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning), stderr);
        BuildDiagnostics.Write(targetDiagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), stderr);

        foreach (var target in report.Targets.Where(target => !target.HasErrors()))
        {
            stdout.WriteLine($"{target.Target}: ok");
        }
    }
}
