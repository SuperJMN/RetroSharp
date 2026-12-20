namespace RetroSharp.Sdk.CompilerModel;

using System.Text.Json;
using RetroSharp.Core;

/// <summary>
/// The music envelope <c>retrosharp.music.v1</c> (a <c>.music.json</c>), read and checked here for every target: the
/// VGM/VGZ log each platform plays, by platform key (<c>"platforms": { "gb": { "format": "vgm", "path": "…" } }</c>).
/// Every declared variant is checked, not only those of the target that reads it, so an envelope fails the same way on
/// every target; each error lies in the envelope's file.
/// </summary>
public static class MusicEnvelope
{
    private const string Description = "Music asset";

    /// <summary>
    /// Checks the envelope at <paramref name="path"/> and runs <paramref name="compile"/> on the logs it names for
    /// <paramref name="platforms"/>, in that order of preference and resolved against the envelope's directory: those
    /// it declares, at least one. An error in those logs also notes the envelope.
    /// </summary>
    public static T Read<T>(string path, IReadOnlyList<string> platforms, string machine, Func<IReadOnlyList<string>, T> compile)
    {
        var logs = Logs(path, platforms, machine);
        return ResourceFiles.ReadNamedBy(path, () => compile(logs));
    }

    private static IReadOnlyList<string> Logs(string path, IReadOnlyList<string> platforms, string machine)
    {
        var name = Path.GetFileName(path);
        using var document = ResourceFiles.ParseJson(path, Description);
        var root = document.RootElement;
        var format = AssetValueValidation.RequiredString(root, "format", path, Description);
        if (!string.Equals(format, "retrosharp.music.v1", StringComparison.Ordinal))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{Description} '{name}' has unsupported format '{format}'.");
        }

        var variants = new Dictionary<string, (string DeclaredPath, string ResolvedPath)>(StringComparer.Ordinal);
        if (root.TryGetProperty("platforms", out var declared) && declared.ValueKind == JsonValueKind.Object)
        {
            foreach (var variant in declared.EnumerateObject())
            {
                variants[variant.Name] = Log(path, variant.Name, variant.Value);
            }
        }

        foreach (var (platform, variant) in variants)
        {
            if (!File.Exists(variant.ResolvedPath))
            {
                throw ResourceFiles.Error(
                    path,
                    DiagnosticCodes.ResourceContentInvalid,
                    $"{Description} '{name}' platform variant '{platform}' names '{variant.DeclaredPath}', which does not exist.");
            }
        }

        var logs = platforms.Where(variants.ContainsKey).Select(platform => variants[platform].ResolvedPath).ToArray();
        return logs.Length != 0
            ? logs
            : throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceContentInvalid,
                $"{Description} '{name}' declares no platform variant the {machine} plays ({string.Join(", ", platforms.Select(platform => $"'{platform}'"))}).");
    }

    // The log a platform variant names, its path resolved against the envelope's directory. Since #2677 every variant
    // is a VGM/VGZ log.
    private static (string DeclaredPath, string ResolvedPath) Log(string path, string platform, JsonElement variant)
    {
        var format = AssetValueValidation.RequiredString(variant, "format", path, Description);
        if (!string.Equals(format, "vgm", StringComparison.OrdinalIgnoreCase))
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceContentInvalid,
                $"{Description} '{Path.GetFileName(path)}' platform variant '{platform}' must use format 'vgm' (a VGM/VGZ log of the machine's sound chip, for example recorded from an emulator); got '{format}'.");
        }

        var log = AssetValueValidation.RequiredString(variant, "path", path, Description);
        if (string.IsNullOrWhiteSpace(log))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{Description} '{Path.GetFileName(path)}' must declare string property 'path'.");
        }

        return (log, Path.GetFullPath(log, Path.GetDirectoryName(Path.GetFullPath(path))!));
    }
}
