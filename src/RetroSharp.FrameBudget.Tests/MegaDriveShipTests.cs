namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using Xunit;
using Zafiro.MegaDrive.Debug.Emulator;

public sealed class MegaDriveShipTests
{
    [Fact]
    public void Move_shoot_score_lose_all_three_ships_and_start_again()
    {
        var build = FrameBudgetBuilds.Project("benchmarks/ship/ship.retrosharp.json", "md");
        var symbols = SymbolFileProjection.ParseSymbols(File.ReadAllText(build.Symbols!));
        var machine = new MegaDriveMachine(build.Rom, "ntsc");
        var font = PngImage.Read(TestRepository.File("benchmarks/ship/assets/font.png"));

        int Read(string name) => machine.PeekM68k((uint)symbols["game." + name].Address);
        void Play(int frames, string buttons = "")
        {
            machine.SetController(buttons);
            for (int i = 0; i < frames; i++) machine.RunWholeFrameFast();
            Assert.Equal(0, machine.PeekM68k((uint)symbols["$fault"].Address));
        }
        void Until(string name, int expected, string buttons = "")
        {
            for (int i = 0; i < 1200 && Read(name) != expected; i++) Play(1, buttons);
            Assert.Equal(expected, Read(name));
        }

        Play(25);
        int start = Read("playerX");
        Assert.Equal(3, Read("lives"));
        Row(0, "SC 000000");
        Play(10, "right a");
        Assert.True(Read("playerX") > start);
        Assert.Equal(1, Read("bolts.slots[0].active"));
        WhitePixels(Read("playerX") - 4, Read("playerY"), 20, 12);
        WhitePixels(Read("bolts.slots[0].x"), Read("bolts.slots[0].y"), 2, 20);
        Play(10, "left a");
        Assert.Equal(start, Read("playerX"));
        Until("scoreHundreds", 1, "a");
        Play(3);
        Row(0, "SC 000100");

        void LoseShip(int left)
        {
            Until("lives", left);
            Assert.Equal(0, Read("playerAlive"));
            Until("blasts.slots[0].active", 0);
            Play(3);
        }

        LoseShip(2);
        Until("playerAlive", 1, "a");
        LoseShip(1);
        Until("playerAlive", 1, "a");
        LoseShip(0);
        Row(1, "GAME OVER");
        Until("playerRising", 1, "a");
        Until("playerRising", 0);
        Assert.Equal(3, Read("lives"));
        Assert.Equal(1, Read("playerAlive"));
        Assert.Equal(0, Read("scoreHundreds"));
        Row(0, "SC 000000");
        Row(1, "HI 010000");

        // The H32 picture is centered in the emulator's full raster.
        static int Pixel(int x, int y) => 3 * (320 * y + 32 + x);
        void WhitePixels(int left, int top, int width, int height)
        {
            var rgb = machine.Core.RenderFrameRgb();
            Assert.Contains(Enumerable.Range(0, width * height), i =>
                rgb.AsSpan(Pixel(left + i % width, top + i / width), 3).IndexOfAnyExcept((byte)255) < 0);
        }
        void Row(int row, string text)
        {
            const string alphabet = "0123456789SCOREHIGAMV";
            var rgb = machine.Core.RenderFrameRgb();
            for (int x = 0; x < text.Length * 8; x++)
            for (int y = 0; y < 8; y++)
            {
                int glyph = alphabet.IndexOf(text[x / 8]);
                bool ink = glyph >= 0 && font.RgbaPixels[font.PixelOffset(8 * glyph + x % 8, y) + 3] != 0;
                Assert.Equal(ink, rgb[Pixel(88 + x, 208 + 8 * row + y) + 2] != 0);
            }
        }
    }
}
