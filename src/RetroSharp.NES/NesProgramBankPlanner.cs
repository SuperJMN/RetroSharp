using RetroSharp.Core;

namespace RetroSharp.NES;

/// <summary>One indivisible emitted atom offered to the bank planner.</summary>
internal readonly record struct NesProgramBankAtom(int SourceOffset, int Length);

/// <summary>
/// One placement unit offered to the bank planner. The planner sees a unit only as a phase plus a
/// sequence of indivisible atoms; it never inspects instructions, labels, or relocations.
/// </summary>
internal sealed record NesProgramBankUnit(
    string Name,
    NesPrgPlacementPhase Phase,
    IReadOnlyList<NesProgramBankAtom> Atoms)
{
    /// <summary>Atom ranges the planner keeps in one bank when they fit in one.</summary>
    public IReadOnlyList<NesPrgAtomSpan> Loops { get; init; } = [];
}

/// <summary>Where one atom lands: which R6 program bank, at which offset, at which linked length.</summary>
internal sealed record NesProgramBankAtomSlot(
    int UnitIndex,
    int AtomIndex,
    int BankIndex,
    int Offset,
    int Length);

/// <summary>The R6 program banks one phase unit occupies, in placement order.</summary>
internal sealed record NesProgramPhaseBankAssignment(
    string UnitName,
    NesPrgPlacementPhase Phase,
    IReadOnlyList<int> BankIndexes,
    int Bytes);

internal sealed record NesProgramBankPlan(
    IReadOnlyList<NesProgramBankAtomSlot> Atoms,
    IReadOnlyList<int> UsedBytesByBank,
    int RequiredBanks,
    IReadOnlyList<NesProgramPhaseBankAssignment> Phases,
    int? HotBankIndex,
    string? HotUnitName,
    int HotUnitBytes,
    int DuplicatedSharedBytes);

/// <summary>
/// Assigns the movable program's phase placement units to R6 program banks.
/// </summary>
/// <remarks>
/// This is the single owner of banked program placement policy. Callers hand it the phase-classified
/// units in program order and read back a finished plan; bin-packing, atom indivisibility, bank-edge
/// reserve, hot-phase placement, and the capacity diagnostics all live here.
/// <para>
/// The policy is: emit units in program order so the linker's linear bank-to-bank fallthrough chain
/// stays valid, in the fewest banks that order allows, the banks an in-order fill needs. Within that
/// count, a span to keep whole, a <see cref="NesPrgPlacementPhase.Hot"/> unit or one of a unit's
/// <see cref="NesProgramBankUnit.Loops"/>, that fits in one bank starts a fresh bank rather than
/// straddling a bank cut, since code that runs on every frame would switch banks at that cut on every
/// pass. Spans take the room the count leaves in program order: one whose fresh bank would push the
/// rest of the program past the count straddles the cut. Everything else fills banks atom by atom, and
/// crosses banks through the linker's fallthrough veneers.
/// </para>
/// <para>
/// V1 duplicates nothing. Shared SDK helper bodies are fixed-resident and reached by ordinary
/// bank-neutral <c>JSR</c>, so copying them into a phase bank could only add bytes; the plan reports
/// that as zero duplicated bytes rather than hiding the decision.
/// </para>
/// </remarks>
internal static class NesProgramBankPlanner
{
    internal const int ProgramBankSize = 8 * 1_024;

    /// <summary>Every non-final bank ends in an absolute jump to the next bank's entry veneer.</summary>
    internal const int BankEdgeJumpSize = 3;

    /// <param name="bankBytes">
    /// The program bytes one R6 bank holds: the whole bank, unless a test capacity lowered it
    /// (<see cref="NesProgramCapacity"/>). A bank's start bytes come out of them only as far as the
    /// two do not fit the 8 KiB window together.
    /// </param>
    /// <param name="bankStartBytes">
    /// The bytes the linker keeps at the start of each bank, by bank index, for its veneer table; none
    /// for a bank past the list. The bank's atoms start after them, and they count in its used bytes.
    /// </param>
    internal static NesProgramBankPlan Plan(
        IReadOnlyList<NesProgramBankUnit> units,
        int bankBytes = ProgramBankSize,
        IReadOnlyList<int>? bankStartBytes = null)
    {
        ArgumentNullException.ThrowIfNull(units);
        if (bankBytes <= BankEdgeJumpSize || bankBytes > ProgramBankSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bankBytes),
                bankBytes,
                $"An R6 program bank holds {BankEdgeJumpSize + 1} to {ProgramBankSize} bytes.");
        }

        int Start(int bank) => bankStartBytes is not null && bank < bankStartBytes.Count ? bankStartBytes[bank] : 0;
        int End(int bank) => Math.Min(ProgramBankSize, Start(bank) + bankBytes);

        var lengths = units.SelectMany(unit => unit.Atoms.Select(atom => atom.Length)).ToArray();
        var atomCount = lengths.Length;
        if (atomCount == 0)
        {
            return new NesProgramBankPlan(
                [],
                [],
                RequiredBanks: 0,
                Phases: [],
                HotBankIndex: null,
                HotUnitName: null,
                HotUnitBytes: 0,
                DuplicatedSharedBytes: 0);
        }

        int Capacity(int atom, int bank) => BankCapacity(endsProgram: atom == atomCount - 1, End(bank));

        // Whether the atoms [first, end) fit one bank from the offset.
        bool Fits(int first, int end, int offset, int bank)
        {
            for (var atom = first; atom < end; atom++)
            {
                offset += lengths[atom];
                if (offset > Capacity(atom, bank))
                {
                    return false;
                }
            }

            return true;
        }

        // The banks an in-order fill of the atoms from this one needs when they start the bank: a bank
        // closes only for an atom that does not fit it. No placement in program order needs fewer.
        int InOrderBanks(int atom, int bank)
        {
            var offset = Start(bank);
            for (; atom < atomCount; atom++)
            {
                if (offset + lengths[atom] > Capacity(atom, bank) && offset > Start(bank))
                {
                    bank++;
                    offset = Start(bank);
                }

                if (offset + lengths[atom] > Capacity(atom, bank))
                {
                    return int.MaxValue;
                }

                offset += lengths[atom];
            }

            return bank + 1;
        }

        var fewestBanks = InOrderBanks(0, 0);
        var slots = new List<NesProgramBankAtomSlot>(atomCount);
        var usedBytesByBank = new List<int>();
        var phases = new List<NesProgramPhaseBankAssignment>(units.Count);
        var bankIndex = 0;
        var offset = Start(0);
        var placedAtoms = 0;
        int? hotBankIndex = null;
        string? hotUnitName = null;
        var hotUnitBytes = 0;
        void CloseBank()
        {
            usedBytesByBank.Add(offset + BankEdgeJumpSize);
            bankIndex++;
            offset = Start(bankIndex);
        }

        for (var unitIndex = 0; unitIndex < units.Count; unitIndex++)
        {
            var unit = units[unitIndex];
            var firstAtom = placedAtoms;
            IReadOnlyList<NesPrgAtomSpan> spans = unit.Phase is NesPrgPlacementPhase.Hot
                ? [.. unit.Loops, new NesPrgAtomSpan(0, unit.Atoms.Count)]
                : unit.Loops;
            var unitBanks = new List<int>();
            var unitLinkedBytes = 0;
            for (var atomIndex = 0; atomIndex < unit.Atoms.Count; atomIndex++)
            {
                var atom = unit.Atoms[atomIndex];
                if (offset + atom.Length > Capacity(placedAtoms, bankIndex)
                    || (offset > Start(bankIndex)
                        && WholeSpanStartingAt(atomIndex) is { } spanEnd
                        && !Fits(placedAtoms, firstAtom + spanEnd, offset, bankIndex)
                        && InOrderBanks(placedAtoms, bankIndex + 1) <= fewestBanks))
                {
                    if (offset > Start(bankIndex))
                    {
                        CloseBank();
                    }

                    // No bank is left empty for an atom that would fit a later one with a smaller start.
                    // InOrderBanks closes banks and fails by the same rules, and must stay in step.
                    var capacity = Capacity(placedAtoms, bankIndex);
                    if (offset + atom.Length > capacity)
                    {
                        throw Diagnostics.Error(
                            SourceSpan.Program,
                            DiagnosticCodes.TargetCapacityExceeded,
                            $"NES banked program atom in unit '{unit.Name}' at source offset {atom.SourceOffset} is " +
                            $"{atom.Length} bytes; an indivisible atom may use at most {capacity - offset} bytes in this position.");
                    }
                }

                if (unitBanks.Count == 0 || unitBanks[^1] != bankIndex)
                {
                    unitBanks.Add(bankIndex);
                }

                slots.Add(new NesProgramBankAtomSlot(unitIndex, atomIndex, bankIndex, offset, atom.Length));
                offset += atom.Length;
                unitLinkedBytes += atom.Length;
                placedAtoms++;
            }

            if (unit.Phase is NesPrgPlacementPhase.Hot && unitBanks.Count > 0)
            {
                hotBankIndex = unitBanks.Count == 1 ? unitBanks[0] : null;
                hotUnitName = unit.Name;
                hotUnitBytes = unitLinkedBytes;
            }

            phases.Add(new NesProgramPhaseBankAssignment(unit.Name, unit.Phase, unitBanks, unitLinkedBytes));

            // The end of the longest span starting at this atom that fits the next bank whole.
            int? WholeSpanStartingAt(int atomIndex)
            {
                int? longest = null;
                foreach (var span in spans)
                {
                    if (span.FirstAtom == atomIndex
                        && span.EndAtom > (longest ?? 0)
                        && Fits(firstAtom + span.FirstAtom, firstAtom + span.EndAtom, Start(bankIndex + 1), bankIndex + 1))
                    {
                        longest = span.EndAtom;
                    }
                }

                return longest;
            }
        }

        usedBytesByBank.Add(offset);
        return new NesProgramBankPlan(
            slots,
            usedBytesByBank,
            bankIndex + 1,
            phases,
            hotBankIndex,
            hotUnitName,
            hotUnitBytes,
            DuplicatedSharedBytes: 0);
    }

    private static int BankCapacity(bool endsProgram, int bankBytes) =>
        endsProgram ? bankBytes : bankBytes - BankEdgeJumpSize;
}
