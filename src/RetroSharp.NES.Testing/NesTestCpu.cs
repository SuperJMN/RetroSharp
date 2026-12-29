namespace RetroSharp.NES.Testing;

using RetroSharp.NES;

public readonly record struct NesRoutineResult(byte A, byte X, byte Y, bool Carry, long Cycles);

public readonly record struct NesPpuWrite(
    ushort Register,
    byte Value,
    ushort? VramAddress,
    long Cycle,
    bool RenderingEnabled = false,
    bool InIrqHandler = false);

public readonly record struct NesOamWrite(ushort Address, byte Value, long Cycle, bool RenderingEnabled);

public readonly record struct NesOamDmaTransfer(
    byte SourcePage,
    long Cycle,
    byte[] RamSnapshot,
    byte[] SourceSnapshot,
    byte ScrollX,
    byte ScrollY,
    byte PpuControl,
    bool RenderingEnabled);

public readonly record struct NesApuWrite(ushort Register, byte Value, long Cycle);

public readonly record struct NesRamByteWrite(ushort Address, byte Value, long Cycle);

public readonly record struct NesRamByteRead(ushort Address, byte Value, long Cycle);

public readonly record struct NesCpuStep(ushort ProgramCounter, long Cycle, byte StackPointer);

/// <summary>
/// The MMC3 state an interrupted mainline depends on: the two switchable PRG bank selections and
/// the write-only bank-select value. The selected register matters on its own because
/// <c>mmc3_select_r6</c> arms it with <c>STA $8000</c> before completing the switch with
/// <c>STA $8001</c>, so an interrupt taken between those two stores can corrupt the switch without
/// ever changing a bank number. The PRG mode bit matters because it decides whether R6 is mapped at
/// <c>$8000-$9FFF</c> or <c>$C000-$DFFF</c>.
/// </summary>
public readonly record struct NesMapperState(byte R6Bank, byte R7Bank, byte BankSelect)
{
    public byte BankLatch => (byte)(BankSelect & 0x07);

    public bool PrgBankMode1 => (BankSelect & 0x40) != 0;

    public override string ToString() =>
        $"R6={R6Bank} R7={R7Bank} select=${BankSelect:X2} latch={BankLatch} prgMode={(PrgBankMode1 ? 1 : 0)}";
}

public readonly record struct NesCpuRegisters(byte A, byte X, byte Y)
{
    public override string ToString() => $"A=${A:X2} X=${X:X2} Y=${Y:X2}";
}

/// <summary>
/// One taken NMI, recorded so a guard can judge whether the handler was fixed-resident and left
/// the interrupted mainline undisturbed. <see cref="SwitchableWindowAccesses"/> counts every read
/// or write the handler made through the active MMC3 switchable PRG windows, which includes its own
/// instruction fetches when the handler body is not fixed-resident.
/// </summary>
public readonly record struct NesNmiObservation(
    long StartCycle,
    long Cycle,
    ushort InterruptedProgramCounter,
    ushort HandlerEntry,
    NesMapperState MapperBefore,
    NesMapperState MapperAfter,
    NesCpuRegisters RegistersBefore,
    NesCpuRegisters RegistersAfter,
    ushort LowestHandlerAddress,
    ushort HighestHandlerAddress,
    int SwitchableWindowAccesses)
{
    public long DurationCycles => Cycle - StartCycle;

    public override string ToString() =>
        $"cycles={StartCycle}..{Cycle} duration={DurationCycles} interrupted=${InterruptedProgramCounter:X4} entry=${HandlerEntry:X4} " +
        $"handler=${LowestHandlerAddress:X4}-${HighestHandlerAddress:X4} " +
        $"mapper[{MapperBefore} -> {MapperAfter}] registers[{RegistersBefore} -> {RegistersAfter}] " +
        $"switchableAccesses={SwitchableWindowAccesses}";
}

public sealed class NesTestCpu
{
    private const long PpuCyclesPerFrame = 341 * 262;
    private const long PpuCyclesUntilVblank = (341 * 241) + 1;
    private static readonly int[] DpcmNtscPeriods =
        [428, 380, 340, 320, 286, 254, 226, 214, 190, 160, 142, 128, 106, 85, 72, 54];
    private readonly byte[] prg;
    private readonly int prgBankCount;
    private readonly byte[] ram = new byte[0x800];
    private const int PrgRamBytes = 0x2000;
    private readonly byte[]? prgRam;
    private readonly bool hasBattery;
    private readonly bool isNes2PrgRam;
    private readonly bool hasLoadedBattery;
    private readonly List<(int Place, int Value)> cartridgeRamWrites = [];
    // $A001 at power-on, which no board fixes: enabled and writable, the worst case, so a program that never disables
    // the RAM shows it.
    private byte prgRamProtect = 0x80;
    private readonly List<(byte Value, long Cycle)> prgRamProtectWrites = [];
    private readonly byte[] ppuMemory = new byte[0x4000];
    private readonly byte[] chrRom;
    private readonly int[] chrBanks = [0, 1, 2, 3, 4, 5, 6, 7];
    private readonly byte[] oam = new byte[0x100];
    private readonly List<NesRamByteWrite> ramByteWrites = [];
    private List<NesRamByteRead>? ramByteReads;
    private readonly int mapper;
    private readonly bool fourScreen;
    private readonly bool verticalMirroring;
    private byte selectedRegister;
    private byte ppuControl;
    private byte ppuMask;
    private byte ppuStatus;
    private ushort ppuAddress;
    private byte ppuReadBuffer;
    private bool ppuWriteToggle;
    private byte oamAddress;
    private byte controllerShift;
    private bool controllerStrobe;
    private bool dpcmActive;
    private byte dpcmControl;
    private byte dpcmLength;
    private long dpcmEndCycle;
    private byte scrollX;
    private byte scrollY;
    private byte a;
    private byte x;
    private byte y;
    private byte stackPointer = 0xFD;

    public byte StackPointer => stackPointer;

    /// <summary>The I flag: whether the CPU ignores an IRQ.</summary>
    public bool InterruptDisable => interruptDisable;

    private bool carry;
    private bool zero;
    private bool negative;
    private bool interruptDisable;
    private bool overflow;
    private readonly ushort resetVector;
    private ushort pc;
    private long cycles;
    private readonly List<long> ppuFrameStarts = [0];
    private long nextVblankPpuCycle = PpuCyclesUntilVblank;
    private long nextFrameStartPpuCycle = PpuCyclesPerFrame;
    private int ppuFrame;
    private bool started;
    private byte? nmiInjectionBank;
    private int nmiDepth;
    private int irqDepth;
    private int switchableWindowAccesses;
    private int lastPpuTimingFrameIndex;
    private ushort scrollT;
    private byte fineX;
    private ScrollRegisters frameStartScroll;
    private readonly List<ScrollChange> scrollChanges = [];
    private readonly LineScroll[] lineScrolls = new LineScroll[240];
    private int lineScrollsFrame = -1;
    private int lineScrollsChanges;
    private byte irqLatch;
    private byte irqCounter;
    private bool irqEnabled;
    private bool irqLine;
    private bool busA12;
    private long busA12LowSince;
    private int busFetch;
    private long nextBusFetchPpuCycle = long.MaxValue;

    /// <summary>
    /// Powers <paramref name="rom"/> on. An MMC3 image whose header sets the battery bit or declares NES 2.0 volatile
    /// PRG-RAM (<c>rom[7] &amp; $0C == $08</c> and <c>rom[10] &amp; $0F != 0</c>) has 8 KiB of PRG-RAM at
    /// <c>$6000-$7FFF</c>. When the battery bit is set, it starts with what <paramref name="battery"/> holds, as the
    /// cartridge kept it while the console was off, or with zeros.
    /// </summary>
    public NesTestCpu(byte[] rom, byte[]? battery = null)
    {
        ArgumentNullException.ThrowIfNull(rom);
        mapper = (rom[6] >> 4) | (rom[7] & 0xF0);
        hasBattery = mapper == 4 && (rom[6] & 0x02) != 0;
        var isNes2 = (rom[7] & 0x0C) == 0x08;
        isNes2PrgRam = mapper == 4 && isNes2 && rom[10] != 0;
        if (battery is not null && !hasBattery)
        {
            throw new ArgumentException("A battery's contents go to an MMC3 image whose header sets the battery bit.", nameof(battery));
        }

        if (hasBattery || isNes2PrgRam)
        {
            prgRam = new byte[PrgRamBytes];
            if (battery is not null)
            {
                hasLoadedBattery = true;
                battery.AsSpan(0, Math.Min(battery.Length, PrgRamBytes)).CopyTo(prgRam);
            }
        }

        fourScreen = (rom[6] & 0x08) != 0;
        verticalMirroring = (rom[6] & 0x01) != 0;
        var prgLength = rom[4] * 16 * 1_024;
        prg = rom.AsSpan(16, prgLength).ToArray();
        prgBankCount = prgLength / 0x2000;
        var chrLength = rom[5] * 8 * 1_024;
        chrRom = chrLength == 0 ? [] : rom.AsSpan(16 + prgLength, chrLength).ToArray();
        if (chrRom.Length != 0)
        {
            chrRom.AsSpan(0, Math.Min(chrRom.Length, 8 * 1_024)).CopyTo(ppuMemory);
        }
        resetVector = ReadWord(0xFFFC);
        ScheduleBusFetch();
    }

    /// <summary>
    /// Fills the console's RAM (and uninitialized cartridge PRG-RAM when no battery snapshot was loaded) with
    /// <paramref name="value"/> before the program runs, as hardware RAM holds whatever it powers on with: a test
    /// proves with it that the program reads nothing it never wrote.
    /// </summary>
    public void FillRamAtPowerOn(byte value)
    {
        ram.AsSpan().Fill(value);
        if (prgRam is not null && !hasLoadedBattery)
        {
            prgRam.AsSpan().Fill(value);
        }
    }

    public HashSet<string> Held { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether this cartridge exposes 8 KiB PRG-RAM at <c>$6000-$7FFF</c> (battery-backed or volatile).</summary>
    public bool HasPrgRam => prgRam is not null;

    /// <summary>
    /// Whether this image uses a NES 2.0 header with non-zero PRG-RAM/PRG-NVRAM byte 10 (RetroSharp emits NES 2.0
    /// headers specifically for volatile PRG-RAM builds, where <c>$6000-$7FFF</c> or <c>$6800-$7FFF</c> is volatile work RAM).
    /// </summary>
    public bool IsNes2PrgRam => isNes2PrgRam;

    /// <summary>A copy of the battery-backed PRG-RAM, which the cartridge keeps while the console is off; null for an image without the battery bit.</summary>
    public byte[]? Battery => hasBattery ? (byte[]?)prgRam?.Clone() : null;

    /// <summary>The writes that reached the PRG-RAM since power-on, in order, each by its place from <c>$6000</c>.</summary>
    public IReadOnlyList<(int Place, int Value)> CartridgeRamWrites => cartridgeRamWrites;

    /// <summary>The writes to <c>$A001</c>, PRG-RAM protect, since power-on, with the cycle of each.</summary>
    public IReadOnlyList<(byte Value, long Cycle)> PrgRamProtectWrites => prgRamProtectWrites;

    /// <summary>Whether <c>$A001</c> enables the PRG-RAM now (bit 7).</summary>
    public bool PrgRamEnabled => (prgRamProtect & 0x80) != 0;

    /// <summary>Whether <c>$A001</c> enables the PRG-RAM and leaves it writable now (bit 7 set, bit 6 clear).</summary>
    public bool PrgRamWritable => (prgRamProtect & 0xC0) == 0x80;

    public byte CurrentR6Bank { get; private set; }

    public byte CurrentR7Bank { get; private set; } = 1;

    public List<int> R6BankWrites { get; } = [];

    public List<int> R7BankWrites { get; } = [];

    public List<int> BankSelectWrites { get; } = [];

    public List<(int Register, int Bank)> ChrBankWrites { get; } = [];

    /// <summary>The CHR bank each MMC3 CHR register (R0-R5) selects now.</summary>
    public IReadOnlyList<int> ChrBanks => chrBanks;

    public List<NesPpuWrite> PpuWrites { get; } = [];

    public List<NesOamWrite> OamWrites { get; } = [];

    public List<NesOamDmaTransfer> OamDmaTransfers { get; } = [];

    public bool CaptureRamSnapshots { get; set; }

    /// <summary>
    /// An MMC3 counter that clocks once per rendered line, the pre-render line included, whatever A12 does, as FCEUmm's,
    /// instead of on each A12 rise the filter lets through (#4087). It clocks at the sprites' first fetch (dot 261), not at
    /// FCEUmm's dot 266, so it tells a count that depends on A12 apart, not FCEUmm's 5 dots.
    /// </summary>
    public bool Mmc3CountsLines { get; set; }

    public List<NesApuWrite> ApuWrites { get; } = [];

    public List<long> PpuStatusReadCycles { get; } = [];

    public bool TraceIoReads { get; set; }

    public List<(ushort Register, long Cycle)> IoReads { get; } = [];

    public int NmiCount { get; private set; }

    public List<long> NmiCompletionCycles { get; } = [];

    /// <summary>Every NMI taken during the run, in order.</summary>
    public List<NesNmiObservation> NmiObservations { get; } = [];

    public int PhysicalFrames { get; private set; }

    /// <summary>The address of the instruction the CPU executes next, unless an interrupt is served first.</summary>
    public ushort ProgramCounter => pc;

    /// <summary>The vertical blanks begun since power-on: the PPU sets its vertical-blank flag at each one.</summary>
    public long VBlanks { get; private set; }

    public int ResetCount { get; private set; }

    public long VBlankWaitCompletions { get; private set; }

    public long Cycles => cycles;

    public Action<NesCpuStep>? OnStep { get; set; }

    /// <summary>Called as each vertical blank begins, with the frame drawn and before the NMI handler runs.</summary>
    public Action? OnVBlank { get; set; }

    /// <summary>Whether the instruction about to run belongs to an NMI handler.</summary>
    public bool InNmi => nmiDepth > 0;

    /// <summary>Whether the instruction about to run belongs to an IRQ handler, and not to an NMI that interrupted one.</summary>
    public bool InIrqHandler => irqDepth > 0 && nmiDepth == 0;

    /// <summary>Executes one instruction, then the NMI handler that the vertical blank it reaches may run, and enters the IRQ handler when an IRQ is pending and I is clear.</summary>
    public void StepInstruction()
    {
        EnsureStarted();
        Step();
        ProcessPpuEvents();
    }

    /// <summary>
    /// The physical 8 KiB PRG bank that <paramref name="address"/> reads, or null below $8000.
    /// </summary>
    public int? PrgBankAt(ushort address)
    {
        if (address < 0x8000)
        {
            return null;
        }

        if (mapper == 0)
        {
            return (address - 0x8000) % prg.Length / 0x2000;
        }

        var prgMode1 = PrgBankMode1;
        return address switch
        {
            < 0xA000 => prgMode1 ? prgBankCount - 2 : CurrentR6Bank,
            < 0xC000 => CurrentR7Bank,
            < 0xE000 => prgMode1 ? CurrentR6Bank : prgBankCount - 2,
            _ => prgBankCount - 1,
        };
    }

    public byte PpuControl => ppuControl;

    public byte PpuMask => ppuMask;

    public byte ScrollX => scrollX;

    public byte ScrollY => scrollY;

    public bool RenderingEnabled => (ppuMask & 0x18) != 0;

    public bool Mmc3PrgBankMode1 => PrgBankMode1;

    /// <summary>
    /// Whether a PPU register write is an unsafe video write: one made while the PPU renders, outside the vertical
    /// blank, except a scroll change ($2000, $2005, $2006) or a PPUMASK write ($2001, #4096) that keeps rendering on made
    /// by an IRQ handler, a split, which the PPU takes from the next line. The same write from the NMI handler or the
    /// main program is vertical-blank work that ran late and tears the picture. The NES tests and the frame budget judge
    /// video writes by this one rule.
    /// </summary>
    public bool IsUnsafe(NesPpuWrite write) =>
        !(write.InIrqHandler && (write.Register is 0x2000 or 0x2005 or 0x2006 || (write.Register == 0x2001 && (write.Value & 0x18) != 0)))
        && WhileRendering(write.Cycle, write.RenderingEnabled);

    /// <summary>Whether an OAM write is an unsafe video write: one made while the PPU renders, outside the vertical blank.</summary>
    public bool IsUnsafe(NesOamWrite write) => WhileRendering(write.Cycle, write.RenderingEnabled);

    private bool WhileRendering(long cycle, bool renderingEnabled) =>
        renderingEnabled && PpuTiming(cycle, true).Phase != "vblank";

    public void SetR6Bank(byte bank) => CurrentR6Bank = bank;

    public void SetR7Bank(byte bank) => CurrentR7Bank = bank;

    public void SetRam(ushort address, byte value)
    {
        if (address is >= 0x6000 and < 0x8000 && prgRam is not null)
        {
            prgRam[address - 0x6000] = value;
            return;
        }

        ram[address & 0x07FF] = value;
    }

    public byte Ram(ushort address) =>
        address is >= 0x6000 and < 0x8000 && prgRam is not null
            ? prgRam[address - 0x6000]
            : ram[address & 0x07FF];

    public HashSet<ushort> TracedRamBytes { get; } = [];

    public IReadOnlyList<NesRamByteWrite> RamByteWrites => ramByteWrites;

    public IReadOnlySet<ushort>? TracedRamReadBytes { get; set; }

    public IReadOnlyList<NesRamByteRead> RamByteReads =>
        ramByteReads is null ? Array.Empty<NesRamByteRead>() : ramByteReads;

    public byte PpuVram(ushort address)
    {
        var normalized = NormalizePpuAddress(address);
        return normalized < 0x2000 && chrRom.Length != 0
            // Bit 7 of the bank select puts R2-R5's 1 KiB windows at $0000 and R0-R1's 2 KiB ones at $1000.
            ? chrRom[(chrBanks[(normalized / 1_024) ^ ((selectedRegister & 0x80) != 0 ? 4 : 0)] % (chrRom.Length / 1_024)) * 1_024 + normalized % 1_024]
            : ppuMemory[normalized];
    }

    /// <summary>Writes a byte of the PPU's name-table memory behind the program's back, as no PPU write is recorded.</summary>
    public void SetPpuVram(ushort address, byte value) => ppuMemory[NormalizePpuAddress(address)] = value;

    public byte Oam(byte address) => oam[address];

    /// <summary>
    /// The background color at a pixel of the current frame, from the four name tables as the PPU addresses them,
    /// their attributes, the pattern table and the palette. Line <paramref name="y"/> is drawn with the scroll the
    /// PPU holds for it: the one in force at the frame's start, moved by the scroll writes made before the line (a
    /// split); a line not reached yet takes the writes made so far. A line whose PPUMASK, as its first tiles are fetched,
    /// leaves the background off is the backdrop (#4096).
    /// </summary>
    public uint BackgroundColor(int x, int y) => BackgroundPixel(LineScrolls()[y], x).Color;

    /// <summary>
    /// The color, a palette index from 0 to 63, of every pixel of the current frame, row by row: the background as
    /// <see cref="BackgroundColor"/> draws it, and over it the sprites, of 8x8 or 8x16, with their flips, palettes and
    /// priorities. A line shows the first eight sprites of the table that cross it. Taken as the vertical blank begins
    /// (<see cref="OnVBlank"/>), it is the frame the PPU drew.
    /// </summary>
    public byte[] ScreenColors()
    {
        var colors = new byte[256 * 240];
        var lines = LineScrolls();
        var opaque = new bool[256];
        var covered = new bool[256];
        for (var y = 0; y < 240; y++)
        {
            var line = lines[y];
            for (var x = 0; x < 256; x++)
            {
                (var color, opaque[x]) = BackgroundPixel(line, x);
                colors[(y * 256) + x] = (byte)(color & 0x3F);
            }

            if ((line.Mask & 0x10) == 0)
            {
                continue;
            }

            Array.Clear(covered);
            var height = (line.Control & 0x20) != 0 ? 16 : 8;
            var onLine = 0;
            for (var entry = 0; entry < oam.Length && onLine < 8; entry += 4)
            {
                var row = y - (oam[entry] + 1);
                if (row < 0 || row >= height)
                {
                    continue;
                }

                onLine++;
                var tile = oam[entry + 1];
                var attributes = oam[entry + 2];
                row = (attributes & 0x80) != 0 ? height - 1 - row : row;
                var pattern = height == 16
                    ? ((tile & 1) * 0x1000) + ((tile & 0xFE) * 16) + (row / 8 * 16) + (row % 8)
                    : ((line.Control & 0x08) != 0 ? 0x1000 : 0) + (tile * 16) + row;
                var low = PpuVram((ushort)pattern);
                var high = PpuVram((ushort)(pattern + 8));
                for (var column = 0; column < 8 && oam[entry + 3] + column < 256; column++)
                {
                    var x = oam[entry + 3] + column;
                    var bit = (attributes & 0x40) != 0 ? column : 7 - column;
                    var index = (((high >> bit) & 1) << 1) | ((low >> bit) & 1);
                    if (index == 0 || covered[x])
                    {
                        continue;
                    }

                    // The first sprite of the table with a pixel here takes it, even where it then lies behind the background.
                    covered[x] = true;
                    if ((attributes & 0x20) == 0 || !opaque[x])
                    {
                        colors[(y * 256) + x] = (byte)(PpuVram((ushort)(0x3F10 + ((attributes & 3) * 4) + index)) & 0x3F);
                    }
                }
            }
        }

        return colors;
    }

    // A pixel of the background layer, and whether it is a tile's color rather than the backdrop.
    private (uint Color, bool Opaque) BackgroundPixel(LineScroll line, int x)
    {
        if ((line.Mask & 0x08) == 0)
        {
            return (PpuVram(0x3F00), false);
        }

        var pixelX = (line.V & 0x1F) * 8 + line.FineX + x;
        var nametable = 0x2000 | (line.V & 0x0800) | ((((line.V >> 10) ^ (pixelX >> 8)) & 1) << 10);
        var row = (line.V >> 5) & 0x1F;
        var column = pixelX % 256 / 8;
        var tile = PpuVram((ushort)(nametable + row * 32 + column));
        var patterns = (line.Control & 0x10) != 0 ? 0x1000 : 0x0000;
        var address = patterns + tile * 16 + (line.V >> 12);
        var bit = 7 - pixelX % 8;
        var index = ((PpuVram((ushort)(address + 8)) >> bit) & 1) << 1 | ((PpuVram((ushort)address) >> bit) & 1);
        if (index == 0)
        {
            return (PpuVram(0x3F00), false);
        }

        var attribute = PpuVram((ushort)(nametable + 0x3C0 + row / 4 * 8 + column / 4));
        var palette = (attribute >> (row % 4 / 2 * 4 + column % 4 / 2 * 2)) & 3;
        return (PpuVram((ushort)(0x3F00 + palette * 4 + index)), true);
    }

    /// <summary>
    /// The pixel of the four name tables, stacked two by two (512 by 480), that line <paramref name="line"/> of the
    /// current frame starts its row from: the scroll the PPU holds for that line, as <see cref="BackgroundColor"/>
    /// draws it.
    /// </summary>
    public (int X, int Y) ShownScroll(int line)
    {
        var scroll = LineScrolls()[line];
        return (
            (((scroll.V >> 10) & 1) * 256) + ((scroll.V & 0x1F) * 8) + scroll.FineX,
            (((scroll.V >> 11) & 1) * 240) + (((scroll.V >> 5) & 0x1F) * 8) + (scroll.V >> 12));
    }

    // The PPU's scroll address v for each line of the current frame, as the PPU forms it: v = t at the frame's start;
    // between lines the dot-256 vertical increment and the dot-257 copy of t's horizontal bits; a second $2006 write
    // sets v = t at once, and one written before dot 321, where the PPU fetches the next line's first tiles from v,
    // shows from the next line. A line takes what is in force at those points.
    private LineScroll[] LineScrolls()
    {
        if (lineScrollsFrame == ppuFrame && lineScrollsChanges == scrollChanges.Count)
        {
            return lineScrolls;
        }

        var start = ppuFrameStarts[^1];
        var state = frameStartScroll;
        var v = state.T;
        var next = 0;
        lineScrolls[0] = new LineScroll(v, state.FineX, state.Control, state.Mask);
        for (var line = 1; line < lineScrolls.Length; line++)
        {
            var lineStart = start + (line - 1) * 341L;
            Apply(lineStart + 256);
            v = IncrementY(v);
            Apply(lineStart + 257);
            v = (ushort)((v & ~0x041F) | (state.T & 0x041F));
            Apply(lineStart + 321);
            lineScrolls[line] = new LineScroll(v, state.FineX, state.Control, state.Mask);
        }

        lineScrollsFrame = ppuFrame;
        lineScrollsChanges = scrollChanges.Count;
        return lineScrolls;

        void Apply(long beforePpuCycle)
        {
            for (; next < scrollChanges.Count && scrollChanges[next].PpuCycle < beforePpuCycle; next++)
            {
                state = scrollChanges[next].Registers;
                if (scrollChanges[next].SetsV)
                {
                    v = state.T;
                }
            }
        }
    }

    private static ushort IncrementY(ushort v)
    {
        if ((v & 0x7000) != 0x7000)
        {
            return (ushort)(v + 0x1000);
        }

        var coarseY = (v >> 5) & 0x1F;
        var nameTable = v & 0x0800;
        (coarseY, nameTable) = coarseY switch
        {
            29 => (0, nameTable ^ 0x0800),
            31 => (0, nameTable),
            _ => (coarseY + 1, nameTable),
        };
        return (ushort)((v & 0x041F) | nameTable | coarseY << 5);
    }

    // Records the scroll registers and PPUMASK as a $2000, $2001, $2005 or $2006 write leaves them, for the lines it
    // reaches.
    private void RecordScrollChange(long writeCycle, bool setsV) =>
        scrollChanges.Add(new ScrollChange(writeCycle * 3, new ScrollRegisters(scrollT, fineX, ppuControl, ppuMask), setsV));

    public (int Scanline, int Dot, string Phase) PpuTiming(long cpuCycle, bool? renderingEnabled = null)
    {
        var ppuCycle = cpuCycle * 3;
        int frameIndex;
        var last = lastPpuTimingFrameIndex;
        if (last >= 0 && last < ppuFrameStarts.Count)
        {
            var start = ppuFrameStarts[last];
            var nextStart = last + 1 < ppuFrameStarts.Count ? ppuFrameStarts[last + 1] : long.MaxValue;
            if (ppuCycle >= start && ppuCycle < nextStart)
            {
                frameIndex = last;
            }
            else if (last + 1 < ppuFrameStarts.Count && ppuCycle >= nextStart &&
                     ppuCycle < (last + 2 < ppuFrameStarts.Count ? ppuFrameStarts[last + 2] : long.MaxValue))
            {
                frameIndex = last + 1;
                lastPpuTimingFrameIndex = frameIndex;
            }
            else
            {
                frameIndex = ppuFrameStarts.BinarySearch(ppuCycle);
                if (frameIndex < 0)
                {
                    frameIndex = ~frameIndex - 1;
                }
                lastPpuTimingFrameIndex = Math.Max(0, frameIndex);
            }
        }
        else
        {
            frameIndex = ppuFrameStarts.BinarySearch(ppuCycle);
            if (frameIndex < 0)
            {
                frameIndex = ~frameIndex - 1;
            }
            lastPpuTimingFrameIndex = Math.Max(0, frameIndex);
        }

        var frameCycle = ppuCycle - ppuFrameStarts[Math.Max(0, frameIndex)];
        var scanline = (int)(frameCycle / 341);
        var dot = (int)(frameCycle % 341);
        var phase = !(renderingEnabled ?? RenderingEnabled)
            ? "rendering-disabled"
            : scanline is >= 241 and <= 260
                ? "vblank"
                : scanline == 240
                    ? "post-render"
                    : scanline == 261 ? "pre-render" : "visible";
        return (scanline, dot, phase);
    }

    public void RunFrames(int targetFrame, int maxInstructionsPerFrame = 1_000_000)
    {
        if (targetFrame < PhysicalFrames)
        {
            throw new ArgumentOutOfRangeException(nameof(targetFrame), targetFrame, "Target frame cannot move backwards.");
        }

        EnsureStarted();
        var maximumInstructions = checked((targetFrame - PhysicalFrames + 1) * maxInstructionsPerFrame);
        for (var instruction = 0;
             PhysicalFrames < targetFrame && instruction < maximumInstructions;
             instruction++)
        {
            Step();
            ProcessPpuEvents();
        }

        if (PhysicalFrames != targetFrame)
        {
            throw new InvalidOperationException(
                $"NES test program did not reach physical frame {targetFrame} within {maximumInstructions} instructions (PC=${pc:X4}, cycles={cycles}).");
        }
    }

    /// <summary>Runs until the PPU reaches <paramref name="scanline"/> of the current frame.</summary>
    public void RunUntilScanline(int scanline, int maxInstructions = 1_000_000)
    {
        EnsureStarted();
        for (var instruction = 0; instruction < maxInstructions; instruction++)
        {
            if (PpuTiming(cycles).Scanline >= scanline)
            {
                return;
            }

            Step();
            ProcessPpuEvents();
        }

        throw new InvalidOperationException($"NES test program did not reach scanline {scanline} within {maxInstructions} instructions.");
    }

    /// <summary>Runs until work RAM at <paramref name="address"/> holds <paramref name="expected"/>.</summary>
    public void RunUntilRamEquals(ushort address, byte expected, int maxInstructions = 10_000_000)
    {
        EnsureStarted();
        for (var instruction = 0; instruction < maxInstructions; instruction++)
        {
            if (Ram(address) == expected)
            {
                return;
            }

            Step();
            ProcessPpuEvents();
        }

        throw new InvalidOperationException(
            $"NES test program executed {maxInstructions} instructions but RAM ${address:X4} remained ${Ram(address):X2} instead of ${expected:X2}.");
    }

    public void InjectNmiAfterSelecting(byte outerBank) => nmiInjectionBank = outerBank;

    public NesRoutineResult RunRoutine(ushort entry, int maxInstructions = 1_000_000)
    {
        var startCycles = cycles;
        pc = entry;
        Push(0xFF);
        Push(0xFE);
        for (var instruction = 0; instruction < maxInstructions && pc != 0xFFFF; instruction++)
        {
            Step();
        }

        if (pc != 0xFFFF)
        {
            throw new InvalidOperationException($"NES test routine at ${entry:X4} did not return within {maxInstructions} instructions.");
        }

        return new NesRoutineResult(a, x, y, carry, cycles - startCycles);
    }

    private void EnsureStarted()
    {
        if (started)
        {
            return;
        }

        started = true;
        ResetCount++;
        stackPointer = 0xFD;
        interruptDisable = true;
        pc = resetVector;
    }

    private void ProcessPpuEvents()
    {
        AdvancePpu();
        if (irqLine && !interruptDisable)
        {
            Push((byte)(pc >> 8));
            Push((byte)pc);
            Push(PackStatus());
            interruptDisable = true;
            pc = ReadWord(0xFFFE);
            cycles += 7;
            irqDepth++;
        }
    }

    private void AdvancePpu()
    {
        var ppuCycles = cycles * 3;
        while (true)
        {
            if (ppuCycles >= nextBusFetchPpuCycle &&
                nextBusFetchPpuCycle < nextVblankPpuCycle && nextBusFetchPpuCycle < nextFrameStartPpuCycle)
            {
                FetchOnRenderedLine();
                continue;
            }

            if (nextVblankPpuCycle <= nextFrameStartPpuCycle && ppuCycles >= nextVblankPpuCycle)
            {
                ppuStatus |= 0x80;
                VBlanks++;
                OnVBlank?.Invoke();
                nextVblankPpuCycle = long.MaxValue;
                if ((ppuControl & 0x80) != 0)
                {
                    TriggerNmi();
                    ppuCycles = cycles * 3;
                }

                continue;
            }

            if (ppuCycles < nextFrameStartPpuCycle)
            {
                return;
            }

            ppuFrame++;
            ppuFrameStarts.Add(nextFrameStartPpuCycle);
            PhysicalFrames++;
            ppuStatus &= 0x7F;
            var frameLength = RenderingEnabled && (ppuFrame & 1) != 0
                ? PpuCyclesPerFrame - 1
                : PpuCyclesPerFrame;
            nextVblankPpuCycle = nextFrameStartPpuCycle + PpuCyclesUntilVblank;
            nextFrameStartPpuCycle += frameLength;
            frameStartScroll = new ScrollRegisters(scrollT, fineX, ppuControl, ppuMask);
            scrollChanges.Clear();
            busFetch = 0;
            ScheduleBusFetch();
        }
    }

    // The MMC3 counts rises of PPU address line A12 that follow at least 10 dots low. On a rendered line the PPU's
    // fetches drive it: name tables (A12 low), then background patterns, sprite patterns, the next line's first
    // background patterns, and two dummy name-table fetches. The 4-dot name-table gaps inside a phase never pass the
    // filter, so a phase is one level. The CPU's second $2006 write drives it too.
    private static readonly (int Dot, PpuFetch Fetch)[] RenderedLineFetches =
    [
        (1, PpuFetch.NameTable),
        (5, PpuFetch.Background),
        (257, PpuFetch.NameTable),
        (261, PpuFetch.Sprite),
        (321, PpuFetch.NameTable),
        (325, PpuFetch.Background),
        (337, PpuFetch.NameTable),
    ];

    // The lines the PPU fetches on: the 240 visible lines and the pre-render line 261.
    private const int FetchedLines = 241;

    private void ScheduleBusFetch()
    {
        if (busFetch == FetchedLines * RenderedLineFetches.Length)
        {
            nextBusFetchPpuCycle = long.MaxValue;
            return;
        }

        var line = busFetch / RenderedLineFetches.Length;
        nextBusFetchPpuCycle = ppuFrameStarts[^1] + (line == FetchedLines - 1 ? 261 : line) * 341L +
                               RenderedLineFetches[busFetch % RenderedLineFetches.Length].Dot;
    }

    private void FetchOnRenderedLine()
    {
        if (RenderingEnabled && Mmc3CountsLines)
        {
            if (RenderedLineFetches[busFetch % RenderedLineFetches.Length].Fetch == PpuFetch.Sprite)
            {
                ClockIrqCounter();
            }
        }
        else if (RenderingEnabled)
        {
            DriveA12(
                RenderedLineFetches[busFetch % RenderedLineFetches.Length].Fetch switch
                {
                    PpuFetch.NameTable => false,
                    PpuFetch.Background => (ppuControl & 0x10) != 0,
                    // 8x16 sprites fetch their unused slots' tile $FF from $1000.
                    _ => (ppuControl & 0x28) != 0,
                },
                nextBusFetchPpuCycle);
        }

        busFetch++;
        ScheduleBusFetch();
    }

    private void DriveA12(bool high, long ppuCycle)
    {
        if (Mmc3CountsLines)
        {
            return;
        }

        if (high && !busA12 && ppuCycle - busA12LowSince >= 10)
        {
            ClockIrqCounter();
        }

        if (!high && busA12)
        {
            busA12LowSince = ppuCycle;
        }

        busA12 = high;
    }

    private void ClockIrqCounter()
    {
        irqCounter = irqCounter == 0 ? irqLatch : (byte)(irqCounter - 1);

        if (irqCounter == 0 && irqEnabled)
        {
            irqLine = true;
        }
    }

    private void Step()
    {
        if (started && cycles > 0 && pc == resetVector)
        {
            ResetCount++;
        }

        OnStep?.Invoke(new NesCpuStep(pc, cycles, stackPointer));
        var opcode = Read(pc++);
        switch (opcode)
        {
            case 0x05: Or(Read(Read(pc++))); cycles += 3; break;
            case 0x15: Or(Read((byte)(Read(pc++) + x))); cycles += 4; break;
            case 0x08: Push((byte)(PackStatus() | 0x10)); cycles += 3; break;
            case 0x09: Or(Read(pc++)); cycles += 2; break;
            case 0x06:
                {
                    var address = Read(pc++);
                    var value = Read(address);
                    carry = (value & 0x80) != 0;
                    value = (byte)(value << 1);
                    Write(address, value, 4);
                    SetZeroNegative(value);
                    cycles += 5;
                    break;
                }
            case 0x0A: carry = (a & 0x80) != 0; LoadA((byte)(a << 1)); cycles += 2; break;
            case 0x26:
                {
                    var address = Read(pc++);
                    var value = Read(address);
                    var oldCarry = carry;
                    carry = (value & 0x80) != 0;
                    value = (byte)((value << 1) | (oldCarry ? 1 : 0));
                    Write(address, value, 4);
                    SetZeroNegative(value);
                    cycles += 5;
                    break;
                }
            case 0x2A:
                {
                    var oldCarry = carry;
                    carry = (a & 0x80) != 0;
                    LoadA((byte)((a << 1) | (oldCarry ? 1 : 0)));
                    cycles += 2;
                    break;
                }
            case 0x6A:
                {
                    var oldCarry = carry;
                    carry = (a & 1) != 0;
                    LoadA((byte)((a >> 1) | (oldCarry ? 0x80 : 0)));
                    cycles += 2;
                    break;
                }
            case 0x0D: Or(Read(ReadWordAndAdvance())); cycles += 4; break;
            case 0x0E:                                                                       // ASL abs
                {
                    var address = ReadWordAndAdvance();
                    var value = Read(address);
                    carry = (value & 0x80) != 0;
                    value = (byte)(value << 1);
                    Write(address, value, 5);
                    SetZeroNegative(value);
                    cycles += 6;
                    break;
                }
            case 0x2E:                                                                       // ROL abs
                {
                    var address = ReadWordAndAdvance();
                    var value = Read(address);
                    var oldCarry = carry;
                    carry = (value & 0x80) != 0;
                    value = (byte)((value << 1) | (oldCarry ? 1 : 0));
                    Write(address, value, 5);
                    SetZeroNegative(value);
                    cycles += 6;
                    break;
                }
            case 0x88: LoadY((byte)(y - 1)); cycles += 2; break;                              // DEY
            case 0x10: Branch(!negative); break;
            case 0x18: carry = false; cycles += 2; break;
            case 0x20: Call(); cycles += 6; break;
            case 0x25: And(Read(Read(pc++))); cycles += 3; break;
            case 0x35: And(Read((byte)(Read(pc++) + x))); cycles += 4; break;
            case 0x29: And(Read(pc++)); cycles += 2; break;
            case 0x24:
                {
                    var value = Read(Read(pc++));
                    zero = (a & value) == 0;
                    negative = (value & 0x80) != 0;
                    overflow = (value & 0x40) != 0;
                    cycles += 3;
                    break;
                }
            case 0x2C:
                {
                    var value = Read(ReadWordAndAdvance());
                    zero = (a & value) == 0;
                    negative = (value & 0x80) != 0;
                    overflow = (value & 0x40) != 0;
                    cycles += 4;
                    break;
                }
            case 0x28: UnpackStatus(Pop()); cycles += 4; break;
            case 0x30: Branch(negative); break;
            case 0x38: carry = true; cycles += 2; break;
            case 0x40:
                UnpackStatus(Pop());
                pc = (ushort)(Pop() | Pop() << 8);
                cycles += 6;
                if (InIrqHandler)
                {
                    irqDepth--;
                }

                break;
            case 0x48: Push(a); cycles += 3; break;
            case 0x45: LoadA((byte)(a ^ Read(Read(pc++)))); cycles += 3; break;
            case 0x55: LoadA((byte)(a ^ Read((byte)(Read(pc++) + x)))); cycles += 4; break;
            case 0x46:
                {
                    var address = Read(pc++);
                    var value = Read(address);
                    carry = (value & 1) != 0;
                    value >>= 1;
                    Write(address, value, 4);
                    SetZeroNegative(value);
                    cycles += 5;
                    break;
                }
            case 0x49: LoadA((byte)(a ^ Read(pc++))); cycles += 2; break;
            case 0x4A: carry = (a & 1) != 0; LoadA((byte)(a >> 1)); cycles += 2; break;
            case 0x4C: pc = ReadWord(pc); cycles += 3; break;
            case 0x4D: LoadA((byte)(a ^ Read(ReadWordAndAdvance()))); cycles += 4; break;
            case 0x4E:
                {
                    var address = ReadWordAndAdvance();
                    var value = Read(address);
                    carry = (value & 1) != 0;
                    value >>= 1;
                    Write(address, value, 5);
                    SetZeroNegative(value);
                    cycles += 6;
                    break;
                }
            case 0x60: Return(); cycles += 6; break;
            case 0x65: Add(Read(Read(pc++))); cycles += 3; break;
            case 0x66:
                {
                    var address = Read(pc++);
                    var value = Read(address);
                    var oldCarry = carry;
                    carry = (value & 1) != 0;
                    value = (byte)((value >> 1) | (oldCarry ? 0x80 : 0));
                    Write(address, value, 4);
                    SetZeroNegative(value);
                    cycles += 5;
                    break;
                }
            case 0x68: LoadA(Pop()); cycles += 4; break;
            case 0x69: Add(Read(pc++)); cycles += 2; break;
            case 0x6D: Add(Read(ReadWordAndAdvance())); cycles += 4; break;
            case 0x6E:
                {
                    var address = ReadWordAndAdvance();
                    var value = Read(address);
                    var oldCarry = carry;
                    carry = (value & 1) != 0;
                    value = (byte)((value >> 1) | (oldCarry ? 0x80 : 0));
                    Write(address, value, 5);
                    SetZeroNegative(value);
                    cycles += 6;
                    break;
                }
            case 0x75: Add(Read((byte)(Read(pc++) + x))); cycles += 4; break;
            case 0x58: interruptDisable = false; cycles += 2; break;
            case 0x78: interruptDisable = true; cycles += 2; break;
            case 0x84: Write(Read(pc++), y, 2); cycles += 3; break;
            case 0x85: Write(Read(pc++), a, 2); cycles += 3; break;
            case 0x86: Write(Read(pc++), x, 2); cycles += 3; break;
            case 0x8A: LoadA(x); cycles += 2; break;
            case 0x8C: Write(ReadWordAndAdvance(), y, 3); cycles += 4; break;
            case 0x8D: Write(ReadWordAndAdvance(), a, 3); cycles += 4; break;
            case 0x8E: Write(ReadWordAndAdvance(), x, 3); cycles += 4; break;
            case 0x90: Branch(!carry); break;
            case 0x91:
                {
                    var pointer = Read(pc++);
                    var address = (ushort)(Read(pointer) | Read((byte)(pointer + 1)) << 8);
                    Write((ushort)(address + y), a, 5);
                    cycles += 6;
                    break;
                }
            case 0x95: Write((byte)(Read(pc++) + x), a, 3); cycles += 4; break;
            case 0x99: Write((ushort)(ReadWordAndAdvance() + y), a, 4); cycles += 5; break;
            case 0x98: LoadA(y); cycles += 2; break;
            case 0x9A: stackPointer = x; cycles += 2; break;
            case 0x9D: Write((ushort)(ReadWordAndAdvance() + x), a, 4); cycles += 5; break;
            case 0xA0: LoadY(Read(pc++)); cycles += 2; break;
            case 0xA2: LoadX(Read(pc++)); cycles += 2; break;
            case 0xA4: LoadY(Read(Read(pc++))); cycles += 3; break;
            case 0xA5: LoadA(Read(Read(pc++))); cycles += 3; break;
            case 0xA6: LoadX(Read(Read(pc++))); cycles += 3; break;
            case 0xA8: LoadY(a); cycles += 2; break;
            case 0xA9: LoadA(Read(pc++)); cycles += 2; break;
            case 0xAA: LoadX(a); cycles += 2; break;
            case 0xBA: LoadX(stackPointer); cycles += 2; break;
            case 0xAC: LoadY(Read(ReadWordAndAdvance())); cycles += 4; break;
            case 0xAD: LoadA(Read(ReadWordAndAdvance())); cycles += 4; break;
            case 0xAE: LoadX(Read(ReadWordAndAdvance())); cycles += 4; break;
            case 0xB0: Branch(carry); break;
            case 0xB1:
                {
                    var pointer = Read(pc++);
                    var baseAddress = (ushort)(Read(pointer) | Read((byte)(pointer + 1)) << 8);
                    var address = (ushort)(baseAddress + y);
                    LoadA(Read(address));
                    cycles += 5 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0xB5: LoadA(Read((byte)(Read(pc++) + x))); cycles += 4; break;
            case 0xB9:
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + y);
                    LoadA(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0xBD:
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + x);
                    LoadA(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0xC5: Compare(a, Read(Read(pc++))); cycles += 3; break;
            case 0xC6:
                {
                    var address = Read(pc++);
                    var value = (byte)(Read(address) - 1);
                    Write(address, value, 4);
                    SetZeroNegative(value);
                    cycles += 5;
                    break;
                }
            case 0xC9: Compare(a, Read(pc++)); cycles += 2; break;
            case 0xC8: LoadY((byte)(y + 1)); cycles += 2; break;
            case 0xCA: LoadX((byte)(x - 1)); cycles += 2; break;
            case 0xCD: Compare(a, Read(ReadWordAndAdvance())); cycles += 4; break;
            case 0xCE:
                {
                    var address = ReadWordAndAdvance();
                    var value = (byte)(Read(address) - 1);
                    Write(address, value, 5);
                    SetZeroNegative(value);
                    cycles += 6;
                    break;
                }
            case 0xD0: Branch(!zero); break;
            case 0xD8: cycles += 2; break;
            case 0xEA: cycles += 2; break;                                                  // NOP
            case 0xC0: Compare(y, Read(pc++)); cycles += 2; break;
            case 0xCC: Compare(y, Read(ReadWordAndAdvance())); cycles += 4; break;           // CPY abs
            case 0xE0: Compare(x, Read(pc++)); cycles += 2; break;
            case 0xE6:
                {
                    var address = Read(pc++);
                    var value = (byte)(Read(address) + 1);
                    Write(address, value, 4);
                    SetZeroNegative(value);
                    cycles += 5;
                    break;
                }
            case 0xE8: LoadX((byte)(x + 1)); cycles += 2; break;
            case 0xEE:
                {
                    var address = ReadWordAndAdvance();
                    var value = (byte)(Read(address) + 1);
                    Write(address, value, 5);
                    SetZeroNegative(value);
                    cycles += 6;
                    break;
                }
            case 0xE5: Subtract(Read(Read(pc++))); cycles += 3; break;
            case 0x2D: And(Read(ReadWordAndAdvance())); cycles += 4; break;                // AND abs
            case 0xEC: Compare(x, Read(ReadWordAndAdvance())); cycles += 4; break;          // CPX abs
            case 0xFD:                                                                       // SBC abs,X
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + x);
                    Subtract(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0x7D:                                                                       // ADC abs,X
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + x);
                    Add(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0xDD:                                                                       // CMP abs,X
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + x);
                    Compare(a, Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0xFE:                                                                       // INC abs,X
                {
                    var address = (ushort)(ReadWordAndAdvance() + x);
                    var value = (byte)(Read(address) + 1);
                    Write(address, value, 6);
                    SetZeroNegative(value);
                    cycles += 7;
                    break;
                }
            case 0x1D:                                                                       // ORA abs,X
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + x);
                    Or(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0x3D:                                                                       // AND abs,X
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + x);
                    And(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0x19:                                                                       // ORA abs,Y
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + y);
                    Or(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0x39:                                                                       // AND abs,Y
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + y);
                    And(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0xBC:                                                                       // LDY abs,X
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + x);
                    LoadY(Read(address));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0x5D:                                                                       // EOR abs,X
                {
                    var baseAddress = ReadWordAndAdvance();
                    var address = (ushort)(baseAddress + x);
                    LoadA((byte)(a ^ Read(address)));
                    cycles += 4 + (CrossesPage(baseAddress, address) ? 1 : 0);
                    break;
                }
            case 0xE9: Subtract(Read(pc++)); cycles += 2; break;
            case 0xED: Subtract(Read(ReadWordAndAdvance())); cycles += 4; break;
            case 0xF0: Branch(zero); break;
            default: throw new InvalidOperationException($"Unsupported NES test opcode ${opcode:X2} at ${(ushort)(pc - 1):X4}.");
        }
    }

    private byte Read(ushort address)
    {
        if (TraceIoReads && address is >= 0x2000 and <= 0x4017)
        {
            IoReads.Add((address < 0x4000 ? (ushort)(0x2000 | (address & 0x07)) : address, cycles));
        }

        CountSwitchableWindowAccess(address);
        if (address < 0x2000)
        {
            var normalizedAddress = checked((ushort)(address & 0x07FF));
            var value = ram[normalizedAddress];
            if (TracedRamReadBytes?.Contains(normalizedAddress) is true)
            {
                (ramByteReads ??= []).Add(new NesRamByteRead(normalizedAddress, value, cycles));
            }

            return value;
        }

        if (address < 0x4000)
        {
            var register = (ushort)(0x2000 | (address & 0x07));
            if (register == 0x2002)
            {
                ppuWriteToggle = false;
                PpuStatusReadCycles.Add(cycles);
                var status = ppuStatus;
                if ((status & 0x80) != 0)
                {
                    VBlankWaitCompletions++;
                }

                ppuStatus &= 0x7F;
                return status;
            }

            if (register == 0x2004)
            {
                return oam[oamAddress];
            }

            if (register == 0x2007)
            {
                // A read below the palettes returns the PPU's read buffer, which then takes the byte at the address, so
                // a read of a byte reads once to fill the buffer and again for the byte; a palette read returns its byte.
                var read = PpuVram(ppuAddress);
                var value = NormalizePpuAddress(ppuAddress) >= 0x3F00 ? read : ppuReadBuffer;
                ppuReadBuffer = read;
                ppuAddress = (ushort)((ppuAddress + ((ppuControl & 0x04) != 0 ? 32 : 1)) & 0x3FFF);
                return value;
            }

            return 0;
        }

        if (address == 0x4015)
        {
            AdvanceDpcmState();
            return dpcmActive ? (byte)0x10 : (byte)0;
        }

        if (address == 0x4016)
        {
            var value = (byte)(0x40 | (controllerShift & 1));
            if (!controllerStrobe)
            {
                controllerShift = (byte)((controllerShift >> 1) | 0x80);
            }

            return value;
        }

        if (address < 0x8000)
        {
            if (address >= 0x6000 && prgRam is not null)
            {
                // A disabled PRG-RAM leaves the bus open: the last byte on it, the address's high byte.
                var value = PrgRamEnabled ? prgRam[address - 0x6000] : (byte)(address >> 8);
                if (PrgRamEnabled && TracedRamReadBytes?.Contains(address) is true)
                {
                    (ramByteReads ??= []).Add(new NesRamByteRead(address, value, cycles));
                }

                return value;
            }

            return 0;
        }

        if (mapper == 0)
        {
            return prg[(address - 0x8000) % prg.Length];
        }

        // MMC3 PRG mode 0 maps R6 at $8000-$9FFF and fixes $C000-$DFFF to the
        // second-to-last physical bank. Mode 1 swaps those two windows.
        var prgMode1 = PrgBankMode1;
        var bank = address switch
        {
            < 0xA000 => prgMode1 ? (byte)(prgBankCount - 2) : CurrentR6Bank,
            < 0xC000 => CurrentR7Bank,
            < 0xE000 => prgMode1 ? CurrentR6Bank : (byte)(prgBankCount - 2),
            _ => (byte)(prgBankCount - 1),
        };
        if (bank >= prgBankCount)
        {
            // Hardware would alias here; the harness reports it so a linker bug that selects a
            // bank the image does not contain cannot pass as a silently wrapped read.
            throw new InvalidOperationException(
                $"NES test CPU read ${address:X4} through PRG bank {bank}, beyond the {prgBankCount}-bank image.");
        }

        return prg[bank * 0x2000 + (address & 0x1FFF)];
    }

    private void Write(ushort address, byte value, int busCycleOffset)
    {
        CountSwitchableWindowAccess(address);
        if (address < 0x2000)
        {
            ram[address & 0x07FF] = value;
            var normalizedAddress = checked((ushort)(address & 0x07FF));
            if (TracedRamBytes.Contains(normalizedAddress))
            {
                ramByteWrites.Add(new NesRamByteWrite(normalizedAddress, value, cycles));
            }
            return;
        }

        if (address is >= 0x4000 and <= 0x4017)
        {
            ApuWrites.Add(new(address, value, cycles));
            switch (address)
            {
                case 0x4010:
                    dpcmControl = value;
                    break;
                case 0x4013:
                    dpcmLength = value;
                    break;
                case 0x4015:
                    AdvanceDpcmState();
                    if ((value & 0x10) == 0)
                    {
                        dpcmActive = false;
                    }
                    else if (!dpcmActive)
                    {
                        dpcmActive = true;
                        dpcmEndCycle = checked(cycles + DpcmDurationCycles());
                    }
                    break;
            }
        }

        if (address < 0x4000)
        {
            WritePpuRegister((ushort)(0x2000 | (address & 0x07)), value, cycles + busCycleOffset);
            return;
        }

        if (address == 0x4014)
        {
            var dmaStartCycle = cycles;
            var source = value << 8;
            var sourceSnapshot = new byte[256];
            for (var index = 0; index < 256; index++)
            {
                sourceSnapshot[index] = Read((ushort)(source + index));
            }

            var ramSnapshot = CaptureRamSnapshots ? (byte[])ram.Clone() : [];
            OamDmaTransfers.Add(new(value, dmaStartCycle, ramSnapshot, sourceSnapshot, scrollX, scrollY, ppuControl, RenderingEnabled));
            for (var index = 0; index < 256; index++)
            {
                var target = oamAddress++;
                oam[target] = sourceSnapshot[index];
                OamWrites.Add(new NesOamWrite(
                    (ushort)(NesRuntimeMemoryLayout.Sprite.OamShadow + target),
                    oam[target],
                    dmaStartCycle + 1 + index * 2L,
                    RenderingEnabled));
            }

            cycles += 513;
            return;
        }

        if (address == 0x4016)
        {
            var nextStrobe = (value & 1) != 0;
            if (nextStrobe || controllerStrobe)
            {
                controllerShift = ControllerState();
            }

            controllerStrobe = nextStrobe;
            return;
        }

        if (address is >= 0x6000 and < 0x8000)
        {
            if (prgRam is not null && PrgRamWritable)
            {
                prgRam[address - 0x6000] = value;
                cartridgeRamWrites.Add((address - 0x6000, value));
                if (TracedRamBytes.Contains(address))
                {
                    ramByteWrites.Add(new NesRamByteWrite(address, value, cycles));
                }
            }

            return;
        }

        // The MMC3 decodes its registers by address bits 13-15 and 0.
        switch (address & 0xE001)
        {
            case 0x8000:
                selectedRegister = value;
                BankSelectWrites.Add(value);
                break;
            case 0x8001:
                WriteBankData(value);
                break;
            case 0xA001:
                // PRG-RAM protect: bit 7 enables the RAM, bit 6 refuses its writes.
                prgRamProtect = value;
                prgRamProtectWrites.Add((value, cycles));
                break;
            case 0xC000:
                irqLatch = value;
                break;
            case 0xC001:
                // The next clock reloads the counter from the latch.
                irqCounter = 0;
                break;
            case 0xE000:
                irqEnabled = false;
                irqLine = false;
                break;
            case 0xE001:
                irqEnabled = true;
                break;
        }
    }

    private void WriteBankData(byte value)
    {
        var selectedBankRegister = SelectedBankRegister;
        if (selectedBankRegister == 6)
        {
            CurrentR6Bank = value;
            R6BankWrites.Add(value);
            HandleR6Injection(value);
        }
        else if (selectedBankRegister == 7)
        {
            CurrentR7Bank = value;
            R7BankWrites.Add(value);
        }
        else
        {
            ChrBankWrites.Add((selectedBankRegister, value));
            if (selectedBankRegister is 0 or 1)
            {
                var first = selectedBankRegister * 2;
                chrBanks[first] = value & 0xFE;
                chrBanks[first + 1] = (value & 0xFE) + 1;
            }
            else if (selectedBankRegister is >= 2 and <= 5)
            {
                chrBanks[selectedBankRegister + 2] = value;
            }
        }
    }

    private void AdvanceDpcmState()
    {
        while (dpcmActive && cycles >= dpcmEndCycle)
        {
            if ((dpcmControl & 0x40) == 0)
            {
                dpcmActive = false;
                return;
            }

            dpcmEndCycle = checked(dpcmEndCycle + DpcmDurationCycles());
        }
    }

    private long DpcmDurationCycles() =>
        checked(((long)dpcmLength * 16 + 1) * 8 * DpcmNtscPeriods[dpcmControl & 0x0F]);

    private void WritePpuRegister(ushort register, byte value, long writeCycle)
    {
        switch (register)
        {
            case 0x2000:
                ppuControl = value;
                scrollT = (ushort)((scrollT & ~0x0C00) | (value & 0x03) << 10);
                RecordScrollChange(writeCycle, setsV: false);
                PpuWrites.Add(new NesPpuWrite(register, value, null, writeCycle, RenderingEnabled, InIrqHandler));
                break;
            case 0x2001:
                var renderingEnabledBeforeWrite = RenderingEnabled;
                ppuMask = value;
                RecordScrollChange(writeCycle, setsV: false);
                PpuWrites.Add(new NesPpuWrite(register, value, null, writeCycle, renderingEnabledBeforeWrite, InIrqHandler));
                break;
            case 0x2003:
                oamAddress = value;
                PpuWrites.Add(new NesPpuWrite(register, value, null, writeCycle, RenderingEnabled, InIrqHandler));
                break;
            case 0x2004:
                oam[oamAddress] = value;
                OamWrites.Add(new NesOamWrite((ushort)(NesRuntimeMemoryLayout.Sprite.OamShadow + oamAddress), value, writeCycle, RenderingEnabled));
                oamAddress++;
                PpuWrites.Add(new NesPpuWrite(register, value, null, writeCycle, RenderingEnabled, InIrqHandler));
                break;
            case 0x2005:
                if (!ppuWriteToggle)
                {
                    scrollX = value;
                    scrollT = (ushort)((scrollT & ~0x001F) | value >> 3);
                    fineX = (byte)(value & 0x07);
                }
                else
                {
                    scrollY = value;
                    scrollT = (ushort)((scrollT & ~0x73E0) | (value & 0x07) << 12 | (value & 0xF8) << 2);
                }

                ppuWriteToggle = !ppuWriteToggle;
                RecordScrollChange(writeCycle, setsV: false);
                PpuWrites.Add(new NesPpuWrite(register, value, null, writeCycle, RenderingEnabled, InIrqHandler));
                break;
            case 0x2006:
                if (!ppuWriteToggle)
                {
                    ppuAddress = (ushort)((ppuAddress & 0x00FF) | (value & 0x3F) << 8);
                    scrollT = (ushort)((scrollT & 0x00FF) | (value & 0x3F) << 8);
                }
                else
                {
                    scrollT = (ushort)((scrollT & 0x7F00) | value);
                    // v = t, which $2005 writes between the two $2006 writes also shape.
                    ppuAddress = (ushort)(scrollT & 0x3FFF);
                    // The address goes on the PPU bus. $2007 accesses move it on only across a $1000 boundary, which
                    // is left out; during a line's fetches a split's name-table address keeps A12 low, as the fetch
                    // would, and any other address is an unsafe write.
                    DriveA12((ppuAddress & 0x1000) != 0, writeCycle * 3);
                }

                RecordScrollChange(writeCycle, setsV: ppuWriteToggle);
                ppuWriteToggle = !ppuWriteToggle;
                PpuWrites.Add(new NesPpuWrite(register, value, ppuWriteToggle ? null : ppuAddress, writeCycle, RenderingEnabled, InIrqHandler));
                break;
            case 0x2007:
                ppuMemory[NormalizePpuAddress(ppuAddress)] = value;
                PpuWrites.Add(new NesPpuWrite(register, value, ppuAddress, writeCycle, RenderingEnabled, InIrqHandler));
                ppuAddress = (ushort)((ppuAddress + ((ppuControl & 0x04) != 0 ? 32 : 1)) & 0x3FFF);
                break;
            default:
                PpuWrites.Add(new NesPpuWrite(register, value, null, writeCycle, RenderingEnabled, InIrqHandler));
                break;
        }
    }

    private void HandleR6Injection(byte bank)
    {
        if (nmiInjectionBank != bank)
        {
            return;
        }

        nmiInjectionBank = null;
        TriggerNmi();
    }

    private void TriggerNmi()
    {
        var startCycle = cycles;
        var returnPc = pc;
        var mapperBefore = new NesMapperState(CurrentR6Bank, CurrentR7Bank, selectedRegister);
        var registersBefore = new NesCpuRegisters(a, x, y);
        var accessesBefore = switchableWindowAccesses;
        Push((byte)(returnPc >> 8));
        Push((byte)returnPc);
        Push(PackStatus());
        pc = ReadWord(0xFFFA);
        cycles += 7;
        var entry = pc;
        var lowest = pc;
        var highest = pc;
        nmiDepth++;
        // World activation may publish one bounded 32-byte nametable quantum in NMI in
        // addition to the frame signal. Keep this as an instruction guard, not a timing gate.
        var guard = 2048;
        do
        {
            lowest = Math.Min(lowest, pc);
            highest = Math.Max(highest, pc);
            Step();
        }
        while (pc != returnPc && --guard > 0);
        nmiDepth--;
        if (pc != returnPc)
        {
            throw new InvalidOperationException("NES test NMI handler did not return.");
        }
        NmiObservations.Add(new NesNmiObservation(
            startCycle,
            cycles,
            returnPc,
            entry,
            mapperBefore,
            new NesMapperState(CurrentR6Bank, CurrentR7Bank, selectedRegister),
            registersBefore,
            new NesCpuRegisters(a, x, y),
            lowest,
            highest,
            switchableWindowAccesses - accessesBefore));
        NmiCompletionCycles.Add(cycles);
        NmiCount++;
    }

    private byte PackStatus() => (byte)(
        0x20 |
        (negative ? 0x80 : 0) |
        (overflow ? 0x40 : 0) |
        (interruptDisable ? 0x04 : 0) |
        (zero ? 0x02 : 0) |
        (carry ? 0x01 : 0));

    private void UnpackStatus(byte status)
    {
        negative = (status & 0x80) != 0;
        overflow = (status & 0x40) != 0;
        interruptDisable = (status & 0x04) != 0;
        zero = (status & 0x02) != 0;
        carry = (status & 0x01) != 0;
    }

    private ushort ReadWordAndAdvance()
    {
        var value = ReadWord(pc);
        pc += 2;
        return value;
    }

    private ushort ReadWord(ushort address) => (ushort)(Read(address) | Read((ushort)(address + 1)) << 8);

    private void Call()
    {
        var target = ReadWord(pc);
        var returnAddress = (ushort)(pc + 1);
        Push((byte)(returnAddress >> 8));
        Push((byte)returnAddress);
        pc = target;
    }

    private void Return() => pc = (ushort)((Pop() | Pop() << 8) + 1);

    private void Branch(bool condition)
    {
        var delta = unchecked((sbyte)Read(pc++));
        cycles += 2;
        if (condition)
        {
            var baseAddress = pc;
            pc = (ushort)(baseAddress + delta);
            cycles++;
            if (CrossesPage(baseAddress, pc))
            {
                cycles++;
            }
        }
    }

    private static bool CrossesPage(ushort baseAddress, ushort address) =>
        (baseAddress & 0xFF00) != (address & 0xFF00);

    private byte SelectedBankRegister => (byte)(selectedRegister & 0x07);

    private bool PrgBankMode1 => (selectedRegister & 0x40) != 0;

    // Counting every access an interrupt handler makes through the active MMC3 switchable PRG
    // windows is what turns "the handler is bank-neutral" into an observation instead of an
    // assumption: a non-fixed-resident handler fetches its own instructions from here. Mapper 0 has
    // no switchable window, so nothing there is counted.
    private void CountSwitchableWindowAccess(ushort address)
    {
        if (nmiDepth > 0 && mapper != 0 && IsSwitchablePrgAddress(address))
        {
            switchableWindowAccesses++;
        }
    }

    private bool IsSwitchablePrgAddress(ushort address) =>
        address switch
        {
            >= 0x8000 and < 0xA000 => !PrgBankMode1,
            >= 0xA000 and < 0xC000 => true,
            >= 0xC000 and < 0xE000 => PrgBankMode1,
            _ => false,
        };

    private void Push(byte value) => ram[0x0100 | stackPointer--] = value;
    private byte Pop() => ram[0x0100 | ++stackPointer];

    private void LoadA(byte value)
    {
        a = value;
        SetZeroNegative(value);
    }

    private void LoadX(byte value)
    {
        x = value;
        SetZeroNegative(value);
    }

    private void LoadY(byte value)
    {
        y = value;
        SetZeroNegative(value);
    }

    private void And(byte value) => LoadA((byte)(a & value));

    private void Or(byte value) => LoadA((byte)(a | value));

    private void Add(byte value)
    {
        var result = a + value + (carry ? 1 : 0);
        carry = result > byte.MaxValue;
        LoadA((byte)result);
    }

    private void Subtract(byte value)
    {
        var result = a - value - (carry ? 0 : 1);
        carry = result >= 0;
        LoadA((byte)result);
    }

    private void Compare(byte left, byte right)
    {
        var result = left - right;
        carry = left >= right;
        zero = left == right;
        negative = (result & 0x80) != 0;
    }

    private void SetZeroNegative(byte value)
    {
        zero = value == 0;
        negative = (value & 0x80) != 0;
    }

    private byte ControllerState()
    {
        if (Held.Count == 0) return 0;
        byte state = 0;
        if (Held.Contains("a")) state |= 1 << 0;
        if (Held.Contains("b")) state |= 1 << 1;
        if (Held.Contains("select")) state |= 1 << 2;
        if (Held.Contains("start")) state |= 1 << 3;
        if (Held.Contains("up")) state |= 1 << 4;
        if (Held.Contains("down")) state |= 1 << 5;
        if (Held.Contains("left")) state |= 1 << 6;
        if (Held.Contains("right")) state |= 1 << 7;
        return state;
    }

    private ushort NormalizePpuAddress(ushort address)
    {
        var normalized = (ushort)(address & 0x3FFF);
        if (normalized is >= 0x3000 and < 0x3F00)
        {
            normalized -= 0x1000;
        }

        if (normalized >= 0x3F00)
        {
            normalized = (ushort)(0x3F00 + (normalized - 0x3F00) % 0x20);
            if ((normalized & 0x13) == 0x10)
            {
                normalized -= 0x10;
            }

            return normalized;
        }

        if (normalized is < 0x2000 or >= 0x3000 || fourScreen)
        {
            return normalized;
        }

        var table = (normalized - 0x2000) / 0x400;
        var offset = (normalized - 0x2000) % 0x400;
        var physicalTable = verticalMirroring ? table % 2 : table / 2;
        return (ushort)(0x2000 + physicalTable * 0x400 + offset);
    }

    private enum PpuFetch
    {
        NameTable,
        Background,
        Sprite,
    }

    // The PPU's temporary scroll address t, fine X and PPUCTRL.
    private readonly record struct ScrollRegisters(ushort T, byte FineX, byte Control, byte Mask);

    private readonly record struct ScrollChange(long PpuCycle, ScrollRegisters Registers, bool SetsV);

    private readonly record struct LineScroll(ushort V, byte FineX, byte Control, byte Mask);
}
