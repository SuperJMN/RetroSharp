namespace RetroSharp.Sdk.Portable2D.Tiled;

using System.Collections.ObjectModel;
using RetroSharp.Core;

public readonly record struct LogicalTileAnimationFrame(int LocalTileId, int DurationMilliseconds);

/// <summary>A tileset file a map names: by the path the map names it by, <paramref name="Source"/>, and its full path, <paramref name="File"/>.</summary>
public sealed record LogicalTilesetFile(string Source, string File);

public sealed class LogicalTileAnimation
{
    private readonly LogicalTileAnimationFrame[] frames;
    private readonly ReadOnlyCollection<LogicalTileAnimationFrame> readOnlyFrames;

    public LogicalTileAnimation(int rootLocalTileId, IEnumerable<LogicalTileAnimationFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        this.frames = frames.ToArray();
        if (this.frames.Length == 0)
        {
            throw new ArgumentException("A logical Tiled animation requires at least one frame.", nameof(frames));
        }

        RootLocalTileId = rootLocalTileId;
        readOnlyFrames = Array.AsReadOnly(this.frames);
    }

    public int RootLocalTileId { get; }

    public IReadOnlyList<LogicalTileAnimationFrame> Frames => readOnlyFrames;
}

// Target-neutral descriptor of a Tiled tileset. It carries the structural
// metadata and a resolved image path, but no decoded pixels and no
// target-specific tile encoding. A target backend turns these references into
// its own tile data (Game Boy 2bpp patterns, NES CHR, ...).
public sealed class LogicalTileset
{
    /// <summary>The flip and rotation bits of a Tiled gid, its top four; the rest numbers the tile.</summary>
    internal const uint TiledFlipFlagsMask = 0xF0000000;

    /// <summary>The gid of a tile of an imported map without its flip bits: the import has rejected the maps that use them.</summary>
    public static uint CleanTiledGid(uint gid) => gid & ~TiledFlipFlagsMask;

    /// <summary>The tileset that holds a tile of an imported map: the import has rejected the maps whose tiles no tileset holds.</summary>
    public static LogicalTileset FindTileset(IReadOnlyList<LogicalTileset> tilesets, uint cleanGid) =>
        TryFindTileset(tilesets, cleanGid)
        ?? throw new InternalCompilerError($"Tile gid {cleanGid} of an imported Tiled map is outside every tileset.");

    /// <summary>The tileset that holds a gid without its flip bits, or null when none does.</summary>
    public static LogicalTileset? TryFindTileset(IReadOnlyList<LogicalTileset> tilesets, uint cleanGid)
    {
        for (var i = tilesets.Count - 1; i >= 0; i--)
        {
            var tileset = tilesets[i];
            var gid = checked((int)cleanGid);
            if (gid >= tileset.FirstGid && gid < tileset.FirstGid + tileset.TileCount)
            {
                return tileset;
            }
        }

        return null;
    }

    public LogicalTileset(
        int firstGid,
        string name,
        int tileWidth,
        int tileHeight,
        int tileCount,
        int columns,
        string? imagePath,
        IReadOnlyDictionary<int, WorldTileFlags> tileFlags,
        IReadOnlyDictionary<int, LogicalTileAnimation>? tileAnimations = null,
        bool mirrorsImageX = false,
        IReadOnlyDictionary<int, string>? tileKinds = null,
        IReadOnlyDictionary<int, string>? tileNames = null,
        IReadOnlyDictionary<int, string>? collectedTiles = null,
        IReadOnlySet<int>? rememberedTiles = null)
    {
        FirstGid = firstGid;
        Name = name;
        TileWidth = tileWidth;
        TileHeight = tileHeight;
        TileCount = tileCount;
        Columns = columns;
        ImagePath = imagePath;
        TileFlags = tileFlags;
        TileAnimations = tileAnimations ?? new Dictionary<int, LogicalTileAnimation>();
        MirrorsImageX = mirrorsImageX;
        TileKinds = tileKinds ?? new Dictionary<int, string>();
        TileNames = tileNames ?? new Dictionary<int, string>();
        CollectedTiles = collectedTiles ?? new Dictionary<int, string>();
        RememberedTiles = rememberedTiles ?? new HashSet<int>();
    }

    // Where the tileset is declared, for an error about one of its tiles: its element or JSON object, in the
    // tileset file or in the map that holds it inline.
    public SourceSpan Location { get; init; }

    // Where the tileset's image is named, and where a map names the tileset file (none for an inline tileset).
    public SourceSpan ImageLocation { get; init; }

    // The image as the tileset names it, relative to its directory or rooted; empty when it names none.
    public string ImageSource { get; init; } = "";

    public SourceSpan ReferencedAt { get; init; }

    /// <summary>The file of a tileset the map names by its <c>source</c>; null for an inline tileset.</summary>
    public LogicalTilesetFile? External { get; init; }

    // Where each tile names its kind, by local tile id.
    public IReadOnlyDictionary<int, SourceSpan> TileKindLocations { get; init; } = new Dictionary<int, SourceSpan>();

    internal IReadOnlyDictionary<int, SourceSpan> NameLocations { get; init; } = new Dictionary<int, SourceSpan>();

    internal IReadOnlyDictionary<int, SourceSpan> CollectedLocations { get; init; } = new Dictionary<int, SourceSpan>();

    internal DiagnosticNote NameNote(int localId) =>
        new(NameLocations.GetValueOrDefault(localId, Location), $"tile {localId} of tileset '{Name}' named here");

    internal DiagnosticNote CollectNote(int localId) =>
        new(CollectedLocations.GetValueOrDefault(localId, KindLocation(localId)), $"collectible tile {localId} of tileset '{Name}' defined here");

    internal CompilerDiagnosticException CollectError(SourceSpan use, int localId, string message)
    {
        var note = CollectNote(localId);
        return Diagnostics.Error(use, DiagnosticCodes.ResourceContentInvalid, message)
            .WithNotes([note, .. Notes(note.Location)]);
    }

    public SourceSpan KindLocation(int localId) => TileKindLocations.GetValueOrDefault(localId, Location);

    /// <summary>
    /// An error located in the tileset's files. It lists where the tileset names its image and where a map names the
    /// tileset, so every such error leads back to the declaration that brought the file in.
    /// </summary>
    public CompilerDiagnosticException Error(SourceSpan at, string code, string message) =>
        Diagnostics.Error(at, code, message).WithNotes(Notes(at));

    /// <summary>
    /// Reads what a target makes of the tileset or its image; an error in it also points at where the tileset names the
    /// image and where the map names the tileset, as a compiler lists the includes an error came through.
    /// </summary>
    public T Explain<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (CompilerDiagnosticException error)
        {
            throw error.WithNotes(Notes(error.Diagnostics[0].Location));
        }
    }

    internal List<DiagnosticNote> Notes(SourceSpan errorAt)
    {
        var notes = new List<DiagnosticNote>();
        if (ImageLocation.Document is not null && ImageLocation.Document != errorAt.Document)
        {
            notes.Add(new DiagnosticNote(ImageLocation, $"image of tileset '{Name}' named here"));
        }

        if (ReferencedAt.Document is not null)
        {
            notes.Add(new DiagnosticNote(ReferencedAt, $"tileset '{Name}' referenced here"));
        }

        return notes;
    }

    public int FirstGid { get; }

    public uint Gid(int localTileId) => checked((uint)(FirstGid + localTileId));

    public string Name { get; }

    public int TileWidth { get; }

    public int TileHeight { get; }

    public int TileCount { get; }

    public int Columns { get; }

    // Absolute path to the tileset image, or null when the tileset declares no image.
    public string? ImagePath { get; }

    // Whether the tiles cut the image mirrored left to right: tile column c shows the mirror of the
    // image's column Columns - 1 - c. Scene.Strip mirrors its start border this way.
    public bool MirrorsImageX { get; }

    public IReadOnlyDictionary<int, WorldTileFlags> TileFlags { get; }

    public IReadOnlyDictionary<int, LogicalTileAnimation> TileAnimations { get; }

    // The game-defined tile kind each tile names with its 'kind' property, by local tile id (#1442).
    public IReadOnlyDictionary<int, string> TileKinds { get; }

    // The name each tile gives itself with its 'name' property, by local tile id (#1444).
    public IReadOnlyDictionary<int, string> TileNames { get; }

    // The name of the tile a collectible tile shows once collected, from its 'collected' property, by
    // local tile id (#1444).
    public IReadOnlyDictionary<int, string> CollectedTiles { get; }

    // The tiles whose cells their scene remembers, by local tile id: those whose 'remembered' property is true (#3329).
    public IReadOnlySet<int> RememberedTiles { get; }

    public WorldTileFlags FlagsForTile(int localId) => TileFlags.GetValueOrDefault(localId, WorldTileFlags.Empty);

    public string? KindForTile(int localId) => TileKinds.GetValueOrDefault(localId);

    public LogicalTileAnimation? AnimationForTile(int localId) => TileAnimations.GetValueOrDefault(localId);
}
