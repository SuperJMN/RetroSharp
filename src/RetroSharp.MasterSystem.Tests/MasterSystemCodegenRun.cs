namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestSupport;

/// <summary>
/// Runs a compiled program on <see cref="MasterSystemTestMachine"/>, a whole frame at a time, until it
/// sets <c>done</c> to 1, and returns what it left (<see cref="CodegenRun{TMachine}"/>). Cycles are
/// T-states, the run's those of the write that set <c>done</c>, which the emulator counts; the frame
/// interrupt can land inside a span, so a span measured once keeps room for it
/// or runs twice. The program's size is its flat image up to the last byte that is not zero before
/// the header, so it is known only for a program that is not banked.
/// </summary>
internal static class MasterSystemCodegenRun
{
    private const int HeaderOffset = 0x7FF0;

    public static CodegenRun<MasterSystemTestMachine> Run(string source, int maxFrames = 12, string? directory = null) =>
        Run(Compile(source, directory: directory), maxFrames);

    /// <summary>Builds a program for the Master System, or for the machine of <paramref name="profile"/>.</summary>
    public static MasterSystemCompileResult Compile(string source, MasterSystemProfile? profile = null, string? directory = null) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

    /// <summary>
    /// Runs a build until it sets <c>done</c>, on a Game Gear when <paramref name="gameGear"/>, and with
    /// <paramref name="powerOnRam"/> on a machine whose RAM starts filled with it.
    /// </summary>
    public static CodegenRun<MasterSystemTestMachine> Run(MasterSystemCompileResult compiled, int maxFrames = 12, bool gameGear = false, byte? powerOnRam = null)
    {
        var variables = compiled.UserVariables
            .Select(variable => new CodegenVariable(variable.Name, variable.Type, variable.Address, variable.Size))
            .ToArray();
        var done = variables.FirstOrDefault(variable => CodegenRun<MasterSystemTestMachine>.IsDone(variable.Name))
            ?? throw new InvalidOperationException("The program declares no `u8 done`, which it sets to 1 when it has finished.");
        var mark = variables.FirstOrDefault(variable => variable.Name == CodegenRun<MasterSystemTestMachine>.Mark);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        if (powerOnRam is { } fill)
        {
            machine.FillRamAtPowerOn(fill);
        }

        machine.TraceWritesTo(mark is null ? [(ushort)done.Address] : [(ushort)done.Address, (ushort)mark.Address]);

        // The machine runs whole frames, so the run's cycles are those of the write that set done.
        var marks = new List<(int Value, long Cycle)>();
        long? doneCycle = null;
        for (var frame = 0; frame < maxFrames && doneCycle is null; frame++)
        {
            machine.RunFrame();
            foreach (var write in machine.LastFrameTracedWrites)
            {
                if (write.Address == done.Address)
                {
                    doneCycle ??= write.Value == 1 ? (long)write.Cycle : null;
                }
                else if (doneCycle is null)
                {
                    marks.Add((write.Value, (long)write.Cycle));
                }
            }
        }

        if (doneCycle is not { } cycles)
        {
            throw new InvalidOperationException($"The program did not set done to 1 in {maxFrames} frames.");
        }

        return new CodegenRun<MasterSystemTestMachine>(
            "Master System",
            machine,
            variables,
            address => machine.Peek((ushort)address),
            marks,
            cycles,
            FlatProgramBytes(compiled.Rom));
    }

    internal static int? FlatProgramBytes(byte[] rom)
    {
        if (rom.Length > 0x8000)
        {
            return null;
        }

        var end = HeaderOffset;
        while (end > 0 && rom[end - 1] == 0)
        {
            end--;
        }

        return end;
    }
}
