using System.Globalization;
using System.Text;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{
    // Before a jump back to a loop head that assumes HL holds an element address: HL already holds
    // it, holds another field through the same index (a move), or is computed again, as the head
    // would have computed it for the condition that reuses it.
    private void HoldLoopHeadAddress(Z80FamilyLoopAssumption? headAddress)
    {
        if (headAddress is null || builder.ElementAddresses.Unreachable)
        {
            return;
        }

        if (Equals(builder.ElementAddresses.Hl, headAddress.Address) || TryMoveHeldElementAddress(headAddress.Address))
        {
            return;
        }

        EmitElementAddressToHl(headAddress.Address);
    }

    public ICallExpansion CallExpansion => targetLowering;

    // A byte loop variable stepped by one: LD A,(i); INC A; LD (i),A, where ADD A,1 would take a
    // byte and 3 T-states (4 cycles on the SM83) more. A still holds the new value, which the test
    // right after it reads without loading it again (Z80FamilyBuilder.LoadA).
    public void EmitForIncrement(AssignmentSyntax increment)
    {
        if (increment is { OperatorSymbol: "+=" or "-=", Left: IdentifierLValue { Identifier: var name } }
            && Operands.TryConstant(increment.Right, out var step)
            && step == 1
            && !transientCaptures.Contains(name)
            && TryDirectStorageExpression(new IdentifierSyntax(name), out var address, out var type)
            && IsByteBackedLocalType(type, program.Enums)
            && !IsWordBackedType(type))
        {
            RequireMutableAssignmentTarget(increment.Left);
            builder.LoadA(address);
            if (increment.OperatorSymbol == "+=")
            {
                builder.IncrementA();
            }
            else
            {
                builder.DecrementA();
            }

            builder.StoreA(address);
            return;
        }

        EmitAssignment(increment);
    }

    void IStatementPort<WordComparand, Z80FamilyLoopAssumption?>.EmitIfFalse(ExpressionSyntax condition, string falseLabel) =>
        conditionJumps.EmitFalse(condition, falseLabel);

    // The head keeps the element address HL holds on entry only when the condition reuses it, and
    // each jump back then holds it again (#1374). Otherwise the head assumes nothing.
    Z80FamilyLoopAssumption? IStatementPort<WordComparand, Z80FamilyLoopAssumption?>.BeginLoop(string head, bool testsAtHead)
    {
        if (testsAtHead)
        {
            return builder.LoopHead(head);
        }

        builder.Label(head);
        return null;
    }

    Z80FamilyLoopAssumption? IStatementPort<WordComparand, Z80FamilyLoopAssumption?>.SettleLoopHead(Z80FamilyLoopAssumption? head)
    {
        if (head is not { Used: false })
        {
            return head;
        }

        builder.ElementAddresses.Withdraw(head);
        return null;
    }

    void IStatementPort<WordComparand, Z80FamilyLoopAssumption?>.HoldLoopHead(Z80FamilyLoopAssumption? head) =>
        HoldLoopHeadAddress(head);

    // A block the target starts assumes nothing about what HL holds, and leaves nothing assumed for
    // the target's code after it (#1166).
    void IStatementPort<WordComparand, Z80FamilyLoopAssumption?>.ForgetEntryAssumptions() =>
        builder.ElementAddresses.Forget();

    // Returns only jump forward to it, so it keeps what the code falling into it holds (#1374).
    void IStatementPort<WordComparand, Z80FamilyLoopAssumption?>.PlaceReturnLabel(string label) =>
        builder.ForwardLabel(label);

    // The target's prints know which child of the call that passes their text is emitted (#3404).
    bool IStatementPort<WordComparand, Z80FamilyLoopAssumption?>.TryEmitTextSinkCall(TextSinkCallSyntax call, Action<BlockSyntax> emit) =>
        targetLowering.TryEmitTextSinkCall(call, emit);

    /// <summary>Whether the statement being emitted is in setup position (<see cref="Statements{TWord, TLoop}.IsSetupPosition"/>).</summary>
    internal bool IsSetupPosition => statementEmitter.IsSetupPosition;

    internal void EmitBlockWithReturnTarget(BlockSyntax block, string labelPrefix) =>
        statementEmitter.EmitBlockWithReturnTarget(block, labelPrefix);

    private void EmitCompare(ExpressionSyntax left, ExpressionSyntax right)
    {
        if (Operands.TryConstant(right, out var rightConstant))
        {
            EmitExpressionToA(left);
            EmitCompareAImmediate(left, rightConstant);
            return;
        }

        if (Operands.TryConstant(left, out var leftConstant))
        {
            EmitExpressionToA(right);
            EmitCompareAImmediate(right, leftConstant);
            return;
        }

        // Two bytes that read changes nothing about, fixed storage or a ROM table at an index in fixed
        // storage, are compared reading the right one first, so neither waits on the stack:
        // LD A,(right); LD B,A; LD A,(left); CP B. A table's read leaves B as it was.
        if (IsPureByteRead(left) && IsPureByteRead(right))
        {
            EmitExpressionToA(right);
            builder.LoadBFromA();
            EmitExpressionToA(left);
            builder.CompareB();
            return;
        }

        EmitVariableOperandsToAAndB(left, right);
        builder.CompareB();
    }

    // CP n after the operand is in A. Comparing with zero needs only Z and a clear carry: OR A gives
    // both in one byte less, and a bitwise operation that produced A has already set them.
    private void EmitCompareAImmediate(ExpressionSyntax operand, int value)
    {
        if ((value & 0xFF) != 0)
        {
            builder.CompareImmediate(value);
            return;
        }

        EmitZeroTestOfA(operand);
    }

    // Sets Z from A and clears carry, as CP $00 would, after A was loaded with the expression.
    private void EmitZeroTestOfA(ExpressionSyntax expression)
    {
        if (!LeavesFlagsOfA(expression))
        {
            builder.OrAFromA();
        }
    }

    // A bitwise operation is the last instruction of these expressions, so Z already tells whether A
    // is zero and carry is clear.
    private static bool LeavesFlagsOfA(ExpressionSyntax expression) =>
        expression is BinaryExpressionSyntax { Operator.Symbol: "&" or "|" or "^" };

    private void EmitVariableOperandsToAAndB(ExpressionSyntax left, ExpressionSyntax right)
    {
        EmitExpressionToA(left);
        PushTemporaryAf();
        EmitExpressionToA(right);
        builder.LoadBFromA();
        PopTemporaryAf();
    }

    // A byte EmitExpressionToA reads with LD A,(nn) alone.
    private bool IsFixedByteLoad(ExpressionSyntax expression) =>
        expression switch
        {
            IdentifierSyntax { Identifier: "true" or "false" } => false,
            IdentifierSyntax identifier when transientCaptures.Contains(identifier.Identifier) => false,
            CastSyntax cast => IsFixedByteLoad(cast.Expression),
            IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax =>
                TryDirectStorageExpression(expression, out _, out var type) && IsByteBackedLocalType(type, program.Enums),
            _ => false,
        };

    // A byte read with no effect: fixed storage, or a ROM table's lookup at a constant index or one in fixed storage.
    private bool IsPureByteRead(ExpressionSyntax expression) =>
        IsFixedByteLoad(expression)
        || (expression is FunctionCall call
            && program.GeneratedRomTables.ContainsKey(call.Name)
            && call.Parameters.SingleOrDefault() is { } index
            && (Operands.TryConstant(index, out _) || IsFixedByteLoad(index)));

    // A word comparison reads the high bytes and then the low bytes of its operands. A computed
    // operand is evaluated once, before either byte is compared; constants and direct storage are
    // read where they live.
    internal enum WordComparandKind
    {
        Constant,
        Storage,
        De,
    }

    internal readonly record struct WordComparand(WordComparandKind Kind, int Constant = 0, ushort Address = 0, string Type = "u16");

    private (WordComparand Left, WordComparand Right) EmitWordComparands(BinaryExpressionSyntax comparison)
    {
        var left = Operands.ByteComparand(comparison, comparison.Left);
        var right = Operands.ByteComparand(comparison, comparison.Right);
        if (IsComputedWordComparand(right)
            && (IsComputedWordComparand(left) || (!Operands.TryConstant(left, out _) && !storageAccess.IsSideEffectFree(right))))
        {
            if (IsComputedWordComparand(left))
            {
                // A runtime-indexed element is read through HL into DE without the word scratch, so the
                // other operand is computed into the scratch first and neither waits on the stack. The
                // left operand is computed after the right one only when the right one has no effects.
                if (IsRuntimeIndexedWordOperand(right))
                {
                    var computedLeft = EmitWordComparand(left, inDe: false);
                    return (computedLeft, EmitWordComparand(right, inDe: true));
                }

                if (IsRuntimeIndexedWordOperand(left) && storageAccess.IsSideEffectFree(right))
                {
                    var computedRight = EmitWordComparand(right, inDe: false);
                    return (EmitWordComparand(left, inDe: true), computedRight);
                }
            }

            // Otherwise both are computed through the word scratch, so the left one waits in DE
            // while the right one is evaluated.
            EmitWordOperandToDe(left);
            PushTemporaryDe();
            var rightComparand = EmitWordComparand(right, inDe: false);
            PopTemporaryDe();
            return (new WordComparand(WordComparandKind.De), rightComparand);
        }

        // At most one operand is computed, and the other is a constant or fixed storage that is
        // read without DE, so a runtime-indexed operand can wait in DE.
        var leftComparand = EmitWordComparand(left, inDe: true);
        return (leftComparand, EmitWordComparand(right, inDe: true));
    }

    private bool IsComputedWordComparand(ExpressionSyntax expression)
    {
        var unwrapped = UnwrapWordCast(expression);
        return !Operands.TryConstant(unwrapped, out _) && !TryDirectStorageExpression(unwrapped, out _, out _);
    }

    private WordComparand EmitWordComparand(ExpressionSyntax expression, bool inDe)
    {
        var unwrapped = UnwrapWordCast(expression);
        if (inDe && TryEmitRuntimeIndexedWordToDe(unwrapped))
        {
            return new WordComparand(WordComparandKind.De);
        }

        if (Operands.TryConstant(unwrapped, out var constant))
        {
            return new WordComparand(WordComparandKind.Constant, Constant: constant);
        }

        if (inDe && unwrapped is BinaryExpressionSyntax sum && IsSimpleWordSum(sum))
        {
            EmitSimpleWordSumToDe(sum);
            return new WordComparand(WordComparandKind.De);
        }

        if (inDe && unwrapped is BinaryExpressionSyntax arith && LanguageFrontend.IsWordArithmeticOrBitwiseOperator(arith.Operator.Symbol))
        {
            EmitWordArithmeticToDe(arith);
            return new WordComparand(WordComparandKind.De);
        }

        if (TryDirectStorageExpression(unwrapped, out var address, out var type))
        {
            return new WordComparand(WordComparandKind.Storage, Address: address, Type: type);
        }

        EmitWordExpressionToStorage(expression, storageLayout.WordScratchLow, Operands.WordTypeOf(expression));
        return new WordComparand(WordComparandKind.Storage, Address: storageLayout.WordScratchLow);
    }

    private void EmitCompareWordByte(WordComparand left, WordComparand right, bool highByte, bool signedHighByte)
    {
        if (right.Kind == WordComparandKind.Constant)
        {
            EmitLoadWordByteToA(left, highByte, signedHighByte);
            var value = WordByte(right.Constant, highByte);
            var comparand = signedHighByte ? value ^ 0x80 : value;
            if (comparand == 0)
            {
                builder.OrAFromA();
            }
            else
            {
                builder.CompareImmediate(comparand);
            }

            return;
        }

        // Both bytes are already evaluated, so reading one changes nothing about the other: the right
        // one goes to B first, and the left one then loads into A without waiting on the stack.
        EmitLoadWordByteToA(right, highByte, signedHighByte);
        builder.LoadBFromA();
        EmitLoadWordByteToA(left, highByte, signedHighByte);
        builder.CompareB();
    }

    private void EmitLoadWordByteToA(WordComparand operand, bool highByte, bool signedHighByte)
    {
        switch (operand.Kind)
        {
            case WordComparandKind.Constant:
                var value = WordByte(operand.Constant, highByte);
                builder.LoadAImmediate(signedHighByte ? value ^ 0x80 : value);
                return;
            case WordComparandKind.De when highByte:
                builder.LoadAFromD();
                break;
            case WordComparandKind.De:
                builder.LoadAFromE();
                break;
            case WordComparandKind.Storage when !highByte:
                builder.LoadA(operand.Address);
                break;
            case WordComparandKind.Storage when IsWordBackedType(operand.Type):
                builder.LoadA(HighAddress(operand.Address));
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
            builder.CompareImmediate(constant ^ 0x80);
            return;
        }

        EmitCompareAImmediate(operand, constant);
    }

    // Signed relational comparison reuses the unsigned CP path after flipping both operands' sign bit
    // (XOR 0x80), which maps signed [-128,127] onto unsigned [0,255] while preserving order.
    private void EmitRelationalCompare(ExpressionSyntax left, ExpressionSyntax right, bool signed)
    {
        if (!signed)
        {
            EmitCompare(left, right);
            return;
        }

        EmitExpressionToA(left);
        builder.XorImmediate(0x80);
        PushTemporaryAf();
        EmitExpressionToA(right);
        builder.XorImmediate(0x80);
        builder.LoadBFromA();
        PopTemporaryAf();
        builder.CompareB();
    }

    OperandTypes IConditionJumpPort<WordComparand>.Operands => Operands;

    IReadOnlyDictionary<string, CompilerGeneratedRomTable> IConditionJumpPort<WordComparand>.GeneratedRomTables => program.GeneratedRomTables;

    UserFunctionCallStack IConditionJumpPort<WordComparand>.UserFunctionCalls => userFunctionCallStack;

    string IConditionJumpPort<WordComparand>.CreateLabel(string prefix) => builder.CreateLabel(prefix);

    void IConditionJumpPort<WordComparand>.Place(string label) => builder.Label(label);

    void IConditionJumpPort<WordComparand>.Jump(string label) => builder.JumpAbsolute(label);

    void IConditionJumpPort<WordComparand>.JumpIfEqual(string label) => builder.JumpAbsolute(0xCA, label); // JP Z

    void IConditionJumpPort<WordComparand>.JumpIfNotEqual(string label) => builder.JumpAbsolute(0xC2, label); // JP NZ

    void IConditionJumpPort<WordComparand>.JumpIfLess(string label) => builder.JumpAbsolute(0xDA, label); // JP C

    void IConditionJumpPort<WordComparand>.JumpIfNotLess(string label) => builder.JumpAbsolute(0xD2, label); // JP NC

    void IConditionJumpPort<WordComparand>.EmitEqualityCompare(ExpressionSyntax left, ExpressionSyntax right) => EmitCompare(left, right);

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

    IDisposable? IConditionJumpPort<WordComparand>.EnterHelperCall(FunctionSyntax function, FunctionCall call) => null;

    bool IConditionJumpPort<WordComparand>.EntersSharedBody(FunctionSyntax function, FunctionCall call) => program.SharedBodyPlan.Of(function, call) is not null;
    void IExpressionPort<WordComparand>.EmitLoadAImmediate(int value) => builder.LoadAImmediate(value);

    void IExpressionPort<WordComparand>.EmitLoadAFromVariable(string name) => builder.LoadA(VariableAddress(name));

    void IExpressionPort<WordComparand>.EmitLoadAFromRuntimeIndexedMember(IndexExpressionSyntax indexedBase, string fieldName)
    {
        EmitRuntimeIndexedMemberAddressToHl(indexedBase, fieldName);
        builder.LoadAFromHl();
    }

    void IExpressionPort<WordComparand>.EmitLoadAFromRuntimeIndex(string baseIdentifier, ExpressionSyntax index)
    {
        EmitRuntimeIndexedAddressToHl(baseIdentifier, index);
        builder.LoadAFromHl();
    }

}
