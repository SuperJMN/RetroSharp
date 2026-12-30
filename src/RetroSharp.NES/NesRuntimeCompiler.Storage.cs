using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    // Unnamed storage a lazy, program-wide allocation reserves: no scope open now gives it back (#1433).
    private ushort ReservePinnedStorage(int size, UserStorageRequest request) =>
        EmitAddress(localStorage.Allocate(size, StoragePlacement.Temporary, request, pinned: true));

    /// <summary>What each variable is for, by its name, as the declaration that took its storage says.</summary>
    internal IReadOnlyDictionary<string, StorageOrigin> StorageOrigins => locals.Origins;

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
            locals.Variables.Select(variable => new UserStorageVariable(variable.Key, variable.Value, StorageSize(locals.Types[variable.Key]))),
            locals.Origins);
    }

    // Overflowed allocations live in synthetic high address spaces so regions never collide while
    // collecting the whole need; emitted instructions are discarded, so a valid placeholder suffices.
    private ushort EmitAddress(int address) =>
        ScopedLocalStorage.IsOverflowAddress(address)
            ? NesRuntimeMemoryLayout.UserLocals.Start
            : checked((ushort)address);

    private void EmitZeroToStorage(int address, string type)
    {
        var storageAddress = EmitAddress(address);
        builder.LoadAImmediate(0);
        builder.StoreA(storageAddress);
        if (IsWordBackedType(type))
        {
            builder.StoreA(HighAddress(storageAddress));
        }
    }

    private void EmitZeroBytes(IReadOnlyList<int> addresses)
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
            if (KnownArgument.Read(new SdkByteExpression.Variable(argument.Location)) is SdkByteExpression.Constant known)
            {
                builder.LoadAImmediate(known.Value);
            }
            else
            {
                builder.LoadA(VariableAddress(argument.Location));
            }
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
            if (KnownArgument.Read(argument.Word) is SdkWordExpression.Constant known)
            {
                EmitStoreWordImmediate(address, known.Value);
            }
            else
            {
                EmitCopyToWordStorage(VariableAddress(argument.Location), VariableStorageType(argument.Location), address);
            }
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

    internal IReadOnlyList<NesRuntimeUserVariable> UserVariables => locals.Variables
        .Select(variable => new NesRuntimeUserVariable(
            variable.Key,
            locals.Types[variable.Key],
            checked((ushort)variable.Value),
            StorageSize(locals.Types[variable.Key])))
        .OrderBy(variable => variable.Address)
        .ThenBy(variable => variable.Name, StringComparer.Ordinal)
        .ToArray();
}
