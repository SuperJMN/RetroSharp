namespace RetroSharp.GameBoy.Testing;

using System.Collections.Generic;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

public readonly record struct GameBoyOamDmaTransfer(
    byte SourcePage,
    long StartCycle,
    long EndCycle,
    byte[] WramSnapshot,
    byte[] IoSnapshot,
    byte[] SourceSnapshot);

/// <summary>
/// The ROM stopped the machine: it ran an opcode the SM83 lacks, broke an OAM DMA's rules, left the program bank its
/// shadows name, or never reached a frame's end. A tool that runs any ROM catches this type, and only this one.
/// </summary>
public sealed class GameBoyFaultException(string message) : Exception(message);

public readonly record struct GameBoyProgramBankIncoherence(
    ushort ProgramCounter,
    byte VisibleBank,
    byte ActualVisibleBank,
    byte ProgramCurrentBank,
    long Cycle);

/// <summary>
/// Minimal Sharp SM83 (Game Boy CPU) interpreter used to execute the real ROMs the
/// Game Boy target emits and observe their runtime behavior. It deliberately models only
/// what the generated code needs: the opcode subset produced by <c>GbBuilder</c>, MBC1 ROM
/// bank switching, a driven <c>LY</c> register so <c>video.WaitVBlank()</c> busy-waits can
/// terminate, and capture of APU register writes. Any opcode the compiler did not emit throws,
/// so the harness can never silently mis-execute a program.
/// </summary>
public sealed class GameBoyTestCpu
{
    public const long DmgCyclesPerFrame = 70_224;

    private const int BankSize = 0x4000;
    private const byte FlagZ = 0x80;
    private const byte FlagN = 0x40;
    private const byte FlagH = 0x20;
    private const byte FlagC = 0x10;

    private readonly byte[] rom;
    private readonly byte[] vram = new byte[0x2000];
    private readonly byte[] cartridgeRam = new byte[0x2000];
    private readonly List<(int Place, int Value)> cartridgeRamWrites = [];
    private bool cartridgeRamOpen;
    private readonly byte[] wram = new byte[0x2000];
    private readonly byte[] oam = new byte[0xA0];
    private readonly byte[] io = new byte[0x80];
    private readonly byte[] hram = new byte[0x7F];

    private readonly List<(ushort Register, byte Value)> apuWrites = [];
    private readonly List<IoWrite> ioWrites = [];
    private readonly List<OamWrite> oamWrites = [];
    private readonly List<VramWrite> vramWrites = [];
    private readonly List<RomBankWrite> romBankWrites = [];
    private readonly List<GameBoyProgramBankIncoherence> programBankIncoherences = [];
    private readonly List<long> audioUpdateCycles = [];
    private readonly List<AudioUpdateTrace> audioUpdateTrace = [];
    private readonly List<long> sourceWaitCycles = [];
    private readonly List<WramWordWrite> wramWordWrites = [];
    private readonly List<WramByteWrite> wramByteWrites = [];
    private readonly Queue<FarReadInjection> farReadInjections = [];
    private readonly List<FarReadResult> injectedFarReadResults = [];

    private byte a, b, c, d, e, h, l, f;
    private ushort sp, pc, instructionPc;
    private int romBank = 1;
    private long instructions;
    private long cycles;

    // The frame waits (#4665): the marked points of the program, the last LY read of the current run of a frame wait's
    // polls, the main-line instructions run since its last poll, and the cycle and count of the frame waits ended.
    private HashSet<(ushort Address, int? Bank)>? framePolls;
    private HashSet<(ushort Address, int? Bank)> commitEntries = [];
    private byte? runPoll;
    private int sincePoll;
    private long lastWaitEnd;
    private long frameWaits;
    private long? oamDmaEndCycle;

    // The interrupts (#3704): the master enable, the enable register at $FFFF, and the scanline the clock last
    // reached, whose start raises the vertical blank's and the LYC match's requests in IF ($FF0F).
    private bool interruptsEnabled;
    private int interruptDepth;
    private byte interruptEnable;
    private long lineClock;

    // The registers each visible line of the frame being drawn started with, whether the LCD has been on since that
    // frame's line 0, and the lines and sprite table of the last frame drawn whole: null when the LCD came on during it,
    // which the display does not show.
    private readonly LineRegisters[] drawnLines = new LineRegisters[144];
    private bool drawingWhole;
    private LineRegisters[]? shownLines;
    private byte[]? shownOam;

    /// <summary>The background registers a screen line starts with: LCDC, SCX and SCY.</summary>
    public readonly record struct LineRegisters(byte Lcdc, byte ScrollX, byte ScrollY);

    // Opt-in instrumentation for timing investigations. Defaults preserve existing behavior:
    // CycleAccurateLy off => LY driven by instruction count; empty Held => no buttons pressed.
    public bool CycleAccurateLy { get; set; }

    /// <summary>
    /// LY reads 0 while LCDC bit 7 is clear, as on the DMG. Opt-in: the machine starts with LCDC 0
    /// rather than the boot ROM's $91, and keeps LY on the cycle clock when the LCD comes back on.
    /// </summary>
    public bool LyReadsZeroWhileLcdOff { get; set; }
    public bool EnforceVblankVramWrites { get; set; }
    public bool EnforceProgramBankCoherence { get; set; }
    public bool CaptureWramSnapshots { get; set; }
    public readonly HashSet<string> Held = [];
    /// <summary>
    /// Where the audio library keeps whether the music plays, which each audio update reads once: every read of it
    /// counts in <see cref="AudioUpdateCalls"/>. Null, for a program without audio, counts none.
    /// </summary>
    public ushort? AudioUpdateAddress { get; init; }
    public long AudioUpdateCalls;
    public IReadOnlyList<long> AudioUpdateCycles => audioUpdateCycles;
    public IReadOnlyList<AudioUpdateTrace> AudioUpdateTrace => audioUpdateTrace;
    public long Cycles => cycles;

    /// <summary>The kind of the build report's mark on each LY read of a frame wait.</summary>
    public const string FrameWaitPollMark = GameBoyRomBuilder.FrameWaitPollMark;

    /// <summary>The kind of the build report's mark where a packed commit enters the vertical blank it found, without polling LY.</summary>
    public const string CommitAdmittedMark = GameBoyRomBuilder.CommitAdmittedMark;

    // A run of a frame wait's polls: marked LY reads at most this many main-line instructions apart.
    private const int MaximumPollGap = 3;

    /// <summary>
    /// The build report's marks of the program (<see cref="GameBoyRomBuildReport.CodeMarks"/>, or the <c>marks</c> of the
    /// report the CLI writes, <see cref="BuildReportProjection.ReadMarks"/>): where its frame waits read LY and where a
    /// packed commit enters a vertical blank. A mark names an address and, in the switchable window, the bank there; one
    /// without a bank names its address in any bank, as a cartridge without banks reports its second window. The machine
    /// knows its frame waits only from them (<see cref="VBlankWaitCompletions"/>).
    /// </summary>
    public IReadOnlyList<BuildReportMark>? Marks
    {
        get;
        init
        {
            field = value;
            framePolls = value?.Where(mark => mark.Kind == FrameWaitPollMark).Select(mark => (mark.Address, mark.Bank)).ToHashSet();
            commitEntries = value?.Where(mark => mark.Kind == CommitAdmittedMark).Select(mark => (mark.Address, mark.Bank)).ToHashSet() ?? [];
        }
    }

    /// <summary>
    /// The frame waits the program has ended, where the frame budget tool ends its steps. A run of a frame wait's polls
    /// is the LY reads the <see cref="Marks"/> name, at most three main-line instructions apart (an interrupt handler's
    /// instructions do not count); a wait ends on the read of line 144 or later after a read of an earlier line in its run,
    /// which ends the run. A packed commit's entry into a vertical blank also ends one, when its frame (from power-on,
    /// starting at line 0) is later than the frame the last wait ended in. Any other LY read, such as a step's wait out of
    /// a vertical blank, is the program's work; no mark names an instruction of an interrupt handler. It throws for a
    /// machine given no marks.
    /// </summary>
    public long VBlankWaitCompletions => framePolls is null
        ? throw new InvalidOperationException(
            "The machine knows a program's frame waits only from its build report's marks: give it the build's marks (Marks).")
        : frameWaits;

    /// <summary>The LY reads the <see cref="Marks"/> name as a frame wait's polls.</summary>
    public long FrameWaitPolls { get; private set; }

    /// <summary>The runs of a frame wait's polls begun: the polls that start one (<see cref="VBlankWaitCompletions"/>).</summary>
    public long FrameWaitRuns { get; private set; }

    /// <summary>Whether the instruction about to run belongs to an interrupt handler: one was entered and has not returned with RETI.</summary>
    public bool InInterruptHandler => interruptDepth > 0;

    /// <summary>Called before each instruction with its address, the cycle it starts on and the visible ROM bank.</summary>
    public Action<GameBoyCpuStep>? OnStep { get; set; }

    public int ResetCount { get; private set; }

    public byte CurrentRomBank => (byte)romBank;

    public ushort StackPointer => sp;

    /// <summary>The address of the instruction the CPU executes next, unless an interrupt is served first.</summary>
    public ushort ProgramCounter => pc;

    /// <summary>Every value the program loaded into the stack pointer with LD SP,nn.</summary>
    public IReadOnlySet<ushort> LoadedStackPointers => loadedStackPointers;

    private readonly HashSet<ushort> loadedStackPointers = [];

    /// <summary>The lowest the stack pointer has been: the deepest the stack has grown.</summary>
    public ushort LowestStackPointer { get; private set; } = GameBoyRuntimeMemoryLayout.InitialStackPointer;

    public long SourceWaitCompletions { get; private set; }

    public IReadOnlyList<long> SourceWaitCycles => sourceWaitCycles;

    public HashSet<ushort> TracedWramWords { get; } = [];

    public IReadOnlyList<WramWordWrite> WramWordWrites => wramWordWrites;

    public HashSet<ushort> TracedWramBytes { get; } = [];

    public IReadOnlyList<WramByteWrite> WramByteWrites => wramByteWrites;

    public byte Vram(ushort address) => vram[address - 0x8000];

    /// <summary>A byte of work RAM, or of the high RAM ($FF80-$FFFE) where the runtime keeps its hottest bytes (#1478).</summary>
    public byte Wram(ushort address) => address >= 0xFF80 ? hram[address - 0xFF80] : wram[address - 0xC000];

    /// <summary>The address ranges, first and last byte, that <see cref="Wram"/> and <see cref="SetWram"/> reach: work RAM and high RAM.</summary>
    public static IReadOnlyList<(int First, int Last)> WramRanges { get; } = [(0xC000, 0xDFFF), (0xFF80, 0xFFFE)];

    /// <summary>
    /// The shade at a screen pixel of the background layer, sprites aside: the window where LCDC bit 5 turns it on and
    /// WX and WY place it over the pixel, the scrolled background elsewhere. It reads the registers as they are now.
    /// </summary>
    public uint BackgroundShade(int x, int y) =>
        BackgroundShade(x, y, new LineRegisters(IoRegister(0xFF40), IoRegister(0xFF43), IoRegister(0xFF42)));

    /// <summary>
    /// The shade at a screen pixel of the background layer of the last frame the display drew, sprites aside, with the
    /// background's map and scroll as the pixel's line started with them: what a program that changes them at a
    /// scanline shows. Video memory, the window's place and the palette are read as they are now. It needs
    /// <see cref="CycleAccurateLy"/> and a whole frame run.
    /// </summary>
    public uint ShownBackgroundShade(int x, int y) =>
        BackgroundShade(x, y, (shownLines ?? throw new InvalidOperationException(NoWholeFrame))[y]);

    /// <summary>
    /// The tile map, $9800 or $9C00, the background of the last frame drew a screen line from: the one LCDC bit 3 named
    /// as the line started. It needs what <see cref="ShownBackgroundShade"/> does.
    /// </summary>
    public ushort ShownBackgroundMap(int y) =>
        ((shownLines ?? throw new InvalidOperationException(NoWholeFrame))[y].Lcdc & 0x08) != 0 ? (ushort)0x9C00 : (ushort)0x9800;

    /// <summary>
    /// A byte of the sprite table as the last frame drew it: the table as it stood when that frame's last line ended,
    /// before the vertical blank's transfer. It needs what <see cref="ShownBackgroundShade"/> does.
    /// </summary>
    public byte ShownOam(ushort address) =>
        (shownOam ?? throw new InvalidOperationException(NoWholeFrame))[address - 0xFE00];

    private const string NoWholeFrame = "The display showed no whole frame last: it has drawn none yet, or the LCD came on during the last one.";

    /// <summary>
    /// The registers each of the 144 screen lines of the last frame the display drew started with, as
    /// <see cref="ShownBackgroundShade"/> reads them; null until the display has drawn a whole frame, and for a frame
    /// during which the LCD came on, which the display does not show. It needs <see cref="CycleAccurateLy"/>.
    /// </summary>
    public IReadOnlyList<LineRegisters>? ShownLines => shownLines;

    /// <summary>The interrupts the program has enabled: the register at $FFFF.</summary>
    public byte InterruptEnable => interruptEnable;

    /// <summary>
    /// The tile the background layer of the last frame the display drew showed at a screen pixel, sprites aside: the
    /// window's where the pixel's line started with LCDC bit 5 set and WX and WY place it over the pixel, the scrolled
    /// background's elsewhere, as <see cref="ShownBackgroundShade"/> reads them.
    /// </summary>
    public byte ShownTile(int x, int y)
    {
        var (map, mapX, mapY) = BackgroundPlace(x, y, (shownLines ?? throw new InvalidOperationException(NoWholeFrame))[y]);
        return Vram((ushort)(map + mapY / 8 * 32 + mapX / 8));
    }

    /// <summary>Whether the window showed on a screen line of the last frame the display drew: LCDC bit 5 as the line started.</summary>
    public bool ShownWindow(int y) =>
        ((shownLines ?? throw new InvalidOperationException(NoWholeFrame))[y].Lcdc & 0x20) != 0;

    private uint BackgroundShade(int x, int y, LineRegisters line)
    {
        var (map, mapX, mapY) = BackgroundPlace(x, y, line);
        return TileMapShade(line.Lcdc, map, mapX, mapY);
    }

    // The map a pixel of the background layer comes from and its place there: the window's, where LCDC bit 5 turns it
    // on and WX and WY place it over the pixel, else the scrolled background's.
    private (int Map, int X, int Y) BackgroundPlace(int x, int y, LineRegisters line)
    {
        var lcdc = line.Lcdc;
        var windowX = x - (IoRegister(0xFF4B) - 7);
        var windowY = y - IoRegister(0xFF4A);
        return (lcdc & 0x20) != 0 && windowX >= 0 && windowY >= 0
            ? ((lcdc & 0x40) != 0 ? 0x9C00 : 0x9800, windowX, windowY)
            : ((lcdc & 0x08) != 0 ? 0x9C00 : 0x9800, (x + line.ScrollX) & 0xFF, (y + line.ScrollY) & 0xFF);
    }

    private uint TileMapShade(byte lcdc, int map, int mapX, int mapY)
    {
        var tile = Vram((ushort)(map + mapY / 8 * 32 + mapX / 8));
        var data = (lcdc & 0x10) != 0 ? 0x8000 + tile * 16 : 0x9000 + (sbyte)tile * 16;
        var row = data + mapY % 8 * 2;
        var bit = 7 - mapX % 8;
        var index = ((Vram((ushort)(row + 1)) >> bit) & 1) << 1 | ((Vram((ushort)row) >> bit) & 1);
        return (uint)((IoRegister(0xFF47) >> (index * 2)) & 3);
    }

    public byte IoRegister(ushort address)
    {
        if (address is < 0xFF00 or >= 0xFF80)
        {
            throw new ArgumentOutOfRangeException(nameof(address), "Game Boy IO registers live in the 0xFF00-0xFF7F range.");
        }

        return io[address - 0xFF00];
    }

    public byte Oam(ushort address) => oam[address - 0xFE00];

    public IReadOnlyList<OamWrite> OamWrites => oamWrites;

    public IReadOnlyList<IoWrite> IoWrites => ioWrites;

    public bool TraceIoReads { get; set; }

    public List<(ushort Register, long Cycle)> IoReads { get; } = [];

    public List<GameBoyOamDmaTransfer> OamDmaTransfers { get; } = [];

    public IReadOnlyList<VramWrite> VramWrites => vramWrites;

    public IReadOnlyList<RomBankWrite> RomBankWrites => romBankWrites;

    public IReadOnlyList<GameBoyProgramBankIncoherence> ProgramBankIncoherences => programBankIncoherences;

    public IReadOnlyList<FarReadResult> InjectedFarReadResults => injectedFarReadResults;

    /// <param name="battery">
    /// What the cartridge's battery kept while the console was off: the <see cref="Battery"/> of the machine that ran
    /// the cartridge before, which this one powers on with. Without it the RAM starts as zeros.
    /// </param>
    public GameBoyTestCpu(byte[] rom, byte[]? battery = null)
    {
        this.rom = rom;
        battery?.CopyTo(cartridgeRam, 0);
        pc = 0x0100;
        sp = GameBoyRuntimeMemoryLayout.InitialStackPointer;
    }

    public IReadOnlyList<(ushort Register, byte Value)> ApuWrites => apuWrites;

    /// <summary>Whether the cartridge RAM takes reads and writes now: the program opened it and has not closed it.</summary>
    public bool CartridgeRamOpen => cartridgeRamOpen;

    /// <summary>The bytes written to the cartridge RAM while it was open, in order, each by its place from $A000.</summary>
    public IReadOnlyList<(int Place, int Value)> CartridgeRamWrites => cartridgeRamWrites;

    /// <summary>Whether the cartridge's header declares RAM ($0149), which then sits at $A000-$BFFF.</summary>
    public bool HasCartridgeRam => rom[0x0149] != 0;

    /// <summary>
    /// A copy of the cartridge RAM's bytes when the header's cartridge type ($0147) has a battery, which keeps them while
    /// the console is off; null for a cartridge without one. A test hands it to the machine that powers on next.
    /// </summary>
    public byte[]? Battery => rom[0x0147] is 0x03 ? [.. cartridgeRam] : null;

    /// <summary>
    /// Fills work RAM and HRAM with <paramref name="value"/> before the program runs, as a DMG's RAM holds whatever it
    /// powers on with: a test proves with it that the program reads nothing it never wrote.
    /// </summary>
    public void FillRamAtPowerOn(byte value)
    {
        wram.AsSpan().Fill(value);
        hram.AsSpan().Fill(value);
    }

    /// <summary>Executes one instruction.</summary>
    public void StepInstruction() => Step();

    /// <summary>
    /// Lets <paramref name="idleCycles"/> pass before the next instruction, as if the program had
    /// spent them on work of its own: a test makes a program's steps run late with it, whatever its
    /// code costs. The scanlines that pass raise their interrupts before the next instruction.
    /// </summary>
    public void Idle(long idleCycles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(idleCycles);
        cycles += idleCycles;
    }

    public IReadOnlyList<byte> RunUntilIoRegisterWrites(ushort register, int count, long maxInstructions)
    {
        var values = new List<byte>(count);
        var processed = ioWrites.Count;
        var startInstructions = instructions;
        while (values.Count < count)
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"CPU executed {instructions - startInstructions} instructions but only captured {values.Count} of {count} writes to 0x{register:X4}.");
            }

            Step();
            for (; processed < ioWrites.Count; processed++)
            {
                if (ioWrites[processed].Register == register)
                {
                    values.Add(ioWrites[processed].Value);
                }
            }
        }

        return values;
    }

    /// <summary>
    /// Runs until the cycle clock reaches <paramref name="frames"/> DMG frames (70224 cycles each),
    /// or the instruction budget is exhausted. Requires <see cref="CycleAccurateLy"/> for meaningful
    /// frame timing.
    /// </summary>
    public void RunFrames(int frames, long maxInstructions = 2_000_000_000)
    {
        var target = frames * DmgCyclesPerFrame;
        while (cycles < target)
        {
            if (instructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"CPU executed {instructions} instructions but only reached {cycles} of {target} cycles.");
            }

            Step();
        }
    }

    public void RunAdditionalFrames(int frames, long maxInstructions = 2_000_000_000)
    {
        var target = cycles + (frames * DmgCyclesPerFrame);
        var startInstructions = instructions;
        while (cycles < target)
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"CPU executed {instructions - startInstructions} instructions but only reached {cycles} of {target} cycles.");
            }

            Step();
        }
    }

    /// <summary>
    /// Advances to the next absolute DMG frame boundary. Unlike <see cref="RunAdditionalFrames"/>,
    /// repeated calls do not accumulate instruction-level overshoot and therefore model consecutive
    /// rendered frames for cadence assertions.
    /// </summary>
    public void RunPhysicalFrame(long maxInstructions = 50_000_000)
    {
        var target = ((cycles / DmgCyclesPerFrame) + 1) * DmgCyclesPerFrame;
        var startInstructions = instructions;
        while (cycles < target)
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new GameBoyFaultException(
                    $"CPU executed {instructions - startInstructions} instructions but did not reach physical frame boundary {target}.");
            }

            Step();
        }
    }

    public void RunUntilLy(byte expected, long maxInstructions = 50_000_000)
    {
        var startInstructions = instructions;
        while ((byte)((cycles / 456) % 154) != expected)
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"CPU executed {instructions - startInstructions} instructions but LY never reached {expected}.");
            }

            Step();
        }
    }

    private byte ReadJoypad()
    {
        var selection = io[0] & 0x30;
        if (Held.Count == 0) return (byte)(selection | 0xCF);
        var low = 0x0F;
        if ((selection & 0x10) == 0) // bit4=0 selects the d-pad row
        {
            if (Held.Contains("right")) low &= ~0x01;
            if (Held.Contains("left")) low &= ~0x02;
            if (Held.Contains("up")) low &= ~0x04;
            if (Held.Contains("down")) low &= ~0x08;
        }

        if ((selection & 0x20) == 0) // bit5=0 selects the action-button row
        {
            if (Held.Contains("a")) low &= ~0x01;
            if (Held.Contains("b")) low &= ~0x02;
            if (Held.Contains("select")) low &= ~0x04;
            if (Held.Contains("start")) low &= ~0x08;
        }

        return (byte)(selection | 0xC0 | low); // 0=pressed; unused high bits read as 1
    }

    private static int CyclesFor(byte op) => op switch
    {
        0x01 or 0x11 or 0x21 or 0x31 => 12,             // LD rr,nn
        0x36 => 12,                                      // LD (HL),n
        0xE0 or 0xF0 => 12,                             // LDH (n),A / LDH A,(n)
        0xEA or 0xFA => 16,                             // LD (nn),A / LD A,(nn)
        0xC3 or 0xC2 or 0xCA or 0xD2 or 0xDA => 16,     // JP / taken JP cc; Step subtracts 4 when not taken
        0xCD => 24,                                      // CALL nn
        0xC9 or 0xD9 => 16,                              // RET / RETI
        0xC0 or 0xC8 or 0xD0 or 0xD8 => 20,              // taken RET cc; Step subtracts 12 when not taken
        0x34 or 0x35 => 12,                              // INC (HL) / DEC (HL)
        0xC5 or 0xD5 or 0xF5 => 16,                      // PUSH BC / PUSH DE / PUSH AF
        0xC1 or 0xD1 or 0xF1 => 12,                      // POP BC / POP DE / POP AF
        0xE5 => 16,                                      // PUSH HL
        0xE1 => 12,                                      // POP HL
        0xF8 => 12,                                      // LD HL,SP+e
        0x18 or 0x20 or 0x28 or 0x30 or 0x38 => 12,     // JR / taken JR cc; Step subtracts 4 when not taken
        0x16 or 0x26 or 0x2E or 0x06 or 0x0E or 0x1E or 0x3E => 8, // LD r,n
        0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xF6 or 0xEE or 0xFE => 8, // ALU A,n
        0x0B or 0x03 or 0x13 or 0x1B or 0x23 or 0x2B => 8,        // INC/DEC rr
        0x09 or 0x19 or 0x29 => 8,                       // ADD HL,rr
        0x12 or 0x1A or 0x0A or 0x22 or 0x2A or 0x32 or 0x77 or 0x71 or 0x72 or 0x73 or 0x7E => 8, // LD (DE),A / LD A,(rr)/(HL) loads/stores
        0x46 or 0x4E or 0x56 or 0x5E or 0x66 => 8,       // LD r,(HL)
        0x86 or 0x8E or 0x96 or 0xBE => 8,               // ADD/ADC/SUB/CP A,(HL)
        0xA6 or 0xAE or 0xB6 => 8,                       // AND/XOR/OR (HL)
        0xE2 or 0xF2 => 8,                               // LDH (C),A / LDH A,(C)
        0xCB => 8,                                       // CB-prefixed (SWAP/SRL on A)
        _ => 4,                                          // reg-reg LD, ALU r, INC/DEC r, NOP, DI, CPL
    };

    /// <summary>
    /// Runs until <paramref name="count"/> writes to the given APU <paramref name="register"/> have
    /// been captured (ignoring writes to other registers, e.g. those from <c>audio.Init()</c>) or the
    /// instruction budget is exhausted (which fails the test rather than hanging).
    /// </summary>
    public IReadOnlyList<byte> RunUntilRegisterWrites(ushort register, int count, long maxInstructions)
    {
        var values = new List<byte>(count);
        var processed = 0;
        while (values.Count < count)
        {
            if (instructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"CPU executed {instructions} instructions but only captured {values.Count} of {count} writes to 0x{register:X4}.");
            }

            Step();
            for (; processed < apuWrites.Count; processed++)
            {
                if (apuWrites[processed].Register == register)
                {
                    values.Add(apuWrites[processed].Value);
                }
            }
        }

        return values;
    }

    public void SetWram(ushort address, byte value)
    {
        if (address >= 0xFF80)
        {
            hram[address - 0xFF80] = value;
        }
        else
        {
            wram[address - 0xC000] = value;
        }
    }

    /// <summary>Sets an IO register as a test fixture would, with none of the side effects of a CPU write.</summary>
    public void SetIoRegister(ushort address, byte value)
    {
        if (address is < 0xFF00 or >= 0xFF80)
        {
            throw new ArgumentOutOfRangeException(nameof(address), "Game Boy IO registers live in the 0xFF00-0xFF7F range.");
        }

        io[address - 0xFF00] = value;
    }

    public void RunUntilWramEquals(ushort address, byte expected, long maxInstructions = 50_000_000)
    {
        var startInstructions = instructions;
        while (Wram(address) != expected)
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"CPU executed {instructions - startInstructions} instructions but WRAM 0x{address:X4} remained 0x{Wram(address):X2} instead of 0x{expected:X2}.");
            }

            Step();
        }
    }

    public void RunUntilAudioUpdateCalls(long expected, long maxInstructions = 50_000_000)
    {
        var startInstructions = instructions;
        while (AudioUpdateCalls < expected)
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"CPU executed {instructions - startInstructions} instructions but observed {AudioUpdateCalls} audio updates instead of {expected}.");
            }

            Step();
        }
    }

    public void RunUntilSourceWaitCompletions(long expected, long maxInstructions = 50_000_000)
    {
        var startInstructions = instructions;
        while (SourceWaitCompletions < expected)
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"CPU executed {instructions - startInstructions} instructions but observed {SourceWaitCompletions} source waits instead of {expected}.");
            }

            Step();
        }
    }

    public void SetCurrentRomBank(byte bank) => romBank = bank;

    public FarReadResult RunFarReadSubroutine(ushort entry, byte bank, ushort address, long maxInstructions = 10_000)
    {
        var returnAddress = pc;
        var initialSp = sp;
        a = bank;
        SetHl(address);
        PushWord(returnAddress);
        pc = entry;
        var startInstructions = instructions;
        do
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new InvalidOperationException($"Far-read helper at 0x{entry:X4} did not return within {maxInstructions} instructions.");
            }

            Step();
        }
        while (pc != returnAddress || sp != initialSp);

        return new FarReadResult(a, b, (f & FlagZ) != 0, (f & FlagC) != 0);
    }

    public WorldPackLookupResult RunWorldPackCollisionLookup(
        ushort entry,
        ushort hardwareX,
        ushort hardwareY,
        long maxInstructions = 5_000_000)
    {
        var returnAddress = pc;
        var initialSp = sp;
        d = (byte)(hardwareX >> 8);
        e = (byte)hardwareX;
        h = (byte)(hardwareY >> 8);
        l = (byte)hardwareY;
        PushWord(returnAddress);
        pc = entry;
        RunUntilSubroutineReturn(entry, returnAddress, initialSp, maxInstructions);
        return new WorldPackLookupResult(a, (WorldPackRuntimeResult)b);
    }

    public WorldPackRuntimeResult RunWorldPackDecode(
        ushort entry,
        ushort chunkIndex,
        byte slot,
        long maxInstructions = 5_000_000)
    {
        var returnAddress = pc;
        var initialSp = sp;
        SetHl(chunkIndex);
        c = slot;
        PushWord(returnAddress);
        pc = entry;
        RunUntilSubroutineReturn(entry, returnAddress, initialSp, maxInstructions);
        return (WorldPackRuntimeResult)b;
    }

    private void RunUntilSubroutineReturn(ushort entry, ushort returnAddress, ushort initialSp, long maxInstructions)
    {
        var startInstructions = instructions;
        do
        {
            if (instructions - startInstructions >= maxInstructions)
            {
                throw new InvalidOperationException(
                    $"Subroutine at 0x{entry:X4} did not return within {maxInstructions} instructions.");
            }

            Step();
        }
        while (pc != returnAddress || sp != initialSp);
    }

    public void InjectFarReadAfterSelecting(byte selectedBank, ushort entry, byte bank, ushort address)
    {
        farReadInjections.Enqueue(new FarReadInjection(selectedBank, entry, bank, address));
    }

    private ushort Hl => (ushort)((h << 8) | l);
    private ushort De => (ushort)((d << 8) | e);
    private ushort Bc => (ushort)((b << 8) | c);

    private void SetHl(ushort value)
    {
        h = (byte)(value >> 8);
        l = (byte)value;
    }

    // A read of the program: the byte Peek gives, and what reading it does, traced and counted.
    private byte ReadByte(ushort addr)
    {
        if (TraceIoReads && addr is >= 0xFF00 and < 0xFF80)
        {
            IoReads.Add((addr, cycles));
        }

        if (addr == AudioUpdateAddress)
        {
            AudioUpdateCalls++;
            audioUpdateCycles.Add(cycles);
            audioUpdateTrace.Add(new AudioUpdateTrace(cycles, (byte)((cycles / 456) % 154), instructionPc));
        }

        return addr == 0xFF44 ? ReadLy() : Peek(addr);
    }

    /// <summary>
    /// A byte of the CPU bus as the program would read it now, with none of a read's side effects (its trace, the audio
    /// and vertical blank counters): what a debugger, or RetroArch's <c>READ_CORE_MEMORY</c>, reads.
    /// </summary>
    public byte Peek(ushort addr)
    {
        switch (addr)
        {
            case < 0x4000:
                return addr < rom.Length ? rom[addr] : (byte)0;
            case < 0x8000:
                {
                    var index = (romBank * BankSize) + (addr - 0x4000);
                    return index < rom.Length ? rom[index] : (byte)0;
                }
            case < 0xA000:
                return vram[addr - 0x8000];
            case < 0xC000:
                // As on an MBC1: closed RAM, and a cartridge without any, reads open bus.
                return HasCartridgeRam && cartridgeRamOpen ? cartridgeRam[addr - 0xA000] : (byte)0xFF;
            case < 0xE000:
                return wram[addr - 0xC000];
            case < 0xFE00:
                return wram[addr - 0xE000];
            case < 0xFEA0:
                return oam[addr - 0xFE00];
            case < 0xFF00:
                return 0;
            case 0xFF44:
                return Ly;
            case 0xFF41 when CycleAccurateLy:
                return ReadStat();
            case 0xFF00:
                return ReadJoypad();
            case < 0xFF80:
                return io[addr - 0xFF00];
            case < 0xFFFF:
                return hram[addr - 0xFF80];
            default:
                return interruptEnable;
        }
    }

    // STAT under the cycle clock: the enables the program wrote, the LYC match and the mode of the line's dot, 2 for
    // its first 80, 3 for the 172 a line without sprites draws in, 0 for its horizontal blank and 1 in the vertical
    // blank; 0 with the LCD off.
    private byte ReadStat()
    {
        var enables = (byte)(io[0x41] & 0x78);
        if ((io[0x40] & 0x80) == 0)
        {
            return enables;
        }

        var ly = (cycles / 456) % 154;
        var dot = cycles % 456;
        var mode = ly >= 144 ? 1 : dot < 80 ? 2 : dot < 252 ? 3 : 0;
        return (byte)(enables | (ly == io[0x45] ? 0x04 : 0) | mode);
    }

    // The scanlines the clock has reached since the last instruction, with the LCD on: each visible line keeps the
    // registers it starts with, line 144 requests the vertical blank's interrupt and shows the frame drawn, unless the
    // LCD came on after its line 0, and the line LYC names requests STAT's where its LYC source is on.
    private void StartLines()
    {
        var clock = cycles / 456;
        if (!CycleAccurateLy || (io[0x40] & 0x80) == 0)
        {
            lineClock = clock;
            drawingWhole = false;
            return;
        }

        for (var line = Math.Max(lineClock + 1, clock - 153); line <= clock; line++)
        {
            var ly = (int)(line % 154);
            if (ly < 144)
            {
                drawingWhole |= ly == 0;
                drawnLines[ly] = new LineRegisters(io[0x40], io[0x43], io[0x42]);
            }
            else if (ly == 144)
            {
                io[0x0F] |= 0x01;
                shownLines = drawingWhole ? [.. drawnLines] : null;
                shownOam = drawingWhole ? [.. oam] : null;
            }

            if (ly == io[0x45] && (io[0x41] & 0x40) != 0)
            {
                io[0x0F] |= 0x02;
            }
        }

        lineClock = clock;
    }

    // Enters the handler of the first interrupt both requested and enabled, as the CPU does between instructions.
    private void ServeInterrupt()
    {
        var pending = interruptEnable & io[0x0F] & 0x1F;
        if (!interruptsEnabled || pending == 0)
        {
            return;
        }

        var source = System.Numerics.BitOperations.TrailingZeroCount(pending);
        io[0x0F] &= (byte)~(1 << source);
        interruptsEnabled = false;
        interruptDepth++;
        PushWord(pc);
        pc = (ushort)(0x40 + (source * 8));
        cycles += 20;
    }

    private byte Ly => LyReadsZeroWhileLcdOff && (io[0x40] & 0x80) == 0
        ? (byte)0
        : CycleAccurateLy
            ? (byte)((cycles / 456) % 154) // real DMG timing: 456 cycles/scanline, 154 lines
            : (byte)(instructions % 154);  // instruction-driven LY so WaitVBlank loops terminate

    private byte ReadLy()
    {
        var ly = Ly;
        if (framePolls is not null && MarkedAt(framePolls, instructionPc))
        {
            Poll(ly);
        }

        return ly;
    }

    // A frame wait's poll read LY: sincePoll counts this instruction too.
    private void Poll(byte ly)
    {
        FrameWaitPolls++;
        if (sincePoll - 1 > MaximumPollGap)
        {
            runPoll = null;
        }

        sincePoll = 0;
        if (runPoll is null)
        {
            FrameWaitRuns++;
        }

        if (runPoll is < 144 && ly >= 144)
        {
            EndFrameWait(cycles);
            return;
        }

        runPoll = ly;
    }

    // A main-line instruction starts: one at a packed commit's entry into a vertical blank ends a frame wait when its frame
    // is later than the last wait's.
    private void StartMainLineInstruction()
    {
        sincePoll++;
        if (MarkedAt(commitEntries, pc) && cycles / DmgCyclesPerFrame > lastWaitEnd / DmgCyclesPerFrame)
        {
            EndFrameWait(cycles);
        }
    }

    private void EndFrameWait(long cycle)
    {
        frameWaits++;
        lastWaitEnd = cycle;
        runPoll = null;
    }

    // Whether a mark names the instruction at an address, with the bank the switchable window holds.
    private bool MarkedAt(HashSet<(ushort Address, int? Bank)> points, ushort address) =>
        points.Contains((address, null)) || (address is >= 0x4000 and < 0x8000 && points.Contains((address, romBank)));

    private void WriteByte(ushort addr, byte value)
    {
        switch (addr)
        {
            case < 0x2000:
                cartridgeRamOpen = (value & 0x0F) == 0x0A; // MBC1: $0A in the low nibble opens the RAM, anything else closes it
                return;
            case < 0x4000:
                {
                    var bank = value & 0x1F;
                    romBank = bank == 0 ? 1 : bank; // MBC1: bank 0 in the switchable window maps to 1
                    romBankWrites.Add(new RomBankWrite(
                        instructionPc,
                        value,
                        (byte)romBank,
                        Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank),
                        cycles,
                        (byte)((cycles / 456) % 154)));
                    if (farReadInjections.TryPeek(out var injection) && injection.SelectedBank == romBank)
                    {
                        farReadInjections.Dequeue();
                        var registers = (a, b, c, d, e, h, l, f, sp, pc);
                        var result = RunFarReadSubroutine(injection.Entry, injection.Bank, injection.Address);
                        injectedFarReadResults.Add(result);
                        (a, b, c, d, e, h, l, f, sp, pc) = registers;
                    }

                    return;
                }
            case < 0x8000:
                return; // RAM bank / banking mode (unused by the ROMs under test)
            case < 0xA000:
                {
                    var ly = (byte)((cycles / 456) % 154);
                    var lcdEnabled = (io[0x40] & 0x80) != 0;
                    var applied = !EnforceVblankVramWrites || !lcdEnabled || ly is >= 144 and <= 153;
                    vramWrites.Add(new VramWrite(
                        addr,
                        value,
                        cycles,
                        ly,
                        lcdEnabled,
                        applied));
                    if (applied)
                    {
                        vram[addr - 0x8000] = value;
                    }

                    return;
                }
            case < 0xC000:
                if (HasCartridgeRam && cartridgeRamOpen)
                {
                    cartridgeRam[addr - 0xA000] = value;
                    cartridgeRamWrites.Add((addr - 0xA000, value));
                }

                return;
            case < 0xE000:
                wram[addr - 0xC000] = value;
                TraceWramByte(addr, value);
                TraceWramWord(addr);
                return;
            case < 0xFE00:
                var mirroredAddress = checked((ushort)(addr - 0x2000));
                wram[mirroredAddress - 0xC000] = value;
                TraceWramByte(mirroredAddress, value);
                TraceWramWord(mirroredAddress);
                return;
            case < 0xFEA0:
                oam[addr - 0xFE00] = value;
                oamWrites.Add(new OamWrite(
                    addr,
                    value,
                    cycles,
                    (byte)((cycles / 456) % 154),
                    (io[0x40] & 0x80) != 0));
                return;
            case < 0xFF00:
                return;
            case < 0xFF80:
                if (addr == 0xFF46)
                {
                    if (oamDmaEndCycle is { } activeEnd && cycles < activeEnd)
                    {
                        throw new GameBoyFaultException("A second OAM DMA started before the previous 640-cycle transfer completed.");
                    }

                    var source = (ushort)(value << 8);
                    var lcdEnabled = (io[0x40] & 0x80) != 0;
                    oamDmaEndCycle = cycles + 640;
                    var sourceSnapshot = new byte[160];
                    for (var offset = 0; offset < 160; offset++)
                    {
                        sourceSnapshot[offset] = ReadByte(checked((ushort)(source + offset)));
                    }

                    var wramSnapshot = CaptureWramSnapshots ? (byte[])wram.Clone() : [];
                    var ioSnapshot = CaptureWramSnapshots ? (byte[])io.Clone() : [];
                    OamDmaTransfers.Add(new(
                        value,
                        cycles,
                        oamDmaEndCycle.Value,
                        wramSnapshot,
                        ioSnapshot,
                        sourceSnapshot));
                    for (var offset = 0; offset < 160; offset++)
                    {
                        var copied = sourceSnapshot[offset];
                        var copyCycle = cycles + offset * 4L;
                        oam[offset] = copied;
                        oamWrites.Add(new OamWrite(
                            checked((ushort)(0xFE00 + offset)),
                            copied,
                            copyCycle,
                            (byte)((copyCycle / 456) % 154),
                            lcdEnabled));
                    }
                }

                if (addr is >= 0xFF10 and <= 0xFF3F)
                {
                    apuWrites.Add((addr, value));
                }

                ioWrites.Add(new IoWrite(
                    addr,
                    value,
                    cycles,
                    (byte)((cycles / 456) % 154),
                    (io[0x40] & 0x80) != 0));
                io[addr - 0xFF00] = value;
                return;
            case < 0xFFFF:
                hram[addr - 0xFF80] = value;
                TraceWramByte(addr, value);
                TraceWramWord(addr);
                return;
            default:
                interruptEnable = value;
                return;
        }
    }

    private void TraceWramWord(ushort writtenAddress)
    {
        foreach (var lowAddress in TracedWramWords)
        {
            if (writtenAddress != lowAddress && writtenAddress != lowAddress + 1)
            {
                continue;
            }

            var low = Wram(lowAddress);
            var high = Wram((ushort)(lowAddress + 1));
            wramWordWrites.Add(new WramWordWrite(lowAddress, checked((ushort)(low | high << 8)), cycles));
        }
    }

    private void TraceWramByte(ushort writtenAddress, byte value)
    {
        if (TracedWramBytes.Contains(writtenAddress))
        {
            wramByteWrites.Add(new WramByteWrite(writtenAddress, value, cycles));
        }
    }

    private byte NextByte() => ReadByte(pc++);

    private ushort NextWord()
    {
        var low = NextByte();
        var high = NextByte();
        return (ushort)((high << 8) | low);
    }

    private void Step()
    {
        if (oamDmaEndCycle is { } dmaEnd)
        {
            if (cycles >= dmaEnd)
            {
                oamDmaEndCycle = null;
            }
            else if (pc is < 0xFF80 or >= 0xFF8A)
            {
                throw new GameBoyFaultException(
                    $"OAM DMA is active until cycle {dmaEnd}, but instruction fetch left the HRAM routine at 0x{pc:X4} on cycle {cycles}.");
            }
        }

        if (instructions > 0 && pc == 0x0100)
        {
            ResetCount++;
        }

        if (EnforceProgramBankCoherence &&
            pc is >= 0x4000 and < 0x8000 &&
            !IsCompletingRomBankSelection())
        {
            var actualVisibleBank = Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
            var programCurrentBank = Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
            if (romBank != actualVisibleBank || romBank != programCurrentBank)
            {
                var incoherence = new GameBoyProgramBankIncoherence(
                    pc,
                    (byte)romBank,
                    actualVisibleBank,
                    programCurrentBank,
                    cycles);
                programBankIncoherences.Add(incoherence);
                var recentSelections = string.Join(
                    ", ",
                    romBankWrites.TakeLast(4).Select(write =>
                        $"pc=0x{write.ProgramCounter:X4}/requested={write.RequestedBank}/selected={write.SelectedBank}/shadow={write.ShadowBank}/cycle={write.Cycles}"));
                throw new GameBoyFaultException(
                    $"Program bank incoherence at 0x{pc:X4}: visible {romBank}, actual shadow {actualVisibleBank}, program shadow {programCurrentBank}, cycle {cycles}. " +
                    $"Recent selections: {recentSelections}.");
            }
        }

        StartLines();
        ServeInterrupt();
        OnStep?.Invoke(new GameBoyCpuStep(pc, cycles, (byte)romBank));
        if (framePolls is not null && interruptDepth == 0)
        {
            StartMainLineInstruction();
        }

        instructions++;
        instructionPc = pc;
        var opcode = NextByte();
        cycles += CyclesFor(opcode);
        switch (opcode)
        {
            case 0x00: break;                                   // NOP
            case 0x40:                                        // LD B,B; compiler source-tick marker
                SourceWaitCompletions++;
                sourceWaitCycles.Add(cycles);
                break;
            case 0xF3: interruptsEnabled = false; break;        // DI
            case 0xFB: interruptsEnabled = true; break;         // EI
            case 0xD9: pc = PopWord(); interruptsEnabled = true; interruptDepth = Math.Max(0, interruptDepth - 1); break; // RETI
            case 0x01: { var v = NextWord(); b = (byte)(v >> 8); c = (byte)v; break; } // LD BC,nn
            case 0x11: { var v = NextWord(); d = (byte)(v >> 8); e = (byte)v; break; } // LD DE,nn
            case 0x21: SetHl(NextWord()); break;                // LD HL,nn
            case 0x31: sp = NextWord(); loadedStackPointers.Add(sp); LowestStackPointer = Math.Min(LowestStackPointer, sp); break; // LD SP,nn
            case 0x16: d = NextByte(); break;                   // LD D,n
            case 0x26: h = NextByte(); break;                   // LD H,n
            case 0x2E: l = NextByte(); break;                   // LD L,n
            case 0x06: b = NextByte(); break;                   // LD B,n
            case 0x0E: c = NextByte(); break;                   // LD C,n
            case 0x1E: e = NextByte(); break;                   // LD E,n
            case 0x3E: a = NextByte(); break;                   // LD A,n
            case 0x36: WriteByte(Hl, NextByte()); break;        // LD (HL),n
            case 0x0B: { var v = (ushort)(Bc - 1); b = (byte)(v >> 8); c = (byte)v; break; } // DEC BC
            case 0x03: { var v = (ushort)(Bc + 1); b = (byte)(v >> 8); c = (byte)v; break; } // INC BC
            case 0x13: { var v = (ushort)(De + 1); d = (byte)(v >> 8); e = (byte)v; break; } // INC DE
            case 0x1B: { var v = (ushort)(De - 1); d = (byte)(v >> 8); e = (byte)v; break; } // DEC DE
            case 0x23: SetHl((ushort)(Hl + 1)); break;          // INC HL
            case 0x2B: SetHl((ushort)(Hl - 1)); break;          // DEC HL
            case 0x09: AddHl(Bc); break;                        // ADD HL,BC
            case 0x19: AddHl(De); break;                        // ADD HL,DE
            case 0x29: AddHl(Hl); break;                        // ADD HL,HL
            case 0x1A: a = ReadByte(De); break;                 // LD A,(DE)
            case 0x12: WriteByte(De, a); break;                 // LD (DE),A
            case 0x0A: a = ReadByte(Bc); break;                 // LD A,(BC)
            case 0x22: WriteByte(Hl, a); SetHl((ushort)(Hl + 1)); break; // LD (HL+),A
            case 0x2A: a = ReadByte(Hl); SetHl((ushort)(Hl + 1)); break; // LD A,(HL+)
            case 0x32: WriteByte(Hl, a); SetHl((ushort)(Hl - 1)); break; // LD (HL-),A
            case 0x77: WriteByte(Hl, a); break;                 // LD (HL),A
            case 0x71: WriteByte(Hl, c); break;                 // LD (HL),C
            case 0x72: WriteByte(Hl, d); break;                 // LD (HL),D
            case 0x73: WriteByte(Hl, e); break;                 // LD (HL),E
            case 0x7E: a = ReadByte(Hl); break;                 // LD A,(HL)
            case 0x46: b = ReadByte(Hl); break;                 // LD B,(HL)
            case 0x4E: c = ReadByte(Hl); break;                 // LD C,(HL)
            case 0x54: d = h; break;                            // LD D,H
            case 0x50: d = b; break;                            // LD D,B
            case 0x56: d = ReadByte(Hl); break;                 // LD D,(HL)
            case 0x5E: e = ReadByte(Hl); break;                 // LD E,(HL)
            case 0x66: h = ReadByte(Hl); break;                 // LD H,(HL)
            case 0x5D: e = l; break;                            // LD E,L
            case 0x58: e = b; break;                            // LD E,B
            case 0x59: e = c; break;                            // LD E,C
            case 0x47: b = a; break;                            // LD B,A
            case 0x43: b = e; break;                            // LD B,E
            case 0x44: b = h; break;                            // LD B,H
            case 0x4D: c = l; break;                            // LD C,L
            case 0x4F: c = a; break;                            // LD C,A
            case 0x57: d = a; break;                            // LD D,A
            case 0x5F: e = a; break;                            // LD E,A
            case 0x67: h = a; break;                            // LD H,A
            case 0x6F: l = a; break;                            // LD L,A
            case 0x60: h = b; break;                            // LD H,B
            case 0x69: l = c; break;                            // LD L,C
            case 0x6B: l = e; break;                            // LD L,E
            case 0x6A: l = d; break;                            // LD L,D
            case 0x62: h = d; break;                            // LD H,D
            case 0x78: a = b; break;                            // LD A,B
            case 0x79: a = c; break;                            // LD A,C
            case 0x7A: a = d; break;                            // LD A,D
            case 0x7B: a = e; break;                            // LD A,E
            case 0x7C: a = h; break;                            // LD A,H
            case 0x7D: a = l; break;                            // LD A,L
            case 0x80: a = Add(a, b); break;                    // ADD A,B
            case 0x81: a = Add(a, c); break;                    // ADD A,C
            case 0x82: a = Add(a, d); break;                    // ADD A,D
            case 0x83: a = Add(a, e); break;                    // ADD A,E
            case 0x87: a = Add(a, a); break;                    // ADD A,A
            case 0x86: a = Add(a, ReadByte(Hl)); break;         // ADD A,(HL)
            case 0x85: a = Add(a, l); break;                    // ADD A,L
            case 0x8C: a = Add(a, h, CarryIn()); break;         // ADC A,H
            case 0xC6: a = Add(a, NextByte()); break;           // ADD A,n
            case 0x88: a = Add(a, b, CarryIn()); break;         // ADC A,B
            case 0x8E: a = Add(a, ReadByte(Hl), CarryIn()); break; // ADC A,(HL)
            case 0xCE: a = Add(a, NextByte(), CarryIn()); break; // ADC A,n
            case 0x90: a = Sub(a, b); break;                    // SUB B
            case 0x91: a = Sub(a, c); break;                    // SUB C
            case 0x95: a = Sub(a, l); break;                    // SUB L
            case 0x96: a = Sub(a, ReadByte(Hl)); break;         // SUB (HL)
            case 0x9C: a = Sub(a, h, CarryIn()); break;         // SBC A,H
            case 0xD6: a = Sub(a, NextByte()); break;           // SUB n
            case 0x98: a = Sub(a, b, CarryIn()); break;         // SBC A,B
            case 0xDE: a = Sub(a, NextByte(), CarryIn()); break; // SBC A,n
            case 0x05: b = Dec(b); break;                       // DEC B
            case 0x0D: c = Dec(c); break;                       // DEC C
            case 0x15: d = Dec(d); break;                       // DEC D
            case 0x1D: e = Dec(e); break;                       // DEC E
            case 0x25: h = Dec(h); break;                       // DEC H
            case 0x2D: l = Dec(l); break;                       // DEC L
            case 0x3D: a = Dec(a); break;                       // DEC A
            case 0x04: b = Inc(b); break;                       // INC B
            case 0x0C: c = Inc(c); break;                       // INC C
            case 0x14: d = Inc(d); break;                       // INC D
            case 0x1C: e = Inc(e); break;                       // INC E
            case 0x24: h = Inc(h); break;                       // INC H
            case 0x2C: l = Inc(l); break;                       // INC L
            case 0x3C: a = Inc(a); break;                       // INC A
            case 0x34: WriteByte(Hl, Inc(ReadByte(Hl))); break; // INC (HL)
            case 0x35: WriteByte(Hl, Dec(ReadByte(Hl))); break; // DEC (HL)
            case 0xA0: a = And(b); break;                       // AND B
            case 0xA1: a = And(c); break;                       // AND C
            case 0xA2: a = And(d); break;                       // AND D
            case 0xA3: a = And(e); break;                       // AND E
            case 0xA4: a = And(h); break;                       // AND H
            case 0xA5: a = And(l); break;                       // AND L
            case 0xA6: a = And(ReadByte(Hl)); break;            // AND (HL)
            case 0xA7: a = And(a); break;                       // AND A
            case 0xE6: a = And(NextByte()); break;              // AND n
            case 0xB0: a = Or(b); break;                        // OR B
            case 0xB1: a = Or(c); break;                        // OR C
            case 0xB2: a = Or(d); break;                        // OR D
            case 0xB3: a = Or(e); break;                        // OR E
            case 0xB4: a = Or(h); break;                        // OR H
            case 0xB5: a = Or(l); break;                        // OR L
            case 0xB6: a = Or(ReadByte(Hl)); break;             // OR (HL)
            case 0xB7: a = Or(a); break;                        // OR A
            case 0xF6: a = Or(NextByte()); break;               // OR n
            case 0xA8: a = Xor(b); break;                       // XOR B
            case 0xA9: a = Xor(c); break;                       // XOR C
            case 0xAA: a = Xor(d); break;                       // XOR D
            case 0xAB: a = Xor(e); break;                       // XOR E
            case 0xAC: a = Xor(h); break;                       // XOR H
            case 0xAD: a = Xor(l); break;                       // XOR L
            case 0xAE: a = Xor(ReadByte(Hl)); break;            // XOR (HL)
            case 0xAF: a = Xor(a); break;                       // XOR A
            case 0xEE: a = Xor(NextByte()); break;              // XOR n
            case 0xB8: Sub(a, b); break;                        // CP B
            case 0xB9: Sub(a, c); break;                        // CP C
            case 0xBB: Sub(a, e); break;                        // CP E
            case 0xBE: Sub(a, ReadByte(Hl)); break;             // CP (HL)
            case 0xFE: Sub(a, NextByte()); break;               // CP n
            case 0x2F: a = (byte)~a; f |= FlagN | FlagH; break; // CPL
            case 0x07: a = RotateLeftCircular(a); break;        // RLCA
            case 0x0F: a = RotateCb(0x08, a); f &= FlagC; break; // RRCA: Z is always clear
            case 0xE0: WriteByte((ushort)(0xFF00 + NextByte()), a); break; // LDH (n),A
            case 0xF0: a = ReadByte((ushort)(0xFF00 + NextByte())); break; // LDH A,(n)
            case 0xE2: WriteByte((ushort)(0xFF00 + c), a); break;          // LDH (C),A
            case 0xF2: a = ReadByte((ushort)(0xFF00 + c)); break;          // LDH A,(C)
            case 0xEA: WriteByte(NextWord(), a); break;         // LD (nn),A
            case 0xFA: a = ReadByte(NextWord()); break;         // LD A,(nn)
            case 0xC3: pc = NextWord(); break;                  // JP nn
            case 0xE9: pc = Hl; break;                          // JP (HL)
            case 0xC2: { var t = NextWord(); if ((f & FlagZ) == 0) pc = t; else cycles -= 4; break; } // JP NZ,nn
            case 0xCA: { var t = NextWord(); if ((f & FlagZ) != 0) pc = t; else cycles -= 4; break; } // JP Z,nn
            case 0xD2: { var t = NextWord(); if ((f & FlagC) == 0) pc = t; else cycles -= 4; break; } // JP NC,nn
            case 0xDA: { var t = NextWord(); if ((f & FlagC) != 0) pc = t; else cycles -= 4; break; } // JP C,nn
            case 0xCD: { var t = NextWord(); PushWord(pc); pc = t; break; } // CALL nn
            case 0xC9: pc = PopWord(); break;                 // RET
            case 0xC0: if ((f & FlagZ) == 0) pc = PopWord(); else cycles -= 12; break; // RET NZ
            case 0xC8: if ((f & FlagZ) != 0) pc = PopWord(); else cycles -= 12; break; // RET Z
            case 0xD0: if ((f & FlagC) == 0) pc = PopWord(); else cycles -= 12; break; // RET NC
            case 0xD8: if ((f & FlagC) != 0) pc = PopWord(); else cycles -= 12; break; // RET C
            case 0xC5: PushWord(Bc); break;                    // PUSH BC
            case 0xC1: { var v = PopWord(); b = (byte)(v >> 8); c = (byte)v; break; } // POP BC
            case 0xD5: PushWord(De); break;                       // PUSH DE
            case 0xD1: { var v = PopWord(); d = (byte)(v >> 8); e = (byte)v; break; } // POP DE
            case 0xF5: PushWord((ushort)((a << 8) | f)); break; // PUSH AF
            case 0xF1: { var v = PopWord(); a = (byte)(v >> 8); f = (byte)(v & 0xF0); break; } // POP AF
            case 0xE5: PushWord(Hl); break;                     // PUSH HL
            case 0xE1: SetHl(PopWord()); break;                 // POP HL
            case 0xF8:
                {
                    var offset = (sbyte)NextByte();
                    var unsignedOffset = (byte)offset;
                    var result = (ushort)(sp + offset);
                    f = 0;
                    if (((sp & 0x0F) + (unsignedOffset & 0x0F)) > 0x0F) f |= FlagH;
                    if (((sp & 0xFF) + unsignedOffset) > 0xFF) f |= FlagC;
                    SetHl(result);
                    break;
                }
            case 0x18: { var off = (sbyte)NextByte(); pc = (ushort)(pc + off); break; } // JR e
            case 0x20: { var off = (sbyte)NextByte(); if ((f & FlagZ) == 0) pc = (ushort)(pc + off); else cycles -= 4; break; } // JR NZ,e
            case 0x28: { var off = (sbyte)NextByte(); if ((f & FlagZ) != 0) pc = (ushort)(pc + off); else cycles -= 4; break; } // JR Z,e
            case 0x30: { var off = (sbyte)NextByte(); if ((f & FlagC) == 0) pc = (ushort)(pc + off); else cycles -= 4; break; } // JR NC,e
            case 0x38: { var off = (sbyte)NextByte(); if ((f & FlagC) != 0) pc = (ushort)(pc + off); else cycles -= 4; break; } // JR C,e
            case 0xCB: StepCb(NextByte()); break;
            case 0x37: f = (byte)((f & FlagZ) | FlagC); break; // SCF
            case 0x17: a = RotateCb(0x10, a); f &= FlagC; break; // RLA: Z is always clear
            case 0x1F: a = RotateCb(0x18, a); f &= FlagC; break; // RRA: Z is always clear
            case >= 0x40 and <= 0x7F when opcode != 0x76 && (opcode & 0x07) != 0x06 && (opcode & 0x38) != 0x30:
                SetRegister((opcode >> 3) & 0x07, Register(opcode & 0x07)); // LD r,r'
                break;
            case >= 0x80 and <= 0xBF when (opcode & 0x07) != 0x06:
                StepAlu((opcode >> 3) & 0x07, Register(opcode & 0x07)); // ALU A,r
                break;
            default:
                throw new GameBoyFaultException($"Unsupported SM83 opcode 0x{opcode:X2} at 0x{(ushort)(pc - 1):X4}.");
        }
    }

    private bool IsCompletingRomBankSelection() =>
        romBank != Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank) &&
        ReadByte(pc) == 0xEA &&
        ReadByte((ushort)(pc + 1)) == 0x00 &&
        ReadByte((ushort)(pc + 2)) == 0x20;

    private void StepCb(byte opcode)
    {
        switch (opcode)
        {
            case 0x37: // SWAP A
                a = (byte)((a << 4) | (a >> 4));
                f = a == 0 ? FlagZ : (byte)0;
                break;
            case 0x3F: // SRL A
                {
                    var carry = (byte)(a & 0x01);
                    a >>= 1;
                    f = 0;
                    if (a == 0) f |= FlagZ;
                    if (carry != 0) f |= FlagC;
                    break;
                }
            case 0x3A: d = ShiftRightLogical(d); break; // SRL D
            case 0x3C: h = ShiftRightLogical(h); break; // SRL H
            case 0x1B: e = RotateRightThroughCarry(e); break; // RR E
            case 0x1D: l = RotateRightThroughCarry(l); break; // RR L
            case < 0x40 when (opcode & 0x07) != 0x06:
                SetRegister(opcode & 0x07, RotateCb(opcode & 0xF8, Register(opcode & 0x07))); // rotate/shift r
                break;
            case >= 0x40 and < 0x80 when (opcode & 0x07) != 0x06:
                f = (byte)((f & FlagC) | FlagH | ((Register(opcode & 0x07) & (1 << ((opcode >> 3) & 0x07))) == 0 ? FlagZ : 0)); // BIT b,r
                break;
            case >= 0x80 and < 0xC0 when (opcode & 0x07) != 0x06:
                SetRegister(opcode & 0x07, (byte)(Register(opcode & 0x07) & ~(1 << ((opcode >> 3) & 0x07)))); // RES b,r
                break;
            case >= 0xC0 when (opcode & 0x07) != 0x06:
                SetRegister(opcode & 0x07, (byte)(Register(opcode & 0x07) | (1 << ((opcode >> 3) & 0x07)))); // SET b,r
                break;
            default:
                throw new GameBoyFaultException($"Unsupported SM83 CB opcode 0x{opcode:X2}.");
        }
    }

    // Register operand index of the SM83 encoding: B, C, D, E, H, L, (HL), A. (HL) is excluded by callers.
    private byte Register(int index) => index switch
    {
        0 => b,
        1 => c,
        2 => d,
        3 => e,
        4 => h,
        5 => l,
        7 => a,
        _ => throw new NotSupportedException($"Unsupported SM83 register operand {index}."),
    };

    private void SetRegister(int index, byte value)
    {
        switch (index)
        {
            case 0: b = value; break;
            case 1: c = value; break;
            case 2: d = value; break;
            case 3: e = value; break;
            case 4: h = value; break;
            case 5: l = value; break;
            case 7: a = value; break;
            default: throw new NotSupportedException($"Unsupported SM83 register operand {index}.");
        }
    }

    private void StepAlu(int operation, byte value)
    {
        switch (operation)
        {
            case 0: a = Add(a, value); break;
            case 1: a = Add(a, value, CarryIn()); break;
            case 2: a = Sub(a, value); break;
            case 3: a = Sub(a, value, CarryIn()); break;
            case 4: And(value); break;
            case 5: Xor(value); break;
            case 6: Or(value); break;
            default: Sub(a, value); break;
        }
    }

    // RLC, RRC, RL, RR, SLA, SRA, SWAP and SRL with their SM83 flags.
    private byte RotateCb(int operation, byte value)
    {
        var carryIn = (f & FlagC) != 0;
        int result;
        bool carryOut;
        switch (operation)
        {
            case 0x00: carryOut = (value & 0x80) != 0; result = (value << 1) | (carryOut ? 1 : 0); break;
            case 0x08: carryOut = (value & 0x01) != 0; result = (value >> 1) | (carryOut ? 0x80 : 0); break;
            case 0x10: carryOut = (value & 0x80) != 0; result = (value << 1) | (carryIn ? 1 : 0); break;
            case 0x18: carryOut = (value & 0x01) != 0; result = (value >> 1) | (carryIn ? 0x80 : 0); break;
            case 0x20: carryOut = (value & 0x80) != 0; result = value << 1; break;
            case 0x28: carryOut = (value & 0x01) != 0; result = (value >> 1) | (value & 0x80); break;
            case 0x30: carryOut = false; result = (value << 4) | (value >> 4); break;
            default: carryOut = (value & 0x01) != 0; result = value >> 1; break;
        }

        var resultByte = (byte)result;
        f = (byte)((resultByte == 0 ? FlagZ : 0) | (carryOut ? FlagC : 0));
        return resultByte;
    }

    private byte ShiftRightLogical(byte value)
    {
        var carry = (byte)(value & 0x01);
        var result = (byte)(value >> 1);
        f = 0;
        if (result == 0) f |= FlagZ;
        if (carry != 0) f |= FlagC;
        return result;
    }

    private byte RotateRightThroughCarry(byte value)
    {
        var carryIn = (f & FlagC) != 0 ? 0x80 : 0;
        var carryOut = value & 0x01;
        var result = (byte)((value >> 1) | carryIn);
        f = 0;
        if (result == 0) f |= FlagZ;
        if (carryOut != 0) f |= FlagC;
        return result;
    }

    private void PushWord(ushort value)
    {
        WriteByte(--sp, (byte)(value >> 8));
        WriteByte(--sp, (byte)value);
        LowestStackPointer = Math.Min(LowestStackPointer, sp);
    }

    private ushort PopWord()
    {
        var low = ReadByte(sp++);
        var high = ReadByte(sp++);
        return (ushort)((high << 8) | low);
    }

    private int CarryIn() => (f & FlagC) != 0 ? 1 : 0;

    private byte Add(byte x, byte y, int carry = 0)
    {
        var result = x + y + carry;
        f = 0;
        if ((byte)result == 0) f |= FlagZ;
        if (((x & 0x0F) + (y & 0x0F) + carry) > 0x0F) f |= FlagH;
        if (result > 0xFF) f |= FlagC;
        return (byte)result;
    }

    private byte Sub(byte x, byte y, int carry = 0)
    {
        var result = x - y - carry;
        f = FlagN;
        if ((byte)result == 0) f |= FlagZ;
        if ((x & 0x0F) < ((y & 0x0F) + carry)) f |= FlagH;
        if (result < 0) f |= FlagC;
        return (byte)result;
    }

    private byte Inc(byte x)
    {
        var result = (byte)(x + 1);
        f = (byte)(f & FlagC);
        if (result == 0) f |= FlagZ;
        if ((x & 0x0F) == 0x0F) f |= FlagH;
        return result;
    }

    private byte Dec(byte x)
    {
        var result = (byte)(x - 1);
        f = (byte)((f & FlagC) | FlagN);
        if (result == 0) f |= FlagZ;
        if ((x & 0x0F) == 0) f |= FlagH;
        return result;
    }

    private byte And(byte y)
    {
        a &= y;
        f = FlagH;
        if (a == 0) f |= FlagZ;
        return a;
    }

    private byte Or(byte y)
    {
        a |= y;
        f = a == 0 ? FlagZ : (byte)0;
        return a;
    }

    private byte Xor(byte y)
    {
        a ^= y;
        f = a == 0 ? FlagZ : (byte)0;
        return a;
    }

    private byte RotateLeftCircular(byte value)
    {
        var carry = (value & 0x80) != 0;
        var result = (byte)((value << 1) | (carry ? 1 : 0));
        f = carry ? FlagC : (byte)0;
        return result;
    }

    private void AddHl(ushort value)
    {
        var result = Hl + value;
        f = (byte)(f & FlagZ);
        if (((Hl & 0x0FFF) + (value & 0x0FFF)) > 0x0FFF) f |= FlagH;
        if (result > 0xFFFF) f |= FlagC;
        SetHl((ushort)result);
    }
}

public readonly record struct OamWrite(ushort Address, byte Value, long Cycles, byte Ly, bool LcdEnabled)
{
    /// <summary>Written while the LCD drew a line (before line 144), where the hardware corrupts the sprites.</summary>
    public bool Unsafe => LcdEnabled && Ly < 144;
}

public readonly record struct IoWrite(ushort Register, byte Value, long Cycles, byte Ly, bool LcdEnabled);

public readonly record struct VramWrite(ushort Address, byte Value, long Cycles, byte Ly, bool LcdEnabled, bool Applied)
{
    /// <summary>Written while the LCD drew the picture, where the hardware drops the write.</summary>
    public bool Unsafe => LcdEnabled && !Applied;
}

public readonly record struct WramWordWrite(ushort LowAddress, ushort Value, long Cycles);

public readonly record struct WramByteWrite(ushort Address, byte Value, long Cycles);

public readonly record struct RomBankWrite(
    ushort ProgramCounter,
    byte RequestedBank,
    byte SelectedBank,
    byte ShadowBank,
    long Cycles,
    byte Ly);

public readonly record struct FarReadResult(byte Data, byte Status, bool Zero, bool Carry);

public readonly record struct WorldPackLookupResult(byte Value, WorldPackRuntimeResult Status);

public readonly record struct FarReadInjection(byte SelectedBank, ushort Entry, byte Bank, ushort Address);

/// <summary>An instruction about to run: its address, the cycle it starts on and the ROM bank visible at 0x4000.</summary>
public readonly record struct GameBoyCpuStep(ushort ProgramCounter, long Cycle, byte RomBank);

public readonly record struct AudioUpdateTrace(long Cycles, byte Ly, ushort ProgramCounter);
