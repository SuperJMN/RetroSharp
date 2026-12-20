namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.GameBoy.Testing;
using Xunit;
using RetroSharp.Sdk.Portable2D.GameBoy;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;
using static RetroSharp.TestSupport.GameBoyTileVramAssert;

// A Game Boy ROM holds only the tiles its program declares (#1398): no built-in art, tile 0 blank,
// and a world's patterns right after it.
public sealed class GameBoyDeclaredTilesTests
{
    [Fact]
    public void A_program_that_declares_no_tiles_has_blank_tile_data_and_tile_vram()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var program = Prepare(source, baseDirectory: null);
        Assert.Equal(0, program.BackgroundImage.TileCount);
        Assert.Equal(0, program.SpriteTileCount);

        Assert.All(GameBoyRomBuilder.BuildTileData(program), value => Assert.Equal(0, value));
        AssertTileVramHoldsOnly(Run(program), []);
    }

    [Fact]
    public void A_world_patterns_follow_the_blank_tile_zero()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteTiledTilesheetPng(directory, "tiles.png", 8, 8, 1, 2, 3);
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            """
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": 3,
              "height": 1,
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [
                {
                  "firstgid": 1,
                  "name": "tiles",
                  "tilewidth": 8,
                  "tileheight": 8,
                  "tilecount": 3,
                  "columns": 3,
                  "image": "tiles.png",
                  "imagewidth": 24,
                  "imageheight": 8
                }
              ],
              "layers": [
                { "type": "tilelayer", "name": "scene", "width": 3, "height": 1, "data": [1, 2, 3] }
              ]
            }
            """);
        const string source = """
                              void Main() {
                                  Video.Init();
                                  Scene.Load("level.tmj");
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var program = Prepare(source, directory);
        var patterns = GameBoyTiledMapImporter.Load(
            Path.Combine(directory, "level.tmj"),
            GameBoyBackgroundImage.FirstTile).GeneratedTileData;
        Assert.True(patterns.Length == 3 * 16, "The scene no longer imports three distinct patterns.");
        Assert.Equal(3, program.BackgroundImage.TileCount);

        Assert.Equal(1, GameBoyBackgroundImage.FirstTile);
        // The scene, 3 columns by 1 row, shows centred from tilemap column 8 of row 8 (#3626, #3636).
        Assert.Equal(new byte[] { 1, 2, 3 }, program.BackgroundImage.TileMap.Skip((8 * 32) + 8).Take(3).ToArray());
        AssertTileVramHoldsOnly(Run(program), patterns);
    }

    private static GameBoyVideoProgram Prepare(string source, string? baseDirectory) =>
        ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            baseDirectory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);

    private static GameBoyTestCpu Run(GameBoyVideoProgram program)
    {
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, Marks = build.Report.CodeMarks };
        cpu.RunFrames(10);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.VBlankWaitCompletions > 0, "The program never reached its frame loop.");
        return cpu;
    }
}
