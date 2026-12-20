namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;

public sealed class CameraVerticalScrollMaxQualificationTests
{
    private const long MaximumStaticQueryCpuCycles = 500;

    [Fact]
    public void Same_source_clamps_to_zero_and_preserves_both_i16_bytes_safely_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-camera-vertical-scroll-max-v1");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(fixture, "src/main.rcs")), fixture);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        cpu.TracedRamBytes.Add(variables["queryStarted"].Address);
        cpu.TracedRamBytes.Add(variables["queryDone"].Address);
        cpu.TracedRamBytes.Add(variables["observed"].Address);
        cpu.TracedRamBytes.Add((ushort)(variables["observed"].Address + 1));

        RunUntilDone(cpu, variables["done"].Address);

        Assert.Equal(0, cpu.Ram(variables["observed"].Address));
        Assert.Equal(0, cpu.Ram((ushort)(variables["observed"].Address + 1)));
        Assert.InRange(MarkerCycle("queryDone") - MarkerCycle("queryStarted"), 1, MaximumStaticQueryCpuCycles);
        Assert.DoesNotContain(cpu.PpuWrites,
            cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites,
            cpu.IsUnsafe);
        Assert.Equal(1, cpu.ResetCount);

        long MarkerCycle(string name) => cpu.RamByteWrites.Single(write => write.Address == variables[name].Address && write.Value == 1).Cycle;
    }

    [Fact]
    public void Nes_static_maximum_is_240()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(StaticSourceForHeight(60, 60));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        cpu.TracedRamBytes.Add(variables["queryStarted"].Address);
        cpu.TracedRamBytes.Add(variables["queryDone"].Address);

        RunUntilDone(cpu, variables["done"].Address);

        Assert.Equal(240, cpu.Ram(variables["observed"].Address));
        Assert.Equal(0, cpu.Ram((ushort)(variables["observed"].Address + 1)));
        Assert.InRange(MarkerCycle("queryDone") - MarkerCycle("queryStarted"), 1, MaximumStaticQueryCpuCycles);
        Assert.DoesNotContain(cpu.PpuWrites,
            cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites,
            cpu.IsUnsafe);
        Assert.Equal(1, cpu.ResetCount);

        long MarkerCycle(string name) => cpu.RamByteWrites.Single(write => write.Address == variables[name].Address && write.Value == 1).Cycle;
    }

    // The NES camera's Y counts from background row 0, so a band from row 4 ends 4 rows lower: (4 + 40 - 30) rows.
    [Fact]
    public void Nes_maximum_counts_the_band_from_its_stream_row()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(StaticSourceForHeight(40, 40, streamY: 4));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);

        RunUntilDone(cpu, variables["done"].Address);

        Assert.Equal(112, cpu.Ram(variables["observed"].Address));
        Assert.Equal(0, cpu.Ram((ushort)(variables["observed"].Address + 1)));
    }

    private static void RunUntilDone(NesTestCpu cpu, ushort done)
    {
        for (var attempts = 0; cpu.Ram(done) != 1 && attempts < 10; attempts++) cpu.RunFrames(cpu.PhysicalFrames + 1);
        Assert.Equal(1, cpu.Ram(done));
    }

    private static string StaticSourceForHeight(int worldHeight, int cameraHeight, int streamY = 0)
    {
        var cells = string.Join(", ", Enumerable.Repeat("0", worldHeight));
        return $$"""
                  import RetroSharp.Portable2D;

                  void Main()
                  {
                      Video.Init();
                      Scene.Column(0, {{cells}});
                      Scene.Flags(0, {{cells}});
                      Scene.Map(1, {{streamY}}, {{worldHeight}});
                      Camera.Init(1, {{streamY}}, {{cameraHeight}});
                      Camera.SetPosition(0, 1);
                      i16 observed = -1;
                      u8 queryStarted = 0;
                      u8 queryDone = 0;
                      u8 done = 0;
                      queryStarted = 1;
                      observed = Camera.VerticalScrollMax();
                      queryDone = 1;
                      done = 1;
                      while (true) { Video.WaitVBlank(); }
                  }
                  """;
    }
}
