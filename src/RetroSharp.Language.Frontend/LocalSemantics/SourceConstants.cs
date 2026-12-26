using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The reader of the literals the language's passes and the targets' operand types (<see cref="OperandTypes"/>) read as
/// one value: integer literals, <c>true</c> and <c>false</c>, and casts of them. The SDK reads a compile-time operand's
/// value through <see cref="LanguageFrontend.ConstantValue"/> instead.
/// </summary>
internal static class SourceConstants
{
    public static string NotConstantMessage(string context) => $"{context} must be a constant integer.";

    /// <summary>
    /// Reads a literal, <c>true</c> or <c>false</c>, or a cast of one. <paramref name="checkCast"/> sees each cast on
    /// the way, outermost first. A literal that is not an integer, such as a string, is no constant, or is refused as
    /// <see cref="NotConstantMessage"/> of <paramref name="literalContext"/> when one is given.
    /// </summary>
    public static bool TryRead(
        ExpressionSyntax expression,
        out int value,
        Action<CastSyntax>? checkCast = null,
        string? literalContext = null)
    {
        switch (expression)
        {
            case CastSyntax cast:
                checkCast?.Invoke(cast);
                return TryRead(cast.Expression, out value, checkCast, literalContext);
            case IdentifierSyntax { Identifier: "true" or "false" } boolean:
                value = boolean.Identifier == "true" ? 1 : 0;
                return true;
            default:
                return TryReadUncastLiteral(expression, out value, literalContext);
        }
    }

    /// <summary>
    /// Reads an integer literal, also one spelled <c>true</c> or <c>false</c>, under any casts. A literal that is not
    /// an integer is no constant.
    /// </summary>
    public static bool TryReadLiteral(ExpressionSyntax expression, out int value)
    {
        while (expression is CastSyntax cast)
        {
            expression = cast.Expression;
        }

        return TryReadUncastLiteral(expression, out value, literalContext: null);
    }

    // Reads an integer literal, refusing one that is not an integer when a literal context is given.
    private static bool TryReadUncastLiteral(ExpressionSyntax expression, out int value, string? literalContext)
    {
        switch (expression)
        {
            case ConstantSyntax constant when TryParse(constant, out value):
                return true;
            case ConstantSyntax when literalContext is not null:
                throw Diagnostics.Error(expression.Span, DiagnosticCodes.ConstantNotLiteral, NotConstantMessage(literalContext));
            default:
                value = 0;
                return false;
        }
    }

    private static bool TryParse(ConstantSyntax constant, out int value)
    {
        if (constant.Value is int number)
        {
            value = number;
            return true;
        }

        var text = Convert.ToString(constant.Value, CultureInfo.InvariantCulture);
        return IntegerLiteral.TryParse(text switch { "true" => "1", "false" => "0", _ => text }, out value);
    }
}
