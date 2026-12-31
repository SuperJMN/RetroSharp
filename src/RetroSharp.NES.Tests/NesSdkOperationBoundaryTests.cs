namespace RetroSharp.NES.Tests;

using Xunit;

public sealed class NesSdkOperationBoundaryTests
{
    internal static string WriteSpriteAsset(string fileName, string contents)
    {
        var directory = TestTemp.NewDirectory("RetroSharp.NES.Tests").FullName;
        NesTestAssets.WritePngFromIndexedFrameFixture(directory, fileName, contents);
        return directory;
    }

    [Theory]
    [InlineData("void Main() { return; Video.WaitVBlank(); }")]
    [InlineData("void Main() { while (false) { Video.WaitVBlank(); } }")]
    [InlineData("void Main() { while (true) { break; Video.WaitVBlank(); } }")]
    [InlineData("void Main() { while (true) { continue; Video.WaitVBlank(); } }")]
    [InlineData("void Main() { return; BackgroundAnimation.SetEnabled(false); }")]
    public void Runtime_stream_ignores_sdk_calls_in_unreachable_source(string source)
    {
        _ = ExplicitPortable2DTestHost.Nes.CompileSource(source);
    }
}
