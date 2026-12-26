namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.Sdk.CompilerModel;

public sealed partial class ChangedCellQueryCostTests
{
    private delegate int ReadByte(string symbol, int offset = 0);

    // Observe the actual linked program at every game step, including the writes during warm-up.
    private static FrameBudgetReport Observe(FrameBudgetBuilds.Build build, InputScript script, Action<int, ReadByte> observe)
    {
        var symbols = SymbolFileProjection.ParseSymbols(File.ReadAllText(build.Symbols!));
        void End(RecordedStep step, Func<ushort, byte> read) =>
            observe(step.Step, (name, offset) => read(checked((ushort)(symbols[name].Address + offset))));

        FrameTarget target = build.Target switch
        {
            "nes" => new NesFrameTarget(build.RuntimeAbi) { StepObserver = (cpu, step) => End(step, cpu.Ram) },
            "gb" => new GameBoyFrameTarget { StepObserver = (cpu, step) => End(step, cpu.Wram) },
            "sms" or "gg" => new MasterSystemFrameTarget(build.Target == "gg")
            {
                StepObserver = (session, step) => End(step, address => session.ReadMemory(address, 1).Bytes[0]),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(build)),
        };
        return FrameBudgetMeasurement.Measure(target, build.Rom, build.BuildReport, script, profiledSteps: 0, checkInput: false);
    }

    private static void Save(string name, object data)
    {
        if (Environment.GetEnvironmentVariable("RETROSHARP_SWEEP_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, name + ".json"), FrameBudgetReport.WriteJson(data));
        }
    }
}
