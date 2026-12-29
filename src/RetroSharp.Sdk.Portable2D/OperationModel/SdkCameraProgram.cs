namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Portable2D camera setup or placement call collected from a program.</summary>
public abstract record SdkCameraOperation
{
    public SourceSpan Span { get; init; }

    public Sdk2DCallSite Site { get; init; } = Sdk2DCallSite.None;

    public virtual bool Equals(SdkCameraOperation? other) => other is not null && EqualityContract == other.EqualityContract;

    public override int GetHashCode() => EqualityContract.GetHashCode();
}

/// <summary>
/// A camera initialization call: the columns the camera covers, the background row its stream area starts at, and
/// the rows it names, constants every target reads before emitting the program (<see cref="SdkCameraInit.Setup"/>).
/// </summary>
public sealed record SdkCameraInitCall(int Width, int StreamY, int Height) : SdkCameraOperation
{
    internal SdkInvocation? Invocation { get; init; }

    // A repeating scene supplies both row values but keeps the call's width. Activated scenes supply all three.
    internal SourceSpan? SceneRowsAt { get; init; }

    internal SourceSpan? SceneWidthAt { get; init; }

    /// <summary>Locate the dimensions of a computed band at the scenes that supplied them, keeping any written operands.</summary>
    public SdkCameraInitCall WithSceneSources(SourceSpan widthAt, SourceSpan rowsAt) =>
        Invocation is null ? this with { SceneWidthAt = widthAt, SceneRowsAt = SceneRowsAt ?? rowsAt } : this;

    public bool Equals(SdkCameraInitCall? other) =>
        other is not null && Width == other.Width && StreamY == other.StreamY && Height == other.Height;

    public override int GetHashCode() => HashCode.Combine(Width, StreamY, Height);
}

/// <summary>
/// A call that places the camera at world position <paramref name="X"/>, <paramref name="Y"/> on the axes it
/// <paramref name="Sets"/>, both or one, leaving the other where it is (#3609). On the axes it keeps the camera
/// <paramref name="Within"/>, the follow's, it never asks for a position outside the active scene (#3654).
/// </summary>
public sealed record SdkCameraSetPositionCall(
    SdkWordExpression X,
    SdkWordExpression Y,
    ScrollAxes Sets,
    ScrollAxes Within = ScrollAxes.None) : SdkCameraOperation
{
    public SdkCameraSetPositionCall(int X, int Y, ScrollAxes Sets, ScrollAxes Within = ScrollAxes.None)
        : this(new SdkWordExpression.Constant(X), new SdkWordExpression.Constant(Y), Sets, Within)
    {
    }

    /// <summary>
    /// The axes the call may move a camera that stands at 0 on them: those it sets to a value other than the constant
    /// 0. Whether the program's camera moves on an axis at all is <see cref="SdkCameraStreamingFeatures"/>'s answer.
    /// </summary>
    public ScrollAxes Moves => Sets & ~(Zero(X, ScrollAxes.Horizontal) | Zero(Y, ScrollAxes.Vertical));

    internal ScrollAxes MovesFrom(ScrollAxes start) => Moves | (Sets & start);

    private static ScrollAxes Zero(SdkWordExpression value, ScrollAxes axis) =>
        value is SdkWordExpression.Constant { Value: 0 } ? axis : ScrollAxes.None;
}

/// <summary>A call that commits the requested camera position at the frame boundary.</summary>
public sealed record SdkCameraApplyCall(ScrollAxes Axes) : SdkCameraOperation;

public abstract record SdkCameraStreamItem
{
    public sealed record Op(SdkCameraOperation Operation) : SdkCameraStreamItem;

    public sealed record CallSubroutine(string Name) : SdkCameraStreamItem;
}

/// <summary>
/// The Portable2D camera initialization and placement calls a program holds, split into a main stream and per-shared-body
/// streams, mirroring <see cref="Sdk2DProgram"/>.
/// </summary>
public sealed record SdkCameraProgram(
    IReadOnlyList<SdkCameraStreamItem> Main,
    IReadOnlyDictionary<string, IReadOnlyList<SdkCameraStreamItem>> Subroutines)
{
    public static SdkCameraProgram Empty { get; } = new([], new Dictionary<string, IReadOnlyList<SdkCameraStreamItem>>(StringComparer.Ordinal));

    public static SdkCameraProgram FromOperations(IEnumerable<SdkCameraOperation> operations) =>
        new(operations.Select(operation => (SdkCameraStreamItem)new SdkCameraStreamItem.Op(operation)).ToArray(), Empty.Subroutines);

    public IReadOnlyList<SdkCameraOperation> InCallOrder()
    {
        var operations = new List<SdkCameraOperation>();
        Expand(Main, operations);
        return operations;
    }

    public IReadOnlyList<SdkCameraOperation> EachOnce() =>
        Main
            .Concat(Subroutines.Values.SelectMany(stream => stream))
            .OfType<SdkCameraStreamItem.Op>()
            .Select(item => item.Operation)
            .ToArray();

    public IReadOnlyList<SdkCameraInitCall> InitsInCallOrder() =>
        InCallOrder().OfType<SdkCameraInitCall>().ToArray();

    public IReadOnlyList<SdkCameraSetPositionCall> SetPositionsEachOnce() =>
        EachOnce().OfType<SdkCameraSetPositionCall>().ToArray();

    public bool HasApply => EachOnce().OfType<SdkCameraApplyCall>().Any();

    private void Expand(IReadOnlyList<SdkCameraStreamItem> stream, List<SdkCameraOperation> operations)
    {
        foreach (var item in stream)
        {
            switch (item)
            {
                case SdkCameraStreamItem.Op op:
                    operations.Add(op.Operation);
                    break;
                case SdkCameraStreamItem.CallSubroutine call:
                    if (!Subroutines.TryGetValue(call.Name, out var subroutine))
                    {
                        throw new InternalCompilerError($"SDK camera program references missing subroutine stream '{call.Name}'.");
                    }

                    Expand(subroutine, operations);
                    break;
            }
        }
    }
}
