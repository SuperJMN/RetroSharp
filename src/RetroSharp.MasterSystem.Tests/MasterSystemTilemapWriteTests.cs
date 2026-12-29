namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

// Tilemap.Set with runtime arguments queues the write; the next frame wait writes it to the name
// table in VBlank, as on every target (RuntimeTilemapSetCases). These are the Master System's own cases.
public sealed class MasterSystemTilemapWriteTests
{
    private const ushort NameTable = 0x3800;

    // Built-in tile 1 is solid, so a written cell shows on screen.
    private const int Solid = 1;

    [Theory]
    [InlineData("3, 28, tile")]
    [InlineData("tile: tile, y: 28, x: 3")]
    public void A_constant_cell_outside_the_name_table_fails_with_a_diagnostic(string arguments)
    {
        var source = $$"""
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  u8 tile = 1;
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      Tilemap.Set({{arguments}});
                                  }
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(() => Compile(source), DiagnosticCodes.SdkArgumentOutOfRange, "28");

        Assert.Equal("'Tilemap.Set' argument 2 must be between 0 and 27 on Master System.", exception.Message);
    }

    /// <summary>
    /// A runtime row past the name table is dropped and a runtime column wraps, so neither reaches
    /// the sprite table nor a VDP register.
    /// </summary>
    [Fact]
    public void Runtime_cells_outside_the_name_table_stay_out_of_the_sprite_table_and_registers()
    {
        // The same loop without the writes past the name table leaves the registers and the sprite
        // table as they should be.
        static string Program(string outside) => $$"""
                                                   import RetroSharp.Portable2D;

                                                   void Main()
                                                   {
                                                       Video.Init();
                                                       u8 y = 28;
                                                       u8 x = 33;
                                                       while (true)
                                                       {
                                                           Video.WaitVBlank();
                                                           {{outside}}
                                                           y += 4;
                                                           if (y > 60)
                                                           {
                                                               y = 28;
                                                           }

                                                           Tilemap.Set(x, 4, 1);
                                                       }
                                                   }
                                                   """;
        (byte[] Registers, byte[] Sat) Run(string outside)
        {
            var machine = MasterSystemManagedGame.NewMachine(Compile(Program(outside)));
            for (var frame = 0; frame < 40; frame++)
            {
                MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
            }

            Assert.Equal([Solid, 0], machine.Vram(NameTable + (((4 * 32) + 1) * 2), 2));
            return (Enumerable.Range(0, 11).Select(machine.VdpRegister).ToArray(), machine.Vram(0x3F00, 0x100));
        }

        var expected = Run("Tilemap.Set(3, 4, 0);");
        var written = Run("Tilemap.Set(3, y, 7);");

        Assert.Equal(expected.Registers, written.Registers);
        Assert.Equal(expected.Sat, written.Sat);
    }

    /// <summary>
    /// In a scene of 32x32 tiles a run-time row past the scene's 7 rows of tiles is dropped, whatever the byte: the
    /// whole video memory, pattern area included, ends as in the same loop that sets row 0 instead (#2373).
    /// </summary>
    [Fact]
    public void Runtime_rows_past_a_32x32_scene_grid_leave_the_video_memory_unchanged()
    {
        static string Program(string row) => $$"""
                                               import RetroSharp.Portable2D;

                                               void Main()
                                               {
                                                   Video.Init();
                                                   Scene.Load("level.tmj");
                                                   u8 y = 0;
                                                   while (true)
                                                   {
                                                       Video.WaitVBlank();
                                                       {{row}}
                                                       y += 5;
                                                   }
                                               }
                                               """;
        (byte[] Registers, byte[] Vram) Run(string row)
        {
            var machine = MasterSystemManagedGame.NewMachine(Compile(Program(row), RuntimeTilemapSetCases.LargestTilesDirectory));
            for (var frame = 0; frame < 70; frame++)
            {
                MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
            }

            return (Enumerable.Range(0, 11).Select(machine.VdpRegister).ToArray(), machine.Vram(0, 0x4000));
        }

        var expected = Run("u8 row = y; if (row > 6) { row = 0; } Tilemap.Set(1, row, 5);");
        var written = Run("Tilemap.Set(1, y, 5);");

        Assert.Equal(expected.Registers, written.Registers);
        Assert.Equal(expected.Vram, written.Vram);
    }

    /// <summary>
    /// A diagonal camera streaming both edges, eight sprites and a full queue of runtime writes
    /// every frame share the VBlank: no write lands in the picture.
    /// </summary>
    [Fact]
    public void Runtime_writes_share_the_vblank_with_a_scrolling_camera_and_sprites()
    {
        var draws = string.Join("\n", Enumerable.Range(0, 8).Select(i => $"        Sprite.Draw(Hero, {(i * 24) + 8}, {((i % 4) * 40) + 20}, 0);"));
        var source = $$"""
                       import RetroSharp.Portable2D;

                       SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

                       void Main()
                       {
                           Video.Init();
                           Scene.Column(0, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5);
                           Scene.Column(7, 5, 4, 3, 2, 1, 5, 4, 3, 2, 1);
                           Scene.Map(80, 0, 10);
                           Camera.Init(80, 0, 10);
                           i16 cameraX = 400;
                           i16 cameraY = 300;
                           u8 t = 0;
                           while (true)
                           {
                               Camera.SetPosition(cameraX, cameraY);
                               Video.WaitVBlank();
                               Camera.Apply();
                               for (u8 i = 0; i < 32; i += 1)
                               {
                                   Tilemap.Set(i, 26, t);
                               }

                               t += 1;
                       {{draws}}
                           }
                       }
                       """;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Path("samples/sprite-draw"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var machine = MasterSystemManagedGame.NewMachine(compiled);
        for (var frame = 0; frame < 80; frame++)
        {
            MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
        }
    }

    private static MasterSystemCompileResult Compile(string source, string? directory = null) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
