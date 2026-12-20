namespace RetroSharp.Cli.Tests;

using RetroSharp.AI.Host;

/// <summary>
/// The files of the catalog a CLI build wrote beside a ROM, <c>&lt;rom&gt;.ai-catalog</c>, by their path in it, kept once the
/// build's output is gone, to be written again where a test needs the catalog.
/// </summary>
internal sealed record BuiltCatalog(IReadOnlyDictionary<string, byte[]> Files)
{
    /// <summary>The catalog beside the ROM at <paramref name="rom"/>, read whole.</summary>
    public static BuiltCatalog BesideRom(string rom)
    {
        var catalog = rom + AIGameBundle.CatalogSuffix;
        return new BuiltCatalog(Directory.GetFiles(catalog, "*", SearchOption.AllDirectories).ToDictionary(
            file => Path.GetRelativePath(catalog, file).Replace(Path.DirectorySeparatorChar, '/'),
            File.ReadAllBytes,
            StringComparer.Ordinal));
    }

    /// <summary>Writes the catalog's files in <paramref name="directory"/> and returns its path.</summary>
    public string WriteTo(string directory)
    {
        foreach (var (path, bytes) in Files)
        {
            var file = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }

        return directory;
    }
}
