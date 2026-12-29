namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Portable2D tile-change or collectible operation collected from a program.</summary>
public abstract record SdkTileChangeOperation(string WorldId)
{
    public SourceSpan Span { get; init; }

    public Sdk2DCallSite Site { get; init; } = Sdk2DCallSite.None;

    internal virtual SdkTileChangeOperation WithResourceNames(Func<string, string> displayName) =>
        this with { WorldId = displayName(WorldId) };
}

/// <summary>
/// Scene.Collect (#1444): collects the collectibles of kind <paramref name="KindCode"/> that the world box at
/// X, Y, <paramref name="Width"/> by <paramref name="Height"/> pixels, covers, and answers how many it took. A
/// target probes the box at <see cref="ProbeOffsets"/> each way, so every tile it covers is probed once or
/// more, sets the bit of each collectible still there whose redraw fits its queue this frame, and queues
/// the replacement tile for the cells the background shows.
/// </summary>
public sealed record SdkCollectWorldTilesCall(
    string WorldId,
    SdkWordExpression WorldX,
    int WorldXOffset,
    SdkWordExpression WorldY,
    int WorldYOffset,
    int Width,
    int Height,
    int KindCode) : SdkTileChangeOperation(WorldId)
{
    /// <summary>The largest box width or height Scene.Collect takes, in pixels.</summary>
    public const int MaxExtent = 32;

    public int KindBits => KindCode << WorldTileKinds.Shift;

    /// <summary>Where the author wrote the kind.</summary>
    internal SdkOperand KindArgument { get; init; }

    /// <summary>
    /// The offsets from a box's edge, across <paramref name="extent"/> pixels, at which the probes cover every
    /// tile of <paramref name="step"/> pixels under it, wherever the box starts: every <paramref name="step"/>
    /// pixels, and its last pixel. A world of 16x16 tiles keeps a collectible's kind in each of its 8x8 cells,
    /// so a step of 16 finds it with fewer probes.
    /// </summary>
    public static IReadOnlyList<int> ProbeOffsets(int extent, int step = 8) =>
        Enumerable.Range(0, (extent - 1) / step + 2).Select(i => Math.Min(step * i, extent - 1)).Distinct().ToArray();
}

/// <summary>
/// SetTile (#1502): changes the authored cell under the world pixel X, Y of the active world to the tile
/// the program numbers <paramref name="TileIndex"/> (<see cref="WorldTileChanges"/>), and answers 1, or 0 when
/// the change list is full, the redraw does not fit its queue this frame, the pixel is outside the world or the
/// world has no tile of that name. A number the SDK's own source computes at run time, such as the tile the scenes'
/// memory puts back in a remembered cell (#3329), is <paramref name="RuntimeTile"/> instead of
/// <paramref name="TileIndex"/>.
/// </summary>
public sealed record SdkSetWorldTileCall(
    string WorldId,
    SdkWordExpression WorldX,
    int WorldXOffset,
    SdkWordExpression WorldY,
    int WorldYOffset,
    int TileIndex,
    SdkWordExpression? RuntimeTile = null) : SdkTileChangeOperation(WorldId);

/// <summary>
/// Reads the change list entry of the authored cell under the world pixel X, Y of the active world (#4074):
/// its tile number plus 1, or 0 when the cell has no change or lies outside the active world.
/// </summary>
public sealed record SdkReadWorldTileChangeCall(
    string WorldId,
    SdkWordExpression WorldX,
    int WorldXOffset,
    SdkWordExpression WorldY,
    int WorldYOffset) : SdkTileChangeOperation(WorldId);

public sealed record SdkReadChangeListCall(string WorldId, SdkByteExpression? Index, SdkTileChangeOperationKind Kind)
    : SdkTileChangeOperation(WorldId);

public abstract record SdkTileChangeStreamItem
{
    public sealed record Op(SdkTileChangeOperation Operation) : SdkTileChangeStreamItem;

    public sealed record CallSubroutine(string Name) : SdkTileChangeStreamItem;
}

/// <summary>
/// The Portable2D tile-change and collectible operations a program holds, split into a main stream and per-shared-body
/// streams, mirroring <see cref="SdkCollisionProgram"/>.
/// </summary>
public sealed record SdkTileChangeProgram(
    IReadOnlyList<SdkTileChangeStreamItem> Main,
    IReadOnlyDictionary<string, IReadOnlyList<SdkTileChangeStreamItem>> Subroutines)
{
    public static SdkTileChangeProgram Empty { get; } = new([], new Dictionary<string, IReadOnlyList<SdkTileChangeStreamItem>>(StringComparer.Ordinal));

    public IReadOnlyList<SdkTileChangeOperation> InCallOrder()
    {
        var operations = new List<SdkTileChangeOperation>();
        Expand(Main, operations);
        return operations;
    }

    public IReadOnlyList<SdkTileChangeOperation> EachOnce() =>
        Main
            .Concat(Subroutines.Values.SelectMany(stream => stream))
            .OfType<SdkTileChangeStreamItem.Op>()
            .Select(item => item.Operation)
            .ToArray();

    /// <summary>Whether the program collects tiles with Scene.Collect.</summary>
    public bool CollectsTiles => EachOnce().OfType<SdkCollectWorldTilesCall>().Any();

    /// <summary>Whether the program reads a cell's current entry from the active scene's change list.</summary>
    public bool ReadsTileChanges => EachOnce().OfType<SdkReadWorldTileChangeCall>().Any();

    /// <summary>Whether any tile-change or collectible operation in the program reads world tile flags or kinds.</summary>
    public bool ReadsWorldFlags => CollectsTiles;

    /// <summary>Whether any tile-change or collectible operation in the program needs world map data at run time.</summary>
    public bool NeedsWorldData => CollectsTiles;

    private void Expand(IReadOnlyList<SdkTileChangeStreamItem> stream, List<SdkTileChangeOperation> operations)
    {
        foreach (var item in stream)
        {
            switch (item)
            {
                case SdkTileChangeStreamItem.Op op:
                    operations.Add(op.Operation);
                    break;
                case SdkTileChangeStreamItem.CallSubroutine call:
                    if (!Subroutines.TryGetValue(call.Name, out var subroutine))
                    {
                        throw new InternalCompilerError($"SDK tile-change program references missing subroutine stream '{call.Name}'.");
                    }

                    Expand(subroutine, operations);
                    break;
            }
        }
    }
}
