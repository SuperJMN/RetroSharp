namespace RetroSharp.GameBoy.Tests;

using Xunit;

public sealed class GameBoyTestCpuWindowTests
{
    private const ushort CompletionAddress = 0xC000;
    private const byte WindowTop = 128;
    private const byte WindowLeft = 8;

    // Tile 1's top row is shade 3 and only the window's map ($9C00) uses it. The background map is tile 0, shade 0,
    // but for the cell just above the window's corner: tile 2, whose bottom row is shade 2.
    [Fact]
    public void Window_covers_the_background_from_its_top_left_corner()
    {
        var cpu = Run(lcdc: 0xF1);

        Assert.Equal(2u, cpu.BackgroundShade(WindowLeft, WindowTop - 1));
        Assert.Equal(0u, cpu.BackgroundShade(WindowLeft - 1, WindowTop));
        Assert.Equal(3u, cpu.BackgroundShade(WindowLeft, WindowTop));
    }

    // $B1: the window is on and reads the $9800 map, whose entry 0 is tile 0; $D1: the window is off.
    [Theory]
    [InlineData(0xB1, 0u)]
    [InlineData(0xD1, 0u)]
    public void Window_corner_shows_the_map_lcdc_selects(byte lcdc, uint shade)
    {
        var cpu = Run(lcdc);

        Assert.Equal(shade, cpu.BackgroundShade(WindowLeft, WindowTop));
    }

    private static GameBoyTestCpu Run(byte lcdc)
    {
        var rom = new byte[0x8000];
        byte[] program =
        [
            0x3E, 0xFF,                                           // LD A,$FF
            0xEA, 0x10, 0x80,                                     // LD ($8010),A: tile 1, row 0, low plane
            0xEA, 0x11, 0x80,                                     // LD ($8011),A: tile 1, row 0, high plane
            0xEA, 0x2F, 0x80,                                     // LD ($802F),A: tile 2, row 7, high plane
            0x3E, 0x01,                                           // LD A,1
            0xEA, 0x00, 0x9C,                                     // LD ($9C00),A: window map entry 0 = tile 1
            0x3E, 0x02,                                           // LD A,2
            0xEA, 0xE1, 0x99,                                     // LD ($99E1),A: background map row 15, column 1 = tile 2
            0x3E, 0xE4,                                           // LD A,$E4
            0xE0, 0x47,                                           // LDH (BGP),A: index n shows shade n
            0x3E, WindowTop,                                      // LD A,WindowTop
            0xE0, 0x4A,                                           // LDH (WY),A
            0x3E, WindowLeft + 7,                                 // LD A,WindowLeft+7
            0xE0, 0x4B,                                           // LDH (WX),A
            0x3E, lcdc,                                           // LD A,lcdc
            0xE0, 0x40,                                           // LDH (LCDC),A
            0x3E, 0x01,                                           // LD A,1
            0xEA, 0x00, 0xC0,                                     // LD (CompletionAddress),A
        ];
        program.CopyTo(rom, 0x0100);
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunUntilWramEquals(CompletionAddress, 1, maxInstructions: 40);
        return cpu;
    }
}
