namespace RetroSharp.FrameBudget;

/// <summary>
/// A machine the tool measures on: its cycle unit, frame and scanline length, the scanline its
/// vertical blank starts on, how its memory windows map code, and how it runs a ROM until a
/// recorder has every measured step, and what the run did that a player must never see.
/// </summary>
internal abstract class FrameTarget
{
    /// <summary>Frames a run may go without any frame wait before it gives up.</summary>
    protected const int FramesWithoutWait = 600;

    internal abstract string Id { get; }

    internal abstract string Unit { get; }

    internal abstract double FrameCycles { get; }

    internal abstract double LineCycles { get; }

    internal abstract int VBlankLine { get; }

    /// <summary>Whether the run needs the build report's code owners even when nothing is profiled.</summary>
    internal virtual bool NeedsOwners => false;

    /// <summary>The start of the memory window that holds <paramref name="address"/>, or null when it is not ROM.</summary>
    internal abstract int? WindowStart(int address);

    /// <summary>
    /// Runs <paramref name="rom"/> from power-on until <paramref name="recorder"/> has every measured
    /// step, and returns the resets and unsafe video writes of the whole run.
    /// </summary>
    internal abstract FrameBudgetSafety Run(byte[] rom, StepRecorder recorder, CodeOwners? owners);

    internal static FrameTarget Create(string id, string? runtimeAbiPath) => id switch
    {
        "md" => new MegaDriveFrameTarget(),
        "gb" => new GameBoyFrameTarget(),
        "nes" => new NesFrameTarget(runtimeAbiPath),
        "sms" => new MasterSystemFrameTarget(gameGear: false),
        "gg" => new MasterSystemFrameTarget(gameGear: true),
        _ => throw new ArgumentException($"Unknown target '{id}'; use gb, nes, sms, gg or md."),
    };

    /// <summary>The run gave up: a message that says how far it got.</summary>
    protected static InvalidOperationException NoFrameWait(StepRecorder recorder, string signal) => new(
        recorder.WaitsSeen == 0
            ? $"The program never waited for a frame ({signal}) within {FramesWithoutWait} frames: the tool does not recognise its frame wait."
            : $"The program stopped waiting for frames ({signal}) after {recorder.WaitsSeen} waits: it hung, reset or left its game loop.");
}
