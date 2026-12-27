namespace RetroSharp.FrameBudget;

using System.Buffers.Binary;
using MdSharp.Core.Timing;
using RetroSharp.Sdk.CompilerModel;
using Zafiro.MegaDrive.Debug.Emulator;

/// <summary>
/// The 68000 waits for a fresh VBlank edge. Time work with the CPU (including bus stalls),
/// but date steps with the VDP clock. The emulator can finish an instruction past a scanline
/// budget, so accumulated instruction cycles are not a clock for counting displayed frames.
/// </summary>
internal sealed class MegaDriveFrameTarget : FrameTarget
{
    private static readonly GenesisScheduler Ntsc = new(false);

    internal override string Id => "md";
    internal override string Unit => "68000 cycles";
    internal override double FrameCycles => LineCycles * Ntsc.ScanlinesPerFrame;
    internal override double LineCycles => (double)Ntsc.MasterCyclesPerScanline / GenesisScheduler.M68kDivider;
    internal override int VBlankLine => 224;
    internal override bool NeedsOwners => true;
    internal override int? WindowStart(int address) => address < 0x400000 ? 0 : null;

    internal override FrameBudgetSafety Run(byte[] rom, StepRecorder recorder, CodeOwners? owners)
    {
        int Mark(string kind) => owners?.Marks.SingleOrDefault(mark => mark.Kind == kind)?.Address
            ?? throw new InvalidDataException($"Mega Drive measurement needs a build report with the {kind} mark.");
        int entry = Mark(BuildReportMark.FrameWaitEntry), end = Mark(BuildReportMark.FrameWaitEnd);
        var machine = new MegaDriveMachine(rom, "ntsc");
        var core = machine.Core;
        var vdp = core.Vdp;
        var reset = BinaryPrimitives.ReadUInt32BigEndian(rom.AsSpan(4));
        int resets = 0;
        var unsafeWrites = new List<string>();
        var registers = vdp.Registers.ToArray();
        bool Display() => (registers[1] & 0x40) != 0;
        recorder.Display(Display());
        vdp.DebugWriteObserver += (space, address, value) =>
        {
            bool active = Display() && vdp.CurrentScanline < VBlankLine;
            if (space == "vdp")
            {
                var old = registers[address];
                registers[address] = (byte)value;
                recorder.Display(Display());
                // Address increments, interrupt counters and DMA setup do not draw anything.
                if (old == value || address is 6 or 8 or 9 or 10 or 14 or 15 or > 18) return;
            }
            if (active)
            {
                string location = space == "vdp" ? $"VDP register {address}" : $"{space.ToUpperInvariant()} ${address:X4}";
                unsafeWrites.Add($"{location} on line {vdp.CurrentScanline}");
            }
        };
        recorder.SetHold(buttons => machine.SetController(string.Join(' ', buttons)));
        recorder.SetVBlanks(() => machine.Frames);
        recorder.SetPicture(() =>
        {
            var picture = new PictureHash();
            picture.Add(core.RenderFrameRgb());
            return picture.Value;
        });

        long lastFrame = 0, entered = 0;
        int line = 0;
        bool waiting = false;
        while (!recorder.Done)
        {
            int pc = (int)(core.MainCpu.PC & 0xFFFFFF);
            if (pc == reset && machine.Instructions != 0) resets++;
            if (pc == entry && !waiting)
            {
                waiting = true;
                entered = machine.Cycles;
                line = vdp.CurrentScanline;
            }
            if (pc == end && waiting)
            {
                waiting = false;
                lastFrame = machine.Frames;
                recorder.FrameWait(entered, line, machine.Cycles, waited: true,
                    frameClock: core.Bus.CurrentMasterCycle / GenesisScheduler.M68kDivider);
                if (recorder.Done) break;
            }
            int cycles = machine.StepInstruction(out bool finished);
            if (recorder.Profiling && !waiting) recorder.Charge(owners!.At(pc, null), cycles);
            if (finished && machine.Frames - lastFrame >= FramesWithoutWait) throw NoFrameWait(recorder, "VDP vertical blank");
        }

        return FrameBudgetSafety.Of(resets, unsafeWrites);
    }
}
