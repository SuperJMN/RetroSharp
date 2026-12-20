namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Sdk;
using RetroSharp.GameBoy;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class CrossTargetWorldActivationBaselineTests
{
    [Fact]
    public void Stable_fixture_has_the_same_authored_activation_on_both_targets()
    {
        var directory = TestRepository.Directory("validation/fixtures/world-activation-cross-target-v1");
        var source = File.ReadAllText(Path.Combine(directory, "src", "main.rcs"));

        var gameBoy = PrepareGameBoy(source, directory);
        var nes = PrepareNes(source, directory);

        Assert.Equal(
            ["begin:Stage1", "advance", "begin:Stage2", "advance", "begin:Stage1", "advance"],
            gameBoy.WorldActivationProgram.Operations.Select(Summary));
        Assert.Equal(
            gameBoy.WorldActivationProgram.Operations.Select(Summary),
            nes.WorldActivationProgram.Operations.Select(Summary));

        Assert.NotEmpty(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory));
        Assert.NotEmpty(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
    }

    private static string Summary(SdkWorldActivationOperation operation) => operation switch
    {
        SdkWorldActivationOperation.BeginActivate begin => $"begin:{begin.World.Name}",
        SdkWorldActivationOperation.AdvanceActivation => "advance",
        SdkWorldActivationOperation.IsActive active => $"is-active:{active.World.Name}",
        _ => throw new ArgumentOutOfRangeException(nameof(operation)),
    };

    private static PreparedTargetProgram PrepareGameBoy(string source, string directory) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities)
        {
            BaseDirectory = directory,
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    private static PreparedTargetProgram PrepareNes(string source, string directory) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source, NesTarget.Intrinsics, NesTarget.Capabilities)
        {
            BaseDirectory = directory,
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });
}
