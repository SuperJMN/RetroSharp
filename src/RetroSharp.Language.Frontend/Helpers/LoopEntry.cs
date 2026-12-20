using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Decides whether a for loop's condition holds when the loop is entered: the initializer declares
/// the loop variable with a constant its type holds, and the condition reads nothing else but
/// constants. `for (i8 slot in 0..2)` qualifies; a bound held in a variable does not, nor a condition whose value
/// depends on the width the target computes it at, such as `i * i != 0` for a u16 `i` that starts at 256.
/// </summary>
internal static class LoopEntry
{
    public static bool ConditionHolds(ForSyntax loop)
    {
        if (!loop.Initializer.HasValue
            || loop.Initializer.Value is not DeclarationSyntax { Initialization.HasValue: true, ArrayLength.HasNoValue: true } declaration
            || !loop.Condition.HasValue
            || ConstantValue(declaration.Initialization.Value) is not { } start
            || !Holds(declaration.Type, start))
        {
            return false;
        }

        // The first value keeps the variable's type, so an operation on it that leaves the type is computed as the
        // target computes it at its width; one the width decides is no constant, and the target tests it (#2634).
        var initial = new CastSyntax(declaration.Type, new ConstantSyntax(start.ToString(CultureInfo.InvariantCulture)));
        return Substitute(loop.Condition.Value, declaration.Name, initial) is { } condition
            && ConstantBranchPruner.ConstantCondition(condition) == true;
    }

    private static int? ConstantValue(ExpressionSyntax expression) =>
        ConstantFolder.FoldConstants(expression) is ConstantSyntax constant
        && IntegerLiteral.TryParse(Convert.ToString(constant.Value, CultureInfo.InvariantCulture), out var value)
            ? value
            : null;

    private static bool Holds(string type, int value) => IntegerRange.Holds(type, value, value);

    // The condition with the loop variable replaced by its first value, or null when it reads
    // anything a constant cannot stand for.
    private static ExpressionSyntax? Substitute(ExpressionSyntax expression, string name, ExpressionSyntax value) => expression switch
    {
        IdentifierSyntax identifier => identifier.Identifier == name ? value : identifier,
        ConstantSyntax => expression,
        CastSyntax cast => Substitute(cast.Expression, name, value) is { } operand ? cast.With(operand) : null,
        UnaryExpressionSyntax unary => Substitute(unary.Operand, name, value) is { } operand ? new UnaryExpressionSyntax(unary.OperatorSymbol, operand) : null,
        BinaryExpressionSyntax binary => Substitute(binary.Left, name, value) is { } left && Substitute(binary.Right, name, value) is { } right
            ? binary.With(left, right)
            : null,
        _ => null,
    };
}
