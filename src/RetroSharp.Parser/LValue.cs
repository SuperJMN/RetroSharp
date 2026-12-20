using RetroSharp.Core;

namespace RetroSharp.Parser;

public abstract class LValue : Syntax
{
    /// <summary>The expression that reads what the target holds, written where the target is, through the same names.</summary>
    public ExpressionSyntax Reading() => this switch
    {
        IdentifierLValue identifier => new IdentifierSyntax(identifier.Identifier).Mark<ExpressionSyntax>(Span),
        IndexLValue index => index.Read().Mark<ExpressionSyntax>(Span),
        MemberAccessLValue member => member.MemberAccess,
        PointerDerefLValue deref => new UnaryExpressionSyntax("*", deref.Expression).Mark<ExpressionSyntax>(Span),
        CallLValue call => call.Call,
        _ => throw new InternalCompilerError($"Unsupported assignment target '{GetType().Name}'."),
    };
}
