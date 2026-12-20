using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

namespace RetroSharp.NES;

// Boolean expressions used as values. A bool is always 0 or 1 (RetroSharp.Language.md), so a negated
// bool flips bit 0 and two bools compare with EOR. A byte comparison whose answer is the carry of one
// CMP rotates it into A without a branch. Every other shape keeps the branch on each outcome, which
// is never slower on the 6502.
internal sealed partial class NesRuntimeCompiler
{
    public bool TryEmitBranchlessBooleanToA(ExpressionSyntax expression)
    {
        return expression switch
        {
            UnaryExpressionSyntax { OperatorSymbol: "!" } not => TryEmitNegationToA(not.Operand),
            BinaryExpressionSyntax { Operator.Symbol: "==" or "!=" } equality when !operands.IsWordComparison(equality) => TryEmitBoolEqualityToA(equality),
            BinaryExpressionSyntax { Operator.Symbol: "<" or "<=" or ">" or ">=" } relational when !operands.IsWordComparison(relational) => TryEmitRelationalToA(relational),
            _ => false,
        };
    }

    private bool TryEmitNegationToA(ExpressionSyntax operand)
    {
        if (!LanguageFrontend.TryPlanBoolNegation(operand, BoolLeafType, out var value, out var flipBit))
        {
            return false;
        }

        // !(a < b) is a >= b: only its branchless form is worth taking.
        if (value is BinaryExpressionSyntax comparison && LanguageFrontend.IsComparisonOperator(comparison.Operator.Symbol))
        {
            return TryEmitBranchlessBooleanToA(comparison);
        }

        EmitExpressionToA(value);
        EmitBoolFlipWhen(flipBit);
        return true;
    }

    // `==` and `!=` between two bools (LanguageFrontend.TryPlanBoolEquality): EOR, or a load against a literal.
    private bool TryEmitBoolEqualityToA(BinaryExpressionSyntax binary)
    {
        if (!LanguageFrontend.TryPlanBoolEquality(binary, BoolLeafType, out var left, out var right, out var flip))
        {
            return false;
        }

        if (right is null)
        {
            EmitExpressionToA(left);
        }
        else if (storageAccess.IsSideEffectFree(right))
        {
            EmitBinaryExpressionToA(new BinaryExpressionSyntax(left, right, Operator.BitwiseXor));
        }
        else
        {
            // The right operand may change the left one, so the left one is read first.
            EmitVariableOperandsToAAndScratch(left, right);
            EmitBitwise("^", NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        }

        EmitBoolFlipWhen(flip);
        return true;
    }

    private void EmitBoolFlipWhen(bool flip)
    {
        if (flip)
        {
            builder.XorImmediate(1);
        }
    }

    // CMP sets carry exactly when A is at least the operand, so `>=` is that carry. `>` against a
    // constant moves the bound by one; `<` and `<=` against a constant, and `<=` between two
    // side-effect-free operands, compare the other way round. LDA #0 / ROL A then moves carry into A.
    private bool TryEmitRelationalToA(BinaryExpressionSyntax binary)
    {
        var signed = operands.IsSignedComparison(binary);
        var op = binary.Operator.Symbol;
        if (operands.TryConstant(binary.Right, out var rightConstant))
        {
            return TryEmitRelationalWithBoundToA(binary.Left, op, rightConstant, signed);
        }

        if (operands.TryConstant(binary.Left, out var leftConstant))
        {
            return TryEmitRelationalWithBoundToA(binary.Right, LanguageFrontend.SwappedRelationalOperator(op), leftConstant, signed);
        }

        switch (op)
        {
            case ">=":
                EmitRelationalCompare(binary.Left, binary.Right, signed);
                break;
            case "<=" when storageAccess.IsSideEffectFree(binary.Left) && storageAccess.IsSideEffectFree(binary.Right):
                // a <= b is b >= a.
                EmitRelationalCompare(binary.Right, binary.Left, signed);
                break;
            default:
                return false;
        }

        EmitCarryAsBool();
        return true;
    }

    private bool TryEmitRelationalWithBoundToA(ExpressionSyntax value, string op, int bound, bool signed)
    {
        // An unsigned bound outside a byte keeps the compare that reports it.
        if (!signed && bound is < 0 or > 0xFF)
        {
            return false;
        }

        var comparand = signed ? (bound & 0xFF) ^ 0x80 : bound;
        switch (op)
        {
            case ">=":
                EmitBiasedValueToA(value, signed);
                builder.CompareImmediate(comparand);
                break;
            // value > n is value >= n + 1; no byte is above $FF.
            case ">" when comparand < 0xFF:
                EmitBiasedValueToA(value, signed);
                builder.CompareImmediate(comparand + 1);
                break;
            // n >= value answers value <= n, and n - 1 >= value answers value < n. The value has to be
            // a direct memory operand of CMP, so it cannot carry the sign bias.
            case "<=" when !signed && IsDirectCompareOperand(value, out var address):
                builder.LoadAImmediate(comparand);
                builder.Compare(address);
                break;
            case "<" when !signed && comparand > 0 && IsDirectCompareOperand(value, out var lessAddress):
                builder.LoadAImmediate(comparand - 1);
                builder.Compare(lessAddress);
                break;
            default:
                return false;
        }

        EmitCarryAsBool();
        return true;
    }

    private bool IsDirectCompareOperand(ExpressionSyntax value, out ushort address)
    {
        if (value is IdentifierSyntax identifier && transientCaptures.Contains(identifier.Identifier))
        {
            address = 0;
            return false;
        }

        return TryAddress(value, out address);
    }

    private void EmitBiasedValueToA(ExpressionSyntax value, bool signed)
    {
        EmitExpressionToA(value);
        if (signed)
        {
            builder.XorImmediate(0x80);
        }
    }

    // LDA #0 keeps carry; ROL A then makes A the carry: 1 or 0.
    private void EmitCarryAsBool()
    {
        builder.LoadAImmediate(0);
        builder.RotateLeftA();
    }

    // A bool the frontend admitted into storage, or a bool helper's result, is exactly 0 or 1.
    private string? BoolLeafType(ExpressionSyntax leaf) => leaf switch
    {
        IdentifierSyntax identifier when transientCaptures.Contains(identifier.Identifier) => null,
        FunctionCall call => program.Functions.TryGetValue(call.Name, out var function) ? function.Type : null,
        IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax => operands.TypeOf(leaf),
        _ => null,
    };
}
