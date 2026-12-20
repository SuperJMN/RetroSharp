namespace RetroSharp.Parser;

public class CastSyntax : ExpressionSyntax, IWrittenType
{
    public CastSyntax(string type, ExpressionSyntax expression)
    {
        Type = type;
        Expression = expression;
    }

    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }
    public ExpressionSyntax Expression { get; }

    /// <summary>
    /// The expression the compiler wrote this cast of a constant for, such as a call whose value is a constant or a
    /// constant arm of a typed selection, so that a diagnostic quotes it as the source spells it; null for a cast the
    /// source writes.
    /// </summary>
    public ExpressionSyntax? FoldedFrom { get; init; }

    /// <summary>
    /// Whether the compiler wrote this cast for a conversion the source leaves implicit, as a reference compiler binds an
    /// implicit conversion: an argument at its parameter's type that keeps its value, such as a <c>u8</c> or a constant
    /// passed to an <c>i16</c> (#3418). An expansion keeps it wherever the parameter's type decides what a read computes,
    /// and places the argument as written where only its value is read: a comparison of two values, an element's index
    /// and a target intrinsic's operand.
    /// </summary>
    public bool IsImplicit { get; init; }

    /// <summary>A cast of another expression to the same type, implicit when this one is.</summary>
    public CastSyntax With(ExpressionSyntax expression) => new(Type, expression) { IsImplicit = IsImplicit };

    /// <summary>The expression without the implicit conversions on it (<see cref="IsImplicit"/>): what its author wrote.</summary>
    public static ExpressionSyntax AsWritten(ExpressionSyntax expression) =>
        expression is CastSyntax { IsImplicit: true } conversion ? AsWritten(conversion.Expression) : expression;

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitCast(this);
    }
}
