namespace RetroSharp.TestSupport;

/// <summary>Finds the repository checkout the tests run from.</summary>
internal static class TestRepository
{
    public static string Root() => Root(new DirectoryInfo(AppContext.BaseDirectory));

    public static string Root(DirectoryInfo start)
    {
        for (var directory = start; directory is not null; directory = directory.Parent)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "RetroSharp.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"Could not find the repository root from '{start.FullName}'.");
    }

    public static string Path(string relative) => System.IO.Path.Combine(Root(), relative);

    public static string File(string relative) =>
        System.IO.File.Exists(Path(relative)) ? Path(relative) : throw new FileNotFoundException($"Could not find repository file '{relative}'.");

    public static string Directory(string relative) =>
        System.IO.Directory.Exists(Path(relative)) ? Path(relative) : throw new DirectoryNotFoundException($"Could not find repository directory '{relative}'.");
}
