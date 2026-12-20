namespace RetroSharp.AI.Mcp;

using System.Collections.Immutable;
using System.IO.Compression;
using RetroSharp.AI.Host;

/// <summary>
/// The games a user of the service registered: each a game bundle (<see cref="AIGameBundle"/>) in the subdirectory of
/// <see cref="Root"/> named after the game, all of them held by <see cref="Catalog"/>, which the user's consoles share,
/// but for the stored games it cannot hold (<see cref="Unreadable"/>). A registration or a removal changes the directory
/// and the catalog together, one at a time, and a refused one changes neither: the consoles serve the change on their
/// next request, with no restart.
/// </summary>
public sealed class McpGameRegistry
{
    private readonly SemaphoreSlim turn = new(1, 1);
    private ImmutableSortedDictionary<string, string> unreadable;

    /// <summary>A registry of the games of <paramref name="catalog"/>, which registers the next ones in <paramref name="root"/>.</summary>
    public McpGameRegistry(string root, AIGameCatalog catalog)
        : this(root, catalog, ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal))
    {
    }

    private McpGameRegistry(string root, AIGameCatalog catalog, ImmutableSortedDictionary<string, string> unreadable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(catalog);
        Root = Path.GetFullPath(root);
        Catalog = catalog;
        this.unreadable = unreadable;
    }

    /// <summary>The directory of the games, one subdirectory each.</summary>
    public string Root { get; }

    /// <summary>The games, as the user's consoles recognize them.</summary>
    public AIGameCatalog Catalog { get; }

    /// <summary>
    /// The games stored in <see cref="Root"/> that the catalog cannot hold, by name, each with the reason, such as a game an
    /// older build of the service registered: no console serves them until a registration replaces them.
    /// </summary>
    public ImmutableSortedDictionary<string, string> Unreadable => Volatile.Read(ref unreadable);

    /// <summary>
    /// The registry of the games in <paramref name="directory"/>, made when it is not there: an empty directory is an
    /// empty catalog. What a registration cut short left there (a subdirectory whose name starts with '.') is deleted. A
    /// stored game the catalog cannot hold, a bundle <see cref="AIGameBundle.Load"/> refuses or one whose <c>buildId</c> a
    /// game before it by name has, is <see cref="Unreadable"/>, and <paramref name="log"/> says which and why.
    /// </summary>
    public static McpGameRegistry Open(string directory, TextWriter log)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(log);
        var root = Directory.CreateDirectory(Path.GetFullPath(directory)).FullName;
        foreach (var left in Directory.GetDirectories(root).Where(path => Path.GetFileName(path).StartsWith('.')))
        {
            Directory.Delete(left, recursive: true);
        }

        var catalog = new AIGameCatalog([]);
        var unreadable = ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);
        foreach (var game in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
        {
            try
            {
                catalog.Put(AIGameBundle.Load(game));
            }
            catch (AIHostException ex)
            {
                var name = Path.GetFileName(game);
                unreadable = unreadable.Add(name, ex.Message);
                log.WriteLine($"[retrosharp-ai-mcp] Game '{name}' in {root} is not served: {ex.Message} Register it again with PUT /games/{name}.");
            }
        }

        return new McpGameRegistry(root, catalog, unreadable);
    }

    /// <summary>
    /// Whether <paramref name="name"/> can name a game: letters, digits, '.', '-' and '_', starting with a letter or a
    /// digit, such as the ROM's file name <c>emberwick-ai.gb</c>.
    /// </summary>
    public static bool IsGameName(string name) =>
        name.Length is > 0 and <= 100
        && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    /// <summary>
    /// Registers as <paramref name="name"/> the bundle <paramref name="archive"/> carries, a zip archive of the bundle's
    /// directory, replacing the game of that name, an <see cref="Unreadable"/> one too. Throws an
    /// <see cref="AIHostException"/> saying why, and changes nothing, for a name that cannot name a game, an archive that is
    /// not a zip archive or holds an entry outside the bundle, a bundle <see cref="AIGameBundle.Load"/> refuses, or one
    /// whose <c>buildId</c> another game has.
    /// </summary>
    public async Task<AIGameBundle> RegisterAsync(string name, Stream archive, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(archive);
        if (!IsGameName(name))
        {
            throw new AIConfigurationException(
                $"A game's name is letters, digits, '.', '-' and '_', starting with a letter or a digit, such as 'emberwick-ai.gb'; read '{name}'.");
        }

        // The request's body is read whole and asynchronously: a zip archive is read from its end.
        using var buffer = new MemoryStream();
        await archive.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;

        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        var staging = Path.Combine(Root, $".{name}.incoming");
        var older = Path.Combine(Root, $".{name}.older");
        try
        {
            DeleteIfThere(staging);
            Extract(buffer, staging);
            var target = Path.Combine(Root, name);
            var bundle = AIGameBundle.Load(staging) with { Root = target };
            Catalog.RequireRoomFor(bundle);
            DeleteIfThere(older);
            if (Directory.Exists(target))
            {
                Directory.Move(target, older);
            }

            Directory.Move(staging, target);
            Catalog.Put(bundle);
            Volatile.Write(ref unreadable, unreadable.Remove(name));
            return bundle;
        }
        finally
        {
            DeleteIfThere(staging);
            DeleteIfThere(older);
            turn.Release();
        }
    }

    /// <summary>Removes the game named <paramref name="name"/>, an <see cref="Unreadable"/> one too; false when there is none.</summary>
    public async Task<bool> RemoveAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!IsGameName(name))
        {
            return false;
        }

        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stored = unreadable.ContainsKey(name);
            if (!Catalog.Remove(name) && !stored)
            {
                return false;
            }

            Volatile.Write(ref unreadable, unreadable.Remove(name));

            var older = Path.Combine(Root, $".{name}.older");
            DeleteIfThere(older);
            Directory.Move(Path.Combine(Root, name), older);
            Directory.Delete(older, recursive: true);
            return true;
        }
        finally
        {
            turn.Release();
        }
    }

    // Writes the archive's files into the directory, made for them, refusing an entry that would leave it or that cannot
    // be written there, such as a file where an earlier entry wrote a directory.
    private static void Extract(Stream archive, string directory)
    {
        var root = Directory.CreateDirectory(directory).FullName;
        try
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                var path = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!AIGameBundle.IsInside(root, path))
                {
                    throw new AIConfigurationException($"The archive holds '{entry.FullName}', which is outside the bundle.");
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    if (!path.EndsWith(Path.DirectorySeparatorChar))
                    {
                        entry.ExtractToFile(path, overwrite: true);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new AIConfigurationException($"The archive holds '{entry.FullName}', which cannot be written in the bundle: {ex.Message}", ex);
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new AIConfigurationException($"A game is registered with a zip archive of its bundle's directory, and the body is not one: {ex.Message}", ex);
        }
    }

    private static void DeleteIfThere(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
