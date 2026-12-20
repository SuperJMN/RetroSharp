using System.Text.Json;

namespace RetroSharp.Cli;

/// <summary>
/// <c>retrosharp targets</c>: prints <see cref="SupportedTargets.All"/> as a JSON array, each target with its id,
/// name, aliases, ROM extension and the sidecars and reports a build for it can write. Tools that build for every
/// target, such as <c>tools/roms/build_all.py</c>, read this answer instead of keeping a list of their own.
/// </summary>
internal static class TargetsCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    internal static int Run(TextWriter stdout)
    {
        stdout.WriteLine(JsonSerializer.Serialize(SupportedTargets.All, JsonOptions));
        return 0;
    }
}
