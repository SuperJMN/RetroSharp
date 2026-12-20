namespace RetroSharp.Sdk.Plugin;

/// <summary>
/// What a post-link sidecar holds (<see cref="SdkPluginProgramAnalysis.DeclareSidecar"/>): text, which the host writes as
/// the file <c>&lt;rom-file-name&gt;&lt;suffix&gt;</c>, or files, which it writes in the directory
/// <c>&lt;rom-file-name&gt;&lt;suffix&gt;</c>, replacing whatever that directory held.
/// </summary>
public sealed class SdkPluginSidecar
{
    private SdkPluginSidecar(string? text, IReadOnlyList<SdkPluginSidecarFile>? files)
    {
        Text = text;
        Files = files;
    }

    /// <summary>The text of a sidecar file; null for a directory.</summary>
    public string? Text { get; }

    /// <summary>The files of a sidecar directory, in the order the plugin gave them; null for a file.</summary>
    public IReadOnlyList<SdkPluginSidecarFile>? Files { get; }

    /// <summary>A sidecar file holding <paramref name="text"/>.</summary>
    public static SdkPluginSidecar OfText(string text) =>
        new(text ?? throw new SdkPluginContractException("Sidecar text cannot be null."), null);

    /// <summary>
    /// A sidecar directory holding <paramref name="files"/>: each path once, compared without case, as file systems may,
    /// and none inside the path of another, which is a file. Any other is a <see cref="SdkPluginContractException"/>.
    /// </summary>
    public static SdkPluginSidecar OfFiles(IEnumerable<SdkPluginSidecarFile> files)
    {
        if (files is null)
        {
            throw new SdkPluginContractException("Sidecar files cannot be null.");
        }

        var list = files.ToArray();
        if (list.Any(file => file is null))
        {
            throw new SdkPluginContractException("A sidecar file cannot be null.");
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in list)
        {
            if (!paths.Add(file.Path))
            {
                throw new SdkPluginContractException($"Sidecar file '{file.Path}' is given more than once.");
            }
        }

        foreach (var file in list)
        {
            var segments = file.Path.Split('/');
            for (var count = 1; count < segments.Length; count++)
            {
                var directory = string.Join('/', segments[..count]);
                if (paths.Contains(directory))
                {
                    throw new SdkPluginContractException($"Sidecar file '{file.Path}' lies inside '{directory}', which is a file.");
                }
            }
        }

        return new SdkPluginSidecar(null, list);
    }
}

/// <summary>
/// A file of a sidecar directory (<see cref="SdkPluginSidecar.OfFiles"/>), at <see cref="Path"/> in it: its
/// <see cref="Text"/>, or a copy of a file of the project, <see cref="Source"/>, by its full path, as
/// <see cref="SdkPluginProgramAnalysis.ProjectFile"/> gives it, which the host reads as the build reads its inputs, so the
/// build's record of its inputs names it.
/// </summary>
public sealed class SdkPluginSidecarFile
{
    private SdkPluginSidecarFile(string path, string? text, string? source)
    {
        Path = Checked(path);
        Text = text;
        Source = source;
    }

    /// <summary>Where the file is in the directory: segments separated by <c>/</c>.</summary>
    public string Path { get; }

    /// <summary>The file's text; null for a copy.</summary>
    public string? Text { get; }

    /// <summary>The full path of the file it copies; null for text.</summary>
    public string? Source { get; }

    /// <summary>
    /// A file of text at <paramref name="path"/>: segments separated by <c>/</c>, none empty, <c>.</c> or <c>..</c>, with
    /// no character a file name forbids; any other path is a <see cref="SdkPluginContractException"/>.
    /// </summary>
    public static SdkPluginSidecarFile OfText(string path, string text) =>
        new(path, text ?? throw new SdkPluginContractException($"Sidecar file '{path}' has null text."), null);

    /// <summary>
    /// A copy, at <paramref name="path"/> (as <see cref="OfText"/> takes it), of the file at the full path
    /// <paramref name="source"/>.
    /// </summary>
    public static SdkPluginSidecarFile CopyOf(string path, string source) =>
        new(path, null, source is not null && System.IO.Path.IsPathFullyQualified(source)
            ? source
            : throw new SdkPluginContractException($"Sidecar file '{path}' copies '{source}', which is no full path."));

    private static string Checked(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw new SdkPluginContractException("Sidecar file path cannot be empty.");
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment is "" or "." or "..")
            {
                throw new SdkPluginContractException($"Sidecar file path '{path}' has an empty, '.' or '..' segment.");
            }

            if (segment.IndexOfAny(SdkPluginFileNames.InvalidCharacters) >= 0 || segment.Any(char.IsControl))
            {
                throw new SdkPluginContractException($"Sidecar file path '{path}' contains characters not allowed in a file name.");
            }
        }

        return path;
    }
}

/// <summary>What a file name the host writes for a plugin may not hold, on any system the build runs on.</summary>
internal static class SdkPluginFileNames
{
    public static readonly char[] InvalidCharacters = ['/', '\\', ':', '*', '?', '"', '<', '>', '|', .. System.IO.Path.GetInvalidFileNameChars()];
}
