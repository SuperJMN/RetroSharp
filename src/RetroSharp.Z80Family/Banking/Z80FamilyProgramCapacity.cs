namespace RetroSharp.Z80Family;

/// <summary>
/// How much program a Z80-family cartridge holds before it needs banks, and how much each bank
/// holds once it has them. A build for a game always uses <see cref="Cartridge"/>, the
/// cartridge's real capacity. Tests lower it so that a program of any size crosses banks through
/// the same layout decisions, continuation stubs, far jumps and trampolines that a large program
/// takes, instead of growing a filler program past a capacity that depends on today's code size
/// (#1298). It is reachable only through internal compile entry points: no command-line option,
/// project setting or language construct sets it.
/// </summary>
internal sealed record Z80FamilyProgramCapacity
{
    /// <summary>The cartridge's real capacity: what every build for a game uses.</summary>
    internal static Z80FamilyProgramCapacity Cartridge { get; } = new();

    /// <summary>
    /// The program bytes the unbanked layout (a Game Boy ROM-only cartridge, a 32 KiB Master System
    /// cartridge) holds, or null for the cartridge's own. Zero always selects the banked layout.
    /// </summary>
    internal int? UnbankedProgramBytes { get; init; }

    /// <summary>
    /// When the layout is banked, the fixed region ends where the main program starts: the helpers
    /// that must stay resident stay in it, and the main program, with everything emitted after it,
    /// runs in switchable banks whatever its size.
    /// </summary>
    internal bool MainStartsInSwitchableBank { get; init; }

    /// <summary>
    /// The program bytes the fixed bank holds once the layout is banked, or null for the whole
    /// bank. Only the Game Boy reads it, whose layout reserves switchable program banks by what
    /// spills past bank 0; the Master System ignores it.
    /// </summary>
    internal int? FixedBankProgramBytes { get; init; }

    /// <summary>The program bytes each switchable bank holds, or null for the whole bank.</summary>
    internal int? SwitchableBankProgramBytes { get; init; }

    /// <summary>Test-only override for the user-locals region's byte capacity, or null for the hardware reserve.</summary>
    internal int? UserLocalsBytes { get; init; }

    /// <summary>Test-only override for the user-storage region's byte capacity, or null for the hardware reserve.</summary>
    internal int? UserStorageBytes { get; init; }

    /// <summary>The program bytes one switchable bank holds, given the whole bank's size.</summary>
    internal int SwitchableBankBytes(int bankSize)
    {
        if (SwitchableBankProgramBytes is not { } bytes)
        {
            return bankSize;
        }

        // A bank the flow runs past ends with its continuation stub, so it holds at least one more byte.
        const int smallest = Z80FamilyWindowedBankingModel.BankContinuationStubLength + 1;
        if (bytes < smallest || bytes > bankSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SwitchableBankProgramBytes),
                bytes,
                $"A switchable bank holds {smallest} to {bankSize} program bytes.");
        }

        return bytes;
    }

    /// <summary>Whether the switchable banks hold less than a whole bank.</summary>
    internal bool HasSmallSwitchableBanks(int bankSize) => SwitchableBankBytes(bankSize) < bankSize;

    /// <summary>The program bytes the unbanked layout holds, given the cartridge's own.</summary>
    internal int UnbankedBytes(int cartridgeBytes) =>
        Math.Min(cartridgeBytes, UnbankedProgramBytes ?? cartridgeBytes);

    /// <summary>The program bytes the fixed bank holds once the layout is banked, given the cartridge's own.</summary>
    internal int FixedBankBytes(int cartridgeBytes) =>
        Math.Min(cartridgeBytes, FixedBankProgramBytes ?? cartridgeBytes);
}
