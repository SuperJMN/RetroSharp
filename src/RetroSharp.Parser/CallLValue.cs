namespace RetroSharp.Parser;

/// <summary>
/// A call written as an assignment target, as <c>Count() = 3</c> or <c>Count()++</c>: the storage a <c>ref</c> method
/// returns (#3039). The lowering of ref methods writes it as that storage; any other call is no storage, an error.
/// </summary>
public sealed class CallLValue(ExpressionSyntax call) : LValue
{
    public ExpressionSyntax Call { get; } = call;

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitCallLValue(this);
}
