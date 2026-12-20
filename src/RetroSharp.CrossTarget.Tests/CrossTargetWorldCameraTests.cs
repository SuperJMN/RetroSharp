namespace RetroSharp.CrossTarget.Tests;

using Xunit;

public sealed class CrossTargetWorldCameraTests
{
    [Fact]
    public void Cross_target_camera_sample_compiles_for_game_boy_and_nes()
    {
        var sourcePath = TestRepository.File("samples/cross-target-camera/camera.rcs");
        var source = File.ReadAllText(sourcePath);
        var baseDirectory = Path.GetDirectoryName(sourcePath);

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, baseDirectory);
        _ = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
    }
}
