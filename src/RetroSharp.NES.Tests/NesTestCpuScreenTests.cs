namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The frame <see cref="NesTestCpu.ScreenColors"/> gives, which the frame budget compares two builds by (#358), against
/// the one an emulator written by others draws (<see cref="AprNesMachine"/>) from the same program: a page of tiles
/// under 64 crowded sprites, with every flip, palette and priority, so that they overlap, share lines past the eighth
/// and lie behind the background.
/// </summary>
public sealed class NesTestCpuScreenTests
{
    private const int Frames = 8;

    // PPUCTRL: bit 3 the 8x8 sprites' pattern table, bit 4 the background's, bit 5 sprites of 8x16. PPUMASK: bit 3 the
    // background, bit 4 the sprites.
    [Theory]
    [InlineData(0x08, 0x1E)]
    [InlineData(0x10, 0x1E)]
    [InlineData(0x20, 0x1E)]
    [InlineData(0x08, 0x14)]
    [InlineData(0x08, 0x0A)]
    public void The_screen_is_the_frame_another_emulator_draws(byte control, byte mask)
    {
        var rom = CrowdedRom(control, mask);
        var cpu = new NesTestCpu(rom);
        byte[] shown = [];
        cpu.OnVBlank = () => shown = cpu.ScreenColors();
        cpu.RunFrames(Frames);
        using var other = new AprNesMachine(rom);
        while (other.Cycles < Frames * 29781L || other.Scanline != 245)
        {
            other.Step();
        }

        var expected = other.Frame();

        Assert.True(expected.Distinct().Count() > 3, "The program no longer draws a picture.");
        var differing = Enumerable.Range(0, expected.Length).Where(pixel => expected[pixel] != shown[pixel]).ToList();
        Assert.True(
            differing.Count == 0,
            $"{differing.Count} pixels differ, first {string.Join(", ", differing.Take(8).Select(pixel => $"({pixel % 256}, {pixel / 256}): {shown[pixel]:X2}, not {expected[pixel]:X2}"))}.");
    }

    // A cartridge without a mapper whose program fills the palette, a name table and the sprite table from noise, turns
    // the picture on in a vertical blank and stops.
    private static byte[] CrowdedRom(byte control, byte mask)
    {
        const int Prg = 16;
        const int Chr = Prg + 0x8000;
        var noise = new Random(358);
        var rom = new byte[Chr + 0x2000];
        byte[] header = [(byte)'N', (byte)'E', (byte)'S', 0x1A, 2, 1];
        header.CopyTo(rom, 0);
        noise.NextBytes(rom.AsSpan(Chr));
        byte[] waitVblank = [0x2C, 0x02, 0x20, 0x10, 0xFB];                                    // BIT $2002; BPL
        static byte[] Copy(int from) => [0xBD, 0x00, (byte)from, 0x8D, 0x07, 0x20, 0xE8, 0xD0, 0xF7]; // a page to $2007
        byte[] program =
        [
            0x78, 0xA2, 0xFF, 0x9A,                                                              // SEI; LDX #$FF; TXS
            0xA9, 0x00, 0x8D, 0x00, 0x20, 0x8D, 0x01, 0x20,                                      // the picture off
            .. waitVblank, .. waitVblank,
            0xA9, 0x3F, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20, 0xA2, 0x00,              // $3F00, X = 0
            0xBD, 0x00, 0x90, 0x8D, 0x07, 0x20, 0xE8, 0xE0, 0x20, 0xD0, 0xF5,                    // 32 bytes from $9000
            0xA9, 0x20, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20, 0xA2, 0x00,              // $2000, X = 0
            .. Copy(0x91), .. Copy(0x92), .. Copy(0x93), .. Copy(0x94),
            0xBD, 0x00, 0x95, 0x9D, 0x00, 0x02, 0xE8, 0xD0, 0xF7,                                // the sprites to $0200
            .. waitVblank,
            0xA9, 0x00, 0x8D, 0x03, 0x20, 0xA9, 0x02, 0x8D, 0x14, 0x40,                          // and to the sprite table
            0xA9, control, 0x8D, 0x00, 0x20,
            0xA9, 0x05, 0x8D, 0x05, 0x20, 0xA9, 0x00, 0x8D, 0x05, 0x20,                          // scrolled 5 pixels
            0xA9, mask, 0x8D, 0x01, 0x20,
        ];
        program.CopyTo(rom, Prg);
        var stop = 0x8000 + program.Length;
        byte[] jump = [0x4C, (byte)stop, (byte)(stop >> 8)];
        jump.CopyTo(rom, Prg + program.Length);
        for (var color = 0; color < 32; color++)
        {
            rom[Prg + 0x1000 + color] = (byte)noise.Next(0x40);
        }

        noise.NextBytes(rom.AsSpan(Prg + 0x1100, 0x400));
        for (var sprite = 0; sprite < 64; sprite++)
        {
            // Half the sprites crowd a band of 32 lines; the others lie anywhere, past the right and bottom edges too.
            byte[] entry = [(byte)(sprite % 2 == 0 ? 100 + noise.Next(32) : noise.Next(256)), (byte)noise.Next(256), (byte)noise.Next(256), (byte)noise.Next(256)];
            entry.CopyTo(rom, Prg + 0x1500 + (sprite * 4));
        }

        byte[] vectors = [0x00, 0x80, 0x00, 0x80, 0x00, 0x80];
        vectors.CopyTo(rom, Prg + 0x7FFA);
        return rom;
    }
}
