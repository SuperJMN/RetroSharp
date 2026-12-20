namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;

// The border, and the left column a scrolling camera blanks, show sprite color 0 (register 7).
// Sprites never show that entry, so it carries the background color: the blanked column reads as
// background instead of a black strip.
public sealed class MasterSystemBorderColorTests
{
    private const int BootFrames = 20;
    private const int BorderEntry = 16;

    // A sky color avoided as entry 0 (because a font prints in it) lands in a non-zero entry, so the border
    // takes the entry the map's tiles show most instead of entry 0.
    [Fact]
    public void Scrolling_world_blanks_its_left_column_in_the_color_it_shows_most()
    {
        var directory = CreateNonZeroSkyWorld(out _);
        const string source = """
                              import RetroSharp.Portable2D;

                              FontAsset Ui = Font.Asset("font.png", "A");

                              void Main()
                              {
                                  i16 x = 0;
                                  Video.Init();
                                  Scene.Load("map.tmj");
                                  Camera.Init(40, 0, 24);
                                  Text.Print(Ui, 2, 1, "A");
                                  while (true)
                                  {
                                      if (x < 64) { x += 1; }
                                      Camera.SetPosition(x, 0);
                                      Video.WaitVBlank();
                                      Camera.Apply();
                                  }
                              }
                              """;
        var machine = new MasterSystemTestMachine(Compile(source, directory));

        machine.RunFrames(120);

        Assert.NotEqual(0, machine.VdpRegister(0) & 0x20);
        Assert.NotEqual(machine.Cram(0, 1)[0], machine.Cram(BorderEntry, 1)[0]);
        var pixels = machine.ScreenPixels();
        var width = machine.Vdp.Width;
        var sky = pixels[(16 * width) + 128];
        Assert.All(Enumerable.Range(0, 8), x => Assert.Equal(sky, pixels[(16 * width) + x]));
    }

    [Fact]
    public void Activated_world_brings_its_background_color_to_the_border()
    {
        var machine = new MasterSystemTestMachine(CompileFile("samples/world-activation/src/main.rcs", "samples/world-activation", EnemyMotionProgram.Registry()));
        var borders = new HashSet<byte>();
        for (var frame = 0; frame < 400; frame++)
        {
            machine.RunFrame();
            if (machine.DisplayEnabled)
            {
                var border = machine.Cram(BorderEntry, 1)[0];
                Assert.Contains(border, machine.Cram(0, 16));
                borders.Add(border);
            }
        }

        Assert.True(borders.Count >= 2, $"the border kept {string.Join(", ", borders)} across both scenes");
    }

    [Fact]
    public void Palette_set_on_the_border_entry_wins()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Palette.Set(16, 0x30);
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;
        var machine = new MasterSystemTestMachine(Compile(source, null));

        machine.RunFrames(BootFrames);

        Assert.Equal(0x30, machine.Cram(BorderEntry, 1)[0]);
    }

    // When the most shown color is avoided as entry 0, Palette.Set on that non-zero entry reaches the border.
    [Fact]
    public void Palette_set_on_the_most_shown_entry_reaches_the_border()
    {
        var directory = CreateNonZeroSkyWorld(out var skyColor);
        var room = MasterSystemSceneRoom.Whole with { Inks = [("Ui", skyColor)] };
        var borderSource = MasterSystemTiledWorldImporter.Import(
            MasterSystemProfile.MasterSystem,
            Path.Combine(directory, "map.tmj"),
            room: room).BorderSource;
        Assert.NotEqual(0, borderSource);

        var source = $$"""
                       import RetroSharp.Portable2D;

                       FontAsset Ui = Font.Asset("font.png", "A");

                       void Main()
                       {
                           Video.Init();
                           Scene.Load("map.tmj");
                           Text.Print(Ui, 2, 1, "A");
                           Palette.Set({{borderSource}}, 0x30);
                           while (true)
                           {
                               Video.WaitVBlank();
                           }
                       }
                       """;
        var machine = new MasterSystemTestMachine(Compile(source, directory));

        machine.RunFrames(BootFrames);

        Assert.Equal(0x30, machine.Cram(borderSource, 1)[0]);
        Assert.Equal(0x30, machine.Cram(BorderEntry, 1)[0]);
    }

    [Fact]
    public void Without_a_world_the_border_copies_entry_zero()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Palette.Set(0, 0x21);
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;
        var machine = new MasterSystemTestMachine(Compile(source, null));

        machine.RunFrames(BootFrames);

        Assert.Equal(0x21, machine.Cram(BorderEntry, 1)[0]);
    }

    private static string CreateNonZeroSkyWorld(out RetroSharp.Sdk.Portable2D.PaletteRgb skyColor)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-border-color-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var sky = (R: (byte)0x55, G: (byte)0xAA, B: (byte)0xFF);
        var ground = (R: (byte)0x00, G: (byte)0xAA, B: (byte)0x00);
        skyColor = new(sky.R, sky.G, sky.B);
        TestPng.Write(Path.Combine(directory, "tiles.png"), 16, 8, (x, _) => x < 8 ? sky : ground);
        TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (x, y) => x is >= 2 and <= 5 && y is >= 2 and <= 5 ? (sky.R, sky.G, sky.B, (byte)0xFF) : ((byte)0, (byte)0, (byte)0, (byte)0));
        // 40x24 world: 23 rows of sky (tile 1) and 1 bottom row of ground (tile 2).
        var gids = Enumerable.Repeat(1, 40 * 23).Concat(Enumerable.Repeat(2, 40)).ToArray();
        MasterSystemTiledWorldTests.WriteMap(Path.Combine(directory, "map.tmj"), width: 40, height: 24, gids, backgroundColor: null, tileCount: 2);
        return directory;
    }

    // A sample that imports RetroSharp.Kinematics, as world-activation does, passes a registry that holds it.
    private static byte[] CompileFile(string relativePath, string? baseDirectory = null, SdkLibraryRegistry? registry = null)
    {
        var path = TestRepository.Path(relativePath);
        return Compile(File.ReadAllText(path), baseDirectory is null ? Path.GetDirectoryName(path) : TestRepository.Path(baseDirectory), registry);
    }

    private static byte[] Compile(string source, string? baseDirectory, SdkLibraryRegistry? registry = null) =>
        MasterSystemRomCompiler.CompileSource(
            source,
            baseDirectory,
            sdkLibraryRegistry: registry ?? Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
