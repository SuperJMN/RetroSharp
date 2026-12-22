namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// What a backend lends <see cref="Expressions{TWord}"/> beyond the condition jumps: each leaf that
/// loads a byte into A, in the form its CPU has (an index in X against an address in HL, a stack read),
/// and the parts of evaluation that stay its own, the binary arithmetic and the branchless booleans.
/// </summary>
internal interface IExpressionPort<TWord> : IConditionJumpPort<TWord>
{
    /// <summary>Loads A with the low byte of <paramref name="value"/>.</summary>
    void EmitLoadAImmediate(int value);

    void EmitLoadAFromVariable(string name);

    /// <summary>Loads A from a field of an array of structs indexed at run time.</summary>
    void EmitLoadAFromRuntimeIndexedMember(IndexExpressionSyntax indexedBase, string fieldName);

    /// <summary>Loads A from an element of an array indexed at run time.</summary>
    void EmitLoadAFromRuntimeIndex(string baseIdentifier, ExpressionSyntax index);

    void EmitTransientCaptureToA(string name);

    void EmitValueCallToA(FunctionCall call);

    void EmitBinaryExpressionToA(BinaryExpressionSyntax binary);

    /// <summary>Executes an assignment expression and leaves the low byte of the assigned value in A.</summary>
    void EmitAssignmentValueToA(AssignmentSyntax assignment);

    /// <summary>Materializes a comparison as 0/1 without a branch when its shape allows; false when it does not.</summary>
    bool TryEmitBranchlessBooleanToA(ExpressionSyntax expression);
}

/// <summary>
/// The evaluation of a byte expression to A, written once for every CPU: which leaf loads which
/// expression, casts, <c>?:</c> and the 0/1 materialization of comparisons and <c>!</c>. Binary arithmetic
/// and every load are the backend's, through <see cref="IExpressionPort{TWord}"/>.
/// </summary>
internal sealed class Expressions<TWord>(
    IExpressionPort<TWord> port,
    LocalStorageAccess storageAccess,
    LocalDeclarations declarations,
    TransientCaptures transientCaptures,
    ConditionJumps<TWord> conditionJumps)
{
    public void EmitToA(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ConstantSyntax:
                // Every constant in a byte context reads its low byte, also a wide one that an inline
                // helper substituted or returned, such as `(u8)seed` with `0xBEEF` or `(u8)Id(300)`.
                port.EmitLoadAImmediate(SdkCallReader.ConstValue(expression, "constant") & 0xFF);
                break;
            case IdentifierSyntax { Identifier: "true" }:
                port.EmitLoadAImmediate(1);
                break;
            case IdentifierSyntax { Identifier: "false" }:
                port.EmitLoadAImmediate(0);
                break;
            case IdentifierSyntax identifier:
                if (transientCaptures.Contains(identifier.Identifier))
                {
                    port.EmitTransientCaptureToA(identifier.Identifier);
                }
                else
                {
                    port.EmitLoadAFromVariable(identifier.Identifier);
                }
                break;
            case MemberAccessSyntax memberAccess:
                if (storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out var fieldName))
                {
                    port.EmitLoadAFromRuntimeIndexedMember(indexedBase, fieldName);
                }
                else
                {
                    port.EmitLoadAFromVariable(LocalDeclarations.StorageName(memberAccess, port.TargetName));
                }

                break;
            case IndexExpressionSyntax indexExpression:
                if (port.Operands.TryConstant(indexExpression.Index, out _))
                {
                    port.EmitLoadAFromVariable(LocalDeclarations.ElementName(indexExpression.Base, indexExpression.Index));
                }
                else
                {
                    port.EmitLoadAFromRuntimeIndex(LocalDeclarations.StorageName(indexExpression.Base), indexExpression.Index);
                }
                break;
            case FunctionCall call:
                port.EmitValueCallToA(call);
                break;
            case CastSyntax cast:
                declarations.RequireByteBackedCast(cast);
                EmitToA(cast.Expression);
                break;
            case TransientCaptureExpressionSyntax capture:
                transientCaptures.EmitExpressionToA(capture);
                break;
            case BoundArgumentsExpressionSyntax bound:
                port.EmitBoundArguments(bound, EmitToA);
                break;
            case AssignmentSyntax assignment:
                port.EmitAssignmentValueToA(assignment);
                break;
            case ConditionalExpressionSyntax conditional:
                EmitConditional(conditional);
                break;
            case var boolean when IsBooleanValue(boolean):
                EmitBoolean(boolean);
                break;
            case BinaryExpressionSyntax binary:
                port.EmitBinaryExpressionToA(binary);
                break;
            default:
                throw new InternalCompilerError($"Unsupported {port.TargetName} expression '{expression.GetType().Name}'.");
        }
    }

    public bool IsBooleanValue(ExpressionSyntax expression)
    {
        return expression switch
        {
            UnaryExpressionSyntax { OperatorSymbol: "!" } => true,
            BinaryExpressionSyntax binary => binary.Operator.Symbol is "&&" or "||" or "==" or "!=" or "<" or "<=" or ">" or ">=",
            _ => false,
        };
    }

    public void EmitBoolean(ExpressionSyntax expression)
    {
        if (port.TryEmitBranchlessBooleanToA(expression))
        {
            return;
        }

        EmitBranchingBoolean(expression);
    }

    private void EmitConditional(ConditionalExpressionSyntax conditional)
    {
        // A selection the fold keeps for its type names the arm its constant condition selects, computed as the
        // selection's value: the other arm is only its type and holds no code (ConditionalExpressionSyntax.Selects).
        if (conditional.Selects is { } selectsTrue)
        {
            EmitToA(selectsTrue ? conditional.WhenTrue : conditional.WhenFalse);
            return;
        }

        var falseLabel = port.CreateLabel("conditional_false");
        var endLabel = port.CreateLabel("conditional_end");

        conditionJumps.Emit(conditional.Condition, falseLabel, jumpWhenTrue: false);
        EmitToA(conditional.WhenTrue);
        port.Jump(endLabel);
        port.Place(falseLabel);
        EmitToA(conditional.WhenFalse);
        port.Place(endLabel);
    }

    // Materializes 0/1 with a branch on each outcome: the form for every shape that has no shorter one.
    private void EmitBranchingBoolean(ExpressionSyntax expression)
    {
        var falseLabel = port.CreateLabel("bool_false");
        var endLabel = port.CreateLabel("bool_end");

        conditionJumps.Emit(expression, falseLabel, jumpWhenTrue: false);
        port.EmitLoadAImmediate(1);
        port.Jump(endLabel);
        port.Place(falseLabel);
        port.EmitLoadAImmediate(0);
        port.Place(endLabel);
    }
}
