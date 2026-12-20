namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// The CPU cycles each frame spends placing the held camera (world_place), over every call of the frame: the test
/// calls <see cref="EndFrame"/> after each frame it runs, and <see cref="Most"/> is the most a frame spent.
/// </summary>
internal sealed class NesHeldPlaceCycles
{
    /// <summary>
    /// What placing the camera may take of a frame: it leaves a tenth, some 3,000 cycles, to the settle's own frame,
    /// which ticks the music.
    /// </summary>
    public const long MostAFrame = NesFramePlan.NtscCpuCyclesPerFrame * 9 / 10;

    private readonly NesTestCpu cpu;
    private long entered = -1;
    private int stack;
    private long spent;

    public NesHeldPlaceCycles(NesTestCpu cpu, NesRomBuildResult build)
    {
        this.cpu = cpu;
        var place = build.Report.FixedSymbols[Portable2DNesHeldPlaceEmitter.PlaceHeldCameraLabel];
        cpu.OnStep = step =>
        {
            if (entered < 0 && step.ProgramCounter == place && !cpu.InNmi)
            {
                (entered, stack) = (step.Cycle, step.StackPointer);
            }
            else if (entered >= 0 && step.StackPointer > stack && !cpu.InNmi)
            {
                (spent, entered) = (spent + step.Cycle - entered, -1);
            }
        };
    }

    public long Most { get; private set; }

    public void EndFrame()
    {
        // A call still running counts up to here in this frame and from here in the next.
        if (entered >= 0)
        {
            (spent, entered) = (spent + cpu.Cycles - entered, cpu.Cycles);
        }

        (Most, spent) = (Math.Max(Most, spent), 0);
    }
}
