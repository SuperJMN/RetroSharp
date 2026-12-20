namespace RetroSharp.NES.Tests;

using Xunit;

/// <summary>
/// A hand-built MMC3 program whose IRQ handler moves the scroll mid-frame, as a HUD at the bottom of the screen does.
/// The lines where the split shows were measured on the reference emulator behind the nes_debug MCP server (AprNes)
/// with the same program: the test machine must put the split where the console does.
/// </summary>
public sealed class NesTestCpuMmc3IrqTests
{
    private const ushort IrqCount = 0x0010;
    private const int WarmFrames = 6;

    public enum NmiWork
    {
        Reload,
        ReloadThenPalette,
        PaletteThenReload,
    }

    public enum Split
    {
        // Two $2006 writes: the lines below draw name table $2800.
        NameTable,
        // One $2005 write: the lines below scroll 12 pixels, a coarse and a fine part.
        ScrollX,
    }

    [Theory]
    [InlineData(200, NmiWork.Reload, Split.NameTable, 200)]
    [InlineData(100, NmiWork.Reload, Split.NameTable, 100)]
    [InlineData(200, NmiWork.ReloadThenPalette, Split.NameTable, 200)]
    [InlineData(200, NmiWork.PaletteThenReload, Split.NameTable, 201)]
    [InlineData(200, NmiWork.Reload, Split.ScrollX, 200)]
    public void Irq_split_draws_the_lines_below_it_from_its_scroll(int latch, NmiWork nmi, Split split, int firstSplitLine)
    {
        var cpu = new NesTestCpu(SplitRom(latch, nmi, split));
        cpu.RunFrames(WarmFrames);
        cpu.RunUntilScanline(240);
        var irqsBefore = cpu.Ram(IrqCount);
        cpu.RunFrames(WarmFrames + 1);
        cpu.RunUntilScanline(240);

        Assert.True(
            cpu.PpuWrites.Any(write => write.Register is 0x2005 or 0x2006 && write.RenderingEnabled && cpu.PpuTiming(write.Cycle, true).Phase == "visible"),
            "The handler no longer writes the scroll while the PPU renders: the test does not exercise a split.");
        // The handler's writes land on the line before the split: the console changes the rest of that line, the
        // helper draws it whole with the scroll in force at its start.
        var below = split == Split.NameTable ? "name table $2800" : "scroll 12";
        Assert.Equal(
            Enumerable.Range(0, 240).Select(line => line < firstSplitLine ? "scroll 0" : below),
            Enumerable.Range(0, 240).Select(line => RowSource(cpu, line)));
        Assert.Equal(1, cpu.Ram(IrqCount) - irqsBefore);
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
    }

    // With interrupts disabled the handler never runs, and the picture keeps its scroll.
    [Fact]
    public void No_irq_is_taken_while_interrupts_are_disabled()
    {
        var cpu = new NesTestCpu(SplitRom(200, NmiWork.Reload, Split.NameTable, enableInterrupts: false));
        cpu.RunFrames(WarmFrames);
        cpu.RunUntilScanline(240);

        Assert.Equal(0, cpu.Ram(IrqCount));
        Assert.All(Enumerable.Range(0, 240), line => Assert.Equal("scroll 0", RowSource(cpu, line)));
    }

    // With rendering off the PPU fetches nothing, so A12 never rises and the counter never reaches 0.
    [Fact]
    public void No_irq_is_taken_while_rendering_is_off()
    {
        var cpu = new NesTestCpu(SplitRom(200, NmiWork.Reload, Split.NameTable, rendering: false));
        cpu.RunFrames(WarmFrames);
        cpu.RunUntilScanline(240);

        Assert.Equal(0, cpu.Ram(IrqCount));
    }

    // Only scroll writes from the IRQ handler are a split: its VRAM and OAM writes, and the main program's PPUCTRL
    // writes while the picture is drawn, stay unsafe.
    [Fact]
    public void Writes_while_rendering_other_than_the_handlers_scroll_stay_unsafe()
    {
        var cpu = new NesTestCpu(SplitRom(200, NmiWork.Reload, Split.NameTable, lateWrites: true));
        cpu.RunFrames(WarmFrames);
        cpu.RunUntilScanline(240);

        Assert.Equal([0x2000, 0x2004, 0x2007], cpu.PpuWrites.Where(cpu.IsUnsafe).Select(write => (int)write.Register).Distinct().Order());
        Assert.Contains(cpu.OamWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.PpuWrites, write => write.Register == 0x2000 && write.InIrqHandler);
    }

    // The second $2006 write copies the PPU's t register to its address: a PPUCTRL write between the two $2006
    // writes picks the name table, so the byte lands in $2400, as on the console.
    [Fact]
    public void A_ppuctrl_write_between_the_two_address_writes_picks_the_name_table_the_data_lands_in()
    {
        var rom = NesMmc3TestRomBuilder.Create();
        rom[6] |= 0x01; // vertical mirroring: $2400 apart from $2000
        NesMmc3TestRomBuilder.WritePrg(
            rom,
            7,
            0xE000,
            [
                0x78,                                     // SEI
                0xA9, 0x20, 0x8D, 0x06, 0x20,             // $2006 = $20
                0xA9, 0x01, 0x8D, 0x00, 0x20,             // $2000 = 1: name table $2400
                0xA9, 0x00, 0x8D, 0x06, 0x20,             // $2006 = $00
                0xA9, 0x5A, 0x8D, 0x07, 0x20,             // $2007 = $5A
                0x4C, 0x15, 0xE0,                         // JMP *
            ]);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(1);

        Assert.Equal((0x5A, 0x00), ((int)cpu.PpuVram(0x2400), (int)cpu.PpuVram(0x2000)));
    }

    // Name table $2000 alternates columns of colour $16 and $2A; $2800 is all $30.
    private static string RowSource(NesTestCpu cpu, int line)
    {
        var colors = Enumerable.Range(0, 256).Select(x => cpu.BackgroundColor(x, line)).ToArray();
        bool Columns(int scroll) => colors.Select((color, x) => color == ((x + scroll) / 8 % 2 == 0 ? 0x16u : 0x2Au)).All(same => same);
        return colors.All(color => color == 0x30) ? "name table $2800"
            : Columns(0) ? "scroll 0"
            : Columns(12) ? "scroll 12"
            : $"line {line}: {string.Join(", ", colors.Distinct().Select(color => $"${color:X2}"))}";
    }

    /// <summary>
    /// Name table $2000 holds tiles 1 and 2 in alternate columns (colours $16 and $2A), $2800 tile 3 (colour $30). The
    /// NMI scrolls to $2000 and reloads the IRQ counter; the IRQ handler acknowledges, moves the scroll and counts itself.
    /// With <paramref name="lateWrites"/> the handler also writes VRAM and OAM, and the main program PPUCTRL.
    /// </summary>
    private static byte[] SplitRom(int latch, NmiWork nmi, Split split, bool enableInterrupts = true, bool lateWrites = false, bool rendering = true)
    {
        var rom = NesMmc3TestRomBuilder.Create();
        var chr = 16 + (NesMmc3TestRomBuilder.DefaultPrgBankCount * 0x2000);
        rom.AsSpan(chr + 0x1010, 8).Fill(0xFF);  // tile 1, low plane: colour 1
        rom.AsSpan(chr + 0x1028, 8).Fill(0xFF);  // tile 2, high plane: colour 2
        rom.AsSpan(chr + 0x1030, 16).Fill(0xFF); // tile 3, both planes: colour 3

        byte[] waitVblank = [0x2C, 0x02, 0x20, 0x10, 0xFB]; // BIT $2002; BPL
        byte[] reset =
        [
            0x78,                                     // SEI
            0xA2, 0xFF, 0x9A,                         // LDX #$FF; TXS
            0xA9, 0x40, 0x8D, 0x17, 0x40,             // $4017 = $40: no APU frame IRQ
            0xA9, 0x00, 0x8D, 0x01, 0x20, 0x8D, 0x00, 0x20,
            .. waitVblank, .. waitVblank,
            0xA9, 0x01, 0x8D, 0x00, 0xA0,             // $A000 = 1: horizontal mirroring
            .. ChrBanks(),
            0xA9, 0x3F, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20, 0xA2, 0x00,
            0xBD, 0x00, 0xE2, 0x8D, 0x07, 0x20, 0xE8, 0xE0, 0x10, 0xD0, 0xF5, // 16 palette bytes from $E200
            0xA9, 0x20, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20, // $2000: tiles 1 and 2 by turns
            0xA9, 0x01, 0xA0, 0x04, 0xA2, 0x00, 0x8D, 0x07, 0x20, 0x49, 0x03, 0xE8, 0xD0, 0xF8, 0x88, 0xD0, 0xF3,
            0xA9, 0x28, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20, // $2800: tile 3
            0xA9, 0x03, 0xA0, 0x04, 0xA2, 0x00, 0x8D, 0x07, 0x20, 0xE8, 0xD0, 0xFA, 0x88, 0xD0, 0xF5,
            0xA9, (byte)latch, 0x8D, 0x00, 0xC0,      // latch
            0x8D, 0x01, 0xC0, 0x8D, 0x01, 0xE0,       // reload, enable
            .. enableInterrupts ? [0x58] : Array.Empty<byte>(), // CLI
            .. waitVblank,
            0xA9, 0x00, 0x8D, 0x05, 0x20, 0x8D, 0x05, 0x20,
            0xA9, 0x90, 0x8D, 0x00, 0x20,             // NMI on, background at $1000, 8x8 sprites at $0000
            0xA9, rendering ? (byte)0x0A : (byte)0x00, 0x8D, 0x01, 0x20, // background on, or rendering off
        ];
        var loop = (ushort)(0xE000 + reset.Length);
        byte[] reload = [0x8D, 0x01, 0xC0, 0x8D, 0x01, 0xE0];
        byte[] palette = [0xA9, 0x3F, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20, 0xA9, 0x0F, 0x8D, 0x07, 0x20];
        byte[] nmiWork = nmi switch
        {
            NmiWork.Reload => reload,
            NmiWork.ReloadThenPalette => [.. reload, .. palette],
            _ => [.. palette, .. reload],
        };
        byte[] move = split == Split.NameTable
            ? [0xA9, 0x28, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20] // v = $2800
            : [0x2C, 0x02, 0x20, 0xA9, 0x0C, 0x8D, 0x05, 0x20];            // BIT $2002; X = 12
        byte[] handlerVideo = lateWrites ? [0xA9, 0x00, 0x8D, 0x07, 0x20, 0x8D, 0x04, 0x20] : [];
        byte[] mainControl = lateWrites ? [0xA9, 0x90, 0x8D, 0x00, 0x20] : []; // PPUCTRL = $90, again and again

        NesMmc3TestRomBuilder.WritePrg(rom, 7, 0xE000, [.. reset, .. mainControl, 0x4C, (byte)loop, (byte)(loop >> 8)]);
        NesMmc3TestRomBuilder.WritePrg(
            rom,
            7,
            0xE100,
            [
                0x48, 0x2C, 0x02, 0x20,               // PHA; BIT $2002
                .. nmiWork,
                0xA9, 0x00, 0x8D, 0x05, 0x20, 0x8D, 0x05, 0x20,
                0xA9, 0x90, 0x8D, 0x00, 0x20,
                0x68, 0x40,                           // PLA; RTI
            ]);
        NesMmc3TestRomBuilder.WritePrg(
            rom,
            7,
            0xE180,
            [
                0x48, 0x8D, 0x00, 0xE0,               // PHA; acknowledge
                .. move,
                .. handlerVideo,
                0xE6, 0x10,                           // INC $10
                0x68, 0x40,                           // PLA; RTI
            ]);
        NesMmc3TestRomBuilder.WritePrg(rom, 7, 0xE200, [0x0F, 0x16, 0x2A, 0x30, 0x0F, 0x16, 0x2A, 0x30, 0x0F, 0x16, 0x2A, 0x30, 0x0F, 0x16, 0x2A, 0x30]);
        NesMmc3TestRomBuilder.WriteVector(rom, 0xFFFA, 0xE100);
        NesMmc3TestRomBuilder.WriteVector(rom, 0xFFFC, 0xE000);
        NesMmc3TestRomBuilder.WriteVector(rom, 0xFFFE, 0xE180);
        return rom;
    }

    // The console's MMC3 powers on with its CHR registers unset: map the 8 KiB of CHR in order.
    private static IEnumerable<byte> ChrBanks() =>
        new byte[] { 0, 2, 4, 5, 6, 7 }.SelectMany((bank, register) =>
            new byte[] { 0xA9, (byte)register, 0x8D, 0x00, 0x80, 0xA9, bank, 0x8D, 0x01, 0x80 });
}
