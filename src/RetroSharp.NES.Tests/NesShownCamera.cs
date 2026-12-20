namespace RetroSharp.NES.Tests;

/// <summary>
/// The camera the PPU scroll shows, in world pixels, also past the 512 by 480 pixels the nametables hold.
/// </summary>
internal static class NesShownCamera
{
    // The lines of the nametables stacked: the lower nametable starts at line 240.
    private const int NameTableLines = 240;
    private const int Lines = 2 * NameTableLines;

    // Its x is the ring column at the screen's left edge (NesNameTableRing); its y the line at the top of the
    // screen in the stacked nametables, as the world line nearest the game's camera y that they hold there. The name
    // tables' row 0 shows scene row imageStartRow: 0, or the start above a scene shorter than the playfield where the
    // image holds it (NesRomBuildReport.ImageStartRow, #3666).
    internal static (int X, int Y) Read(NesTestCpu cpu, NesRomBuildReport report, int imageStartRow = 0)
    {
        var held = (short)(cpu.Ram(report.RamAddress("camera.Y")) | (cpu.Ram(report.RamAddress("camera.YHigh")) << 8));
        var shown = (((cpu.PpuControl & 0x02) >> 1) * NameTableLines) + cpu.ScrollY;
        var offset = ((((shown - held) % Lines) + Lines + (Lines / 2)) % Lines) - (Lines / 2);
        return (NesNameTableRing.VisibleCameraX(cpu, NesNameTableRing.CameraX(cpu, report)), held + offset + (imageStartRow * 8));
    }
}
