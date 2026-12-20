using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using RetroSharp.Core;

namespace RetroSharp.NES;

internal enum NesLinkConstraint
{
    Mapper0Prg,
    Mapper0Dpcm,
    Mapper0BankableR7,
    Mapper0Chr,
    Mapper0R6Banking,
    Mapper0ScanlineIrq,
    Mapper0BatteryRam,
    InternalUserRam,
    Mmc3ProgramPrg,
    Mmc3R6Capacity,
    Mmc3PagedCapacity,
    Mmc3PagedAddressability,
    Mmc3BlobCapacity,
    Mmc3BankNumberCeiling,
    Mmc3PinnedR7Residency,
    Mmc3R7BankCapacity,
    FixedPrg,
    Dpcm,
}

/// <summary>
/// A final-link failure that exhausted a capacity. It derives from <see cref="CompilerDiagnosticException"/>
/// with <see cref="SourceSpan.Program"/> and <see cref="DiagnosticCodes.TargetCapacityExceeded"/>;
/// the selector reads only <see cref="Constraint"/>, never the message text.
/// </summary>
internal sealed class NesLinkCapacityException(NesLinkConstraint constraint, string message)
    : CompilerDiagnosticException(RetroSharp.Core.Diagnostics.At(SourceSpan.Program, DiagnosticCodes.TargetCapacityExceeded, message))
{
    internal NesLinkConstraint Constraint { get; } = constraint;
}

/// <summary>Builds the typed final-link failure; the selector reads its constraint, never its message.</summary>
internal static class NesLinkConstraints
{
    internal static NesLinkCapacityException Failure(NesLinkConstraint constraint, string message) => new(constraint, message);
}

/// <summary>
/// The capacity one link attempt exhausted: the typed reason the selector promotes on, and the
/// failure that reports it, unchanged, when no larger profile or board can lift it.
/// </summary>
internal sealed record NesCapacityLimit(NesLinkCapacityException Failure)
{
    internal NesLinkConstraint Reason => Failure.Constraint;

    /// <summary>Rethrows the original failure with its stack trace.</summary>
    [DoesNotReturn]
    internal void Throw() => ExceptionDispatchInfo.Throw(Failure);
}

/// <summary>One link attempt of the automatic selector: the cartridge, its board and where the program and the bankable R7 data link.</summary>
internal sealed record NesLinkAttempt(
    NesCartridgeProfile Profile,
    NesProgramLinkMode ProgramLinkMode,
    NesR7DataMode R7DataMode,
    int Mmc3PrgBankCount = NesCartridgeLayout.Mmc3SmallestPrgBankCount,
    bool UsePrgRamWorkRam = false)
{
    internal static NesLinkAttempt Mapper0 { get; } = new(
        NesCartridgeProfile.Mapper0,
        NesProgramLinkMode.Fixed,
        NesR7DataMode.Pinned);
}

/// <summary>
/// The MMC3 link layouts the selector tries on one board. Each board starts with a fixed program and
/// pinned R7 data, and a failure moves only the part that owns the exhausted capacity.
/// </summary>
internal enum NesMmc3LinkStep
{
    FixedProgramPinnedR7Data,
    FixedProgramBankedR7Data,
    BankedProgramBankedR7DataAfterBankedR7Data,
    BankedProgramPinnedR7Data,
    BankedProgramBankedR7Data,
}

/// <summary>
/// The promotion policy of the automatic selector, as pure decisions over the typed capacity a link
/// attempt exhausted: mapper 0 to MMC3, one MMC3 link layout to the next, and one board to a larger one.
/// </summary>
internal static class NesCartridgePromotion
{
    /// <summary>
    /// Mapper 0 moves to MMC3 when its program, its bankable R7 data or its CHR do not fit, when a packed
    /// camera streams columns, whose prepare reads the pack through an R6 bank, when the picture
    /// splits at a scanline (#1226), when the program saves, which needs the MMC3's battery-backed
    /// PRG-RAM (#3743), or when user storage or a library's RAM block overflows internal 2 KiB RAM and
    /// spill into MMC3's 8 KiB PRG-RAM (#4234). A DPCM window overflow promotes only a program with
    /// a packed world; otherwise it keeps its own diagnostic.
    /// </summary>
    internal static bool PromotesMapper0ToMmc3(NesLinkConstraint reason, bool hasPagedData) =>
        reason is NesLinkConstraint.Mapper0Prg or NesLinkConstraint.Mapper0BankableR7 or NesLinkConstraint.Mapper0Chr
            or NesLinkConstraint.Mapper0R6Banking or NesLinkConstraint.Mapper0ScanlineIrq
            or NesLinkConstraint.Mapper0BatteryRam or NesLinkConstraint.InternalUserRam ||
        hasPagedData && reason is NesLinkConstraint.Mapper0Dpcm;

    /// <summary>
    /// The MMC3 link layout to try on the same board after <paramref name="failed"/> exhausted
    /// <paramref name="reason"/>, or null when no layout on this board lifts it. Bankable R7 data
    /// that overflows pinned R7 moves to switchable R7 banks; a program that overflows fixed PRG moves to
    /// banked R6 code.
    /// </summary>
    internal static NesMmc3LinkStep? NextMmc3Step(NesMmc3LinkStep failed, NesLinkConstraint reason) =>
        (failed, IsProgramCapacity(reason), reason is NesLinkConstraint.Mmc3PinnedR7Residency) switch
        {
            (NesMmc3LinkStep.FixedProgramPinnedR7Data, _, true) => NesMmc3LinkStep.FixedProgramBankedR7Data,
            (NesMmc3LinkStep.FixedProgramPinnedR7Data, true, _) => NesMmc3LinkStep.BankedProgramPinnedR7Data,
            (NesMmc3LinkStep.FixedProgramBankedR7Data, true, _) => NesMmc3LinkStep.BankedProgramBankedR7DataAfterBankedR7Data,
            (NesMmc3LinkStep.BankedProgramBankedR7DataAfterBankedR7Data, true, _) => NesMmc3LinkStep.BankedProgramPinnedR7Data,
            (NesMmc3LinkStep.BankedProgramPinnedR7Data, _, true) => NesMmc3LinkStep.BankedProgramBankedR7Data,
            _ => null,
        };

    /// <summary>The capacities only a board with more R6 pool banks can lift.</summary>
    internal static bool RequiresLargerPrgBoard(NesLinkConstraint reason) =>
        reason is
            NesLinkConstraint.Mmc3R6Capacity or
            NesLinkConstraint.Mmc3PagedCapacity or
            NesLinkConstraint.Mmc3BlobCapacity or
            NesLinkConstraint.Mmc3R7BankCapacity;

    internal static NesLinkAttempt Attempt(NesMmc3LinkStep step, int prgBankCount, bool usePrgRamWorkRam = false) =>
        new(
            NesCartridgeProfile.Mmc3Tvrom,
            step is NesMmc3LinkStep.FixedProgramPinnedR7Data or NesMmc3LinkStep.FixedProgramBankedR7Data
                ? NesProgramLinkMode.Fixed
                : NesProgramLinkMode.BankedR6,
            step is NesMmc3LinkStep.FixedProgramPinnedR7Data or NesMmc3LinkStep.BankedProgramPinnedR7Data
                ? NesR7DataMode.Pinned
                : NesR7DataMode.Banked,
            prgBankCount,
            usePrgRamWorkRam);

    private static bool IsProgramCapacity(NesLinkConstraint reason) =>
        reason is NesLinkConstraint.Mmc3ProgramPrg or NesLinkConstraint.FixedPrg;
}

/// <summary>
/// Runs the automatic cartridge selection over a link function: mapper 0 first, then the MMC3
/// boards from 64 KiB upwards, each with the minimal link layout its failures require. A larger
/// board is never permission to skip a smaller layout that fits. A failure that is not a capacity
/// limit, or a limit nothing larger lifts, reaches the caller unchanged.
/// </summary>
internal static class NesCartridgeSelector
{
    internal static TResult Select<TResult>(Func<NesLinkAttempt, TResult> link, bool hasPagedData)
        where TResult : class
    {
        var (mapper0, mapper0Limit) = TryLink(link, NesLinkAttempt.Mapper0);
        if (mapper0 is not null)
        {
            return mapper0;
        }

        if (!NesCartridgePromotion.PromotesMapper0ToMmc3(mapper0Limit!.Reason, hasPagedData))
        {
            mapper0Limit.Throw();
        }

        var usePrgRamWorkRam = mapper0Limit.Reason is NesLinkConstraint.InternalUserRam;
        return SelectSmallestMmc3Board(link, usePrgRamWorkRam);
    }

    private static TResult SelectSmallestMmc3Board<TResult>(Func<NesLinkAttempt, TResult> link, bool usePrgRamWorkRam)
        where TResult : class
    {
        var boards = NesCartridgeLayout.Mmc3PrgBankCounts;
        for (var index = 0; index < boards.Count; index++)
        {
            var (result, limit) = LinkOnBoard(link, boards[index], ref usePrgRamWorkRam);
            if (result is not null)
            {
                return result;
            }

            if (index == boards.Count - 1 || !NesCartridgePromotion.RequiresLargerPrgBoard(limit!.Reason))
            {
                limit!.Throw();
            }
        }

        throw new InternalCompilerError("NES MMC3/TVROM board selection exhausted every supported PRG size.");
    }

    private static (TResult? Result, NesCapacityLimit? Limit) LinkOnBoard<TResult>(
        Func<NesLinkAttempt, TResult> link,
        int prgBankCount,
        ref bool usePrgRamWorkRam)
        where TResult : class
    {
        var step = NesMmc3LinkStep.FixedProgramPinnedR7Data;
        while (true)
        {
            var (result, limit) = TryLink(link, NesCartridgePromotion.Attempt(step, prgBankCount, usePrgRamWorkRam));
            if (result is not null)
            {
                return (result, null);
            }

            if (limit!.Reason is NesLinkConstraint.InternalUserRam && !usePrgRamWorkRam)
            {
                usePrgRamWorkRam = true;
                continue;
            }

            if (NesCartridgePromotion.NextMmc3Step(step, limit.Reason) is not { } next)
            {
                return (null, limit);
            }

            step = next;
        }
    }

    private static (TResult? Result, NesCapacityLimit? Limit) TryLink<TResult>(
        Func<NesLinkAttempt, TResult> link,
        NesLinkAttempt attempt)
        where TResult : class
    {
        try
        {
            return (link(attempt), null);
        }
        catch (NesLinkCapacityException failure)
        {
            return (null, new NesCapacityLimit(failure));
        }
    }
}
