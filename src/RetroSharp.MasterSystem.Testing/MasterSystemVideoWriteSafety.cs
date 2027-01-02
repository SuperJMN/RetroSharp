namespace RetroSharp.MasterSystem.Testing;

using Zafiro.MasterSystem.Debug.Core;

/// <summary>
/// When a write to the VDP of a Master System or Game Gear is safe: a VRAM, CRAM or VDP register
/// write is safe while the display is off or outside the 192 active lines. While the VDP draws the
/// picture it leaves the CPU few access slots, so a VRAM write there may be lost or corrupt the
/// picture, and a color or a scroll register changed there makes it flicker or tear. The tests of
/// the Master System games and the frame budget's benchmarks judge VDP writes by this one rule. A
/// register 1 write that turns the display off is safe on any line: it blanks the picture for a
/// transition, such as an activation, which the player does not see as a fault. The interrupt handler may write
/// registers 8 and 10 on any line, as a screen shown in bands has it do.
/// </summary>
public static class MasterSystemVideoWriteSafety
{
    /// <summary>The phase of a write on an active line with the display on: the unsafe one.</summary>
    public const string Active = "active";

    /// <summary>The phase of a write outside the active lines with the display on.</summary>
    public const string VBlank = "vblank";

    /// <summary>The phase of a write while the display is off, on any line.</summary>
    public const string DisplayOff = "display-off";

    /// <summary>
    /// The phase of a write on <paramref name="scanline"/>, in the emulator's numbering
    /// (<see cref="MasterSystemTestMachine.IsActiveDisplayLine"/>), with the display on or off.
    /// </summary>
    public static string Phase(int scanline, bool displayOn) =>
        !displayOn ? DisplayOff : MasterSystemTestMachine.IsActiveDisplayLine(scanline) ? Active : VBlank;

    /// <summary>Whether a write on <paramref name="scanline"/>, with the display on or off, is safe.</summary>
    public static bool IsSafe(int scanline, bool displayOn) => Phase(scanline, displayOn) != Active;

    /// <summary>
    /// Whether <paramref name="write"/>, with the display on or off before it, is safe: by its line, as one that turns the
    /// display off, or as one of the interrupt's splits of the screen.
    /// </summary>
    public static bool IsSafe(BusAccess write, bool displayOn) =>
        !DisplayAfter(write, displayOn: true) || SplitsScreen(write) || IsSafe(write.Scanline, displayOn);

    // The VDP takes register 8 at the start of each line and register 10 never shows, so the line interrupt may write both
    // during the picture. From anywhere else they tear it as any other write does.
    private static bool SplitsScreen(BusAccess write) =>
        write is { Space: "vdp", Address: 8 or 10, PC: >= 0x0038 and < 0x0066 };

    /// <summary>The display as a register 1 <paramref name="write"/> leaves it, or <paramref name="displayOn"/> after any other write.</summary>
    public static bool DisplayAfter(BusAccess write, bool displayOn) =>
        write.Space == "vdp" && write.Address == 1 ? (write.Value & DisplayEnableBit) != 0 : displayOn;

    /// <summary>
    /// <paramref name="writes"/> in the order the CPU made them, each with the display as the writes before it left it,
    /// from <paramref name="displayOn"/>: a write after one that turned the display off is safe on any line.
    /// </summary>
    public static IEnumerable<(BusAccess Write, bool DisplayOn)> InOrder(IEnumerable<BusAccess> writes, bool displayOn)
    {
        foreach (var write in writes.OrderBy(write => write.Cycle))
        {
            yield return (write, displayOn);
            displayOn = DisplayAfter(write, displayOn);
        }
    }

    private const int DisplayEnableBit = 0x40;
}
