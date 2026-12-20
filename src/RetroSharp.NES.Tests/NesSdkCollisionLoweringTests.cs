namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;
using static NesSdkOperationBoundaryTests;

public sealed class NesSdkCollisionLoweringTests
{
    [Fact]
    public void Collision_aabb_via_compile_time_operand_intrinsic_is_byte_identical_nes()
    {
        const string direct = """
                              void Main() {
                                  Scene.Column(0, 1, 2);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(1, 10, 2);
                                  Camera.Init(1, 10, 2);
                                  u8 footY = 16;
                                  u8 hit = (u8)Camera.AabbTiles(72, footY - 8, 16, 16, 1);
                                  u8 hitTop = (u8)Camera.AabbHitTop(72, footY - 8, 16, 16, 1);
                              }
                              """;
        const string library = """
                               void Main() {
                                   Scene.Column(0, 1, 2);
                                   Scene.Flags(0, 0, 1);
                                   Scene.Map(1, 10, 2);
                                   Camera.Init(1, 10, 2);
                                   u8 footY = 16;
                                   u8 hit = (u8)Camera.AabbTiles(72, footY - 8, 16, 16, 1);
                                   u8 hitTop = (u8)Camera.AabbHitTop(72, footY - 8, 16, 16, 1);
                               }
                               """;

        Assert.Equal(ExplicitPortable2DTestHost.Nes.CompileSource(direct), ExplicitPortable2DTestHost.Nes.CompileSource(library));
    }
    [Fact]
    public void Camera_relative_collision_uses_absolute_camera_tile_after_scroll_wrap()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 1, 2);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(68, 10, 2);
                                  Scene.RepeatHorizontally();
                                  Camera.Init(68, 10, 2);
                                  while (true) {
                                      Video.WaitVBlank();
                                      u8 x = (u8)Input.HoldTicks(Button.Right);
                                      Camera.SetPosition(x, 0);
                                      u8 hit = (u8)Camera.AabbTiles(72, 8, 16, 8, 1);
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        var prg = build.Rom.Skip(16).Take(32 * 1024).ToArray();
        var x = (byte)build.RamAddress("camera.X");
        var tileColumn = (byte)build.RamAddress("camera.TileColumn");

        Assert.True(
            ContainsSequence(prg, [0xA5, x, 0x29, 0x07, 0x18, 0x69, 0x48, 0x4A, 0x4A, 0x4A, 0x18, 0x65, tileColumn]),
            "Camera.AabbTiles should combine camera fine X with the absolute source tile, not the wrapped scroll byte.");
    }

}
