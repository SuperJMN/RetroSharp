namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.TestSupport;

/// <summary>
/// The NES as <see cref="NesFrameTarget"/> measures it, its rules for a frame wait included, with every cycle counted by
/// <see cref="AprNesMachine"/>: the same script, frame waits and steps on an emulator written by others.
/// It reports no resets and no unsafe writes, which only <see cref="NesFrameTarget"/> looks for.
/// </summary>
internal sealed class AprNesFrameTarget(ushort framePending, Action<AprNesMachine> stepEnded) : FrameTarget
{
    private const ushort PpuStatus = 0x2002;

    internal override string Id => "nes";

    internal override string Unit => "cpu-cycles";

    internal override double FrameCycles => 341.0 * 262 / 3;

    internal override double LineCycles => 341.0 / 3;

    internal override int VBlankLine => 241;

    internal override int? WindowStart(int address) => null;

    internal override FrameBudgetSafety Run(byte[] rom, StepRecorder recorder, CodeOwners? owners)
    {
        using var nes = new AprNesMachine(rom);
        List<long> vblanks = [];
        var detector = new FramePollDetector(
            recorder,
            (previous, read) => read.Channel == framePending ? read.Value != 0 : previous?.Value == 0 && read.Value != 0,
            ScanlineAt,
            owners: null);
        ushort? polled = null;
        var acknowledged = false;
        var usesFramePending = false;
        nes.OnRead = address => polled = address == framePending || (address == PpuStatus && !usesFramePending) ? address : polled;
        // A store with an index reads its address first, as the console does, so a read that comes with a write is no wait.
        nes.OnWrite = (address, _) => acknowledged |= address == framePending;
        recorder.SetHold(nes.Hold);
        recorder.SetPicture(() => PictureHash.Of(nes.Frame()));
        recorder.SetVBlanks(() => vblanks.Count);
        recorder.SetStepObserver(_ => stepEnded(nes));
        while (!recorder.Done)
        {
            (polled, acknowledged) = (null, false);
            var drawing = nes.Scanline < VBlankLine;
            var step = nes.Step();
            if (drawing && nes.Scanline >= VBlankLine)
            {
                vblanks.Add(step.End);
            }

            recorder.Display(nes.RenderingEnabled);
            FramePoll? poll = polled is { } address && !acknowledged
                ? new FramePoll(address, address == framePending ? nes.Ram(address) : nes.Negative ? 1 : 0)
                : null;
            usesFramePending |= poll?.Channel == framePending;
            detector.Instruction(step.Start, step.End, step.ProgramCounter, bank: null, poll, mainLine: !step.InInterrupt);
        }

        return FrameBudgetSafety.Of(0, []);

        int ScanlineAt(long cycle) => vblanks.FindLast(start => start <= cycle) is > 0 and var start
            ? (VBlankLine + (int)((cycle - start) / LineCycles)) % 262
            : 0;
    }
}
