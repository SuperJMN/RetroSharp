namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

internal static class GameBoyTestSupport
{
    internal static SdkLibraryRegistry Portable2DRegistry => Portable2DTestLibrary.Registry;

    internal static string WriteSpritePngAsset(string fileName, params string[][] frames)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteSpritePngFile(Path.Combine(directory, fileName), frames);
        return directory;
    }

    internal static void WriteSpritePngFile(string path, params string[][] frames) =>
        TestPng.WriteFrames(path, frames[0][0].Length, frames[0].Length, [(0, 0, 0, 0), (255, 255, 255, 255), (117, 117, 117, 255), (0, 0, 0, 255)], frames);

    internal static void WriteTiledTilesheetPng(string directory, string fileName, int tileWidth, int tileHeight, params byte[] tileColors)
    {
        var width = tileWidth * tileColors.Length;
        var height = tileHeight;
        var rgba = new byte[width * height * 4];
        var palette = new[]
        {
            (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF, A: (byte)0xFF),
            (R: (byte)0xB8, G: (byte)0xB8, B: (byte)0xB8, A: (byte)0xFF),
            (R: (byte)0x68, G: (byte)0x68, B: (byte)0x68, A: (byte)0xFF),
            (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
        };

        for (var tile = 0; tile < tileColors.Length; tile++)
        {
            var color = palette[tileColors[tile]];
            for (var y = 0; y < tileHeight; y++)
            {
                for (var x = 0; x < tileWidth; x++)
                {
                    var offset = (y * width + tile * tileWidth + x) * 4;
                    rgba[offset] = color.R;
                    rgba[offset + 1] = color.G;
                    rgba[offset + 2] = color.B;
                    rgba[offset + 3] = color.A;
                }
            }
        }

        File.WriteAllBytes(Path.Combine(directory, fileName), TestPng.EncodeRgba(width, height, rgba));
    }

    /// <summary>The first OAM entries the ROM publishes after a few frames, four bytes each: Y, X, tile, attributes.</summary>
    internal static int[] PublishedOamEntries(byte[] rom, int entries)
    {
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(4);
        return cpu.OamDmaTransfers.Last().SourceSnapshot.Take(entries * 4).Select(value => (int)value).ToArray();
    }

    internal static string[][] SpriteFrames(params string[][] frames) => frames;

    internal static string[] Rows(int width, int height, params string[] overrides)
    {
        var rows = Enumerable.Repeat(new string('0', width), height).ToArray();
        for (var i = 0; i < overrides.Length; i++)
        {
            rows[i] = overrides[i];
        }

        return rows;
    }

    internal static string Fingerprint(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
}
