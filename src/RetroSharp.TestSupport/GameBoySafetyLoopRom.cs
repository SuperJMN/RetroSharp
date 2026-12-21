namespace RetroSharp.TestSupport;

/// <summary>
/// A hand-assembled Game Boy ROM that waits for every frame as the runtime does and writes VRAM and OAM once a frame: in
/// the vertical blank, or, with <c>unsafeWrite</c>, on line 0 while the LCD draws, where the hardware drops the VRAM
/// write and corrupts the sprites; with <c>reset</c> it also jumps to its entry every 32 frames. The compiler never
/// emits the last two, so only such a ROM shows a tool that flags them doing so.
/// </summary>
internal static class GameBoySafetyLoopRom
{
    private const ushort Start = 0x0150;

    // ld sp,$E000, the end of the reserved stack; LCD on.
    private static readonly byte[] Prologue = [0x31, 0x00, 0xE0, 0x3E, 0x91, 0xE0, 0x40];

    private static readonly byte[] WaitVblank = [0xF0, 0x44, 0xFE, 0x90, 0x38, 0xFA]; // ldh a,(LY); cp 144; jr c,-6

    /// <summary>The LY read of the loop's frame wait: its wait for the vertical blank, first in the loop after the prologue.</summary>
    public static ushort FrameWaitPoll => (ushort)(Start + Prologue.Length);

    public static ushort FrameWaitEnd => (ushort)(FrameWaitPoll + WaitVblank.Length);

    // ROM only, entered at $0100. The loop polls LY until the vertical blank (line 144), then until
    // the picture starts again (line 0); the VRAM and OAM writes go after the first poll (safe) or
    // the second (line 0, unsafe).
    public static byte[] Build(bool unsafeWrite, bool reset)
    {
        var rom = new byte[0x8000];
        byte[] entry = [0x00, 0xC3, 0x50, 0x01];                       // nop; jp $0150
        byte[] waitPicture = [0xF0, 0x44, 0xFE, 0x90, 0x30, 0xFA];     // ldh a,(LY); cp 144; jr nc,-6
        byte[] write = [0x21, 0x00, 0x98, 0x77, 0x21, 0x00, 0xFE, 0x77]; // ld hl,$9800; ld (hl),a; ld hl,$FE00; ld (hl),a
        byte[] count = [0x21, 0x00, 0xC0, 0x7E, 0x3C, 0x77, 0xE6, 0x1F]; // ld hl,$C000; ld a,(hl); inc a; ld (hl),a; and $1F
        byte[] jump = reset ? [0xCA, 0x00, 0x01] : [0x00, 0x00, 0x00]; // jp z,$0100
        List<byte> body =
        [
            .. WaitVblank,
            .. (unsafeWrite ? [] : write),
            .. waitPicture,
            .. (unsafeWrite ? write : []),
            .. count,
            .. jump,
        ];
        body.AddRange([0x18, (byte)-(body.Count + 2)]);                // jr loop
        entry.CopyTo(rom, 0x0100);
        byte[] start = [.. Prologue, .. body];
        start.CopyTo(rom, Start);
        return rom;
    }
}
