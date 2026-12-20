namespace RetroSharp.CrossTarget.Tests;

using Xunit;

// Acceptance: one source program of horizontal scroll and logical sprite drawing lowers (validates +
// builds) on both Game Boy and NES.
public sealed class CrossTargetScrollAcceptanceTests
{
    private const string HorizontalScrollSource = """
        enum Strip {
            Width = 8,
            StreamY = 10,
            Height = 4
        }

        enum Marker {
            ScreenX = 72,
            ScreenY = 72
        }

        SpriteAsset MarkerSprite = Sprite.Asset("samples/cross-target-camera/assets/sprites/marker.png");
        void Main() {
            Video.Init();

            Scene.Column(0, 1, 2, 3, 4);
            Scene.Column(1, 2, 3, 4, 5);
            Scene.Column(2, 3, 4, 5, 1);
            Scene.Column(3, 4, 5, 1, 2);
            Scene.Column(4, 5, 1, 2, 3);
            Scene.Column(5, 1, 2, 3, 4);
            Scene.Column(6, 2, 3, 4, 5);
            Scene.Column(7, 3, 4, 5, 1);
            Scene.Map(Strip.Width, Strip.StreamY, Strip.Height);
            Camera.Init(Strip.Width, Strip.StreamY, Strip.Height);

            while (true) {
                Video.WaitVBlank();
                Input.Poll();
                let cameraX = Input.HoldTicks(Button.Right);
                u8 frame = 0;
                bool flipX = false;
                Camera.SetPosition(cameraX, 0);
                Camera.Apply();
                Sprite.Draw(MarkerSprite, Marker.ScreenX, Marker.ScreenY, frame, flipX, 0);
            }
        }
        """;

    [Fact]
    public void Same_source_lowers_to_a_rom_on_both_targets()
    {
        var baseDirectory = TestRepository.Root();
        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(HorizontalScrollSource, baseDirectory);
        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(HorizontalScrollSource, baseDirectory);

        Assert.NotEmpty(nesRom);
    }

    [Fact]
    public void Free_scroll_sample_lowers_diagonal_camera_on_game_boy_and_nes()
    {
        var samplePath = TestRepository.File("samples/source-free-scroll/freescroll.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath);
        var source = File.ReadAllText(samplePath);

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, sampleDirectory);

        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(source, sampleDirectory);
        Assert.Equal(0x08, nesRom[6] & 0x08);
    }

    [Fact]
    public void Wide_tall_tiled_sample_lowers_vertical_camera_on_game_boy_and_nes()
    {
        var samplePath = TestRepository.File("samples/tiled-vertical-scroll/vertical-scroll.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath);
        var source = File.ReadAllText(samplePath);

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, sampleDirectory);

        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(source, sampleDirectory);
        Assert.Equal(0x08, nesRom[6] & 0x08);
    }

    [Fact]
    public void Tiled_free_scroll_sample_lowers_diagonal_camera_on_game_boy_and_nes()
    {
        var samplePath = TestRepository.File("samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath);
        var source = File.ReadAllText(samplePath);

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, sampleDirectory);

        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(source, sampleDirectory);
        Assert.Equal(0x08, nesRom[6] & 0x08);
    }

    [Fact]
    public void Dead_zone_follow_sample_lowers_diagonal_camera_on_game_boy_and_nes()
    {
        var samplePath = TestRepository.File("samples/deadzone-follow/deadzone.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath);
        var source = File.ReadAllText(samplePath);

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, sampleDirectory);

        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(source, sampleDirectory);
        Assert.Equal(0x08, nesRom[6] & 0x08);
    }

    [Fact]
    public void Vertical_only_camera_still_lowers_on_game_boy_and_nes()
    {
        const string verticalSource = """
            void Main() {
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                while (true) {
                    Video.WaitVBlank();
                    Camera.SetPosition(0, 1);
                    Camera.Apply();
                }
            }
            """;

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(verticalSource);

        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(verticalSource);
        Assert.NotEmpty(nesRom);
    }

    [Fact]
    public void Platformer_shaped_camera_collision_lowers_on_nes()
    {
        const string collisionSource = """
            void Main() {
                Scene.Column(0, 1, 2);
                Scene.Flags(0, 0, 1);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                while (true) {
                    Video.WaitVBlank();
                    u8 footY = 8;
                    u8 hit = (u8)Camera.AabbTiles(72, footY, 16, 8, 1);
                }
            }
            """;

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(collisionSource);

        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(collisionSource);
        Assert.NotEmpty(nesRom);
    }

    [Fact]
    public void Platformer_shaped_camera_hit_top_lowers_on_nes()
    {
        const string collisionSource = """
            void Main() {
                Scene.Column(0, 1, 2);
                Scene.Flags(0, 0, 1);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                while (true) {
                    Video.WaitVBlank();
                    i16 footY = 16;
                    i16 hitTop = Camera.AabbHitTop(72, footY - 8, 16, 16, 1);
                    if (hitTop != -1) {
                        footY = hitTop;
                    }
                }
            }
            """;

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(collisionSource);

        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(collisionSource);
        Assert.NotEmpty(nesRom);
    }
}
