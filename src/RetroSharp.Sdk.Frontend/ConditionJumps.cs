namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// What a backend lends <see cref="ConditionJumps{TWord}"/>: the jumps by meaning (the flags a compare
/// leaves read as equal, not equal, less or not less on either CPU), the compares that set them and the
/// call accounting of an expanded <c>bool</c> helper. <typeparamref name="TWord"/> is the backend's
/// operand of a word comparison, which only its own methods read.
/// </summary>
internal interface IConditionJumpPort<TWord> : ILocalDeclarationPort
{
    OperandTypes Operands { get; }

    IReadOnlyDictionary<string, CompilerGeneratedRomTable> GeneratedRomTables { get; }

    UserFunctionCallStack UserFunctionCalls { get; }

    string CreateLabel(string prefix);

    void Place(string label);

    void Jump(string label);

    void JumpIfEqual(string label);

    void JumpIfNotEqual(string label);

    void JumpIfLess(string label);

    void JumpIfNotLess(string label);

    /// <summary>Compares two bytes for <c>==</c> and <c>!=</c>, which read only the equal flag.</summary>
    void EmitEqualityCompare(ExpressionSyntax left, ExpressionSyntax right);

    /// <summary>Evaluates the expression to A and leaves the equal flag telling whether it is zero.</summary>
    void EmitTruthTest(ExpressionSyntax expression);

    /// <summary>
    /// Opens a block scope, emits the binding statements of <paramref name="bound"/>, runs
    /// <paramref name="emitValue"/> on its expression while those locals are in scope, and closes the scope.
    /// </summary>
    void EmitBoundArguments(BoundArgumentsExpressionSyntax bound, Action<ExpressionSyntax> emitValue);

    /// <summary>Loads the operand to A, maps it to unsigned order when signed and compares it with the constant.</summary>
    void EmitCompareWithConstant(ExpressionSyntax operand, int constant, bool signed);

    /// <summary>Compares two bytes in the order of their signedness, with neither a constant.</summary>
    void EmitRelationalCompare(ExpressionSyntax left, ExpressionSyntax right, bool signed);

    /// <summary>
    /// Whether the word operand is a read at a runtime index that has no side effects and leaves the word scratch as it
    /// was, so <see cref="EmitWordComparand"/> may read it in registers while the scratch holds the other operand.
    /// </summary>
    bool ReadsBesideWordScratch(ExpressionSyntax operand);

    /// <summary>
    /// Evaluates a word operand once and returns where its bytes are read: a constant and fixed storage where they live,
    /// and any other in the word scratch or, only when <paramref name="inRegisters"/>, through registers. Comparing the low
    /// bytes and testing the sign keep them; comparing the high bytes may overwrite a high byte in the word scratch, so
    /// they are compared only once.
    /// </summary>
    TWord EmitWordComparand(ExpressionSyntax operand, bool inRegisters);

    /// <summary>Evaluates a word operand and keeps its value while another is evaluated, which may overwrite the word scratch and every register.</summary>
    void HoldWord(ExpressionSyntax operand);

    /// <summary>Takes back the value <see cref="HoldWord"/> kept, in registers and leaving the word scratch as it was.</summary>
    TWord TakeHeldWord();

    void EmitCompareWordByte(TWord left, TWord right, bool highByte, bool signedHighByte);

    /// <summary>Tests the sign of a word comparand, leaving the flags read as less when it is negative.</summary>
    void EmitWordSignTest(TWord operand);

    /// <summary>Opens the accounting of the call a <c>bool</c> helper expands from; the scope may be null.</summary>
    IDisposable? EnterHelperCall(FunctionSyntax function, FunctionCall call);

    /// <summary>Whether the call enters a body the program emits once, whose value the call then reads, instead of expanding where it stands.</summary>
    bool EntersSharedBody(FunctionSyntax function, FunctionCall call);
}

/// <summary>
/// The jumps on a condition, written once over the port of each CPU: <c>&amp;&amp;</c>, <c>||</c> and
/// <c>!</c> as branches, byte and word comparisons, and a <c>bool</c> helper branched on where it is
/// called. Both CPUs emit the same jumps for the same condition; only the opcodes behind the port differ.
/// </summary>
internal sealed class ConditionJumps<TWord>(IConditionJumpPort<TWord> port, LocalStorageAccess storageAccess)
{
    public void EmitFalse(ExpressionSyntax condition, string falseLabel)
    {
        if (condition is BoundArgumentsExpressionSyntax bound)
        {
            port.EmitBoundArguments(bound, expr => EmitFalse(expr, falseLabel));
            return;
        }

        if (port.Operands.TryConstant(condition, out var constant))
        {
            if (constant == 0)
            {
                port.Jump(falseLabel);
            }

            return;
        }

        if (port.Operands.WithFixedAnswer(condition) is BinaryExpressionSyntax binary)
        {
            switch (binary.Operator.Symbol)
            {
                case "&&":
                    EmitFalse(binary.Left, falseLabel);
                    EmitFalse(binary.Right, falseLabel);
                    return;
                case "||":
                    var trueLabel = port.CreateLabel("or_true");
                    EmitTrue(binary.Left, trueLabel);
                    EmitFalse(binary.Right, falseLabel);
                    port.Place(trueLabel);
                    return;
                case "==" or "!=" or "<" or "<=" or ">" or ">=" when port.Operands.IsWordComparison(binary):
                    EmitWordComparison(binary, falseLabel, jumpWhenTrue: false);
                    return;
                case "==":
                    port.EmitEqualityCompare(binary.Left, binary.Right);
                    port.JumpIfNotEqual(falseLabel);
                    return;
                case "!=":
                    port.EmitEqualityCompare(binary.Left, binary.Right);
                    port.JumpIfEqual(falseLabel);
                    return;
                case "<" or "<=" or ">" or ">=":
                    EmitRelationalFalse(EmitByteRelationalCompare(binary), falseLabel);
                    return;
            }
        }

        if (condition is UnaryExpressionSyntax { OperatorSymbol: "!" } unary)
        {
            EmitTrue(unary.Operand, falseLabel);
            return;
        }

        if (condition is ConditionalExpressionSyntax conditional)
        {
            EmitConditional(conditional, falseLabel, jumpWhenTrue: false);
            return;
        }

        if (TryEmitBoolHelper(condition, falseLabel, jumpWhenTrue: false))
        {
            return;
        }

        port.EmitTruthTest(condition);
        port.JumpIfEqual(falseLabel);
    }

    public void EmitTrue(ExpressionSyntax condition, string trueLabel)
    {
        if (condition is BoundArgumentsExpressionSyntax bound)
        {
            port.EmitBoundArguments(bound, expr => EmitTrue(expr, trueLabel));
            return;
        }

        if (port.Operands.TryConstant(condition, out var constant))
        {
            if (constant != 0)
            {
                port.Jump(trueLabel);
            }

            return;
        }

        if (port.Operands.WithFixedAnswer(condition) is BinaryExpressionSyntax binary)
        {
            switch (binary.Operator.Symbol)
            {
                case "&&":
                    var falseLabel = port.CreateLabel("and_false");
                    EmitFalse(binary.Left, falseLabel);
                    EmitTrue(binary.Right, trueLabel);
                    port.Place(falseLabel);
                    return;
                case "||":
                    EmitTrue(binary.Left, trueLabel);
                    EmitTrue(binary.Right, trueLabel);
                    return;
                case "==" or "!=" or "<" or "<=" or ">" or ">=" when port.Operands.IsWordComparison(binary):
                    EmitWordComparison(binary, trueLabel, jumpWhenTrue: true);
                    return;
                case "==":
                    port.EmitEqualityCompare(binary.Left, binary.Right);
                    port.JumpIfEqual(trueLabel);
                    return;
                case "!=":
                    port.EmitEqualityCompare(binary.Left, binary.Right);
                    port.JumpIfNotEqual(trueLabel);
                    return;
                case "<" or "<=" or ">" or ">=":
                    EmitRelationalTrue(EmitByteRelationalCompare(binary), trueLabel);
                    return;
            }
        }

        if (condition is UnaryExpressionSyntax { OperatorSymbol: "!" } unary)
        {
            EmitFalse(unary.Operand, trueLabel);
            return;
        }

        if (condition is ConditionalExpressionSyntax conditional)
        {
            EmitConditional(conditional, trueLabel, jumpWhenTrue: true);
            return;
        }

        if (TryEmitBoolHelper(condition, trueLabel, jumpWhenTrue: true))
        {
            return;
        }

        port.EmitTruthTest(condition);
        port.JumpIfNotEqual(trueLabel);
    }

    private void EmitConditional(ConditionalExpressionSyntax conditional, string targetLabel, bool jumpWhenTrue)
    {
        if (conditional.Selects is { } selectsTrue)
        {
            EmitBranch(selectsTrue ? conditional.WhenTrue : conditional.WhenFalse, targetLabel, jumpWhenTrue);
            return;
        }

        var whenFalseLabel = port.CreateLabel("cond_false");
        var endLabel = port.CreateLabel("cond_end");
        EmitFalse(conditional.Condition, whenFalseLabel);
        EmitBranch(conditional.WhenTrue, targetLabel, jumpWhenTrue);
        port.Jump(endLabel);
        port.Place(whenFalseLabel);
        EmitBranch(conditional.WhenFalse, targetLabel, jumpWhenTrue);
        port.Place(endLabel);
    }

    private void EmitBranch(ExpressionSyntax condition, string targetLabel, bool jumpWhenTrue)
    {
        if (jumpWhenTrue)
        {
            EmitTrue(condition, targetLabel);
        }
        else
        {
            EmitFalse(condition, targetLabel);
        }
    }

    /// <summary>
    /// Branches on the returned condition of a <c>bool</c> helper whose body is a single
    /// <c>return</c>, so a predicate such as <c>return query(...) != 0;</c> costs what the comparison
    /// costs at the call site instead of materializing 0/1 and testing it again.
    /// </summary>
    private bool TryEmitBoolHelper(ExpressionSyntax condition, string label, bool jumpWhenTrue)
    {
        if (condition is not FunctionCall call
            || port.GeneratedRomTables.ContainsKey(call.Name)
            || !port.Functions.TryGetValue(call.Name, out var function)
            || function is not { IsExtern: false, Type: "bool" }
            || function.Block.Statements is not [ReturnSyntax { Expression.HasValue: true }]
            || port.EntersSharedBody(function, call))
        {
            return false;
        }

        port.UserFunctionCalls.Add(function.Name);

        try
        {
            using (port.EnterHelperCall(function, call))
            {
                var returned = LanguageFrontend.ExpandValueHelper(
                    function,
                    call,
                    port.Functions,
                    port.StorageRecorder.Spell);
                if (jumpWhenTrue)
                {
                    EmitTrue(returned, label);
                }
                else
                {
                    EmitFalse(returned, label);
                }
            }
        }
        finally
        {
            port.UserFunctionCalls.Remove(function.Name);
        }

        return true;
    }

    // Compares the bytes of a relational expression and returns the operator the flags now answer:
    // flipped when a constant left operand was moved to the right of the compare.
    private string EmitByteRelationalCompare(BinaryExpressionSyntax binary)
    {
        var signed = port.Operands.IsSignedComparison(binary);

        if (port.Operands.TryConstant(binary.Right, out var rightConstant))
        {
            port.EmitCompareWithConstant(binary.Left, rightConstant, signed);
            return binary.Operator.Symbol;
        }

        if (port.Operands.TryConstant(binary.Left, out var leftConstant))
        {
            port.EmitCompareWithConstant(binary.Right, leftConstant, signed);
            return LanguageFrontend.SwappedRelationalOperator(binary.Operator.Symbol);
        }

        port.EmitRelationalCompare(binary.Left, binary.Right, signed);
        return binary.Operator.Symbol;
    }

    // Jumps to the label when the word comparison answers jumpWhenTrue, and falls through otherwise. The comparands
    // are evaluated once and compared a byte at a time, the high bytes first. When a signed operand meets a u16
    // (OperandTypes.SignedWordOperand), its sign is tested first: a negative one is below the u16, which answers the
    // comparison, and one of 0 or more compares with the u16 unsigned.
    private void EmitWordComparison(BinaryExpressionSyntax binary, string label, bool jumpWhenTrue)
    {
        var (left, right) = EmitWordComparands(binary);
        var symbol = binary.Operator.Symbol;
        string? answered = null;
        if (port.Operands.SignedWordOperand(binary) is { } signedLeft)
        {
            var signedBelow = symbol == "!=" || (symbol is "<" or "<=" && signedLeft) || (symbol is ">" or ">=" && !signedLeft);
            port.EmitWordSignTest(signedLeft ? left : right);
            if (signedBelow != jumpWhenTrue)
            {
                answered = port.CreateLabel("word_sign_answered");
            }

            port.JumpIfLess(answered ?? label);
        }

        switch (symbol)
        {
            case "==" or "!=" when (symbol == "!=") == jumpWhenTrue:
                JumpIfWordBytesDiffer(left, right, label);
                break;
            case "==" or "!=":
                JumpIfWordBytesEqual(left, right, label);
                break;
            default:
                EmitWordRelational(binary, left, right, label, jumpWhenTrue);
                break;
        }

        if (answered is not null)
        {
            port.Place(answered);
        }
    }

    // Evaluates the operands of a word comparison, each once and as if the left one came first. The right one goes first
    // only when it has no side effects and the left one can then be read without the word scratch, which saves holding it.
    private (TWord Left, TWord Right) EmitWordComparands(BinaryExpressionSyntax comparison)
    {
        var left = port.Operands.ByteComparand(comparison, comparison.Left);
        var right = port.Operands.ByteComparand(comparison, comparison.Right);
        TWord leftComparand;
        TWord rightComparand;
        var leftComputed = IsComputedWord(left);
        if (!IsComputedWord(right)
            || port.Operands.TryConstant(left, out _)
            || (!leftComputed && storageAccess.IsSideEffectFree(right)))
        {
            // At most one is computed. A left one may change the right one, which is read after it; a right one changes no
            // left one.
            leftComparand = port.EmitWordComparand(left, inRegisters: true);
            rightComparand = port.EmitWordComparand(right, inRegisters: true);
        }
        else if (leftComputed && port.ReadsBesideWordScratch(right))
        {
            leftComparand = port.EmitWordComparand(left, inRegisters: false);
            rightComparand = port.EmitWordComparand(right, inRegisters: true);
        }
        else if (port.ReadsBesideWordScratch(left) && storageAccess.IsSideEffectFree(right))
        {
            rightComparand = port.EmitWordComparand(right, inRegisters: false);
            leftComparand = port.EmitWordComparand(left, inRegisters: true);
        }
        else
        {
            port.HoldWord(left);
            rightComparand = port.EmitWordComparand(right, inRegisters: false);
            leftComparand = port.TakeHeldWord();
        }

        return (leftComparand, rightComparand);
    }

    // Neither a constant nor fixed storage, which a compare reads where they live.
    private bool IsComputedWord(ExpressionSyntax operand) =>
        !port.Operands.TryConstant(operand, out _) && !storageAccess.TryDirectStorageExpression(operand, out _, out _);

    // Jumps when either byte of the two word comparands differs, the high byte first.
    private void JumpIfWordBytesDiffer(TWord left, TWord right, string label)
    {
        port.EmitCompareWordByte(left, right, highByte: true, signedHighByte: false);
        port.JumpIfNotEqual(label);
        port.EmitCompareWordByte(left, right, highByte: false, signedHighByte: false);
        port.JumpIfNotEqual(label);
    }

    // Jumps when both bytes of the two word comparands are equal, the high byte first.
    private void JumpIfWordBytesEqual(TWord left, TWord right, string label)
    {
        var differLabel = port.CreateLabel("word_differ");
        port.EmitCompareWordByte(left, right, highByte: true, signedHighByte: false);
        port.JumpIfNotEqual(differLabel);
        port.EmitCompareWordByte(left, right, highByte: false, signedHighByte: false);
        port.JumpIfEqual(label);
        port.Place(differLabel);
    }

    // The high bytes decide unless they are equal; then the unsigned low bytes do. The answer that does not jump to
    // the label falls through, so only a jump when false needs a closing one.
    private void EmitWordRelational(BinaryExpressionSyntax binary, TWord left, TWord right, string label, bool jumpWhenTrue)
    {
        var symbol = binary.Operator.Symbol;
        var trueLabel = jumpWhenTrue ? label : port.CreateLabel("word_rel_true");
        var falseLabel = port.CreateLabel("word_rel_false");
        var (less, notLess) = symbol is "<" or "<=" ? (trueLabel, falseLabel) : (falseLabel, trueLabel);
        port.EmitCompareWordByte(left, right, highByte: true, signedHighByte: port.Operands.IsSignedComparison(binary));
        port.JumpIfLess(less);
        port.JumpIfNotEqual(notLess);
        port.EmitCompareWordByte(left, right, highByte: false, signedHighByte: false);
        if (jumpWhenTrue)
        {
            EmitRelationalTrue(symbol, trueLabel);
            port.Place(falseLabel);
            return;
        }

        port.JumpIfLess(less);
        if (symbol is "<=" or ">")
        {
            port.JumpIfEqual(less);
        }

        port.Jump(notLess);
        port.Place(falseLabel);
        port.Jump(label);
        port.Place(trueLabel);
    }

    private void EmitRelationalFalse(string op, string falseLabel)
    {
        switch (op)
        {
            case "<":
                port.JumpIfNotLess(falseLabel);
                return;
            case "<=":
                var trueLabel = port.CreateLabel("rel_true");
                port.JumpIfLess(trueLabel);
                port.JumpIfEqual(trueLabel);
                port.Jump(falseLabel);
                port.Place(trueLabel);
                return;
            case ">":
                port.JumpIfLess(falseLabel);
                port.JumpIfEqual(falseLabel);
                return;
            case ">=":
                port.JumpIfLess(falseLabel);
                return;
            default:
                throw Unsupported(op);
        }
    }

    private void EmitRelationalTrue(string op, string trueLabel)
    {
        switch (op)
        {
            case "<":
                port.JumpIfLess(trueLabel);
                return;
            case "<=":
                port.JumpIfLess(trueLabel);
                port.JumpIfEqual(trueLabel);
                return;
            case ">":
                var falseLabel = port.CreateLabel("rel_false");
                port.JumpIfLess(falseLabel);
                port.JumpIfNotEqual(trueLabel);
                port.Place(falseLabel);
                return;
            case ">=":
                port.JumpIfNotLess(trueLabel);
                return;
            default:
                throw Unsupported(op);
        }
    }

    private InvalidOperationException Unsupported(string op) =>
        new($"Unsupported {port.TargetName} relational operator '{op}'.");
}
