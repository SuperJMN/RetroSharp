namespace RetroSharp.AI.Host;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// A memory note, and <paramref name="Game"/>, the number of the game it is about. <paramref name="Id"/> numbers a lasting
/// memory, by which a later note replaces it; a detail has none.
/// </summary>
public sealed record EpisodicMemoryEntry(
    DateTimeOffset Timestamp,
    string Note,
    int Game,
    string? Tag = null,
    int? Id = null);

/// <summary>
/// The memory of game <paramref name="Game"/>, archived when the next game began for <paramref name="Reason"/>: its notes
/// (<paramref name="Entries"/>), its lasting memories and its opinion of the player.
/// </summary>
public sealed record EpisodicMemoryArchive(
    int Game,
    DateTimeOffset ArchivedAt,
    string Reason,
    IReadOnlyList<EpisodicMemoryEntry> Entries,
    IReadOnlyList<EpisodicMemoryEntry> Lasting,
    string? Opinion);

public sealed record EpisodicMemoryStoreOptions
{
    public int MaxEntries { get; init; } = 50;

    /// <summary>The lasting memories a game keeps at most: a lasting note beyond them names those it replaces.</summary>
    public int MaxLasting { get; init; } = 20;

    public int MaxArchives { get; init; } = 10;
}

/// <summary>
/// Persistent JSON episodic memory store with bounded history, by game. <see cref="Game"/> numbers the game being played,
/// from 1; <see cref="BeginGame"/>, which the runtime calls for each event that starts a new game
/// (<see cref="AIGameEvent.StartsNewGame"/>), archives its memory and moves to the next. A game's memory holds its notes,
/// the details, of which it keeps the last <see cref="EpisodicMemoryStoreOptions.MaxEntries"/>; its lasting memories,
/// which never fade: a lasting note made while they are full is refused until it names those it replaces (#4739); and the
/// opinion of the player, one line rewritten whole. A note or an opinion names the game it is about, so one made after a
/// new game began about the game before joins that game's archive (#4346).
/// </summary>
public sealed class EpisodicMemoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string? filePath;
    private readonly EpisodicMemoryStoreOptions options;
    private readonly IAIHostClock clock;
    private readonly object sync = new();
    private readonly List<EpisodicMemoryArchive> archives = [];
    private GameMemory current = new();
    private int game = 1;

    // The id of the next lasting memory: one counter for the store, so that an id never names two memories.
    private int nextId = 1;

    public EpisodicMemoryStore(
        string? filePath = null,
        EpisodicMemoryStoreOptions? options = null,
        IAIHostClock? clock = null)
    {
        this.filePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        this.options = options ?? new EpisodicMemoryStoreOptions();
        this.clock = clock ?? SystemAIHostClock.Instance;

        if (this.options.MaxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxEntries must be positive.");
        }

        if (this.options.MaxLasting <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxLasting must be positive.");
        }

        if (this.options.MaxArchives < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxArchives cannot be negative.");
        }

        if (this.filePath is not null && File.Exists(this.filePath))
        {
            LoadFromDisk();
        }
    }

    /// <summary>The number of the game being played, from 1.</summary>
    public int Game
    {
        get
        {
            lock (sync)
            {
                return game;
            }
        }
    }

    /// <summary>The lasting memories a game keeps at most.</summary>
    public int LastingLimit => options.MaxLasting;

    /// <summary>The opinion of the player in the game being played, until one is given.</summary>
    public string? Opinion
    {
        get
        {
            lock (sync)
            {
                return current.Opinion;
            }
        }
    }

    /// <summary>
    /// Adds a note about <paramref name="game"/>: the game being played, or an earlier one whose archive the store still
    /// keeps. Any other game is refused with an <see cref="ArgumentException"/> naming the games it keeps. A
    /// <paramref name="lasting"/> note joins the game's lasting memories, with an id of its own. The lasting memories
    /// <paramref name="replaces"/> names, by id, go as the note joins: the note keeps what should stay of them. A lasting
    /// note the full list has no room for, or an id the game's lasting memories do not hold, is refused with an
    /// <see cref="ArgumentException"/>, and nothing changes.
    /// </summary>
    public EpisodicMemoryEntry Add(string note, int game, string? tag = null, bool lasting = false, IReadOnlyList<int>? replaces = null)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            throw new ArgumentException("Memory note cannot be empty.", nameof(note));
        }

        lock (sync)
        {
            return Change(game, memory =>
            {
                var replaced = replaces?.Distinct().ToList() ?? [];
                var unknown = replaced.Where(id => !memory.Lasting.Any(entry => entry.Id == id)).ToList();
                if (unknown.Count > 0)
                {
                    var held = memory.Lasting.Count == 0 ? "none" : string.Join(", ", memory.Lasting.Select(entry => entry.Id));
                    throw new ArgumentException(
                        $"'replaces' names lasting memories of game {game}, and {string.Join(", ", unknown)} is not one of them (its ids: {held}).",
                        nameof(replaces));
                }

                if (lasting && memory.Lasting.Count - replaced.Count >= options.MaxLasting)
                {
                    throw new ArgumentException(
                        $"The lasting memories of game {game} are full ({options.MaxLasting}): to keep this note, name in 'replaces' the ids of those it takes the place of, saying in it what should stay of them.",
                        nameof(lasting));
                }

                memory.Lasting.RemoveAll(entry => replaced.Contains(entry.Id!.Value));
                var entry = new EpisodicMemoryEntry(
                    clock.UtcNow,
                    note.Trim(),
                    game,
                    string.IsNullOrWhiteSpace(tag) ? null : tag.Trim(),
                    lasting ? nextId++ : null);
                if (lasting)
                {
                    memory.Lasting.Add(entry);
                }
                else
                {
                    memory.Entries.Add(entry);
                    while (memory.Entries.Count > options.MaxEntries)
                    {
                        memory.Entries.RemoveAt(0);
                    }
                }

                return entry;
            });
        }
    }

    /// <summary>
    /// Rewrites the opinion of the player in <paramref name="game"/>, which the store keeps as <see cref="Add"/> says, and
    /// returns it as kept.
    /// </summary>
    public string SetOpinion(string opinion, int game)
    {
        if (string.IsNullOrWhiteSpace(opinion))
        {
            throw new ArgumentException("The opinion cannot be empty.", nameof(opinion));
        }

        lock (sync)
        {
            return Change(game, memory => memory.Opinion = opinion.Trim());
        }
    }

    /// <summary>The notes of the game being played, the details, oldest first.</summary>
    public IReadOnlyList<EpisodicMemoryEntry> List()
    {
        lock (sync)
        {
            return [.. current.Entries];
        }
    }

    /// <summary>The lasting memories of the game being played, oldest first.</summary>
    public IReadOnlyList<EpisodicMemoryEntry> ListLasting()
    {
        lock (sync)
        {
            return [.. current.Lasting];
        }
    }

    public IReadOnlyList<EpisodicMemoryArchive> GetArchives()
    {
        lock (sync)
        {
            return [.. archives];
        }
    }

    /// <summary>
    /// Ends the game being played, as an event that starts a new game names <paramref name="reason"/>: archives its memory,
    /// even empty, so a late note about it still has a place, and moves to the next game, whose number it returns. The
    /// archive of an earlier game with an empty memory goes then, so such games never push out one with a memory.
    /// </summary>
    public int BeginGame(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Archive reason cannot be empty.", nameof(reason));
        }

        lock (sync)
        {
            archives.RemoveAll(archive => archive.Entries.Count == 0 && archive.Lasting.Count == 0 && archive.Opinion is null);
            if (options.MaxArchives > 0)
            {
                archives.Add(current.Archive(game, clock.UtcNow, reason.Trim()));
                while (archives.Count > options.MaxArchives)
                {
                    archives.RemoveAt(0);
                }
            }

            current = new GameMemory();
            game++;
            SaveToDiskLocked();
            return game;
        }
    }

    /// <summary>Clears the memory of the game being played and, with <paramref name="includeArchives"/>, the archives.</summary>
    public void Clear(bool includeArchives = false)
    {
        lock (sync)
        {
            current = new GameMemory();
            if (includeArchives)
            {
                archives.Clear();
            }

            SaveToDiskLocked();
        }
    }

    // Runs a change on the memory of the game: the one being played, or an archived one, then saves it. A change that throws
    // leaves the memory as it was.
    private T Change<T>(int game, Func<GameMemory, T> change)
    {
        if (game == this.game)
        {
            var changed = new GameMemory(current.Entries, current.Lasting, current.Opinion);
            var result = change(changed);
            current = changed;
            SaveToDiskLocked();
            return result;
        }

        var index = archives.FindIndex(archive => archive.Game == game);
        if (index < 0)
        {
            var kept = string.Join(", ", archives.Select(archive => archive.Game).Append(this.game));
            throw new ArgumentException(
                $"A note is about a game the memory keeps (games {kept}); game {game} is not one of them. The game being played is game {this.game}.",
                nameof(game));
        }

        var archive = archives[index];
        var memory = new GameMemory(archive.Entries, archive.Lasting, archive.Opinion);
        var archivedResult = change(memory);
        archives[index] = memory.Archive(archive.Game, archive.ArchivedAt, archive.Reason);
        SaveToDiskLocked();
        return archivedResult;
    }

    private void LoadFromDisk()
    {
        string json;
        try
        {
            json = File.ReadAllText(filePath!);
        }
        catch (IOException ex)
        {
            throw new AIMemoryStoreException($"Failed to read episodic memory file '{filePath}': {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new AIMemoryStoreException($"Access denied reading episodic memory file '{filePath}': {ex.Message}", ex);
        }

        MemoryStoreDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<MemoryStoreDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new AIMemoryStoreException($"Malformed episodic memory JSON in '{filePath}': {ex.Message}", ex);
        }

        if (doc is null)
        {
            return;
        }

        if (doc.Game < 1)
        {
            throw new AIMemoryStoreException($"Episodic memory '{filePath}' has no game number: 'game' must be 1 or more.");
        }

        game = doc.Game;
        nextId = Math.Max(1, doc.NextId);
        current = new GameMemory((doc.Entries ?? []).TakeLast(options.MaxEntries), doc.Lasting ?? [], doc.Opinion);
        if (doc.Archives is not null && options.MaxArchives > 0)
        {
            archives.AddRange(doc.Archives.TakeLast(options.MaxArchives).Select(archive => archive with
            {
                Entries = archive.Entries ?? [],
                Lasting = archive.Lasting ?? [],
            }));
        }
    }

    private void SaveToDiskLocked()
    {
        if (filePath is null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        var payload = JsonSerializer.Serialize(
            new MemoryStoreDocument(game, nextId, current.Entries, current.Lasting, current.Opinion, archives),
            JsonOptions) + "\n";
        var tempPath = Path.Combine(directory ?? ".", $".mem-{Guid.NewGuid():N}.tmp");
        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(tempPath, payload);
            File.Move(tempPath, filePath, overwrite: true);
        }
        catch (IOException ex)
        {
            throw new AIMemoryStoreException($"Failed to persist episodic memory to '{filePath}': {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new AIMemoryStoreException($"Access denied persisting episodic memory to '{filePath}': {ex.Message}", ex);
        }
    }

    // A game's memory: its notes, its lasting memories and its opinion of the player.
    private sealed class GameMemory
    {
        public GameMemory()
        {
        }

        public GameMemory(IEnumerable<EpisodicMemoryEntry> entries, IEnumerable<EpisodicMemoryEntry> lasting, string? opinion)
        {
            Entries = [.. entries];
            Lasting = [.. lasting];
            Opinion = opinion;
        }

        public List<EpisodicMemoryEntry> Entries { get; } = [];

        public List<EpisodicMemoryEntry> Lasting { get; } = [];

        public string? Opinion { get; set; }

        public EpisodicMemoryArchive Archive(int game, DateTimeOffset archivedAt, string reason) =>
            new(game, archivedAt, reason, [.. Entries], [.. Lasting], Opinion);
    }

    private sealed record MemoryStoreDocument(
        int Game,
        int NextId,
        IReadOnlyList<EpisodicMemoryEntry>? Entries,
        IReadOnlyList<EpisodicMemoryEntry>? Lasting,
        string? Opinion,
        IReadOnlyList<EpisodicMemoryArchive>? Archives);
}
