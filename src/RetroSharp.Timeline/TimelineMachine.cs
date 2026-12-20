namespace RetroSharp.Timeline;

using RetroSharp.GameBoy.Testing;
using RetroSharp.MasterSystem.Testing;

/// <summary>
/// The machine a timeline runs a ROM on, as its loop sees it: a frame with the buttons held, the RAM the host's transport
/// reads and writes, the RAM a watch may name, the frame's unsafe video writes and the resets. Each target's piece is
/// read from the test machine that owns it, as its tests read it: the Game Boy on <see cref="GameBoyTestCpu"/>, the Master
/// System and the Game Gear on <see cref="MasterSystemTestMachine"/>.
/// </summary>
internal abstract class TimelineMachine
{
    /// <summary>The targets the timeline runs, by the ids a game manifest names them.</summary>
    internal static readonly IReadOnlyList<string> Targets = ["gb", "sms", "gg"];

    /// <summary>The resets after power-on.</summary>
    internal abstract int Resets { get; }

    /// <summary>The address ranges, first and last byte, of the RAM <see cref="ByteAt"/> reaches.</summary>
    internal abstract IReadOnlyList<(int First, int Last)> RamRanges { get; }

    /// <summary>The RAM <see cref="ByteAt"/> reaches, for a message.</summary>
    internal string Ram => string.Join(" and ", RamRanges.Select(range => $"${range.First:X4}-${range.Last:X4}"));

    /// <summary>The machine of a game manifest's target, powered on with <paramref name="rom"/>; null for a target the timeline does not run.</summary>
    internal static TimelineMachine? For(string target, byte[] rom) => target switch
    {
        "gb" => new GameBoy(rom),
        "sms" => new MasterSystem(rom, gameGear: false),
        "gg" => new MasterSystem(rom, gameGear: true),
        _ => null,
    };

    /// <summary>
    /// Runs one frame with <paramref name="held"/> down, by the portable names, and returns its unsafe video writes;
    /// throws <see cref="MachineFaultException"/> when the ROM stops the machine.
    /// </summary>
    internal abstract IReadOnlyList<UnsafeVideoWrite> RunFrame(IReadOnlySet<string> held);

    internal abstract int ByteAt(int address);

    internal abstract void SetByteAt(int address, int value);

    /// <summary>
    /// Any byte of the CPU bus, as RetroArch's <c>READ_CORE_MEMORY</c> gives it on a core that maps it (Gambatte), for the
    /// host's look at the screen; null on a machine whose console gives no video memory, as PicoDrive's.
    /// </summary>
    internal virtual Func<int, int>? BusAt => null;

    /// <summary>Whether <see cref="ByteAt"/> reaches an address.</summary>
    internal bool IsRam(int address) => RamRanges.Any(range => address >= range.First && address <= range.Last);

    /// <summary>
    /// The Game Boy, with LY driven by cycles and VRAM writes taken only where the hardware takes them; a frame is a
    /// physical frame, and the rule of an unsafe write is <see cref="VramWrite.Unsafe"/> and <see cref="OamWrite.Unsafe"/>.
    /// </summary>
    private sealed class GameBoy(byte[] rom) : TimelineMachine
    {
        private readonly GameBoyTestCpu cpu = new(rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        private int vramWrites;
        private int oamWrites;

        internal override int Resets => cpu.ResetCount;

        internal override IReadOnlyList<(int First, int Last)> RamRanges => GameBoyTestCpu.WramRanges;

        internal override IReadOnlyList<UnsafeVideoWrite> RunFrame(IReadOnlySet<string> held)
        {
            cpu.Held.Clear();
            cpu.Held.UnionWith(held);
            try
            {
                cpu.RunPhysicalFrame();
            }
            catch (GameBoyFaultException exception)
            {
                throw new MachineFaultException(exception);
            }

            var writes = new List<UnsafeVideoWrite>();
            for (; vramWrites < cpu.VramWrites.Count; vramWrites++)
            {
                if (cpu.VramWrites[vramWrites] is { Unsafe: true } write)
                {
                    writes.Add(new("vram", write.Address, write.Ly));
                }
            }

            for (; oamWrites < cpu.OamWrites.Count; oamWrites++)
            {
                if (cpu.OamWrites[oamWrites] is { Unsafe: true } write)
                {
                    writes.Add(new("oam", write.Address, write.Ly));
                }
            }

            return writes;
        }

        internal override int ByteAt(int address) => cpu.Wram((ushort)address);

        internal override void SetByteAt(int address, int value) => cpu.SetWram((ushort)address, (byte)value);

        internal override Func<int, int>? BusAt => address => cpu.Peek((ushort)address);
    }

    /// <summary>
    /// The Master System or the Game Gear. A frame ends at the first active line, once the vertical blank's work is done.
    /// Its unsafe writes are the VRAM, CRAM and VDP register writes <see cref="MasterSystemVideoWriteSafety"/> judges
    /// unsafe, in order, with the display as the writes before them left it, by the line the VDP counts from the first
    /// active one. The Z80 runs every opcode, so no ROM stops the machine.
    /// </summary>
    private sealed class MasterSystem : TimelineMachine
    {
        private readonly MasterSystemTestMachine machine;

        internal MasterSystem(byte[] rom, bool gameGear)
        {
            machine = new MasterSystemTestMachine(rom, gameGear);
            machine.WatchVideoRegisterWrites();
        }

        internal override int Resets => machine.ResetCount;

        internal override IReadOnlyList<(int First, int Last)> RamRanges => MasterSystemTestMachine.RamRanges;

        internal override IReadOnlyList<UnsafeVideoWrite> RunFrame(IReadOnlySet<string> held)
        {
            machine.Held.Clear();
            machine.Held.UnionWith(held.Select(MasterSystemTestMachine.PadButton).OfType<string>());
            var displayOn = machine.DisplayEnabled;
            machine.RunFrame();
            return
            [
                .. MasterSystemVideoWriteSafety.InOrder(machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites), displayOn)
                    .Where(judged => !MasterSystemVideoWriteSafety.IsSafe(judged.Write, judged.DisplayOn))
                    .Select(judged => new UnsafeVideoWrite(judged.Write.Space, judged.Write.Address, MasterSystemTestMachine.DisplayLine(judged.Write.Scanline))),
            ];
        }

        internal override int ByteAt(int address) => machine.Peek((ushort)address);

        internal override void SetByteAt(int address, int value) => machine.Poke((ushort)address, (byte)value);

    }
}

/// <summary>
/// A video write the hardware drops or shows torn: the memory it went to as the machine names it (<c>vram</c> and
/// <c>oam</c> on the Game Boy; <c>vram</c>, <c>cram</c> and <c>vdp</c>, a register, on the Master System), its address
/// there, and the line the display was on.
/// </summary>
internal readonly record struct UnsafeVideoWrite(string Memory, int Address, int Line);

/// <summary>
/// The ROM stopped the machine: the one fault type of the face, which each machine's own fault type, caught by its type,
/// becomes, so that the loop knows no target.
/// </summary>
internal sealed class MachineFaultException(Exception fault) : Exception(fault.Message, fault);
