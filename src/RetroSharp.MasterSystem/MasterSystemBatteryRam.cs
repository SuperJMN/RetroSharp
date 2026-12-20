namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk;
using RetroSharp.Z80Family.Sdk;

/// <summary>
/// The Sega mapper's cartridge RAM, where a program that saves keeps its bytes (Z80FamilyBatteryRam): its first 8 KiB, at
/// $8000-$9FFF while the mapper's control register ($FFFC) holds bit 3, which maps the RAM over slot 2 and so hides the
/// ROM bank there. Writing 0 to the register maps that bank back, as $FFFF (mirrored at $DFFF) selected it: the RAM's
/// routines never write $FFFF. A program that saves gets the Sega mapper whatever its size; the header has no field for
/// the RAM, which the mapper's register is enough to reach.
/// </summary>
internal static class MasterSystemBatteryRam
{
    internal const int Bytes = 0x2000;

    internal static Z80FamilyBatteryRamHardware Hardware(MasterSystemProfile profile) => new(
        new BatteryRamCartridge(
            profile.DisplayName,
            "sega-mapper+ram",
            "The program calls the cartridge RAM's hardware work, as Save does, so the build selects the Sega mapper with its cartridge RAM, whatever the program's size; a program that never calls it keeps the cartridge its size selects.",
            Bytes),
        Register: MasterSystemSegaMapperBanking.ControlRegister,
        Open: 0x08,
        Start: MasterSystemSegaMapperBanking.WindowAddress);
}
