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
    public void EmitTransientCaptureToA(string name)
    {
        var stackOffset = 1 + transientStackByteBias + (transientCaptures.CapturesAbove(name) * 2);
        builder.LoadHlFromSpOffset(stackOffset);
        builder.LoadAFromHl();
    }

    internal void PushTemporaryAf()
    {
        builder.PushAf();
        transientStackByteBias += 2;
    }

    internal void PopTemporaryAf()
    {
        transientStackByteBias -= 2;
        builder.PopAf();
    }

    internal void PushTemporaryHl()
    {
        builder.PushHl();
        builder.ElementAddresses.SaveHl();
        transientStackByteBias += 2;
    }

    // The element address HL held at the push comes back with it (#1374).
    internal void PopTemporaryHl()
    {
        transientStackByteBias -= 2;
        builder.PopHl();
        builder.ElementAddresses.RestoreHl();
    }

    internal void PushTemporaryDe()
    {
        builder.PushDe();
        transientStackByteBias += 2;
    }

    internal void PopTemporaryDe()
    {
        transientStackByteBias -= 2;
        builder.PopDe();
    }

    internal void PushTemporaryBc()
    {
        builder.PushBc();
        transientStackByteBias += 2;
    }

    internal void PopTemporaryBc()
    {
        transientStackByteBias -= 2;
        builder.PopBc();
    }


    // Storage a lazy, program-wide allocation names: no scope open now gives it back (#1433).
    private int DeclarePinnedVariable(string name, string type, StorageOrigin origin) =>
        DeclareVariable(name, type, origin, StoragePlacement.Scalar, pinned: true);

    private int DeclareVariable(string name, string type, StorageOrigin origin, StoragePlacement placement, bool pinned)
    {
        if (!scopes.MarkDeclared(name))
        {
            throw new InternalCompilerError($"Variable '{name}' is already declared.");
        }

        if (pinned)
        {
            localStorage.DeclarePinned(name);
        }
        else
        {
            localStorage.Declare(name);
        }

        if (variables.TryGetValue(name, out var preallocatedAddress))
        {
            if (!usesPreallocatedStorage
                || !variableTypes.TryGetValue(name, out var preallocatedType)
                || !string.Equals(preallocatedType, type, StringComparison.Ordinal))
            {
                throw new InternalCompilerError($"Variable '{name}' is already declared.");
            }

            localStorage.RequirePlannedAddressFree(name, preallocatedAddress, StorageSize(type), pinned);
            variableOrigins.Add(name, origin);
            return preallocatedAddress;
        }

        var size = StorageSize(type);
        var address = AllocateStorage(size, UserStorageRequest.Variable(name, size, origin), placement, pinned);
        variables.Add(name, address);
        variableTypes.Add(name, type);
        variableOrigins.Add(name, origin);
        return address;
    }

    /// <summary>What each variable is for, by its name, as the declaration that took its storage says.</summary>
    internal IReadOnlyDictionary<string, StorageOrigin> StorageOrigins => variableOrigins;

    private int AllocateStorage(int size, UserStorageRequest request, StoragePlacement placement, bool pinned) =>
        localStorage.Allocate(size, placement, request, pinned);

    /// <summary>Allocates a pinned compiler-owned byte from user storage and records it for the build report.</summary>
    internal ushort ReservePinnedCompilerByte(string construct, string reason, SourceSpan span)
    {
        var address = EmitAddress(AllocateStorage(1, UserStorageRequest.Scratch(1), StoragePlacement.Temporary, pinned: true));
        storageRecorder.Record(1, address, construct, reason, span);
        return address;
    }

    /// <summary>
    /// Raises <see cref="CapacityExceededException"/> with the program's whole user RAM need once all
    /// declarations and shared bodies have been allocated, before a ROM is emitted.
    /// </summary>
    internal void RequireUserRamFits()
    {
        if (!localStorage.HasOverflowed)
        {
            return;
        }

        throw CapacityExceededException.UserRamExhausted(
            storageLayout.TargetName,
            storageLayout.ReserveName,
            localStorage,
            variables.Select(variable => new UserStorageVariable(variable.Key, variable.Value, StorageSize(variableTypes[variable.Key]))),
            variableOrigins);
    }

    // Overflowed allocations live in synthetic high address spaces so regions never collide while
    // collecting the whole need; emitted instructions are discarded, so a valid placeholder suffices.
    private ushort EmitAddress(int address) =>
        ScopedLocalStorage.IsOverflowAddress(address)
            ? storageLayout.UserLocalsStart
            : checked((ushort)address);

    string ILocalDeclarationPort.TargetName => targetName;

    IReadOnlyDictionary<string, StructSyntax> ILocalDeclarationPort.Structs => program.Structs;

    ProgramFunctions ILocalDeclarationPort.Functions => program.Functions;

    CompilerStorageRecorder ILocalDeclarationPort.StorageRecorder => storageRecorder;

    /// <summary>The build report's compiler storage, where a target's own fixed storage for a construct is recorded too.</summary>
    internal CompilerStorageRecorder StorageRecorder => storageRecorder;

    IReadOnlyDictionary<string, EnumSyntax> ILocalDeclarationPort.Enums => program.Enums;

    int ILocalDeclarationPort.DeclareVariable(string name, string type, StorageOrigin origin, StoragePlacement placement) =>
        DeclareVariable(name, type, origin, placement, pinned: false);

    int ILocalDeclarationPort.BindExplicitVariable(string name, string type, int expectedAddress, StorageOrigin origin)
    {
        if (!scopes.MarkDeclared(name))
        {
            throw new InternalCompilerError($"Variable '{name}' is already declared.");
        }

        localStorage.Declare(name);

        if (variables.TryGetValue(name, out var preallocatedAddress))
        {
            if (!usesPreallocatedStorage
                || !variableTypes.TryGetValue(name, out var preallocatedType)
                || !string.Equals(preallocatedType, type, StringComparison.Ordinal))
            {
                throw new InternalCompilerError($"Variable '{name}' is already declared.");
            }

            localStorage.RequirePlannedAddressFree(name, preallocatedAddress, StorageSize(type), pinned: false);
            variableOrigins.Add(name, origin);
            return preallocatedAddress;
        }

        variables.Add(name, expectedAddress);
        variableTypes.Add(name, type);
        variableOrigins.Add(name, origin);
        return expectedAddress;
    }

    // A storage plan placed every array and explicit layout already, so its fields find their planned addresses.
    int ILocalDeclarationPort.ReserveStorage(int size, UserStorageRequest request, StoragePlacement placement)
    {
        if (usesPreallocatedStorage)
        {
            return 0;
        }

        return AllocateStorage(size, request, placement, pinned: false);
    }

    int ILocalDeclarationPort.VariableAddress(string name) => RawVariableAddress(name);

    bool ILocalDeclarationPort.TryGetVariable(string scopedName, out int address, out string type)
    {
        if (variables.TryGetValue(scopedName, out var variableAddress))
        {
            address = variableAddress;
            type = variableTypes[scopedName];
            return true;
        }

        address = 0;
        type = string.Empty;
        return false;
    }

    void ILocalDeclarationPort.EmitZeroToStorage(int address, string type)
    {
        var storageAddress = EmitAddress(address);
        builder.LoadAImmediate(0);
        builder.StoreA(storageAddress);
        if (IsWordBackedType(type))
        {
            builder.StoreA(HighAddress(storageAddress));
        }
    }

    void ILocalDeclarationPort.EmitZeroBytes(IReadOnlyList<int> addresses)
    {
        builder.LoadAImmediate(0);
        foreach (var address in addresses)
        {
            builder.StoreA(EmitAddress(address));
        }
    }

    void ILocalDeclarationPort.EmitExpressionToStorage(ExpressionSyntax expression, int address, string type) =>
        EmitExpressionToStorage(expression, EmitAddress(address), type);

    // A capture takes the two bytes of AF, A the one at the higher address.
    void ILocalDeclarationPort.EmitTransientPush(ExpressionSyntax value)
    {
        EmitExpressionToA(value);
        builder.PushAf();
    }

    void ILocalDeclarationPort.EmitTransientPop() => builder.PopAf();

    void ILocalDeclarationPort.EmitExpressionToA(ExpressionSyntax value) => EmitExpressionToA(value);

    // C keeps the value, which a pop of AF overwrites in A.
    void ILocalDeclarationPort.EmitSaveA() => builder.LoadCFromA();

    void ILocalDeclarationPort.EmitRestoreA() => builder.LoadAFromC();

    private void EmitExpressionToStorage(ExpressionSyntax expression, ushort address, string type)
    {
        if (IsWordBackedType(type))
        {
            EmitWordExpressionToStorage(expression, address, type);
            return;
        }

        targetLowering.ValidateNarrowing(expression, type);
        EmitExpressionToA(expression);
        builder.StoreA(address);
    }

    private void EmitWordExpressionToStorage(ExpressionSyntax expression, ushort address, string targetType)
    {
        if (expression is BoundArgumentsExpressionSyntax bound)
        {
            EmitBoundArguments(bound, expr => EmitWordExpressionToStorage(expr, address, targetType));
            return;
        }

        if (expression is AssignmentSyntax assignmentExpr)
        {
            EmitWordAssignmentValueToStorage(assignmentExpr, address, targetType);
            return;
        }

        if (Operands.TryConstant(expression, out var constant))
        {
            EmitStoreWordImmediate(address, constant);
            return;
        }

        switch (expression)
        {
            case CastSyntax cast:
                if (IsWordBackedType(cast.Type))
                {
                    EmitWordExpressionToStorage(cast.Expression, address, cast.Type);
                    return;
                }

                EmitExpressionToA(cast.Expression);
                builder.StoreA(address);
                EmitHighByteFromLowAToStorage(HighAddress(address), cast.Type);
                return;
            case IdentifierSyntax { Identifier: "true" }:
                EmitStoreWordImmediate(address, 1);
                return;
            case IdentifierSyntax { Identifier: "false" }:
                EmitStoreWordImmediate(address, 0);
                return;
            case IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax when TryDirectStorageExpression(expression, out var sourceAddress, out var sourceType):
                EmitCopyToWordStorage(sourceAddress, sourceType, address);
                return;
            case MemberAccessSyntax memberAccess when storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out var fieldName):
                EmitRuntimeIndexedMemberAddressToHl(indexedBase, fieldName);
                EmitRuntimeStorageFromHlToWordStorage(address, scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName)));
                return;
            case IndexExpressionSyntax indexExpression:
                EmitRuntimeIndexedAddressToHl(LocalDeclarations.StorageName(indexExpression.Base), indexExpression.Index);
                EmitRuntimeStorageFromHlToWordStorage(address, scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexExpression.Base), 0)));
                return;
            case FunctionCall call:
                if (TryEmitWordValueFunctionToStorage(call, address, targetType))
                {
                    return;
                }

                EmitValueCallToA(call);
                builder.StoreA(address);
                builder.LoadAImmediate(0);
                builder.StoreA(HighAddress(address));
                return;
            case ConditionalExpressionSyntax conditional:
                EmitWordConditionalExpressionToStorage(conditional, address, targetType);
                return;
            case UnaryExpressionSyntax unary when expressions.IsBooleanValue(unary):
                expressions.EmitBoolean(unary);
                builder.StoreA(address);
                builder.LoadAImmediate(0);
                builder.StoreA(HighAddress(address));
                return;
            case BinaryExpressionSyntax binary when expressions.IsBooleanValue(binary):
                expressions.EmitBoolean(binary);
                builder.StoreA(address);
                builder.LoadAImmediate(0);
                builder.StoreA(HighAddress(address));
                return;
            case BinaryExpressionSyntax sum when IsSimpleWordSum(sum):
                if (TryEmitSimpleWordSumToStorage(sum, address))
                {
                    return;
                }

                // DE holds the result until the destination is written, so the destination may be read by the operands.
                EmitSimpleWordSumToDe(sum);
                EmitStoreDeToWordStorage(address);
                return;
            case BinaryExpressionSyntax { Operator.Symbol: "+" or "-" } binary
                when address != storageLayout.WordScratchLow && storageAccess.ExpressionMayReadWordAt(binary.Right, address):
                // The left operand is stored in the destination before the right operand is read, so
                // a right operand that reads the destination is evaluated through the word scratch.
                EmitWordExpressionToStorage(binary, storageLayout.WordScratchLow, targetType);
                EmitCopyToWordStorage(storageLayout.WordScratchLow, "u16", address);
                return;
            case BinaryExpressionSyntax binary when LanguageFrontend.IsWordArithmeticOrBitwiseOperator(binary.Operator.Symbol):
                EmitWordArithmeticToDe(binary);
                EmitStoreDeToWordStorage(address);
                return;
            case BinaryExpressionSyntax { Operator.Symbol: "+" } binary:
                EmitWordExpressionToStorage(binary.Left, address, targetType);
                EmitAddWordIntoStorage(address, binary.Right);
                return;
            case BinaryExpressionSyntax { Operator.Symbol: "-" } binary:
                EmitWordExpressionToStorage(binary.Left, address, targetType);
                EmitSubtractWordFromStorage(address, binary.Right);
                return;
            default:
                EmitExpressionToA(expression);
                builder.StoreA(address);
                builder.LoadAImmediate(0);
                builder.StoreA(HighAddress(address));
                return;
        }
    }

    private void EmitRuntimeStorageFromHlToWordStorage(ushort address, string sourceType)
    {
        builder.LoadAFromHl();
        builder.StoreA(address);
        if (IsWordBackedType(sourceType))
        {
            builder.IncrementHl();
            builder.LoadAFromHl();
        }
        else if (sourceType == "i8")
        {
            EmitSignExtensionFromA();
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.StoreA(HighAddress(address));
    }

    private void EmitWordConditionalExpressionToStorage(ConditionalExpressionSyntax conditional, ushort address, string targetType)
    {
        // A selection the fold keeps for its type names the arm its constant condition selects, computed as the
        // selection's value: the other arm is only its type and holds no code (ConditionalExpressionSyntax.Selects).
        if (conditional.Selects is { } selectsTrue)
        {
            EmitWordExpressionToStorage(selectsTrue ? conditional.WhenTrue : conditional.WhenFalse, address, targetType);
            return;
        }

        var falseLabel = builder.CreateLabel("word_conditional_false");
        var endLabel = builder.CreateLabel("word_conditional_end");

        conditionJumps.Emit(conditional.Condition, falseLabel, jumpWhenTrue: false);
        EmitWordExpressionToStorage(conditional.WhenTrue, address, targetType);
        builder.JumpAbsolute(endLabel);
        builder.Label(falseLabel);
        EmitWordExpressionToStorage(conditional.WhenFalse, address, targetType);
        builder.Label(endLabel);
    }

    // Dialect cycle comparisons that decide whether 16-bit pair transfers/arithmetic beat byte-by-byte sequences.
    private bool PreferHlWordTransfer =>
        builder.Dialect.LoadHlAbsolute(storageLayout.UserLocalsStart).Cycles
        + builder.Dialect.StoreHlAbsolute(storageLayout.UserLocalsStart).Cycles
        < 2 * (builder.Dialect.LoadAAbsolute(storageLayout.UserLocalsStart).Cycles
               + builder.Dialect.StoreAAbsolute(storageLayout.UserLocalsStart).Cycles);

    private bool PreferDeWordTransfer =>
        builder.Dialect.LoadDeAbsolute(storageLayout.UserLocalsStart).Cycles
        + builder.Dialect.StoreDeAbsolute(storageLayout.UserLocalsStart).Cycles
        < 2 * (builder.Dialect.LoadAAbsolute(storageLayout.UserLocalsStart).Cycles
               + builder.Dialect.StoreAAbsolute(storageLayout.UserLocalsStart).Cycles);

    private bool PreferBcWordLoad =>
        builder.Dialect.LoadBcAbsolute(storageLayout.UserLocalsStart).Cycles
        < 2 * builder.Dialect.LoadAAbsolute(storageLayout.UserLocalsStart).Cycles;

    // HL = left +/- right when HL is free, the dialect prefers 16-bit HL ops, left is a direct word,
    // and right is a constant or a direct word. Reads both operands before any destination store.
    private bool TryEmitDirectWordSumToHl(ExpressionSyntax left, bool subtract, ExpressionSyntax right) =>
        !Operands.TryConstant(left, out _)
        && TryDirectStorageExpression(left, out var leftAddress, out var leftType)
        && IsWordBackedType(leftType)
        && TryEmitDirectWordSumToHl(leftAddress, subtract, right);

    private bool TryEmitDirectWordSumToHl(ushort leftAddress, bool subtract, ExpressionSyntax right)
    {
        if (!CanUseHlForWordOp || !PreferHlWordTransfer)
        {
            return false;
        }

        if (Operands.TryConstant(right, out var constant))
        {
            builder.LoadHlAbsolute(leftAddress);
            EmitAddOffsetToHl(unchecked((short)(subtract ? -constant : constant)), keepDe: false);
            return true;
        }

        if (TryDirectStorageExpression(right, out var rightAddress, out var rightType) && IsWordBackedType(rightType))
        {
            builder.LoadHlAbsolute(leftAddress);
            builder.LoadDeAbsolute(rightAddress);
            if (subtract) builder.SubtractDeFromHl();
            else builder.AddHlDe();
            return true;
        }

        return false;
    }

    private bool TryEmitSimpleWordSumToStorage(BinaryExpressionSyntax sum, ushort address)
    {
        var subtract = sum.Operator.Symbol == "-";
        var left = UnwrapWordCast(sum.Left);
        var right = UnwrapWordCast(sum.Right);
        if (TryEmitDirectWordSumToHl(left, subtract, right))
        {
            builder.StoreHlAbsolute(address);
            return true;
        }

        if (storageAccess.ExpressionMayReadWordAt(right, address))
        {
            return false;
        }

        var result = new WordSite(address, "u16");
        if (left is BinaryExpressionSyntax leftSum && IsSimpleWordSum(leftSum))
        {
            EmitSimpleWordSumToDe(leftSum);
            EmitWordStepToTarget(null, subtract, right, result);
            return true;
        }

        if (!Operands.TryConstant(left, out _)
            && TryDirectStorageExpression(left, out var leftAddress, out var leftType)
            && leftType != "i8"
            && (leftAddress == address || !storageAccess.ExpressionMayReadWordAt(left, address)))
        {
            EmitWordStepToTarget(left, subtract, right, result);
            return true;
        }

        EmitWordOperandToDe(left);
        EmitWordStepToTarget(null, subtract, right, result);
        return true;
    }

    private void EmitStoreWordImmediate(ushort address, int value)
    {
        var low = value & 0xFF;
        var high = (value >> 8) & 0xFF;
        if (low != high)
        {
            if (CanUseHlForWordOp && PreferHlWordTransfer)
            {
                builder.LoadHl(unchecked((ushort)value));
                builder.StoreHlAbsolute(address);
                return;
            }

            if (PreferDeWordTransfer)
            {
                builder.LoadDe(unchecked((ushort)value));
                builder.StoreDeAbsolute(address);
                return;
            }
        }

        builder.LoadAImmediate(low);
        builder.StoreA(address);
        builder.LoadAImmediate(high);
        builder.StoreA(HighAddress(address));
    }

    internal void EmitStoreSplitWordImmediate(ushort lowAddress, ushort highAddress, int value)
    {
        builder.LoadAImmediate(value & 0xFF);
        builder.StoreA(lowAddress);
        builder.LoadAImmediate((value >> 8) & 0xFF);
        builder.StoreA(highAddress);
    }

    private void EmitCopyToWordStorage(ushort sourceAddress, string sourceType, ushort targetAddress)
    {
        if (IsWordBackedType(sourceType))
        {
            if (CanUseHlForWordOp && PreferHlWordTransfer)
            {
                builder.LoadHlAbsolute(sourceAddress);
                builder.StoreHlAbsolute(targetAddress);
                return;
            }

            if (PreferDeWordTransfer)
            {
                builder.LoadDeAbsolute(sourceAddress);
                builder.StoreDeAbsolute(targetAddress);
                return;
            }
        }

        builder.LoadA(sourceAddress);
        builder.StoreA(targetAddress);

        if (IsWordBackedType(sourceType))
        {
            builder.LoadA(HighAddress(sourceAddress));
        }
        else if (sourceType == "i8")
        {
            builder.LoadA(sourceAddress);
            EmitSignExtensionFromA();
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.StoreA(HighAddress(targetAddress));
    }

    private void EmitAddWordIntoStorage(ushort address, ExpressionSyntax right)
    {
        var destination = new WordSite(address, "u16");
        var unwrappedRight = UnwrapWordCast(right);
        if (TryEmitDirectWordUpdateInHl(address, subtract: false, unwrappedRight))
        {
            return;
        }

        if (Operands.TryConstant(unwrappedRight, out var constant))
        {
            EmitWordStep(destination, subtract: false, null, constant, destination);
            return;
        }

        if (unwrappedRight is BinaryExpressionSyntax rightSum && IsSimpleWordSum(rightSum))
        {
            // The right operand is evaluated in DE, so the destination, the word scratch included, waits in memory.
            EmitSimpleWordSumToDe(rightSum);
            EmitAddDeIntoWordStorage(address, subtract: false);
            return;
        }

        if (!TryDirectStorageExpression(unwrappedRight, out var rightAddress, out var rightType))
        {
            if (address == storageLayout.WordScratchLow)
            {
                EmitWordScratchArithmetic(right, subtract: false);
                return;
            }

            EmitWordExpressionToStorage(right, storageLayout.WordScratchLow, Operands.WordTypeOf(right));
            rightAddress = storageLayout.WordScratchLow;
            rightType = "u16";
        }

        EmitWordStep(destination, subtract: false, new WordSite(rightAddress, rightType), 0, destination);
    }

    private void EmitSubtractWordFromStorage(ushort address, ExpressionSyntax right)
    {
        var destination = new WordSite(address, "u16");
        var unwrappedRight = UnwrapWordCast(right);
        if (TryEmitDirectWordUpdateInHl(address, subtract: true, unwrappedRight))
        {
            return;
        }

        if (Operands.TryConstant(unwrappedRight, out var constant))
        {
            EmitWordStep(destination, subtract: true, null, constant, destination);
            return;
        }

        if (unwrappedRight is BinaryExpressionSyntax rightSum && IsSimpleWordSum(rightSum))
        {
            // The right operand is evaluated in DE, so the destination, the word scratch included, waits in memory.
            EmitSimpleWordSumToDe(rightSum);
            EmitAddDeIntoWordStorage(address, subtract: true);
            return;
        }

        if (!TryDirectStorageExpression(unwrappedRight, out var rightAddress, out var rightType))
        {
            if (address == storageLayout.WordScratchLow)
            {
                EmitWordScratchArithmetic(right, subtract: true);
                return;
            }

            EmitWordExpressionToStorage(right, storageLayout.WordScratchLow, Operands.WordTypeOf(right));
            rightAddress = storageLayout.WordScratchLow;
            rightType = "u16";
        }

        EmitWordStep(destination, subtract: true, new WordSite(rightAddress, rightType), 0, destination);
    }

    private bool TryEmitDirectWordUpdateInHl(ushort address, bool subtract, ExpressionSyntax right)
    {
        if (!TryEmitDirectWordSumToHl(address, subtract, right))
        {
            return false;
        }

        builder.StoreHlAbsolute(address);
        return true;
    }

    private void EmitAddDeIntoWordStorage(ushort address, bool subtract)
    {
        builder.LoadA(address);
        if (subtract) builder.SubtractE();
        else builder.AddAFromE();
        builder.StoreA(address);
        builder.LoadA(HighAddress(address));
        if (subtract) builder.SbcD();
        else builder.AdcAFromD();
        builder.StoreA(HighAddress(address));
    }

    // A word in fixed storage, or in DE when it is null where a site is optional.
    private readonly record struct WordSite(ushort Address, string Type);

    // result = left +/- right, where left and result are fixed storage or DE (null) and right is fixed
    // storage or, when null, the constant. A word right operand loads BC when BC is free and the dialect
    // prefers it; otherwise everything goes through A and B. The destination may be the word scratch of
    // an indexed assignment, so nothing is hoisted into it. Sign-extending an i8 right operand clobbers
    // the carry, so its high byte waits in C (pushing BC when an enclosing store saved a byte in C), and
    // an i8 left operand is read before the step by the caller.
    private void EmitWordStep(WordSite? left, bool subtract, WordSite? right, int constant, WordSite? result)
    {
        if (left is null && right is null && result is null)
        {
            EmitAddOffsetToDe(unchecked((short)(subtract ? -constant : constant)));
            return;
        }

        if (right is { } rightWord && IsWordBackedType(rightWord.Type) && PreferBcWordLoad && CanUseBcForWordOp)
        {
            builder.LoadBcAbsolute(rightWord.Address);
            if (left is { } leftLow) builder.LoadA(leftLow.Address);
            else builder.LoadAFromE();

            if (subtract) builder.SubtractAFromC();
            else builder.AddAFromC();

            if (result is { } resLow) builder.StoreA(resLow.Address);
            else builder.LoadEFromA();

            if (left is { } leftHigh) EmitLoadHighByteToA(leftHigh.Address, leftHigh.Type);
            else builder.LoadAFromD();

            if (subtract) builder.SbcB();
            else builder.AdcAFromB();

            if (result is { } resHigh) builder.StoreA(HighAddress(resHigh.Address));
            else builder.LoadDFromA();
            return;
        }

        var hoistI8HighByte = right is { Type: "i8" };
        var savedBcForI8 = hoistI8HighByte && !CanUseBcForWordOp;
        if (savedBcForI8)
        {
            PushTemporaryBc();
        }

        if (right is { } rightSite)
        {
            if (hoistI8HighByte)
            {
                EmitLoadHighByteToB(rightSite.Address, rightSite.Type);
                builder.LoadCFromA();
            }

            builder.LoadA(rightSite.Address);
            builder.LoadBFromA();
        }

        if (left is { } leftSite) builder.LoadA(leftSite.Address);
        else builder.LoadAFromE();

        if (right is null)
        {
            if (subtract) builder.SubtractAImmediate(constant & 0xFF);
            else builder.AddAImmediate(constant & 0xFF);
        }
        else if (subtract) builder.SubtractB();
        else builder.AddAFromB();

        if (result is { } resultSite) builder.StoreA(resultSite.Address);
        else builder.LoadEFromA();

        if (right is { } highRight)
        {
            if (hoistI8HighByte)
            {
                builder.LoadAFromC();
                builder.LoadBFromA();
            }
            else
            {
                EmitLoadHighByteToB(highRight.Address, highRight.Type);
            }
        }

        if (left is { } highLeft) EmitLoadHighByteToA(highLeft.Address, highLeft.Type);
        else builder.LoadAFromD();

        if (right is null)
        {
            if (subtract) builder.SbcAImmediate((constant >> 8) & 0xFF);
            else builder.AdcAImmediate((constant >> 8) & 0xFF);
        }
        else if (subtract) builder.SbcB();
        else builder.AdcAFromB();

        if (result is { } highResult) builder.StoreA(HighAddress(highResult.Address));
        else builder.LoadDFromA();

        if (savedBcForI8)
        {
            PopTemporaryBc();
        }
    }

    private void EmitWordScratchArithmetic(ExpressionSyntax right, bool subtract)
    {
        // Nested expressions use this same word scratch. Preserve the left operand on the
        // stack until the complete right operand has been evaluated, including nested calls.
        var address = storageLayout.WordScratchLow;
        builder.LoadA(HighAddress(address));
        PushTemporaryAf();
        builder.LoadA(address);
        PushTemporaryAf();
        EmitWordExpressionToStorage(right, address, Operands.WordTypeOf(right));
        builder.LoadA(address);
        builder.LoadEFromA();
        builder.LoadA(HighAddress(address));
        builder.LoadDFromA();
        PopTemporaryAf();
        builder.StoreA(address);
        PopTemporaryAf();
        builder.StoreA(HighAddress(address));

        EmitAddDeIntoWordStorage(address, subtract);
    }

    private void EmitLoadHighByteToB(ushort address, string type)
    {
        EmitLoadHighByteToA(address, type);
        builder.LoadBFromA();
    }

    private void EmitLoadHighByteToA(ushort address, string type)
    {
        if (IsWordBackedType(type))
        {
            builder.LoadA(HighAddress(address));
        }
        else if (type == "i8")
        {
            builder.LoadA(address);
            EmitSignExtensionFromA();
        }
        else
        {
            builder.LoadAImmediate(0);
        }
    }

    private void EmitHighByteFromLowAToStorage(ushort highAddress, string sourceType)
    {
        if (sourceType == "i8")
        {
            EmitSignExtensionFromA();
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.StoreA(highAddress);
    }

    // The high byte of a signed byte in A: ADD A,A moves its sign into the carry and SBC A,A turns
    // the carry into $FF or 0, 8 T-states and two bytes with no branch (#1374). The flags it leaves
    // are not the byte's.
    private void EmitSignExtensionFromA()
    {
        builder.AddAFromA();
        builder.SbcAFromA();
    }

    private static ushort HighAddress(ushort lowAddress) => (ushort)(lowAddress + 1);

    /// <summary>
    /// The user-local high-water mark: every byte allocated from the first reserve so far, planned and
    /// unnamed scratch alike, where sibling scopes count once for the bytes they share.
    /// </summary>
    internal int UserLocalBytes => localStorage.UsedBytes;

    /// <summary>The bytes used in the user locals' fast range, for a target that gives one.</summary>
    internal int UserFastLocalBytes => localStorage.FastUsedBytes;

    /// <summary>The bytes allocated from the second user RAM region (<c>user-storage</c>), or 0 when the target has none.</summary>
    internal int UserStorageBytes => localStorage.ExtendedUsedBytes;

    internal IReadOnlyList<Z80FamilyUserVariable> UserVariables => variables
        .Select(variable => new Z80FamilyUserVariable(
            variable.Key,
            variableTypes[variable.Key],
            checked((ushort)variable.Value),
            StorageSize(variableTypes[variable.Key])))
        .OrderBy(variable => variable.Address)
        .ThenBy(variable => variable.Name, StringComparer.Ordinal)
        .ToArray();

    // The shared rule resolves the storage; the address it finds narrows to a ushort here.
    private bool TryDirectStorageExpression(ExpressionSyntax expression, out ushort address, out string type)
    {
        var found = storageAccess.TryDirectStorageExpression(expression, out var storageAddress, out type);
        address = found ? EmitAddress(storageAddress) : (ushort)0;
        return found;
    }

    // The declared type of a variable, field, element or call: a helper's or an intrinsic's declared return type.
    private string? OperandLeafType(ExpressionSyntax leaf) => leaf switch
    {
        FunctionCall call => program.Functions.TryGetValue(call.Name, out var function) ? function.Type : null,
        IdentifierSyntax identifier => scopes.VariableStorageType(identifier.Identifier),
        MemberAccessSyntax memberAccess when storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out var fieldName) =>
            scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName)),
        MemberAccessSyntax memberAccess => scopes.VariableStorageType(LocalDeclarations.StorageName(memberAccess, targetName)),
        IndexExpressionSyntax indexExpression when Operands.TryConstant(indexExpression.Index, out _) =>
            scopes.VariableStorageType(LocalDeclarations.ElementName(indexExpression.Base, indexExpression.Index)),
        // Every element has the array's element type, so one read at a runtime index is as wide as it.
        IndexExpressionSyntax indexExpression => scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexExpression.Base), 0)),
        _ => null,
    };

    public void EmitExpressionStatement(ExpressionStatementSyntax expressionStatement)
    {
        switch (expressionStatement.Expression)
        {
            case AssignmentSyntax assignment:
                EmitAssignment(assignment);
                break;
            case FunctionCall call when !program.Functions.TryGetValue(call.Name, out var callee) || callee.Type == "void":
                EmitCall(call);
                break;
            default:
                EmitExpressionToA(expressionStatement.Expression);
                break;
        }
    }

    public void EmitAssignmentValueToA(AssignmentSyntax assignment)
    {
        EmitAssignment(assignment);
        if (assignment.Left is IndexLValue indexed && !Operands.TryConstant(indexed.Index, out _))
        {
            var arrayName = LocalDeclarations.StorageName(indexed.Base);
            if (IsWordBackedType(scopes.VariableStorageType(LocalDeclarations.IndexedElementName(arrayName, 0))))
            {
                builder.DecrementHl();
            }

            builder.LoadAFromHl();
            return;
        }

        if (assignment.Left is MemberAccessLValue member && storageAccess.TryRuntimeIndexedMemberAccess(member.MemberAccess, out var indexedBase, out var fieldName))
        {
            var arrayName = LocalDeclarations.StorageName(indexedBase.Base);
            if (IsWordBackedType(scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(arrayName, 0, fieldName))))
            {
                builder.DecrementHl();
            }

            builder.LoadAFromHl();
            return;
        }

        var (storageAddress, targetType) = storageAccess.ResolveLValue(assignment.Left);
        if (IsWordBackedType(targetType))
        {
            builder.LoadA(EmitAddress(storageAddress));
        }
    }

    private void EmitWordAssignmentValueToStorage(AssignmentSyntax assignment, ushort address, string targetType)
    {
        EmitAssignment(assignment);
        if (assignment.Left is IndexLValue indexed && !Operands.TryConstant(indexed.Index, out _))
        {
            var elementType = scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexed.Base), 0));
            if (IsWordBackedType(elementType))
            {
                builder.DecrementHl();
            }

            EmitRuntimeStorageFromHlToWordStorage(address, elementType);
            return;
        }

        if (assignment.Left is MemberAccessLValue member && storageAccess.TryRuntimeIndexedMemberAccess(member.MemberAccess, out var indexedBase, out var fieldName))
        {
            var fieldType = scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName));
            if (IsWordBackedType(fieldType))
            {
                builder.DecrementHl();
            }

            EmitRuntimeStorageFromHlToWordStorage(address, fieldType);
            return;
        }

        var (storageAddress, sourceType) = storageAccess.ResolveLValue(assignment.Left);
        EmitCopyToWordStorage(EmitAddress(storageAddress), sourceType, address);
    }

    private void EmitAssignment(AssignmentSyntax assignment)
    {
        RequireMutableAssignmentTarget(assignment.Left);

        if (assignment.Left is IndexLValue indexLValue && !Operands.TryConstant(indexLValue.Index, out _))
        {
            EmitRuntimeIndexedAssignment(indexLValue, assignment);
            return;
        }

        if (assignment.Left is MemberAccessLValue memberLValue && storageAccess.TryRuntimeIndexedMemberAccess(memberLValue.MemberAccess, out var indexedBase, out var fieldName))
        {
            EmitRuntimeIndexedMemberAssignment(indexedBase, fieldName, assignment);
            return;
        }

        var (storageAddress, targetType) = storageAccess.ResolveLValue(assignment.Left);
        var address = EmitAddress(storageAddress);
        if (IsWordBackedType(targetType))
        {
            EmitWordAssignment(assignment, address, targetType);
            return;
        }

        targetLowering.ValidateNarrowing(assignment.Right, targetType);
        EmitAssignmentRightToA(assignment);
        builder.StoreA(address);
    }

    private void RequireMutableAssignmentTarget(LValue lValue)
    {
        if (LocalStorageAccess.AssignedRoot(lValue) is { } name)
        {
            scopes.RequireMutable(name, lValue.Span);
        }
    }

    private void EmitRuntimeIndexedAssignment(IndexLValue indexLValue, AssignmentSyntax assignment)
    {
        var elementType = scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexLValue.Base), 0));
        if (!IsWordBackedType(elementType))
        {
            targetLowering.ValidateNarrowing(assignment.Right, elementType);
        }

        EmitRuntimeIndexedStore(
            () => EmitRuntimeIndexedAddressToHl(LocalDeclarations.StorageName(indexLValue.Base), indexLValue.Index),
            assignment,
            elementType);
    }

    private void EmitRuntimeIndexedMemberAssignment(IndexExpressionSyntax indexExpression, string fieldName, AssignmentSyntax assignment)
    {
        var fieldType = scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexExpression.Base), 0, fieldName));
        targetLowering.ValidateNarrowing(assignment.Right, fieldType);
        if (assignment.OperatorSymbol == "="
            && !IsWordBackedType(fieldType)
            && assignment.Right is MemberAccessSyntax sourceMember
            && storageAccess.TryRuntimeIndexedMemberAccess(sourceMember, out var sourceIndex, out var sourceField))
        {
            EmitRuntimeIndexedMemberAddressToHl(sourceIndex, sourceField);
            builder.LoadAFromHl();
            PushTemporaryAf();
            EmitRuntimeIndexedMemberAddressToHl(indexExpression, fieldName);
            PopTemporaryAf();
            builder.StoreHlA();
            return;
        }

        EmitRuntimeIndexedStore(
            () => EmitRuntimeIndexedMemberAddressToHl(indexExpression, fieldName),
            assignment,
            fieldType);
    }

    // Stores into the element whose address `emitAddressToHl` leaves in HL. The address is computed
    // first, so the index keeps its source order and side effects whatever the right side does. A
    // right side that needs HL itself, such as a read of a runtime-indexed element or a call, is
    // then computed while the address waits on the stack, and a compound assignment reads the
    // element after it, as a compound assignment to a field does. Because the order never changes,
    // no right side or index has to be free of side effects here.
    private void EmitRuntimeIndexedStore(Action emitAddressToHl, AssignmentSyntax assignment, string targetType)
    {
        var isWord = IsWordBackedType(targetType);
        emitAddressToHl();
        if (!PreservesHl(assignment.Right))
        {
            PushTemporaryHl();
            if (isWord && TryByteOperandType(assignment.Right, out var byteType))
            {
                EmitByteOperandToBc(assignment.Right, byteType);
                PopTemporaryHl();
                EmitWordFromBcIntoHl(assignment.OperatorSymbol);
                return;
            }

            if (isWord)
            {
                EmitWordExpressionToStorage(assignment.Right, storageLayout.WordScratchLow, targetType);
                PopTemporaryHl();
                EmitWordFromStorageIntoHl(assignment.OperatorSymbol, storageLayout.WordScratchLow, storageLayout.WordScratchHigh);
                return;
            }

            EmitExpressionToA(assignment.Right);
            PopTemporaryHl();
            EmitByteAIntoHl(assignment.OperatorSymbol);
            return;
        }

        liveHlStoreDepth++;
        try
        {
            if (isWord)
            {
                EmitRuntimeIndexedWordAssignment(assignment, targetType);
                return;
            }

            switch (assignment.OperatorSymbol)
            {
                case "=":
                    EmitExpressionToA(assignment.Right);
                    builder.StoreHlA();
                    return;
                case "+=":
                    if (Operands.TryConstant(assignment.Right, out var addRight))
                    {
                        EmitRuntimeIndexedByteConstantDelta(addRight & 0xFF);
                        return;
                    }

                    builder.LoadAFromHl();
                    builder.LoadCFromA();
                    savedCDepth++;
                    try
                    {
                        EmitExpressionToA(assignment.Right);
                    }
                    finally
                    {
                        savedCDepth--;
                    }

                    builder.AddAFromC();
                    builder.StoreHlA();
                    return;
                case "-=":
                    if (Operands.TryConstant(assignment.Right, out var subtractRight))
                    {
                        EmitRuntimeIndexedByteConstantDelta((-subtractRight) & 0xFF, subtractImmediate: subtractRight & 0xFF);
                        return;
                    }

                    builder.LoadAFromHl();
                    builder.LoadCFromA();
                    savedCDepth++;
                    try
                    {
                        EmitExpressionToA(assignment.Right);
                    }
                    finally
                    {
                        savedCDepth--;
                    }

                    builder.LoadBFromA();
                    builder.LoadAFromC();
                    builder.SubtractB();
                    builder.StoreHlA();
                    return;
                case "&=":
                case "|=":
                case "^=":
                    EmitRuntimeIndexedBitwiseCompoundAssignment(assignment.Right, AssignmentSyntax.BinaryOperatorOf(assignment.OperatorSymbol)!);
                    return;
                default:
                    throw new InternalCompilerError($"Unsupported {targetName} assignment operator '{assignment.OperatorSymbol}'.");
            }
        }
        finally
        {
            liveHlStoreDepth--;
        }
    }

    // Combines the value in A into the byte at HL.
    private void EmitByteAIntoHl(string operatorSymbol)
    {
        switch (operatorSymbol)
        {
            case "=":
                break;
            case "+=":
                builder.AddAFromHl();
                break;
            case "-=":
                builder.LoadBFromA();
                builder.LoadAFromHl();
                builder.SubtractB();
                break;
            case "&=":
                builder.AndAFromHl();
                break;
            case "|=":
                builder.OrAFromHl();
                break;
            case "^=":
                builder.XorAFromHl();
                break;
            default:
                throw new InternalCompilerError($"Unsupported {targetName} assignment operator '{operatorSymbol}'.");
        }

        builder.StoreHlA();
    }

    // Combines the word at `low`/`high` into the word at HL. Loads, stores and the 16-bit HL
    // increment leave the carry from the low byte for the high byte.
    private void EmitWordFromStorageIntoHl(string operatorSymbol, ushort low, ushort high)
    {
        if (operatorSymbol == "=")
        {
            builder.LoadA(low);
            builder.StoreAToHlIncrement();
            builder.LoadA(high);
            builder.StoreHlA();
            return;
        }

        if (operatorSymbol == "-=")
        {
            builder.LoadA(low);
            builder.LoadBFromA();
            builder.LoadAFromHl();
            builder.SubtractB();
            builder.StoreAToHlIncrement();
            builder.LoadA(high);
            builder.LoadBFromA();
            builder.LoadAFromHl();
            builder.SbcB();
            builder.StoreHlA();
            return;
        }

        builder.LoadA(low);
        EmitByteFromHlIntoA(operatorSymbol, highByte: false);
        builder.StoreAToHlIncrement();
        builder.LoadA(high);
        EmitByteFromHlIntoA(operatorSymbol, highByte: true);
        builder.StoreHlA();
    }

    // Combines the byte at HL into A for a commutative 16-bit compound operator; the high byte of
    // `+=` adds the carry from the low byte.
    private void EmitByteFromHlIntoA(string operatorSymbol, bool highByte)
    {
        switch (operatorSymbol)
        {
            case "+=" when highByte:
                builder.AdcAFromHl();
                return;
            case "+=":
                builder.AddAFromHl();
                return;
            case "&=":
                builder.AndAFromHl();
                return;
            case "|=":
                builder.OrAFromHl();
                return;
            case "^=":
                builder.XorAFromHl();
                return;
            default:
                throw new InternalCompilerError($"Unsupported {targetName} 16-bit assignment operator '{operatorSymbol}'.");
        }
    }

    private void EmitRuntimeIndexedBitwiseCompoundAssignment(ExpressionSyntax right, string op)
    {
        builder.LoadAFromHl();
        if (Operands.TryConstant(right, out var constant))
        {
            EmitBitwiseImmediate(op, constant);
            builder.StoreHlA();
            return;
        }

        builder.LoadCFromA();
        savedCDepth++;
        try
        {
            EmitExpressionToA(right);
        }
        finally
        {
            savedCDepth--;
        }

        EmitBitwiseAFromC(op);
        builder.StoreHlA();
    }

    private void EmitRuntimeIndexedByteConstantDelta(int signedAddDelta, int? subtractImmediate = null)
    {
        if (signedAddDelta == 1)
        {
            builder.IncrementAtHl();
            return;
        }

        if (signedAddDelta == 0xFF)
        {
            builder.DecrementAtHl();
            return;
        }

        builder.LoadAFromHl();
        if (subtractImmediate is { } sub)
        {
            builder.SubtractAImmediate(sub);
        }
        else
        {
            builder.AddAImmediate(signedAddDelta);
        }

        builder.StoreHlA();
    }

    // The right side leaves HL alone here, so it is combined with HL already holding the element.
    private void EmitRuntimeIndexedWordAssignment(AssignmentSyntax assignment, string targetType)
    {
        if (assignment.OperatorSymbol == "=")
        {
            EmitWordExpressionToHl(assignment.Right, targetType);
            return;
        }

        if (Operands.TryConstant(assignment.Right, out var constant))
        {
            var low = constant & 0xFF;
            var high = (constant >> 8) & 0xFF;
            if (assignment.OperatorSymbol is "+=" or "-=" && high == 0 && low != 0)
            {
                var increment = assignment.OperatorSymbol == "+=";
                var done = builder.CreateLabel("indexed_word_step_done");
                if (increment && low == 1)
                {
                    builder.IncrementAtHl();
                    builder.IncrementHl();
                    builder.JumpAbsolute(0xC2, done); // JP NZ (relaxes to JR NZ)
                    builder.IncrementAtHl();
                    builder.Label(done);
                    return;
                }

                builder.LoadAFromHl();
                if (increment)
                {
                    builder.AddAImmediate(low);
                }
                else
                {
                    builder.SubtractAImmediate(low);
                }

                builder.StoreAToHlIncrement();
                builder.JumpAbsolute(0xD2, done); // JP NC (relaxes to JR NC)
                if (increment)
                {
                    builder.IncrementAtHl();
                }
                else
                {
                    builder.DecrementAtHl();
                }

                builder.Label(done);
                return;
            }

            builder.LoadAFromHl();
            EmitWordConstantByteIntoA(assignment.OperatorSymbol, low, highByte: false);
            builder.StoreAToHlIncrement();
            builder.LoadAFromHl();
            EmitWordConstantByteIntoA(assignment.OperatorSymbol, high, highByte: true);
            builder.StoreHlA();
            return;
        }

        if (TryDirectStorageExpression(assignment.Right, out var sourceAddress, out var sourceType) && IsWordBackedType(sourceType))
        {
            EmitWordFromStorageIntoHl(assignment.OperatorSymbol, sourceAddress, HighAddress(sourceAddress));
            return;
        }

        if (TryByteOperandType(assignment.Right, out var byteType))
        {
            EmitByteOperandToBc(assignment.Right, byteType);
            EmitWordFromBcIntoHl(assignment.OperatorSymbol);
            return;
        }

        EmitWordExpressionToStorage(assignment.Right, storageLayout.WordScratchLow, targetType);
        EmitWordFromStorageIntoHl(assignment.OperatorSymbol, storageLayout.WordScratchLow, storageLayout.WordScratchHigh);
    }

    // A byte variable or field, an element's included, that a word assignment widens: i8 by its
    // sign, the other byte types with a zero high byte, as a copy to word storage widens them.
    private bool TryByteOperandType(ExpressionSyntax expression, out string type)
    {
        type = string.Empty;
        if (expression is MemberAccessSyntax memberAccess
            && storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out var fieldName))
        {
            type = scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName));
        }
        else if (expression is not (IdentifierSyntax or MemberAccessSyntax) || !TryDirectStorageExpression(expression, out _, out type))
        {
            return false;
        }

        return !IsWordBackedType(type) && IsByteBackedLocalType(type, program.Enums);
    }

    // B:C holds the byte operand widened to a word, kept in registers rather than the word
    // scratch, so the combination into HL reads no memory but the element (#1374).
    private void EmitByteOperandToBc(ExpressionSyntax expression, string type)
    {
        EmitExpressionToA(expression);
        builder.LoadCFromA();
        if (type == "i8")
        {
            EmitSignExtensionFromA();
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.LoadBFromA();
    }

    // Combines B:C into the word at HL. Loads, stores and the 16-bit HL increment leave the carry
    // from the low byte for the high byte.
    private void EmitWordFromBcIntoHl(string operatorSymbol)
    {
        switch (operatorSymbol)
        {
            case "=":
                builder.LoadAFromC();
                builder.StoreAToHlIncrement();
                builder.LoadAFromB();
                builder.StoreHlA();
                return;
            case "-=":
                builder.LoadAFromHl();
                builder.SubtractAFromC();
                builder.StoreAToHlIncrement();
                builder.LoadAFromHl();
                builder.SbcB();
                builder.StoreHlA();
                return;
            default:
                builder.LoadAFromC();
                EmitByteFromHlIntoA(operatorSymbol, highByte: false);
                builder.StoreAToHlIncrement();
                builder.LoadAFromB();
                EmitByteFromHlIntoA(operatorSymbol, highByte: true);
                builder.StoreHlA();
                return;
        }
    }

    private void EmitWordConstantByteIntoA(string operatorSymbol, int value, bool highByte)
    {
        switch (operatorSymbol)
        {
            case "+=" when highByte:
                builder.AdcAImmediate(value);
                return;
            case "+=":
                builder.AddAImmediate(value);
                return;
            case "-=" when highByte:
                builder.SbcAImmediate(value);
                return;
            case "-=":
                builder.SubtractAImmediate(value);
                return;
            case "&=":
            case "|=":
            case "^=":
                EmitBitwiseImmediate(AssignmentSyntax.BinaryOperatorOf(operatorSymbol)!, value);
                return;
            default:
                throw new InternalCompilerError($"Unsupported {targetName} 16-bit assignment operator '{operatorSymbol}'.");
        }
    }

    private void EmitWordExpressionToHl(ExpressionSyntax expression, string targetType)
    {
        if (Operands.TryConstant(expression, out var constant))
        {
            builder.LoadAImmediate(constant & 0xFF);
            builder.StoreHlA();
            builder.IncrementHl();
            builder.LoadAImmediate((constant >> 8) & 0xFF);
            builder.StoreHlA();
            return;
        }

        if (TryDirectStorageExpression(expression, out var sourceAddress, out var sourceType))
        {
            builder.LoadA(sourceAddress);
            builder.StoreHlA();
            builder.IncrementHl();
            if (IsWordBackedType(sourceType))
            {
                builder.LoadA(HighAddress(sourceAddress));
            }
            else if (sourceType == "i8")
            {
                builder.LoadA(sourceAddress);
                EmitSignExtensionFromA();
            }
            else
            {
                builder.LoadAImmediate(0);
            }

            builder.StoreHlA();
            return;
        }

        EmitWordExpressionToStorage(expression, storageLayout.WordScratchLow, targetType);
        builder.LoadA(storageLayout.WordScratchLow);
        builder.StoreHlA();
        builder.IncrementHl();
        builder.LoadA(storageLayout.WordScratchHigh);
        builder.StoreHlA();
    }

    private void EmitAssignmentRightToA(AssignmentSyntax assignment)
    {
        switch (assignment.OperatorSymbol)
        {
            case "=":
                EmitExpressionToA(assignment.Right);
                return;
            case "+=" or "-=" or "&=" or "|=" or "^=":
                EmitExpressionToA(assignment.LongForm()!);
                return;
            default:
                throw new InternalCompilerError($"Unsupported {targetName} assignment operator '{assignment.OperatorSymbol}'.");
        }
    }

    private void EmitWordAssignment(AssignmentSyntax assignment, ushort address, string targetType)
    {
        switch (assignment.OperatorSymbol)
        {
            case "=":
                EmitWordExpressionToStorage(assignment.Right, address, targetType);
                return;
            case "+=":
                EmitAddWordIntoStorage(address, assignment.Right);
                return;
            case "-=":
                EmitSubtractWordFromStorage(address, assignment.Right);
                return;
            case "&=":
            case "|=":
            case "^=":
                // Compiled as `w = w op x` is.
                EmitWordExpressionToStorage(
                    assignment.LongForm()!,
                    address,
                    targetType);
                return;
            default:
                throw new InternalCompilerError($"Assignment operator '{assignment.OperatorSymbol}' is not one the grammar declares.");
        }
    }

}
