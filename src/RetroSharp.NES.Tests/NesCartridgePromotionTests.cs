namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;

/// <summary>
/// Owns the automatic cartridge selection: which typed capacity limit moves mapper 0 to MMC3, one
/// MMC3 link layout to the next and one board to a larger one, and the order in which the selector
/// tries them. The selector runs here over a scripted link function, so each test names the exact
/// attempts a set of failures leads to.
/// </summary>
public sealed class NesCartridgePromotionTests
{
    private static readonly NesLinkConstraint[] AllConstraints = Enum.GetValues<NesLinkConstraint>();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mapper0_moves_to_mmc3_only_when_its_program_music_or_chr_or_a_packed_worlds_dpcm_overflow_or_banked_columns_or_a_scanline_split_or_a_save_or_prg_ram(bool hasPagedData)
    {
        NesLinkConstraint[] promoting = hasPagedData
            ? [NesLinkConstraint.Mapper0Prg, NesLinkConstraint.Mapper0Dpcm, NesLinkConstraint.Mapper0BankableR7, NesLinkConstraint.Mapper0Chr, NesLinkConstraint.Mapper0R6Banking, NesLinkConstraint.Mapper0ScanlineIrq, NesLinkConstraint.Mapper0BatteryRam, NesLinkConstraint.InternalUserRam]
            : [NesLinkConstraint.Mapper0Prg, NesLinkConstraint.Mapper0BankableR7, NesLinkConstraint.Mapper0Chr, NesLinkConstraint.Mapper0R6Banking, NesLinkConstraint.Mapper0ScanlineIrq, NesLinkConstraint.Mapper0BatteryRam, NesLinkConstraint.InternalUserRam];

        Assert.All(AllConstraints, reason => Assert.True(
            NesCartridgePromotion.PromotesMapper0ToMmc3(reason, hasPagedData) == promoting.Contains(reason),
            $"{reason} (packed scene: {hasPagedData})"));
    }

    [Fact]
    public void An_mmc3_failure_moves_only_the_part_that_owns_the_exhausted_capacity()
    {
        var expected = new Dictionary<(NesMmc3LinkStep, NesLinkConstraint), NesMmc3LinkStep>
        {
            [(NesMmc3LinkStep.FixedProgramPinnedR7Data, NesLinkConstraint.Mmc3PinnedR7Residency)] = NesMmc3LinkStep.FixedProgramBankedR7Data,
            [(NesMmc3LinkStep.FixedProgramPinnedR7Data, NesLinkConstraint.Mmc3ProgramPrg)] = NesMmc3LinkStep.BankedProgramPinnedR7Data,
            [(NesMmc3LinkStep.FixedProgramPinnedR7Data, NesLinkConstraint.FixedPrg)] = NesMmc3LinkStep.BankedProgramPinnedR7Data,
            [(NesMmc3LinkStep.FixedProgramBankedR7Data, NesLinkConstraint.Mmc3ProgramPrg)] = NesMmc3LinkStep.BankedProgramBankedR7DataAfterBankedR7Data,
            [(NesMmc3LinkStep.FixedProgramBankedR7Data, NesLinkConstraint.FixedPrg)] = NesMmc3LinkStep.BankedProgramBankedR7DataAfterBankedR7Data,
            [(NesMmc3LinkStep.BankedProgramBankedR7DataAfterBankedR7Data, NesLinkConstraint.Mmc3ProgramPrg)] = NesMmc3LinkStep.BankedProgramPinnedR7Data,
            [(NesMmc3LinkStep.BankedProgramBankedR7DataAfterBankedR7Data, NesLinkConstraint.FixedPrg)] = NesMmc3LinkStep.BankedProgramPinnedR7Data,
            [(NesMmc3LinkStep.BankedProgramPinnedR7Data, NesLinkConstraint.Mmc3PinnedR7Residency)] = NesMmc3LinkStep.BankedProgramBankedR7Data,
        };

        foreach (var step in Enum.GetValues<NesMmc3LinkStep>())
        {
            foreach (var reason in AllConstraints)
            {
                NesMmc3LinkStep? next = expected.TryGetValue((step, reason), out var value) ? value : null;
                Assert.True(
                    NesCartridgePromotion.NextMmc3Step(step, reason) == next,
                    $"{step} failing with {reason} must lead to {next?.ToString() ?? "no other layout on this board"}.");
            }
        }
    }

    [Fact]
    public void Only_a_full_r6_pool_asks_for_a_larger_board()
    {
        NesLinkConstraint[] poolCapacities =
        [
            NesLinkConstraint.Mmc3R6Capacity,
            NesLinkConstraint.Mmc3PagedCapacity,
            NesLinkConstraint.Mmc3BlobCapacity,
            NesLinkConstraint.Mmc3R7BankCapacity,
        ];

        Assert.All(AllConstraints, reason => Assert.True(
            NesCartridgePromotion.RequiresLargerPrgBoard(reason) == poolCapacities.Contains(reason),
            reason.ToString()));
    }

    [Fact]
    public void The_selector_tries_mapper0_then_the_smallest_board_and_the_minimal_layout_that_fits()
    {
        var link = new ScriptedLink(
            (Mapper0(), Tagged(NesLinkConstraint.Mapper0Prg)),
            (Mmc3(8, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned), Tagged(NesLinkConstraint.Mmc3PinnedR7Residency)),
            (Mmc3(8, NesProgramLinkMode.Fixed, NesR7DataMode.Banked), Tagged(NesLinkConstraint.FixedPrg)),
            (Mmc3(8, NesProgramLinkMode.BankedR6, NesR7DataMode.Banked), Tagged(NesLinkConstraint.Mmc3R6Capacity)),
            (Mmc3(16, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned), Tagged(NesLinkConstraint.Mmc3ProgramPrg)),
            (Mmc3(16, NesProgramLinkMode.BankedR6, NesR7DataMode.Pinned), null));

        var result = NesCartridgeSelector.Select(link.Link, hasPagedData: false);

        Assert.Equal(Mmc3(16, NesProgramLinkMode.BankedR6, NesR7DataMode.Pinned), result);
        link.AssertEveryAttemptMade();
    }

    [Fact]
    public void The_selector_promotes_on_the_typed_limit_and_never_on_the_message()
    {
        // Each message names another capacity than the tag: only the tag may decide.
        var mapper0Dpcm = Tagged(NesLinkConstraint.Mapper0Dpcm, "NES PRG ROM overflow: 40000 bytes emitted, 32762 bytes available.");
        var dpcmLink = new ScriptedLink((Mapper0(), mapper0Dpcm));
        Assert.Same(mapper0Dpcm, Assert.Throws<NesLinkCapacityException>(() => NesCartridgeSelector.Select(dpcmLink.Link, hasPagedData: false)));
        dpcmLink.AssertEveryAttemptMade();

        var untagged = new InvalidOperationException("NES PRG ROM overflow: 40000 bytes emitted, 32762 bytes available.");
        var untaggedLink = new ScriptedLink((Mapper0(), untagged));
        Assert.Same(untagged, Assert.Throws<InvalidOperationException>(() => NesCartridgeSelector.Select(untaggedLink.Link, hasPagedData: true)));
        untaggedLink.AssertEveryAttemptMade();

        var ceiling = Tagged(
            NesLinkConstraint.Mmc3BankNumberCeiling,
            "NES MMC3/TVROM R6 capacity overflow: Banked data owns 1 bank(s) (100 bytes) and program requires 4 bank(s).");
        var ceilingLink = new ScriptedLink(
            (Mapper0(), Tagged(NesLinkConstraint.Mapper0Chr, "NES DPCM sample block owned by asset 'theme' cannot fit.")),
            (Mmc3(8, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned), ceiling));
        Assert.Same(ceiling, Assert.Throws<NesLinkCapacityException>(() => NesCartridgeSelector.Select(ceilingLink.Link, hasPagedData: false)));
        ceilingLink.AssertEveryAttemptMade();
    }

    [Fact]
    public void A_full_pool_on_the_largest_board_reaches_the_caller_unchanged()
    {
        var largest = Tagged(NesLinkConstraint.Mmc3PagedCapacity);
        var link = new ScriptedLink(
            (Mapper0(), Tagged(NesLinkConstraint.Mapper0Dpcm)),
            (Mmc3(8, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned), Tagged(NesLinkConstraint.Mmc3PagedCapacity)),
            (Mmc3(16, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned), Tagged(NesLinkConstraint.Mmc3BlobCapacity)),
            (Mmc3(32, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned), Tagged(NesLinkConstraint.Mmc3R7BankCapacity)),
            (Mmc3(64, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned), largest));

        var failure = Assert.Throws<NesLinkCapacityException>(() => NesCartridgeSelector.Select(link.Link, hasPagedData: true));

        Assert.Same(largest, failure);
        RetroSharp.TestSupport.DiagnosticAssert.Program(failure, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        link.AssertEveryAttemptMade();
    }

    [Fact]
    public void Internal_user_ram_overflow_enables_volatile_prg_ram_and_keeps_it_across_link_steps_and_boards()
    {
        // Save promotes Mapper 0 to MMC3 without volatile PRG-RAM; hitting InternalUserRam on MMC3 enables
        // UsePrgRamWorkRam on the same step and keeps it across subsequent link steps and board escalations.
        var link = new ScriptedLink(
            (Mapper0(), Tagged(NesLinkConstraint.Mapper0BatteryRam)),
            (Mmc3(8, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned, usePrgRamWorkRam: false), Tagged(NesLinkConstraint.InternalUserRam)),
            (Mmc3(8, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned, usePrgRamWorkRam: true), Tagged(NesLinkConstraint.FixedPrg)),
            (Mmc3(8, NesProgramLinkMode.BankedR6, NesR7DataMode.Pinned, usePrgRamWorkRam: true), Tagged(NesLinkConstraint.Mmc3R6Capacity)),
            (Mmc3(16, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned, usePrgRamWorkRam: true), null));

        var result = NesCartridgeSelector.Select(link.Link, hasPagedData: false);

        Assert.Equal(Mmc3(16, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned, usePrgRamWorkRam: true), result);
        link.AssertEveryAttemptMade();

        // Direct InternalUserRam on Mapper 0 promotes straight to MMC3 with UsePrgRamWorkRam enabled.
        var direct = new ScriptedLink(
            (Mapper0(), Tagged(NesLinkConstraint.InternalUserRam)),
            (Mmc3(8, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned, usePrgRamWorkRam: true), null));

        Assert.Equal(
            Mmc3(8, NesProgramLinkMode.Fixed, NesR7DataMode.Pinned, usePrgRamWorkRam: true),
            NesCartridgeSelector.Select(direct.Link, hasPagedData: false));
        direct.AssertEveryAttemptMade();
    }

    private static NesLinkAttempt Mapper0() => NesLinkAttempt.Mapper0;

    private static NesLinkAttempt Mmc3(
        int prgBankCount,
        NesProgramLinkMode program,
        NesR7DataMode music,
        bool usePrgRamWorkRam = false) =>
        new(NesCartridgeProfile.Mmc3Tvrom, program, music, prgBankCount, usePrgRamWorkRam);

    private static NesLinkCapacityException Tagged(NesLinkConstraint constraint, string? message = null) =>
        NesLinkConstraints.Failure(constraint, message ?? $"{constraint} overflow.");

    /// <summary>
    /// A link function that expects exactly the scripted attempts, in order, and fails each with its
    /// scripted failure or returns the attempt itself when the script has none.
    /// </summary>
    private sealed class ScriptedLink(params (NesLinkAttempt Attempt, InvalidOperationException? Failure)[] script)
    {
        private int made;

        public NesLinkAttempt Link(NesLinkAttempt attempt)
        {
            Assert.True(made < script.Length, $"Unexpected attempt {attempt} after the scripted ones.");
            var (expected, failure) = script[made++];
            Assert.Equal(expected, attempt);
            if (failure is not null)
            {
                throw failure;
            }

            return attempt;
        }

        public void AssertEveryAttemptMade() =>
            Assert.True(made == script.Length, $"The selector made {made} of the {script.Length} scripted attempts.");
    }
}
