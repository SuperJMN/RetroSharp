using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The expressions the language keeps at exactly 0 or 1. The frontend admits only these
/// expressions into <c>bool</c> storage (<see cref="BoolConversionValidator"/>), so a target may
/// trust a <c>bool</c>-typed variable, field, element or helper result.
/// </summary>
internal static class BoolValues
{
    public static bool IsComparison(string op) => op is "==" or "!=" or "<" or "<=" or ">" or ">=";

    public static bool IsBitwise(string op) => op is "&" or "|" or "^";

    /// <summary>
    /// Whether the expression is a bool: true, false, the literal 0 or 1, a comparison, <c>!</c>,
    /// <c>&amp;&amp;</c>, <c>||</c>, <c>&amp;</c>/<c>|</c>/<c>^</c> of two bools, a choice between
    /// bools, or a variable, field, element or call whose type <paramref name="leafType"/> reports
    /// as <c>bool</c>, except a field of a fixed-union case. A target evaluates any of them to
    /// exactly 0 or 1. <paramref name="armIsBool"/>, when given, decides a switch arm's value in the arm's case,
    /// which declares its designation.
    /// </summary>
    public static bool IsBool(
        ExpressionSyntax expression,
        Func<ExpressionSyntax, string?> leafType,
        Func<SwitchExpressionArmSyntax, bool>? armIsBool = null)
    {
        switch (expression)
        {
            case ConstantSyntax constant:
                return IsBoolOrZeroOneLiteral(constant);
            case IdentifierSyntax { Identifier: "true" or "false" }:
            case UnaryExpressionSyntax { OperatorSymbol: "!" }:
                return true;
            case BinaryExpressionSyntax binary when IsComparison(binary.Operator.Symbol) || binary.Operator.Symbol is "&&" or "||":
                return true;
            case BinaryExpressionSyntax binary when IsBitwise(binary.Operator.Symbol):
                return IsBool(binary.Left, leafType, armIsBool) && IsBool(binary.Right, leafType, armIsBool);
            case CastSyntax cast:
                return cast.Type == "bool" && IsBool(cast.Expression, leafType, armIsBool);
            case ConditionalExpressionSyntax conditional:
                return IsBool(conditional.WhenTrue, leafType, armIsBool) && IsBool(conditional.WhenFalse, leafType, armIsBool);
            case SwitchExpressionSyntax switchExpression:
                return switchExpression.Arms.All(arm => armIsBool?.Invoke(arm) ?? IsBool(arm.Value, leafType))
                       && (!switchExpression.DefaultValue.HasValue || IsBool(switchExpression.DefaultValue.Value, leafType, armIsBool));
            case NamedArgumentSyntax named:
                return IsBool(named.Expression, leafType, armIsBool);
            case TransientCaptureExpressionSyntax capture:
                return IsBool(capture.Expression, leafType, armIsBool);
            case BoundArgumentsExpressionSyntax bound:
                {
                    var locals = bound.Bindings.OfType<DeclarationSyntax>().ToDictionary(
                        declaration => declaration.Name,
                        declaration => declaration.Type,
                        StringComparer.Ordinal);
                    return IsBool(
                        bound.Expression,
                        locals.Count == 0
                            ? leafType
                            : leaf => leaf is IdentifierSyntax identifier && locals.TryGetValue(identifier.Identifier, out var type)
                                ? type
                                : leafType(leaf),
                        armIsBool);
                }
            case MemberAccessSyntax or IndexExpressionSyntax when ReadsFixedUnionPayload(expression):
                return false;
            case IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax or FunctionCall or QualifiedCallSyntax:
                return leafType(expression) == "bool";
            default:
                return false;
        }
    }

    /// <summary>
    /// The expression reads a field of a fixed-union case. Its bytes are shared with the other
    /// cases, and a case view can still write them after the union changed case, so a bool there is
    /// not known to be 0 or 1.
    /// </summary>
    public static bool ReadsFixedUnionPayload(ExpressionSyntax expression) => expression switch
    {
        MemberAccessSyntax member => member.Union is { IsCaseField: true } || ReadsFixedUnionPayload(member.Target),
        IndexExpressionSyntax index => ReadsFixedUnionPayload(index.Base),
        _ => false,
    };

    /// <summary>The literal is <c>true</c>, <c>false</c>, <c>0</c> or <c>1</c>.</summary>
    public static bool IsBoolOrZeroOneLiteral(ExpressionSyntax expression) =>
        expression is ConstantSyntax constant
        && (constant.Value is bool or "true" or "false"
            || (IntegerLiteral.TryParse(Convert.ToString(constant.Value), out var value) && value is 0 or 1));
}
