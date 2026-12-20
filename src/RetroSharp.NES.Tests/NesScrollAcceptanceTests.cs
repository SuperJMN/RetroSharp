namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D;
using Xunit;
using RetroSharp.Sdk.Portable2D.NES;

// Scroll acceptance that only the NES shows: the four-screen vertical and free scroll. The cases that compare one program on both targets
// live in RetroSharp.CrossTarget.Tests' CrossTargetScrollAcceptanceTests.
public sealed class NesScrollAcceptanceTests
{
    [Fact]
    public void Vertical_camera_lowers_on_nes_when_four_screen_preloaded_buffer_can_cover_the_world()
    {
        var verticalSource = TallFreeScrollSource();

        // NES free scroll uses a preloaded four-screen background for maps up to 64x60,
        // so the same diagonal camera movement has no row/column streaming cost.
        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(verticalSource);
        Assert.Equal(0x08, nesRom[6] & 0x08);
    }

    [Fact]
    public void Tiled_free_scroll_sample_populates_four_screen_nametable_tiles_on_nes()
    {
        var samplePath = TestRepository.File("samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath);
        var source = File.ReadAllText(samplePath);

        var program = BuildNesProgram(source, sampleDirectory);
        var worldMap = Assert.IsType<WorldMap2D>(NesLibraryStaticSetup.Of(program).Scenes.Map);
        var worldTileGrid = Assert.IsType<WorldTileGrid>(NesLibraryStaticSetup.Of(program).Scenes.MapTiles);
        Assert.Equal(50, worldMap.Width);
        Assert.Equal(60, worldMap.Height);

        Assert.Equal(worldTileGrid.TileIdAt(0, 0), NameTableTileAt(program, 0, 0));
        Assert.Equal(worldTileGrid.TileIdAt(49, 0), NameTableTileAt(program, 49, 0));
        // Without Scene.RepeatHorizontally(), columns 50..63 do not repeat the scene: the first 30 rows keep the
        // background layer and the lower 30 rows stay blank (#3902).
        var lowered = Assert.IsType<NesTiledWorldPack>(program.LibraryMap()).LoweredWorld;
        var background = Assert.IsType<int[]>(lowered.BackgroundTileIds);
        Assert.Equal((byte)background[50 % lowered.BackgroundWidth], NameTableTileAt(program, 50, 0));
        Assert.Equal((byte)background[63 % lowered.BackgroundWidth], NameTableTileAt(program, 63, 0));
        Assert.Equal(worldTileGrid.TileIdAt(0, 59), NameTableTileAt(program, 0, 59));
        Assert.Equal(worldTileGrid.TileIdAt(49, 59), NameTableTileAt(program, 49, 59));
        Assert.Equal(0, NameTableTileAt(program, 50, 59));
        Assert.Equal(0, NameTableTileAt(program, 63, 59));

        AssertHasTileInNametable(program, 0);
        AssertHasTileInNametable(program, 1);
        AssertHasTileInNametable(program, 2);
        AssertHasTileInNametable(program, 3);
    }

    private static string TallFreeScrollSource()
    {
        var tallColumn = string.Join(", ", Enumerable.Range(0, 60).Select(row => row % 4 + 1));
        return $$"""
            void Main() {
                Video.Init();
                Scene.Column(0, {{tallColumn}});
                Scene.Column(63, {{tallColumn}});
                Scene.Map(64, 0, 60);
                Camera.Init(64, 0, 60);

                u8 cameraX = 0;
                u8 cameraY = 0;
                while (true) {
                    Video.WaitVBlank();
                    cameraX += 1;
                    cameraY += 1;
                    Camera.SetPosition(cameraX, cameraY);
                    Camera.Apply();
                }
            }
            """;
    }

    private static NesVideoProgram BuildNesProgram(string source, string? baseDirectory) =>
        ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, baseDirectory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).VideoProgram;

    private static byte NameTableTileAt(NesVideoProgram program, int x, int y)
    {
        var nameTableX = x / 32;
        var nameTableY = y / 30;
        var nameTableBase = (nameTableY * 2 + nameTableX) * 1024;
        return program.BackgroundImage.NameTables[nameTableBase + y % 30 * 32 + x % 32];
    }

    private static void AssertHasTileInNametable(NesVideoProgram program, int nameTable)
    {
        Assert.Contains(
            program.BackgroundImage.NameTables.Skip(nameTable * 1024).Take(960),
            value => value != 0);
    }
}
