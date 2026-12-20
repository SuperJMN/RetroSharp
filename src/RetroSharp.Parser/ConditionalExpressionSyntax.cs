namespace RetroSharp.Parser;

public class ConditionalExpressionSyntax : ExpressionSyntax
{
    public ConditionalExpressionSyntax(ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse)
    {
        Condition = condition;
        WhenTrue = whenTrue;
        WhenFalse = whenFalse;
    }

    public ExpressionSyntax Condition { get; }
    public ExpressionSyntax WhenTrue { get; }
    public ExpressionSyntax WhenFalse { get; }

    /// <summary>
    /// Whether the value of <see cref="WhenTrue"/> converts to the type the selection computes in, as the type rule gives
    /// them once the program is typed: it is a typed value of another type than the selection's, such as a u8 in a u16
    /// selection or either arm of the i16 that holds an i8 and a u8. False before, and for an untyped constant, which
    /// takes the selection's type. Such an arm does not stand in for the selection.
    /// </summary>
    public bool WhenTrueConverts { get; init; }

    /// <summary>Whether the value of <see cref="WhenFalse"/> converts to the selection's type, as <see cref="WhenTrueConverts"/> says.</summary>
    public bool WhenFalseConverts { get; init; }

    /// <summary>
    /// The integer type of the value of <see cref="WhenTrue"/>, as the type rule gives it once the program is typed, when
    /// it is a typed value of one; null before, and for any other value, such as an untyped constant. A selection kept
    /// for its type, whose constant condition excludes the arm, keeps of the arm only this (ConstantFolder).
    /// </summary>
    public string? WhenTrueType { get; init; }

    /// <summary>The integer type of the value of <see cref="WhenFalse"/>, as <see cref="WhenTrueType"/> says.</summary>
    public string? WhenFalseType { get; init; }

    /// <summary>
    /// The arm a constant condition selects, true for <see cref="WhenTrue"/>, in a selection the fold keeps for its type
    /// with nothing of the other arm but that arm's type (ConstantFolder); null in any other selection. A target emits
    /// of such a selection only the arm it names, as the selection's value: the other arm holds no code. A pass that
    /// rebuilds the selection may drop this, and the selection is then emitted whole; none but the fold sets it.
    /// </summary>
    public bool? Selects { get; init; }

    /// <summary>The same selection over other parts, whose arms convert as these do and have their types.</summary>
    public ConditionalExpressionSyntax With(ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse) =>
        new(condition, whenTrue, whenFalse)
        {
            WhenTrueConverts = WhenTrueConverts,
            WhenFalseConverts = WhenFalseConverts,
            WhenTrueType = WhenTrueType,
            WhenFalseType = WhenFalseType,
            Selects = Selects,
        };

    /// <summary>The same selection, of which a constant condition selects one arm and the other is only its type (<see cref="Selects"/>).</summary>
    public ConditionalExpressionSyntax Selecting(bool whenTrue) =>
        new(Condition, WhenTrue, WhenFalse)
        {
            WhenTrueConverts = WhenTrueConverts,
            WhenFalseConverts = WhenFalseConverts,
            WhenTrueType = WhenTrueType,
            WhenFalseType = WhenFalseType,
            Selects = whenTrue,
        };

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitConditionalExpression(this);
    }
}
