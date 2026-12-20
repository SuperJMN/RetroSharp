namespace RetroSharp.TestSupport;

/// <summary>
/// A hand-assembled Master System ROM that waits for every frame as the runtime does, by clearing the runtime's
/// <c>FramePending</c> flag, at <c>framePending</c>, and halting until the frame interrupt sets it, and writes the VDP once a frame: in the vertical blank, or on line 64 of the
/// picture, where the VDP may drop a VRAM write and a color or scroll change tears the picture; with <c>reset</c> it also
/// jumps to its reset vector every 32 frames. The compiler never emits the writes on line 64 with the display on, nor the
/// jump, so only such a ROM shows a tool that flags them doing so. It runs on the Game Gear alike.
/// </summary>
internal static class MasterSystemSafetyLoopRom
{
    /// <summary>What the loop writes after each frame's interrupt, and when.</summary>
    public enum Writes
    {
        /// <summary>VRAM $3800, color 0 and register 8 (the X scroll) in the vertical blank: all safe.</summary>
        VerticalBlank,

        /// <summary>VRAM $3800 on line 64.</summary>
        VramOnLine64,

        /// <summary>Color 0 and register 8 on line 64.</summary>
        RegistersOnLine64,

        /// <summary>
        /// On every other frame, the display turned off in the vertical blank, VRAM $3800, color 0 and register 8 written on
        /// line 64, and the display turned back on in the next vertical blank, which takes two frames: all safe.
        /// </summary>
        OnLine64WithTheDisplayOff,
    }

    // The interrupt comes as line 193 starts: line 64 of the next picture is 133 lines later, and the vertical blank 150
    // lines after that. The delays count cycles because the emulator's V counter port reads 14 lines behind the lines it
    // draws.
    public static byte[] Build(Writes writes, bool reset, ushort framePending)
    {
        var rom = new byte[0x8000];
        byte low = (byte)framePending, high = (byte)(framePending >> 8);
        Put(rom, 0x0000, 0xF3, 0xED, 0x56, 0x31, 0xF0, 0xDF, 0xC3, 0x00, 0x01); // di; im 1; ld sp,$DFF0; jp $0100
        Put(rom, 0x0038, 0xF5, 0xDB, 0xBF, 0x3E, 0x01, 0x32, low, high, 0xF1, 0xFB, 0xED, 0x4D); // ack; FramePending = 1; reti
        byte[] jump = reset ? [0xCA, 0x00, 0x00] : [0x00, 0x00, 0x00]; // jp z,$0000
        byte[] vram = [0x3E, 0x00, 0xD3, 0xBF, 0x3E, 0x78, 0xD3, 0xBF, 0xAF, 0xD3, 0xBE]; // VRAM $3800 = 0
        byte[] color = [0x3E, 0x00, 0xD3, 0xBF, 0x3E, 0xC0, 0xD3, 0xBF, 0xAF, 0xD3, 0xBE]; // CRAM $00 = 0
        byte[] scroll = [0x3E, 0x00, 0xD3, 0xBF, 0x3E, 0x88, 0xD3, 0xBF];             // register 8 (X scroll) = 0
        byte[] displayOff = [0x3E, 0xA0, 0xD3, 0xBF, 0x3E, 0x81, 0xD3, 0xBF];         // register 1 = $A0
        byte[] displayOn = [0x3E, 0xE0, 0xD3, 0xBF, 0x3E, 0x81, 0xD3, 0xBF];          // register 1 = $E0
        var line64 = Delay(133);
        byte[] frame = writes switch
        {
            Writes.VramOnLine64 => [.. line64, .. vram],
            Writes.RegistersOnLine64 => [.. line64, .. color, .. scroll],
            Writes.OnLine64WithTheDisplayOff => EveryOtherFrame([.. displayOff, .. line64, .. vram, .. color, .. scroll, .. Delay(150), .. displayOn]),
            _ => [.. vram, .. color, .. scroll],
        };
        List<byte> body =
        [
            0xAF, 0x32, low, high,                                      // xor a; ld (FramePending),a
            0x76,                                                       // halt
            .. frame,
            0x21, 0x00, 0xC1, 0x34, 0x7E, 0xE6, 0x1F,                   // ld hl,$C100; inc (hl); ld a,(hl); and $1F
            .. jump,
        ];
        body.AddRange([0x18, (byte)-(body.Count + 2)]);                // jr loop
        // VDP register 1: display and frame interrupt on; then interrupts on.
        PutBytes(rom, 0x0100, [0x3E, 0xE0, 0xD3, 0xBF, 0x3E, 0x81, 0xD3, 0xBF, 0xFB, .. body]);
        return rom;
    }

    // The code on odd frames only: ld a,($C100); and 1; jr z,past it. The other frames leave the display on.
    private static byte[] EveryOtherFrame(byte[] code) => [0x3A, 0x00, 0xC1, 0xE6, 0x01, 0x28, (byte)code.Length, .. code];

    // About as many 228-T-state lines: ld bc,n; loop: dec bc; ld a,b; or c; jr nz,loop (26 T-states).
    private static byte[] Delay(int lines)
    {
        var count = lines * 228 / 26;
        return [0x01, (byte)count, (byte)(count >> 8), 0x0B, 0x78, 0xB1, 0x20, 0xFB];
    }

    private static void Put(byte[] rom, int offset, params int[] bytes)
    {
        for (var index = 0; index < bytes.Length; index++)
        {
            rom[offset + index] = (byte)bytes[index];
        }
    }

    private static void PutBytes(byte[] rom, int offset, byte[] bytes) => bytes.CopyTo(rom, offset);
}
