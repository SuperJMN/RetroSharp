namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Parser;

/// <summary>
/// The calls of an expression that stand inside no other call of it, in the order the expression evaluates them: what
/// a walk that follows emission reads of an expression form it gives no meaning of its own, such as a field of an
/// element chosen by a call. Each call's arguments are the reader's to walk.
/// </summary>
internal sealed class SdkOutermostCalls : SyntaxWalker
{
    private readonly List<FunctionCall> calls = [];

    public static IReadOnlyList<FunctionCall> In(ISyntax expression)
    {
        var walk = new SdkOutermostCalls();
        walk.Visit(expression);
        return walk.calls;
    }

    protected override void VisitFunctionCall(FunctionCall node) => calls.Add(node);
}
