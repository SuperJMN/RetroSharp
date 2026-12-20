namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;

public sealed class NesProgramBankPlannerTests
{
    private const int BankSize = NesProgramBankPlanner.ProgramBankSize;
    private const int EdgeJump = NesProgramBankPlanner.BankEdgeJumpSize;

    [Fact]
    public void Hot_phase_starts_a_fresh_bank_instead_of_straddling_a_bank_cut()
    {
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
            Unit("program:main:frame", NesPrgPlacementPhase.Hot, 4_000),
            Unit("program:main:tail", NesPrgPlacementPhase.Cold, 32),
        ]);

        Assert.Equal(2, plan.RequiredBanks);
        Assert.Equal([0], Banks(plan, "program:main:init"));
        Assert.Equal([1], Banks(plan, "program:main:frame"));
        Assert.Equal([1], Banks(plan, "program:main:tail"));
        Assert.Equal(0, HotOffset(plan));
        Assert.Equal(1, plan.HotBankIndex);
        Assert.Equal(4_000, plan.HotUnitBytes);

        // The cold phase keeps only what it emitted plus its bank-edge jump; the rest of the
        // first bank is deliberately unused so the hot phase stays whole.
        Assert.Equal([5_000 + EdgeJump, 4_032], plan.UsedBytesByBank);
    }

    [Fact]
    public void Hot_phase_stays_in_place_when_it_already_fits_the_open_bank()
    {
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 1_000),
            Unit("program:main:frame", NesPrgPlacementPhase.Hot, 4_000),
            Unit("program:main:tail", NesPrgPlacementPhase.Cold, 32),
        ]);

        Assert.Equal(1, plan.RequiredBanks);
        Assert.Equal([0], Banks(plan, "program:main:frame"));
        Assert.Equal(1_000, HotOffset(plan));
        Assert.Equal([5_032], plan.UsedBytesByBank);
    }

    [Fact]
    public void Oversized_hot_phase_reuses_the_open_bank_and_continues_atom_by_atom_in_source_order()
    {
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
            Unit("program:main:frame", NesPrgPlacementPhase.Hot, 9_000),
            Unit("program:main:tail", NesPrgPlacementPhase.Cold, 32),
        ]);

        Assert.Equal(2, plan.RequiredBanks);
        Assert.Equal([0], Banks(plan, "program:main:init"));
        Assert.Equal([0, 1], Banks(plan, "program:main:frame"));
        Assert.Equal([1], Banks(plan, "program:main:tail"));
        Assert.Null(plan.HotBankIndex);
        Assert.Equal("program:main:frame", plan.HotUnitName);
        Assert.Equal(9_000, plan.HotUnitBytes);
        Assert.Equal([5_000 + 2_250 + EdgeJump, 6_750 + 32], plan.UsedBytesByBank);

        var hotSlots = plan.Atoms.Where(atom => atom.UnitIndex == 1).ToArray();
        Assert.Equal([0, 1, 1, 1], hotSlots.Select(atom => atom.BankIndex));
        Assert.Equal([2_250, 2_250, 2_250, 2_250], hotSlots.Select(atom => atom.Length));
    }

    [Fact]
    public void Cold_phases_keep_filling_banks_in_source_order()
    {
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.OneShot, BankSize - EdgeJump, atomCount: 8),
            Unit("program:main:more", NesPrgPlacementPhase.Cold, 64),
        ]);

        Assert.Equal(2, plan.RequiredBanks);
        Assert.Equal([0], Banks(plan, "program:main:init"));
        Assert.Equal([1], Banks(plan, "program:main:more"));
        Assert.Null(plan.HotBankIndex);
    }

    [Fact]
    public void A_hot_phase_that_ends_the_program_may_use_the_whole_final_bank()
    {
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 128),
            Unit("program:main:frame", NesPrgPlacementPhase.Hot, BankSize, atomCount: 8),
        ]);

        Assert.Equal(2, plan.RequiredBanks);
        Assert.Equal([1], Banks(plan, "program:main:frame"));
        Assert.Equal([128 + EdgeJump, BankSize], plan.UsedBytesByBank);
    }

    [Fact]
    public void A_hot_indivisible_atom_larger_than_a_bank_is_rejected_with_its_source_offset()
    {
        var exception = RetroSharp.TestSupport.DiagnosticAssert.ThrowsProgram(
            () => NesProgramBankPlanner.Plan(
            [
                new NesProgramBankUnit(
                    "program:main:frame",
                    NesPrgPlacementPhase.Hot,
                    [new NesProgramBankAtom(0, BankSize + 1), new NesProgramBankAtom(BankSize + 1, 1)]),
            ]),
            RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);

        Assert.Equal(
            $"NES banked program atom in unit 'program:main:frame' at source offset 0 is {BankSize + 1} bytes; " +
            $"an indivisible atom may use at most {BankSize - EdgeJump} bytes in this position.",
            exception.Message);
    }

    [Fact]
    public void An_empty_program_needs_no_bank()
    {
        var plan = NesProgramBankPlanner.Plan([]);

        Assert.Equal(0, plan.RequiredBanks);
        Assert.Empty(plan.Atoms);
        Assert.Null(plan.HotBankIndex);
    }

    [Fact]
    public void V1_never_duplicates_shared_bodies_because_shared_helpers_are_fixed_resident()
    {
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
            Unit("program:main:frame", NesPrgPlacementPhase.Hot, 4_000),
        ]);

        Assert.Equal(0, plan.DuplicatedSharedBytes);
    }

    [Fact]
    public void A_hot_loop_that_would_straddle_a_bank_cut_starts_a_fresh_bank()
    {
        var hot = Unit("program:main:frame", NesPrgPlacementPhase.Hot, 9_000, atomCount: 18) with
        {
            Loops = [new NesPrgAtomSpan(FirstAtom: 4, EndAtom: 8)],
        };
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
            hot,
        ]);

        // Atoms are 500 bytes: the loop's 2,000 bytes would start at 7,000, past what the first
        // bank has left for them, so the bank closes before it instead of inside it.
        var hotSlots = plan.Atoms.Where(atom => atom.UnitIndex == 1).ToArray();
        Assert.Equal([0, 0, 0, 0], hotSlots[..4].Select(atom => atom.BankIndex));
        Assert.Equal([1, 1, 1, 1], hotSlots[4..8].Select(atom => atom.BankIndex));
        Assert.Equal(0, hotSlots[4].Offset);
        Assert.Equal(7_000 + EdgeJump, plan.UsedBytesByBank[0]);
    }

    // The loop at the start of the hot phase would fit what the first bank has left; the hot phase would not.
    [Fact]
    public void A_hot_phase_starts_a_fresh_bank_even_when_a_loop_at_its_start_fits_the_open_bank()
    {
        var hot = Unit("program:main:frame", NesPrgPlacementPhase.Hot, 4_000) with
        {
            Loops = [new NesPrgAtomSpan(FirstAtom: 0, EndAtom: 1)],
        };
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
            hot,
            Unit("program:main:tail", NesPrgPlacementPhase.Cold, 32),
        ]);

        Assert.Equal([1], Banks(plan, "program:main:frame"));
    }

    // In order, the 16,000 bytes fill two banks; a fresh bank for the hot phase would leave 2,186 bytes
    // of the first empty and push the tail into a third.
    [Fact]
    public void A_hot_phase_straddles_the_cut_when_a_fresh_bank_would_need_one_more_bank()
    {
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 6_000),
            Unit("program:main:frame", NesPrgPlacementPhase.Hot, 4_000),
            Unit("program:main:tail", NesPrgPlacementPhase.Cold, 6_000),
        ]);

        Assert.Equal(2, plan.RequiredBanks);
        Assert.Equal([0, 1], Banks(plan, "program:main:frame"));
        Assert.Null(plan.HotBankIndex);
        Assert.Equal([8_000 + EdgeJump, 8_000], plan.UsedBytesByBank);
    }

    // Atoms of the hot phase are 500 bytes. Keeping the first loop whole leaves the third bank 8,000 bytes
    // of the 8,192 it holds; keeping the second too would need 8,500 there, so the second straddles.
    [Fact]
    public void Loops_start_a_fresh_bank_in_program_order_while_the_program_keeps_its_bank_count()
    {
        var hot = Unit("program:main:frame", NesPrgPlacementPhase.Hot, 13_000, atomCount: 26) with
        {
            Loops =
            [
                new NesPrgAtomSpan(FirstAtom: 4, EndAtom: 8),
                new NesPrgAtomSpan(FirstAtom: 19, EndAtom: 23),
            ],
        };
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
            hot,
            Unit("program:main:tail", NesPrgPlacementPhase.Cold, 5_000),
        ]);

        var hotSlots = plan.Atoms.Where(atom => atom.UnitIndex == 1).ToArray();
        Assert.Equal(3, plan.RequiredBanks);
        Assert.Equal([1, 1, 1, 1], hotSlots[4..8].Select(atom => atom.BankIndex));
        Assert.Equal([1, 2, 2, 2], hotSlots[19..23].Select(atom => atom.BankIndex));
        Assert.Equal([7_000 + EdgeJump, 8_000 + EdgeJump, 8_000], plan.UsedBytesByBank);
    }

    [Fact]
    public void A_loop_larger_than_a_bank_keeps_the_ordinary_fill()
    {
        var hot = Unit("program:main:frame", NesPrgPlacementPhase.Hot, 9_000, atomCount: 18) with
        {
            Loops = [new NesPrgAtomSpan(FirstAtom: 0, EndAtom: 18)],
        };
        var plan = NesProgramBankPlanner.Plan(
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
            hot,
        ]);

        Assert.Equal(0, plan.Atoms.First(atom => atom.UnitIndex == 1).BankIndex);
    }

    [Fact]
    public void A_lowered_bank_capacity_spreads_the_same_units_over_more_banks()
    {
        NesProgramBankUnit[] units =
        [
            Unit("program:main:init", NesPrgPlacementPhase.Cold, 400, atomCount: 40),
        ];

        var whole = NesProgramBankPlanner.Plan(units);
        var small = NesProgramBankPlanner.Plan(units, bankBytes: 128);

        Assert.Equal(1, whole.RequiredBanks);
        Assert.Equal(4, small.RequiredBanks);
        Assert.All(small.UsedBytesByBank, used => Assert.InRange(used, 1, 128));
        Assert.Equal(400 + (3 * EdgeJump), small.UsedBytesByBank.Sum());
    }

    [Theory]
    [InlineData(EdgeJump)]
    [InlineData(BankSize + 1)]
    public void A_bank_capacity_outside_one_bank_is_rejected(int bankBytes) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NesProgramBankPlanner.Plan([Unit("program:main:init", NesPrgPlacementPhase.Cold, 64)], bankBytes));

    [Fact]
    public void Each_bank_places_its_atoms_after_the_bytes_the_linker_keeps_at_its_start()
    {
        var plan = NesProgramBankPlanner.Plan(
            [
                Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
                Unit("program:main:frame", NesPrgPlacementPhase.Hot, 4_000),
            ],
            bankStartBytes: [100, 200]);

        Assert.Equal(100, plan.Atoms[0].Offset);
        Assert.Equal(1, plan.HotBankIndex);
        Assert.Equal(200, HotOffset(plan));
        Assert.Equal([100 + 5_000 + EdgeJump, 200 + 4_000], plan.UsedBytesByBank);
    }

    [Fact]
    public void A_hot_phase_that_fits_a_bank_only_without_its_start_bytes_keeps_the_ordinary_fill()
    {
        var plan = NesProgramBankPlanner.Plan(
            [
                Unit("program:main:init", NesPrgPlacementPhase.Cold, 5_000),
                Unit("program:main:frame", NesPrgPlacementPhase.Hot, 8_100),
            ],
            bankStartBytes: [0, 200]);

        Assert.Null(plan.HotBankIndex);
        Assert.Equal([0, 1], Banks(plan, "program:main:frame"));
    }

    // A test capacity gives each bank its program bytes beside the start bytes, not less them.
    [Fact]
    public void A_lowered_bank_capacity_holds_its_program_bytes_beside_the_start_bytes()
    {
        var plan = NesProgramBankPlanner.Plan(
            [Unit("program:main:init", NesPrgPlacementPhase.Cold, 400, atomCount: 40)],
            bankBytes: 128,
            bankStartBytes: [24]);

        Assert.Equal(24 + 120 + EdgeJump, plan.UsedBytesByBank[0]);
        Assert.Equal(120 + EdgeJump, plan.UsedBytesByBank[1]);
    }

    // The atom would fit the next bank, which keeps nothing at its start; a bank left empty before it
    // would have no atom for the fallthrough into it to land on.
    [Fact]
    public void An_atom_too_long_for_what_its_bank_has_after_the_start_bytes_is_rejected()
    {
        var exception = RetroSharp.TestSupport.DiagnosticAssert.ThrowsProgram(
            () => NesProgramBankPlanner.Plan(
                [Unit("program:main:init", NesPrgPlacementPhase.Cold, 8_150, atomCount: 1)],
                bankStartBytes: [100]),
            RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);

        Assert.Contains($"at most {BankSize - 100} bytes", exception.Message);
    }

    private static NesProgramBankUnit Unit(
        string name,
        NesPrgPlacementPhase phase,
        int bytes,
        int atomCount = 4)
    {
        var atoms = new List<NesProgramBankAtom>(atomCount);
        var offset = 0;
        for (var index = 0; index < atomCount; index++)
        {
            var length = index == atomCount - 1
                ? bytes - offset
                : bytes / atomCount;
            atoms.Add(new NesProgramBankAtom(offset, length));
            offset += length;
        }

        return new NesProgramBankUnit(name, phase, atoms);
    }

    private static IReadOnlyList<int> Banks(NesProgramBankPlan plan, string unitName) =>
        plan.Phases.Single(phase => phase.UnitName == unitName).BankIndexes;

    private static int HotOffset(NesProgramBankPlan plan)
    {
        var hotUnitIndex = plan.Phases
            .Select((phase, index) => (phase, index))
            .Single(item => item.phase.Phase is NesPrgPlacementPhase.Hot)
            .index;
        return plan.Atoms.First(atom => atom.UnitIndex == hotUnitIndex).Offset;
    }
}
