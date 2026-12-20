namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// Guards the banking safety invariant that an interrupt handler must stay fixed-resident and
/// bank-neutral.
/// <para>
/// On MMC3 PRG mode 0 the CPU windows <c>$8000-$9FFF</c> (register R6) and <c>$A000-$BFFF</c>
/// (register R7) are switchable; only <c>$C000-$FFFF</c> is fixed. An NMI can arrive at any
/// instruction boundary, including in the middle of <c>mmc3_select_r6</c> between its
/// <c>STA $8000</c> latch write and its <c>STA $8001</c> bank write. If the handler executed from,
/// read through, or wrote to the switchable window, or left the bank selection or the CPU
/// registers different from how it found them, the interrupted mainline would resume against a
/// mapper and register state it never chose. MMC3 bank registers are write-only, so nothing can
/// detect or repair that after the fact.
/// </para>
/// <para>
/// The measurement is behavioral rather than structural on purpose: the emitted handler body is
/// what has to hold the property, and it is the thing a future change would grow. Adding a music
/// tick, a streaming commit, or an OAM DMA to the NMI - all natural next features, and all of them
/// reachable code that already calls <c>mmc3_select_r6</c> - would break this silently today.
/// <see cref="Mutated_nmi_handler_is_reported_as_bank_hostile"/> is the negative control that keeps
/// this suite from being a test that cannot fail.
/// </para>
/// </summary>
[LongRunning]
public sealed class NesInterruptBankNeutralityTests(ITestOutputHelper output)
{
    private const int ObservedFrames = 60;

    /// <summary>First CPU address of the MMC3 switchable PRG window (R6 at <c>$8000-$9FFF</c>).</summary>
    private const ushort SwitchableWindowStart = 0x8000;

    /// <summary>
    /// First CPU address of the MMC3 fixed PRG region, which
    /// <c>NesCartridgeLayout.FixedRuntimeCpuBaseAddress</c> pins for every board size.
    /// </summary>
    private const ushort FixedWindowStart = 0xC000;

    /// <summary>
    /// In MMC3 PRG mode 1, only <c>$E000-$FFFF</c> remains fixed because R6 moves to
    /// <c>$C000-$DFFF</c>.
    /// </summary>
    private const ushort PrgMode1FixedWindowStart = 0xE000;

    /// <summary>
    /// Every NES-capable sample and versioned fixture. Each one is linked once and then observed
    /// under every held input, because linking dominates the cost and the simulation does not.
    /// </summary>
    public static TheoryData<string, string> SamplesAndFixtures()
    {
        var data = new TheoryData<string, string>();
        foreach (var sample in NesSampleProjectBuilds.NesSamplesAndFixtures())
        {
            data.Add(sample.Id, sample.RelativePath);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SamplesAndFixtures))]
    public void Nes_interrupt_handlers_stay_fixed_resident_and_bank_neutral(string id, string relativePath)
    {
        var rom = NesSampleProjectBuilds.Build(relativePath).Rom;
        if (!UsesSwitchablePrg(rom))
        {
            // Mapper 0 maps all 32 KiB fixed, so there is no switchable window to be neutral about.
            return;
        }

        foreach (var held in NesVideoSafeObserver.HeldInputs)
        {
            var cpu = new NesTestCpu(rom);
            cpu.Held.UnionWith(held);
            cpu.RunFrames(ObservedFrames);

            AssertNmiObservationsBankNeutral(id, held, cpu.NmiObservations);
        }
    }

    /// <summary>
    /// Keeps the theory above from passing vacuously. The worst case for this invariant is an NMI
    /// taken while the mainline is executing out of a switched R6 bank, and this asserts that the
    /// banked canary actually produces that case under every held input rather than always being
    /// interrupted inside the fixed frame-wait loop.
    /// </summary>
    [Fact]
    public void Banked_canary_takes_nmis_while_the_mainline_runs_from_a_switched_bank()
    {
        var rom = NesSampleProjectBuilds
            .Build("samples/phase-banked-frame/phase-banked-frame.retrosharp.json")
            .Rom;
        Assert.True(UsesSwitchablePrg(rom), "phase-banked-frame must link onto a banked board.");

        foreach (var held in NesVideoSafeObserver.HeldInputs)
        {
            var cpu = new NesTestCpu(rom);
            cpu.Held.UnionWith(held);
            cpu.RunFrames(ObservedFrames);

            var interruptedInSwitchableWindow = cpu.NmiObservations
                .Count(observation => observation.InterruptedProgramCounter
                    is >= SwitchableWindowStart and < FixedWindowStart);
            Assert.True(
                interruptedInSwitchableWindow > 0,
                $"[{string.Join(' ', held)}] took {cpu.NmiObservations.Count} NMI(s) but none " +
                "interrupted mainline code in the switchable PRG window, so the observation says " +
                "nothing about bank neutrality.");
        }
    }

    /// <summary>
    /// Negative control. A handler that dirties the MMC3 bank-select latch, touches the switchable
    /// window and clobbers X replaces the real one in a linked ROM: written in the fixed bank's
    /// padding, with the NMI vector pointed at it, so it fits whatever the real one's size. Every
    /// signal the guard relies on has to report it. The switchable-window access counter is the same signal
    /// that a handler body placed outside <c>$C000-$FFFF</c> would trip through its own instruction
    /// fetches, so proving it fires on a data access proves the residence half too.
    /// </summary>
    [Fact]
    public void Mutated_nmi_handler_is_reported_as_bank_hostile()
    {
        var rom = NesSampleProjectBuilds
            .Build("samples/phase-banked-frame/phase-banked-frame.retrosharp.json")
            .Rom;
        var prgLength = rom[4] * 16 * 1_024;

        // Still signals the frame so the mainline keeps running, but leaves the bank-select latch
        // armed for a different register, writes through the switchable window and clobbers X.
        // The latch must not be 6: gameplay leaves it there after every mmc3_select_r6, so a
        // control that re-selects 6 would be invisible - which is itself part of the hazard, since
        // a handler that re-arms the latch while the mainline sits between its STA $8000 and
        // STA $8001 redirects that mainline's bank write to another register.
        byte[] mutant =
        [
            0x48,                                                       // PHA
            0xA2, 0xFF,                                                 // LDX #$FF
            0xA9, 0x07,                                                 // LDA #7
            0x8D, 0x00, 0x80,                                           // STA $8000
            0xA9, 0x01,                                                 // LDA #1
            0x8D,
            unchecked((byte)NesRuntimeMemoryLayout.Interrupts.FramePending),
            (byte)(NesRuntimeMemoryLayout.Interrupts.FramePending >> 8),
            0x68,                                                       // PLA
            0x40,                                                       // RTI
        ];
        // The middle of the fixed bank's longest run of zeros is padding that nothing reads.
        var fixedRegion = rom.AsSpan(16 + prgLength - 16 * 1_024, 16 * 1_024);
        var (paddingStart, paddingLength) = LongestZeroRun(fixedRegion);
        Assert.True(paddingLength >= 4 * mutant.Length, $"the fixed bank holds no padding for the {mutant.Length}-byte control handler.");
        var handler = paddingStart + (paddingLength - mutant.Length) / 2;
        mutant.CopyTo(fixedRegion[handler..]);
        rom[16 + prgLength - 6] = (byte)(FixedWindowStart + handler);
        rom[16 + prgLength - 5] = (byte)((FixedWindowStart + handler) >> 8);

        var cpu = new NesTestCpu(rom);
        cpu.Held.Add("right");
        try
        {
            cpu.RunFrames(ObservedFrames);
        }
        catch (InvalidOperationException)
        {
            // A bank-hostile handler is expected to destabilise the run; the recorded NMIs are the
            // evidence, and they are collected before anything downstream can fail.
        }

        Assert.NotEmpty(cpu.NmiObservations);
        var first = cpu.NmiObservations[0];
        Assert.NotEqual(first.MapperBefore, first.MapperAfter);
        Assert.True(first.SwitchableWindowAccesses > 0, first.ToString());
        Assert.True(IsBankHostile(first), first.ToString());
        Assert.Contains(
            cpu.NmiObservations,
            observation => observation.RegistersBefore != observation.RegistersAfter);
    }

    [Fact]
    public void Prg_mode_one_nmi_handler_below_e000_is_reported_as_bank_hostile()
    {
        var rom = CreatePrgModeOneNmiBelowE000Rom();
        var cpu = new NesTestCpu(rom);

        cpu.RunFrames(1);

        Assert.NotEmpty(cpu.NmiObservations);
        var exception = Record.Exception(() => AssertNmiObservationsBankNeutral(
            "mmc3-prg-mode1-control",
            ["none"],
            cpu.NmiObservations));

        Assert.NotNull(exception);
        output.WriteLine("captured guard failure:");
        output.WriteLine(exception.Message);
        Assert.Contains("handler below $E000 while MMC3 PRG mode 1 maps $C000-$DFFF through R6", exception.Message);
    }

    private static bool IsBankHostile(NesNmiObservation observation) =>
        BankHostilityReasons(observation).Length != 0;

    private static void AssertNmiObservationsBankNeutral(
        string id,
        IEnumerable<string> held,
        IReadOnlyList<NesNmiObservation> observations)
    {
        var hostile = observations
            .Select(observation => (Observation: observation, Reasons: BankHostilityReasons(observation)))
            .Where(hostility => hostility.Reasons.Length != 0)
            .ToArray();
        Assert.True(
            hostile.Length == 0,
            $"{id} [{string.Join(' ', held)}] took {observations.Count} NMI(s); " +
            $"{hostile.Length} were not fixed-resident and bank-neutral:" +
            Environment.NewLine +
            string.Join(
                Environment.NewLine,
                hostile.Take(4).Select(hostility =>
                    $"  {string.Join("; ", hostility.Reasons)}: {hostility.Observation}")));
    }

    private static string[] BankHostilityReasons(NesNmiObservation observation)
    {
        var reasons = new List<string>();
        if (observation.MapperBefore != observation.MapperAfter)
        {
            reasons.Add("mapper state changed");
        }

        if (observation.RegistersBefore != observation.RegistersAfter)
        {
            reasons.Add("CPU registers changed");
        }

        if (observation.SwitchableWindowAccesses > 0)
        {
            reasons.Add("accessed switchable PRG window");
        }

        if (observation.LowestHandlerAddress < FixedWindowStart)
        {
            reasons.Add("handler executed below $C000");
        }

        if ((observation.MapperBefore.PrgBankMode1 || observation.MapperAfter.PrgBankMode1) &&
            observation.LowestHandlerAddress < PrgMode1FixedWindowStart)
        {
            reasons.Add("handler below $E000 while MMC3 PRG mode 1 maps $C000-$DFFF through R6");
        }

        return [.. reasons];
    }

    private static byte[] CreatePrgModeOneNmiBelowE000Rom()
    {
        var rom = NesMmc3TestRomBuilder.Create();
        NesMmc3TestRomBuilder.WritePrg(
            rom,
            7,
            0xE000,
            [
                0xA9, 0x46,             // LDA #$40 | 6
                0x8D, 0x00, 0x80,       // STA $8000
                0xA9, 0x03,             // LDA #3
                0x8D, 0x01, 0x80,       // STA $8001
                0xA9, 0x80,             // LDA #$80
                0x8D, 0x00, 0x20,       // STA $2000
                0x4C, 0x0F, 0xE0,       // JMP $E00F
            ]);
        NesMmc3TestRomBuilder.WritePrg(rom, 3, 0xD000, [0x40]);
        NesMmc3TestRomBuilder.WriteVector(rom, 0xFFFA, 0xD000);
        return rom;
    }

    private static bool UsesSwitchablePrg(byte[] rom) => ((rom[6] >> 4) | (rom[7] & 0xF0)) != 0;

    private static (int Start, int Length) LongestZeroRun(ReadOnlySpan<byte> bytes)
    {
        var longest = (Start: 0, Length: 0);
        var start = 0;
        for (var index = 0; index <= bytes.Length; index++)
        {
            if (index < bytes.Length && bytes[index] == 0)
            {
                continue;
            }

            if (index - start > longest.Length)
            {
                longest = (start, index - start);
            }

            start = index + 1;
        }

        return longest;
    }
}
