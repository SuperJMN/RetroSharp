namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.TestSupport;

/// <summary>
/// Runs a compiled program on <see cref="NesTestCpu"/> until it sets <c>done</c> to 1 and returns what
/// it left (<see cref="CodegenRun{TMachine}"/>). Cycles are CPU cycles; the vertical-blank NMI can
/// land inside a span, so a span measured once keeps room for it or runs twice.
/// </summary>
internal static class NesCodegenRun
{
    public static CodegenRun<NesTestCpu> Run(string source, int maxInstructions = 2_000_000, string? directory = null) =>
        Run(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory), maxInstructions);

    /// <summary>
    /// Runs a build until it sets <c>done</c>; with <paramref name="powerOnRam"/>, on a CPU whose RAM starts filled with
    /// it (<see cref="NesTestCpu.FillRamAtPowerOn"/>).
    /// </summary>
    public static CodegenRun<NesTestCpu> Run(NesRomBuildResult build, int maxInstructions = 2_000_000, byte? powerOnRam = null)
    {
        var variables = build.Report.UserVariables
            .Select(variable => new CodegenVariable(variable.Name, variable.Type, variable.Address, variable.Size))
            .ToArray();
        var done = variables.FirstOrDefault(variable => CodegenRun<NesTestCpu>.IsDone(variable.Name))
            ?? throw new InvalidOperationException("The program declares no `u8 done`, which it sets to 1 when it has finished.");
        var mark = variables.FirstOrDefault(variable => variable.Name == CodegenRun<NesTestCpu>.Mark);
        var cpu = new NesTestCpu(build.Rom);
        if (powerOnRam is { } fill)
        {
            cpu.FillRamAtPowerOn(fill);
        }

        if (mark is not null)
        {
            cpu.TracedRamBytes.Add((ushort)(mark.Address & 0x07FF));
        }

        cpu.RunUntilRamEquals((ushort)done.Address, 1, maxInstructions);
        var marks = mark is null
            ? []
            : cpu.RamByteWrites.Where(write => write.Address == (mark.Address & 0x07FF)).Select(write => ((int)write.Value, write.Cycle)).ToArray();
        return new CodegenRun<NesTestCpu>(
            "NES",
            cpu,
            variables,
            address => cpu.Ram((ushort)address),
            marks,
            cpu.Cycles,
            build.Report.FixedPayloadBytes + build.Report.ProgramR6Bytes);
    }
}
