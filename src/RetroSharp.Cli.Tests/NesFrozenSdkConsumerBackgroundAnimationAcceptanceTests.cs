namespace RetroSharp.Cli.Tests;

using RetroSharp.Cli;
using Xunit;

public sealed class NesFrozenSdkConsumerBackgroundAnimationAcceptanceTests
{
    [Fact]
    public void Frozen_external_product_controls_background_animation_on_nes_and_rejects_absence_before_rom_output()
    {
        using var fixture = FrozenSdkConsumerFixture.Create(typeof(CliRunner).Assembly.Location);
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var v1 = fixture.CompileBackgroundAnimationFixture("nes", ".nes", "background-v1");
        Assert.Equal(0, v1.ExitCode);
        Assert.True(File.Exists(fixture.OutputPath("background-v1", ".nes")));

        var noPlugin = fixture.CompileBackgroundAnimationFixture("nes", ".nes", "background-no-plugin", includeProductPlugin: false);
        Assert.Equal(1, noPlugin.ExitCode);
        Assert.False(File.Exists(fixture.OutputPath("background-no-plugin", ".nes")));
    }
}
