namespace RetroSharp.MasterSystem.Tests;

/// <summary>
/// A hand-assembled 32 KiB Master System program for tooling tests. It sets up mode 4 with a blue
/// backdrop and one red tile at the top-left corner, then on every frame increments a tick byte and
/// stores the inverted player 1 port so a pressed button reads as a set bit.
/// </summary>
internal static class MinimalMasterSystemRom
{
    public const ushort TickAddress = 0xC000;
    public const ushort InputAddress = 0xC001;
    public const byte Blue = 0x30;      // CRAM %00BBGGRR
    public const byte Red = 0x03;
    public const int RightBit = 0x08;

    /// <summary>The address of the frame loop: poll the VDP status until a frame starts.</summary>
    public static readonly ushort FrameLoopAddress = Assemble(resetEveryFrame: false).FrameLoop;

    /// <summary>
    /// Builds the ROM. With <paramref name="resetEveryFrame"/>, the frame loop ends in RST 0 instead
    /// of looping, so the program restarts from the reset vector once per frame.
    /// </summary>
    public static byte[] Build(bool resetEveryFrame = false) => Assemble(resetEveryFrame).Rom;

    private static (byte[] Rom, ushort FrameLoop) Assemble(bool resetEveryFrame)
    {
        var rom = new byte[32 * 1024];
        var code = new List<byte>
        {
            0xF3,                   // DI
            0xED, 0x56,             // IM 1
            0x31, 0xF0, 0xDF,       // LD SP,$DFF0
            0xC3, 0x00, 0x01,       // JP $0100
        };
        code.CopyTo(rom, 0);
        rom[0x0038] = 0xFB;         // EI (unused maskable interrupt)
        rom[0x0039] = 0xC9;         // RET
        rom[0x0066] = 0xED;         // RETN (pause)
        rom[0x0067] = 0x45;

        var main = new List<byte>();
        void Register(int index, int value) => main.AddRange([0x3E, (byte)value, 0xD3, 0xBF, 0x3E, (byte)(0x80 | index), 0xD3, 0xBF]);
        void Address(int low, int high) => main.AddRange([0x3E, (byte)low, 0xD3, 0xBF, 0x3E, (byte)high, 0xD3, 0xBF]);
        void Data(byte value) => main.AddRange([0x3E, value, 0xD3, 0xBE]);

        Register(0, 0x04);          // mode 4
        Register(1, 0x80);          // display off while VRAM is filled
        Register(2, 0xFF);          // name table at $3800
        Register(5, 0xFF);          // sprite attribute table at $3F00
        Register(6, 0xFB);
        Register(7, 0x00);
        Register(10, 0xFF);
        Address(0x00, 0xC0);        // CRAM entry 0
        Data(Blue);
        Data(Red);
        Address(0x20, 0x40);        // VRAM $0020: tile 1, every pixel color 1
        main.AddRange([0x06, 0x08]);                // LD B,8
        main.AddRange([0x3E, 0xFF, 0xD3, 0xBE]);    // plane 0 set
        main.AddRange([0xAF, 0xD3, 0xBE, 0xD3, 0xBE, 0xD3, 0xBE]); // planes 1..3 clear
        main.AddRange([0x10, 0xF3]);                // DJNZ to the row loop
        Address(0x00, 0x78);        // VRAM $3800: top-left name table entry = tile 1
        Data(0x01);
        main.AddRange([0xAF, 0xD3, 0xBE]);
        Register(1, 0xC0);          // display on

        // wait: IN A,($BF); AND $80; JR Z,wait; INC ($C000); IN A,($DC); CPL; LD ($C001),A; JR wait
        var frameLoop = (ushort)(0x0100 + main.Count);
        main.AddRange([0xDB, 0xBF, 0xE6, 0x80, 0x28, 0xFA]);
        main.AddRange([0x21, (byte)(TickAddress & 0xFF), (byte)(TickAddress >> 8), 0x34]);
        main.AddRange([0xDB, 0xDC, 0x2F, 0x32, (byte)(InputAddress & 0xFF), (byte)(InputAddress >> 8)]);
        main.AddRange(resetEveryFrame ? [0xC7, 0x00] : [0x18, 0xEE]);   // RST 0 or JR wait
        main.CopyTo(rom, 0x0100);
        return (rom, frameLoop);
    }
}
