namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

/// <summary>
/// The rule every diagnostic scenario of the CLI tests passes through: a diagnostic with a code was born with a place, so
/// it prints at <c>path:line:column</c> and reports a <c>path</c> and a <c>range</c>. The only coded diagnostics without a
/// range are the ones about the whole program, listed in <see cref="ProgramCodes"/>, which sit at the program's file alone.
/// A message with no code is an error the compiler words as text and has no place yet; it is not checked here, and
/// the <c>generic-throw</c> lines of <c>MechanismBaseline.txt</c> count those. This replaces a test per compiler stage that its errors have a location.
/// </summary>
internal static partial class DiagnosticLocationGuard
{
    /// <summary>The codes of diagnostics created for the whole program (<c>SourceSpan.Program</c>) that nothing places any finer.</summary>
    internal static readonly string[] ProgramCodes =
    [
        RetroSharp.Core.DiagnosticCodes.MissingMain,
        RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded,
        RetroSharp.Core.DiagnosticCodes.TargetLinkError,
    ];

    [GeneratedRegex(@"^(?<place>.*?)(?<kind>error|warning) (?<code>RS\d{4}): ", RegexOptions.Multiline)]
    private static partial Regex CodedLine();

    [GeneratedRegex(@"[^:]:\d+:\d+: $")]
    private static partial Regex Position();

    [GeneratedRegex(@"(error|warning) RS\d{4}: ")]
    private static partial Regex Code();

    /// <summary>Fails when a coded line of the output lacks <c>path:line:column: </c>, or a program one lacks <c>path: </c>.</summary>
    internal static void AssertLocated(string stderr)
    {
        foreach (Match line in CodedLine().Matches(stderr))
        {
            var place = line.Groups["place"].Value;
            var program = ProgramCodes.Contains(line.Groups["code"].Value);
            Assert.True(
                place.Length > 2 && Position().IsMatch(place) != program,
                $"A coded diagnostic prints at {(program ? "path: " : "path:line:column: ")}but this one reads '{line.Value}'.");
        }
    }

    /// <summary>The output as the scenarios compare it: the same lines without the code, which <see cref="AssertLocated"/> has checked.</summary>
    internal static string WithoutCodes(string stderr) => Code().Replace(stderr, match => match.Groups[1].Value + ": ");

    /// <summary>Parses a <c>check --json</c> report, failing when a coded diagnostic lacks its <c>path</c> or <c>range</c>.</summary>
    internal static JsonDocument ParseReport(string json)
    {
        var report = JsonDocument.Parse(json);
        foreach (var diagnostic in Diagnostics(report.RootElement))
        {
            if (diagnostic.GetProperty("code").GetString() is not { Length: > 0 } code)
            {
                continue;
            }

            Assert.True(
                diagnostic.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String,
                $"Diagnostic {code} reports no path: {diagnostic}");
            Assert.True(
                ProgramCodes.Contains(code) || (diagnostic.TryGetProperty("range", out var range) && range.ValueKind == JsonValueKind.Object),
                $"Diagnostic {code} reports no range: {diagnostic}");
        }

        return report;
    }

    /// <summary>Every diagnostic of a report: those before any target compiled and those of each target.</summary>
    internal static IEnumerable<JsonElement> Diagnostics(JsonElement report) =>
        report.GetProperty("diagnostics").EnumerateArray()
            .Concat(report.GetProperty("targets").EnumerateArray().SelectMany(target => target.GetProperty("diagnostics").EnumerateArray()));
}
