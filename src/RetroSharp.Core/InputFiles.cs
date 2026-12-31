namespace RetroSharp.Core;

/// <summary>
/// The one way the compiler reads a file: every read notes the file's full path in the recording in effect, as every
/// open in clang goes through its <c>FileManager</c>, which <c>-MD</c> listens to, and every read in Roslyn's
/// <c>CommonCompiler</c> notes its <c>/touchedfiles</c>. Clang and Roslyn pass their listener along; here the readers
/// are static helpers that target and SDK code reach from deep inside a build (a PNG, a Tiled map, a VGM log), so the
/// recording is ambient: <see cref="Record"/> opens it around one build, and it follows that build into any task it
/// starts and no other. With no recording in effect, a read notes nothing. <c>BannedSymbols.InputFiles.txt</c> bans
/// every other read in the projects of the CLI's build.
/// </summary>
public static class InputFiles
{
    private static readonly AsyncLocal<Recording?> Current = new();

    // The reads every other one in the CLI's build goes through: the ban is for the code that would read past them.
#pragma warning disable RS0030
    public static byte[] ReadAllBytes(string path)
    {
        Note(path);
        return File.ReadAllBytes(path);
    }

    public static string ReadAllText(string path)
    {
        Note(path);
        return File.ReadAllText(path);
    }

    public static FileStream OpenRead(string path)
    {
        Note(path);
        return File.OpenRead(path);
    }
#pragma warning restore RS0030

    /// <summary>Notes, until it is disposed, every file read in this flow of execution, in the recording it opens inside too.</summary>
    public static Recording Record() => Current.Value = new Recording(Current.Value);

    private static void Note(string path) => Current.Value?.Add(Path.GetFullPath(path));

    /// <summary>The files read while it was in effect, by full path.</summary>
    public sealed class Recording : IDisposable
    {
        private readonly HashSet<string> paths = new(StringComparer.Ordinal);
        private readonly Recording? outer;

        internal Recording(Recording? outer) => this.outer = outer;

        /// <summary>Each file read, once, in ordinal order.</summary>
        public IReadOnlyList<string> Paths
        {
            get
            {
                lock (paths)
                {
                    return paths.Order(StringComparer.Ordinal).ToArray();
                }
            }
        }

        public void Dispose() => Current.Value = outer;

        internal void Add(string path)
        {
            lock (paths)
            {
                paths.Add(path);
            }

            outer?.Add(path);
        }
    }
}
