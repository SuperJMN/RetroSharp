namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Platformer2D;
using Xunit;

public sealed class RealPlatformer2DPluginTests
{
    private const string Source =
        """
        import RetroSharp.Platformer2D;

        void Main()
        {
            Platformer.GroundProbe();
        }
        """;

    [Fact]
    public void Game_boy_compiles_real_platformer2d_plugin_ground_probe_through_hook()
    {
        var registry = SdkPluginRegistry.Empty.Register(Platformer2DPlugin.Create());

        var rom = ExplicitPortable2DTestHost.GameBoy.CompileSource(Source, sdkPluginRegistry: registry);

        Assert.Equal(32 * 1024, rom.Length);
    }

    [Fact]
    public void Ground_probe_facade_is_unavailable_without_registering_the_plugin()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSource(Source));

        Assert.Contains("RetroSharp.Platformer2D", exception.Message, StringComparison.Ordinal);
    }
}
