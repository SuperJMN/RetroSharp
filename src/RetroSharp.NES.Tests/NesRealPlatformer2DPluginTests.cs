namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Platformer2D;
using Xunit;

public sealed class NesRealPlatformer2DPluginTests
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
    public void Nes_rejects_real_platformer2d_plugin_ground_probe_without_target_hook()
    {
        var registry = SdkPluginRegistry.Empty.Register(Platformer2DPlugin.Create());

        var exception = DiagnosticAssert.ThrowsCode(() =>
            ExplicitPortable2DTestHost.Nes.CompileSource(Source, sdkPluginRegistry: registry), RetroSharp.Core.DiagnosticCodes.ExternIntrinsicDeclaration);

        Assert.Equal(
            "Target 'nes' does not support SDK plugin feature 'RetroSharp.Platformer2D.GroundProbe' on extern function 'platformer2d_ground_probe'.",
            exception.Message);
    }
}
