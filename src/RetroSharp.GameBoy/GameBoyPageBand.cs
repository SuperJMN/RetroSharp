namespace RetroSharp.GameBoy;

/// <summary>
/// The background's second tile map shown from a scanline down (<see cref="GameBoyMapPublication"/>, #3704), which
/// Portable2D's covered page over a band of rows takes: a dialogue box above the HUD. The background changes to the
/// map at a scanline, which only an interrupt can time while the program's own code runs. A program that splits the
/// background so is the only one that enables interrupts, and only while the split shows:
/// <list type="bullet">
/// <item>STAT's, where LY reaches LYC, the line above the split: it waits for that line's horizontal blank and sets LCDC
/// bit 3 and the second map's scroll, which the lines below draw with;</item>
/// <item>the vertical blank's: it clears LCDC bit 3 and writes again the scroll the last frame wait published, so a
/// frame whose wait comes late still shows the first map above the split.</item>
/// </list>
/// Both push only AF. The handlers sit in the cartridge's first 256 bytes, which hold nothing else.
/// </summary>
public static class GameBoyPageBand
{
    /// <summary>WRAM bytes from which the interrupt restores SCX and SCY.</summary>
    public static ushort Scroll => GameBoyRuntimeMemoryLayout.BackgroundSplit.Scroll;

    internal const byte Stat = 0x41;
    public const byte Lyc = 0x45;
    internal const byte InterruptFlags = 0x0F;
    public const byte InterruptEnable = 0xFF;

    // STAT bit 6: the interrupt's LYC source.
    internal const byte StatLycSource = 0x40;

    // IE while the split shows: the vertical blank's interrupt and STAT's.
    public const byte BandInterrupts = 0x03;

    /// <summary>The tile map the lines above a split draw, LCDC bit 3 clear, and the one the lines below it draw.</summary>
    public const ushort FirstMap = 0x9800;
    public const ushort SecondMap = GameBoySdkOperationLowerer.WindowMap;

    /// <summary>The second map's vertical scroll: 8 lines down for each of its rows above the first it shows.</summary>
    public static byte PageScrollY(int firstRow) => checked((byte)(firstRow * 8));

    private const int VBlankVector = 0x0040;
    private const int StatVector = 0x0048;
    // Past the five interrupt vectors, the last of which, the joypad's, is at $0060.
    private const int VBlankHandler = 0x0068;
    private const int StatHandler = 0x0088;

    /// <summary>The vertical blank's handler from its interrupt to its return: the dispatch, the jump and its body.</summary>
    internal const long VBlankHandlerTCycles = 20 + 16 + 16 + 12 + 8 + 12 + 16 + 12 + 16 + 12 + 12 + 16;

    /// <summary>
    /// Writes the two vectors and their handlers into the cartridge's first bank. The second map's scroll is
    /// <see cref="PageScrollY"/>, past the window's rows in it.
    /// </summary>
    internal static void WriteHandlers(byte[] rom, int firstRow)
    {
        const ushort scrollX = GameBoyRuntimeMemoryLayout.BackgroundSplit.Scroll;
        const ushort scrollY = GameBoyRuntimeMemoryLayout.BackgroundSplit.Scroll + 1;

        ReadOnlySpan<byte> vblank =
        [
            0xF5,                               // PUSH AF
            0xF0, 0x40,                         // LDH A,(LCDC)
            0xE6, 0xF7,                         // AND $F7: the background's map is the first
            0xE0, 0x40,                         // LDH (LCDC),A
            0xFA, scrollX & 0xFF, scrollX >> 8, // LD A,(the scroll published, X)
            0xE0, 0x43,                         // LDH (SCX),A
            0xFA, scrollY & 0xFF, scrollY >> 8, // LD A,(the scroll published, Y)
            0xE0, 0x42,                         // LDH (SCY),A
            0xF1,                               // POP AF
            0xD9,                               // RETI
        ];
        ReadOnlySpan<byte> stat =
        [
            0xF5,                               // PUSH AF
            0xF0, Stat,                         // wait: LDH A,(STAT)
            0xE6, 0x03,                         // AND 3
            0x20, 0xFA,                         // JR NZ,wait: until the line's horizontal blank
            0xF0, 0x40,                         // LDH A,(LCDC)
            0xF6, 0x08,                         // OR 8: the background's map is the second
            0xE0, 0x40,                         // LDH (LCDC),A
            0xAF,                               // XOR A
            0xE0, 0x43,                         // LDH (SCX),A
            0x3E, PageScrollY(firstRow),        // LD A,the second map's first row
            0xE0, 0x42,                         // LDH (SCY),A
            0xF1,                               // POP AF
            0xD9,                               // RETI
        ];
        rom[VBlankVector] = 0xC3; // JP
        rom[VBlankVector + 1] = VBlankHandler & 0xFF;
        rom[VBlankVector + 2] = VBlankHandler >> 8;
        rom[StatVector] = 0xC3; // JP
        rom[StatVector + 1] = StatHandler & 0xFF;
        rom[StatVector + 2] = StatHandler >> 8;
        vblank.CopyTo(rom.AsSpan(VBlankHandler));
        stat.CopyTo(rom.AsSpan(StatHandler));
    }
}
