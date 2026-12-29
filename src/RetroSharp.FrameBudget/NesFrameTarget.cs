namespace RetroSharp.FrameBudget;

using System.Text.Json;
using RetroSharp.NES;
using RetroSharp.NES.Testing;

/// <summary>
/// The NES, on <see cref="NesTestCpu"/>. Its runtime waits for a frame in one of two ways: it polls the
/// RAM byte <c>FramePending</c> that its NMI handler sets, or, in a program without that handler, it
/// polls PPUSTATUS ($2002) for the vertical-blank flag. A wait on <c>FramePending</c> ends on the read
/// that finds it set (the runtime clears it before it polls, so a late step waits for the next NMI
/// too); a wait on PPUSTATUS ends on a read with the flag set after one without it. Once the program
/// reads <c>FramePending</c>, PPUSTATUS reads are latch resets, not waits. The address comes from the
/// build's runtime ABI sidecar when one is given, so a build with another layout is measured by its
/// own. The NMI handler and the IRQ handler, such as the MMC3 split above a HUD, are interrupt code,
/// not the main line, so a split that comes during a wait does not break it. Cycles are CPU cycles.
/// Unsafe video writes are those <see cref="NesTestCpu.IsUnsafe(NesPpuWrite)"/> names; the reset at
/// power-on is not a reset. PPUMASK's rendering bits, read after each instruction, are the display's state:
/// a scene load keeps waiting for frames with rendering off, so each of its steps ran with the display off.
/// </summary>
internal sealed class NesFrameTarget(string? runtimeAbiPath) : FrameTarget
{
    private const int FramePendingChannel = 0;
    private const int PpuStatusChannel = 1;

    internal override string Id => "nes";

    internal override string Unit => "cpu-cycles";

    internal override double FrameCycles => 341.0 * 262 / 3;

    internal override double LineCycles => 341.0 / 3;

    internal override int VBlankLine => 241;

    /// <summary>Optional observer invoked at each completed step with the live CPU state (tests only).</summary>
    internal Action<NesTestCpu, RecordedStep>? StepObserver { get; init; }

    internal override int? WindowStart(int address) => address switch
    {
        < 0x8000 => null,
        _ => (ushort)(address & 0xE000),
    };

    internal override FrameBudgetSafety Run(byte[] rom, StepRecorder recorder, CodeOwners? owners)
    {
        var framePending = FramePendingAddress();
        var cpu = new NesTestCpu(rom) { TracedRamReadBytes = new HashSet<ushort> { framePending } };
        cpu.TracedRamBytes.Add(framePending);
        var detector = new FramePollDetector(
            recorder,
            (previous, read) => read.Channel == FramePendingChannel
                ? read.Value != 0
                : previous is { } last && (last.Value & 0x80) == 0 && (read.Value & 0x80) != 0,
            cycle => cpu.PpuTiming(cycle).Scanline,
            owners);
        // The frame as the PPU finished it: the NMI handler changes video memory for the next one before the wait ends.
        byte[] shown = [];
        cpu.OnVBlank = () => shown = cpu.ScreenColors();
        recorder.SetPicture(() => PictureHash.Of(shown));
        recorder.SetHold(held =>
        {
            cpu.Held.Clear();
            cpu.Held.UnionWith(held);
        });
        recorder.SetVBlanks(() => cpu.VBlanks);
        if (StepObserver is { } observer)
        {
            recorder.SetStepObserver(step => observer(cpu, step));
        }

        NesCpuStep? last = null;
        int? lastBank = null;
        var lastInInterrupt = false;
        var framePendingReads = 0;
        var framePendingWrites = 0;
        var statusReads = 0;
        var vblankFlagsRead = 0L;
        var usesFramePending = false;
        byte minStackPointer = 0xFF;
        cpu.OnStep = step =>
        {
            if (step.StackPointer < minStackPointer)
            {
                minStackPointer = step.StackPointer;
            }

            if (last is { } instruction)
            {
                FramePoll? poll = null;
                var reads = cpu.RamByteReads;
                var acknowledged = cpu.RamByteWrites.Count != framePendingWrites;
                framePendingWrites = cpu.RamByteWrites.Count;
                if (reads.Count != framePendingReads)
                {
                    // A decrement reads the flag and writes it back: it acknowledges the frame, it does not poll.
                    poll = acknowledged ? null : new FramePoll(FramePendingChannel, reads[^1].Value);
                    framePendingReads = reads.Count;
                    usesFramePending = true;
                }
                else if (cpu.PpuStatusReadCycles.Count != statusReads && !usesFramePending)
                {
                    poll = new FramePoll(PpuStatusChannel, cpu.VBlankWaitCompletions != vblankFlagsRead ? 0x80 : 0);
                }

                statusReads = cpu.PpuStatusReadCycles.Count;
                vblankFlagsRead = cpu.VBlankWaitCompletions;
                recorder.Display(cpu.RenderingEnabled);
                detector.Instruction(instruction.Cycle, step.Cycle, instruction.ProgramCounter, lastBank, poll, mainLine: !lastInInterrupt);
            }

            last = step;
            lastBank = cpu.PrgBankAt(step.ProgramCounter);
            lastInInterrupt = cpu.InNmi || cpu.InIrqHandler;
        };

        var lastWaits = 0;
        var lastWaitCycle = 0L;
        while (!recorder.Done)
        {
            cpu.StepInstruction();
            if (cpu.StackPointer < minStackPointer)
            {
                minStackPointer = cpu.StackPointer;
            }

            if (recorder.WaitsSeen != lastWaits)
            {
                lastWaits = recorder.WaitsSeen;
                lastWaitCycle = cpu.Cycles;
            }
            else if (cpu.Cycles - lastWaitCycle > FramesWithoutWait * FrameCycles)
            {
                throw NoFrameWait(recorder, $"FramePending at ${framePending:X4} or PPUSTATUS polls");
            }
        }

        string Line(long cycle) => $"on scanline {cpu.PpuTiming(cycle, true).Scanline}";
        var stackLowWaterAddress = minStackPointer == 0xFF
            ? (ushort)0x0200
            : checked((ushort)(0x0100 + minStackPointer + 1));
        return FrameBudgetSafety.Of(
            cpu.ResetCount - 1,
            cpu.PpuWrites
                .Where(cpu.IsUnsafe)
                .Select(write => (write.Cycle, $"PPU ${write.Register:X4} {Line(write.Cycle)}"))
                .Concat(cpu.OamWrites
                    .Where(cpu.IsUnsafe)
                    .Select(write => (write.Cycle, $"OAM ${write.Address:X2} {Line(write.Cycle)}")))
                .OrderBy(write => write.Cycle)
                .Select(write => write.Item2),
            stackLowWaterAddress);
    }

    internal ushort FramePendingAddress()
    {
        if (runtimeAbiPath is not null && File.Exists(runtimeAbiPath))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(runtimeAbiPath));
            if (document.RootElement.TryGetProperty("addresses", out var addresses))
            {
                foreach (var address in addresses.EnumerateArray())
                {
                    if (address.TryGetProperty("name", out var name) && name.GetString() == "FramePending"
                        && address.TryGetProperty("address", out var value))
                    {
                        return value.GetUInt16();
                    }
                }
            }
        }

        return NesRuntimeMemoryLayout.Interrupts.FramePending;
    }
}
