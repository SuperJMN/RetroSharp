namespace RetroSharp.Parser;

public class ParameterSyntax : Syntax, IWrittenType
{
    public ParameterSyntax(string type, string name)
        : this(type, name, Maybe<ExpressionSyntax>.None, false, false)
    {
    }

    public ParameterSyntax(string type, string name, Maybe<ExpressionSyntax> defaultValue, bool isReceiver = false, bool isRef = false, bool isImplicitReceiver = false)
    {
        Type = type;
        Name = name;
        DefaultValue = defaultValue;
        IsReceiver = isReceiver || isImplicitReceiver;
        IsRef = isRef;
        IsImplicitReceiver = isImplicitReceiver;
    }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitParameter(this);
    }

    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }
    public string Name { get; }
    public Maybe<ExpressionSyntax> DefaultValue { get; }

    /// <summary>
    /// The fixed array length written after the parameter name, as <c>u8 buffer[N]</c> or <c>ref u8 dst[4]</c>;
    /// none for a non-array parameter.
    /// </summary>
    public Maybe<ExpressionSyntax> ArrayLength { get; init; } = Maybe<ExpressionSyntax>.None;
    public bool IsReceiver { get; }
    public bool IsRef { get; }

    /// <summary>
    /// The attributes written before the parameter, as <c>[tile_name] i16 tile</c>: data the language keeps and does
    /// not interpret, which the SDK reads before type checking.
    /// </summary>
    public IReadOnlyList<AttributeSyntax> Attributes { get; init; } = [];

    /// <summary>
    /// The receiver a struct method takes without the author naming it, whose fields its body names alone, so a
    /// message quotes them without it.
    /// </summary>
    public bool IsImplicitReceiver { get; }
    public bool IsByRef => IsRef;

    /// <summary>
    /// The value function whose value this parameter receives, by its lowered name: the frontend lowers a value
    /// function computed by statements to a <c>void</c> one whose last parameter, a <c>ref</c> one of the function's
    /// type, each of its returns stores (#3825). Null for every parameter an author writes.
    /// </summary>
    public string? ResultOf { get; init; }

    /// <summary>
    /// Whether every call must supply this parameter as a value decided at compile time: it cannot live in a
    /// run-time local, stays substituted as written where each call expands, and keeps its function out of a body
    /// emitted once.
    /// </summary>
    public bool IsCompileTime { get => isCompileTime; init => isCompileTime = value; }

    private bool isCompileTime;

    /// <summary>The parameter decided at compile time or not, every other datum its own.</summary>
    public ParameterSyntax WithCompileTime(bool isCompileTime)
    {
        if (isCompileTime == IsCompileTime)
        {
            return this;
        }

        var copy = (ParameterSyntax)Copy();
        copy.isCompileTime = isCompileTime;
        return copy;
    }
}
