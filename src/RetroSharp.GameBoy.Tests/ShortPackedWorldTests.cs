namespace RetroSharp.GameBoy.Tests;

using System.Globalization;
using System.Text;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A packed world (more than 255 columns) lower than the screen shows its own rows and the empty tile
/// below them, as an unpacked one does, not its rows again as a mosaic (#2047), and the empty tile above a world that
/// starts below row 0 (#2093), or a world taller than the screen, or one wholly below it, with the camera still or
/// walking up and down; its edge preparations write only inside their payloads (#3644). A camera no call moves
/// vertically over a world shorter than the screen from row 0 shows it centred, the image holding the camera's start
/// <c>imageRow</c> rows above it (#3636).
/// </summary>
public sealed class ShortPackedWorldTests
{
    private const int MetatileColumns = 160;

    private const string Source = """
                                  void Main()
                                  {
                                      Video.Init();
                                      Scene.Load("short.tmj");
                                      Camera.Init(320, 0, ROWS);
                                      i16 cameraX = 0;
                                      i16 cameraY = 0; // moving Y makes the program stream diagonally
                                      i16 stepY = STEPY; // the world lower than the screen does not stream rows below it yet
                                      while (true)
                                      {
                                          Video.WaitVBlank();
                                          Camera.Apply();
                                          MOVE;
                                          if (cameraX < 2300) { cameraX += 4; }
                                          cameraY += stepY;
                                          if (cameraY >= 64) { stepY = -1; }
                                          if (cameraY <= 0 && stepY < 0) { stepY = 1; }
                                      }
                                  }
                                  """;

    [Theory]
    [InlineData(false, 4, 0, 5)]
    [InlineData(false, 12, 4)]
    [InlineData(false, 12, 0)]
    [InlineData(false, 4, 20)]
    [InlineData(true, 4, 0)]
    [InlineData(true, 12, 4)]
    [InlineData(true, 12, 10)]
    public void Rows_outside_a_packed_world_show_the_empty_tile_on_every_frame(bool diagonal, int metatileRows, int streamY, int imageRow = 0)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-short-packed-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "short.tmj"), Tmj(metatileRows, streamY));
            File.WriteAllText(
                Path.Combine(directory, "short.tsx"),
                File.ReadAllText(TestRepository.Path("samples/tiled-hscroll/assets/tilesets/stage1-visual.tsx"))
                    .Replace("../../../shared/", TestRepository.Path("samples/shared/") + "/", StringComparison.Ordinal));
            var map = GameBoyTiledMapImporter.Load(Path.Combine(directory, "short.tmj"));
            Assert.True(map.Width > 255 && map.Height == 2 * metatileRows, $"the scene is {map.Width} x {map.Height}, not a packed scene of {2 * metatileRows} rows");

            var source = Source.Replace("ROWS", (2 * metatileRows).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("MOVE", diagonal ? "Camera.SetPosition(cameraX, cameraY)" : "Camera.SetX(cameraX)", StringComparison.Ordinal).Replace("STEPY", streamY > 0 ? "1" : "0", StringComparison.Ordinal);
            var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
            Assert.True(GameBoyLibraryStaticSetup.Of(program).StaticSetup.Camera.StreamsDiagonally == diagonal, $"the camera streams diagonally: {GameBoyLibraryStaticSetup.Of(program).StaticSetup.Camera.StreamsDiagonally}, not {diagonal}");
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var cpu = new GameBoyTestCpu(build.Rom)
            {
                CycleAccurateLy = true,
                EnforceVblankVramWrites = true,
            };
            cpu.SetIoRegister(0xFF40, 0x91);
            var writes = PackedEdgePayloadWrites.Watch(cpu, program, build);
            var scrolled = 0;
            for (var frame = 0; frame < 620; frame++)
            {
                cpu.RunPhysicalFrame();
                if (!GameBoyShownCamera.LcdOn(cpu) && scrolled == 0)
                {
                    continue; // the first picture is not drawn yet
                }

                var shown = GameBoyShownCamera.Read(cpu, build, $"frame {frame}", image: (0, -8 * imageRow));
                scrolled = Math.Max(scrolled, shown.X);
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, map, $"frame {frame}", shown: shown, streamY: streamY);
            }

            Assert.True(scrolled > 2000, $"the camera reached x {scrolled}, so the test does not scroll the scene");
            Assert.True(writes.AssertInsidePayloads() > 100, "the walk prepared too few edges to judge.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A different tile in every cell of the world's first rows, so a repeated row never equals the empty tile.
    private static string Tmj(int metatileRows, int streamY)
    {
        var data = new StringBuilder();
        for (var row = 0; row < metatileRows; row++)
        {
            for (var column = 0; column < MetatileColumns; column++)
            {
                data.Append(CultureInfo.InvariantCulture, $"{1 + (column * 3 + row * 7) % 100},");
            }
        }

        return $$"""
                 {"compressionlevel":-1,"height":{{metatileRows}},"infinite":false,"layers":[{"data":[{{data.ToString().TrimEnd(',')}}],"height":{{metatileRows}},"id":1,"name":"scene","opacity":1,"type":"tilelayer","visible":true,"width":{{MetatileColumns}},"x":0,"y":0}],"nextlayerid":2,"nextobjectid":1,"orientation":"orthogonal","properties":[{"name":"retrosharpStreamY","type":"int","value":{{streamY}}},{"name":"retrosharpSceneY","type":"int","value":0},{"name":"retrosharpSceneHeight","type":"int","value":{{metatileRows}}}],"renderorder":"right-down","tiledversion":"1.12.2","tileheight":16,"tilesets":[{"firstgid":1,"source":"short.tsx"}],"tilewidth":16,"type":"map","version":"1.10","width":{{MetatileColumns}}}
                 """;
    }
}
