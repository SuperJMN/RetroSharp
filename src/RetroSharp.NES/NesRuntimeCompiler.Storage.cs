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
        if (scopes.Scratch(StorageSize(type)) is int scratch) return scratch;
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

    private void LoadByteArgument(ExpressionSyntax value)
    {
        if (value is EvaluatedArgument argument)
        {
            builder.LoadA(VariableAddress(argument.Location));
        }
        else if (operands.TryConstant(value, out var bits))
        {
            builder.LoadAImmediate(bits & 255);
        }
        else
        {
            throw new InternalCompilerError("Expected an evaluated byte argument.");
        }
    }

    private void LoadWordArgument(ExpressionSyntax value, ushort address)
    {
        if (value is EvaluatedArgument argument)
        {
            EmitCopyToWordStorage(VariableAddress(argument.Location), VariableStorageType(argument.Location), address);
        }
        else if (operands.TryConstant(value, out var bits))
        {
            EmitStoreWordImmediate(address, bits);
        }
        else
        {
            throw new InternalCompilerError("Expected an evaluated word argument.");
        }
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
            EmitSignExtensionFromA();
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.StoreA(HighAddress(targetAddress));
    }

    private void EmitSignExtensionFromA()
    {
        // Put the sign in carry. SBC with a clear carry borrows one.
        builder.ShiftLeftA();
        builder.LoadAImmediate(0);
        builder.SubtractImmediate(0);
        builder.XorImmediate(255);
    }

    private static ushort HighAddress(ushort lowAddress) => checked((ushort)(lowAddress + 1));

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

    private void RequireMutableAssignmentTarget(LValue lValue)
    {
        if (LocalStorageAccess.AssignedRoot(lValue) is { } name)
        {
            scopes.RequireMutable(name, lValue.Span);
        }
    }
}
