using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

// Negation and complement of a runtime value are subtractions at any width in two's complement:
// -x is 0 - x and ~x is -1 - x. Lowering them to those subtractions lets every target emit the
// subtraction it already emits for the written form, with no helper or extra storage. Constant
// operands are folded before this pass; `+x` is the operand itself.
internal sealed class UnaryArithmeticLowerer : SyntaxRewriter
{
    public static ProgramSyntax Lower(ProgramSyntax program) =>
        (ProgramSyntax)new UnaryArithmeticLowerer().Rewrite(program);

    protected override ExpressionSyntax RewriteUnaryExpressionValue(UnaryExpressionSyntax node)
    {
        var unary = RewriteUnaryExpression(node);
        return unary.OperatorSymbol switch
        {
            "-" => new BinaryExpressionSyntax(new ConstantSyntax("0"), unary.Operand, Operator.Subtraction),
            "~" => new BinaryExpressionSyntax(new ConstantSyntax("-1"), unary.Operand, Operator.Subtraction),
            "+" => unary.Operand,
            _ => unary,
        };
    }
}
