using System.Text;

namespace RetroSharp.Cli;

/// <summary>
/// Resolves output paths (project-relative and default extensions) and writes compiled bytes,
/// sidecar text or a sidecar's directory to disk, creating parent directories as needed.
/// </summary>
internal static class BuildOutputWriter
{
    internal static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    internal static string? ResolveProjectOutputPath(string projectDirectory, string? outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return null;
        }

        return Path.IsPathRooted(outputPath)
            ? Path.GetFullPath(outputPath)
            : Path.GetFullPath(Path.Combine(projectDirectory, outputPath));
    }

    internal static void WriteBytes(string outputPath, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(outputPath, bytes);
    }

    internal static void WriteText(string outputPath, string text)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(outputPath, text, Utf8);
    }

    /// <summary>
    /// Makes <paramref name="directory"/> hold <paramref name="files"/> alone, each at its <c>/</c>-separated path in it,
    /// replacing whatever the directory, or a file of its path, held.
    /// </summary>
    internal static void ReplaceDirectory(string directory, IReadOnlyList<(string Path, byte[] Bytes)> files)
    {
        Remove(directory);
        Directory.CreateDirectory(directory);
        foreach (var (path, bytes) in files)
        {
            WriteBytes(Path.Combine(directory, path.Replace('/', Path.DirectorySeparatorChar)), bytes);
        }
    }

    /// <summary>Puts a staged output, a file or a directory, at its final path, replacing what was there.</summary>
    internal static void MoveIntoPlace(string staged, string final)
    {
        if (Directory.Exists(staged))
        {
            Remove(final);
            Directory.Move(staged, final);
        }
        else
        {
            File.Move(staged, final, overwrite: true);
        }
    }

    /// <summary>Deletes the file or the directory at <paramref name="path"/>, if any.</summary>
    internal static void Remove(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    internal static string DefaultOutputPath(RetroSharpBuildInput buildInput, string extension)
    {
        const string projectSuffix = ".retrosharp.json";
        var fileName = Path.GetFileName(buildInput.PrimaryPath);
        if (fileName.EndsWith(projectSuffix, StringComparison.OrdinalIgnoreCase))
        {
            var directory = Path.GetDirectoryName(buildInput.PrimaryPath);
            var outputName = fileName[..^projectSuffix.Length] + extension;
            return string.IsNullOrEmpty(directory) ? outputName : Path.Combine(directory, outputName);
        }

        return Path.ChangeExtension(buildInput.PrimaryPath, extension);
    }

    internal static string SidecarOutputPath(string romOutputPath, string suffix) =>
        romOutputPath + suffix;
}
