namespace RetroSharp.FrameBudget;

/// <summary>
/// Turns the frame waits a run observes into game steps. A step runs from the end of one frame wait
/// to the start of the next: its work is the CPU time the program spends between them, whatever
/// interrupt handlers run inside. The recorder holds the script's pad for each step, keeps the picture of every step, the work
/// of the measured steps and whether each ran with the display off and, when profiling, the cycles of each code owner during the profiled ones.
/// With a host, it lets the host act as each step begins, after the pad.
/// </summary>
internal sealed class StepRecorder
{
    private readonly InputScript script;
    private readonly bool applyInput;
    private readonly int profiledSteps;
    private readonly ScriptedHost? host;
    private Action<IReadOnlySet<string>> hold = _ => { };
    private Func<long> vblanks = () => 0;
    private Func<ulong> picture = () => 0;
    private Action<RecordedStep>? stepObserver;
    private readonly List<ulong> warmupPictures = [];
    private readonly List<StepWork> measured = [];
    private readonly List<int> lateSteps = [];
    // The cycles of each code owner in the step open now, when it is profiled.
    private readonly Dictionary<string, long> owners = new(StringComparer.Ordinal);
    private long? stepStart;
    private long stepFrameClock;
    private bool stepStartWaited = true;
    private long stepStartVBlanks;
    private int step = -1;
    private bool displayOn = true;
    private bool displayOffInStep;

    internal StepRecorder(InputScript script, bool applyInput, int profiledSteps, ScriptedHost? host = null)
    {
        this.script = script;
        this.applyInput = applyInput;
        this.profiledSteps = Math.Min(profiledSteps, script.MeasuredSteps);
        this.host = host;
    }

    /// <summary>How the machine holds the logical buttons of a step on its pad.</summary>
    internal void SetHold(Action<IReadOnlySet<string>> hold) => this.hold = hold;

    /// <summary>The machine's RAM by CPU address, which the host, if any, plays on.</summary>
    internal void SetMemory(Func<int, int> read, Action<int, int> write) => host?.Attach(read, write);

    /// <summary>
    /// How the machine sums up what the player sees: a hash of the pixels of the last frame it drew.
    /// </summary>
    internal void SetPicture(Func<ulong> picture) => this.picture = picture;

    /// <summary>Optional observer invoked at the end of every completed game step (warm-up and measured).</summary>
    internal void SetStepObserver(Action<RecordedStep> observer) => stepObserver = observer;

    /// <summary>
    /// How many vertical blanks the machine has begun so far, as its emulator counts them. A frame wait that waited
    /// ends after a vertical blank begins, however long the interrupt handler that runs there: the next one that waits
    /// ends after the next vertical blank begins, so two that end with as many begun are a misread frame wait, not
    /// two steps. A wait that did not wait, because its step ran past the frame it was given, ends inside a frame,
    /// and the next one may end in the same vertical blank period.
    /// </summary>
    internal void SetVBlanks(Func<long> vblanks) => this.vblanks = vblanks;

    /// <summary>
    /// The display's state as the machine sees it now: on, or off (the Game Boy's LCD, the NES PPU's rendering, the
    /// Master System and Game Gear VDP's display bit). A step during which the machine ever reports it off ran with
    /// the display off, as a scene load does; a step that starts while it is still off did too.
    /// </summary>
    internal void Display(bool on)
    {
        displayOn = on;
        displayOffInStep |= !on;
    }

    /// <summary>Whether every measured step has ended.</summary>
    internal bool Done => measured.Count == script.MeasuredSteps;

    /// <summary>Frame waits seen so far: a run that never sees one cannot be measured.</summary>
    internal int WaitsSeen => step + 1;

    /// <summary>Whether the instructions running now belong to a profiled step.</summary>
    internal bool Profiling =>
        stepStart is not null && step >= script.WarmupSteps && step < script.WarmupSteps + profiledSteps;

    internal IReadOnlyList<StepWork> Measured => measured;

    /// <summary>What the player saw as each warm-up step ended, as a hash (<see cref="StepWork.Picture"/>).</summary>
    internal IReadOnlyList<ulong> WarmupPictures => warmupPictures;

    /// <summary>
    /// The steps of the script, counted from its start with the warm-up's, whose frame wait did not wait: they ran
    /// past the frame they were given, so the next step began late in its frame.
    /// </summary>
    internal IReadOnlyList<int> LateSteps => lateSteps;

    internal int ProfiledSteps => profiledSteps;

    /// <summary>
    /// A frame wait entered on <paramref name="entryCycle"/>, at <paramref name="entryScanline"/>, and
    /// ended on <paramref name="endCycle"/>: the step before it ends, the next one starts.
    /// <paramref name="waited"/> is false when the wait found its frame already begun and ended on
    /// entry, as a late step's does.
    /// When instruction time can drift from video time, <paramref name="frameClock"/> dates the
    /// start of the new step for cadence. Work and owner profiles stay in instruction cycles.
    /// </summary>
    internal void FrameWait(long entryCycle, int entryScanline, long endCycle, bool waited, long? frameClock = null)
    {
        var begun = vblanks();
        if (stepStart is { } previous && stepStartWaited && begun == stepStartVBlanks)
        {
            throw new InvalidOperationException(
                $"Two frame waits ended {endCycle - previous} cycles apart, in one vertical blank period, after {WaitsSeen} waits: " +
                "the tool misread the program's frame wait.");
        }

        if (stepStart is not null && !Done)
        {
            stepObserver?.Invoke(new RecordedStep(step, begun - stepStartVBlanks, displayOn, displayOffInStep));
            if (!waited)
            {
                lateSteps.Add(step);
            }
        }

        if (stepStart is not null && step < script.WarmupSteps)
        {
            warmupPictures.Add(picture());
        }
        else if (stepStart is { } start && !Done)
        {
            measured.Add(new StepWork(entryCycle - start, entryScanline, stepFrameClock, picture(), displayOffInStep, Profiling ? LabelCycles.Of(owners) : null));
        }

        owners.Clear();

        step++;
        stepStart = endCycle;
        stepFrameClock = frameClock ?? endCycle;
        stepStartWaited = waited;
        stepStartVBlanks = begun;
        displayOffInStep = !displayOn;
        hold(applyInput ? script.Held(step) : new HashSet<string>());
        host?.Step(step);
    }

    /// <summary>Charges <paramref name="cycles"/> of a profiled step to the code owner <paramref name="label"/>.</summary>
    internal void Charge(string label, long cycles) => owners[label] = owners.GetValueOrDefault(label) + cycles;
}

/// <summary>
/// The work of one game step, the scanline its frame wait began on, the cycle the step started on
/// (its previous frame wait ended) since power-on, and a hash of what the player saw as it ended
/// (<see cref="PictureHash"/>): two builds that play the same steps show the same game when their
/// pictures match step by step, whatever their cycles. <paramref name="DisplayOff"/> says the display was off
/// at some time during the step: it loaded a scene, it was not a step of play. <paramref name="Owners"/>, for a
/// profiled step, are the cycles of each code owner in it, largest first, which add up to its work.
/// </summary>
internal readonly record struct StepWork(
    long Cycles, int EntryScanline, long Start, ulong Picture, bool DisplayOff, IReadOnlyList<LabelCycles>? Owners = null);

/// <summary>
/// Step boundary handed to <see cref="StepRecorder.SetStepObserver"/> as each frame wait ends: the step index,
/// how many physical vertical blanks elapsed during that step (1 when on time, 2+ on a frame overrun), whether
/// the display is on now, and whether it was ever off during the step.
/// </summary>
internal readonly record struct RecordedStep(int Step, long VBlanksInStep, bool DisplayOn, bool DisplayOffInStep);
