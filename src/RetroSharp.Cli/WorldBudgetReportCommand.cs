using System.Text.Json;
using RetroSharp.Sdk.Bundle;

namespace RetroSharp.Cli;

/// <summary>
/// Handles the `--world-budget-report` flag: validates it is not combined with build-output
/// options, inspects the world without compiling a cartridge, and writes the JSON report to
/// stdout.
/// </summary>
internal static class WorldBudgetReportCommand
{
    internal static int Execute(CliOptions options, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            if (options.RomOutputs.FirstOrDefault() is { } output)
            {
                throw new ArgumentException($"--world-budget-report inspects a scene without building and cannot be combined with {output}.");
            }

            var target = options.Target?.ToLowerInvariant()
                ?? throw new ArgumentException("--world-budget-report requires --target gb or --target nes.");
            var report = WorldBudgetReportFactory.Create(target, options.InputPath!);
            stdout.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            }));
            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }
}
