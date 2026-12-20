namespace RetroSharp.GameBoy.Tests;

using Xunit;

/// <summary>
/// The cartridge RAM of <see cref="GameBoyTestCpu"/>, as an MBC1 has it: it reads and writes only while open, only on a
/// cartridge whose header declares it, and only one with a battery keeps it for the machine that powers on next.
/// </summary>
public sealed class GameBoyTestCpuCartridgeRamTests
{
    private const ushort Closed = 0xC000;
    private const ushort Open = 0xC001;
    private const ushort AfterClose = 0xC002;
    private const ushort Done = 0xC003;

    // Writes $11 to $A000 with the RAM closed and $22 to $A001 with it open, and reads $A000 closed, $A001 open and
    // $A001 closed again.
    private static byte[] Rom(byte cartridgeType, byte ramSize)
    {
        var rom = new byte[0x8000];
        rom[0x0147] = cartridgeType;
        rom[0x0149] = ramSize;
        byte[] program =
        [
            0x3E, 0x11, 0xEA, 0x00, 0xA0,       // LD A,$11; LD ($A000),A
            0xFA, 0x00, 0xA0, 0xEA, 0x00, 0xC0, // LD A,($A000); LD (Closed),A
            0x3E, 0x0A, 0xEA, 0x00, 0x00,       // LD A,$0A; LD ($0000),A
            0x3E, 0x22, 0xEA, 0x01, 0xA0,       // LD A,$22; LD ($A001),A
            0xFA, 0x01, 0xA0, 0xEA, 0x01, 0xC0, // LD A,($A001); LD (Open),A
            0xAF, 0xEA, 0x00, 0x00,             // XOR A; LD ($0000),A
            0xFA, 0x01, 0xA0, 0xEA, 0x02, 0xC0, // LD A,($A001); LD (AfterClose),A
            0x3E, 0x01, 0xEA, 0x03, 0xC0,       // LD A,1; LD (Done),A
        ];
        program.CopyTo(rom, 0x0100);
        return rom;
    }

    [Fact]
    public void Cartridge_ram_reads_and_writes_only_while_it_is_open()
    {
        var cpu = new GameBoyTestCpu(Rom(cartridgeType: 0x03, ramSize: 0x02));

        cpu.RunUntilWramEquals(Done, 1, maxInstructions: 40);

        Assert.Equal((0xFF, 0x22, 0xFF), (cpu.Wram(Closed), cpu.Wram(Open), cpu.Wram(AfterClose)));
        Assert.Equal([(1, 0x22)], cpu.CartridgeRamWrites);
        Assert.False(cpu.CartridgeRamOpen);
    }

    [Fact]
    public void A_battery_hands_the_ram_to_the_machine_that_powers_on_next()
    {
        var rom = Rom(cartridgeType: 0x03, ramSize: 0x02);
        var first = new GameBoyTestCpu(rom);
        first.RunUntilWramEquals(Done, 1, maxInstructions: 40);
        var battery = first.Battery;
        Assert.NotNull(battery);
        Assert.Equal((0x00, 0x22), (battery[0], battery[1]));

        // The next machine starts with what the battery kept, which a program that no longer writes $A001 reads back.
        battery[1] = 0x33;
        rom.AsSpan(0x0110, 5).Clear(); // NOPs over LD A,$22; LD ($A001),A
        var second = new GameBoyTestCpu(rom, battery);
        second.RunUntilWramEquals(Done, 1, maxInstructions: 40);

        Assert.Equal(0x33, second.Wram(Open));
    }

    [Theory]
    [InlineData(0x00, 0x00)] // ROM only
    [InlineData(0x01, 0x00)] // MBC1
    public void A_cartridge_without_ram_reads_open_bus_and_keeps_nothing(byte cartridgeType, byte ramSize)
    {
        var cpu = new GameBoyTestCpu(Rom(cartridgeType, ramSize));

        cpu.RunUntilWramEquals(Done, 1, maxInstructions: 40);

        Assert.Equal((0xFF, 0xFF, 0xFF), (cpu.Wram(Closed), cpu.Wram(Open), cpu.Wram(AfterClose)));
        Assert.Empty(cpu.CartridgeRamWrites);
        Assert.Null(cpu.Battery);
    }
}
