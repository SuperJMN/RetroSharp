namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.TestFixtures;
using Xunit;
using static RetroSharp.NES.Tests.NesTestAssets;

[LongRunning]
public partial class NesRomCompilerTests
{

    private static string WriteSpriteAsset(string fileName, string contents)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.NES.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        NesTestAssets.WritePngFromIndexedFrameFixture(directory, fileName, contents);
        return directory;
    }

    private static int ReadLittleEndian16(IReadOnlyList<byte> bytes, int offset)
    {
        return bytes[offset] | bytes[offset + 1] << 8;
    }
}
