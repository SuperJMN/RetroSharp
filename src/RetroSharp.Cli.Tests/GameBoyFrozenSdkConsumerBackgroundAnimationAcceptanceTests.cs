namespace RetroSharp.Cli.Tests;

using RetroSharp.Cli;
using Xunit;

public sealed class GameBoyFrozenSdkConsumerBackgroundAnimationAcceptanceTests
{
    [Fact]
    public void Frozen_external_product_controls_background_animation_on_game_boy_and_rejects_absence_before_rom_output()
    {
        using var fixture = FrozenSdkConsumerFixture.Create(typeof(CliRunner).Assembly.Location);
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var v1 = fixture.CompileBackgroundAnimationFixture("gb", ".gb", "background-v1");
        Assert.True(v1.ExitCode == 0, v1.CombinedOutput);
        Assert.True(File.Exists(fixture.OutputPath("background-v1", ".gb")));

        var noPlugin = fixture.CompileBackgroundAnimationFixture("gb", ".gb", "background-no-plugin", includeProductPlugin: false);
        Assert.Equal(1, noPlugin.ExitCode);
        Assert.False(File.Exists(fixture.OutputPath("background-no-plugin", ".gb")));
    }
}
