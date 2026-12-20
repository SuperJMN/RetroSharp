using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

namespace RetroSharp.Z80Family;

// Boolean expressions used as values. A bool is always 0 or 1 (RetroSharp.Language.md), so a negated
// bool flips bit 0, and a byte comparison turns its carry into 0/1 without a branch. Every other
// shape keeps the branch on each outcome.
internal sealed partial class Z80FamilyLanguageCompiler
{
    public bool TryEmitBranchlessBooleanToA(ExpressionSyntax expression)
    {
        return expression switch
        {
            UnaryExpressionSyntax { OperatorSymbol: "!" } not => TryEmitNegationToA(not.Operand),
            BinaryExpressionSyntax { Operator.Symbol: "==" or "!=" } equality when !Operands.IsWordComparison(equality) => TryEmitEqualityToA(equality),
            BinaryExpressionSyntax { Operator.Symbol: "<" or "<=" or ">" or ">=" } relational when !Operands.IsWordComparison(relational) => TryEmitRelationalToA(relational),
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

    // `==` and `!=` on bytes. Two bools compare with XOR (LanguageFrontend.TryPlanBoolEquality). Other bytes subtract, so A is
    // zero only when they are equal, and a carry from comparing A with 1 or adding $FF answers which.
    private bool TryEmitEqualityToA(BinaryExpressionSyntax binary)
    {
        if (LanguageFrontend.TryPlanBoolEquality(binary, BoolLeafType, out var left, out var right, out var flip))
        {
            if (right is null)
            {
                EmitExpressionToA(left);
            }
            else if (storageAccess.IsSideEffectFree(right))
            {
                EmitBitwiseBinaryExpressionToA(new BinaryExpressionSyntax(left, right, Operator.BitwiseXor));
            }
            else
            {
                // The right operand may change the left one, so the left one is read first.
                EmitVariableOperandsToAAndB(left, right);
                builder.XorAFromB();
            }

            EmitBoolFlipWhen(flip);
            return true;
        }

        var equal = binary.Operator.Symbol == "==";
        if (Operands.TryConstant(binary.Right, out var rightConstant))
        {
            EmitExpressionToA(binary.Left);
            EmitSubtractImmediateUnlessZero(rightConstant);
        }
        else if (Operands.TryConstant(binary.Left, out var leftConstant))
        {
            EmitExpressionToA(binary.Right);
            EmitSubtractImmediateUnlessZero(leftConstant);
        }
        else if (IsFixedByteLoad(binary.Left) && IsFixedByteLoad(binary.Right))
        {
            // Two bytes of fixed storage: LD A,(right); LD B,A; LD A,(left); SUB B, nothing on the stack.
            EmitExpressionToA(binary.Right);
            builder.LoadBFromA();
            EmitExpressionToA(binary.Left);
            builder.SubtractB();
        }
        else
        {
            EmitVariableOperandsToAAndB(binary.Left, binary.Right);
            builder.SubtractB();
        }

        if (equal)
        {
            builder.AddAImmediate(0xFF);   // ADD A,$FF: carry when A is not zero
        }
        else
        {
            builder.CompareImmediate(1);   // CP 1: carry when A is zero
        }

        builder.SbcAFromA();
        builder.IncrementA();
        return true;
    }

    private void EmitSubtractImmediateUnlessZero(int value)
    {
        if ((value & 0xFF) != 0)
        {
            builder.SubtractAImmediate(value);
        }
    }

    private void EmitBoolFlipWhen(bool flip)
    {
        if (flip)
        {
            builder.XorImmediate(1);
        }
    }

    // A byte comparison leaves its answer in carry: CP sets it exactly when A is below the operand.
    // `<` and `>=` read it directly; `>` and `<=` against a constant move the bound by one, and between
    // two side-effect-free operands swap them.
    private bool TryEmitRelationalToA(BinaryExpressionSyntax binary)
    {
        var signed = Operands.IsSignedComparison(binary);
        var op = binary.Operator.Symbol;
        if (Operands.TryConstant(binary.Right, out var rightConstant))
        {
            return TryEmitRelationalWithBoundToA(binary.Left, op, rightConstant, signed);
        }

        if (Operands.TryConstant(binary.Left, out var leftConstant))
        {
            return TryEmitRelationalWithBoundToA(binary.Right, LanguageFrontend.SwappedRelationalOperator(op), leftConstant, signed);
        }

        switch (op)
        {
            case "<":
            case ">=":
                EmitRelationalCompare(binary.Left, binary.Right, signed);
                EmitCarryAsBool(below: op == "<");
                return true;
            case ">":
            case "<=":
                if (!storageAccess.IsSideEffectFree(binary.Left) || !storageAccess.IsSideEffectFree(binary.Right))
                {
                    return false;
                }

                // a > b is b < a, and a <= b is b >= a.
                EmitRelationalCompare(binary.Right, binary.Left, signed);
                EmitCarryAsBool(below: op == ">");
                return true;
            default:
                return false;
        }
    }

    private bool TryEmitRelationalWithBoundToA(ExpressionSyntax value, string op, int bound, bool signed)
    {
        var comparand = signed ? (bound & 0xFF) ^ 0x80 : bound & 0xFF;
        bool below;
        switch (op)
        {
            case "<":
                below = true;
                break;
            case ">=":
                below = false;
                break;
            // value > n is value >= n + 1, and value <= n is value < n + 1; no byte is above $FF.
            case ">" when comparand < 0xFF:
                below = false;
                comparand++;
                break;
            case "<=" when comparand < 0xFF:
                below = true;
                comparand++;
                break;
            default:
                return false;
        }

        EmitExpressionToA(value);
        if (signed)
        {
            builder.XorImmediate(0x80);
            builder.CompareImmediate(comparand);
        }
        else
        {
            EmitCompareAImmediate(value, comparand);
        }

        EmitCarryAsBool(below);
        return true;
    }

    // Turns carry into 0/1: SBC A,A gives $FF on carry and 0 without, then AND 1 keeps carry as 1 and
    // INC A keeps no carry as 1.
    private void EmitCarryAsBool(bool below)
    {
        builder.SbcAFromA();
        if (below)
        {
            builder.AndImmediate(1);
        }
        else
        {
            builder.IncrementA();
        }
    }

    // A bool the frontend admitted into storage, or a bool helper's result, is exactly 0 or 1.
    private string? BoolLeafType(ExpressionSyntax leaf) => leaf switch
    {
        IdentifierSyntax identifier when transientCaptures.Contains(identifier.Identifier) => null,
        FunctionCall call => program.Functions.TryGetValue(call.Name, out var function) ? function.Type : null,
        IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax => Operands.TypeOf(leaf),
        _ => null,
    };
}
