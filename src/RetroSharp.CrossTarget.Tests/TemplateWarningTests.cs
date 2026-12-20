namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The templates a new project starts from are the code a user and their agent learn from, so each one
/// compiles for both targets of its manifest without a warning to explain.
/// </summary>
public sealed class TemplateWarningTests
{
    [Theory]
    [InlineData("minimal")]
    [InlineData("basic")]
    [InlineData("platformer")]
    public void Each_template_compiles_for_the_game_boy_and_the_nes_without_warnings(string template)
    {
        var directory = TestRepository.Directory("templates/RetroSharp.Templates/content/" + template);
        var source = PlatformerTemplateScenario.ComposedSource(directory);

        var gameBoy = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        var nes = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);

        Assert.Empty(gameBoy.Report.Warnings);
        Assert.Empty(nes.Report.AssetWarnings);
        Assert.Empty(nes.Report.PerformanceWarnings);
    }
}
