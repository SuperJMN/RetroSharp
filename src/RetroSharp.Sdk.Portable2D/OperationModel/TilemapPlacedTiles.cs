namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// The tileset tiles a program's <c>tilemap_set</c> and <c>tilemap_fill</c> calls may place (#2368), by tile number:
/// a tile's ID as Tiled shows it, its gid less one, the tilesets of a map counting on from each other. They are the
/// constant tile numbers of every call, or every tile of a scene's tilesets when a call computes its tile at run time;
/// none when the program makes no call. Each entry carries the author's call span so refusals land on the call.
/// </summary>
public sealed class TilemapPlacedTiles
{
    private readonly IReadOnlyDictionary<int, SourceSpan>? numbers;
    private readonly SourceSpan firstCall;
    private readonly SourceSpan dynamicCall;

    private TilemapPlacedTiles(IReadOnlyDictionary<int, SourceSpan>? numbers, SourceSpan firstCall, SourceSpan dynamicCall)
    {
        this.numbers = numbers;
        this.firstCall = firstCall;
        this.dynamicCall = dynamicCall;
    }

    /// <summary>The calls the diagnostics name.</summary>
    public const string Calls = "Tilemap.Set or Tilemap.Fill";

    /// <summary>A program that places no tile.</summary>
    public static TilemapPlacedTiles None { get; } = new(new Dictionary<int, SourceSpan>(), default, default);

    /// <summary>
    /// A program with a call that computes its tile at run time, located at <paramref name="firstCall"/> (the first
    /// placing call) and <paramref name="dynamicCall"/> (the first call that computes its tile at run time).
    /// </summary>
    public static TilemapPlacedTiles All(SourceSpan firstCall, SourceSpan dynamicCall) =>
        new(null, firstCall, dynamicCall);

    /// <summary>Whether the program places no tile.</summary>
    public bool IsEmpty => numbers is { Count: 0 };

    /// <summary>Whether any tilemap call may place a tile number at or above <paramref name="tile"/>.</summary>
    public bool MayPlaceAtOrAbove(int tile) => numbers is null || numbers.Keys.Any(number => number >= tile);

    /// <summary>
    /// A program whose calls place the constant tiles in <paramref name="numbers"/>, each with the first call that
    /// places it, and <paramref name="firstCall"/> the first placing call of the program.
    /// </summary>
    public static TilemapPlacedTiles Of(IReadOnlyDictionary<int, SourceSpan> numbers, SourceSpan firstCall) =>
        new(new Dictionary<int, SourceSpan>(numbers), firstCall, firstCall);

    /// <summary>The gids of the tiles of <paramref name="logical"/>'s tilesets the program may place, in order.</summary>
    public IEnumerable<uint> Gids(LogicalTiledMap logical) =>
        Enumerable.Range(0, TableLength(logical))
            .Where(number => numbers is null || numbers.ContainsKey(number))
            .Select(number => (uint)(number + 1))
            .Where(gid => logical.Tilesets.Any(tileset => gid >= tileset.FirstGid && gid < tileset.FirstGid + tileset.TileCount));

    /// <summary>
    /// The table of the scene <paramref name="logical"/>, named <paramref name="displayName"/>: for each tile number the
    /// program may place, the target's tiles that show it, one per background cell of the scene's tiles, which
    /// <paramref name="tilesFor"/> gives for a tile's gid, or null when the target has no room left for it; null when
    /// the program places no tile. A number no tileset of the scene holds shows tile 0. Stops the build on tiles the
    /// target has no room for, which it names, with <paramref name="room"/>, the target's background tiles.
    /// </summary>
    public SceneTileTable? TableFor(LogicalTiledMap logical, string displayName, string room, Func<uint, IReadOnlyList<int>?> tilesFor)
    {
        if (IsEmpty)
        {
            return null;
        }

        var scale = logical.Geometry.TileScaleX;
        if (scale != logical.Geometry.TileScaleY)
        {
            var error = Diagnostics.Error(
                firstCall,
                DiagnosticCodes.SdkOperationTarget,
                $"{Calls} places square tiles, and scene '{displayName}' is drawn with {logical.Geometry.TileScaleX * 8}x{logical.Geometry.TileScaleY * 8}-pixel tiles; draw it with square tiles.");
            throw logical.MapAt.Document is null
                ? error
                : error.WithNotes([new DiagnosticNote(logical.MapAt, $"scene '{displayName}' tile size defined here")]);
        }

        var count = TableLength(logical);
        var table = new byte[count * scale * scale];
        var unplaced = new List<int>();
        foreach (var gid in Gids(logical))
        {
            if (tilesFor(gid) is { } tiles)
            {
                for (var cell = 0; cell < tiles.Count; cell++)
                {
                    table[(cell * count) + (int)gid - 1] = checked((byte)tiles[cell]);
                }
            }
            else
            {
                unplaced.Add((int)gid - 1);
            }
        }

        if (unplaced.Count != 0)
        {
            var at = numbers is not null && numbers.TryGetValue(unplaced[0], out var placedAt) ? placedAt : dynamicCall;
            var error = Diagnostics.Error(
                at,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Scene '{displayName}' has no room for tiles {string.Join(", ", unplaced)}, which {Calls} may place: with the tiles its map draws they pass {room}.{Cost}");
            throw logical.WorldLayerAt.Document is null
                ? error
                : error.WithNotes([new DiagnosticNote(logical.WorldLayerAt, $"scene '{displayName}' defined here")]);
        }

        return new SceneTileTable(table, scale);
    }

    /// <summary>
    /// For a build error on scenes whose tiles do not fit: the sentences that say which tiles the calls load in each
    /// scene beside those its map draws, and what to write instead; empty when the program places no tile.
    /// </summary>
    public string Cost => IsEmpty
        ? string.Empty
        : numbers is null
            ? $" A {Calls} call computes its tile at run time, so every tile of each scene's tilesets loads beside the tiles its map draws. Place tiles with constant tile numbers, so that only those load, or draw the scenes with smaller tilesets."
            : $" Tiles {string.Join(", ", numbers.Keys.Order())}, which {Calls} places, load in each scene beside the tiles its map draws. Place fewer tiles, or draw the scenes with fewer tiles.";

    // The numbers a scene's table holds: every tile of its tilesets, or up to the highest constant, at most 256.
    private int TableLength(LogicalTiledMap logical) => numbers is null
        ? Math.Min(256, logical.Tilesets.Select(tileset => tileset.FirstGid + tileset.TileCount - 1).DefaultIfEmpty(0).Max())
        : Math.Clamp(numbers.Keys.DefaultIfEmpty(-1).Max() + 1, 0, 256);
}
