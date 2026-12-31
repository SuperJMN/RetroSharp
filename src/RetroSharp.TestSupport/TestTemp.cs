namespace RetroSharp.TestSupport;

/// <summary>
/// This test process's own temporary directory, made on first use and deleted when the process exits, so test processes
/// that run at once, such as two sessions' gates, never write or read each other's files (#4623). A test host killed
/// before it ends its deletion leaves the rest to suite.py, which deletes the temporary directory of the whole run (#133).
/// BannedSymbols.txt keeps every other way to the temporary directory out of the test projects.
/// </summary>
internal static class TestTemp
{
    private static readonly Lazy<string> ProcessDirectory = new(() =>
    {
#pragma warning disable RS0030 // The test projects' one temporary directory, and the one handler that deletes it.
        var root = System.IO.Directory.CreateTempSubdirectory("retrosharp-tests-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
#pragma warning restore RS0030
        {
            try
            {
                System.IO.Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // A file a child process still holds stays behind; the process's results do not depend on it.
            }
        };
        return root;
    });

    private static int created;

    /// <summary>
    /// This process's temporary directory, for a path that only has to be outside the checkout: every test shares it, so
    /// a test that writes takes a <see cref="NewDirectory"/>.
    /// </summary>
    public static string Root => ProcessDirectory.Value;

    /// <summary>The directory <paramref name="name"/> inside this process's temporary directory, created, which every caller that gives its name shares.</summary>
    public static string Directory(string name) => System.IO.Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    /// <summary>A new, empty directory for its caller alone, whose name starts with <paramref name="name"/>.</summary>
    public static DirectoryInfo NewDirectory(string name) =>
        System.IO.Directory.CreateDirectory(Path.Combine(Root, $"{name}-{Interlocked.Increment(ref created)}"));

    /// <summary>
    /// The path <paramref name="name"/>, not created, that the processes of a run of suite.py share, for what one of them
    /// builds and the others reuse. The run deletes it; outside suite.py it stays in the machine's temporary directory.
    /// </summary>
#pragma warning disable RS0030 // suite.py makes the temporary directory of its processes the run's.
    public static string OfRun(string name) => Path.Combine(Path.GetTempPath(), name);
#pragma warning restore RS0030
}
