namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Portable2D world or camera collision query collected from a program.</summary>
public abstract record SdkCollisionOperation(string WorldId)
{
    public SourceSpan Span { get; init; }

    public Sdk2DCallSite Site { get; init; } = Sdk2DCallSite.None;

    internal virtual SdkCollisionOperation WithResourceNames(Func<string, string> displayName) => this;
}

/// <summary>Inclusive horizontal extent (0 to 255) and flags for an original-map run.</summary>
public sealed record SdkWorldRun(SdkByteExpression Last, SdkByteExpression Mask);

/// <summary>A world-pixel box query (hit or hit-top).</summary>
public sealed record SdkWorldAabbCall(
    string WorldId,
    SdkWordExpression WorldX,
    int WorldXOffset,
    SdkWordExpression WorldY,
    int WorldYOffset,
    SdkAabbExtent Width,
    int Height,
    WorldTileFlags Flags,
    bool HitTop) : SdkCollisionOperation(WorldId)
{
    public SdkWorldRun? Run { get; init; }

    internal override SdkCollisionOperation WithResourceNames(Func<string, string> displayName) =>
        this with { WorldId = displayName(WorldId), Width = Width.WithResourceNames(displayName) };
}

/// <summary>A camera-relative box query (hit or hit-top).</summary>
public sealed record SdkCameraAabbCall(
    string WorldId,
    SdkWordExpression ScreenX,
    SdkWordExpression WorldY,
    int WorldYOffset,
    SdkAabbExtent Width,
    int Height,
    WorldTileFlags Flags,
    bool HitTop) : SdkCollisionOperation(WorldId)
{
    internal SdkInvocation? Invocation { get; init; }

    public SdkCameraAabbCall(
        string WorldId,
        int ScreenX,
        SdkWordExpression WorldY,
        int Width,
        int Height,
        WorldTileFlags Flags,
        bool HitTop)
        : this(WorldId, new SdkWordExpression.Constant(ScreenX), WorldY, 0, new SdkAabbExtent.Constant(Width), Height, Flags, HitTop)
    {
    }

    public SdkCameraAabbCall(
        string WorldId,
        SdkWordExpression ScreenX,
        SdkWordExpression WorldY,
        int Width,
        int Height,
        WorldTileFlags Flags,
        bool HitTop)
        : this(WorldId, ScreenX, WorldY, 0, new SdkAabbExtent.Constant(Width), Height, Flags, HitTop)
    {
    }

    internal override SdkCollisionOperation WithResourceNames(Func<string, string> displayName) =>
        this with { WorldId = displayName(WorldId), Width = Width.WithResourceNames(displayName) };
}

/// <summary>
/// Reads the game-defined tile kinds of a box of 8x8 cells.
/// For a 1x1 box (<see cref="IsOneCell"/>) the low byte answers that cell's kind; for any other box the high byte
/// marks which of the first <see cref="RowsAnswered"/> rows hold a kind and the low byte gives the earliest column.
/// </summary>
public sealed record SdkWorldTileKindScanCall(
    string WorldId,
    SdkWordExpression Left,
    SdkWordExpression Top,
    SdkByteExpression Columns,
    SdkByteExpression Rows) : SdkCollisionOperation(WorldId)
{
    /// <summary>The rows of a box the answer's high byte reports; a taller box asks again from its ninth row.</summary>
    public const int RowsAnswered = 8;

    /// <summary>Whether the box is known at compile time to be the single cell under Left, Top.</summary>
    public bool IsOneCell => Columns is SdkByteExpression.Constant { Value: 1 } && Rows is SdkByteExpression.Constant { Value: 1 };

    internal override SdkCollisionOperation WithResourceNames(Func<string, string> displayName) =>
        this with { WorldId = displayName(WorldId) };
}

/// <summary>Game Boy byte-pixel tile flags read.</summary>
public sealed record SdkWorldTileFlagsCall(
    string WorldId,
    SdkByteExpression WorldX,
    SdkByteExpression WorldY) : SdkCollisionOperation(WorldId)
{
    public SdkWorldTileFlagsCall(string WorldId, int WorldX, int WorldY)
        : this(WorldId, new SdkByteExpression.Constant(WorldX), new SdkByteExpression.Constant(WorldY))
    {
    }

    internal override SdkCollisionOperation WithResourceNames(Func<string, string> displayName) =>
        this with { WorldId = displayName(WorldId) };
}

public abstract record SdkCollisionStreamItem
{
    public sealed record Op(SdkCollisionOperation Operation) : SdkCollisionStreamItem;

    public sealed record CallSubroutine(string Name) : SdkCollisionStreamItem;
}

/// <summary>
/// The Portable2D world and camera collision queries a program holds, split into a main stream and per-shared-body
/// streams, mirroring <see cref="SdkCameraProgram"/>.
/// </summary>
public sealed record SdkCollisionProgram(
    IReadOnlyList<SdkCollisionStreamItem> Main,
    IReadOnlyDictionary<string, IReadOnlyList<SdkCollisionStreamItem>> Subroutines)
{
    public static SdkCollisionProgram Empty { get; } = new([], new Dictionary<string, IReadOnlyList<SdkCollisionStreamItem>>(StringComparer.Ordinal));

    public static SdkCollisionProgram FromOperations(IEnumerable<SdkCollisionOperation> operations) =>
        new(operations.Select(operation => (SdkCollisionStreamItem)new SdkCollisionStreamItem.Op(operation)).ToArray(), Empty.Subroutines);

    public IReadOnlyList<SdkCollisionOperation> InCallOrder()
    {
        var operations = new List<SdkCollisionOperation>();
        Expand(Main, operations);
        return operations;
    }

    public IReadOnlyList<SdkCollisionOperation> EachOnce() =>
        Main
            .Concat(Subroutines.Values.SelectMany(stream => stream))
            .OfType<SdkCollisionStreamItem.Op>()
            .Select(item => item.Operation)
            .ToArray();

    /// <summary>Whether the program asks any camera-relative box query.</summary>
    public bool HasCameraQueries => EachOnce().OfType<SdkCameraAabbCall>().Any();

    /// <summary>Whether any collision operation in the program reads world tile flags or kinds.</summary>
    public bool ReadsWorldFlags => EachOnce().Count != 0;

    /// <summary>Whether any collision operation in the program reads world tiles.</summary>
    public bool NeedsWorldData => EachOnce().Count != 0;

    private void Expand(IReadOnlyList<SdkCollisionStreamItem> stream, List<SdkCollisionOperation> operations)
    {
        foreach (var item in stream)
        {
            switch (item)
            {
                case SdkCollisionStreamItem.Op op:
                    operations.Add(op.Operation);
                    break;
                case SdkCollisionStreamItem.CallSubroutine call:
                    if (!Subroutines.TryGetValue(call.Name, out var subroutine))
                    {
                        throw new InternalCompilerError($"SDK collision program references missing subroutine stream '{call.Name}'.");
                    }

                    Expand(subroutine, operations);
                    break;
            }
        }
    }
}
