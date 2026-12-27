using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static class SwitchExpressionValidator
{
    public static IEnumerable<Diagnostic> Validate(SwitchExpressionSyntax switchExpression)
    {
        if (!IsSimpleSubject(switchExpression.Subject))
        {
            yield return Invalid(switchExpression.Subject.Span, "switch expression subject must be a simple value expression so lowering cannot re-evaluate a call or side effect.");
        }

        if (!switchExpression.DefaultValue.HasValue)
        {
            yield return RequireDefault(switchExpression);
        }
    }

    internal static Diagnostic RequireDefault(SwitchExpressionSyntax switchExpression) =>
        Invalid(switchExpression.Span, "switch expression requires a default arm");

    private static Diagnostic Invalid(SourceSpan at, string message) =>
        Diagnostics.At(at, DiagnosticCodes.InvalidSwitchExpression, message);

    internal static bool IsSimpleSubject(ExpressionSyntax expression)
    {
        return expression switch
        {
            ConstantSyntax => true,
            IdentifierSyntax => true,
            MemberAccessSyntax memberAccess => IsSimpleSubject(memberAccess.Target),
            IndexExpressionSyntax indexExpression => IsSimpleSubject(indexExpression.Index),
            SizeOfSyntax => true,
            OffsetOfSyntax => true,
            CountOfSyntax => true,
            UnaryExpressionSyntax unary => IsSimpleSubject(unary.Operand),
            CastSyntax cast => IsSimpleSubject(cast.Expression),
            BinaryExpressionSyntax binary => IsSimpleSubject(binary.Left) && IsSimpleSubject(binary.Right),
            ConditionalExpressionSyntax conditional =>
                IsSimpleSubject(conditional.Condition) &&
                IsSimpleSubject(conditional.WhenTrue) &&
                IsSimpleSubject(conditional.WhenFalse),
            SwitchExpressionSyntax nested => Validate(nested).Any() == false,
            _ => false,
        };
    }
}
