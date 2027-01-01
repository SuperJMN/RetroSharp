namespace RetroSharp.Sdk.Portable2D.MegaDrive;

internal sealed partial class MegaDriveAudio
{
    private const int PageSize = 1 + VgmFrameStream.DacFrameSize;
    private const string Driver = "dac_driver";
    private bool HasDac => Streams.Any(HasSamples);
    private static bool HasSamples(PsgAsset asset) => asset.SourceStream.DacFrames.Count > 0;
    private static string DacLabel(PsgAsset asset) => $"audio_{asset.Symbol}_dac";

    // The 68000 owns the bus during the FM update. It leaves port 0 on
    // register $2A and hands the Z80 alternating pages at $0100 and $0300.
    // A block spans more than 256 bytes. Its first byte holds the low
    // byte of the sample count. Leave time for bus holds between updates.
    private static readonly byte[] Player =
    [
        0xF3,                 // DI
        0x3A, 0xFF, 0x00,     // wait: LD A,($00FF)
        0xB7,                 // OR A
        0x28, 0xFA,           // JR Z,wait
        0x67,                 // LD H,A
        0x2E, 0x00,           // LD L,0
        0xAF,                 // XOR A
        0x32, 0xFF, 0x00,     // LD ($00FF),A
        0x5E,                 // LD E,(HL)
        0x16, 0x01,           // LD D,1
        0x23,                 // INC HL
        0x7E,                 // play: LD A,(HL)
        0x32, 0x01, 0x40,     // LD ($4001),A
        0x23,                 // INC HL
        0x06, 12,             // LD B,12
        0x10, 0xFE,           // DJNZ $
        0x1B,                 // DEC DE
        0x7A,                 // LD A,D
        0xB3,                 // OR E
        0x00,                 // NOP (212 cycles per sample including the jump)
        0xC2, 0x12, 0x00,     // JP NZ,play
        0xC3, 0x01, 0x00,     // JP wait
    ];

    private void EmitDacData()
    {
        Label(Driver);
        rom.Data(Player);
        rom.AlignWord();
        // Keep the frame tables aligned. Identical sample pages across
        // tracks, including silence, share one copy in the cartridge.
        var pages = new Dictionary<string, (string Label, byte[] Data)>();
        var pageBytes = new byte[PageSize];
        foreach (var asset in Streams.Where(HasSamples))
        {
            var stream = asset.SourceStream;
            var loopPage = rom.NewLabel("dac_loop");
            Label(DacLabel(asset));
            for (int i = 0; i < stream.DurationFrames; i++)
            {
                if (i == Math.Min(stream.LoopFrame, stream.DurationFrames - 1)) Label(loopPage);
                pageBytes[0] = (byte)(VgmFrameStream.DacFrameLength(i) - 256);
                pageBytes.AsSpan(1).Fill(128);
                if (stream.DacFrames.TryGetValue(i, out var samples)) samples.CopyTo(pageBytes, 1);
                var key = Convert.ToBase64String(pageBytes);
                if (!pages.TryGetValue(key, out var page))
                    pages[key] = page = (rom.NewLabel("dac_pcm"), [.. pageBytes]);
                rom.Address(page.Label);
            }
            rom.Instruction(0, 0); // End marker followed by the loop table address.
            rom.Address(loopPage);
        }
        foreach (var page in pages.Values)
        {
            Label(page.Label);
            rom.Data(page.Data);
        }
    }

    private void InstallDacDriver()
    {
        rom.Reference(0x41F9, Driver);
        rom.Instruction(0x43F9, 0xA0); rom.Word(0);
        CopyToSoundRam(Player.Length, 1);
        rom.Instruction(0x13FC, 1); rom.Instruction(0xA0, 0x00FE);
    }

    private void RequestSoundBus()
    {
        rom.Instruction(0x33FC, 0x100); rom.Instruction(0xA1, 0x1100);
        var pending = rom.Here();
        rom.Instruction(0x0839, 0); rom.Instruction(0xA1, 0x1100);
        rom.Branch(0x6600, pending);
    }

    private void CopyToSoundRam(int count, int unroll)
    {
        rom.Instruction(0x303C, count / unroll - 1);
        var copy = rom.Here();
        for (int i = 0; i < unroll; i++) rom.Word(0x12D8); // MOVE.B (A0)+,(A1)+
        rom.Dbcc(0x51C8, copy);
        for (int i = 0; i < count % unroll; i++) rom.Word(0x12D8);
    }

    private void StopDac()
    {
        RequestSoundBus();
        // Discard the pending page and any partial hit before another song.
        rom.Instruction(0x13FC, 0); rom.Instruction(0xA0, 0x00FF);
        rom.Instruction(0x33FC, 0); rom.Instruction(0xA1, 0x1200);
        rom.Word(0x4E71);
        rom.Instruction(0x33FC, 0x100); rom.Instruction(0xA1, 0x1200);
        FmBase();
        WaitReady();
        rom.Instruction(0x12BC, 0x2A);
        rom.Instruction(0x137C, 128); rom.Word(1);
        WaitReady();
        rom.Instruction(0x12BC, 0x2B);
        rom.Instruction(0x137C, 0); rom.Word(1);
    }

    private void PlayDacFrame()
    {
        rom.Instruction(0x4AB8, dac); // TST.L dac
        var done = rom.Branch(0x6700);
        rom.Instruction(0x2078, dac);
        rom.Word(0x2018); // MOVE.L (A0)+,D0
        var page = rom.Branch(0x6600);
        rom.Word(0x2050); // MOVEA.L (A0),A0
        rom.Word(0x2018);
        Label(page);
        rom.Instruction(0x21C8, dac);
        rom.Word(0x2040); // MOVEA.L D0,A0
        // The Z80 may still be reading the last page when we take the bus.
        rom.Instruction(0x1239, 0xA0); rom.Word(0x00FE); // MOVE.B $A000FE,D1
        rom.Instruction(0x0A01, 2); // EORI.B #2,D1 swaps page 1 and 3
        rom.Instruction(0x13C1, 0xA0); rom.Word(0x00FE);
        rom.Instruction(0x43F9, 0xA0); rom.Word(0x0100);
        rom.Instruction(0x0C01, 1);
        var first = rom.Branch(0x6700);
        rom.Instruction(0x43F9, 0xA0); rom.Word(0x0300);
        Label(first);
        CopyToSoundRam(PageSize, 8);
        FmBase();
        WaitReady();
        rom.Instruction(0x12BC, 0x2A);
        rom.Instruction(0x13C1, 0xA0); rom.Word(0x00FF); // publish page
        rom.Instruction(0x33FC, 0); rom.Instruction(0xA1, 0x1100); // release BUSREQ
        Label(done);
    }
}
