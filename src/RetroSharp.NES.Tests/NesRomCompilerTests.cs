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
        var directory = TestTemp.NewDirectory("RetroSharp.NES.Tests").FullName;
        NesTestAssets.WritePngFromIndexedFrameFixture(directory, fileName, contents);
        return directory;
    }
}
