using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Decides whether a branch condition is a compile-time constant so a target can emit only
/// the taken arm. Emission and the frame-budget validators see only the taken arm; the other analyses still see both.
/// </summary>
internal static class ConstantBranchPruner
{
    /// <param name="values">Named values the condition may read, such as a target's facts; none by default.</param>
    /// <param name="names">The bind's constant names for a program not yet folded (#4064); none once folded.</param>
    public static bool? ConstantCondition(
        ExpressionSyntax condition,
        IReadOnlyDictionary<string, int>? values = null,
        ConstantNames? names = null)
    {
        // Short-circuit: a constant left side that decides || or && settles the condition, whatever calls the
        // right side holds, because they never run; one that does not leaves the condition the right side's.
        if (condition is BinaryExpressionSyntax { Operator.Symbol: "||" or "&&" } logical
            && ConstantCondition(logical.Left, values, names) is { } left)
        {
            return left == (logical.Operator.Symbol == "||") ? left : ConstantCondition(logical.Right, values, names);
        }

        if (!FunctionEffects.OfNoFunction.WritesNothing(condition))
        {
            return null;
        }

        return Truth(ConstantFolder.FoldConstants(condition, values, names: names));
    }

    private static bool? Truth(ExpressionSyntax condition) => condition switch
    {
        IdentifierSyntax { Identifier: "true" } => true,
        IdentifierSyntax { Identifier: "false" } => false,
        ConstantSyntax constant => Convert.ToString(constant.Value, CultureInfo.InvariantCulture) switch
        {
            "true" => true,
            "false" => false,
            var text => IntegerLiteral.TryParse(text, out var value) ? value != 0 : null,
        },
        CastSyntax cast => Truth(cast.Expression),
        UnaryExpressionSyntax { OperatorSymbol: "!" } unary => !Truth(unary.Operand),
        _ => null,
    };
}
