namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.TestFixtures;
using Xunit;

// The frozen frost-arena copy with its music: its frame phase is the one program whose hot code
// spans more than one R6 bank, so it guards the multi-bank Hot placement and the MMC3 banking it runs.
[LongRunning]
public sealed class FrostArenaSampleTests
{
    [Fact]
    public void FrostArena_music_build_spans_the_hot_frame_across_r6_banks_and_keeps_running()
    {
        var build = NesSampleProjectBuilds.Build(
            "benchmarks/frost-arena/frost-arena.retrosharp.json");
        var placement = Assert.IsType<NesProgramBankPlacementReport>(build.Report.BankPlacement);
        var frame = Assert.Single(
            placement.Phases,
            phase => phase.UnitName == NesRomBuilder.MainFramePlacementUnitName);

        Assert.Equal(NesPhysicalFrameScheduler.CodeBankedProfileName, build.Report.SelectedProfile);
        Assert.Equal(NesPrgPlacementPhase.Hot, frame.Phase);
        Assert.True(
            frame.PhysicalBanks.Count > 1,
            "The real frame phase must exercise multi-bank Hot placement.");
        Assert.Null(placement.HotPhasePhysicalBank);
        Assert.Equal(frame.Bytes, placement.HotPhaseBytes);
        Assert.DoesNotContain(
            NesCapacityReportProjection.Create(build).Resources,
            resource => resource.Name.StartsWith(
                NesCapacityReportProjection.HotPhaseBankPrefix,
                StringComparison.Ordinal));

        var expectedBanks = frame.PhysicalBanks.ToHashSet();
        var allowedBanks = frame.PhysicalBanks
            .Concat(build.Report.SharedUserBodies.SelectMany(body => body.PhysicalBanks))
            .ToHashSet();
        var heroXAddress = Assert.Single(
            build.Report.UserVariables,
            variable => variable.Name == "hero.motion.x" || variable.Name == "game.hero.motion.x").Address;
        var first = ObserveMusicBanking(build.Rom, expectedBanks, allowedBanks, heroXAddress);
        var second = ObserveMusicBanking(build.Rom, expectedBanks, allowedBanks, heroXAddress);

        Assert.Equal(first, second);
        Assert.Equal(
            new MusicBankingVerdict(
                VisitedEveryFrameBank: true,
                VBlankAdvanced: true,
                InputResponded: true,
                ApuAdvanced: true,
                HasSingleReset: true,
                R6StayedSynchronized: true,
                R7StayedPinnedAndSynchronized: true,
                PpuWritesStayedSafe: true,
                OamWritesStayedSafe: true),
            first);
    }

    private static bool HasStartedRendering(NesTestCpu cpu) =>
        cpu.RenderingEnabled && cpu.VBlankWaitCompletions > 0;

    private static void RunUntilRendering(NesTestCpu cpu)
    {
        for (var frame = 1; frame <= 300 && !HasStartedRendering(cpu); frame++)
        {
            cpu.RunFrames(frame);
        }

        Assert.True(HasStartedRendering(cpu), "Frost Arena did not enable rendering and reach VBlank.");
    }

    private static MusicBankingVerdict ObserveMusicBanking(
        byte[] rom,
        IReadOnlySet<int> expectedBanks,
        IReadOnlySet<int> allowedBanks,
        ushort heroXAddress)
    {
        const byte ExpectedGameplayR7Bank = 1;
        var cpu = new NesTestCpu(rom);
        RunUntilRendering(cpu);

        var visitedBanks = new HashSet<int>();
        var r6Diverged = false;
        var r7Diverged = false;
        var waitsBefore = cpu.VBlankWaitCompletions;
        var apuWritesBefore = cpu.ApuWrites.Count;
        var ppuWritesBefore = cpu.PpuWrites.Count;
        var oamWritesBefore = cpu.OamWrites.Count;
        var heroXBefore = RamWord(cpu, heroXAddress);
        cpu.Held.UnionWith(["left", "b"]);
        cpu.OnStep = step =>
        {
            if (step.ProgramCounter is not (>= 0x8000 and <= 0x9FFF))
            {
                return;
            }

            visitedBanks.Add(cpu.CurrentR6Bank);
            r6Diverged |= cpu.CurrentR6Bank != cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow);
            r7Diverged |=
                cpu.CurrentR7Bank != ExpectedGameplayR7Bank ||
                cpu.CurrentR7Bank != cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow);
        };

        RunAdditionalFrames(cpu, 120);
        cpu.OnStep = null;

        return new MusicBankingVerdict(
            expectedBanks.IsSubsetOf(visitedBanks) && visitedBanks.IsSubsetOf(allowedBanks),
            cpu.VBlankWaitCompletions > waitsBefore,
            RamWord(cpu, heroXAddress) != heroXBefore,
            cpu.ApuWrites.Count > apuWritesBefore,
            cpu.ResetCount == 1,
            !r6Diverged,
            !r7Diverged,
            !cpu.PpuWrites.Skip(ppuWritesBefore).Any(cpu.IsUnsafe),
            !cpu.OamWrites.Skip(oamWritesBefore).Any(cpu.IsUnsafe));
    }

    private static void RunAdditionalFrames(NesTestCpu cpu, int frames) =>
        cpu.RunFrames(cpu.PhysicalFrames + frames);

    private sealed record MusicBankingVerdict(
        bool VisitedEveryFrameBank,
        bool VBlankAdvanced,
        bool InputResponded,
        bool ApuAdvanced,
        bool HasSingleReset,
        bool R6StayedSynchronized,
        bool R7StayedPinnedAndSynchronized,
        bool PpuWritesStayedSafe,
        bool OamWritesStayedSafe);

    private static ushort RamWord(NesTestCpu cpu, ushort address) =>
        (ushort)(cpu.Ram(address) | (cpu.Ram((ushort)(address + 1)) << 8));
}
