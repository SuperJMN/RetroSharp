using RetroSharp.FrameBudget;

// Measures the CPU work of each game step of a ROM against its frame budget, and compares measurements.
// tools/perf/frame_budget.py builds the ROMs, runs this tool on each and compares them with it; run it directly to
// measure one ROM.
const string Usage = """
    Usage: RetroSharp.FrameBudget --target gb|nes|sms|gg|md --rom <rom> --script <script.json>
           [--build-report <rom.build-report.json>] [--runtime-abi <rom.runtime-abi.json>]
           [--profile] [--profile-steps <n>] [--no-input-check]
           RetroSharp.FrameBudget compare <plan.json> [--labels <n>] [--json] [--write-baseline]

    Plays the script's warm-up steps, then measures its steps: each step's work (from the end of
    one frame wait to the start of the next), the scanline its frame wait began on, and the margin
    to one frame. A step that ran with the display off loads a scene, as a door does: the report
    marks it (displayOff, the summary's displayOffSteps) and leaves it out of the work, margins
    and overruns, which are those of the steps of play. --profile charges every instruction of
    the first --profile-steps measured steps (all of them by default) to the label before it in
    the build report: the report has each owner's cycles over those steps, and in each of them
    (a step's owners). A script with a host plays it with the RetroSharp.AI manifest of the
    catalog beside the ROM. A Game Boy or Mega Drive ROM needs its build report, whose marks identify
    its frame waits. Prints the report as JSON. The report lists the steps of the script (the
    warm-up's first) whose frame wait did not wait (lateSteps): they ran past their frame, so the
    next step began late in its own.
    Exit codes: 0 measured, 2 bad arguments, 3 the program could not be measured.

    compare reads the plan tools/perf/frame_budget.py writes: { "repository", "compare" (the ref
    of the base, or null), "script" (null: each frozen benchmark plays its own), "benchmarks",
    "measurements": [ { "game", "target", "script", "head", "base" (or null) } ] }, each side
    { "source": "workingTree" | "baseOwn" | "baseChanged", "error" (or null), "report" (the path
    of the JSON report this tool printed for it, or null) }. It prints each measurement, beside
    its base: the rows, where the sides' pictures first differ, the rows of the same play over the
    measured steps whose pictures agree, the code owners that changed most (at most --labels, 15
    by default), and, for a frozen benchmark played with its own script, its baseline and what
    FrozenBenchmarkTests would fail; as JSON with --json. --write-baseline stores the working
    tree's mean and heaviest work as each benchmark's baseline when every side was measured.
    Exit codes: 0 every side measured and its input drove every measured step, 1 not, 2 bad
    arguments, 3 the plan or a report could not be read.
    """;

try
{
    if (args is ["compare", .. var compare])
    {
        return CompareCommand.Run(compare);
    }

    var options = FrameBudgetOptions.Parse(args);
    var script = InputScript.Load(options.Script);
    var target = FrameTarget.Create(options.Target, options.RuntimeAbi);
    var report = FrameBudgetMeasurement.Measure(
        target,
        File.ReadAllBytes(options.Rom),
        options.BuildReport,
        script,
        options.Profile ? options.ProfileSteps ?? script.MeasuredSteps : 0,
        options.CheckInput,
        script.Host is null ? null : RetroSharp.AI.Host.AIGameBundle.BesideRom(options.Rom));
    Console.Out.Write(report.ToJson());
    return 0;
}
catch (ArgumentException error)
{
    Console.Error.WriteLine(error.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}
catch (Exception error) when (error is InvalidOperationException or InvalidDataException or IOException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine(error.Message);
    return 3;
}
