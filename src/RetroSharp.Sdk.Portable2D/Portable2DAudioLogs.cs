namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>The logs a target plays of Portable2D's music and sound effect assets.</summary>
public static class Portable2DAudioLogs
{
    /// <summary>
    /// The logs of a music asset in the log form that the target <paramref name="targetName"/> names plays, whose logs are
    /// those of <paramref name="platforms"/>, in its order of preference (<see cref="PlatformAssetPathResolver.Logs"/>) from
    /// <paramref name="path"/>, the declared path resolved; an error at its declaration when there is none.
    /// </summary>
    public static IReadOnlyList<string> MusicLogs(SdkPluginMusicAssetResourceDeclaration music, string path, string targetName, IReadOnlyList<string> platforms) =>
        AudioLogs(music.Span, $"Music asset '{music.Handle.Name}'", music.DeclaredPath, path, targetName, platforms);

    /// <summary>The logs of a sound effect asset the target plays, as <see cref="MusicLogs"/> says.</summary>
    public static IReadOnlyList<string> SoundEffectLogs(SoundEffectAssetDeclaration soundEffect, string path, string targetName, IReadOnlyList<string> platforms) =>
        AudioLogs(soundEffect.Span, $"SFX asset '{soundEffect.Handle.Name}'", soundEffect.DeclaredPath, path, targetName, platforms);

    // The logs the target plays of an audio asset, what as its error names it, or an error that names the files the target
    // reads, as the declaration names its directory, and the variants found that only other platforms' logs are. A path
    // that is no VGM/VGZ log is the target's to reject for its format, which is the error to fix first.
    private static IReadOnlyList<string> AudioLogs(SourceSpan at, string what, string declaredPath, string path, string targetName, IReadOnlyList<string> platforms)
    {
        if (!VgmImporter.IsVgm(path))
        {
            return [path];
        }

        var logs = PlatformAssetPathResolver.Logs(path, platforms);
        if (logs.Count != 0)
        {
            return logs;
        }

        string Declared(string file) => Path.Combine(Path.GetDirectoryName(declaredPath) ?? string.Empty, Path.GetFileName(file)).Replace('\\', '/');
        string Quoted(string file) => $"'{file}'";
        var accepted = platforms.Select(platform => PlatformAssetPathResolver.VariantPath(declaredPath, platform)).Append(declaredPath)
            .Distinct(StringComparer.Ordinal)
            .Select(Quoted)
            .ToList();
        // With no log the target plays, every variant found is another platform's.
        var found = PlatformAssetPathResolver.Variants(path).Select(file => Quoted(Declared(file))).ToList();
        var message = $"{what} has no log the {targetName} plays; add {string.Join(", ", accepted[..^1])} or {accepted[^1]}.";
        throw Diagnostics.Error(at, DiagnosticCodes.PluginSourceError, found.Count == 0
            ? message
            : $"{message} Found {string.Join(", ", found)}, which the {targetName} does not play.");
    }
}
