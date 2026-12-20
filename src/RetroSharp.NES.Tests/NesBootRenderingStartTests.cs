namespace RetroSharp.NES.Tests;

using Xunit;

/// <summary>
/// Boot uploads take a share of the frame that depends on where their ROM data lands, so
/// rendering must start at a vblank edge whatever the program size.
/// </summary>
public sealed class NesBootRenderingStartTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(23)]
    [InlineData(61)]
    public void Rendering_starts_inside_vblank_regardless_of_data_alignment(int fillerStatements)
    {
        var filler = string.Concat(Enumerable.Repeat("value += 3; ", fillerStatements));
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            $$"""
              import RetroSharp.Portable2D;

              void Main()
              {
                  Video.Init();
                  u8 value = 0;
                  {{filler}}
                  while (true) { Video.WaitVBlank(); }
              }
              """,
            null,
            null,
            null,
            null);
        var cpu = new NesTestCpu(build.Rom);

        cpu.RunFrames(4);

        var enable = cpu.PpuWrites.First(write => write.Register == 0x2001 && write.Value != 0);
        Assert.Equal("vblank", cpu.PpuTiming(enable.Cycle, true).Phase);
    }
}
