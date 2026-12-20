namespace RetroSharp.NES.Tests;

using Xunit;

/// <summary>
/// The test CPU's battery-backed PRG-RAM: 8 KiB at <c>$6000-$7FFF</c> on an MMC3 image whose header sets the battery
/// bit, which <c>$A001</c> enables (bit 7) and write-protects (bit 6), and which a new CPU takes over whole, as a
/// cartridge keeps it across a power cycle.
/// </summary>
public sealed class NesTestCpuPrgRamTests
{
    // STA $6005; LDA #$80; STA $A001; LDA #$11; STA $6006; LDA #$C0; STA $A001; LDA #$22; STA $6007;
    // LDA #0; STA $A001; LDA #$33; STA $7FFF; LDA $6006: a write while it powers on, one enabled, one write-protected
    // and one disabled, then a disabled read.
    private static readonly byte[] Routine =
    [
        0xA9, 0x44, 0x8D, 0x05, 0x60,
        0xA9, 0x80, 0x8D, 0x01, 0xA0,
        0xA9, 0x11, 0x8D, 0x06, 0x60,
        0xA9, 0xC0, 0x8D, 0x01, 0xA0,
        0xA9, 0x22, 0x8D, 0x07, 0x60,
        0xA9, 0x00, 0x8D, 0x01, 0xA0,
        0xA9, 0x33, 0x8D, 0xFF, 0x7F,
        0xAD, 0x06, 0x60,
        0x60,
    ];

    [Fact]
    public void A_write_lands_only_while_a001_enables_the_ram_and_leaves_it_writable()
    {
        var cpu = new NesTestCpu(Rom(battery: true));

        var result = cpu.RunRoutine(0xE000);

        // It powers on enabled and writable, the worst case a board allows.
        Assert.Equal([(5, 0x44), (6, 0x11)], cpu.CartridgeRamWrites);
        Assert.False(cpu.PrgRamEnabled);
        // A disabled read is open bus, the address's high byte.
        Assert.Equal(0x60, result.A);
        var battery = cpu.Battery!;
        Assert.Equal(0x2000, battery.Length);
        Assert.Equal([0x44, 0x11, 0x00], battery[5..8]);
        Assert.Equal(0, battery[0x1FFF]);
    }

    [Fact]
    public void A_new_cpu_starts_with_the_battery_the_last_one_kept()
    {
        var first = new NesTestCpu(Rom(battery: true));
        first.RunRoutine(0xE000);
        var rom = Rom(battery: true);
        // LDA #$C0; STA $A001; LDA $6006; RTS
        NesMmc3TestRomBuilder.WritePrg(rom, 7, 0xE100, [0xA9, 0xC0, 0x8D, 0x01, 0xA0, 0xAD, 0x06, 0x60, 0x60]);

        var second = new NesTestCpu(rom, first.Battery);

        Assert.Equal(0x11, second.RunRoutine(0xE100).A);
        Assert.Empty(second.CartridgeRamWrites);
    }

    [Fact]
    public void An_image_without_the_battery_bit_has_no_prg_ram()
    {
        var cpu = new NesTestCpu(Rom(battery: false));

        var result = cpu.RunRoutine(0xE000);

        Assert.False(cpu.HasPrgRam);
        Assert.Null(cpu.Battery);
        Assert.Empty(cpu.CartridgeRamWrites);
        Assert.Equal(0, result.A);
    }

    [Fact]
    public void A_nes2_volatile_prg_ram_image_maps_8kib_without_battery_and_supports_ram_helpers()
    {
        var rom = Rom(battery: false);
        rom[7] = 0x08;
        rom[10] = 0x07;
        var cpu = new NesTestCpu(rom);
        cpu.FillRamAtPowerOn(0xCC);
        Assert.Equal(0xCC, cpu.Ram(0x6005));
        cpu.TracedRamBytes.Add(0x6006);

        var result = cpu.RunRoutine(0xE000);

        Assert.True(cpu.HasPrgRam);
        Assert.Null(cpu.Battery);
        Assert.Equal([(5, 0x44), (6, 0x11)], cpu.CartridgeRamWrites);
        Assert.Equal(0x44, cpu.Ram(0x6005));
        Assert.Equal(0x11, cpu.Ram(0x6006));
        Assert.Equal(0xCC, cpu.Ram(0x7FFF));
        Assert.Equal(0x60, result.A);
        Assert.Equal((ushort)0x6006, Assert.Single(cpu.RamByteWrites).Address);
        Assert.Throws<ArgumentException>(() => new NesTestCpu(rom, new byte[0x2000]));
    }

    private static byte[] Rom(bool battery)
    {
        var rom = NesMmc3TestRomBuilder.Create();
        rom[6] = (byte)(0x48 | (battery ? 0x02 : 0));
        NesMmc3TestRomBuilder.WritePrg(rom, 7, 0xE000, Routine);
        return rom;
    }
}
