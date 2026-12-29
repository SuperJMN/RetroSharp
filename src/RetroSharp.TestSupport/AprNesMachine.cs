namespace RetroSharp.TestSupport;

using AprNes;

/// <summary>
/// One instruction, or the entry of an interrupt, by the cycles <see cref="AprNesMachine"/> counts. A DMA that halts the
/// CPU counts in the instruction it halts.
/// </summary>
internal readonly record struct AprNesStep(ushort ProgramCounter, long Start, long End, bool InInterrupt);

/// <summary>
/// An NES written by others: AprNes, which steps its CPU, PPU and mapper one cycle at a time and shares no code with
/// <c>NesTestCpu</c>, whose cycles the timing tests check against it. It is an NTSC console from power-on with its RAM
/// cleared, and counts CPU cycles from the first instruction, after the reset sequence. AprNes keeps its machine in
/// static fields, so only one lives at a time: another waits until it is disposed.
/// </summary>
internal sealed class AprNesMachine : IDisposable
{
    private static readonly SemaphoreSlim OnlyOne = new(1, 1);
    private static readonly string[] Buttons = ["a", "b", "select", "start", "up", "down", "left", "right"];
    private readonly byte[] ram = new byte[0x800];
    private readonly ushort[] handlers;
    private readonly Stack<byte> interrupted = [];
    private readonly long firstCycle;

    internal AprNesMachine(byte[] rom)
    {
        var vectors = 16 + (rom[4] * 0x4000) - 6;
        handlers = [Vector(vectors), Vector(vectors + 4)];
        OnlyOne.Wait();
        if (!NesCore.DebugLoad(rom))
        {
            OnlyOne.Release();
            throw new InvalidOperationException("AprNes rejected the ROM.");
        }

        firstCycle = (long)NesCore.DebugReadRegisters().Cycles;
        NesCore.DebugSetMemoryObservers(
            (address, value, _) =>
            {
                if (address < 0x2000)
                {
                    ram[address & 0x7FF] = value;
                }

                OnWrite?.Invoke(address, value);
            },
            (address, _) => OnRead?.Invoke(address));

        ushort Vector(int offset) => (ushort)(rom[offset] | rom[offset + 1] << 8);
    }

    internal Action<ushort, byte>? OnWrite { get; set; }

    internal Action<ushort>? OnRead { get; set; }

    internal long Cycles => (long)NesCore.DebugReadRegisters().Cycles - firstCycle;

    internal byte StackPointer => NesCore.DebugReadRegisters().Sp;

    /// <summary>The N flag, which after a <c>BIT</c> or a load of PPUSTATUS is its vertical-blank flag.</summary>
    internal bool Negative => NesCore.DebugReadRegisters().Negative;

    internal int Scanline => NesCore.DebugReadPpuState().Scanline;

    internal bool RenderingEnabled => NesCore.DebugReadPpuState().RenderingEnabled;

    /// <summary>The last frame's 256 by 240 pixels, row by row, each its color in the NES palette, from 0 to 63.</summary>
    internal byte[] Frame() => NesCore.DebugReadPaletteIndices();

    /// <summary>The console's work RAM, as the CPU's writes left it.</summary>
    internal byte Ram(ushort address) => ram[address];

    internal void Hold(IReadOnlySet<string> held)
    {
        for (byte button = 0; button < Buttons.Length; button++)
        {
            if (held.Contains(Buttons[button]))
            {
                NesCore.P1_ButtonPress(button);
            }
            else
            {
                NesCore.P1_ButtonUnPress(button);
            }
        }
    }

    internal AprNesStep Step()
    {
        var before = NesCore.DebugReadRegisters();
        var start = Cycles;
        NesCore.DebugStepInstruction();
        var after = NesCore.DebugReadRegisters();
        var entered = handlers.Contains(after.Pc) && after.Sp == (byte)(before.Sp - 3);
        var step = new AprNesStep(before.Pc, start, Cycles, entered || interrupted.Count > 0);
        if (entered)
        {
            interrupted.Push(before.Sp);
        }
        else if (interrupted.TryPeek(out var level) && after.Sp == level)
        {
            interrupted.Pop();
        }

        return step;
    }

    public void Dispose()
    {
        Hold(new HashSet<string>());
        NesCore.DebugSetMemoryObservers(null, null);
        OnlyOne.Release();
    }
}
