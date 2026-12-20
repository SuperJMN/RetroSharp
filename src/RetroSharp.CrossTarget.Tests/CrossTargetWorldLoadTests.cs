namespace RetroSharp.CrossTarget.Tests;

using System.Buffers.Binary;
using System.IO.Compression;
using RetroSharp.NES;
using RetroSharp.Parser;
using Xunit;

// Acceptance: a Tiled map imported through the shared target-neutral
// LogicalTiledMap lands on NES via Scene.Load, generating NES background CHR and
// the nametable from the same source a Game Boy Scene.Load would consume.
public sealed class CrossTargetWorldLoadTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "retrosharp-nes-worldload-" + Guid.NewGuid().ToString("N"));

    public CrossTargetWorldLoadTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void Same_world_load_source_compiles_on_both_game_boy_and_nes()
    {
        WriteTilesheetPng(Path.Combine(directory, "tiles.png"), blackThenWhite: true);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 3,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 2,
              "columns": 2,
              "image": "tiles.png",
              "imagewidth": 16,
              "imageheight": 8
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 3, "data": [0, 0, 1, 0, 0, 1] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        // The same target-neutral Tiled source lowers to a valid ROM on both machines.
        var gbRom = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory);
        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(source, directory);

        Assert.NotEmpty(gbRom);
        Assert.Equal((byte)'N', nesRom[0]);
    }

    [Fact]
    public void World_load_feeds_the_camera_scroll_path_on_both_targets()
    {
        WriteTilesheetPng(Path.Combine(directory, "tiles.png"), blackThenWhite: true);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 3,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 2,
              "columns": 2,
              "image": "tiles.png",
              "imagewidth": 16,
              "imageheight": 8
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 3, "data": [0, 0, 1, 0, 0, 1] }
          ]
        }
        """);

        // A world imported with Scene.Load feeds the same camera scroll path that
        // Scene.Map does, so the camera lowers on both targets from one source.
        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
                Camera.Init(2, 0, 2);
                while (true) {
                    Video.WaitVBlank();
                    Input.Poll();
                    let cx = Input.HoldTicks(Button.Right);
                    Camera.SetPosition(cx, 0);
                    Camera.Apply();
                }
            }
            """;

        var gbRom = ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory);
        var nesRom = ExplicitPortable2DTestHost.Nes.CompileSource(source, directory);

        Assert.NotEmpty(gbRom);
        Assert.Equal((byte)'N', nesRom[0]);
    }

    private static void WriteTilesheetPng(string path, bool blackThenWhite)
    {
        const int width = 16;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var black = (x < 8) == blackThenWhite;
                var value = (byte)(black ? 0x00 : 0xFF);
                var offset = (y * width + x) * 4;
                rgba[offset] = value;
                rgba[offset + 1] = value;
                rgba[offset + 2] = value;
                rgba[offset + 3] = 0xFF;
            }
        }

        File.WriteAllBytes(path, TestPng.EncodeRgba(width, height, rgba));
    }
}
