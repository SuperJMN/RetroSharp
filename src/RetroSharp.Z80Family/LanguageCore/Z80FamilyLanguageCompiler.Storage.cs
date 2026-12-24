using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{

    internal void PushTemporaryAf()
    {
        builder.PushAf();
    }

    internal void PopTemporaryAf()
    {
        builder.PopAf();
    }

    internal void PushTemporaryHl()
    {
        builder.PushHl();
        builder.ElementAddresses.SaveHl();
    }

    // The element address HL held at the push comes back with it (#1374).
    internal void PopTemporaryHl()
    {
        builder.PopHl();
        builder.ElementAddresses.RestoreHl();
    }

    internal void PushTemporaryDe()
    {
        builder.PushDe();
    }

    internal void PopTemporaryDe()
    {
        builder.PopDe();
    }

    internal void PushTemporaryBc()
    {
        builder.PushBc();
    }

    internal void PopTemporaryBc()
    {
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

    internal void EmitStoreSplitWordImmediate(ushort lowAddress, ushort highAddress, int value)
    {
        builder.LoadAImmediate(value & 0xFF);
        builder.StoreA(lowAddress);
        builder.LoadAImmediate((value >> 8) & 0xFF);
        builder.StoreA(highAddress);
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

    private void RequireMutableAssignmentTarget(LValue lValue)
    {
        if (LocalStorageAccess.AssignedRoot(lValue) is { } name)
        {
            scopes.RequireMutable(name, lValue.Span);
        }
    }
}
