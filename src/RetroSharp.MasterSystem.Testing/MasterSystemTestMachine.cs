namespace RetroSharp.MasterSystem.Testing;

using Zafiro.MasterSystem.Debug.Core;
using Zafiro.MasterSystem.Debug.Emulator;

/// <summary>
/// Headless Master System or Game Gear for tests, backed by the in-process emulator session of the
/// Zafiro.MasterSystem.Debug.Mcp debugger. Tests hold buttons, advance whole frames, and read RAM, VRAM, CRAM, VDP state,
/// the screen, resets, and the video writes of a frame with the scanline they happened on.
/// </summary>
public sealed class MasterSystemTestMachine
{
    private const int MaximumTracedWrites = 16384;
    private const int VramSize = 0x4000;
    // Ports $40-$7F write the PSG on a Master System.
    private const int PsgPorts = 0x40;
    private const int PsgPortCount = 0x40;
    private readonly SmsDebugSession session = new();
    private readonly int resetBreakpoint;
    private readonly int psgWatch;
    private readonly bool gameGear;
    private List<BusAccess> psgWrites = [];
    private int? cramWatchId;
    private int? registerWatchId;
    private List<BusAccess> videoRegisterWrites = [];
    private int? watchedWriteId;
    private int? watchedReadId;
    private ushort? watchedWriteAddress;
    private readonly Dictionary<int, ushort> tracedWriteIds = [];
    private List<BusAccess> tracedWrites = [];
    private long instructions;
    private int? cartridgeRamWatchId;
    private readonly List<(int Place, int Value)> cartridgeRamWrites = [];

    /// <param name="rom">The cartridge's ROM.</param>
    /// <param name="gameGear">Whether the console is a Game Gear.</param>
    /// <param name="cartridgeRam">
    /// What the cartridge's battery-backed RAM kept while the console was off, from its first byte; null for a RAM as the
    /// emulator starts it. A power cycle is a new machine given what the last one's RAM holds (<see cref="CartridgeRam"/>),
    /// as the emulator's own reset (<see cref="SmsDebugSession.Reset"/>) carries it.
    /// </param>
    public MasterSystemTestMachine(byte[] rom, bool gameGear = false, byte[]? cartridgeRam = null)
    {
        ArgumentNullException.ThrowIfNull(rom);
        this.gameGear = gameGear;
        session.LoadRomBytes(rom, system: gameGear ? "gg" : "sms", fm: false);
        if (cartridgeRam is not null)
        {
            session.WriteMemory(0, cartridgeRam, "cartram");
        }

        resetBreakpoint = session.SetBreakpoint(0x0000).Id;
        psgWatch = session.SetWatchpoint(PsgPorts, PsgPortCount, "io").Id;
    }

    /// <summary>The bytes of the Sega mapper's cartridge RAM, both of its 16 KiB banks.</summary>
    public const int CartridgeRamBytes = 0x8000;

    /// <summary>A copy of what the cartridge's battery-backed RAM holds now, from its first byte.</summary>
    public byte[] CartridgeRam => session.ReadMemory(0, CartridgeRamBytes, "cartram").Bytes;

    /// <summary>Whether the mapper maps the cartridge RAM over slot 2 now ($FFFC bit 3).</summary>
    public bool CartridgeRamOpen => session.GetState().CartridgeRamEnabled;

    /// <summary>
    /// The bytes the program wrote to the cartridge RAM since <see cref="WatchCartridgeRamWrites"/>, in order, each by its
    /// place from the RAM's first byte.
    /// </summary>
    public IReadOnlyList<(int Place, int Value)> CartridgeRamWrites => cartridgeRamWrites;

    /// <summary>
    /// Records every CPU write to slot 2 made while the cartridge RAM is mapped there, for <see cref="CartridgeRamWrites"/>.
    /// </summary>
    public void WatchCartridgeRamWrites()
    {
        cartridgeRamWatchId ??= session.SetWatchpoint(CartridgeRamWindow, CartridgeRamWindowBytes, access: "write").Id;
    }

    // Slot 2, where the mapper maps the RAM's first bank.
    private const int CartridgeRamWindow = 0x8000;
    private const int CartridgeRamWindowBytes = 0x4000;

    /// <summary>Whether the machine is a Game Gear, which shows a window of the VDP's image.</summary>
    public bool GameGear => gameGear;

    /// <summary>Held buttons for player 1: up, down, left, right, 1, 2 and pause.</summary>
    public HashSet<string> Held { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Times execution returned to the reset vector after boot.</summary>
    public int ResetCount { get; private set; }

    /// <summary>
    /// VRAM writes of the last frame run, each with its cycle and scanline. During active display the
    /// VDP needs time between accesses, so safety evidence comes from these timings.
    /// </summary>
    public IReadOnlyList<BusAccess> LastFrameVramWrites { get; private set; } = [];

    /// <summary>
    /// The CRAM and VDP register writes of the last frame run once <see cref="WatchVideoRegisterWrites"/>
    /// is on, each with its scanline: a scroll register or color changed during the active display
    /// tears or flickers the picture, as a VRAM write there may corrupt it.
    /// </summary>
    public IReadOnlyList<BusAccess> LastFrameVideoRegisterWrites { get; private set; } = [];

    /// <summary>The bytes the program wrote to the SN76489 PSG during the last frame run, in order.</summary>
    public IReadOnlyList<byte> LastFramePsgWrites => LastFramePsgAccesses.Select(access => access.Value).ToArray();

    /// <summary>The PSG writes of the last frame run, in order, each with the port it went to.</summary>
    public IReadOnlyList<BusAccess> LastFramePsgAccesses { get; private set; } = [];

    /// <summary>CPU writes to the address <see cref="WatchWrites"/> names during the last frame run.</summary>
    public int LastFrameWatchedWrites { get; private set; }

    /// <summary>CPU reads of the address <see cref="WatchReads"/> names during the last frame run.</summary>
    public int LastFrameWatchedReads { get; private set; }

    /// <summary>
    /// The writes to the addresses <see cref="TraceWritesTo"/> names during the last frame run, in
    /// order, each with the byte written.
    /// </summary>
    public IReadOnlyList<BusAccess> LastFrameTracedWrites { get; private set; } = [];

    /// <summary>
    /// Called at each write to an address <see cref="TraceWritesTo"/> names, where the machine stops
    /// right after it, so a test can read the memory as that write left it: every run of the machine,
    /// <see cref="RunFrame"/> and <see cref="RunUntilCondition"/>, passes its stops through
    /// <see cref="TracedWrite"/>.
    /// </summary>
    public Action<BusAccess>? OnTracedWrite { get; set; }

    /// <summary>
    /// Runs until <paramref name="condition"/> holds or the run stops at a breakpoint or watchpoint, as
    /// the debugger's own run does, calling <see cref="OnTracedWrite"/> when it stops at a traced write.
    /// </summary>
    public RunResult RunUntilCondition(string condition)
    {
        var run = session.RunUntilCondition(condition);
        TracedWrite(run);
        return run;
    }

    /// <summary>
    /// Counts CPU reads of <paramref name="address"/> in each frame, such as a byte one routine reads
    /// once per call, so tests can count calls without a RAM counter.
    /// </summary>
    public void WatchReads(ushort address)
    {
        if (watchedReadId is { } previous)
        {
            session.ClearWatchpoint(previous);
        }

        watchedReadId = session.SetWatchpoint(address, space: "cpu", access: "read").Id;
    }

    /// <summary>
    /// Records every CRAM and VDP register write in each frame, for <see cref="LastFrameVideoRegisterWrites"/>.
    /// </summary>
    public void WatchVideoRegisterWrites()
    {
        if (cramWatchId is not null)
        {
            return;
        }

        cramWatchId = session.SetWatchpoint(0, gameGear ? 64 : 32, "cram").Id;
        registerWatchId = session.SetWatchpoint(0, 11, "vdp").Id;
    }

    /// <summary>
    /// Records every CPU write to <paramref name="addresses"/>, with its value, in each frame, in place
    /// of the addresses traced before. The emulator reports one write watchpoint per address, so the
    /// addresses must differ from each other and from the <see cref="WatchWrites"/> one.
    /// </summary>
    public void TraceWritesTo(params ushort[] addresses)
    {
        if (addresses.Distinct().Count() != addresses.Length || (watchedWriteAddress is { } watched && addresses.Contains(watched)))
        {
            throw new ArgumentException("Each address is watched for writes once.", nameof(addresses));
        }

        foreach (var id in tracedWriteIds.Keys)
        {
            session.ClearWatchpoint(id);
        }

        tracedWriteIds.Clear();
        foreach (var address in addresses)
        {
            tracedWriteIds[session.SetWatchpoint(address, space: "cpu", access: "write").Id] = address;
        }
    }

    /// <summary>
    /// Counts CPU writes to <paramref name="address"/> in each frame, such as a variable the program
    /// writes once per loop iteration, so tests can count gameplay ticks without a RAM counter.
    /// </summary>
    public void WatchWrites(ushort address)
    {
        if (tracedWriteIds.ContainsValue(address))
        {
            throw new ArgumentException("Each address is watched for writes once.", nameof(address));
        }

        if (watchedWriteId is { } previous)
        {
            session.ClearWatchpoint(previous);
        }

        watchedWriteId = session.SetWatchpoint(address).Id;
        watchedWriteAddress = address;
    }

    /// <summary>
    /// The emulator's debug session for the operations the Zafiro.MasterSystem.Debug.Mcp debugger exposes: breakpoints,
    /// watchpoints, stepping, disassembly, sprite and tilemap dumps, and symbols.
    /// </summary>
    public SmsDebugSession Debugger => session;

    /// <summary>
    /// The emulator numbers lines from the top border: 27 border lines, then the 192 active lines. Its
    /// frame counter advances at line 0, inside the vertical blank, so a frame here ends at the first
    /// active line instead, where the program's VBlank work is done and the screen shows the state.
    /// </summary>
    public const int FirstActiveLine = 27;

    public const int ActiveLines = 192;

    /// <summary>Whether a line of the emulator's numbering draws the picture, where VRAM access is limited.</summary>
    public static bool IsActiveDisplayLine(int scanline) =>
        scanline >= FirstActiveLine && scanline < FirstActiveLine + ActiveLines;

    /// <summary>The lines of a frame, NTSC on both models.</summary>
    public const int LinesPerFrame = 262;

    /// <summary>A line of the emulator's numbering as the VDP counts it, from the first active line.</summary>
    public static int DisplayLine(int scanline) => (scanline - FirstActiveLine + LinesPerFrame) % LinesPerFrame;

    /// <summary>
    /// The pad's name for a portable button, as <see cref="Held"/> takes it: A and B are buttons 2 and 1, Start is Pause
    /// (Start on the Game Gear), and Select, which the pad lacks, is none (ADR 0008).
    /// </summary>
    public static string? PadButton(string button) => button.ToLowerInvariant() switch
    {
        "a" => "2",
        "b" => "1",
        "start" => "pause",
        "select" => null,
        var name => name,
    };

    public void RunFrame()
    {
        session.SetController(string.Join(' ', Held));
        var writes = new List<BusAccess>();
        var watchedWrites = 0;
        var watchedReads = 0;
        psgWrites = [];
        tracedWrites = [];
        videoRegisterWrites = [];
        var nextFrame = session.GetState().Frames + 1;
        while (true)
        {
            var trace = session.TraceWrites("vram", frames: 1, maxEntries: MaximumTracedWrites);
            if (trace.Truncated)
            {
                throw new InvalidOperationException($"A frame made more than {MaximumTracedWrites} VRAM writes.");
            }

            writes.AddRange(trace.Writes);
            instructions += trace.Result.InstructionsExecuted;
            if (trace.Result.Reason == "frame_complete")
            {
                break;
            }

            if (HandleStopAndCheckCrossed(trace.Result, () => session.GetState().Frames >= nextFrame, writes, vramWatch: null, ref watchedWrites, ref watchedReads))
            {
                break;
            }
        }

        // The rest of the vertical blank, up to the first active line, tracing VRAM writes through a
        // watchpoint over all of VRAM.
        var vramWatch = session.SetWatchpoint(0, VramSize, "vram").Id;
        try
        {
            while (true)
            {
                var run = session.RunUntilCondition($"SCANLINE == {FirstActiveLine}");
                instructions += run.InstructionsExecuted;
                if (run.Reason == "condition")
                {
                    break;
                }

                if (HandleStopAndCheckCrossed(run, () => session.ReadVdpState().Scanline >= FirstActiveLine, writes, vramWatch, ref watchedWrites, ref watchedReads))
                {
                    break;
                }
            }
        }
        finally
        {
            session.ClearWatchpoint(vramWatch);
        }

        if (writes.Count > MaximumTracedWrites)
        {
            throw new InvalidOperationException($"A frame made more than {MaximumTracedWrites} VRAM writes.");
        }

        LastFrameVramWrites = writes;
        LastFrameWatchedWrites = watchedWrites;
        LastFrameWatchedReads = watchedReads;
        LastFrameTracedWrites = tracedWrites;
        LastFramePsgAccesses = psgWrites;
        LastFrameVideoRegisterWrites = videoRegisterWrites;
    }

    // A stop other than the end of the run: the reset breakpoint (resumed past, counted unless it is
    // power-on, before any instruction ran), or a watched read or write (already done); anything
    // else is a failure.
    // Handles a stop before a frame boundary (the frame's completion, then the first active line) and
    // tells whether the stopped instruction already crossed it: running on from there would reach
    // the boundary only a frame later.
    private bool HandleStopAndCheckCrossed(
        RunResult result,
        Func<bool> crossed,
        List<BusAccess> vramWrites,
        int? vramWatch,
        ref int watchedWrites,
        ref int watchedReads)
    {
        if (result.Reason == "watchpoint" && result.WatchpointId == vramWatch)
        {
            vramWrites.Add(result.Access ?? throw new InvalidOperationException("A VRAM watchpoint stopped without its access."));
        }
        else
        {
            HandleStop(result, ref watchedWrites, ref watchedReads);
        }

        return crossed();
    }

    private void HandleStop(RunResult result, ref int watchedWrites, ref int watchedReads)
    {
        if (TracedWrite(result) is { } traced)
        {
            tracedWrites.Add(traced);
            return;
        }

        switch (result.Reason)
        {
            case "breakpoint" when result.BreakpointId == resetBreakpoint:
                if (instructions != 0)
                {
                    ResetCount++;
                }

                return;
            case "watchpoint" when result.WatchpointId == watchedWriteId:
                watchedWrites++;
                return;
            case "watchpoint" when result.WatchpointId == watchedReadId:
                watchedReads++;
                return;
            case "watchpoint" when result.WatchpointId is { } videoId && (videoId == cramWatchId || videoId == registerWatchId):
                videoRegisterWrites.Add(result.Access ?? throw new InvalidOperationException("A video register watchpoint stopped without its access."));
                return;
            case "watchpoint" when result.WatchpointId == cartridgeRamWatchId:
                if (result.State.CartridgeRamEnabled)
                {
                    var write = result.Access ?? throw new InvalidOperationException("A cartridge RAM watchpoint stopped without its access.");
                    cartridgeRamWrites.Add((write.Address - CartridgeRamWindow, write.Value));
                }

                return;
            case "watchpoint" when result.WatchpointId == psgWatch:
                psgWrites.Add(result.Access ?? throw new InvalidOperationException("A PSG watchpoint stopped without its access."));
                return;
            default:
                throw new InvalidOperationException($"The frame stopped early: {result.Reason}.");
        }
    }

    // A stop at a write to an address TraceWritesTo names, which OnTracedWrite hears of; null for any other stop.
    private BusAccess? TracedWrite(RunResult run)
    {
        if (run.Reason != "watchpoint" || run.WatchpointId is not { } id || !tracedWriteIds.ContainsKey(id))
        {
            return null;
        }

        var traced = run.Access ?? throw new InvalidOperationException("A traced write stopped without its access.");
        OnTracedWrite?.Invoke(traced);
        return traced;
    }

    /// <summary>
    /// Runs until the CPU is about to execute the instruction at <paramref name="address"/>, with <paramref name="bank"/>
    /// in slot 2 when one is given, stopped at a breakpoint of the debugger the sms-debug server runs; the machine's own
    /// stops go on as in a frame. False when the CPU does not get there within <paramref name="frames"/> frames.
    /// </summary>
    public bool RunUntilExecuting(ushort address, int? bank, int frames)
    {
        session.SetController(string.Join(' ', Held));
        var breakpoint = session.SetBreakpoint(address, bank: bank).Id;
        var end = session.GetState().Frames + frames;
        var watchedWrites = 0;
        var watchedReads = 0;
        try
        {
            for (var left = frames; left > 0;)
            {
                var run = session.RunFrame(Math.Min(left, 600));
                instructions += run.InstructionsExecuted;
                if (run.Reason == "breakpoint" && run.BreakpointId == breakpoint)
                {
                    return true;
                }

                if (run.Reason != "frame_complete")
                {
                    HandleStop(run, ref watchedWrites, ref watchedReads);
                }

                left = (int)(end - run.State.Frames);
            }

            return false;
        }
        finally
        {
            session.ClearBreakpoint(breakpoint);
        }
    }

    public void RunFrames(int count)
    {
        for (var frame = 0; frame < count; frame++)
        {
            RunFrame();
        }
    }

    /// <summary>A byte as the CPU sees it, such as work RAM at <c>$C000-$DFFF</c>.</summary>
    public byte Peek(ushort address) => session.ReadMemory(address, 1).Bytes[0];

    /// <summary>Writes a byte of work RAM, where a test poses a runtime state it cannot reach in a few frames.</summary>
    public void Poke(ushort address, byte value) => session.WriteMemory(address, [value]);

    /// <summary>
    /// Fills the console's RAM with <paramref name="value"/> before the program runs, as its RAM holds whatever it powers
    /// on with: a test proves with it that the program reads nothing it never wrote.
    /// </summary>
    public void FillRamAtPowerOn(byte value) => session.WriteMemory(RamStart, Enumerable.Repeat(value, RamBytes).ToArray());

    /// <summary>The console's work RAM, as the CPU sees it before its mirror at <c>$E000</c>.</summary>
    public const int RamStart = 0xC000;

    public const int RamBytes = 0x2000;

    /// <summary>The address ranges, first and last byte, of the work RAM <see cref="Peek"/> and <see cref="Poke"/> reach as RAM.</summary>
    public static IReadOnlyList<(int First, int Last)> RamRanges { get; } = [(RamStart, RamStart + RamBytes - 1)];

    public byte[] Vram(int address, int length) => session.ReadMemory(address, length, "vram").Bytes;

    public byte[] Cram(int index, int length) => session.ReadMemory(index, length, "cram").Bytes;

    public byte VdpRegister(int index) => session.ReadMemory(index, 1, "vdp").Bytes[0];

    public VdpState Vdp => session.ReadVdpState();

    public bool DisplayEnabled => Vdp.DisplayEnabled;

    public CpuRegisters Registers => session.ReadRegisters();

    /// <summary>The rendered screen as 0xRRGGBB pixels, row-major, <see cref="VdpState.Width"/> wide.</summary>
    public uint[] ScreenPixels() => session.ScreenPixels();

    public byte[] CaptureScreenPng() => session.CaptureScreen();
}
