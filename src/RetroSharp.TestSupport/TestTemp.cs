namespace RetroSharp.TestSupport;

/// <summary>
/// This test process's own temporary directory, made on first use and deleted when the process exits, so test processes
/// that run at once, such as two sessions' gates, never write or read each other's files (#4623).
/// </summary>
internal static class TestTemp
{
    private static readonly Lazy<string> Root = new(() =>
    {
        var root = System.IO.Directory.CreateTempSubdirectory("retrosharp-tests-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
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

    /// <summary>The directory <paramref name="name"/> inside this process's temporary directory, created.</summary>
    public static string Directory(string name) => System.IO.Directory.CreateDirectory(Path.Combine(Root.Value, name)).FullName;
}
