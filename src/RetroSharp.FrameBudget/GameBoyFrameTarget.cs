namespace RetroSharp.FrameBudget;

using RetroSharp.AI.Host;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Testing;

/// <summary>
/// The Game Boy, with LY driven by cycles. Capture the picture and apply the next input at the
/// accepting LY read or direct admission, before publication changes OAM and VRAM. Publication
/// is work of the new step. The machine counts the completed wait on return from publication. Cycles are T-cycles. The machine drops a VRAM write
/// while the LCD draws the picture, as the hardware does, and stops on code that runs in another ROM
/// bank than the program selected; a VRAM write it dropped and an OAM write before line 144 with
/// the LCD on are unsafe video writes. LCDC's enable bit, read after each instruction, is the display's state.
/// </summary>
internal sealed class GameBoyFrameTarget : FrameTarget
{
    private const ushort Lcdc = 0xFF40;
    private const byte LcdEnable = 0x80;
    private const int LinesPerFrame = 154;

    internal override string Id => "gb";

    internal override string Unit => "t-cycles";

    internal override double FrameCycles => GameBoyTestCpu.DmgCyclesPerFrame;

    internal override double LineCycles => 456;

    internal override int VBlankLine => 144;

    /// <summary>
    /// The picture the player sees (<see cref="PictureHash"/>): the pixels <see cref="GameBoyScreen"/> composes from the
    /// machine's VRAM, OAM and I/O registers by address and the registers each line of the last frame drawn started
    /// with. The lines' LCDC and scroll are those the frame drew with, not the live ones: a game that splits its scroll
    /// and restores the top band's in its vertical blank handler shows the same picture whether the handler ran before
    /// the frame wait ended or after (#4664). Before the display has drawn a whole frame,
    /// <paramref name="shownLines"/> is null and the screen is blank, as it is while the display is off.
    /// </summary>
    internal static ulong Picture(
        Func<ushort, byte> vram,
        Func<ushort, byte> oam,
        Func<ushort, byte> io,
        IReadOnlyList<GameBoyTestCpu.LineRegisters>? shownLines)
    {
        static byte[] Bytes(Func<ushort, byte> read, ushort start, int count) =>
            [.. Enumerable.Range(start, count).Select(address => read((ushort)address))];

        return PictureHash.Of(shownLines is null
            ? new byte[GameBoyScreen.Width * GameBoyScreen.Height]
            : GameBoyScreen.Compose(
                Bytes(io, Lcdc, 12),
                Bytes(oam, 0xFE00, 160),
                Bytes(vram, 0x8000, 0x2000),
                line => (shownLines[line].Lcdc, shownLines[line].ScrollX, shownLines[line].ScrollY)));
    }

    /// <summary>
    /// Cycles each step spends on top of the program's own work, as a heavier game's update would
    /// spend them (tests only): its steps then run late and overrun their frame whatever the
    /// program's code costs. Zero, the tool's own setting, measures the program alone.
    /// </summary>
    /// <remarks>
    /// The cycles pass just before the first instruction the step runs on a visible line (LY below
    /// 144), never inside the vertical blank: work the step does in the vertical blank keeps the
    /// timing it had, and an instruction that would have run on a visible line still runs on one,
    /// only later. They can fall between a scanline check the program made on the last vertical
    /// blank line and the instruction after it, but that instruction would already have run on
    /// line 0, where the LCD draws.
    /// </remarks>
    internal long ExtraStepCycles { get; init; }

    /// <summary>Optional observer invoked at each completed step with the live CPU state (tests only).</summary>
    internal Action<GameBoyTestCpu, RecordedStep>? StepObserver { get; init; }

    internal override int? WindowStart(int address) => address switch
    {
        < 0x4000 => 0x0000,
        < 0x8000 => 0x4000,
        _ => null,
    };

    private const int CartridgeTypeAddress = 0x147;
    private const byte RomOnly = 0x00;

    internal override bool NeedsOwners => true;

    internal override FrameBudgetSafety Run(byte[] rom, StepRecorder recorder, CodeOwners? owners)
    {
        if (owners is null)
        {
            throw new InvalidDataException(
                "A Game Boy ROM is measured with its build report, whose marks identify frame waits: pass the build report the compiler wrote for it (--build-report).");
        }

        if (!owners.Marks.Any(mark => mark.Kind is GameBoyTestCpu.FrameVBlankPollMark or GameBoyTestCpu.CommitAdmittedMark) ||
            !owners.Marks.Any(mark => mark.Kind == GameBoyTestCpu.FrameWaitEndMark))
        {
            throw new InvalidDataException(
                "The build report lacks frame wait marks. Rebuild the ROM and its report together.");
        }

        var cpu = new GameBoyTestCpu(rom)
        {
            CycleAccurateLy = true,
            Marks = owners.Marks,
            EnforceVblankVramWrites = true,
            // A 32 KiB cartridge without a mapper (header type 0) has no banks to keep coherent: its
            // 0x4000 window always shows the second 16 KiB, which the runtime never selects.
            EnforceProgramBankCoherence = rom.Length > CartridgeTypeAddress && rom[CartridgeTypeAddress] != RomOnly,
        };
        var detector = new FramePollDetector(recorder, (_, read) => read.Value != 0, LineAt, owners, marked: true);
        GameBoyCpuStep? last = null;
        var lastWaits = 0;
        var lastWaitCycle = 0L;
        cpu.OnStep = step =>
        {
            if (last is { } instruction)
            {
                var bank = instruction.ProgramCounter is >= 0x4000 and < 0x8000 ? instruction.RomBank : (int?)null;
                FramePoll? poll = cpu.LastFrameSignal switch
                {
                    GameBoyTestCpu.FrameSignal.Poll => new FramePoll(0, 0),
                    GameBoyTestCpu.FrameSignal.Ready => new FramePoll(0, 1),
                    _ => null,
                };
                if (cpu.LastFrameSignal == GameBoyTestCpu.FrameSignal.Admitted)
                {
                    detector.FrameEntered(instruction.Cycle);
                }

                recorder.Display((cpu.IoRegister(Lcdc) & LcdEnable) != 0);
                detector.Instruction(instruction.Cycle, step.Cycle, instruction.ProgramCounter, bank, poll, mainLine: true);
            }

            last = step;
        };
        recorder.SetPicture(() => Picture(cpu.Vram, cpu.Oam, cpu.IoRegister, cpu.ShownLines));
        recorder.SetHold(held =>
        {
            // The pad's buttons carry the logical names.
            cpu.Held.Clear();
            cpu.Held.UnionWith(held);
        });
        recorder.SetVBlanks(() => VBlanksBegun(cpu.Cycles));
        recorder.SetMemory(address => cpu.Wram((ushort)address), (address, value) => cpu.SetWram((ushort)address, (byte)value));
        if (StepObserver is { } observer)
        {
            recorder.SetStepObserver(step => observer(cpu, step));
        }

        var extraPending = false;
        while (!recorder.Done)
        {
            if (extraPending && LineAt(cpu.Cycles) < VBlankLine)
            {
                cpu.Idle(ExtraStepCycles);
                extraPending = false;
            }

            cpu.StepInstruction();
            if (recorder.WaitsSeen != lastWaits)
            {
                // A frame wait has just ended: the next step starts here.
                lastWaits = recorder.WaitsSeen;
                lastWaitCycle = cpu.Cycles;
                extraPending = ExtraStepCycles > 0;
            }
            else if (cpu.Cycles - lastWaitCycle > FramesWithoutWait * GameBoyTestCpu.DmgCyclesPerFrame)
            {
                throw NoFrameWait(recorder, "LY polls");
            }
        }

        var stackStart = GameBoyRuntimeMemoryLayout.StackLimit;
        var stackEnd = GameBoyRuntimeMemoryLayout.InitialStackPointer;
        if (cpu.LoadedStackPointers.Any(loaded => loaded != stackEnd) || cpu.LowestStackPointer < stackStart)
        {
            var loaded = string.Join(", ", cpu.LoadedStackPointers.Select(sp => $"${sp:X4}"));
            throw new InvalidOperationException(
                $"The Game Boy program's stack left its reserved range ${stackStart:X4}-${stackEnd - 1:X4}: it loaded SP {loaded} and reached {stackEnd - cpu.LowestStackPointer} bytes below ${stackEnd:X4}.");
        }

        return FrameBudgetSafety.Of(
            cpu.ResetCount,
            cpu.VramWrites
                .Where(write => write.Unsafe)
                .Select(write => (write.Cycles, $"VRAM ${write.Address:X4} on line {write.Ly}"))
                .Concat(cpu.OamWrites
                    .Where(write => write.Unsafe)
                    .Select(write => (write.Cycles, $"OAM ${write.Address:X4} on line {write.Ly}")))
                .OrderBy(write => write.Cycles)
                .Select(write => write.Item2));
    }

    private static int LineAt(long cycle) => (int)(cycle / 456 % LinesPerFrame);

    /// <summary>
    /// The vertical blanks begun by a cycle since power-on: LY counts lines from the cycles, as <see cref="LineAt"/>
    /// reads it, and a vertical blank begins at each line 144.
    /// </summary>
    internal static long VBlanksBegun(long cycle) => (cycle + ((LinesPerFrame - 144) * 456)) / GameBoyTestCpu.DmgCyclesPerFrame;
}
