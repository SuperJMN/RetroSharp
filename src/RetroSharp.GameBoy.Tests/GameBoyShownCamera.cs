using Xunit;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.GameBoy;

namespace RetroSharp.GameBoy.Tests;

/// <summary>
/// The camera the screen shows, including cameras past the 256-pixel background map.
/// </summary>
internal static class GameBoyShownCamera
{
    // The scroll shows the camera the last frame applied, which trails the camera the runtime holds by at most two
    // walks: a loop that walks the camera after applying it holds one walk past the camera it applied, which the next
    // frame wait shows (#1566). A walk takes at most 16 pixels, so a scroll farther away shows the wrong camera.
    private const int MaximumCameraStep = 32;

    // SCX and SCY are the shown camera's low bytes. Its high bytes are the ones that put it within a step of the
    // camera the runtime holds. A screen whose LCD is off shows no camera.
    // A frame can end between the two stores of a camera's step, which leave the held camera's high byte a carry
    // behind its low byte. A walk that reads the camera every frame passes the camera the last frame showed, `shown`,
    // whose high bytes are the ones that put the camera within a step of it (#3644). On an axis where the image holds the
    // camera's start, `image` is the camera SCX or SCY 0 shows, a multiple of 8 (#3626, #3636).
    internal static (int X, int Y) Read(GameBoyTestCpu cpu, GameBoyRomBuildResult build, string context = "", (int X, int Y)? shown = null, (int X, int Y) image = default)
    {
        Assert.True(LcdOn(cpu), $"{context}: the LCD is off, so the screen shows no camera.");
        var heldX = (short)(cpu.Wram(build.RamAddress("camera.XLow")) | cpu.Wram(build.RamAddress("camera.XHigh")) << 8);
        var heldY = (short)(cpu.Wram(build.RamAddress("camera.YLow")) | cpu.Wram(build.RamAddress("camera.YHigh")) << 8);
        var scx = cpu.IoRegister(0xFF43) + image.X;
        var scy = cpu.IoRegister(0xFF42) + image.Y;
        var stepX = (sbyte)(byte)(heldX - scx);
        var stepY = (sbyte)(byte)(heldY - scy);
        Assert.True(
            Math.Abs(stepX) <= MaximumCameraStep && Math.Abs(stepY) <= MaximumCameraStep,
            $"{context}: SCX {scx} and SCY {scy} show a camera {stepX}, {stepY} pixels from the held camera ({heldX}, {heldY}), more than a step.");
        var (nearX, nearY) = shown ?? (heldX, heldY);
        return (nearX - (sbyte)(byte)(nearX - scx), nearY - (sbyte)(byte)(nearY - scy));
    }

    internal static bool LcdOn(GameBoyTestCpu cpu) => (cpu.IoRegister(0xFF40) & 0x80) != 0;

    // The background map cells under the screen hold the world's tiles at the camera the scroll shows. The
    // world's map starts at background row `streamY` (0 by default); above it is the empty tile. In a map that
    // holds several worlds side by side, the screen shows the active one's columns, from `origin` and `width`
    // columns wide, again past either of its edges. Below a world lower than the screen is the empty tile, and beside a
    // world narrower than the screen too, the single one or the active one (#3523, #3596).
    internal static void AssertScreenShowsWorld(
        GameBoyTestCpu cpu,
        GameBoyRomBuildResult build,
        GameBoyTiledMap map,
        string context,
        int origin = 0,
        int? width = null,
        (int X, int Y)? shown = null,
        int streamY = 0,
        bool repeats = false) =>
        AssertScreenShowsColumns(
            cpu,
            build,
            (column, row) => map.WorldTileIds[row * map.Width + column],
            origin,
            width ?? map.Width,
            map.Height,
            context,
            shown,
            streamY,
            repeats);

    // The same for a map of the background image the build loads, the active one among several side by side: its
    // columns from its origin.
    internal static void AssertScreenShowsWorld(
        GameBoyTestCpu cpu,
        GameBoyRomBuildResult build,
        Portable2DGameBoyMapImage map,
        string context,
        (int X, int Y)? shown = null,
        int streamY = 0,
        bool repeats = false) =>
        AssertScreenShowsColumns(
            cpu,
            build,
            (column, row) => map.TileIds[row * map.Width + column - map.OriginTileX],
            map.OriginTileX,
            map.Width,
            map.Height,
            context,
            shown,
            streamY,
            repeats);

    // The same for the world the image's camera scrolls, by its columns: in a build that activates several worlds, all of
    // them side by side, in whose columns the packed camera's X counts.
    internal static void AssertScreenShowsWorld(
        GameBoyTestCpu cpu,
        GameBoyRomBuildResult build,
        GameBoyMapColumns columns,
        string context,
        (int X, int Y)? shown = null) =>
        AssertScreenShowsColumns(cpu, build, (column, row) => columns.Map[column][row], 0, columns.Map.Count, columns.Height, context, shown, streamY: 0, repeats: false);

    private static void AssertScreenShowsColumns(
        GameBoyTestCpu cpu,
        GameBoyRomBuildResult build,
        Func<int, int, int> tileAt,
        int origin,
        int columns,
        int rows,
        string context,
        (int X, int Y)? shown,
        int streamY,
        bool repeats) =>
        AssertScreenShowsScene(
            cpu,
            build,
            (shownColumn, shownRow) =>
            {
                var worldColumn = !repeats ? shownColumn : origin + ((shownColumn - origin) % columns + columns) % columns;
                var worldRow = shownRow - streamY;
                if (worldColumn < origin || worldColumn >= origin + columns)
                {
                    return 0;
                }

                return worldRow >= 0 && worldRow < rows ? tileAt(worldColumn, worldRow) : 0;
            },
            context,
            shown: shown);

    // The background map cells under the screen hold, at the camera the scroll shows, the tile `tileAt` gives each
    // world column and row, or the one `alternative` gives, in the screen's first `rows` rows. Returns that camera.
    internal static (int X, int Y) AssertScreenShowsScene(
        GameBoyTestCpu cpu,
        GameBoyRomBuildResult build,
        Func<int, int, int> tileAt,
        string context,
        Func<int, int, int>? alternative = null,
        (int X, int Y)? shown = null,
        int rows = 18)
    {
        var scx = cpu.IoRegister(0xFF43);
        var scy = cpu.IoRegister(0xFF42);
        var (cameraX, cameraY) = shown ?? Read(cpu, build, context);
        for (var row = 0; row < rows + (scy % 8 == 0 ? 0 : 1); row++)
        {
            for (var column = 0; column < 20 + (scx % 8 == 0 ? 0 : 1); column++)
            {
                var (worldColumn, worldRow) = ((cameraX >> 3) + column, (cameraY >> 3) + row);
                var tile = cpu.Vram((ushort)(0x9800 + (scy / 8 + row) % 32 * 32 + (scx / 8 + column) % 32));
                var expected = tileAt(worldColumn, worldRow);
                Assert.True(
                    tile == expected || (alternative is not null && tile == alternative(worldColumn, worldRow)),
                    $"{context}: the screen's cell ({column}, {row}) shows tile {tile}, not tile {expected} of ({worldColumn}, {worldRow}), with the camera at ({cameraX}, {cameraY})");
            }
        }

        return (cameraX, cameraY);
    }
}
