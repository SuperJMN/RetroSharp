using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static class SwitchExpressionLowerer
{
    public static ExpressionSyntax Lower(SwitchExpressionSyntax switchExpression)
    {
        var errors = SwitchExpressionValidator.Validate(switchExpression).ToList();
        if (errors.Count != 0)
        {
            throw new CompilerDiagnosticException(errors[0]);
        }

        // Each ?: of the chain selects an arm or the rest of the chain, which converts to the switch's type when any of
        // its values does.
        // The rest of the chain has a value's type only where it is the default alone.
        var result = switchExpression.DefaultValue.Value;
        var restConverts = switchExpression.DefaultConverts;
        var restType = switchExpression.DefaultType;
        foreach (var arm in switchExpression.Arms.Reverse())
        {
            result = new ConditionalExpressionSyntax(
                SwitchPatternConditions.CaseCondition(switchExpression.Subject, arm.Patterns),
                arm.Value,
                result) { WhenTrueConverts = arm.Converts, WhenFalseConverts = restConverts, WhenTrueType = arm.Type, WhenFalseType = restType };
            restConverts |= arm.Converts;
            restType = null;
        }

        return result;
    }
}
