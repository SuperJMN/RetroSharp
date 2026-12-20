using System.Globalization;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    // Storage a lazy, program-wide allocation names: no scope open now gives it back (#1433).
    private int DeclarePinnedVariable(string name, string type, StorageOrigin origin, StoragePlacement placement) =>
        DeclareVariable(name, type, origin, placement, pinned: true);

    private int DeclareVariable(string name, string type, StorageOrigin origin, StoragePlacement placement, bool pinned)
    {
        if (!scopes.MarkDeclared(name))
        {
            throw new InternalCompilerError($"Variable '{name}' is already declared.");
        }

        if (variables.ContainsKey(name))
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

        var size = StorageSize(type);
        var address = AllocateStorage(size, UserStorageRequest.Variable(name, size, origin), placement, pinned);
        variables.Add(name, address);
        variableTypes.Add(name, type);
        variableOrigins.Add(name, origin);
        return address;
    }

    // Unnamed storage a lazy, program-wide allocation reserves: no scope open now gives it back (#1433).
    private ushort ReservePinnedStorage(int size, UserStorageRequest request) =>
        EmitAddress(AllocateStorage(size, request, StoragePlacement.Temporary, pinned: true));

    /// <summary>What each variable is for, by its name, as the declaration that took its storage says.</summary>
    internal IReadOnlyDictionary<string, StorageOrigin> StorageOrigins => variableOrigins;

    private int AllocateStorage(int size, UserStorageRequest request, StoragePlacement placement, bool pinned) =>
        localStorage.Allocate(size, placement, request, pinned);

    /// <summary>
    /// Raises <see cref="CapacityExceededException"/> with the program's whole user RAM need once all
    /// declarations and shared bodies have been allocated, before PRG linking or ROM assembly runs.
    /// </summary>
    internal void RequireUserRamFits()
    {
        if (!localStorage.HasOverflowed)
        {
            return;
        }

        if (canPromoteUserStorageToPrgRam && localStorage.LargerExtendedCouldHelp)
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.InternalUserRam,
                "NES internal user RAM overflowed; retrying with 8 KiB cartridge PRG-RAM ($6000-$7FFF).");
        }

        throw CapacityExceededException.UserRamExhausted(
            NesRuntimeMemoryLayout.Map.Target,
            NesRuntimeMemoryLayout.Map.UserLocalsReserve,
            localStorage,
            variables.Select(variable => new UserStorageVariable(variable.Key, variable.Value, StorageSize(variableTypes[variable.Key]))),
            variableOrigins);
    }

    // Overflowed allocations live in synthetic high address spaces so regions never collide while
    // collecting the whole need; emitted instructions are discarded, so a valid placeholder suffices.
    private ushort EmitAddress(int address) =>
        ScopedLocalStorage.IsOverflowAddress(address)
            ? NesRuntimeMemoryLayout.UserLocals.Start
            : checked((ushort)address);

    string ILocalDeclarationPort.TargetName => "NES";

    IReadOnlyDictionary<string, StructSyntax> ILocalDeclarationPort.Structs => program.Structs;

    ProgramFunctions ILocalDeclarationPort.Functions => program.Functions;

    CompilerStorageRecorder ILocalDeclarationPort.StorageRecorder => storageRecorder;

    IReadOnlyDictionary<string, EnumSyntax> ILocalDeclarationPort.Enums => program.Enums;

    int ILocalDeclarationPort.DeclareVariable(string name, string type, StorageOrigin origin, StoragePlacement placement) =>
        DeclareVariable(name, type, origin, placement, pinned: false);

    int ILocalDeclarationPort.BindExplicitVariable(string name, string type, int expectedAddress, StorageOrigin origin)
    {
        if (!scopes.MarkDeclared(name) || variables.ContainsKey(name))
        {
            throw new InternalCompilerError($"Variable '{name}' is already declared.");
        }

        localStorage.Declare(name);

        variables.Add(name, expectedAddress);
        variableTypes.Add(name, type);
        variableOrigins.Add(name, origin);
        return expectedAddress;
    }

    int ILocalDeclarationPort.ReserveStorage(int size, UserStorageRequest request, StoragePlacement placement) =>
        AllocateStorage(size, request, placement, pinned: false);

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

    void ILocalDeclarationPort.EmitTransientPush(ExpressionSyntax value)
    {
        EmitExpressionToA(value);
        builder.PushA();
    }

    void ILocalDeclarationPort.EmitTransientPop() => builder.PullA();

    void ILocalDeclarationPort.EmitExpressionToA(ExpressionSyntax value) => EmitExpressionToA(value);

    // Y keeps the value, which a pull overwrites in A.
    void ILocalDeclarationPort.EmitSaveA() => builder.TransferAToY();

    void ILocalDeclarationPort.EmitRestoreA() => builder.TransferYToA();

    private void EmitExpressionToStorage(ExpressionSyntax expression, ushort address, string type)
    {
        if (IsWordBackedType(type))
        {
            EmitWordExpressionToStorage(expression, address, type);
            return;
        }

        ValidateNarrowing(expression, type);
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

        if (operands.TryConstant(expression, out var constant))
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
                EmitRuntimeMemberIndexToX(indexedBase);
                EmitRuntimeStorageFromIndexedXToWordStorage(RuntimeIndexedMemberBaseAddress(indexedBase, fieldName), scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName)), address);
                return;
            case IndexExpressionSyntax indexExpression:
                EmitRuntimeIndexToX(LocalDeclarations.StorageName(indexExpression.Base), indexExpression.Index);
                EmitRuntimeStorageFromIndexedXToWordStorage(ArrayBaseAddress(LocalDeclarations.StorageName(indexExpression.Base)), scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexExpression.Base), 0)), address);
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
            case BinaryExpressionSyntax { Operator.Symbol: "+" or "-" } binary
                when address != NesRuntimeMemoryLayout.Runtime.IndexScratch && storageAccess.ExpressionMayReadWordAt(binary.Right, address):
                // The left operand is stored in the destination before the right operand is read, so
                // a right operand that reads the destination is evaluated through the word scratch.
                EmitWordExpressionToStorage(binary, NesRuntimeMemoryLayout.Runtime.IndexScratch, targetType);
                EmitCopyToWordStorage(NesRuntimeMemoryLayout.Runtime.IndexScratch, "u16", address);
                return;
            case BinaryExpressionSyntax binary when LanguageFrontend.IsWordArithmeticOrBitwiseOperator(binary.Operator.Symbol):
                EmitWordArithmeticToStorage(binary, address);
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

    private void EmitRuntimeStorageFromIndexedXToWordStorage(ushort baseAddress, string sourceType, ushort targetAddress)
    {
        builder.LoadAIndexedX(baseAddress);
        builder.StoreA(targetAddress);
        if (IsWordBackedType(sourceType))
        {
            builder.LoadAIndexedX(HighAddress(baseAddress));
        }
        else if (sourceType == "i8")
        {
            EmitSignExtensionFromA();
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.StoreA(HighAddress(targetAddress));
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

        conditionJumps.EmitFalse(conditional.Condition, falseLabel);
        EmitWordExpressionToStorage(conditional.WhenTrue, address, targetType);
        builder.JumpAbsolute(endLabel);
        builder.Label(falseLabel);
        EmitWordExpressionToStorage(conditional.WhenFalse, address, targetType);
        builder.Label(endLabel);
    }

    private void EmitStoreWordImmediate(ushort address, int value)
    {
        builder.LoadAImmediate(value & 0xFF);
        builder.StoreA(address);
        builder.LoadAImmediate((value >> 8) & 0xFF);
        builder.StoreA(HighAddress(address));
    }

    private void EmitCopyToWordStorage(ushort sourceAddress, string sourceType, ushort targetAddress)
    {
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
        if (operands.TryConstant(right, out var constant))
        {
            builder.LoadA(address);
            builder.ClearCarry();
            builder.AddImmediate(constant & 0xFF);
            builder.StoreA(address);
            builder.LoadA(HighAddress(address));
            builder.AddImmediate((constant >> 8) & 0xFF);
            builder.StoreA(HighAddress(address));
            return;
        }

        if (address == NesRuntimeMemoryLayout.Runtime.IndexScratch)
        {
            EmitWordScratchArithmetic(right, subtract: false);
            return;
        }

        if (!TryDirectStorageExpression(right, out var rightAddress, out var rightType))
        {
            EmitWordExpressionToStorage(right, NesRuntimeMemoryLayout.Runtime.IndexScratch, operands.WordTypeOf(right));
            rightAddress = NesRuntimeMemoryLayout.Runtime.IndexScratch;
            rightType = "u16";
        }

        // Sign-extending an i8 addend clobbers the carry flag. Save the accumulator high byte before
        // materializing the addend high byte because an indexed assignment uses the same scratch byte
        // for the destination; PLA restores A without changing the carry from the low-byte add.
        var hoistI8HighByte = rightType == "i8";
        if (hoistI8HighByte)
        {
            builder.LoadA(HighAddress(address));
            PushTemporaryA();
            EmitHighByteToScratch(rightAddress, rightType);
        }

        builder.LoadA(address);
        builder.ClearCarry();
        builder.Add(rightAddress);
        builder.StoreA(address);

        if (hoistI8HighByte)
        {
            PopTemporaryA();
        }
        else
        {
            EmitHighByteToScratch(rightAddress, rightType);
            builder.LoadA(HighAddress(address));
        }

        builder.AddZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        builder.StoreA(HighAddress(address));
    }

    private void EmitSubtractWordFromStorage(ushort address, ExpressionSyntax right)
    {
        if (operands.TryConstant(right, out var constant))
        {
            builder.LoadA(address);
            builder.SetCarry();
            builder.SubtractImmediate(constant & 0xFF);
            builder.StoreA(address);
            builder.LoadA(HighAddress(address));
            builder.SubtractImmediate((constant >> 8) & 0xFF);
            builder.StoreA(HighAddress(address));
            return;
        }

        if (address == NesRuntimeMemoryLayout.Runtime.IndexScratch)
        {
            EmitWordScratchArithmetic(right, subtract: true);
            return;
        }

        if (!TryDirectStorageExpression(right, out var rightAddress, out var rightType))
        {
            EmitWordExpressionToStorage(right, NesRuntimeMemoryLayout.Runtime.IndexScratch, operands.WordTypeOf(right));
            rightAddress = NesRuntimeMemoryLayout.Runtime.IndexScratch;
            rightType = "u16";
        }

        // Sign-extending an i8 operand clobbers the carry/borrow flag, so its high byte must be
        // materialized to scratch before the low-byte subtract. Wider operands load the high byte with
        // carry-safe loads after the low-byte subtract, leaving their emission unchanged.
        var hoistI8HighByte = rightType == "i8";
        if (hoistI8HighByte)
        {
            EmitHighByteToScratch(rightAddress, rightType);
        }

        builder.LoadA(address);
        builder.SetCarry();
        builder.Subtract(rightAddress);
        builder.StoreA(address);

        if (!hoistI8HighByte)
        {
            EmitHighByteToScratch(rightAddress, rightType);
        }

        builder.LoadA(HighAddress(address));
        builder.SubtractZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        builder.StoreA(HighAddress(address));
    }

    private void EmitWordScratchArithmetic(ExpressionSyntax right, bool subtract)
    {
        // IndexScratch and ExpressionScratch form the destination word. Evaluating
        // the right operand (even its high byte) must not overwrite the left operand.
        const byte Low = NesRuntimeMemoryLayout.Runtime.IndexScratch;
        const byte High = NesRuntimeMemoryLayout.Runtime.ExpressionScratch;
        builder.LoadAZeroPage(High);
        PushTemporaryA();
        builder.LoadAZeroPage(Low);
        PushTemporaryA();
        EmitWordExpressionToStorage(right, Low, operands.WordTypeOf(right));
        PopTemporaryA();
        if (subtract)
        {
            builder.SetCarry();
            builder.SubtractZeroPage(Low);
        }
        else
        {
            builder.ClearCarry();
            builder.AddZeroPage(Low);
        }
        builder.StoreAZeroPage(Low);
        PopTemporaryA(); // PLA preserves carry/borrow from the low byte.
        if (subtract) builder.SubtractZeroPage(High);
        else builder.AddZeroPage(High);
        builder.StoreAZeroPage(High);
    }

    private void EmitHighByteToScratch(ushort address, string type)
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

        builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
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

    private void EmitSignExtensionFromA()
    {
        var negativeLabel = builder.CreateLabel("sign_extend_negative");
        var endLabel = builder.CreateLabel("sign_extend_end");

        builder.AndImmediate(0x80);
        builder.CompareImmediate(0);
        builder.BranchRelative(0xD0, negativeLabel); // BNE negativeLabel
        builder.LoadAImmediate(0);
        builder.JumpAbsolute(endLabel);
        builder.Label(negativeLabel);
        builder.LoadAImmediate(0xFF);
        builder.Label(endLabel);
    }

    private static ushort HighAddress(ushort lowAddress) => checked((ushort)(lowAddress + 1));

    private static bool HasIdentifierRoot(MemberAccessSyntax memberAccess)
    {
        ExpressionSyntax current = memberAccess;
        while (current is MemberAccessSyntax member)
        {
            current = member.Target;
        }

        return current is IdentifierSyntax;
    }

    /// <summary>
    /// The user-local high-water mark: every byte allocated from the reserve so far, named variables
    /// and unnamed scratch alike, where sibling scopes count once for the bytes they share. It is the
    /// figure <see cref="NesRuntimeMemoryLayout.ValidateUserLocalBytes"/> checks.
    /// </summary>
    internal int UserLocalBytes => localStorage.UsedBytes;

    /// <summary>The zero page this program's locals take: <c>user-locals</c> less the libraries' zero-page blocks.</summary>
    internal RuntimeRamRange UserLocalsRange { get; }

    /// <summary>The program's second region of storage, what the libraries' blocks leave of it.</summary>
    internal RuntimeRamRange UserStorageRange { get; }

    /// <summary>The program's scroll split with this attempt's covered rows' flag, which every emitter of the split arms.</summary>
    internal NesScrollSplit? ScrollSplit { get; }

    internal int UserStorageBytes => localStorage.ExtendedUsedBytes;

    internal IReadOnlyList<NesRuntimeUserVariable> UserVariables => variables
        .Select(variable => new NesRuntimeUserVariable(
            variable.Key,
            variableTypes[variable.Key],
            checked((ushort)variable.Value),
            StorageSize(variableTypes[variable.Key])))
        .OrderBy(variable => variable.Address)
        .ThenBy(variable => variable.Name, StringComparer.Ordinal)
        .ToArray();

    // The shared rule resolves the storage; the CPU address it finds narrows to ushort here.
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
        MemberAccessSyntax memberAccess => scopes.VariableStorageType(LocalDeclarations.StorageName(memberAccess, "NES")),
        IndexExpressionSyntax indexExpression when operands.TryConstant(indexExpression.Index, out _) =>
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
        if (assignment.Left is IndexLValue indexed && !operands.TryConstant(indexed.Index, out _))
        {
            var arrayName = LocalDeclarations.StorageName(indexed.Base);
            if (IsWordBackedType(scopes.VariableStorageType(LocalDeclarations.IndexedElementName(arrayName, 0))))
            {
                builder.LoadAIndexedX(ArrayBaseAddress(arrayName));
            }

            return;
        }

        if (assignment.Left is MemberAccessLValue member && storageAccess.TryRuntimeIndexedMemberAccess(member.MemberAccess, out var indexedBase, out var fieldName))
        {
            var arrayName = LocalDeclarations.StorageName(indexedBase.Base);
            if (IsWordBackedType(scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(arrayName, 0, fieldName))))
            {
                builder.LoadAIndexedX(RuntimeIndexedMemberBaseAddress(indexedBase, fieldName));
            }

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
        if (assignment.Left is IndexLValue indexed && !operands.TryConstant(indexed.Index, out _))
        {
            var arrayName = LocalDeclarations.StorageName(indexed.Base);
            EmitRuntimeStorageFromIndexedXToWordStorage(
                ArrayBaseAddress(arrayName),
                scopes.VariableStorageType(LocalDeclarations.IndexedElementName(arrayName, 0)),
                address);
            return;
        }

        if (assignment.Left is MemberAccessLValue member && storageAccess.TryRuntimeIndexedMemberAccess(member.MemberAccess, out var indexedBase, out var fieldName))
        {
            var arrayName = LocalDeclarations.StorageName(indexedBase.Base);
            EmitRuntimeStorageFromIndexedXToWordStorage(
                RuntimeIndexedMemberBaseAddress(indexedBase, fieldName),
                scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(arrayName, 0, fieldName)),
                address);
            return;
        }

        var (storageAddress, sourceType) = storageAccess.ResolveLValue(assignment.Left);
        EmitCopyToWordStorage(EmitAddress(storageAddress), sourceType, address);
    }

    private void EmitAssignment(AssignmentSyntax assignment)
    {
        RequireMutableAssignmentTarget(assignment.Left);

        if (assignment.Left is IndexLValue indexLValue && !operands.TryConstant(indexLValue.Index, out _))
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

        ValidateNarrowing(assignment.Right, targetType);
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
        var baseAddress = ArrayBaseAddress(LocalDeclarations.StorageName(indexLValue.Base));
        var elementType = scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexLValue.Base), 0));
        if (!IsWordBackedType(elementType))
        {
            ValidateNarrowing(assignment.Right, elementType);
        }

        EmitRuntimeIndexedStore(
            baseAddress,
            indexLValue.Index,
            () => EmitRuntimeIndexToX(LocalDeclarations.StorageName(indexLValue.Base), indexLValue.Index),
            assignment,
            elementType);
    }

    private void EmitRuntimeIndexedMemberAssignment(IndexExpressionSyntax indexExpression, string fieldName, AssignmentSyntax assignment)
    {
        var baseAddress = RuntimeIndexedMemberBaseAddress(indexExpression, fieldName);
        var fieldType = scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexExpression.Base), 0, fieldName));
        ValidateNarrowing(assignment.Right, fieldType);
        if (assignment.OperatorSymbol == "="
            && !IsWordBackedType(fieldType)
            && assignment.Right is MemberAccessSyntax sourceMember
            && storageAccess.TryRuntimeIndexedMemberAccess(sourceMember, out var sourceIndex, out var sourceField))
        {
            var sourceBaseAddress = RuntimeIndexedMemberBaseAddress(sourceIndex, sourceField);
            EmitRuntimeMemberIndexToX(sourceIndex);
            builder.LoadAIndexedX(sourceBaseAddress);
            PushTemporaryA();
            EmitRuntimeMemberIndexToX(indexExpression);
            PopTemporaryA();
            builder.StoreAIndexedX(baseAddress);
            return;
        }

        EmitRuntimeIndexedStore(
            baseAddress,
            indexExpression.Index,
            () => EmitRuntimeMemberIndexToX(indexExpression),
            assignment,
            fieldType);
    }

    // Stores into the element at `baseAddress` + X, where `emitIndexToX` loads X. A right side that
    // leaves X alone is computed with X already loaded. One that needs X itself, such as a read of a
    // runtime-indexed element or a call, takes one of two paths:
    // - when neither it nor the index has side effects, so their order cannot be observed, a byte
    //   value is computed first and waits on the stack while X is loaded;
    // - otherwise, and for every 16-bit value, X is loaded first, as for a field, and waits on the
    //   stack while the value is computed, so the index keeps its source order and side effects.
    //   A compound assignment then reads the element after the right side, as a field compound does.
    // When the right side needs HL, the Z80 family always computes the address first and keeps it
    // on the stack, because computing the value first would cost the same there; so only this
    // target reorders, and only this target needs the side-effect check.
    private void EmitRuntimeIndexedStore(
        ushort baseAddress,
        ExpressionSyntax index,
        Action emitIndexToX,
        AssignmentSyntax assignment,
        string targetType)
    {
        var isWord = IsWordBackedType(targetType);
        if (PreservesX(assignment.Right))
        {
            emitIndexToX();
            if (isWord)
            {
                EmitRuntimeIndexedWordAssignment(baseAddress, assignment, targetType);
                return;
            }

            EmitRuntimeIndexedByteAssignment(baseAddress, assignment);
            return;
        }

        if (!isWord && storageAccess.IsSideEffectFree(assignment.Right) && storageAccess.IsSideEffectFree(index))
        {
            EmitExpressionToA(assignment.Right);
            PushTemporaryA();
            emitIndexToX();
            PopTemporaryA();
            EmitByteAIntoIndexedX(baseAddress, assignment.OperatorSymbol);
            return;
        }

        emitIndexToX();
        builder.TransferXToA();
        PushTemporaryA();
        if (isWord)
        {
            EmitWordExpressionToStorage(assignment.Right, NesRuntimeMemoryLayout.Runtime.IndexScratch, targetType);
            PopTemporaryA();
            builder.TransferAToX();
            EmitWordFromStorageIntoIndexedX(baseAddress, assignment.OperatorSymbol, NesRuntimeMemoryLayout.Runtime.IndexScratch);
            return;
        }

        EmitExpressionToA(assignment.Right);
        builder.TransferAToY();
        PopTemporaryA();
        builder.TransferAToX();
        builder.TransferYToA();
        EmitByteAIntoIndexedX(baseAddress, assignment.OperatorSymbol);
    }

    // X is loaded and the right side leaves it alone.
    private void EmitRuntimeIndexedByteAssignment(ushort baseAddress, AssignmentSyntax assignment)
    {
        switch (assignment.OperatorSymbol)
        {
            case "=":
                EmitExpressionToA(assignment.Right);
                builder.StoreAIndexedX(baseAddress);
                return;
            case "+=":
                if (operands.TryConstant(assignment.Right, out var addRight))
                {
                    builder.LoadAIndexedX(baseAddress);
                    builder.ClearCarry();
                    builder.AddImmediate(addRight & 0xFF);
                    builder.StoreAIndexedX(baseAddress);
                    return;
                }

                if (TryDirectAddress(assignment.Right, out var addAddress))
                {
                    builder.LoadA(addAddress);
                    builder.ClearCarry();
                    builder.AddIndexedX(baseAddress);
                    builder.StoreAIndexedX(baseAddress);
                    return;
                }

                EmitExpressionToA(assignment.Right);
                EmitByteAIntoIndexedX(baseAddress, "+=");
                return;
            case "-=":
                if (operands.TryConstant(assignment.Right, out var subtractRight))
                {
                    builder.LoadAIndexedX(baseAddress);
                    builder.SetCarry();
                    builder.SubtractImmediate(subtractRight & 0xFF);
                    builder.StoreAIndexedX(baseAddress);
                    return;
                }

                if (TryDirectAddress(assignment.Right, out var subtractAddress))
                {
                    builder.LoadAIndexedX(baseAddress);
                    builder.SetCarry();
                    builder.Subtract(subtractAddress);
                    builder.StoreAIndexedX(baseAddress);
                    return;
                }

                EmitExpressionToA(assignment.Right);
                EmitByteAIntoIndexedX(baseAddress, "-=");
                return;
            case "&=":
            case "|=":
            case "^=":
                EmitRuntimeIndexedBitwiseCompoundAssignment(baseAddress, assignment.Right, AssignmentSyntax.BinaryOperatorOf(assignment.OperatorSymbol)!);
                return;
            default:
                throw new InternalCompilerError($"Unsupported NES assignment operator '{assignment.OperatorSymbol}'.");
        }
    }

    // Combines the value in A into the byte at `baseAddress` + X.
    private void EmitByteAIntoIndexedX(ushort baseAddress, string operatorSymbol)
    {
        switch (operatorSymbol)
        {
            case "=":
                break;
            case "+=":
                builder.ClearCarry();
                builder.AddIndexedX(baseAddress);
                break;
            case "-=":
                builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
                builder.LoadAIndexedX(baseAddress);
                builder.SetCarry();
                builder.SubtractZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
                break;
            case "&=":
                builder.AndIndexedX(baseAddress);
                break;
            case "|=":
                builder.OrIndexedX(baseAddress);
                break;
            case "^=":
                builder.XorIndexedX(baseAddress);
                break;
            default:
                throw new InternalCompilerError($"Unsupported NES assignment operator '{operatorSymbol}'.");
        }

        builder.StoreAIndexedX(baseAddress);
    }

    private void EmitRuntimeIndexedBitwiseCompoundAssignment(ushort baseAddress, ExpressionSyntax right, string op)
    {
        if (operands.TryConstant(right, out var constant))
        {
            builder.LoadAIndexedX(baseAddress);
            EmitBitwiseImmediate(op, constant);
            builder.StoreAIndexedX(baseAddress);
            return;
        }

        if (TryDirectAddress(right, out var address))
        {
            builder.LoadAIndexedX(baseAddress);
            EmitBitwise(op, address);
            builder.StoreAIndexedX(baseAddress);
            return;
        }

        EmitExpressionToA(right);
        EmitByteAIntoIndexedX(baseAddress, $"{op}=");
    }

    // X is loaded and the right side leaves it alone.
    private void EmitRuntimeIndexedWordAssignment(ushort baseAddress, AssignmentSyntax assignment, string targetType)
    {
        if (assignment.OperatorSymbol == "=")
        {
            EmitWordExpressionToIndexedX(baseAddress, assignment.Right, targetType);
            return;
        }

        if (operands.TryConstant(assignment.Right, out var constant))
        {
            builder.LoadAIndexedX(baseAddress);
            EmitWordConstantByteIntoA(assignment.OperatorSymbol, constant & 0xFF, highByte: false);
            builder.StoreAIndexedX(baseAddress);
            builder.LoadAIndexedX(HighAddress(baseAddress));
            EmitWordConstantByteIntoA(assignment.OperatorSymbol, (constant >> 8) & 0xFF, highByte: true);
            builder.StoreAIndexedX(HighAddress(baseAddress));
            return;
        }

        if (TryDirectStorageExpression(assignment.Right, out var sourceAddress, out var sourceType) && IsWordBackedType(sourceType))
        {
            EmitWordFromStorageIntoIndexedX(baseAddress, assignment.OperatorSymbol, sourceAddress);
            return;
        }

        EmitWordExpressionToStorage(assignment.Right, NesRuntimeMemoryLayout.Runtime.IndexScratch, targetType);
        EmitWordFromStorageIntoIndexedX(baseAddress, assignment.OperatorSymbol, NesRuntimeMemoryLayout.Runtime.IndexScratch);
    }

    // Applies one byte of a 16-bit constant to A; the high byte of `+=` and `-=` carries the low
    // byte's carry or borrow.
    private void EmitWordConstantByteIntoA(string operatorSymbol, int value, bool highByte)
    {
        switch (operatorSymbol)
        {
            case "+=":
                if (!highByte)
                {
                    builder.ClearCarry();
                }

                builder.AddImmediate(value);
                return;
            case "-=":
                if (!highByte)
                {
                    builder.SetCarry();
                }

                builder.SubtractImmediate(value);
                return;
            case "&=":
            case "|=":
            case "^=":
                EmitBitwiseImmediate(AssignmentSyntax.BinaryOperatorOf(operatorSymbol)!, value);
                return;
            default:
                throw new InternalCompilerError($"Unsupported NES 16-bit assignment operator '{operatorSymbol}'.");
        }
    }

    // Stores or combines the word at `source` into the word at `baseAddress` + X.
    private void EmitWordFromStorageIntoIndexedX(ushort baseAddress, string operatorSymbol, ushort source)
    {
        if (operatorSymbol == "=")
        {
            builder.LoadA(source);
            builder.StoreAIndexedX(baseAddress);
            builder.LoadA(HighAddress(source));
            builder.StoreAIndexedX(HighAddress(baseAddress));
            return;
        }

        builder.LoadAIndexedX(baseAddress);
        EmitWordSourceByteIntoA(operatorSymbol, source, highByte: false);
        builder.StoreAIndexedX(baseAddress);
        builder.LoadAIndexedX(HighAddress(baseAddress));
        EmitWordSourceByteIntoA(operatorSymbol, HighAddress(source), highByte: true);
        builder.StoreAIndexedX(HighAddress(baseAddress));
    }

    private void EmitWordSourceByteIntoA(string operatorSymbol, ushort address, bool highByte)
    {
        switch (operatorSymbol)
        {
            case "+=":
                if (!highByte)
                {
                    builder.ClearCarry();
                }

                builder.Add(address);
                return;
            case "-=":
                if (!highByte)
                {
                    builder.SetCarry();
                }

                builder.Subtract(address);
                return;
            case "&=":
            case "|=":
            case "^=":
                EmitBitwise(AssignmentSyntax.BinaryOperatorOf(operatorSymbol)!, address);
                return;
            default:
                throw new InternalCompilerError($"Unsupported NES 16-bit assignment operator '{operatorSymbol}'.");
        }
    }

    private void EmitWordExpressionToIndexedX(ushort baseAddress, ExpressionSyntax expression, string targetType)
    {
        if (operands.TryConstant(expression, out var constant))
        {
            builder.LoadAImmediate(constant & 0xFF);
            builder.StoreAIndexedX(baseAddress);
            builder.LoadAImmediate((constant >> 8) & 0xFF);
            builder.StoreAIndexedX(HighAddress(baseAddress));
            return;
        }

        if (TryDirectStorageExpression(expression, out var sourceAddress, out var sourceType))
        {
            builder.LoadA(sourceAddress);
            builder.StoreAIndexedX(baseAddress);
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

            builder.StoreAIndexedX(HighAddress(baseAddress));
            return;
        }

        EmitWordExpressionToStorage(expression, NesRuntimeMemoryLayout.Runtime.IndexScratch, targetType);
        builder.LoadAZeroPage(NesRuntimeMemoryLayout.Runtime.IndexScratch);
        builder.StoreAIndexedX(baseAddress);
        builder.LoadAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
        builder.StoreAIndexedX(HighAddress(baseAddress));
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
                throw new InternalCompilerError($"Unsupported NES assignment operator '{assignment.OperatorSymbol}'.");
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
