namespace RetroSharp.FrameBudget;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Testing;

/// <summary>
/// The Game Boy, on <see cref="GameBoyTestCpu"/> with the LY register driven by cycles. Its runtime
/// waits for a frame by polling LY until it reaches the vertical blank (line 144). A ROM is measured
/// with its build report, whose marks the machine is given: it decides from them where each frame wait
/// ends (<see cref="GameBoyTestCpu.VBlankWaitCompletions"/>), and the polls it names
/// (<see cref="GameBoyTestCpu.FrameWaitPollMark"/>) are the frame signal's reads. Other reads of LY, such
/// as a step's wait out of a vertical blank its work ran into, are work. A packed commit's entry into
/// the vertical blank it finds, without polling, that ends a wait ends a step as a wait that found its
/// frame begun. Cycles are T-cycles. The machine drops a VRAM write
/// while the LCD draws the picture, as the hardware does, and stops on code that runs in another ROM
/// bank than the program selected; a VRAM write it dropped and an OAM write before line 144 with
/// the LCD on are unsafe video writes. LCDC's enable bit, read after each instruction, is the display's state.
/// </summary>
internal sealed class GameBoyFrameTarget : FrameTarget
{
    private const ushort Lcdc = 0xFF40;
    private const byte LcdEnable = 0x80;
    private const byte SpritesEnable = 0x02;
    private const byte SpritePalette1 = 0x10;
    private const int LinesPerFrame = 154;

    internal override string Id => "gb";

    internal override string Unit => "t-cycles";

    internal override double FrameCycles => GameBoyTestCpu.DmgCyclesPerFrame;

    internal override double LineCycles => 456;

    internal override int VBlankLine => 144;

    /// <summary>
    /// A hash of what the player sees (<see cref="PictureHash"/>), from the machine's VRAM, OAM and I/O registers by
    /// address and the registers each line of the last frame drawn started with: the tiles and maps, the sprites on
    /// screen, whether the display is on, each line's LCDC and scroll, the window position, the background palette
    /// and each sprite palette that a sprite on screen selects. A sprite palette no visible sprite selects shows
    /// nothing, so an SDK palette cycle that no sprite on screen uses leaves the picture as it was. The lines' LCDC and
    /// scroll are those the frame drew with, not the live ones: a game that splits its scroll and restores the top
    /// band's in its vertical blank handler shows the same picture whether the handler ran before the frame wait
    /// ended or after (#4664). Before the display has drawn a whole frame, <paramref name="shownLines"/> is null.
    /// </summary>
    internal static ulong Picture(
        Func<ushort, byte> vram,
        Func<ushort, byte> oam,
        Func<ushort, byte> io,
        IReadOnlyList<GameBoyTestCpu.LineRegisters>? shownLines)
    {
        var hash = new PictureHash();
        for (var address = 0x8000; address < 0xA000; address++)
        {
            hash.Add(vram((ushort)address));
        }

        // A sprite whose Y is 0 or 160 or more, or whose X is 0 or 168 or more, is not on any pixel the LCD
        // draws, whatever its other bytes hold. One off the sides still takes one of the ten sprites of its
        // lines, which the hash leaves out: it tells the pictures apart only past ten sprites on a line.
        var spritesOn = shownLines?.Any(line => (line.Lcdc & SpritesEnable) != 0) ?? false;
        var selected = new bool[2];
        for (var sprite = 0; sprite < 40; sprite++)
        {
            var address = (ushort)(0xFE00 + (sprite * 4));
            var hidden = oam(address) is 0 or >= 160 || oam((ushort)(address + 1)) is 0 or >= 168;
            for (var offset = 0; offset < 4; offset++)
            {
                hash.Add(hidden ? (byte)0xFF : oam((ushort)(address + offset)));
            }

            if (spritesOn && !hidden)
            {
                selected[(oam((ushort)(address + 3)) & SpritePalette1) != 0 ? 1 : 0] = true;
            }
        }

        // Whether the display is on now, each line's LCDC and scroll as the frame drew it, the background palette and
        // the window position; not LY or STAT.
        hash.Add((byte)(io(Lcdc) & LcdEnable));
        foreach (var line in shownLines ?? [])
        {
            hash.Add([line.Lcdc, line.ScrollY, line.ScrollX]);
        }

        foreach (var register in (ushort[])[0xFF47, 0xFF4A, 0xFF4B])
        {
            hash.Add(io(register));
        }

        // OBP0 and OBP1, each while a sprite on screen selects it.
        for (var palette = 0; palette < 2; palette++)
        {
            hash.Add(selected[palette] ? io((ushort)(0xFF48 + palette)) : (byte)0);
        }

        return hash.Value;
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

    internal override ushort? WindowStart(ushort address) => address switch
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
                "A Game Boy ROM is measured with its build report, whose code owners and marks name the LY reads of its frame waits: pass the build report the compiler wrote for it (--build-report).");
        }

        if (!owners.Marks.Any(mark => mark.Kind == GameBoyTestCpu.FrameWaitPollMark))
        {
            throw new InvalidDataException(
                $"The build report marks no LY read of a frame wait ({GameBoyTestCpu.FrameWaitPollMark}): build the ROM with a compiler that marks them.");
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
        // A poll's value says whether the machine ended a frame wait on it, and the machine says which poll starts a run.
        var detector = new FramePollDetector(recorder, (_, read) => read.Value != 0, LineAt, owners);
        GameBoyCpuStep? last = null;
        var lastInHandler = false;
        var lastWaits = 0;
        var lastWaitCycle = 0L;
        var framePolls = 0L;
        var frameWaitRuns = 0L;
        var frameWaits = 0L;
        cpu.OnStep = step =>
        {
            if (last is { } instruction)
            {
                var bank = instruction.ProgramCounter is >= 0x4000 and < 0x8000 ? instruction.RomBank : (int?)null;
                var ended = cpu.VBlankWaitCompletions != frameWaits;
                FramePoll? poll = cpu.FrameWaitPolls != framePolls ? new FramePoll(0, ended ? 1 : 0, cpu.FrameWaitRuns != frameWaitRuns) : null;
                if (ended && poll is null)
                {
                    detector.FrameEntered(instruction.Cycle);
                }

                framePolls = cpu.FrameWaitPolls;
                frameWaitRuns = cpu.FrameWaitRuns;
                frameWaits = cpu.VBlankWaitCompletions;

                recorder.Display((cpu.IoRegister(Lcdc) & LcdEnable) != 0);
                detector.Instruction(instruction.Cycle, step.Cycle, instruction.ProgramCounter, bank, poll, mainLine: !lastInHandler);
            }

            last = step;
            lastInHandler = cpu.InInterruptHandler;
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
