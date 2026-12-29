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
    [InlineData(1, "resident", "24, 24", 0, false)]
    [InlineData(1, "resident", "24, 24", 1, true)]
    [InlineData(1, "resident", "24, 24, 2, 24, 24, 0, 0", 1, true)]
    [InlineData(48, "paged", "24, 24", 0, true)]
    [InlineData(48, "paged", "24, 24, 2, 24, 24, 0, 0", 1, false)]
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
        var build = GameBoyUnderTest.Instance.Build(Game("Sprite.Draw(Hero, 40, 40, 0);", "", "24, 24, maxPaletteSlots: 1"), FourGrays(1));
        var run = GameBoyUnderTest.Instance.Run(build);
        run.RunFrames(12);

        Assert.DoesNotContain(build.Warnings, warning => warning.Contains("drawn in four grays", StringComparison.Ordinal));
        Assert.Equal(new[] { 1, 2, 3 }, Shades((byte)run.ShownSpritePalette[1]));
        Assert.Equal(3, Picture((x, y) => Shown(run, 40 + x, 40 + y)).Where(char.IsDigit).Distinct().Count());
    }

    // One sheet drawn in both slots, beside a sheet of three grays in either, keeps its four and the other its own.
    [Theory]
    [InlineData("Sprite.Draw(Hero, 40, 40, 0); Sprite.Draw(Hero, 80, 40, 0, paletteSlot: 1);")]
    [InlineData("Sprite.Draw(Hero, 40, 40, 0); Sprite.Draw(Hero, 80, 40, 0); Sprite.Draw(Foe, 120, 40, 0);")]
    [InlineData("Sprite.Draw(Hero, 40, 40, 0); Sprite.Draw(Hero, 80, 40, 0); Sprite.Draw(Foe, 120, 40, 0, paletteSlot: 1);")]
    public void Every_draw_of_a_program_keeps_the_grays_of_its_sheet(string draws)
    {
        var run = Run(draws, "24, 24");

        Assert.Equal(Picture(FourGray), Picture((x, y) => Shown(run, 40 + x, 40 + y)));
        Assert.Equal(Picture(FourGray), Picture((x, y) => Shown(run, 80 + x, 40 + y)));
        Assert.Equal(draws.Contains("Foe", StringComparison.Ordinal) ? "0113" : "-1-1-1-1", string.Concat(Enumerable.Range(0, 4).Select(x => Shown(run, 120 + (x * 2), 40))));
    }

    // Where the other palette is taken, the sheet shows as if it had one slot, no other sprite changes, and the build says why.
    [Theory]
    [InlineData("Sprite.Draw(Hero, 40, 40, 0); Sprite.Draw(Foe, 100, 40, 0); Sprite.Draw(Foe, 120, 40, 0, paletteSlot: 1);", "", "other sprites are drawn")]
    [InlineData("Sprite.Draw(Hero, 40, 40, 0, paletteSlot: 1); Sprite.Draw(Foe, 120, 40, 0, effect: Effect.Flash);", "", "Effect.Flash and Effect.Glow take")]
    [InlineData("Sprite.Draw(Hero, 40, 40, 0, effect: Effect.Flash);", "", "Effect.Flash and Effect.Glow take")]
    [InlineData("Sprite.Draw(Hero, 40, 40, 0);", "SpritePalette Sprites = Palette.Sprite(0, 0, 1, 2, 3);", "declares a sprite palette")]
    public void A_sheet_of_four_grays_leaves_a_taken_palette_alone(string draws, string declarations, string reason)
    {
        var four = GameBoyUnderTest.Instance.Build(Game(draws, declarations, "24, 24"), FourGrays(1));
        var one = GameBoyUnderTest.Instance.Build(Game(draws, declarations, "24, 24, maxPaletteSlots: 1"), FourGrays(1));

        Assert.Equal(one.Rom, four.Rom);
        Assert.Contains(four.Warnings, warning => warning.Contains(reason, StringComparison.Ordinal));
    }

    // The sheet does not enter a palette that lacks white, nor one whose shades it would change: with a little light gray
    // in the palette and much dark gray in the sheet, the two together would show dark gray.
    [Theory]
    [InlineData(2, "Sprite.Draw(Hero, 40, 40, 0); Sprite.Draw(Dark, 100, 40, 0);", "SpriteAsset Dark = Sprite.Asset(\"assets/dark.png\", 32, 32);")]
    [InlineData(1, "Sprite.Draw(Hero, 40, 40, 0, paletteSlot: 1); Sprite.Draw(Foe, 120, 40, 0);", "")]
    public void A_sheet_of_four_grays_does_not_change_the_shades_of_others(int rare, string draws, string declarations)
    {
        var four = GameBoyUnderTest.Instance.Build(Game(draws, declarations, "24, 24"), OneRareGray(rare));
        var one = GameBoyUnderTest.Instance.Build(Game(draws, declarations, "24, 24, maxPaletteSlots: 1"), OneRareGray(rare));

        Assert.Equal(one.Rom, four.Rom);
        Assert.Contains(four.Warnings, warning => warning.Contains("ask for other shades", StringComparison.Ordinal));
    }

    // The second layer holds whichever gray the sheet's own palette leaves out, the rarer one.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void The_rarer_gray_is_the_one_shown_apart(int rare)
    {
        var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Instance.Build(Game("Sprite.Draw(Hero, 40, 40, 0);", "", "24, 24"), OneRareGray(rare)));
        run.RunFrames(12);

        Assert.Equal(Picture((x, y) => RareGray(rare, x, y)), Picture((x, y) => Shown(run, 40 + x, 40 + y)));
        Assert.Equal(7, run.ShownSprites.Select(cell => cell.Slot).Distinct().Count());
    }

    // Ten pieces fill a line; the ten more of the separate gray do not count on it.
    [Fact]
    public void The_pieces_of_the_fourth_gray_are_optional_on_a_line()
    {
        var build = GameBoyUnderTest.Instance.Build(Game("Sprite.Draw(Hero, 40, 40, 0);", "", "80, 16"), FourGrays(1, 80, 16));

        Assert.Contains(build.Warnings, warning => warning.Contains("for the fourth are up to 10 ", StringComparison.Ordinal));
    }

    private static ProgramRun Run(string draws, string asset)
    {
        var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Instance.Build(Game(draws, "", asset), FourGrays(1)));
        run.RunFrames(12);
        return run;
    }

    // Every gray and transparent scattered over the sheet, so that no two tiles of a frame match and a sheet of many frames
    // is paged. Each odd frame is the one before it four rows lower, so the two match when cut from rows of their own.
    private static int FourGray(int x, int y)
    {
        var row = x / 24 % 2 == 0 ? y : y - 4;
        var column = (uint)((x / 48 * 24) + (x % 24));
        return row is < 0 or >= 20 ? -1 : (int)(((column * 73856093) ^ ((uint)row * 19349663)) >> 7) % 5 - 1;
    }

    // The four grays, one of the middle ones in a single pixel.
    private static int RareGray(int rare, int x, int y) =>
        (x, y) is (3, 3) ? rare : (x + y) % 4 == rare ? 3 - rare : (x + y) % 4;

    private static string OneRareGray(int rare)
    {
        var directory = FourGrays(1);
        TestPng.Write(Path.Combine(directory, "assets", "hero.png"), 24, 24, (x, y) => Gray(RareGray(rare, x, y)));
        TestPng.Write(Path.Combine(directory, "assets", "dark.png"), 32, 32, (x, y) => Gray(1 + ((x + y) % 3)));
        return directory;
    }

    private static string FourGrays(int frames, int width = 24, int height = 24)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        TestPng.Write(Path.Combine(directory, "assets", "hero.png"), width * frames, height, (x, y) => Gray(FourGray(x, y)));
        // White, light gray and black.
        TestPng.WriteFrames(Path.Combine(directory, "assets", "foe.png"), 8, 16, Highlighted, [.. Enumerable.Repeat("11222233", 16)]);
        return directory;
    }

    private static (byte R, byte G, byte B)? Gray(int shade) =>
        shade < 0 ? null : ((byte)(255 - (85 * shade)), (byte)(255 - (85 * shade)), (byte)(255 - (85 * shade)));

    private static string Picture(Func<int, int, int> shade) =>
        string.Join('\n', Enumerable.Range(0, 24).Select(y => string.Concat(Enumerable.Range(0, 24).Select(x => shade(x, y) is >= 0 and var shown ? $"{shown}" : "."))));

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
            {{(draw.Contains("Foe", StringComparison.Ordinal) ? "SpriteAsset Foe = Sprite.Asset(\"assets/foe.png\", 8, 16);" : "")}}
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
