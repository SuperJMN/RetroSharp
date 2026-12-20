using RetroSharp.Core;

namespace RetroSharp.Parser;

public class AssignmentSyntax : ExpressionSyntax
{
    public AssignmentSyntax(LValue left, ExpressionSyntax right)
        : this(left, "=", right)
    {
    }

    public AssignmentSyntax(LValue left, string operatorSymbol, ExpressionSyntax right)
    {
        Left = left;
        OperatorSymbol = operatorSymbol;
        Right = right;
    }

    public LValue Left { get; }
    public string OperatorSymbol { get; }
    public ExpressionSyntax Right { get; }

    /// <summary>The binary operator a compound assignment's symbol applies (<c>+</c> for <c>+=</c>); null for any other.</summary>
    public static string? BinaryOperatorOf(string operatorSymbol) => operatorSymbol switch
    {
        "+=" => "+",
        "-=" => "-",
        "*=" => "*",
        "/=" => "/",
        "%=" => "%",
        "&=" => "&",
        "|=" => "|",
        "^=" => "^",
        "<<=" => "<<",
        ">>=" => ">>",
        _ => null,
    };

    /// <summary>
    /// What a compound assignment <c>x op= v</c> stores, <c>x op v</c>, read from its target and written where the
    /// assignment is, as the compound (<see cref="CompoundForm"/>), so an error about it quotes and places what the
    /// author wrote; null for a plain assignment.
    /// </summary>
    public BinaryExpressionSyntax? LongForm() =>
        BinaryOperatorOf(OperatorSymbol) is { } symbol
            ? new BinaryExpressionSyntax(Left.Reading(), Right, Operator.Get(symbol), new CompoundForm(OperatorSymbol, null)).From(this)
            : null;

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitAssignment(this);
    }
}
