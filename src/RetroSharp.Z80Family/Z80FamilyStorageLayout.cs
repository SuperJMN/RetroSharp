using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Z80Family;

/// <summary>
/// Where the Z80-family language core keeps user RAM (the user-locals region and optional user-storage
/// region) and the word scratch it uses while evaluating expressions (ADR 0004). Each target supplies it
/// from its <see cref="RuntimeMemoryMap"/>.
/// </summary>
internal sealed class Z80FamilyStorageLayout(
    RuntimeRamRange userLocals,
    RuntimeRamRange? userStorage,
    ushort wordScratch,
    string targetName,
    string reserveName,
    RuntimeRamRange? userFastLocals = null)
{
    /// <summary>The first user RAM region (<c>user-locals</c>).</summary>
    public RuntimeRamRange UserLocals { get; } = userLocals;

    /// <summary>The optional second user RAM region (<c>user-storage</c>) for whole-program arrays, pools and library state.</summary>
    public RuntimeRamRange? UserStorage { get; } = userStorage;

    /// <summary>The optional fast range of the first region, RAM the CPU reaches more cheaply, which scoped locals take first.</summary>
    public RuntimeRamRange? UserFastLocals { get; } = userFastLocals;

    /// <summary>The first byte of the first user RAM region.</summary>
    public ushort UserLocalsStart => UserLocals.Start;

    /// <summary>The low byte of the core's little-endian word scratch.</summary>
    public ushort WordScratchLow { get; } = wordScratch;

    /// <summary>The high byte of the word scratch, which always follows the low byte.</summary>
    public ushort WordScratchHigh => (ushort)(WordScratchLow + 1);

    /// <summary>The machine name reported in capacity errors, such as "Game Boy" or "Game Gear".</summary>
    public string TargetName { get; } = targetName;

    /// <summary>The RAM reserve name reported in capacity errors, such as "WRAM" or "RAM".</summary>
    public string ReserveName { get; } = reserveName;

    internal static Z80FamilyStorageLayout FromMap(RuntimeMemoryMap map, ushort wordScratch, string? targetName = null) =>
        new(map.UserLocals, map.UserStorage, wordScratch, targetName ?? map.Target, map.UserLocalsReserve, map.UserFastLocals);

    internal Z80FamilyStorageLayout WithCapacity(Z80FamilyProgramCapacity? capacity) =>
        capacity is null or { UserLocalsBytes: null, UserStorageBytes: null }
            ? this
            : new(
                capacity.UserLocalsBytes is { } locals ? UserLocals with { Length = locals } : UserLocals,
                UserStorage is { } storage
                    ? (capacity.UserStorageBytes is { } extended ? storage with { Length = extended } : storage)
                    : null,
                WordScratchLow,
                TargetName,
                ReserveName,
                UserFastLocals);
}
