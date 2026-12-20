using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// <c>*=</c>, <c>/=</c>, <c>%=</c>, <c>&lt;&lt;=</c> and <c>&gt;&gt;=</c> are sugar for <c>target = target op value</c>:
/// the parser writes that assignment, so every later pass and every target sees the plain assignment of a
/// binary expression it already lowers, with the types, narrowing and bool rules of the long form.
/// Every part of the target is evaluated once: an index, a base or a pointer that calls or writes something is
/// first stored in a local of its own, which the statement then reads twice; one that does not is read twice
/// as it stands, which costs what the long form costs. Where the assignment is an expression, with no place for such a
/// local, its target is read twice as written, and one that calls or writes something is an error the bind reports.
/// A call that roots the target, as in <c>Count() *= 2</c> or <c>Body().x *= 2</c>, names the storage its <c>ref</c>
/// method returns (#3039): it stays where it is, and only its arguments with effects are stored first.
/// </summary>
public static class CompoundAssignmentSyntax
{
    /// <summary>Whether <paramref name="operatorSymbol"/> is one of the five.</summary>
    internal static bool Is(string operatorSymbol) => operatorSymbol is "*=" or "/=" or "%=" or "<<=" or ">>=";

    /// <summary>
    /// The statement for <c>target op= value</c>: the assignment alone, or a block that first stores the parts of the
    /// target that have effects.
    /// </summary>
    internal static StatementSyntax Statement(LValue target, string operatorSymbol, ExpressionSyntax value, string authored, string authoredTarget, SourceSpan span)
    {
        var stored = new List<StatementSyntax>();
        var pinned = Pin(target, stored, authored, authoredTarget, target.Span);
        var assignment = Desugar(pinned, operatorSymbol, value, span, stored.Count == 0 ? null : authoredTarget);
        if (stored.Count == 0)
        {
            return new ExpressionStatementSyntax(assignment);
        }

        stored.Add(new ExpressionStatementSyntax(assignment));
        return new BlockSyntax(stored);
    }

    /// <summary>
    /// The assignment for <c>target op= value</c> where it is not a statement, which has no place to store a part of
    /// its target first: the target is read twice as written, and one that calls or writes something is the error
    /// the bind reports.
    /// </summary>
    internal static AssignmentSyntax Expression(LValue target, string operatorSymbol, ExpressionSyntax value, SourceSpan span) =>
        Desugar(target, operatorSymbol, value, span);

    private static AssignmentSyntax Desugar(LValue target, string operatorSymbol, ExpressionSyntax value, SourceSpan span, string? authoredTarget = null)
    {
        // The desugared operation is the author's statement: an error about it is placed where it was written.
        return new AssignmentSyntax(
            target,
            new BinaryExpressionSyntax(target.Reading(), value, Operator.Get(AssignmentSyntax.BinaryOperatorOf(operatorSymbol)!), new CompoundForm(operatorSymbol, authoredTarget)).Mark<BinaryExpressionSyntax>(span)).Mark<AssignmentSyntax>(span);
    }

    /// <summary>
    /// Whether the statement form stores a part of the target first: whether evaluating the target once does more than
    /// read. A call that roots it, as <c>Count()</c> or <c>Body().x</c>, names storage when its method returns
    /// <c>ref</c> (#3039), so only its arguments count; such a call that names no storage is the error of the lowering
    /// of ref methods.
    /// </summary>
    public static bool StoresParts(LValue target)
    {
        var stored = new List<StatementSyntax>();
        Pin(target, stored, string.Empty, string.Empty, target.Span);
        return stored.Count > 0;
    }

    // The target with each part that has effects replaced by a local declared in stored.
    private static LValue Pin(LValue target, List<StatementSyntax> stored, string authored, string authoredTarget, SourceSpan targetSpan) => target switch
    {
        IndexLValue index => StoreIndex(index.Index, stored => index.WithIndex(stored).From(index), stored, authored, authoredTarget, targetSpan),
        MemberAccessLValue member => new MemberAccessLValue((MemberAccessSyntax)PinExpression(member.MemberAccess, stored, authored, authoredTarget, targetSpan)).From(member),
        PointerDerefLValue deref => new PointerDerefLValue(Store(deref.Expression, stored, authored, authoredTarget, targetSpan)),
        CallLValue call => new CallLValue(PinExpression(call.Call, stored, authored, authoredTarget, targetSpan)).From(call),
        _ => target,
    };

    private static ExpressionSyntax PinExpression(ExpressionSyntax expression, List<StatementSyntax> stored, string authored, string authoredTarget, SourceSpan targetSpan) => expression switch
    {
        MemberAccessSyntax member => member.With(PinExpression(member.Target, stored, authored, authoredTarget, targetSpan)).From(member),
        IndexExpressionSyntax index => StoreIndex(index.Index, stored => index.WithIndex(stored).From(index), stored, authored, authoredTarget, targetSpan),
        FunctionCall call => new FunctionCall(
            call.Name,
            call.Parameters.Select((argument, position) => position == 0 && call.HasExplicitReceiver
                ? PinExpression(argument, stored, authored, authoredTarget, targetSpan)
                : PinArgument(argument, stored, authored, authoredTarget, targetSpan)).ToList(),
            call.HasExplicitReceiver)
        {
            IsGlobal = call.IsGlobal,
            WrittenTypeArguments = call.WrittenTypeArguments,
        }.From(call).Rebuilt(call),
        QualifiedCallSyntax call => call.WithParameters(call.Parameters.Select(argument => PinArgument(argument, stored, authored, authoredTarget, targetSpan)).ToList()).From(call),
        _ => Store(expression, stored, authored, authoredTarget, targetSpan),
    };

    // An argument of a call that roots the target: its value is stored once, and a ref argument keeps naming its storage.
    private static ExpressionSyntax PinArgument(ExpressionSyntax argument, List<StatementSyntax> stored, string authored, string authoredTarget, SourceSpan targetSpan) => argument switch
    {
        NamedArgumentSyntax named => new NamedArgumentSyntax(named.Name, PinArgument(named.Expression, stored, authored, authoredTarget, targetSpan)).From(named),
        RefArgumentSyntax reference => new RefArgumentSyntax(PinExpression(reference.Target, stored, authored, authoredTarget, targetSpan)).From(reference),
        _ => Store(argument, stored, authored, authoredTarget, targetSpan),
    };

    private static ExpressionSyntax Store(ExpressionSyntax expression, List<StatementSyntax> stored, string authored, string authoredTarget, SourceSpan targetSpan) =>
        Store<ExpressionSyntax>(expression, value => value, recordsElement: false, stored, authored, authoredTarget, targetSpan);

    // The element at an index read through a local that holds the index, evaluated once, when it calls or writes something;
    // the local records that element (CompilerStorageOrigin.Element), which the bind holds as written.
    private static T StoreIndex<T>(ExpressionSyntax index, Func<ExpressionSyntax, T> element, List<StatementSyntax> stored, string authored, string authoredTarget, SourceSpan targetSpan)
        where T : Syntax =>
        Store(index, element, recordsElement: true, stored, authored, authoredTarget, targetSpan);

    // The place given the value, read through a local that holds the value, evaluated once, when it calls or writes
    // something, by the fact of no function (FunctionEffects.OfNoFunction): the parser knows none. The local stands
    // where the value is written.
    private static T Store<T>(ExpressionSyntax value, Func<ExpressionSyntax, T> place, bool recordsElement, List<StatementSyntax> stored, string authored, string authoredTarget, SourceSpan targetSpan)
        where T : Syntax
    {
        if (FunctionEffects.OfNoFunction.WritesNothing(value))
        {
            return place(value);
        }

        var name = $"$compound_{stored.Count}";
        var placed = place(new IdentifierSyntax(name).Mark<IdentifierSyntax>(value.Span));
        stored.Add(new DeclarationSyntax(DeclarationSyntax.InferredTypeName, name, Maybe<ExpressionSyntax>.None, Maybe.From(value), true)
        {
            CompilerStorage = new(authoredTarget, $"part of the target of '{authored}', evaluated once", targetSpan, Element: recordsElement ? placed : null),
        });
        return placed;
    }
}
