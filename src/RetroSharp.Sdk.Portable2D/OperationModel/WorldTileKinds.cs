namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// Game-defined tile kinds (#1442) share the byte of a world cell's <see cref="WorldTileFlags"/>:
/// the collision flags keep bits 0..2 and the kind's code takes bits 3..7. Code 0 is no kind, so a
/// world carries at most 31 kinds. The code of a kind is its position in the game's
/// <c>enum TileKind</c>, whose first member is <c>None</c>.
/// </summary>
public static class WorldTileKinds
{
    /// <summary>The bit where a cell's kind code starts.</summary>
    public const int Shift = 3;

    /// <summary>The bits of a cell's byte that hold its kind code.</summary>
    public const int Mask = 0xF8;

    /// <summary>The most kinds a game declares, besides <c>None</c>.</summary>
    public const int MaxKinds = Mask >> Shift;

    /// <summary>The member of <c>TileKind</c> that marks a cell with no kind, code 0.</summary>
    public const string NoKind = "None";

    /// <summary>The flags byte of a cell with <paramref name="flags"/> and the kind of <paramref name="code"/>.</summary>
    public static WorldTileFlags With(WorldTileFlags flags, int code)
    {
        if (code is < 0 or > MaxKinds)
        {
            throw new ArgumentOutOfRangeException(nameof(code), code, $"A tile kind code is 0..{MaxKinds}.");
        }

        return flags | (WorldTileFlags)(code << Shift);
    }

    // The importer has already diagnosed undeclared names.
    internal static int CodeOf(IReadOnlyList<string> tileKinds, string kind)
    {
        for (int i = 0; i < tileKinds.Count; i++)
            if (tileKinds[i] == kind) return i;
        return 0;
    }

    /// <summary>The kind code a cell's byte carries, 0 when it has none.</summary>
    public static int CodeOf(WorldTileFlags flags) => ((int)flags & Mask) >> Shift;
}
