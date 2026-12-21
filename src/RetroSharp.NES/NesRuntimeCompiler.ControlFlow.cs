using System.Globalization;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    public ICallExpansion CallExpansion => this;

    public void EnterForBody(ForSyntax loop) =>
        MachineCallLoweringDispatch.EnterForBody(machineExtensions.Extensions, loop);

    public void LeaveForBody() =>
        MachineCallLoweringDispatch.LeaveForBody(machineExtensions.Extensions);

    public void EnterExpandedCall(FunctionCall call, FunctionSyntax function) =>
        MachineCallLoweringDispatch.EnterExpandedCall(machineExtensions.Extensions, call, function);

    public void LeaveExpandedCall() =>
        MachineCallLoweringDispatch.LeaveExpandedCall(machineExtensions.Extensions);

    // A byte loop variable stepped by one: INC or DEC directly in memory instead of LDA, CLC,
    // ADC #1 and STA. The test after it loads the variable itself.
    public void EmitForIncrement(AssignmentSyntax increment)
    {
        if (increment is { OperatorSymbol: "+=" or "-=", Left: IdentifierLValue }
            && operands.TryConstant(increment.Right, out var step)
            && step == 1
            && storageAccess.ResolveLValue(increment.Left) is var (storageAddress, storageType)
            && !IsWordBackedType(storageType))
        {
            RequireMutableAssignmentTarget(increment.Left);
            var address = EmitAddress(storageAddress);
            if (increment.OperatorSymbol == "+=")
            {
                builder.Increment(address);
            }
            else
            {
                builder.Decrement(address);
            }

            return;
        }

        EmitAssignment(increment);
    }

    void IStatementPort<WordComparand, int>.EmitIfFalse(ExpressionSyntax condition, string falseLabel)
    {
        // A 6502 conditional branch reaches only 127 bytes, so the false path leaves through a jump.
        var trueLabel = builder.CreateLabel("if_true");
        var trampolineLabel = builder.CreateLabel("if_false_trampoline");
        conditionJumps.EmitFalse(condition, trampolineLabel);
        builder.JumpAbsolute(trueLabel);
        builder.Label(trampolineLabel);
        builder.JumpAbsolute(falseLabel);
        builder.Label(trueLabel);
    }

    int IStatementPort<WordComparand, int>.BeginLoop(string head, bool testsAtHead)
    {
        var loop = builder.StartLoop();
        builder.Label(head);
        return loop;
    }

    void IStatementPort<WordComparand, int>.EndLoop(int loop) => builder.EndLoop(loop);

    bool IStatementPort<WordComparand, int>.TryEmitTextSinkCall(TextSinkCallSyntax call, Action<BlockSyntax> emit)
    {
        if (extensionContext is null)
        {
            return false;
        }

        foreach (var extension in machineExtensions.Extensions)
        {
            if (extension.TryEmitTextSinkCall(call, emit, extensionContext))
            {
                return true;
            }
        }

        return false;
    }

    private void EmitCompare(ExpressionSyntax left, ExpressionSyntax right)
    {
        if (operands.TryConstant(right, out var rightConstant))
        {
            EmitExpressionToA(left);
            builder.CompareImmediate(rightConstant);
            return;
        }

        if (operands.TryConstant(left, out var leftConstant))
        {
            EmitExpressionToA(right);
            builder.CompareImmediate(leftConstant);
            return;
        }

        // A right operand in fixed storage is compared where it lives, after the left one is in A.
        if (IsFixedByte(right, out var rightAddress))
        {
            EmitExpressionToA(left);
            builder.Compare(rightAddress);
            return;
        }

        // So is a ROM table's lookup at a constant index or one in fixed storage, once the index is in X and a left
        // operand in fixed storage, whose load leaves X, is in A.
        if (right is FunctionCall call
            && program.GeneratedRomTables.TryGetValue(call.Name, out var table)
            && call.Parameters.SingleOrDefault() is { } index
            && (operands.TryConstant(index, out _) || IsFixedByte(index, out _))
            && IsFixedByte(left, out _))
        {
            EmitExpressionToA(index);
            builder.TransferAToX();
            EmitExpressionToA(left);
            builder.CompareAbsoluteX(table.Label);
            return;
        }

        EmitVariableOperandsToAAndScratch(left, right);
        builder.CompareZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
    }

    // A byte read where it lives: a variable, field or element in fixed storage.
    private bool IsFixedByte(ExpressionSyntax expression, out ushort address)
    {
        address = 0;
        return expression is not IdentifierSyntax { Identifier: "true" or "false" }
               && !(expression is IdentifierSyntax identifier && transientCaptures.Contains(identifier.Identifier))
               && TryDirectAddress(expression, out address);
    }

    // The compare behind `==` and `!=`, which read only Z: an operand whose load or bitwise operation
    // already set Z from A needs no CMP #0.
    private void EmitEqualityCompare(ExpressionSyntax left, ExpressionSyntax right)
    {
        if (operands.TryConstant(right, out var rightConstant) && rightConstant == 0)
        {
            EmitExpressionToA(left);
            EmitZeroTestOfA(left);
            return;
        }

        if (operands.TryConstant(left, out var leftConstant) && leftConstant == 0 && !operands.TryConstant(right, out _))
        {
            EmitExpressionToA(right);
            EmitZeroTestOfA(right);
            return;
        }

        EmitCompare(left, right);
    }

    // Sets Z from A, as CMP #0 would for a branch on Z, after A was loaded with the expression.
    private void EmitZeroTestOfA(ExpressionSyntax expression)
    {
        if (!LeavesZeroFlagOfA(expression))
        {
            builder.CompareImmediate(0);
        }
    }

    // The last instruction of these expressions is LDA, AND, ORA or EOR, which set Z from A.
    private static bool LeavesZeroFlagOfA(ExpressionSyntax expression) => expression switch
    {
        IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax => true,
        BinaryExpressionSyntax { Operator.Symbol: "&" or "|" or "^" } => true,
        _ => false,
    };

    private void EmitVariableOperandsToAAndScratch(ExpressionSyntax left, ExpressionSyntax right)
    {
        EmitExpressionToA(left);
        PushTemporaryA();
        EmitExpressionToA(right);
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        PopTemporaryA();
    }

    // A word comparison reads the high bytes and then the low bytes of its operands. A computed
    // operand is evaluated once, before either byte is compared; constants and direct storage are
    // read where they live.
    internal enum WordComparandKind
    {
        Constant,
        Storage,
        IndexRegisters,

        // A runtime-indexed element or field read at Address,X, with X loaded once for both bytes.
        IndexedX,
    }

    internal readonly record struct WordComparand(WordComparandKind Kind, int Constant = 0, ushort Address = 0, string Type = "u16")
    {
        // A widened byte has no high byte in memory.
        internal ushort? StoredByteAddress(bool highByte)
        {
            if (Kind is not (WordComparandKind.Storage or WordComparandKind.IndexedX) ||
                (highByte && !IsWordBackedType(Type)))
            {
                return null;
            }

            return highByte ? HighAddress(Address) : Address;
        }
    }

    private (WordComparand Left, WordComparand Right) EmitWordComparands(BinaryExpressionSyntax comparison)
    {
        var left = operands.ByteComparand(comparison, comparison.Left);
        var right = operands.ByteComparand(comparison, comparison.Right);
        if (IsComputedWordComparand(right)
            && (IsComputedWordComparand(left) || (!operands.TryConstant(left, out _) && !storageAccess.IsSideEffectFree(right))))
        {
            if (IsComputedWordComparand(left))
            {
                // A runtime-indexed operand whose call holds its element offset loads X without the
                // word scratch, so it can be read at its address,X after the other operand is in the
                // scratch: the right one in order, the left one when the right one has no side effects.
                if (TryHeldIndexedWordComparand(right, out _))
                {
                    var computedLeft = EmitWordComparand(left, allowIndexedX: false);
                    return (computedLeft, EmitWordComparand(right, allowIndexedX: true));
                }

                if (TryHeldIndexedWordComparand(left, out _) && storageAccess.IsSideEffectFree(right))
                {
                    var computedRight = EmitWordComparand(right, allowIndexedX: false);
                    return (EmitWordComparand(left, allowIndexedX: true), computedRight);
                }
            }

            // Both operands are computed through the word scratch, so the left one waits on the
            // stack while the right one is evaluated, then in X (low byte) and Y (high byte),
            // which comparing bytes leaves untouched.
            EmitWordExpressionToStorage(left, NesRuntimeMemoryLayout.Runtime.IndexScratch, operands.WordTypeOf(left));
            builder.LoadAZeroPage(NesRuntimeMemoryLayout.Runtime.IndexScratch);
            PushTemporaryA();
            builder.LoadAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
            PushTemporaryA();
            var rightComparand = EmitWordComparand(right, allowIndexedX: false);
            PopTemporaryA();
            builder.TransferAToY();
            PopTemporaryA();
            builder.TransferAToX();
            return (new WordComparand(WordComparandKind.IndexRegisters), rightComparand);
        }

        // The other operand is a constant or direct storage, read without X.
        var leftComparand = EmitWordComparand(left, allowIndexedX: true);
        return (leftComparand, EmitWordComparand(right, allowIndexedX: true));
    }

    // A runtime-indexed element or field of a byte-backed type, with the base its bytes are read at.
    private bool TryRuntimeIndexedWordComparand(ExpressionSyntax expression, out ushort baseAddress, out string type, out Action emitIndexToX)
    {
        switch (expression)
        {
            case MemberAccessSyntax memberAccess when storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out var fieldName):
                type = scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName));
                baseAddress = RuntimeIndexedMemberBaseAddress(indexedBase, fieldName);
                emitIndexToX = () => EmitRuntimeMemberIndexToX(indexedBase);
                return IsByteBackedType(type);
            case IndexExpressionSyntax indexExpression when !operands.TryConstant(indexExpression.Index, out _):
                var array = LocalDeclarations.StorageName(indexExpression.Base);
                type = scopes.VariableStorageType(LocalDeclarations.IndexedElementName(array, 0));
                baseAddress = ArrayBaseAddress(array);
                var stride = StorageSize(type);
                emitIndexToX = () => EmitRuntimeIndexToX(indexExpression.Index, stride);
                // A single Address,X operand cannot represent both pages. Read the word once into scratch.
                return IsByteBackedType(type) && !NeedsWideOffset(array, type);
            default:
                baseAddress = 0;
                type = string.Empty;
                emitIndexToX = null!;
                return false;
        }
    }

    // A runtime-indexed operand whose element offset the call holds, so loading X touches no scratch.
    private bool TryHeldIndexedWordComparand(ExpressionSyntax expression, out ushort baseAddress)
    {
        baseAddress = 0;
        if (!TryRuntimeIndexedWordComparand(expression, out baseAddress, out _, out _))
        {
            return false;
        }

        return expression switch
        {
            MemberAccessSyntax memberAccess when storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out _) =>
                HoldsElementOffset(indexedBase.Index, storageAccess.StructArrayLayoutFor(LocalDeclarations.StorageName(indexedBase.Base)).Stride),
            IndexExpressionSyntax indexExpression =>
                HoldsElementOffset(indexExpression.Index, StorageSize(scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexExpression.Base), 0)))),
            _ => false,
        };
    }

    private bool IsComputedWordComparand(ExpressionSyntax expression) =>
        !operands.TryConstant(expression, out _) && !TryDirectStorageExpression(expression, out _, out _);

    // A computed operand stays in the word scratch. Comparing high bytes first lets
    // sign adjustment reuse its high byte after reading it, leaving the low byte intact.
    private WordComparand EmitWordComparand(ExpressionSyntax expression, bool allowIndexedX)
    {
        if (allowIndexedX && TryRuntimeIndexedWordComparand(expression, out var indexedBase, out var indexedType, out var emitIndexToX))
        {
            emitIndexToX();
            return new WordComparand(WordComparandKind.IndexedX, Address: indexedBase, Type: indexedType);
        }

        if (operands.TryConstant(expression, out var constant))
        {
            return new WordComparand(WordComparandKind.Constant, Constant: constant);
        }

        if (TryDirectStorageExpression(expression, out var address, out var type))
        {
            return new WordComparand(WordComparandKind.Storage, Address: address, Type: type);
        }

        EmitWordExpressionToStorage(expression, NesRuntimeMemoryLayout.Runtime.IndexScratch, operands.WordTypeOf(expression));
        return new WordComparand(WordComparandKind.Storage, Address: NesRuntimeMemoryLayout.Runtime.IndexScratch);
    }

    private void EmitCompareWordByte(WordComparand left, WordComparand right, bool highByte, bool signedHighByte)
    {
        EmitLoadWordByteToA(left, highByte, signedHighByte);
        if (right.Kind == WordComparandKind.Constant)
        {
            var value = WordByte(right.Constant, highByte);
            builder.CompareImmediate(signedHighByte ? value ^ 0x80 : value);
            return;
        }

        if (!signedHighByte && right.StoredByteAddress(highByte) is { } address)
        {
            if (right.Kind == WordComparandKind.IndexedX)
            {
                builder.CompareAbsoluteX(address);
            }
            else
            {
                builder.Compare(address);
            }

            return;
        }

        PushTemporaryA();
        EmitLoadWordByteToA(right, highByte, signedHighByte);
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        PopTemporaryA();
        builder.CompareZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
    }

    private void EmitLoadWordByteToA(WordComparand operand, bool highByte, bool signedHighByte)
    {
        switch (operand.Kind)
        {
            case WordComparandKind.Constant:
                var value = WordByte(operand.Constant, highByte);
                builder.LoadAImmediate(signedHighByte ? value ^ 0x80 : value);
                return;
            case WordComparandKind.IndexRegisters when highByte:
                builder.TransferYToA();
                break;
            case WordComparandKind.IndexRegisters:
                builder.TransferXToA();
                break;
            case WordComparandKind.IndexedX when operand.StoredByteAddress(highByte) is { } indexed:
                builder.LoadAIndexedX(indexed);
                break;
            case WordComparandKind.IndexedX when operand.Type == "i8":
                builder.LoadAIndexedX(operand.Address);
                EmitSignExtensionFromA();
                break;
            case WordComparandKind.Storage when operand.StoredByteAddress(highByte) is { } address:
                builder.LoadA(address);
                break;
            case WordComparandKind.Storage when operand.Type == "i8":
                builder.LoadA(operand.Address);
                EmitSignExtensionFromA();
                break;
            default:
                builder.LoadAImmediate(0);
                break;
        }

        if (signedHighByte)
        {
            builder.XorImmediate(0x80);
        }
    }

    private static int WordByte(int value, bool highByte)
    {
        return highByte ? (value >> 8) & 0xFF : value & 0xFF;
    }

    // Loads the operand, maps it to unsigned order when signed and compares it with the constant.
    private void EmitCompareWithConstant(ExpressionSyntax operand, int constant, bool signed)
    {
        EmitExpressionToA(operand);
        if (signed)
        {
            builder.XorImmediate(0x80);
        }

        builder.CompareImmediate(signed ? (constant & 0xFF) ^ 0x80 : constant);
    }

    // Signed relational comparison reuses the unsigned CMP path after flipping both operands' sign bit
    // (EOR #$80), which maps signed [-128,127] onto unsigned [0,255] while preserving order.
    private void EmitRelationalCompare(ExpressionSyntax left, ExpressionSyntax right, bool signed)
    {
        if (!signed)
        {
            EmitCompare(left, right);
            return;
        }

        EmitExpressionToA(left);
        builder.XorImmediate(0x80);
        PushTemporaryA();
        EmitExpressionToA(right);
        builder.XorImmediate(0x80);
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        PopTemporaryA();
        builder.CompareZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
    }

    OperandTypes IConditionJumpPort<WordComparand>.Operands => operands;

    IReadOnlyDictionary<string, CompilerGeneratedRomTable> IConditionJumpPort<WordComparand>.GeneratedRomTables => program.GeneratedRomTables;

    UserFunctionCallStack IConditionJumpPort<WordComparand>.UserFunctionCalls => userFunctionCallStack;

    string IConditionJumpPort<WordComparand>.CreateLabel(string prefix) => builder.CreateLabel(prefix);

    void IConditionJumpPort<WordComparand>.Place(string label) => builder.Label(label);

    void IConditionJumpPort<WordComparand>.Jump(string label) => builder.JumpAbsolute(label);

    void IConditionJumpPort<WordComparand>.JumpIfEqual(string label) => builder.BranchRelative(0xF0, label); // BEQ

    void IConditionJumpPort<WordComparand>.JumpIfNotEqual(string label) => builder.BranchRelative(0xD0, label); // BNE

    void IConditionJumpPort<WordComparand>.JumpIfLess(string label) => builder.BranchRelative(0x90, label); // BCC

    void IConditionJumpPort<WordComparand>.JumpIfNotLess(string label) => builder.BranchRelative(0xB0, label); // BCS

    void IConditionJumpPort<WordComparand>.EmitEqualityCompare(ExpressionSyntax left, ExpressionSyntax right) => EmitEqualityCompare(left, right);

    void IConditionJumpPort<WordComparand>.EmitTruthTest(ExpressionSyntax expression)
    {
        EmitExpressionToA(expression);
        EmitZeroTestOfA(expression);
    }

    void IConditionJumpPort<WordComparand>.EmitBoundArguments(BoundArgumentsExpressionSyntax bound, Action<ExpressionSyntax> emitValue) =>
        EmitBoundArguments(bound, emitValue);

    private void EmitBoundArguments(BoundArgumentsExpressionSyntax bound, Action<ExpressionSyntax> emitValue) =>
        statementEmitter.EmitBoundArguments(bound, emitValue);

    void IConditionJumpPort<WordComparand>.EmitCompareWithConstant(ExpressionSyntax operand, int constant, bool signed) => EmitCompareWithConstant(operand, constant, signed);

    void IConditionJumpPort<WordComparand>.EmitRelationalCompare(ExpressionSyntax left, ExpressionSyntax right, bool signed) => EmitRelationalCompare(left, right, signed);

    (WordComparand Left, WordComparand Right) IConditionJumpPort<WordComparand>.EmitWordComparands(BinaryExpressionSyntax comparison) => EmitWordComparands(comparison);

    void IConditionJumpPort<WordComparand>.EmitCompareWordByte(WordComparand left, WordComparand right, bool highByte, bool signedHighByte) =>
        EmitCompareWordByte(left, right, highByte, signedHighByte);

    // The high byte against 0 in signed order: less when its sign bit is set.
    void IConditionJumpPort<WordComparand>.EmitWordSignTest(WordComparand operand) =>
        EmitCompareWordByte(operand, new WordComparand(WordComparandKind.Constant), highByte: true, signedHighByte: true);

    IDisposable? IConditionJumpPort<WordComparand>.EnterHelperCall(FunctionSyntax function, FunctionCall call) =>
        callRecorder.EnterCall(function.Name, statementEmitter.LoopDepth, ClassifyCallArguments(function, call));

    bool IConditionJumpPort<WordComparand>.EntersSharedBody(FunctionSyntax function, FunctionCall call) => program.SharedBodyPlan.Of(function, call) is not null;

    void IExpressionPort<WordComparand>.EmitLoadAImmediate(int value) => builder.LoadAImmediate(value);

    void IExpressionPort<WordComparand>.EmitLoadAFromVariable(string name) => builder.LoadA(VariableAddress(name));

    void IExpressionPort<WordComparand>.EmitLoadAFromRuntimeIndexedMember(IndexExpressionSyntax indexedBase, string fieldName)
    {
        EmitRuntimeMemberIndexToX(indexedBase);
        builder.LoadAIndexedX(RuntimeIndexedMemberBaseAddress(indexedBase, fieldName));
    }

    void IExpressionPort<WordComparand>.EmitLoadAFromRuntimeIndex(string baseIdentifier, ExpressionSyntax index)
    {
        EmitRuntimeArrayRead(baseIdentifier, index, (address, _) => builder.LoadAIndexedX(address));
    }

}
