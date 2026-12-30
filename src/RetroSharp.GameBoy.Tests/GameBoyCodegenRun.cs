namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.TestSupport;

/// <summary>
/// Runs a compiled program on <see cref="GameBoyTestCpu"/> until it sets <c>done</c> to 1 and returns
/// what it left (<see cref="CodegenRun{TMachine}"/>). Cycles are T-cycles; the test CPU models no
/// interrupts, so a span costs the same on every pass.
/// </summary>
internal static class GameBoyCodegenRun
{
    public static CodegenRun<GameBoyTestCpu> Run(string source, long maxInstructions = 5_000_000, string? directory = null) =>
        Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory), maxInstructions);

    /// <summary>
    /// Runs a build until it sets <c>done</c>; with <paramref name="displayTimed"/>, on a CPU whose LY follows the
    /// display's timing and that refuses video writes outside the vertical blank, for a program that waits for
    /// frames; with <paramref name="powerOnRam"/>, on a CPU whose RAM starts filled with it
    /// (<see cref="GameBoyTestCpu.FillRamAtPowerOn"/>).
    /// </summary>
    public static CodegenRun<GameBoyTestCpu> Run(GameBoyRomBuildResult build, long maxInstructions = 5_000_000, bool displayTimed = false, byte? powerOnRam = null)
    {
        var variables = build.Report.UserVariables
            .Select(variable => new CodegenVariable(variable.Name, variable.Type, variable.Address, variable.Size))
            .ToArray();
        var done = variables.FirstOrDefault(variable => CodegenRun<GameBoyTestCpu>.IsDone(variable.Name))
            ?? throw new InvalidOperationException("The program declares no `u8 done`, which it sets to 1 when it has finished.");
        var mark = variables.FirstOrDefault(variable => variable.Name == CodegenRun<GameBoyTestCpu>.Mark);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = displayTimed, EnforceVblankVramWrites = displayTimed };
        if (powerOnRam is { } fill)
        {
            cpu.FillRamAtPowerOn(fill);
        }

        if (mark is not null)
        {
            cpu.TracedWramBytes.Add((ushort)mark.Address);
        }

        cpu.RunUntilWramEquals((ushort)done.Address, 1, maxInstructions);
        var marks = mark is null
            ? []
            : cpu.WramByteWrites.Where(write => write.Address == mark.Address).Select(write => ((int)write.Value, write.Cycles)).ToArray();
        return new CodegenRun<GameBoyTestCpu>(
            "Game Boy",
            cpu,
            variables,
            address => cpu.Wram((ushort)address),
            marks,
            cpu.Cycles,
            build.Report.ProgramPlacement?.ProgramBytes);
    }
}
