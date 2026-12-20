namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

public sealed class WorldAssetDeclarationBaselineTests
{
    [Fact]
    public void Adjacent_compatible_tiles_share_the_visible_nes_attribute_palette()
    {
        var directory = CreateColorWorld(2);
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(ColorWorldSource, directory,
            registry, sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(4);

        var slot = cpu.PpuVram(0x23C0) & 3;
        var displayedColors = Enumerable.Range(1, 3)
            .Select(tone => cpu.PpuVram((ushort)(0x3F00 + slot * 4 + tone)))
            .ToHashSet();
        Assert.Contains((byte)NesPalette.HardwarePalette.Identity(new(Colors[0].R, Colors[0].G, Colors[0].B)), displayedColors);
        Assert.Contains((byte)NesPalette.HardwarePalette.Identity(new(Colors[1].R, Colors[1].G, Colors[1].B)), displayedColors);
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Compatible_tileset_colors_share_background_palettes_in_a_compiled_rom()
    {
        var directory = CreateColorWorld(5);
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(ColorWorldSource, directory,
            registry, sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(4);

        var emitted = Enumerable.Range(0, 16).Select(index => cpu.PpuVram((ushort)(0x3F00 + index))).ToHashSet();
        foreach (var (r, g, b) in Colors.Take(5))
        {
            Assert.Contains((byte)NesPalette.HardwarePalette.Identity(new(r, g, b)), emitted);
        }
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Unrepresentable_tileset_colors_report_the_world_and_four_palette_limit()
    {
        var directory = CreateColorWorld(13);
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var error = DiagnosticAssert.ThrowsInDocument(() => ExplicitPortable2DTestHost.Nes.CompileSource(
            ColorWorldSource, directory, registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()])),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, "map.tmj"));

        Assert.Contains("map.tmj", error.Diagnostics[0].Message);
        Assert.Contains("colors", error.Diagnostics[0].Message);
        Assert.Contains("four compatible background palette slots", error.Diagnostics[0].Message);
    }

    [Fact]
    public void Explicit_background_palette_overrides_image_derived_world_palette()
    {
        var fixture = TestRepository.Path("validation/fixtures/worldasset-declaration-baseline-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"))
            .Replace("SceneAsset Stage1", "BackgroundPalette Override = Palette.Background(0, 0, 3, 2, 1);\nSceneAsset Stage1", StringComparison.Ordinal);
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, fixture,
            registry, sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(4);

        Assert.Equal(new byte[] { 0x0F, 0x00, 0x10 },
            Enumerable.Range(1, 3).Select(index => cpu.PpuVram((ushort)(0x3F00 + index))).ToArray());
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void One_declared_world_without_activation_starts_safely_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/worldasset-declaration-baseline-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            fixture,
            registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);

        for (var attempts = 0; cpu.Ram(variables["frameCount"].Address) < 3 && attempts < 10; attempts++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.True(cpu.Ram(variables["frameCount"].Address) >= 3);
        // The authored map's first non-empty background pattern byte is visible in PPU memory.
        Assert.Equal(255, cpu.PpuVram(0x1010));
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        var observation = NesVideoSafeObserver.Observe(build.Rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 300_000, $"Execution exceeded 300,000 cycles: {cpu.Cycles}.");
    }

    private const string ColorWorldSource = """
        import RetroSharp.Portable2D;
        SceneAsset Map = Scene.Load("map.tmj");
        void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }
        """;

    private static readonly (byte R, byte G, byte B)[] Colors =
    [
        (0x27, 0x1B, 0x8F), (0x00, 0x00, 0xAB), (0x47, 0x00, 0x9F),
        (0x8F, 0x00, 0x77), (0xAB, 0x00, 0x13), (0xA7, 0x00, 0x00),
        (0x7F, 0x0B, 0x00), (0x43, 0x2F, 0x00), (0x00, 0x47, 0x00),
        (0x00, 0x51, 0x00), (0x00, 0x3F, 0x17), (0x1B, 0x3F, 0x5F),
        (0x00, 0x00, 0x00),
    ];

    private static string CreateColorWorld(int colorCount)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.NES.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var palette = new List<(byte R, byte G, byte B, byte A)> { (0, 0, 0, 0) };
        palette.AddRange(Colors.Take(colorCount).Select(color => (color.R, color.G, color.B, (byte)0xFF)));
        var frames = Enumerable.Range(1, colorCount)
            .Select(index => Enumerable.Repeat(new string((char)('0' + index), 8), 8).ToArray())
            .ToArray();
        NesTestAssets.WriteSpritePngFile(directory, "colors.nes.png", 8, 8, palette, frames);
        File.WriteAllText(Path.Combine(directory, "colors.tsj"), $$"""
            { "type":"tileset", "name":"colors", "tilewidth":8, "tileheight":8,
              "tilecount":{{colorCount}}, "columns":{{colorCount}},
              "image":"colors.png", "imagewidth":{{colorCount * 8}}, "imageheight":8 }
            """);
        var gids = string.Join(",", Enumerable.Range(0, 16 * 16).Select(index => index < colorCount ? index + 1 : 1));
        File.WriteAllText(Path.Combine(directory, "map.tmj"), $$"""
            { "type":"map", "orientation":"orthogonal", "infinite":false,
              "width":16, "height":16, "tilewidth":8, "tileheight":8,
              "backgroundcolor":"#FFFFFF",
              "properties":[{"name":"retrosharpStreamY","type":"int","value":0}],
              "tilesets":[{"firstgid":1,"source":"colors.tsj"}],
              "layers":[{"type":"tilelayer","name":"scene","width":16,"height":16,"data":[{{gids}}]}] }
            """);
        return directory;
    }
}
