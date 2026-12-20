using RetroSharp.Sdk;
using RetroSharp.Z80Family.Sdk;

namespace RetroSharp.GameBoy;

// The cartridge's battery-backed RAM (Z80FamilyBatteryRam): 8 KiB at $A000-$BFFF of an MBC1 cartridge, which reads and
// writes only between a write of $0A to $0000-$1FFF and one of $00.
internal sealed partial class GameBoyRuntimeCompiler
{
    private readonly Z80FamilyBatteryRam batteryRam;

    /// <summary>
    /// The cartridge RAM of a program that calls its hardware work, which so gets a cartridge that has it, with the
    /// storages the program copies to and from it; null for any other program.
    /// </summary>
    public BatteryRamUse? BatteryRam => batteryRam.Use;

    /// <summary>Whether the program calls the cartridge RAM's hardware work, whose routines lie in bank 0.</summary>
    public bool UsesBatteryRam => batteryRam.IsUsed;

    /// <summary>The cartridge RAM's routines, when the program uses them.</summary>
    public void EmitBatteryRamRoutines() => batteryRam.EmitRoutines();
}

/// <summary>The battery-backed RAM of the cartridge a program that calls its hardware work gets.</summary>
internal static class GameBoyBatteryRam
{
    /// <summary>The header's cartridge type: MBC1 with RAM and a battery.</summary>
    internal const byte CartridgeType = 0x03;

    /// <summary>The header's RAM size: one bank of 8 KiB.</summary>
    internal const byte RamSizeCode = 0x02;

    internal static Z80FamilyBatteryRamHardware Hardware { get; } = new(
        new BatteryRamCartridge(
            "Game Boy",
            "mbc1+ram+battery",
            "The program calls the cartridge RAM's hardware work, as Save does, so the build selects a cartridge with battery-backed RAM; a program that never calls it keeps a cartridge without RAM.",
            Bytes: 0x2000),
        Register: 0x0000,
        Open: 0x0A,
        Start: 0xA000);
}
