namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>A raw palette value the Game Boy cannot show stops the build, saying what the argument is there.</summary>
public sealed class GameBoyPaletteSetRangeTests
{
    [Theory]
    [InlineData("Palette.Set(4, 0)", "'Palette.Set' argument 1 must be a palette entry from 0 to 3 on Game Boy.")]
    [InlineData("Palette.Set(0, 4)", "'Palette.Set' argument 2 must be a shade from 0 to 3 on Game Boy.")]
    public void A_palette_value_out_of_range_says_what_the_argument_is_on_the_game_boy(string call, string message)
    {
        var source = $"import RetroSharp.Portable2D;\nvoid Main()\n{{\n    Video.Init();\n    {call};\n}}\n";

        var exception = DiagnosticAssert.Throws(() => ExplicitPortable2DTestHost.GameBoy.CompileSource(source), DiagnosticCodes.SdkArgumentOutOfRange, source, call);

        Assert.Equal(message, Assert.Single(exception.Diagnostics).Message);
    }
}
