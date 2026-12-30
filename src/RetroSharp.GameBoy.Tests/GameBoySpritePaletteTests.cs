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

    // A picture, whose cells the Game Boy cuts alike, and a file that marks its box, for which it lists each frame's sprites.
    private const string Picture = "assets/hero.png";
    private const string Boxed = "assets/hero.aseprite";

    [Theory]
    [InlineData(0, Obp0, Obp1, Picture)]
    [InlineData(1, Obp1, Obp0, Picture)]
    [InlineData(0, Obp0, Obp1, Boxed)]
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

    // The shades entries 1, 2 and 3 show; entry 0 is transparent.
    private static int[] Shades(byte palette) => [.. Enumerable.Range(1, 3).Select(entry => (palette >> (entry * 2)) & 3)];

    // A game that draws an 8x16 sprite whose rows use the colors 1, 2 and 3 of the palette, after its first frame.
    private static GameBoyTestCpu Boot((byte R, byte G, byte B, byte A)[] colors, string draw, string declarations = "", string asset = Picture)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        string[][] art = [[.. Enumerable.Repeat("11223333", 16)]];
        TestSprite.Write(Path.Combine(directory, "assets", "hero.png"), colors, art);
        TestSprite.Write(Path.Combine(directory, "assets", "hero.aseprite"), colors, art, box: (0, 0, 8, 16));
        var build = GameBoyUnderTest.Instance.Build(
            $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("{{asset}}");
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
            """,
            directory);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunFrames(1);
        return cpu;
    }
}
