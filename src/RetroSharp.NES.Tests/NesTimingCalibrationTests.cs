namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// What a linked path costs, on <see cref="NesTestCpu"/> and on an emulator written by others
/// (<see cref="AprNesMachine"/>), instruction by instruction and against the 6502's documented cycles. Each case is a
/// pair the linker placed that differs in one thing: the way a branch goes, the page its target or its data is on, the
/// bank its target is in. The last pair is an optimization that loses: a shorter routine that costs more, because its
/// loop then spans two banks. A path runs from its <c>start</c> label to its <c>end</c> label, with the picture and the
/// interrupts off, so nothing in it waits for video.
/// </summary>
public sealed class NesTimingCalibrationTests(ITestOutputHelper output)
{
    private const int BankBytes = 0x2000;
    private const int PrgBanks = 8;
    private const ushort FixedBase = 0xC000;
    private const ushort FixedTrailer = 0xFF80;

    private const int LoopPasses = 5;
    private const byte Nop = 0xEA;

    [Fact]
    public void A_branch_costs_one_cycle_more_taken_than_not_taken()
    {
        var notTaken = Measure("branch not taken", builder => Branch(builder, taken: false));
        var taken = Measure("branch taken", builder => Branch(builder, taken: true));

        Assert.Equal((2 + 2 + 2, 0, 0), (notTaken.Cycles, notTaken.BranchesTaken, notTaken.PagesCrossed));
        Assert.Equal((2 + 3, 1, 0), (taken.Cycles, taken.BranchesTaken, taken.PagesCrossed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_taken_branch_costs_one_cycle_more_across_a_page(bool backward)
    {
        var within = Measure($"backward {backward}, one page", builder => TakenBranch(builder, backward, padding: 0x40));
        var across = Measure($"backward {backward}, two pages", builder => TakenBranch(builder, backward, padding: 0xF1));

        Assert.Equal((3, 1, 0), (within.Cycles, within.BranchesTaken, within.PagesCrossed));
        Assert.Equal((4, 1, 1), (across.Cycles, across.BranchesTaken, across.PagesCrossed));
    }

    [Fact]
    public void A_branch_out_of_reach_costs_the_jump_the_linker_adds()
    {
        var near = Measure("target in reach", builder => FarBranch(builder, distance: 100));
        var far = Measure("target out of reach", builder => FarBranch(builder, distance: 200));

        Assert.Equal(3, near.Cycles);
        Assert.Equal(2 + 3, far.Cycles); // the opposite branch, not taken, and a jump
        Assert.Equal((0, 3), (near.GlueBytes, far.GlueBytes));
    }

    [Fact]
    public void An_indexed_read_costs_one_cycle_more_across_a_page()
    {
        var within = Measure("read in one page", builder => IndexedRead(builder, index: 0x0F));
        var across = Measure("read across a page", builder => IndexedRead(builder, index: 0x10));

        Assert.Equal((2 + 4, 0), (within.Cycles, within.DataPagesCrossed));
        Assert.Equal((2 + 5, 1), (across.Cycles, across.DataPagesCrossed));
    }

    [Fact]
    public void A_jump_to_another_bank_costs_its_veneer()
    {
        var near = Measure("jump in one bank", builder => Jump(builder, padding: 100));
        var far = Measure("jump to another bank", builder => Jump(builder, padding: BankBytes - 100));

        Assert.Equal((3, 0, 0), (near.Cycles, near.BankSwitches, near.BridgeCycles));
        Assert.Equal((near.Cycles + far.BridgeCycles, 1), (far.Cycles, far.BankSwitches));
        Assert.True(far.BridgeCycles > 0, far.ToString());
    }

    // The shorter routine is smaller and does less work, and the linked program is slower: the first part of its loop now
    // fits at the end of a bank, so every pass crosses to the next bank and back. The original crosses once, into its loop.
    [Fact]
    public void A_shorter_routine_costs_more_when_its_new_place_adds_bank_switches()
    {
        var original = Measure("original routine", builder => Loop(builder, headBytes: 40));
        var shorter = Measure("shorter routine", builder => Loop(builder, headBytes: 24));

        Assert.Equal((1, (2 * LoopPasses) - 1), (original.BankSwitches, shorter.BankSwitches));
        Assert.Equal(original.UsefulBytes - 16, shorter.UsefulBytes);
        Assert.Equal(original.WorkCycles - (LoopPasses * 16 * 2), shorter.WorkCycles);
        Assert.True(shorter.Cycles > original.Cycles, $"{shorter}\n{original}");

        // What the report gives the routine is its code and the jumps the linker put in it, not the room left at the end
        // of the bank nor the veneers (the Z80 family's report does count them: #122).
        Assert.True(original.PaddingBytes > 0, original.ToString());
        Assert.Equal(original.UsefulBytes + original.GlueBytes, original.ReportedBytes);
        Assert.Equal(shorter.UsefulBytes + shorter.GlueBytes, shorter.ReportedBytes);
    }

    private static void Branch(PrgBuilder builder, bool taken)
    {
        builder.Label("start");
        builder.LoadAImmediate(taken ? 1 : 0);
        builder.BranchRelative(0xD0, "end"); // BNE
        builder.Emit(0xEA); // what the branch skips
        builder.Label("end");
    }

    // A program's code starts a page, so "padding" sets the page of the branch and of its target, 14 bytes away.
    private static void TakenBranch(PrgBuilder builder, bool backward, int padding)
    {
        builder.Emit(0x18); // CLC
        Pad(builder, padding);
        if (backward)
        {
            builder.JumpAbsolute("start");
            builder.Label("end");
            builder.JumpAbsolute("halt");
            Pad(builder, 9);
        }

        builder.Label("start");
        builder.BranchRelative(0x90, "end"); // BCC
        Pad(builder, 14);
        if (!backward)
        {
            builder.Label("end");
        }
    }

    private static void FarBranch(PrgBuilder builder, int distance)
    {
        builder.Emit(0x18); // CLC
        builder.Label("start");
        builder.BranchRelative(0x90, "end"); // BCC
        Pad(builder, distance);
        builder.Label("end");
    }

    private static void IndexedRead(PrgBuilder builder, int index)
    {
        builder.Label("start");
        builder.LoadXImmediate(index);
        builder.Emit(0xBD, 0xF0, 0x02); // LDA $02F0,X
        builder.Label("end");
    }

    private static void Jump(PrgBuilder builder, int padding)
    {
        builder.Label("start");
        builder.JumpAbsolute("end");
        Pad(builder, padding);
        Pad(builder, 100);
        builder.Label("end");
    }

    private static void Loop(PrgBuilder builder, int headBytes)
    {
        builder.Label("start");
        builder.LoadXImmediate(LoopPasses);
        Pad(builder, 8138);
        builder.Label("loop");
        Pad(builder, headBytes);
        Pad(builder, 40);
        builder.Emit(0xCA); // DEX
        builder.BranchRelative(0xD0, "loop"); // BNE
        builder.Label("end");
    }

    // NOPs, which the linker keeps in one bank.
    private static void Pad(PrgBuilder builder, int bytes) => builder.Emit(Enumerable.Repeat(Nop, bytes).ToArray());

    private PathCost Measure(string name, Action<PrgBuilder> emit)
    {
        var builder = PrgBuilder.CreateSectioned(FixedBase);
        NesFixedRuntimeEmitter.EmitMmc3BankHelpers(builder);
        var helpersEnd = builder.CurrentAddress;
        builder.Label("reset");
        builder.Emit(0x78, 0xD8, 0xA2, 0xFF, 0x9A);                         // SEI, CLD, LDX #$FF, TXS
        builder.Emit(0xA9, 0x40, 0x8D, 0x17, 0x40, 0xA9, 0x00);             // LDA #$40, STA $4017, LDA #0
        builder.Emit(0x8D, 0x00, 0x20, 0x8D, 0x01, 0x20, 0x8D, 0x00, 0xE0); // STA $2000, STA $2001, STA $E000
        builder.JumpAbsolute("program");
        var payloadEnd = checked((ushort)builder.CurrentAddress);
        int usefulBytes;
        using (builder.EnterPlacementUnit("program:path", NesPrgResidence.ProgramR6))
        {
            builder.EnterCopy("Path");
            builder.Label("program");
            emit(builder);
            builder.Label("halt");
            builder.JumpAbsolute("halt");
            builder.LeaveCopy("Path");
            usefulBytes = builder.EmittedByteCursor;
        }

        builder.PadToAddress(FixedTrailer);
        var linked = NesPrgLinker.Link(
            builder,
            new NesPrgLinkLayout(
                (PrgBanks - 2) * BankBytes,
                FixedTrailer,
                payloadEnd,
                [.. Enumerable.Range(0, 2).Select(bank => new NesPrgSectionLayout(bank, bank * BankBytes, BankBytes, NesPrgSectionKind.PayloadR6))],
                NesFixedRuntimeEmitter.Mmc3SelectR6Label));
        var rom = NesMmc3TestRomBuilder.Create(PrgBanks);
        linked.FixedBytes.CopyTo(rom.AsSpan(16 + ((PrgBanks - 2) * BankBytes)));
        foreach (var segment in linked.ProgramSegments)
        {
            segment.Bytes.CopyTo(rom.AsSpan(16 + segment.PhysicalOffset));
        }

        foreach (ushort vector in (ushort[])[0xFFFA, 0xFFFC, 0xFFFE])
        {
            NesMmc3TestRomBuilder.WriteVector(rom, vector, linked.Symbols["reset"].CpuAddress);
        }

        var ours = Path(OnTestCpu(rom), linked);
        var theirs = Path(OnAprNes(rom), linked);
        Assert.Equal(theirs, ours);

        var veneers = linked.CodeOwners.Where(run => run.Owner == BuildReportOwners.BankVeneers).ToArray();
        bool IsBridge(PathStep step) => step.Address < FixedBase
            ? step.Address - 0x8000 < veneers.Where(run => run.Bank == step.Bank).Sum(run => run.Length)
            : step.Address < helpersEnd;
        byte Code(PathStep step, int offset) => step.Address < FixedBase
            ? rom[16 + (step.Bank * BankBytes) + step.Address - 0x8000 + offset]
            : linked.FixedBytes[step.Address - FixedBase + offset];
        byte Opcode(PathStep step) => Code(step, 0);
        var steps = ours.Zip([.. ours.Skip(1).Select(step => step.Address), linked.Symbols["end"].CpuAddress], (step, next) => (Step: step, Next: next)).ToArray();
        var taken = steps.Where(at => (Opcode(at.Step) & 0x1F) == 0x10 && at.Next != at.Step.Address + 2).ToArray();
        // LDA abs,X, with the X that the LDX # before it loaded.
        var reads = ours.Zip(ours.Skip(1), (load, read) => (Read: read, X: Code(load, 1))).Where(at => Opcode(at.Read) == 0xBD).ToArray();
        var unit = Assert.Single(linked.PlacementUnits);
        var cost = new PathCost(
            ours.Sum(step => step.Cycles),
            ours.Where(IsBridge).Sum(step => step.Cycles),
            steps.Where(at => Opcode(at.Step) == 0x4C && !IsBridge(at.Step)).Sum(at => at.Step.Cycles),
            taken.Length,
            taken.Count(at => ((at.Step.Address + 2) & 0xFF00) != (at.Next & 0xFF00)),
            reads.Count(at => Code(at.Read, 1) + at.X > 0xFF),
            ours.Zip(ours.Skip(1), (step, next) => step.Bank != next.Bank).Count(changed => changed),
            usefulBytes,
            unit.Size - usefulBytes,
            veneers.Sum(run => run.Length),
            linked.ProgramSegments.SkipLast(1).Sum(segment => BankBytes - segment.Bytes.Length),
            Assert.Single(linked.Functions.Functions, function => function.Function == "Path").OwnBytes);
        output.WriteLine($"{name}: {cost}");
        foreach (var at in steps.Where(at => Opcode(at.Step) != Nop).DistinctBy(at => (at.Step, at.Next)))
        {
            var bytes = at.Next - at.Step.Address;
            output.WriteLine($"  {at.Step.Bank}:${at.Step.Address:X4} {Opcode(at.Step):X2}{(IsBridge(at.Step) ? " bridge" : "")}, {at.Step.Cycles} cycles, next ${at.Next:X4} ({bytes:+0;-0;0})");
        }

        foreach (var at in reads)
        {
            output.WriteLine($"  ${at.Read.Address:X4} reads ${(Code(at.Read, 1) | Code(at.Read, 2) << 8) + at.X:X4}");
        }

        return cost;
    }

    private static PathStep[] Path(IEnumerable<PathStep> run, NesPrgLinkResult linked)
    {
        bool At(PathStep step, string label) =>
            step.Address == linked.Symbols[label].CpuAddress && step.Bank == linked.Symbols[label].PhysicalBank;
        return [.. run.Take(20_000).SkipWhile(step => !At(step, "start")).TakeWhile(step => !At(step, "end"))];
    }

    private static IEnumerable<PathStep> OnTestCpu(byte[] rom)
    {
        var cpu = new NesTestCpu(rom);
        NesCpuStep instruction = default;
        cpu.OnStep = step => instruction = step;
        while (true)
        {
            var bank = cpu.CurrentR6Bank;
            var start = cpu.Cycles;
            cpu.StepInstruction();
            yield return new PathStep(instruction.ProgramCounter, bank, cpu.Cycles - start);
        }
    }

    private static IEnumerable<PathStep> OnAprNes(byte[] rom)
    {
        using var nes = new AprNesMachine(rom);
        byte register = 0;
        byte bank = 0;
        nes.OnWrite = (address, value) =>
        {
            if (address == 0x8000)
            {
                register = (byte)(value & 7);
            }
            else if (address == 0x8001 && register == 6)
            {
                bank = value;
            }
        };
        while (true)
        {
            var mapped = bank;
            var step = nes.Step();
            yield return new PathStep(step.ProgramCounter, mapped, step.End - step.Start);
        }
    }

    private readonly record struct PathStep(ushort Address, byte Bank, long Cycles);

    /// <summary>
    /// A path's cycles, those of them in veneers and the bank helper (the bridge) and in jumps outside them (the program's
    /// and the linker's), what it executed, and the program's bytes: emitted, added to the routine by the linker (the
    /// glue), in veneers, left empty before a bank cut, and as the build report gives them to the routine.
    /// </summary>
    private sealed record PathCost(
        long Cycles,
        long BridgeCycles,
        long JumpCycles,
        int BranchesTaken,
        int PagesCrossed,
        int DataPagesCrossed,
        int BankSwitches,
        int UsefulBytes,
        int GlueBytes,
        int VeneerBytes,
        int PaddingBytes,
        int ReportedBytes)
    {
        internal long WorkCycles => Cycles - BridgeCycles - JumpCycles;
    }
}
