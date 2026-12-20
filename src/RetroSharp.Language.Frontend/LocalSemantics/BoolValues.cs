using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The target-neutral rules for values the language keeps at exactly 0 or 1: which expressions
/// are bools, and the branchless forms that follow from it. The frontend admits only these
/// expressions into <c>bool</c> storage (<see cref="BoolConversionValidator"/>), so a target may
/// trust a <c>bool</c>-typed variable, field, element or helper result.
/// </summary>
internal static class BoolValues
{
    public static bool IsComparison(string op) => op is "==" or "!=" or "<" or "<=" or ">" or ">=";

    public static bool IsRelational(string op) => op is "<" or "<=" or ">" or ">=";

    /// <summary>The relational operator that compares the same operands swapped: <c>a &lt; b</c> is <c>b &gt; a</c>.</summary>
    public static string SwappedRelational(string op) => op switch
    {
        "<" => ">",
        "<=" => ">=",
        ">" => "<",
        ">=" => "<=",
        _ => throw new InternalCompilerError($"'{op}' is not a relational operator."),
    };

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

    /// <summary>
    /// The branchless form of <c>!operand</c>: the inverted comparison, the operand of a double
    /// negation, or a bool whose bit 0 flips (<paramref name="flipBit"/>). <c>&amp;&amp;</c> and
    /// <c>||</c> keep their branches, which invert for free.
    /// </summary>
    public static bool TryPlanNegation(ExpressionSyntax operand, Func<ExpressionSyntax, string?> leafType, out ExpressionSyntax value, out bool flipBit)
    {
        flipBit = false;
        switch (operand)
        {
            case BinaryExpressionSyntax comparison when IsComparison(comparison.Operator.Symbol):
                value = NegatedComparison(comparison);
                return true;
            case UnaryExpressionSyntax { OperatorSymbol: "!" } inner when IsBool(inner.Operand, leafType):
                value = inner.Operand;
                return true;
            case BinaryExpressionSyntax { Operator.Symbol: "&&" or "||" }:
                value = operand;
                return false;
            default:
                value = operand;
                flipBit = true;
                return IsBool(operand, leafType);
        }
    }

    /// <summary>
    /// <c>==</c> or <c>!=</c> between two bools: <c>left ^ right</c>, or <c>left</c> alone when
    /// <paramref name="right"/> is null because the other operand is a literal, flipped once more
    /// when <paramref name="flip"/>.
    /// </summary>
    public static bool TryPlanEquality(
        BinaryExpressionSyntax binary,
        Func<ExpressionSyntax, string?> leafType,
        out ExpressionSyntax left,
        out ExpressionSyntax? right,
        out bool flip)
    {
        left = binary.Left;
        right = binary.Right;
        flip = false;
        if (binary.Operator.Symbol is not ("==" or "!=") || !IsBool(binary.Left, leafType) || !IsBool(binary.Right, leafType))
        {
            return false;
        }

        var equal = binary.Operator.Symbol == "==";
        if (TryBoolLiteral(binary.Right, out var rightLiteral))
        {
            right = null;
            flip = rightLiteral != equal;
            return true;
        }

        if (TryBoolLiteral(binary.Left, out var leftLiteral))
        {
            left = binary.Right;
            right = null;
            flip = leftLiteral != equal;
            return true;
        }

        flip = equal;
        return true;
    }

    public static BinaryExpressionSyntax NegatedComparison(BinaryExpressionSyntax comparison) =>
        new(comparison.Left, comparison.Right, Operator.Get(comparison.Operator.Symbol switch
        {
            "==" => "!=",
            "!=" => "==",
            "<" => ">=",
            "<=" => ">",
            ">" => "<=",
            ">=" => "<",
            _ => throw new ArgumentOutOfRangeException(nameof(comparison), comparison.Operator.Symbol, null),
        }));

    private static bool TryBoolLiteral(ExpressionSyntax expression, out bool value)
    {
        switch (expression)
        {
            case IdentifierSyntax { Identifier: "true" }:
                value = true;
                return true;
            case IdentifierSyntax { Identifier: "false" }:
                value = false;
                return true;
            case ConstantSyntax constant when IsBoolOrZeroOneLiteral(constant):
                value = constant.Value is true or "true"
                        || (IntegerLiteral.TryParse(Convert.ToString(constant.Value), out var number) && number == 1);
                return true;
            default:
                value = false;
                return false;
        }
    }
}
