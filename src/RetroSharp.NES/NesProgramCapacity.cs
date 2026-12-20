using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

/// <summary>
/// How much of the program the NES PRG holds where. A build for a game always uses
/// <see cref="Cartridge"/>, the cartridge's real capacity. Tests lower it so that a program of any
/// size overflows fixed PRG, or spans several R6 program banks, through the same mapper and link
/// selection, bank-edge jumps and veneers that a large program takes, instead of growing a filler
/// program past a capacity that depends on today's code size (#1298). It is reachable only through
/// internal compile entry points: no command-line option, project setting or language construct
/// sets it.
/// </summary>
internal sealed record NesProgramCapacity
{
    /// <summary>The cartridge's real capacity: what every build for a game uses.</summary>
    internal static NesProgramCapacity Cartridge { get; } = new();

    /// <summary>
    /// The bytes of the main program that fixed PRG holds when the program links into it, or null
    /// for whatever fits. A larger program overflows fixed PRG with the constraint a real overflow
    /// raises, so the automatic selector moves on to MMC3 and then to banked R6 code; zero sends
    /// every program there.
    /// </summary>
    internal int? FixedPrgProgramBytes { get; init; }

    /// <summary>The program bytes each R6 program bank holds, or null for the whole 8 KiB bank.</summary>
    internal int? R6BankProgramBytes { get; init; }

    /// <summary>The program bytes one R6 program bank holds.</summary>
    internal int R6BankBytes => R6BankProgramBytes ?? NesProgramBankPlanner.ProgramBankSize;

    /// <summary>Test-only override for the user-locals range, or null for <see cref="NesRuntimeMemoryLayout.UserLocals"/>.</summary>
    internal RuntimeRamRange? UserLocalsOverride { get; init; }

    /// <summary>Test-only override for the user-storage region's byte capacity, or null for the hardware reserve.</summary>
    internal int? UserStorageBytes { get; init; }
}
