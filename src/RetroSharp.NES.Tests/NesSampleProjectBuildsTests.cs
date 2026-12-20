namespace RetroSharp.NES.Tests;

using Xunit;

public sealed class NesSampleProjectBuildsTests
{
    [Fact]
    public void Cached_sample_builds_return_independent_rom_images()
    {
        const string sample = "samples/phase-banked-frame/phase-banked-frame.retrosharp.json";
        var first = NesSampleProjectBuilds.Build(sample);
        var original = first.Rom[16];

        try
        {
            first.Rom[16] ^= 0xFF;
            var second = NesSampleProjectBuilds.Build(sample);

            Assert.NotSame(first.Rom, second.Rom);
            Assert.Equal(original, second.Rom[16]);
        }
        finally
        {
            first.Rom[16] = original;
        }
    }
}
