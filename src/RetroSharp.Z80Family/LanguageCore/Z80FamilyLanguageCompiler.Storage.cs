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
    }

    internal void PopTemporaryHl()
    {
        builder.PopHl();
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
    /// <summary>What each variable is for, by its name, as the declaration that took its storage says.</summary>
    internal IReadOnlyDictionary<string, StorageOrigin> StorageOrigins => locals.Origins;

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
            locals.Variables.Select(variable => new UserStorageVariable(variable.Key, variable.Value, StorageSize(locals.Types[variable.Key]))),
            locals.Origins);
    }

    // Overflowed allocations live in synthetic high address spaces so regions never collide while
    // collecting the whole need; emitted instructions are discarded, so a valid placeholder suffices.
    private ushort EmitAddress(int address) =>
        ScopedLocalStorage.IsOverflowAddress(address)
            ? storageLayout.UserLocalsStart
            : checked((ushort)address);

    internal CompilerStorageRecorder StorageRecorder => storageRecorder;

    private void EmitZeroToStorage(int address, string type)
    {
        var storageAddress = EmitAddress(address);
        builder.LoadAConstant(0);
        builder.StoreA(storageAddress);
        if (IsWordBackedType(type))
        {
            builder.StoreA(HighAddress(storageAddress));
        }
    }

    private void EmitZeroBytes(IReadOnlyList<int> addresses)
    {
        builder.LoadAConstant(0);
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

    internal IReadOnlyList<Z80FamilyUserVariable> UserVariables => locals.Variables
        .Select(variable => new Z80FamilyUserVariable(
            variable.Key,
            locals.Types[variable.Key],
            checked((ushort)variable.Value),
            StorageSize(locals.Types[variable.Key])))
        .OrderBy(variable => variable.Address)
        .ThenBy(variable => variable.Name, StringComparer.Ordinal)
        .ToArray();
}
