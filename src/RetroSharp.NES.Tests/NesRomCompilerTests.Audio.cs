namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Parser;
using Xunit;
using static RetroSharp.NES.Tests.NesTestAssets;

public partial class NesRomCompilerTests
{
    [Fact]
    public void Compiles_audio_update_library_helper_over_nes_intrinsic_like_sdk_operation()
    {
        const string sdkSource = """
                                 void Main() {
                                     Audio.Update();
                                 }
                                 """;

        const string intrinsicSource = """
                                       [intrinsic("RetroSharp.Portable2D.AudioUpdate")]
                                       extern void nes_audio_update();

                                       static class Audio {
                                           static inline void Update() {
                                               nes_audio_update();
                                           }
                                       }

                                       void Main() {
                                           Audio.Update();
                                       }
                                       """;

        Assert.Equal(ExplicitPortable2DTestHost.Nes.CompileSource(sdkSource), ExplicitPortable2DTestHost.Nes.CompileSource(intrinsicSource));
    }
}
