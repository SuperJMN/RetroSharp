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

    internal static string WriteSpritePng(string fileName, int frameWidth, int frameHeight, params string[][] frames)
    {
        var palette = new[]
        {
            (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
            (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF, A: (byte)0xFF),
            (R: (byte)0xB8, G: (byte)0xB8, B: (byte)0xB8, A: (byte)0xFF),
            (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
        };

        return WriteSpritePng(fileName, frameWidth, frameHeight, palette, frames);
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

    internal static void WriteSpritePngFile(
        string directory,
        string fileName,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<(byte R, byte G, byte B, byte A)> palette,
        params string[][] frames) =>
        TestPng.WriteFrames(Path.Combine(directory, fileName), frameWidth, frameHeight, palette, frames);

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
