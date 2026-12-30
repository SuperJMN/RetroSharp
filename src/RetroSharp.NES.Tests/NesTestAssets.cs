namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;

internal static class NesTestAssets
{
    internal static SdkLibraryRegistry Portable2DRegistry => Portable2DTestLibrary.Registry;

    internal static void WritePngFromIndexedFrameFixture(string directory, string fileName, string contents)
    {
        using var document = JsonDocument.Parse(contents);
        var frames = document.RootElement.GetProperty("platforms").GetProperty("nes").GetProperty("frames")
            .EnumerateArray()
            .Select(frame => frame.EnumerateArray().Select(row => row.GetString()!).ToArray())
            .ToArray();
        var width = frames[0][0].Length;
        var height = frames[0].Length;
        (byte R, byte G, byte B, byte A)[] palette =
        [
            (0, 0, 0, 0), (255, 255, 255, 255), (117, 117, 117, 255), (0, 0, 0, 255),
        ];
        WriteSpritePngFile(directory, fileName, width, height, palette, frames);
    }

    // No color, white, light gray and black.
    internal static (byte R, byte G, byte B, byte A)[] Tones { get; } =
        [(0x00, 0x00, 0x00, 0x00), (0xFF, 0xFF, 0xFF, 0xFF), (0xB8, 0xB8, 0xB8, 0xFF), (0x00, 0x00, 0x00, 0xFF)];

    /// <summary>A directory with a sprite's art (see <see cref="TestSprite"/>).</summary>
    internal static string WriteSprite(
        string fileName,
        IReadOnlyList<(byte R, byte G, byte B, byte A)> palette,
        string[][] frames,
        (int X, int Y, int Width, int Height)? box = null)
    {
        var directory = Directory.CreateTempSubdirectory("RetroSharp.NES.Tests-").FullName;
        TestSprite.Write(Path.Combine(directory, fileName), palette, frames, box);
        return directory;
    }

    internal static string WriteSpritePng(string fileName, int frameWidth, int frameHeight, params string[][] frames)
    {
        return WriteSpritePng(fileName, frameWidth, frameHeight, Tones, frames);
    }

    internal static string WriteSpritePng(
        string fileName,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<(byte R, byte G, byte B, byte A)> palette,
        params string[][] frames)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.NES.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteSpritePngFile(directory, fileName, frameWidth, frameHeight, palette, frames);
        return directory;
    }

    /// <summary>A PNG of a sprite's one picture, or of a tileset's tiles side by side.</summary>
    internal static void WriteSpritePngFile(
        string directory,
        string fileName,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<(byte R, byte G, byte B, byte A)> palette,
        params string[][] frames) =>
        TestPng.Write(
            Path.Combine(directory, fileName),
            frameWidth * frames.Length,
            frameHeight,
            (x, y) => palette[frames[x / frameWidth][y][x % frameWidth] - '0']);

    internal static string[] Rows(int width, int height, params string[] overrides)
    {
        var rows = Enumerable.Repeat(new string('0', width), height).ToArray();
        for (var i = 0; i < overrides.Length; i++)
        {
            rows[i] = overrides[i];
        }

        return rows;
    }

    internal static int TileColor(IReadOnlyList<byte> tile, int x, int y)
    {
        var bit = 7 - x;
        var plane0 = (tile[y] >> bit) & 1;
        var plane1 = (tile[y + 8] >> bit) & 1;
        return plane0 | (plane1 << 1);
    }

}
