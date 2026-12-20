namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy.Testing;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoySceneBackdropTests
{
    // A dark backdrop takes color index 0, which swaps places with the lightest tone (#2360): the opaque art keeps its shades.
    [Fact]
    public void Opaque_art_keeps_its_shades_over_a_dark_backdrop()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            GameBoyTestSupport.WriteTiledTilesheetPng(directory, "sheet.png", 8, 8, 0, 3);
            var cells = Enumerable.Repeat(0, 20 * 18).ToArray();
            cells[3 * 20 + 3] = 1;
            cells[3 * 20 + 5] = 2;
            File.WriteAllText(
                Path.Combine(directory, "room.tmj"),
                $$"""
                  {
                    "type": "map", "orientation": "orthogonal", "infinite": false,
                    "width": 20, "height": 18, "tilewidth": 8, "tileheight": 8,
                    "backgroundcolor": "#000000",
                    "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                    "tilesets": [ { "firstgid": 1, "name": "sheet", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2,
                                    "image": "sheet.png", "imagewidth": 16, "imageheight": 8 } ],
                    "layers": [ { "type": "tilelayer", "name": "scene", "width": 20, "height": 18, "data": [{{string.Join(',', cells)}}] } ]
                  }
                  """);
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                "import RetroSharp.Portable2D; void Main() { Scene.Load(\"room.tmj\"); Video.Init(); while (true) { Video.WaitVBlank(); } }",
                directory);
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

            cpu.RunFrames(10);

            Assert.Equal(3u, cpu.BackgroundShade(2, 2));
            Assert.Equal(0u, cpu.BackgroundShade(3 * 8 + 3, 3 * 8 + 3));
            Assert.Equal(3u, cpu.BackgroundShade(5 * 8 + 3, 3 * 8 + 3));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
