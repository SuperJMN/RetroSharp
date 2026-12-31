using System.Globalization;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Writes an expression back as source spells it, for messages that quote it. A folded constant is written as the
/// expression it was folded from. The parser keeps no parentheses, so a nested operation is parenthesised unless
/// it is the left operand of an operator of the same precedence; the language server ignores parentheses when it
/// looks the quote up. A form this writer does not know reads <c>...</c>.
/// </summary>
internal static class ExpressionSourceText
{
    public static string Write(ExpressionSyntax expression) => new Writer(spellings: null, receiver: null).Write(expression);

    /// <summary>
    /// The expression as the author of <paramref name="function"/> wrote it: a struct method names its own fields and
    /// methods alone, without the receiver the frontend gives it, and with <paramref name="spellings"/> a call, a type and
    /// a static method are spelled as source spells them, <c>counter.Next(4)</c> and <c>Geometry.Area(Shape.Square)</c>.
    /// With <paramref name="locals"/>, a local it names is written as the code it gives for it, such as the construct
    /// whose value a compiler-owned local holds.
    /// </summary>
    public static string Write(
        ExpressionSyntax expression,
        FunctionSyntax? function,
        StaticMethodSpellings? spellings = null,
        Func<string, string?>? locals = null) =>
        new Writer(spellings, HiddenReceiverOf(function), locals).Write(expression);

    /// <summary>The assigned place as the author of <paramref name="function"/> wrote it.</summary>
    public static string Write(LValue target, FunctionSyntax? function, StaticMethodSpellings? spellings = null) =>
        new Writer(spellings, HiddenReceiverOf(function)).Write(target);

    /// <summary>
    /// Whether <paramref name="expression"/>, passed with or without <c>ref</c>, is the receiver the frontend gives a
    /// struct method <paramref name="function"/>, which its author did not write.
    /// </summary>
    public static bool IsHiddenReceiver(ExpressionSyntax expression, FunctionSyntax? function) =>
        Names(expression, HiddenReceiverOf(function));

    private static bool Names(ExpressionSyntax expression, string? receiver) =>
        receiver is not null
        && (expression is RefArgumentSyntax reference ? reference.Target : expression) is IdentifierSyntax identifier
        && identifier.Identifier == receiver;

    private static string? HiddenReceiverOf(FunctionSyntax? function) =>
        function?.Parameters.FirstOrDefault() is { IsImplicitReceiver: true } receiver ? receiver.Name : null;

    // Writes with the spellings, and without the hidden receiver when there is one: a member of it, a path from it and
    // a call on it are written as the member, the rest of the path and the call alone.
    private sealed class Writer(StaticMethodSpellings? spellings, string? receiver, Func<string, string?>? locals = null)
    {
        public string Write(ExpressionSyntax expression) => expression switch
        {
            ConstantSyntax { FoldedFrom: { } source } => Write(source),
            CastSyntax { FoldedFrom: { } source } => Write(source),
            CastSyntax { IsImplicit: true } conversion => Write(conversion.Expression),
            ConstantSyntax constant => Convert.ToString(constant.Value, CultureInfo.InvariantCulture) ?? "...",
            IdentifierSyntax identifier => spellings?.SpellType(identifier.Identifier) ?? Variable(identifier.Identifier),
            MemberAccessSyntax { Target: IdentifierSyntax target } member when target.Identifier == receiver => member.Member,
            MemberAccessSyntax member => $"{WriteParenthesisedOperation(member.Target)}.{member.Member}",
            IndexExpressionSyntax index => $"{Write(index.Base)}[{Write(index.Index)}]",
            CastSyntax cast => $"({Type(cast.Type)}){WriteParenthesisedOperation(cast.Expression)}",
            NamedArgumentSyntax named => $"{named.Name}: {Write(named.Expression)}",
            RefArgumentSyntax reference => $"ref {Write(reference.Target)}",
            UnaryExpressionSyntax unary => $"{unary.OperatorSymbol}{WriteParenthesisedOperation(unary.Operand)}",
            SizeOfSyntax sizeOf => $"sizeof({Type(sizeOf.Type)})",
            OffsetOfSyntax offsetOf => $"offsetof({Type(offsetOf.Type)}, {offsetOf.Field})",
            CountOfSyntax countOf => $"countof({Write(countOf.Base)})",
            FunctionCall { MissingVariant: { } missing } => missing.Written,
            FunctionCall call when call.HasExplicitReceiver && call.Parameters.Any() => Names(call.Parameters.First(), receiver)
                ? $"{Method(call)}({Arguments(call.Parameters.Skip(1))})"
                : $"{WriteParenthesisedOperation(call.Parameters.First())}.{Method(call)}({Arguments(call.Parameters.Skip(1))})",
            FunctionCall call => $"{spellings?.Spell(call.Name) ?? call.Name}({Arguments(call.Parameters)})",
            QualifiedCallSyntax call => $"{WriteParenthesisedOperation(call.Receiver)}.{call.Method}({Arguments(call.Parameters)})",
            BinaryExpressionSyntax { Compound: { } form } compound =>
                $"{form.AuthoredTarget ?? Write(compound.Left)} {form.Symbol} {Write(compound.Right)}",
            BinaryExpressionSyntax binary =>
                $"{WriteOperand(binary.Left, binary.Operator.Precedence, right: false)} {binary.Operator.Symbol} {WriteOperand(binary.Right, binary.Operator.Precedence, right: true)}",
            ConditionalExpressionSyntax conditional =>
                $"{WriteParenthesisedOperation(conditional.Condition)} ? {WriteParenthesisedOperation(conditional.WhenTrue)} : {WriteParenthesisedOperation(conditional.WhenFalse)}",
            AssignmentSyntax assignment => $"{Write(assignment.Left)} {assignment.OperatorSymbol} {Write(assignment.Right)}",
            StructInitializerSyntax { Type: { } type } => $"{Type(type)} {{ ... }}",
            PostfixMutationSyntax postfix => $"{Write(postfix.Target)}{postfix.OperatorSymbol}",
            // No source spells it: the bindings, then the expression that reads them.
            BoundArgumentsExpressionSyntax { Bindings.Count: 0 } bound => Write(bound.Expression),
            BoundArgumentsExpressionSyntax bound => $"({string.Join("; ", bound.Bindings.Select(WriteStatement))}; {Write(bound.Expression)})",
            _ => "...",
        };

        private string WriteStatement(StatementSyntax statement) => statement switch
        {
            DeclarationSyntax { Initialization.HasValue: true } declaration => $"{Type(declaration.Type)} {declaration.Name} = {Write(declaration.Initialization.Value)}",
            DeclarationSyntax declaration => $"{Type(declaration.Type)} {declaration.Name}",
            ExpressionStatementSyntax expression => Write(expression.Expression),
            _ => statement.GetType().Name,
        };

        public string Write(LValue target) => target switch
        {
            IdentifierLValue identifier => Variable(identifier.Identifier),
            MemberAccessLValue member => Write(member.MemberAccess),
            IndexLValue index => $"{Write(index.Base)}[{Write(index.Index)}]",
            _ => "...",
        };

        private string Type(string type) => spellings?.TypeName(type) ?? type;

        private string Method(FunctionCall call) => spellings?.ReceiverMethodName(call.Name) ?? call.Name;

        private string Arguments(IEnumerable<ExpressionSyntax> arguments) => string.Join(", ", arguments.Select(Write));

        private string Variable(string name) => locals?.Invoke(name) ?? spellings?.SpellVariable(name) ?? name;

        private string WriteOperand(ExpressionSyntax operand, int precedence, bool right) =>
            !right && Unfolded(operand) is BinaryExpressionSyntax nested && nested.Operator.Precedence == precedence
                ? Write(operand)
                : WriteParenthesisedOperation(operand);

        private string WriteParenthesisedOperation(ExpressionSyntax expression) =>
            Unfolded(expression) is BinaryExpressionSyntax or ConditionalExpressionSyntax or AssignmentSyntax ? $"({Write(expression)})" : Write(expression);

        private static ExpressionSyntax Unfolded(ExpressionSyntax expression) =>
            expression switch
            {
                ConstantSyntax { FoldedFrom: { } source } => Unfolded(source),
                CastSyntax { FoldedFrom: { } source } => Unfolded(source),
                _ => expression,
            };
    }
}
