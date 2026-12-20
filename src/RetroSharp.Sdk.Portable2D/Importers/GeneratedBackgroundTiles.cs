namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The background tiles a target's map importer makes from tileset pictures, in tile order from the first one after
/// the target's own: each distinct pattern takes one tile, which every cell that shows it shares, an empty pattern is
/// tile 0, and a reserved pattern takes a tile no other pattern shares. No tile is left from <c>endTile</c> on.
/// <para>
/// A target whose cells select a palette by their tile's number (#4157) also takes tiles of an upper range, numbered
/// down from <c>endTile</c>: a pattern of that range shares tiles only with the range's own. The two ranges meet
/// wherever they have grown to, and no tile is left once they do.
/// </para>
/// </summary>
public sealed class GeneratedBackgroundTiles(int firstTile, int endTile = 256)
{
    private readonly Dictionary<(bool Upper, string Pattern), int> tiles = [];
    private readonly List<byte[]> lower = [];

    // The upper range from its end down: upper[j] is tile endTile - 1 - j.
    private readonly List<byte[]> upper = [];

    /// <summary>The patterns of the lower range's tiles, in tile order from the first.</summary>
    public byte[] Data => lower.SelectMany(pattern => pattern).ToArray();

    /// <summary>The lower range's next tile.</summary>
    public int LowerNext => firstTile + lower.Count;

    /// <summary>The upper range's first tile: <c>endTile</c> while it has none.</summary>
    public int UpperFirst => endTile - upper.Count;

    /// <summary>The patterns of the upper range's tiles, in tile order from <see cref="UpperFirst"/>.</summary>
    public byte[] UpperData => Enumerable.Reverse(upper).SelectMany(pattern => pattern).ToArray();

    /// <summary>A tile of its own for the pattern; null when no tile is left.</summary>
    public int? Reserve(byte[] pattern) => Reserve([pattern], upper: false);

    /// <summary>
    /// Tiles of their own for <paramref name="patterns"/>, consecutive in their order, from the lower or the upper
    /// range: the first of them, or null when no tiles are left.
    /// </summary>
    public int? Reserve(IReadOnlyList<byte[]> patterns, bool upper)
    {
        if (firstTile + lower.Count + this.upper.Count + patterns.Count > endTile)
        {
            return null;
        }

        if (!upper)
        {
            var first = firstTile + lower.Count;
            lower.AddRange(patterns);
            return first;
        }

        this.upper.AddRange(patterns.Reverse());
        return UpperFirst;
    }

    /// <summary>The tile that shows the pattern, a new one when none does yet; null when no tile is left.</summary>
    public int? TileFor(byte[] pattern) => TileFor(pattern, upper: false);

    /// <summary>
    /// The tile of the lower or the upper range that shows the pattern, a new one when none does yet; null when no tile
    /// is left. An empty pattern is tile 0 in either.
    /// </summary>
    public int? TileFor(byte[] pattern, bool upper)
    {
        if (pattern.All(value => value == 0))
        {
            return 0;
        }

        var key = (upper, Convert.ToHexString(pattern));
        if (tiles.TryGetValue(key, out var existing))
        {
            return existing;
        }

        if (Reserve([pattern], upper) is not { } tile)
        {
            return null;
        }

        tiles.Add(key, tile);
        return tile;
    }
}
