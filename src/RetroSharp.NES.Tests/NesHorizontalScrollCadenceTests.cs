namespace RetroSharp.NES.Tests;

using Xunit;

public sealed class NesHorizontalScrollCadenceTests
{
    [Theory]
    [InlineData("hscroll-offset.rcs", 284, 254, 160)]
    [InlineData("hscroll-full.rcs", 2_580, 2_525, 2_240)]
    public void Horizontal_camera_reversal_retains_one_pixel_physical_cadence(
        string sourceFile,
        int totalFrames,
        int traceStart,
        int maximumCameraX)
    {
        var sourcePath = TestRepository.Path($"samples/tiled-hscroll/{sourceFile}");
        var directory = Path.GetDirectoryName(sourcePath)
                        ?? throw new InvalidOperationException("Could not locate the horizontal-scroll sample.");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            File.ReadAllText(sourcePath),
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cameraX = build.Report.UserVariables.Single(variable => variable.Name == "cameraX").Address;
        var cpu = new NesTestCpu(build.Rom);
        var frames = new List<ReversalFrame>();
        var shownX = 0;

        for (var frame = 0; frame < totalFrames; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            shownX = NesNameTableRing.VisibleCameraX(cpu, shownX);
            if (frame >= traceStart)
            {
                frames.Add(new ReversalFrame(
                    frame,
                    cpu.ScrollX + ((cpu.PpuControl & 0x01) != 0 ? 256 : 0),
                    shownX,
                    cpu.Ram(cameraX) | cpu.Ram((ushort)(cameraX + 1)) << 8));
            }
        }

        Assert.All(
            frames,
            frame => Assert.InRange(frame.ShownX, 0, maximumCameraX));
        var cadence = frames.Zip(frames.Skip(1), (previous, current) => (previous, current)).ToArray();
        Assert.All(
            cadence,
            pair => Assert.True(
                Math.Min(
                    (pair.current.HardwareX - pair.previous.HardwareX + 512) % 512,
                    (pair.previous.HardwareX - pair.current.HardwareX + 512) % 512) <= 1,
                $"Physical X changed by more than one pixel: {Trace(frames)}"));
    }

    private static string Trace(IEnumerable<ReversalFrame> frames) =>
        string.Join("; ", frames.Select(frame => $"{frame.Frame}:hw{frame.HardwareX}/shown{frame.ShownX}/req{frame.RequestedX}"));

    private sealed record ReversalFrame(int Frame, int HardwareX, int ShownX, int RequestedX);
}
