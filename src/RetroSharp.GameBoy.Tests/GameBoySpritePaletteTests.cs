namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy.Testing;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The shades a Game Boy sprite shows (#4118): each object palette the draws use takes the three shades its sprites'
/// colors ask for, white included, unless the program declares it.
/// </summary>
public sealed class GameBoySpritePaletteTests
{
    private const ushort Obp0 = 0xFF48;
    private const ushort Obp1 = 0xFF49;

    // Pilot's colors in runner-lift: white, a light gray and black.
    private static readonly (byte R, byte G, byte B, byte A)[] Highlighted =
    [
        (0x00, 0x00, 0x00, 0x00), (0xFF, 0xFF, 0xFF, 0xFF), (0xB8, 0xB8, 0xB8, 0xFF), (0x00, 0x00, 0x00, 0xFF),
    ];

    // Nothing lighter than light gray.
    private static readonly (byte R, byte G, byte B, byte A)[] Dim =
    [
        (0x00, 0x00, 0x00, 0x00), (0xAA, 0xAA, 0xAA, 0xFF), (0x55, 0x55, 0x55, 0xFF), (0x00, 0x00, 0x00, 0xFF),
    ];

    // A sheet of frames, which plans them together, and a logical layout, which plans each frame on its own.
    private const string Sheet = "8, 16";
    private const string Layout = "8, 16, 2, 8, 16, 0, 0";

    [Theory]
    [InlineData(0, Obp0, Obp1, Sheet)]
    [InlineData(1, Obp1, Obp0, Sheet)]
    [InlineData(0, Obp0, Obp1, Layout)]
    public void A_sprite_shows_its_white_in_the_palette_its_draw_selects(int slot, ushort drawn, ushort unused, string asset)
    {
        var cpu = Boot(Highlighted, $"Sprite.Draw(Hero, 40, 40, 0, false, {slot});", asset: asset);

        Assert.Equal(new[] { 0, 1, 3 }, Shades(cpu.IoRegister(drawn)));
        Assert.Equal(new[] { 1, 2, 3 }, Shades(cpu.IoRegister(unused)));
    }

    [Fact]
    public void A_sprite_with_no_white_keeps_light_gray_dark_gray_and_black()
    {
        var cpu = Boot(Dim, "Sprite.Draw(Hero, 40, 40, 0);");

        Assert.Equal(new[] { 1, 2, 3 }, Shades(cpu.IoRegister(Obp0)));
    }

    [Fact]
    public void A_declared_sprite_palette_keeps_its_shades()
    {
        var cpu = Boot(Highlighted, "Sprite.Draw(Hero, 40, 40, 0);", "SpritePalette Sprites = Palette.Sprite(0, 0, 2, 2, 3);");

        Assert.Equal(new[] { 2, 2, 3 }, Shades(cpu.IoRegister(Obp0)));
    }

    // A sheet drawn in the Game Boy's four grays shows every pixel in its own (#371), wherever the grays fall, in the
    // palettes of either slot, whichever way it flips and however its tiles are kept.
    [Theory]
    [InlineData(1, "resident", "24, 20", 0, false)]
    [InlineData(1, "resident", "24, 20", 1, true)]
    [InlineData(1, "resident", "24, 20, 2, 24, 20, 0, 0", 1, true)]
    [InlineData(48, "paged", "24, 20", 0, true)]
    [InlineData(48, "paged", "24, 20, 2, 24, 20, 0, 0", 1, false)]
    public void A_sprite_drawn_in_four_grays_shows_each_in_its_own(int frames, string residency, string asset, int slot, bool flipX)
    {
        var frame = frames - 1;
        var directory = FourGrays(frames);
        var build = GameBoyUnderTest.Instance.Build(
            Game($"Sprite.Draw(Hero, 40, 40, {frame}, flipX: {(flipX ? "true" : "false")}, paletteSlot: {slot});", "", asset),
            directory);
        var run = GameBoyUnderTest.Instance.Run(build);
        run.RunFrames(12);

        Assert.Equal(residency, Assert.Single(build.ReportSections.Sprites().Assets).Residency);
        Assert.Equal(
            Picture((x, y) => FourGray((frame * 24) + (flipX ? 23 - x : x), y)),
            Picture((x, y) => Shown(run, 40 + x, 40 + y)));
        Assert.Contains(build.Warnings, warning => warning.Contains("drawn in four grays", StringComparison.Ordinal));
    }

    [Fact]
    public void A_sheet_of_one_palette_slot_keeps_to_one_palette()
    {
        var build = GameBoyUnderTest.Instance.Build(Game("Sprite.Draw(Hero, 40, 40, 0);", "", "24, 20, maxPaletteSlots: 1"), FourGrays(1));
        var run = GameBoyUnderTest.Instance.Run(build);
        run.RunFrames(12);

        Assert.DoesNotContain(build.Warnings, warning => warning.Contains("drawn in four grays", StringComparison.Ordinal));
        Assert.Equal(new[] { 1, 2, 3 }, Shades((byte)run.ShownSpritePalette[1]));
        Assert.Equal(3, Picture((x, y) => Shown(run, 40 + x, 40 + y)).Where(char.IsDigit).Distinct().Count());
    }

    // The second palette holds dark gray, so no palette is free for a Flash, which blinks as the build says.
    [Fact]
    public void A_flash_beside_a_sprite_of_four_grays_blinks()
    {
        var build = GameBoyUnderTest.Instance.Build(
            Game("Sprite.Draw(Hero, 40, 40, 0); Sprite.Draw(Hero, 80, 40, 0, effect: Effect.Flash);", "", "24, 20"),
            FourGrays(1));

        Assert.Contains(build.Warnings, warning => warning.Contains("draws as Effect.Blink", StringComparison.Ordinal));
    }

    // Every gray and transparent scattered over the sheet, so no two tiles match and a sheet of many frames is paged.
    private static int FourGray(int x, int y) => (int)((((uint)x * 73856093) ^ ((uint)y * 19349663)) >> 7) % 5 - 1;

    private static string FourGrays(int frames)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        TestPng.Write(Path.Combine(directory, "assets", "hero.png"), 24 * frames, 20, (x, y) =>
            FourGray(x, y) is >= 0 and var shade ? ((byte)(255 - (85 * shade)), (byte)(255 - (85 * shade)), (byte)(255 - (85 * shade))) : null);
        return directory;
    }

    private static string Picture(Func<int, int, int> shade) =>
        string.Join('\n', Enumerable.Range(0, 20).Select(y => string.Concat(Enumerable.Range(0, 24).Select(x => shade(x, y) is >= 0 and var shown ? $"{shown}" : "."))));

    // The shade the sprites show at a screen pixel, -1 for none: of those opaque there, the leftmost, then the first in OAM.
    private static int Shown(ProgramRun run, int x, int y) =>
        run.ShownSprites
            .Where(cell => x >= cell.X && x < cell.X + 8 && y >= cell.Y && y < cell.Y + 8)
            .OrderBy(cell => cell.X)
            .ThenBy(cell => cell.Slot)
            .Select(cell => run.SpritePixelColor(cell, x - cell.X, y - cell.Y))
            .FirstOrDefault(shade => shade >= 0, -1);

    // The shades entries 1, 2 and 3 show; entry 0 is transparent.
    private static int[] Shades(byte palette) => [.. Enumerable.Range(1, 3).Select(entry => (palette >> (entry * 2)) & 3)];

    // A game that draws an 8x16 sprite whose rows use the colors 1, 2 and 3 of the palette, after its first frame.
    private static GameBoyTestCpu Boot((byte R, byte G, byte B, byte A)[] colors, string draw, string declarations = "", string asset = Sheet)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        TestPng.WriteFrames(Path.Combine(directory, "assets", "hero.png"), 8, 16, colors, [.. Enumerable.Repeat("11223333", 16)]);
        var build = GameBoyUnderTest.Instance.Build(Game(draw, declarations, asset), directory);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunFrames(1);
        return cpu;
    }

    // A game that draws a sprite cut as `asset` says.
    private static string Game(string draw, string declarations, string asset) =>
            $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("assets/hero.png", {{asset}});
            {{declarations}}

            struct HeroGame : IGame
            {
                void Start() { }

                void Update() { }

                void Draw()
                {
                    {{draw}}
                }
            }

            void Main()
            {
                HeroGame game;
                Game.Run(ref game);
            }
            """;
}
