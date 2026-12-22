using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

internal sealed record NesPrgLinkLayout(
    int FixedPhysicalOffset,
    ushort FixedTrailerStartAddress,
    int FixedPayloadEndAddress,
    IReadOnlyList<NesPrgSectionLayout> ProgramBanks,
    string SelectR6HelperLabel)
{
    /// <summary>
    /// The program bytes each R6 program bank holds: the whole bank, unless a test capacity
    /// lowered it (<see cref="NesProgramCapacity"/>).
    /// </summary>
    public int ProgramBankBytes { get; init; } = NesProgramBankPlanner.ProgramBankSize;

    /// <summary>
    /// The room the pinned R7 bank leaves after its data, where <see cref="NesPrgResidence.Resident"/> units go while
    /// they fit, or null on a cartridge that pins no R7 bank: then they all go to fixed PRG.
    /// </summary>
    public NesPinnedR7Room? PinnedR7Room { get; init; }
}

/// <summary>
/// The pinned R7 bank's room after its data: from <paramref name="Start"/> to <c>$C000</c>, in physical bank
/// <paramref name="PhysicalBank"/>, which starts at <paramref name="BankPhysicalOffset"/> in PRG.
/// </summary>
internal sealed record NesPinnedR7Room(ushort Start, int PhysicalBank, int BankPhysicalOffset)
{
    internal const ushort End = 0xC000;

    internal int Capacity => End - Start;

    internal int PhysicalOffsetOf(int cpuAddress) => BankPhysicalOffset + cpuAddress - NesR7Window.CpuAddress;
}

internal sealed record NesPrgSymbol(
    NesPrgResidence Residence,
    int? PhysicalBank,
    ushort CpuAddress,
    int PhysicalOffset)
{
    /// <summary>Where code at the symbol runs: in its R6 bank, or with no bank in fixed PRG and the pinned R7 room, always mapped.</summary>
    internal NesCodeLocation Location => new(Residence is NesPrgResidence.ProgramR6 ? PhysicalBank : null, CpuAddress);
}

internal readonly record struct NesCodeLocation(int? PhysicalBank, ushort CpuAddress);

/// <summary>A cross-bank call veneer's entry address and the R6 callee location invoked by its <c>JSR target</c>.</summary>
internal readonly record struct NesCallVeneerTarget(NesCodeLocation Entry, NesCodeLocation Target);

internal sealed record NesLinkedProgramSegment(
    int PhysicalBank,
    int PhysicalOffset,
    ushort CpuAddress,
    byte[] Bytes);

internal sealed record NesPrgLinkResult(
    byte[] FixedBytes,
    IReadOnlyList<NesLinkedProgramSegment> ProgramSegments,
    IReadOnlyDictionary<string, NesPrgSymbol> Symbols,
    IReadOnlyList<NesPrgPlacementUnit> PlacementUnits,
    int FixedVeneerBytes,
    int FixedBranchExpansionBytes,
    int FixedHeadroomBytes,
    int ProgramBytes,
    int RequiredProgramBanks,
    NesProgramBankPlacementReport BankPlacement,
    IReadOnlyList<BuildReportCodeOwner> CodeOwners,
    BuildReportFunctionCosts Functions,
    IReadOnlyList<BuildReportSymbol> FunctionEntries,
    IReadOnlyDictionary<NesCodeLocation, NesCodeLocation> VeneerJumpTargets)
{
    /// <summary>
    /// The routines placed in the pinned R7 room, which the image writes into the pinned bank and every world's copy
    /// of it, or null when none went there.
    /// </summary>
    public NesLinkedProgramSegment? PinnedR7Code { get; init; }

    /// <summary>Maps each bank call veneer's <c>JSR target</c> site to its veneer entry and R6 target location.</summary>
    public IReadOnlyDictionary<NesCodeLocation, NesCallVeneerTarget> VeneerCallTargets { get; init; } =
        new Dictionary<NesCodeLocation, NesCallVeneerTarget>();
}

/// <summary>One phase placement unit's physical R6 banks, in placement order.</summary>
internal sealed record NesProgramPhaseBankPlacement(
    string UnitName,
    NesPrgPlacementPhase Phase,
    IReadOnlyList<int> PhysicalBanks,
    int Bytes);

/// <summary>
/// One R6 program bank and the bytes the link placed in it. <see cref="UsedBytes"/> is the size the
/// linker gave that bank's emitted buffer, so it includes the bank-edge fallthrough jump on every
/// bank but the program's last one.
/// </summary>
internal sealed record NesProgramBankOccupancy(int PhysicalBank, int UsedBytes, int CapacityBytes);

/// <summary>
/// Phase-to-bank assignment evidence for a banked link: where every phase landed, which physical
/// bank owns a single-bank hot frame phase (or <see langword="null"/> when it spans banks), how full
/// each R6 program bank is, how much R6 remains, and how many bytes placement duplicated.
/// </summary>
internal sealed record NesProgramBankPlacementReport(
    IReadOnlyList<NesProgramPhaseBankPlacement> Phases,
    int? HotPhasePhysicalBank,
    string? HotPhaseUnitName,
    int HotPhaseBytes,
    int ProgramR6HeadroomBytes,
    int DuplicatedSharedBytes,
    IReadOnlyList<NesProgramBankOccupancy> Banks);

internal sealed class NesProgramBankCapacityException(
    int programBytes,
    int requiredBanks,
    int availableBanks)
    : CompilerDiagnosticException(RetroSharp.Core.Diagnostics.At(
        SourceSpan.Program,
        DiagnosticCodes.TargetCapacityExceeded,
        $"NES banked program requires {requiredBanks} R6 bank(s) for {programBytes} linked bytes, but only {availableBanks} whole bank(s) are available."))
{
    internal int ProgramBytes { get; } = programBytes;

    internal int RequiredBanks { get; } = requiredBanks;

    internal int AvailableBanks { get; } = availableBanks;
}

internal sealed class NesFixedPrgCapacityException(int payloadBytes, int availableBytes)
    : CompilerDiagnosticException(RetroSharp.Core.Diagnostics.At(
        SourceSpan.Program,
        DiagnosticCodes.TargetCapacityExceeded,
        $"NES fixed PRG section overflow: {payloadBytes} bytes required, {availableBytes} bytes available before the reset trailer."))
{
    internal int PayloadBytes { get; } = payloadBytes;

    internal int AvailableBytes { get; } = availableBytes;

    /// <summary>The resident routine groups the pinned R7 room could not hold, which fixed PRG held beside its own.</summary>
    internal IReadOnlyList<NesFixedBankRoutines> ResidentRoutinesInFixed { get; init; } = [];
}

internal static class NesPrgLinker
{
    private const ushort ProgramCpuBaseAddress = 0x8000;
    private const int FallthroughJumpSize = NesProgramBankPlanner.BankEdgeJumpSize;
    private const int ExpandedBranchSize = 5;
    private const int VeneerSlotGranule = 4;
    private const int VeneerSize = 12;
    private const int VeneerJumpOffset = 9;
    internal const int CallVeneerSize = 16;
    internal const int CallVeneerCallOffset = 9;
    internal const int FarCallCycles = 94;

    private class MutableAtom(
        NesPrgAtom source,
        NesPrgRelocation? branchRelocation)
    {
        internal NesPrgAtom Source { get; } = source;

        internal NesPrgRelocation? BranchRelocation { get; } = branchRelocation;

        internal bool Expanded { get; set; }
    }

    private sealed class MutableProgramAtom(
        NesPrgPlacementUnitEmission unit,
        NesPrgAtom source,
        NesPrgRelocation? branchRelocation)
        : MutableAtom(source, branchRelocation)
    {
        internal NesPrgPlacementUnitEmission Unit { get; } = unit;
    }

    private sealed record MutablePlacementUnit(
        NesPrgPlacementUnitEmission Source,
        IReadOnlyList<MutableProgramAtom> Atoms);

    private sealed record PlacedAtom(
        MutableProgramAtom Atom,
        int BankIndex,
        int Offset,
        int Length)
    {
        internal int OperandOffset(NesPrgRelocation relocation) => Offset + relocation.Offset - Atom.Source.Offset;
    }

    private sealed record PlacedFixedAtom(MutableAtom Atom, int Offset, int Length);

    private sealed record PlacedBranch(
        MutableAtom Atom,
        NesPrgResidence Residence,
        int? BankIndex,
        int BranchFrom);

    private sealed record FixedPlacement(IReadOnlyList<PlacedFixedAtom> Atoms, int Length);

    /// <summary>A resident atom at its CPU address, in the pinned R7 room or in fixed PRG after the payload.</summary>
    private sealed record PlacedResidentAtom(MutableProgramAtom Atom, NesPrgResidence Residence, ushort CpuAddress, int Length);

    /// <summary>
    /// Where the resident units went: their atoms, the bytes they take in the pinned R7 room and in fixed PRG after the
    /// payload, and the units that went to fixed PRG.
    /// </summary>
    private sealed record ResidentPlacement(
        IReadOnlyList<PlacedResidentAtom> Atoms,
        int PinnedR7Bytes,
        int FixedBytes,
        IReadOnlyList<NesFixedBankRoutines> RoutinesInFixed);

    private sealed record ProgramPlacement(
        IReadOnlyList<PlacedAtom> Atoms,
        IReadOnlyList<int> UsedBytesByBank,
        int RequiredBanks,
        NesProgramBankPlan Plan);

    private sealed record ResolvedSymbol(
        NesPrgResidence? Residence,
        int? BankIndex,
        int? PhysicalBank,
        ushort CpuAddress,
        int PhysicalOffset,
        string? UnitName = null);

    private enum VeneerKind
    {
        Jump,
        Call,
    }

    private readonly record struct VeneerTarget(VeneerKind Kind, int PhysicalBank, ushort CpuAddress)
    {
        internal int Size => Kind is VeneerKind.Call ? CallVeneerSize : VeneerSize;

        internal int Slots => Size / VeneerSlotGranule;
    }

    /// <summary>
    /// A jump or call veneer that program banks enter. It is at the same address, starting at
    /// <paramref name="Slot"/> * <see cref="VeneerSlotGranule"/> of the table at the start of the bank,
    /// in each of <paramref name="BankIndexes"/>: for a jump veneer, the banks that jump to it and the
    /// target's bank; for a call veneer, the caller banks and every bank occupied by the target unit
    /// (so returning via <c>RTS</c> from any bank of a multi-bank body lands on the veneer's tail).
    /// </summary>
    private sealed record BankVeneer(VeneerTarget Target, int Slot, IReadOnlyCollection<int> BankIndexes)
    {
        internal int Offset => Slot * VeneerSlotGranule;

        internal int Size => Target.Size;
    }

    /// <summary>
    /// The far destinations of a placement by where their veneers go: fixed PRG holds those fixed code
    /// jumps to, and the program banks themselves those a program bank jumps to.
    /// </summary>
    private sealed record VeneerTargets(IReadOnlyList<VeneerTarget> FromFixed, IReadOnlyList<BankVeneer> FromBanks);

    internal static NesPrgLinkResult Link(PrgBuilder builder, NesPrgLinkLayout layout)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(layout);

        var emission = builder.FreezeForLink();
        foreach (var unit in emission.PlacementUnits)
        {
            ValidateUnitAtoms(unit);
        }

        var unitBranchRelocations = emission.Relocations
            .Where(relocation =>
                relocation.PlacementUnitName is not null &&
                relocation.Kind is NesPrgRelocationKind.RelativeBranch)
            .ToLookup(relocation => relocation.PlacementUnitName!, StringComparer.Ordinal);
        MutablePlacementUnit Mutable(NesPrgPlacementUnitEmission unit)
        {
            var branchRelocations = unitBranchRelocations[unit.Name]
                .ToDictionary(
                    relocation => FindContainingAtom(unit, relocation.Offset).Offset,
                    relocation => relocation);
            return new MutablePlacementUnit(
                unit,
                unit.Atoms
                    .Select(atom => new MutableProgramAtom(
                        unit,
                        atom,
                        branchRelocations.GetValueOrDefault(atom.Offset)))
                    .ToArray());
        }

        var mutableUnits = emission.PlacementUnits
            .Where(unit => unit.Residence is NesPrgResidence.ProgramR6)
            .Select(Mutable)
            .ToArray();
        var mutableResidentUnits = emission.PlacementUnits
            .Where(unit => unit.Residence is NesPrgResidence.Resident)
            .Select(Mutable)
            .ToArray();
        var residentUnitNames = mutableResidentUnits
            .Select(unit => unit.Source.Name)
            .ToHashSet(StringComparer.Ordinal);

        var fixedBranchRelocations = emission.Relocations
            .Where(relocation =>
                relocation.PlacementUnitName is null &&
                relocation.Kind is NesPrgRelocationKind.RelativeBranch)
            .ToDictionary(
                relocation => FindContainingAtom(emission.FixedSection, relocation.Offset).Offset,
                relocation => relocation);
        var mutableFixedAtoms = emission.FixedSection.Atoms
            .Select(atom => new MutableAtom(
                atom,
                fixedBranchRelocations.GetValueOrDefault(atom.Offset)))
            .ToArray();

        // The bytes each bank keeps at its start for its veneers. They move the bank's atoms, which can
        // change which veneers the placement needs, so they grow with the branches until a placement
        // needs no more than the banks keep; a cell kept and not needed in the end stays empty.
        var veneerTableBytes = new List<int>();
        // A resident unit that once went to fixed PRG stays there, so the placement only grows and the loop ends.
        var residentUnitsInFixed = new HashSet<string>(StringComparer.Ordinal);
        var fixedTrailerOffset = layout.FixedTrailerStartAddress - emission.FixedBaseAddress;
        FixedPlacement fixedPlacement;
        ResidentPlacement residentPlacement;
        ProgramPlacement placement;
        IReadOnlyDictionary<string, ResolvedSymbol> symbols;
        IReadOnlyDictionary<string, SortedSet<int>> unitBanksByUnit;
        VeneerTargets veneerTargets;
        int fixedPayloadOffset;
        while (true)
        {
            fixedPlacement = PlaceFixed(mutableFixedAtoms);
            fixedPayloadOffset = ResolveFixedOffset(
                fixedPlacement,
                emission.FixedSection,
                layout.FixedPayloadEndAddress - emission.FixedBaseAddress);
            residentPlacement = PlaceResident(
                mutableResidentUnits,
                layout.PinnedR7Room,
                emission.FixedBaseAddress,
                fixedPayloadOffset,
                fixedTrailerOffset,
                residentUnitsInFixed);

            placement = PlaceProgram(mutableUnits, layout.ProgramBankBytes, veneerTableBytes);
            if (placement.RequiredBanks > layout.ProgramBanks.Count)
            {
                throw new NesProgramBankCapacityException(
                    placement.UsedBytesByBank.Sum(),
                    placement.RequiredBanks,
                    layout.ProgramBanks.Count);
            }

            symbols = ResolveSymbols(emission, fixedPlacement, residentPlacement, placement, layout);
            unitBanksByUnit = BuildUnitBanks(placement);
            var grew = false;
            foreach (var branch in EnumerateBranches(
                         fixedPlacement,
                         residentPlacement,
                         placement,
                         emission.FixedBaseAddress))
            {
                var atom = branch.Atom;
                if (atom.Expanded || atom.BranchRelocation is null)
                {
                    continue;
                }

                var target = ResolveTarget(symbols, atom.BranchRelocation);
                if (CanStayShort(branch, target))
                {
                    continue;
                }

                atom.Expanded = true;
                grew = true;
            }

            veneerTargets = CollectVeneerTargets(emission, placement, symbols, layout, residentUnitNames, unitBanksByUnit);
            foreach (var veneer in veneerTargets.FromBanks)
            {
                foreach (var bankIndex in veneer.BankIndexes)
                {
                    veneerTableBytes.AddRange(Enumerable.Repeat(0, Math.Max(0, bankIndex + 1 - veneerTableBytes.Count)));
                    if (veneer.Offset + veneer.Size > veneerTableBytes[bankIndex])
                    {
                        veneerTableBytes[bankIndex] = veneer.Offset + veneer.Size;
                        grew = true;
                    }
                }
            }

            if (!grew)
            {
                break;
            }
        }

        var linkedProgramBytes = placement.UsedBytesByBank.Sum();
        var bankPlacement = DescribeBankPlacement(placement.Plan, layout, veneerTableBytes, linkedProgramBytes);
        // The fixed veneers follow the resident units fixed PRG holds after the payload.
        var fixedVeneersOffset = fixedPayloadOffset + residentPlacement.FixedBytes;
        var availableVeneerBytes = fixedTrailerOffset - fixedVeneersOffset;
        var requiredVeneerBytes = checked(veneerTargets.FromFixed.Count * VeneerSize);
        if (requiredVeneerBytes > availableVeneerBytes)
        {
            throw FixedPrgOverflow(fixedVeneersOffset + requiredVeneerBytes, fixedTrailerOffset, residentPlacement);
        }

        ushort helperAddress = 0;
        if (veneerTargets.FromFixed.Count + veneerTargets.FromBanks.Count > 0)
        {
            var helper = ResolveNamedSymbol(symbols, layout.SelectR6HelperLabel);
            if (helper.Residence is not NesPrgResidence.Fixed)
            {
                throw new InternalCompilerError(
                    $"NES banked program selector '{layout.SelectR6HelperLabel}' must reside in fixed PRG.");
            }

            helperAddress = helper.CpuAddress;
        }

        var fixedBytes = BuildFixedBytes(emission.FixedSection, fixedPlacement);
        var pinnedR7Bytes = new byte[residentPlacement.PinnedR7Bytes];
        WriteResidentAtoms(residentPlacement, layout.PinnedR7Room, fixedBytes, emission.FixedBaseAddress, pinnedR7Bytes);
        var fixedVeneerAddresses = new Dictionary<VeneerTarget, ushort>();
        var veneerJumpTargets = new Dictionary<NesCodeLocation, NesCodeLocation>();
        var veneerCallTargets = new Dictionary<NesCodeLocation, NesCallVeneerTarget>();
        foreach (var target in veneerTargets.FromFixed)
        {
            var offset = fixedVeneersOffset + (fixedVeneerAddresses.Count * VeneerSize);
            WriteVeneer(fixedBytes, offset, target, helperAddress);
            var veneerAddress = checked((ushort)(emission.FixedBaseAddress + offset));
            fixedVeneerAddresses[target] = veneerAddress;
            veneerJumpTargets[new NesCodeLocation(null, checked((ushort)(veneerAddress + VeneerJumpOffset)))] =
                new NesCodeLocation(target.PhysicalBank, target.CpuAddress);
        }

        var programBuffers = placement.UsedBytesByBank
            .Select(length => new byte[length])
            .ToArray();
        var bankVeneerAddresses = new Dictionary<VeneerTarget, ushort>();
        foreach (var veneer in veneerTargets.FromBanks)
        {
            var veneerAddress = checked((ushort)(ProgramCpuBaseAddress + veneer.Offset));
            var targetLocation = new NesCodeLocation(veneer.Target.PhysicalBank, veneer.Target.CpuAddress);
            foreach (var bankIndex in veneer.BankIndexes)
            {
                var physicalBank = layout.ProgramBanks[bankIndex].PhysicalBank;
                if (veneer.Target.Kind is VeneerKind.Call)
                {
                    WriteCallVeneer(programBuffers[bankIndex], veneer.Offset, veneer.Target, helperAddress);
                    veneerCallTargets[new NesCodeLocation(
                        physicalBank,
                        checked((ushort)(veneerAddress + CallVeneerCallOffset)))] =
                        new NesCallVeneerTarget(new NesCodeLocation(physicalBank, veneerAddress), targetLocation);
                }
                else
                {
                    WriteVeneer(programBuffers[bankIndex], veneer.Offset, veneer.Target, helperAddress);
                    veneerJumpTargets[new NesCodeLocation(
                        physicalBank,
                        checked((ushort)(veneerAddress + VeneerJumpOffset)))] = targetLocation;
                }
            }

            bankVeneerAddresses[veneer.Target] = veneerAddress;
        }
        for (var index = 0; index < placement.Atoms.Count; index++)
        {
            var placed = placement.Atoms[index];
            var destination = programBuffers[placed.BankIndex].AsSpan(placed.Offset, placed.Length);
            if (placed.Atom.Expanded)
            {
                var sourceOpcode = placed.Atom.Unit.Bytes[placed.Atom.Source.Offset];
                WriteExpandedBranch(destination, sourceOpcode);
            }
            else
            {
                placed.Atom.Unit.Bytes
                    .AsSpan(placed.Atom.Source.Offset, placed.Atom.Source.Length)
                    .CopyTo(destination);
            }
        }

        WriteFallthroughJumps(placement, layout, programBuffers, bankVeneerAddresses);
        ApplyRelocations(
            emission,
            placement,
            residentPlacement,
            residentUnitNames,
            symbols,
            fixedVeneerAddresses,
            bankVeneerAddresses,
            fixedPlacement,
            fixedBytes,
            programBuffers,
            layout.PinnedR7Room,
            pinnedR7Bytes);

        var programSegments = programBuffers
            .Select((bytes, index) => new NesLinkedProgramSegment(
                layout.ProgramBanks[index].PhysicalBank,
                layout.ProgramBanks[index].PhysicalOffset,
                ProgramCpuBaseAddress,
                bytes))
            .ToArray();
        var publicSymbols = emission.Labels
            .Where(pair => pair.Value.ExternalAddress is null)
            .ToDictionary(
                pair => pair.Key,
                pair =>
                {
                    var symbol = ResolveNamedSymbol(symbols, pair.Key);
                    return new NesPrgSymbol(
                        symbol.Residence ?? NesPrgResidence.Fixed,
                        symbol.PhysicalBank,
                        symbol.CpuAddress,
                        symbol.PhysicalOffset);
                },
                StringComparer.Ordinal);
        var (codeOwners, functions, functionEntries) = DescribeCodeOwners(emission, fixedPlacement, residentPlacement, placement, layout, requiredVeneerBytes, fixedVeneersOffset, veneerTableBytes, programBuffers);
        return new NesPrgLinkResult(
            fixedBytes,
            programSegments,
            publicSymbols,
            DescribePlacementUnits(emission, fixedPlacement, residentPlacement, placement),
            requiredVeneerBytes,
            mutableFixedAtoms.Count(atom => atom.Expanded) * (ExpandedBranchSize - 2),
            availableVeneerBytes - requiredVeneerBytes,
            programBuffers.Sum(buffer => buffer.Length),
            placement.RequiredBanks,
            bankPlacement,
            codeOwners,
            functions,
            functionEntries,
            veneerJumpTargets)
        {
            PinnedR7Code = layout.PinnedR7Room is { } room && pinnedR7Bytes.Length > 0
                ? new NesLinkedProgramSegment(room.PhysicalBank, room.PhysicalOffsetOf(room.Start), room.Start, pinnedR7Bytes)
                : null,
            VeneerCallTargets = veneerCallTargets,
        };
    }

    private static NesFixedPrgCapacityException FixedPrgOverflow(int payloadBytes, int availableBytes, ResidentPlacement residentPlacement) =>
        new(payloadBytes, availableBytes)
        {
            ResidentRoutinesInFixed = residentPlacement.RoutinesInFixed,
        };

    /// <summary>
    /// Places the resident units in emission order: each in the pinned R7 room while it fits there, otherwise in fixed
    /// PRG after the payload, where a unit that went once stays (<paramref name="unitsInFixed"/>). Fails as a fixed-PRG
    /// overflow when the payload and the units in fixed PRG pass <paramref name="fixedTrailerOffset"/>.
    /// </summary>
    private static ResidentPlacement PlaceResident(
        IReadOnlyList<MutablePlacementUnit> units,
        NesPinnedR7Room? room,
        int fixedBaseAddress,
        int fixedPayloadOffset,
        int fixedTrailerOffset,
        HashSet<string> unitsInFixed)
    {
        var sized = units
            .Select(unit => (Unit: unit, Lengths: unit.Atoms.Select(atom => atom.Expanded ? ExpandedBranchSize : atom.Source.Length).ToArray()))
            .ToArray();
        var toRoom = new bool[sized.Length];
        var pinnedR7Bytes = 0;
        var fixedBytes = 0;
        var inFixed = new List<NesFixedBankRoutines>();
        for (var index = 0; index < sized.Length; index++)
        {
            var (unit, lengths) = sized[index];
            var size = lengths.Sum();
            toRoom[index] = room is not null && !unit.Source.MapsR7Away && !unitsInFixed.Contains(unit.Source.Name) && pinnedR7Bytes + size <= room.Capacity;
            if (toRoom[index])
            {
                pinnedR7Bytes += size;
            }
            else
            {
                unitsInFixed.Add(unit.Source.Name);
                inFixed.Add(new NesFixedBankRoutines(unit.Source.RoutineGroup ?? unit.Source.Name, size));
                fixedBytes += size;
            }
        }

        if (fixedPayloadOffset + fixedBytes > fixedTrailerOffset)
        {
            throw new NesFixedPrgCapacityException(fixedPayloadOffset + fixedBytes, fixedTrailerOffset)
            {
                ResidentRoutinesInFixed = inFixed,
            };
        }

        var atoms = new List<PlacedResidentAtom>();
        int roomAddress = room?.Start ?? 0;
        var fixedAddress = fixedBaseAddress + fixedPayloadOffset;
        for (var index = 0; index < sized.Length; index++)
        {
            var (unit, lengths) = sized[index];
            var residence = toRoom[index] ? NesPrgResidence.PinnedR7 : NesPrgResidence.Fixed;
            var address = toRoom[index] ? roomAddress : fixedAddress;
            for (var atom = 0; atom < unit.Atoms.Count; atom++)
            {
                atoms.Add(new PlacedResidentAtom(unit.Atoms[atom], residence, checked((ushort)address), lengths[atom]));
                address += lengths[atom];
            }

            if (toRoom[index])
            {
                roomAddress = address;
            }
            else
            {
                fixedAddress = address;
            }
        }

        return new ResidentPlacement(atoms, pinnedR7Bytes, fixedBytes, inFixed);
    }

    private static void WriteResidentAtoms(
        ResidentPlacement placement,
        NesPinnedR7Room? room,
        byte[] fixedBytes,
        ushort fixedBaseAddress,
        byte[] pinnedR7Bytes)
    {
        foreach (var placed in placement.Atoms)
        {
            var (buffer, offset) = ResidentBuffer(placed, room, fixedBytes, fixedBaseAddress, pinnedR7Bytes);
            var destination = buffer.AsSpan(offset, placed.Length);
            if (placed.Atom.Expanded)
            {
                WriteExpandedBranch(destination, placed.Atom.Unit.Bytes[placed.Atom.Source.Offset]);
            }
            else
            {
                placed.Atom.Unit.Bytes.AsSpan(placed.Atom.Source.Offset, placed.Atom.Source.Length).CopyTo(destination);
            }
        }
    }

    private static (byte[] Buffer, int Offset) ResidentBuffer(
        PlacedResidentAtom placed,
        NesPinnedR7Room? room,
        byte[] fixedBytes,
        ushort fixedBaseAddress,
        byte[] pinnedR7Bytes) =>
        placed.Residence is NesPrgResidence.PinnedR7
            ? (pinnedR7Bytes, placed.CpuAddress - room!.Start)
            : (fixedBytes, placed.CpuAddress - fixedBaseAddress);

    /// <summary>
    /// Who owns each placed run of code: the owner every atom was tagged with when it was emitted,
    /// at the address and bank the link gave it, so a split bank or an expanded branch needs no
    /// special case; padding belongs to nobody. The jump that ends a bank and falls through to the
    /// next belongs to the owner of the bank's last atom, as a Z80 bank's continuation stub does, and
    /// the veneers into banks, in fixed PRG and in the table at the start of each program bank, belong
    /// to <see cref="BuildReportOwners.BankVeneers"/>: they exist for the crossing, whichever routine
    /// makes it. Fixed PRG has no bank. Where <c>Main</c> and each copy of a function begin comes from the same atoms
    /// (<see cref="FunctionCopies.Entries"/>): a segment's atoms lie in one section, in the order of their offsets there.
    /// </summary>
    private static (IReadOnlyList<BuildReportCodeOwner> CodeOwners, BuildReportFunctionCosts Functions, IReadOnlyList<BuildReportSymbol> FunctionEntries) DescribeCodeOwners(
        NesPrgEmission emission,
        FixedPlacement fixedPlacement,
        ResidentPlacement residentPlacement,
        ProgramPlacement placement,
        NesPrgLinkLayout layout,
        int fixedVeneerBytes,
        int fixedVeneersOffset,
        IReadOnlyList<int> veneerTableBytes,
        IReadOnlyList<byte[]> programBuffers)
    {
        var runs = new List<BuildReportCodeOwner>();
        var placedSegments = new List<(int Segment, int Bytes)>();
        var placedAtoms = new List<(int Segment, int SourceOffset, int? Bank, ushort Address)>();
        void AddAtom(NesPrgAtom atom, int? bank, int address, int length)
        {
            placedAtoms.Add((atom.OwnerSegment, atom.Offset, bank, checked((ushort)address)));
            Add(atom.OwnerSegment, bank, address, length);
        }

        void Add(int segment, int? bank, int address, int length)
        {
            placedSegments.Add((segment, length));
            var owner = segment == FunctionCopies.None ? BuildReportOwners.BankVeneers : emission.OwnerBySegment[segment];
            if (runs.Count > 0
                && runs[^1] is var last
                && last.Owner == owner
                && last.Bank == bank
                && last.Address + last.Length == address)
            {
                runs[^1] = last with { Length = last.Length + length };
                return;
            }

            runs.Add(new BuildReportCodeOwner(owner, bank, checked((ushort)address), length));
        }

        foreach (var placed in fixedPlacement.Atoms.Where(placed => placed.Atom.Source.PadToOffset is null))
        {
            AddAtom(placed.Atom.Source, null, emission.FixedBaseAddress + placed.Offset, placed.Length);
        }

        foreach (var placed in residentPlacement.Atoms.Where(placed => placed.Residence is NesPrgResidence.Fixed))
        {
            AddAtom(placed.Atom.Source, null, placed.CpuAddress, placed.Length);
        }

        if (fixedVeneerBytes > 0)
        {
            Add(FunctionCopies.None, null, emission.FixedBaseAddress + fixedVeneersOffset, fixedVeneerBytes);
        }

        foreach (var placed in residentPlacement.Atoms.Where(placed => placed.Residence is NesPrgResidence.PinnedR7))
        {
            AddAtom(placed.Atom.Source, layout.PinnedR7Room!.PhysicalBank, placed.CpuAddress, placed.Length);
        }

        foreach (var bank in placement.Atoms
                     .Where(placed => placed.Atom.Source.PadToOffset is null)
                     .OrderBy(atom => atom.BankIndex)
                     .ThenBy(atom => atom.Offset)
                     .GroupBy(atom => atom.BankIndex))
        {
            var physicalBank = layout.ProgramBanks[bank.Key].PhysicalBank;
            if (veneerTableBytes.ElementAtOrDefault(bank.Key) is > 0 and var tableBytes)
            {
                Add(FunctionCopies.None, physicalBank, ProgramCpuBaseAddress, tableBytes);
            }

            PlacedAtom? previous = null;
            foreach (var placed in bank)
            {
                AddAtom(placed.Atom.Source, physicalBank, ProgramCpuBaseAddress + placed.Offset, placed.Length);
                previous = placed;
            }

            var jumpOffset = programBuffers[bank.Key].Length - FallthroughJumpSize;
            if (bank.Key + 1 < placement.RequiredBanks && previous is not null && previous.Offset + previous.Length <= jumpOffset)
            {
                Add(previous.Atom.Source.OwnerSegment, physicalBank, ProgramCpuBaseAddress + jumpOffset, FallthroughJumpSize);
            }
        }

        var entries = emission.Copies.Entries(placedAtoms
            .OrderBy(atom => atom.Segment)
            .ThenBy(atom => atom.SourceOffset)
            .Select(atom => (atom.Segment, atom.Bank, atom.Address)));
        return (runs, emission.Copies.Costs(placedSegments), entries);
    }

    private static NesProgramBankPlacementReport DescribeBankPlacement(
        NesProgramBankPlan plan,
        NesPrgLinkLayout layout,
        IReadOnlyList<int> veneerTableBytes,
        int linkedProgramBytes)
    {
        // What the planner lets each bank hold: its veneer table beside the program bytes of the layout.
        var capacities = layout.ProgramBanks
            .Select((_, index) => Math.Min(
                NesProgramBankPlanner.ProgramBankSize,
                veneerTableBytes.ElementAtOrDefault(index) + layout.ProgramBankBytes))
            .ToArray();
        return new(
            plan.Phases
                .Select(phase => new NesProgramPhaseBankPlacement(
                    phase.UnitName,
                    phase.Phase,
                    phase.BankIndexes.Select(index => layout.ProgramBanks[index].PhysicalBank).ToArray(),
                    phase.Bytes))
                .ToArray(),
            plan.HotBankIndex is { } hotBankIndex
                ? layout.ProgramBanks[hotBankIndex].PhysicalBank
                : null,
            plan.HotUnitName,
            plan.HotUnitBytes,
            checked(capacities.Sum() - linkedProgramBytes),
            plan.DuplicatedSharedBytes,
            layout.ProgramBanks
                .Select((bank, index) => new NesProgramBankOccupancy(
                    bank.PhysicalBank,
                    index < plan.UsedBytesByBank.Count ? plan.UsedBytesByBank[index] : 0,
                    capacities[index]))
                .ToArray());
    }

    private static void ValidateUnitAtoms(NesPrgPlacementUnitEmission unit)
    {
        var expectedOffset = 0;
        foreach (var atom in unit.Atoms)
        {
            if (atom.Offset != expectedOffset || atom.Length <= 0 || atom.PadToOffset is not null)
            {
                throw new InternalCompilerError(
                    $"NES placement unit '{unit.Name}' has non-contiguous atoms at source offset {expectedOffset}.");
            }

            expectedOffset = checked(expectedOffset + atom.Length);
        }

        if (expectedOffset != unit.Bytes.Length)
        {
            throw new InternalCompilerError(
                $"NES placement unit '{unit.Name}' has atoms covering {expectedOffset} bytes, but its emitted stream contains {unit.Bytes.Length} bytes.");
        }
    }

    private static IEnumerable<PlacedBranch> EnumerateBranches(
        FixedPlacement fixedPlacement,
        ResidentPlacement residentPlacement,
        ProgramPlacement programPlacement,
        ushort fixedBaseAddress)
    {
        foreach (var placed in fixedPlacement.Atoms)
        {
            yield return new PlacedBranch(
                placed.Atom,
                NesPrgResidence.Fixed,
                BankIndex: null,
                fixedBaseAddress + placed.Offset + 2);
        }

        foreach (var placed in residentPlacement.Atoms)
        {
            yield return new PlacedBranch(placed.Atom, placed.Residence, BankIndex: null, placed.CpuAddress + 2);
        }

        foreach (var placed in programPlacement.Atoms)
        {
            yield return new PlacedBranch(
                placed.Atom,
                NesPrgResidence.ProgramR6,
                placed.BankIndex,
                ProgramCpuBaseAddress + placed.Offset + 2);
        }
    }

    private static bool CanStayShort(PlacedBranch branch, ResolvedSymbol target)
    {
        var targetSharesResidence = branch.Residence switch
        {
            // Fixed PRG and the pinned R7 room are always mapped, and one CPU window.
            NesPrgResidence.Fixed or NesPrgResidence.PinnedR7 => target.Residence is not NesPrgResidence.ProgramR6,
            NesPrgResidence.ProgramR6 =>
                target.Residence is NesPrgResidence.ProgramR6 && target.BankIndex == branch.BankIndex,
            _ => false,
        };
        var delta = target.CpuAddress - branch.BranchFrom;
        return targetSharesResidence && FitsBranch(delta);
    }

    private static bool FitsBranch(int delta) => delta is >= sbyte.MinValue and <= sbyte.MaxValue;

    private static ProgramPlacement PlaceProgram(IReadOnlyList<MutablePlacementUnit> units, int bankBytes, IReadOnlyList<int> veneerTableBytes)
    {
        var plan = NesProgramBankPlanner.Plan(
            units
            .Select(unit => new NesProgramBankUnit(
                unit.Source.Name,
                unit.Source.Phase,
                unit.Atoms
                    .Select(atom => new NesProgramBankAtom(
                        atom.Source.Offset,
                        atom.Expanded ? ExpandedBranchSize : atom.Source.Length))
                    .ToArray())
            {
                Loops = unit.Source.Loops,
            })
            .ToArray(),
            bankBytes,
            veneerTableBytes);

        return new ProgramPlacement(
            plan.Atoms
                .Select(slot => new PlacedAtom(
                    units[slot.UnitIndex].Atoms[slot.AtomIndex],
                    slot.BankIndex,
                    slot.Offset,
                    slot.Length))
                .ToArray(),
            plan.UsedBytesByBank,
            plan.RequiredBanks,
            plan);
    }

    private static FixedPlacement PlaceFixed(IReadOnlyList<MutableAtom> atoms)
    {
        var placed = new List<PlacedFixedAtom>(atoms.Count);
        var offset = 0;
        foreach (var atom in atoms)
        {
            int length;
            if (atom.Source.PadToOffset is { } targetOffset)
            {
                if (atom.Source.Alignment is { } alignment && offset > targetOffset)
                {
                    targetOffset = (offset + alignment - 1) / alignment * alignment;
                }

                length = targetOffset - offset;
                if (length < 0)
                {
                    throw new NesFixedPrgCapacityException(offset, targetOffset);
                }
            }
            else
            {
                length = atom.Expanded ? ExpandedBranchSize : atom.Source.Length;
            }

            placed.Add(new PlacedFixedAtom(atom, offset, length));
            offset = checked(offset + length);
        }

        return new FixedPlacement(placed, offset);
    }

    private static byte[] BuildFixedBytes(NesPrgSectionEmission source, FixedPlacement placement)
    {
        var bytes = new byte[placement.Length];
        foreach (var placed in placement.Atoms)
        {
            if (placed.Atom.Source.PadToOffset is not null)
            {
                continue;
            }

            if (placed.Atom.Expanded)
            {
                WriteExpandedBranch(
                    bytes.AsSpan(placed.Offset, placed.Length),
                    source.Bytes[placed.Atom.Source.Offset]);
                continue;
            }

            source.Bytes
                .AsSpan(placed.Atom.Source.Offset, placed.Atom.Source.Length)
                .CopyTo(bytes.AsSpan(placed.Offset, placed.Length));
        }

        return bytes;
    }

    private static IReadOnlyList<NesPrgPlacementUnit> DescribePlacementUnits(
        NesPrgEmission emission,
        FixedPlacement fixedPlacement,
        ResidentPlacement residentPlacement,
        ProgramPlacement placement)
    {
        var residentUnits = residentPlacement.Atoms
            .GroupBy(placed => placed.Atom.Unit)
            .Select(group => new NesPrgPlacementUnit(
                group.Key.Name,
                group.First().Residence,
                group.Sum(placed => placed.Length),
                group.Key.Phase));
        var linkedSizes = emission.PlacementUnits.ToDictionary(
            unit => unit.Name,
            _ => 0,
            StringComparer.Ordinal);
        foreach (var placed in placement.Atoms)
        {
            linkedSizes[placed.Atom.Unit.Name] = checked(
                linkedSizes[placed.Atom.Unit.Name] + placed.Length);
        }

        for (var bankIndex = 0; bankIndex + 1 < placement.RequiredBanks; bankIndex++)
        {
            var owner = placement.Atoms.Last(atom => atom.BankIndex == bankIndex).Atom.Unit.Name;
            linkedSizes[owner] = checked(linkedSizes[owner] + FallthroughJumpSize);
        }

        var fixedUnits = emission.FixedPlacementUnits
            .Select(unit => new NesPrgPlacementUnit(
                unit.Name,
                NesPrgResidence.Fixed,
                ResolveFixedOffset(fixedPlacement, emission.FixedSection, unit.Offset + unit.Size) -
                ResolveFixedOffset(fixedPlacement, emission.FixedSection, unit.Offset),
                unit.Phase));
        var programUnits = emission.PlacementUnits
            .Where(unit => unit.Residence is NesPrgResidence.ProgramR6)
            .Select(unit => new NesPrgPlacementUnit(
                unit.Name,
                unit.Residence,
                linkedSizes[unit.Name],
                unit.Phase));
        return fixedUnits.Concat(residentUnits).Concat(programUnits).ToArray();
    }

    private static IReadOnlyDictionary<string, ResolvedSymbol> ResolveSymbols(
        NesPrgEmission emission,
        FixedPlacement fixedPlacement,
        ResidentPlacement residentPlacement,
        ProgramPlacement placement,
        NesPrgLinkLayout layout)
    {
        var programStarts = placement.Atoms.ToDictionary(
            item => (item.Atom.Unit.Name, item.Atom.Source.Offset));
        // A resident label at an atom's start, or at its unit's end, which follows the unit's last atom.
        var residentLocations = residentPlacement.Atoms
            .Select(placed => (placed.Atom.Unit.Name, placed.Atom.Source.Offset, placed.Residence, placed.CpuAddress))
            .Concat(residentPlacement.Atoms
                .GroupBy(placed => placed.Atom.Unit.Name, StringComparer.Ordinal)
                .Select(unit => unit.Last())
                .Select(last => (last.Atom.Unit.Name, last.Atom.Unit.Bytes.Length, last.Residence, CpuAddress: checked((ushort)(last.CpuAddress + last.Length)))))
            .ToDictionary(
                location => (location.Name, location.Item2),
                location => (location.Residence, location.CpuAddress));
        var unitsByName = emission.PlacementUnits.ToDictionary(
            unit => unit.Name,
            StringComparer.Ordinal);
        var resolved = new Dictionary<string, ResolvedSymbol>(StringComparer.Ordinal);
        foreach (var pair in emission.Labels)
        {
            var definition = pair.Value;
            if (definition.ExternalAddress is { } externalAddress)
            {
                resolved[pair.Key] = new ResolvedSymbol(
                    Residence: null,
                    BankIndex: null,
                    PhysicalBank: null,
                    externalAddress,
                    PhysicalOffset: -1);
                continue;
            }

            if (definition.PlacementUnitName is null)
            {
                var linkedOffset = ResolveFixedOffset(fixedPlacement, emission.FixedSection, definition.Offset);
                resolved[pair.Key] = new ResolvedSymbol(
                    NesPrgResidence.Fixed,
                    BankIndex: null,
                    PhysicalBank: null,
                    checked((ushort)(emission.FixedBaseAddress + linkedOffset)),
                    checked(layout.FixedPhysicalOffset + linkedOffset));
                continue;
            }

            var unitName = definition.PlacementUnitName;
            if (residentLocations.TryGetValue((unitName, definition.Offset), out var resident))
            {
                var inRoom = resident.Residence is NesPrgResidence.PinnedR7;
                resolved[pair.Key] = new ResolvedSymbol(
                    resident.Residence,
                    BankIndex: null,
                    inRoom ? layout.PinnedR7Room!.PhysicalBank : null,
                    resident.CpuAddress,
                    inRoom
                        ? layout.PinnedR7Room!.PhysicalOffsetOf(resident.CpuAddress)
                        : checked(layout.FixedPhysicalOffset + resident.CpuAddress - emission.FixedBaseAddress));
                continue;
            }

            PlacedAtom location;
            if (programStarts.TryGetValue((unitName, definition.Offset), out var atStart))
            {
                location = atStart;
            }
            else if (definition.Offset == unitsByName[unitName].Bytes.Length)
            {
                location = ResolveUnitEnd(emission, placement, unitName);
            }
            else
            {
                throw new InternalCompilerError(
                    $"NES banked program label '{pair.Key}' in unit '{unitName}' at source offset {definition.Offset} does not lie on an atom boundary.");
            }

            var bank = location.BankIndex < layout.ProgramBanks.Count
                ? layout.ProgramBanks[location.BankIndex]
                : null;
            resolved[pair.Key] = new ResolvedSymbol(
                NesPrgResidence.ProgramR6,
                location.BankIndex,
                bank?.PhysicalBank,
                checked((ushort)(ProgramCpuBaseAddress + location.Offset)),
                bank is null ? -1 : checked(bank.PhysicalOffset + location.Offset),
                unitName);
        }

        return resolved;
    }

    private static int ResolveFixedOffset(
        FixedPlacement placement,
        NesPrgSectionEmission source,
        int sourceOffset)
    {
        // Empty padding shares its offset with the bytes it aligns, which are the ones a label there names.
        var placed = placement.Atoms.LastOrDefault(atom => atom.Atom.Source.Offset == sourceOffset);
        if (placed is not null)
        {
            return placed.Offset;
        }

        if (sourceOffset == source.Bytes.Length)
        {
            return placement.Length;
        }

        throw new InternalCompilerError(
            $"NES fixed PRG source offset {sourceOffset} does not lie on an atom boundary.");
    }

    private static PlacedAtom ResolveUnitEnd(
        NesPrgEmission emission,
        ProgramPlacement placement,
        string unitName)
    {
        var unitOrder = emission.PlacementUnits
            .Select((unit, index) => new { unit.Name, Index = index })
            .ToDictionary(item => item.Name, item => item.Index, StringComparer.Ordinal);
        var unitIndex = unitOrder[unitName];
        var next = placement.Atoms.FirstOrDefault(
            atom => unitOrder[atom.Atom.Unit.Name] > unitIndex);
        if (next is not null)
        {
            return next;
        }

        var previous = placement.Atoms.LastOrDefault(
            atom => unitOrder[atom.Atom.Unit.Name] <= unitIndex);
        if (previous is not null)
        {
            return previous with { Offset = previous.Offset + previous.Length };
        }

        throw new InternalCompilerError(
            $"NES banked program unit '{unitName}' has no emitted location for its end label.");
    }

    private static Dictionary<string, SortedSet<int>> BuildUnitBanks(ProgramPlacement placement)
    {
        var result = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);
        foreach (var atom in placement.Atoms)
        {
            if (!result.TryGetValue(atom.Atom.Unit.Name, out var banks))
            {
                result[atom.Atom.Unit.Name] = banks = [];
            }

            banks.Add(atom.BankIndex);
        }

        return result;
    }

    private static VeneerTargets CollectVeneerTargets(
        NesPrgEmission emission,
        ProgramPlacement placement,
        IReadOnlyDictionary<string, ResolvedSymbol> symbols,
        NesPrgLinkLayout layout,
        IReadOnlySet<string> residentUnitNames,
        IReadOnlyDictionary<string, SortedSet<int>> unitBanksByUnit)
    {
        var fromFixed = new HashSet<VeneerTarget>();
        var fromBanks = new Dictionary<VeneerTarget, SortedSet<int>>();
        void Cross(int sourceBankIndex, int targetBankIndex, VeneerTarget target)
        {
            if (!fromBanks.TryGetValue(target, out var bankIndexes))
            {
                fromBanks[target] = bankIndexes = [targetBankIndex];
            }

            bankIndexes.Add(sourceBankIndex);
        }

        void CrossCall(int sourceBankIndex, ResolvedSymbol target, VeneerTarget veneerTarget)
        {
            if (!fromBanks.TryGetValue(veneerTarget, out var bankIndexes))
            {
                fromBanks[veneerTarget] = bankIndexes = [target.BankIndex!.Value];
            }

            bankIndexes.Add(sourceBankIndex);
            if (target.UnitName is not null && unitBanksByUnit.TryGetValue(target.UnitName, out var targetBanks))
            {
                bankIndexes.UnionWith(targetBanks);
            }
        }

        var index = new PlacedAtomIndex(placement);
        for (var bankIndex = 0; bankIndex + 1 < placement.RequiredBanks; bankIndex++)
        {
            var targetAtom = placement.Atoms.First(atom => atom.BankIndex == bankIndex + 1);
            Cross(bankIndex, bankIndex + 1, new VeneerTarget(
                VeneerKind.Jump,
                layout.ProgramBanks[targetAtom.BankIndex].PhysicalBank,
                checked((ushort)(ProgramCpuBaseAddress + targetAtom.Offset))));
        }

        // ApplyRelocations rejects the other ways to reach a program label from elsewhere.
        foreach (var relocation in emission.Relocations)
        {
            var target = ResolveTarget(symbols, relocation);
            if (target.Residence is not NesPrgResidence.ProgramR6)
            {
                continue;
            }

            if (relocation.Kind is NesPrgRelocationKind.AbsoluteJump or NesPrgRelocationKind.RelativeBranch)
            {
                var veneerTarget = new VeneerTarget(VeneerKind.Jump, target.PhysicalBank!.Value, target.CpuAddress);
                // Resident code is always mapped, as fixed code is, and reaches the program through the same veneers.
                if (relocation.PlacementUnitName is null || residentUnitNames.Contains(relocation.PlacementUnitName))
                {
                    fromFixed.Add(veneerTarget);
                }
                else if (FindPlacedAtom(index, relocation).BankIndex is var sourceBankIndex && sourceBankIndex != target.BankIndex)
                {
                    Cross(sourceBankIndex, target.BankIndex!.Value, veneerTarget);
                }
            }
            else if (relocation.Kind is NesPrgRelocationKind.AbsoluteCall
                     && relocation.PlacementUnitName is not null
                     && !residentUnitNames.Contains(relocation.PlacementUnitName))
            {
                var veneerTarget = new VeneerTarget(VeneerKind.Call, target.PhysicalBank!.Value, target.CpuAddress);
                CrossCall(FindPlacedAtom(index, relocation).BankIndex, target, veneerTarget);
            }
        }

        static IEnumerable<T> Ordered<T>(IEnumerable<T> items, Func<T, VeneerTarget> target) =>
            items.OrderBy(item => target(item).PhysicalBank)
                .ThenBy(item => target(item).CpuAddress)
                .ThenBy(item => target(item).Kind);

        // Each veneer takes the first contiguous run of 4-byte granules free in every bank that holds it,
        // so jump veneers (12 B = 3 granules) and call veneers (16 B = 4 granules) pack without wasted padding.
        var slotsByBank = new Dictionary<int, HashSet<int>>();
        var veneers = new List<BankVeneer>();
        foreach (var (target, bankIndexes) in Ordered(fromBanks, pair => pair.Key))
        {
            var taken = bankIndexes
                .Select(bankIndex => slotsByBank.TryGetValue(bankIndex, out var slots) ? slots : slotsByBank[bankIndex] = [])
                .ToArray();
            var width = target.Slots;
            var slot = 0;
            while (true)
            {
                var fits = true;
                for (var step = 0; step < width; step++)
                {
                    var probe = slot + step;
                    if (taken.Any(slots => slots.Contains(probe)))
                    {
                        fits = false;
                        break;
                    }
                }

                if (fits)
                {
                    break;
                }

                slot++;
            }

            foreach (var slots in taken)
            {
                for (var step = 0; step < width; step++)
                {
                    slots.Add(slot + step);
                }
            }

            veneers.Add(new BankVeneer(target, slot, bankIndexes));
        }

        return new VeneerTargets(Ordered(fromFixed, target => target).ToArray(), veneers);
    }

    private static void WriteFallthroughJumps(
        ProgramPlacement placement,
        NesPrgLinkLayout layout,
        IReadOnlyList<byte[]> programBuffers,
        IReadOnlyDictionary<VeneerTarget, ushort> veneerAddresses)
    {
        for (var bankIndex = 0; bankIndex + 1 < placement.RequiredBanks; bankIndex++)
        {
            var next = placement.Atoms.First(atom => atom.BankIndex == bankIndex + 1);
            var nextBank = layout.ProgramBanks[next.BankIndex];
            var target = new VeneerTarget(VeneerKind.Jump, nextBank.PhysicalBank, checked((ushort)(ProgramCpuBaseAddress + next.Offset)));
            WriteAbsoluteJump(programBuffers[bankIndex], programBuffers[bankIndex].Length - FallthroughJumpSize, veneerAddresses[target]);
        }
    }

    private static void ApplyRelocations(
        NesPrgEmission emission,
        ProgramPlacement placement,
        ResidentPlacement residentPlacement,
        IReadOnlySet<string> residentUnitNames,
        IReadOnlyDictionary<string, ResolvedSymbol> symbols,
        IReadOnlyDictionary<VeneerTarget, ushort> fixedVeneerAddresses,
        IReadOnlyDictionary<VeneerTarget, ushort> veneerAddresses,
        FixedPlacement fixedPlacement,
        byte[] fixedBytes,
        IReadOnlyList<byte[]> programBuffers,
        NesPinnedR7Room? room,
        byte[] pinnedR7Bytes)
    {
        var index = new PlacedAtomIndex(placement);
        // Only a JMP at the exact destination can be bypassed. JumpIf also has an
        // AbsoluteJump relocation, but its atom starts with a conditional branch.
        var jumps = new Dictionary<(int Bank, int Address), ResolvedSymbol>();
        foreach (var relocation in emission.Relocations)
        {
            if (relocation.Kind is not NesPrgRelocationKind.AbsoluteJump ||
                relocation.PlacementUnitName is null || residentUnitNames.Contains(relocation.PlacementUnitName))
            {
                continue;
            }

            var placed = FindPlacedAtom(index, relocation);
            var target = ResolveTarget(symbols, relocation);
            if (target.Residence is NesPrgResidence.ProgramR6 && target.BankIndex == placed.BankIndex)
            {
                var address = ProgramCpuBaseAddress + placed.OperandOffset(relocation) - 1;
                jumps.Add((placed.BankIndex, address), target);
            }
        }

        var visited = new HashSet<ushort>();
        ResolvedSymbol Forward(PlacedAtom placed, ResolvedSymbol original)
        {
            if (original.Residence is not NesPrgResidence.ProgramR6 || original.BankIndex != placed.BankIndex)
            {
                return original;
            }

            visited.Clear();
            var target = original;
            while (jumps.TryGetValue((placed.BankIndex, target.CpuAddress), out var next))
            {
                if (!visited.Add(target.CpuAddress))
                {
                    return original;
                }

                target = next;
            }

            return target;
        }

        var residentAtoms = residentPlacement.Atoms
            .GroupBy(placed => placed.Atom.Unit.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        foreach (var relocation in emission.Relocations)
        {
            var target = ResolveTarget(symbols, relocation);
            if (relocation.PlacementUnitName is null)
            {
                var fixedPlaced = FindPlacedFixedAtom(fixedPlacement, relocation);
                ApplyFixedRelocation(
                    relocation,
                    fixedPlaced.Atom,
                    fixedPlaced.Offset,
                    target,
                    fixedVeneerAddresses,
                    fixedBytes,
                    emission.FixedBaseAddress);
                continue;
            }

            if (residentUnitNames.Contains(relocation.PlacementUnitName))
            {
                var residentPlaced = FindContainingAtom(residentAtoms[relocation.PlacementUnitName], placed => placed.Atom.Source, relocation.Offset)
                    ?? throw new InternalCompilerError(
                        $"NES resident relocation in unit '{relocation.PlacementUnitName}' at source offset {relocation.Offset} is not contained by an emitted atom.");
                var (buffer, offset) = ResidentBuffer(residentPlaced, room, fixedBytes, emission.FixedBaseAddress, pinnedR7Bytes);
                ApplyFixedRelocation(
                    relocation,
                    residentPlaced.Atom,
                    offset,
                    target,
                    fixedVeneerAddresses,
                    buffer,
                    checked((ushort)(residentPlaced.CpuAddress - offset)));
                continue;
            }

            var placed = FindPlacedAtom(index, relocation);
            var destination = programBuffers[placed.BankIndex];
            if (relocation.Kind is NesPrgRelocationKind.RelativeBranch)
            {
                var forwarded = Forward(placed, target);
                if (placed.Atom.Expanded)
                {
                    var jumpTarget = ResolveControlTarget(placed.BankIndex, forwarded, veneerAddresses);
                    WriteAddress(destination, placed.Offset + 3, jumpTarget);
                }
                else
                {
                    var from = ProgramCpuBaseAddress + placed.Offset + 2;
                    var delta = target.CpuAddress - from;
                    if (target.Residence is not NesPrgResidence.ProgramR6 ||
                        target.BankIndex != placed.BankIndex ||
                        !FitsBranch(delta))
                    {
                        throw new InternalCompilerError(
                            $"NES banked branch to '{relocation.Label}' was not relaxed before relocation.");
                    }

                    var direct = forwarded.CpuAddress - from;
                    destination[placed.Offset + 1] = unchecked((byte)(FitsBranch(direct) ? direct : delta));
                }

                continue;
            }

            var operandOffset = placed.OperandOffset(relocation);
            switch (relocation.Kind)
            {
                case NesPrgRelocationKind.AbsoluteJump:
                    WriteAddress(
                        destination,
                        operandOffset,
                        ResolveControlTarget(placed.BankIndex, Forward(placed, target), veneerAddresses));
                    break;
                case NesPrgRelocationKind.AbsoluteCall:
                    WriteAddress(
                        destination,
                        operandOffset,
                        target.Residence is NesPrgResidence.ProgramR6
                            ? veneerAddresses[new VeneerTarget(VeneerKind.Call, target.PhysicalBank!.Value, target.CpuAddress)]
                            : checked((ushort)(target.CpuAddress + relocation.Addend)));
                    break;
                case NesPrgRelocationKind.AbsoluteAddress:
                    RejectProgramAddressTarget(relocation, target);
                    WriteAddress(destination, operandOffset, checked((ushort)(target.CpuAddress + relocation.Addend)));
                    break;
                case NesPrgRelocationKind.LowByte:
                case NesPrgRelocationKind.HighByte:
                    RejectProgramAddressTarget(relocation, target);
                    WriteByteAddress(destination, operandOffset, target.CpuAddress, relocation);
                    break;
                default:
                    throw new InternalCompilerError($"Unsupported NES PRG relocation '{relocation.Kind}'.");
            }
        }
    }

    // A relocation in code always mapped, fixed or resident: its atom is at offset placedOffset of fixedBytes, a buffer
    // that starts at fixedBaseAddress.
    private static void ApplyFixedRelocation(
        NesPrgRelocation relocation,
        MutableAtom atom,
        int placedOffset,
        ResolvedSymbol target,
        IReadOnlyDictionary<VeneerTarget, ushort> veneerAddresses,
        byte[] fixedBytes,
        ushort fixedBaseAddress)
    {
        var operandOffset = placedOffset + relocation.Offset - atom.Source.Offset;
        switch (relocation.Kind)
        {
            case NesPrgRelocationKind.AbsoluteJump:
                WriteAddress(
                    fixedBytes,
                    operandOffset,
                    target.Residence is NesPrgResidence.ProgramR6
                        ? veneerAddresses[new VeneerTarget(VeneerKind.Jump, target.PhysicalBank!.Value, target.CpuAddress)]
                        : checked((ushort)(target.CpuAddress + relocation.Addend)));
                break;
            case NesPrgRelocationKind.AbsoluteCall:
                if (target.Residence is NesPrgResidence.ProgramR6)
                {
                    throw new InternalCompilerError(
                        $"NES fixed or resident code cannot JSR directly into banked program label '{relocation.Label}'.");
                }

                WriteAddress(fixedBytes, operandOffset, checked((ushort)(target.CpuAddress + relocation.Addend)));
                break;
            case NesPrgRelocationKind.AbsoluteAddress:
                RejectProgramAddressTarget(relocation, target);
                WriteAddress(fixedBytes, operandOffset, checked((ushort)(target.CpuAddress + relocation.Addend)));
                break;
            case NesPrgRelocationKind.LowByte:
            case NesPrgRelocationKind.HighByte:
                RejectProgramAddressTarget(relocation, target);
                WriteByteAddress(fixedBytes, operandOffset, target.CpuAddress, relocation);
                break;
            case NesPrgRelocationKind.RelativeBranch:
                if (atom.Expanded)
                {
                    var jumpTarget = target.Residence is NesPrgResidence.ProgramR6
                        ? veneerAddresses[new VeneerTarget(VeneerKind.Jump, target.PhysicalBank!.Value, target.CpuAddress)]
                        : target.CpuAddress;
                    WriteAddress(fixedBytes, placedOffset + 3, jumpTarget);
                    break;
                }

                var delta = target.CpuAddress - (fixedBaseAddress + placedOffset + 2);
                if (!FitsBranch(delta))
                {
                    throw new BranchOutOfRangeException(relocation.Label, delta);
                }

                fixedBytes[placedOffset + 1] = unchecked((byte)(sbyte)delta);
                break;
            default:
                throw new InternalCompilerError($"Unsupported NES PRG relocation '{relocation.Kind}'.");
        }
    }

    private static ushort ResolveControlTarget(
        int sourceBankIndex,
        ResolvedSymbol target,
        IReadOnlyDictionary<VeneerTarget, ushort> veneerAddresses)
    {
        if (target.Residence is NesPrgResidence.ProgramR6 && target.BankIndex != sourceBankIndex)
        {
            return veneerAddresses[new VeneerTarget(VeneerKind.Jump, target.PhysicalBank!.Value, target.CpuAddress)];
        }

        return target.CpuAddress;
    }

    private static void RejectProgramAddressTarget(NesPrgRelocation relocation, ResolvedSymbol target)
    {
        if (target.Residence is NesPrgResidence.ProgramR6)
        {
            throw new InternalCompilerError(
                $"NES banked program label '{relocation.Label}' cannot be used as an address-only relocation in v1.");
        }
    }

    private static ResolvedSymbol ResolveTarget(
        IReadOnlyDictionary<string, ResolvedSymbol> symbols,
        NesPrgRelocation relocation)
    {
        var target = ResolveNamedSymbol(symbols, relocation.Label);
        if (target.Residence is NesPrgResidence.ProgramR6 && relocation.Addend != 0)
        {
            throw new InternalCompilerError(
                $"NES banked program relocation to '{relocation.Label}' cannot use addend {relocation.Addend} in v1.");
        }

        return target;
    }

    private static ResolvedSymbol ResolveNamedSymbol(
        IReadOnlyDictionary<string, ResolvedSymbol> symbols,
        string label) =>
        symbols.TryGetValue(label, out var symbol)
            ? symbol
            : throw new InternalCompilerError($"Unknown NES PRG label '{label}'.");

    private static PlacedAtom FindPlacedAtom(
        PlacedAtomIndex index,
        NesPrgRelocation relocation) =>
        index.FindContaining(relocation.PlacementUnitName!, relocation.Offset)
        ?? throw new InternalCompilerError(
            $"NES banked relocation in unit '{relocation.PlacementUnitName}' at source offset {relocation.Offset} is not contained by an emitted atom.");

    private static PlacedFixedAtom FindPlacedFixedAtom(
        FixedPlacement placement,
        NesPrgRelocation relocation) =>
        placement.Atoms.FirstOrDefault(atom =>
            relocation.Offset >= atom.Atom.Source.Offset &&
            relocation.Offset < atom.Atom.Source.Offset + atom.Atom.Source.Length)
        ?? throw new InternalCompilerError(
            $"NES fixed relocation at source offset {relocation.Offset} is not contained by an emitted atom.");

    // A unit's program atoms are contiguous in source order (ValidateProgramAtoms), so a relocation
    // finds its atom by binary search instead of scanning every atom.
    private sealed class PlacedAtomIndex(ProgramPlacement placement)
    {
        private readonly Dictionary<string, PlacedAtom[]> atomsByUnit = placement.Atoms
            .GroupBy(atom => atom.Atom.Unit.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(atom => atom.Atom.Source.Offset).ToArray(),
                StringComparer.Ordinal);

        public PlacedAtom? FindContaining(string unitName, int sourceOffset) =>
            atomsByUnit.TryGetValue(unitName, out var atoms)
                ? FindContainingAtom(atoms, atom => atom.Atom.Source, sourceOffset)
                : null;
    }

    // The first atom of an offset-ordered list whose source span contains the offset.
    private static T? FindContainingAtom<T>(IReadOnlyList<T> atoms, Func<T, NesPrgAtom> source, int sourceOffset)
        where T : class
    {
        int low = 0, high = atoms.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (source(atoms[middle]).Offset <= sourceOffset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var found = low - 1;
        while (found > 0 && source(atoms[found - 1]).Offset == source(atoms[found]).Offset)
        {
            found--;
        }

        return found >= 0 && sourceOffset < source(atoms[found]).Offset + source(atoms[found]).Length
            ? atoms[found]
            : null;
    }

    private static NesPrgAtom FindContainingAtom(NesPrgPlacementUnitEmission unit, int sourceOffset) =>
        FindContainingAtom(unit.Atoms, atom => atom, sourceOffset)
        ?? throw new InternalCompilerError(
            $"NES banked relocation in unit '{unit.Name}' at source offset {sourceOffset} is not contained by an emitted atom.");

    private static NesPrgAtom FindContainingAtom(NesPrgSectionEmission section, int sourceOffset) =>
        section.Atoms.FirstOrDefault(atom => sourceOffset >= atom.Offset && sourceOffset < atom.Offset + atom.Length)
        ?? throw new InternalCompilerError(
            $"NES fixed relocation at source offset {sourceOffset} is not contained by an emitted atom.");

    private static void WriteExpandedBranch(Span<byte> destination, byte sourceOpcode)
    {
        destination[0] = InvertBranch(sourceOpcode);
        destination[1] = 0x03;
        destination[2] = 0x4C;
    }

    private static byte InvertBranch(byte opcode) => opcode switch
    {
        0x10 => 0x30,
        0x30 => 0x10,
        0x50 => 0x70,
        0x70 => 0x50,
        0x90 => 0xB0,
        0xB0 => 0x90,
        0xD0 => 0xF0,
        0xF0 => 0xD0,
        _ => throw new InternalCompilerError($"Unsupported 6502 branch opcode ${opcode:X2} in banked program."),
    };

    private static void WriteVeneer(
        byte[] fixedBytes,
        int offset,
        VeneerTarget target,
        ushort helperAddress)
    {
        fixedBytes[offset + 0] = 0x08; // PHP
        fixedBytes[offset + 1] = 0x48; // PHA
        fixedBytes[offset + 2] = 0xA9; // LDA #bank
        fixedBytes[offset + 3] = checked((byte)target.PhysicalBank);
        fixedBytes[offset + 4] = 0x20; // JSR fixed mmc3_select_r6
        WriteAddress(fixedBytes, offset + 5, helperAddress);
        fixedBytes[offset + 7] = 0x68; // PLA
        fixedBytes[offset + 8] = 0x28; // PLP
        fixedBytes[offset + VeneerJumpOffset] = 0x4C; // JMP target
        WriteAddress(fixedBytes, offset + VeneerJumpOffset + 1, target.CpuAddress);
    }

    private static void WriteCallVeneer(
        byte[] bytes,
        int offset,
        VeneerTarget target,
        ushort helperAddress)
    {
        bytes[offset + 0] = 0xAD; // LDA Mmc3R6Shadow
        WriteAddress(bytes, offset + 1, NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow);
        bytes[offset + 3] = 0x48; // PHA
        bytes[offset + 4] = 0xA9; // LDA #targetBank
        bytes[offset + 5] = checked((byte)target.PhysicalBank);
        bytes[offset + 6] = 0x20; // JSR mmc3_select_r6
        WriteAddress(bytes, offset + 7, helperAddress);
        bytes[offset + CallVeneerCallOffset] = 0x20; // JSR target
        WriteAddress(bytes, offset + CallVeneerCallOffset + 1, target.CpuAddress);
        bytes[offset + 12] = 0x68; // PLA
        bytes[offset + 13] = 0x4C; // JMP mmc3_select_r6 (tail call: restore R6 and RTS to caller)
        WriteAddress(bytes, offset + 14, helperAddress);
    }

    private static void WriteAbsoluteJump(byte[] bytes, int offset, ushort target)
    {
        bytes[offset] = 0x4C;
        WriteAddress(bytes, offset + 1, target);
    }

    private static void WriteAddress(byte[] bytes, int offset, ushort address)
    {
        bytes[offset] = (byte)(address & 0xFF);
        bytes[offset + 1] = (byte)(address >> 8);
    }

    private static void WriteByteAddress(
        byte[] bytes,
        int offset,
        ushort address,
        NesPrgRelocation relocation)
    {
        var resolved = checked(address + relocation.Addend);
        bytes[offset] = relocation.Kind is NesPrgRelocationKind.HighByte
            ? (byte)(resolved >> 8)
            : (byte)(resolved & 0xFF);
    }
}
