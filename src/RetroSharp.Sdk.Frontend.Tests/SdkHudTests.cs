namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D;
using Xunit;

// Portable2D's compile-time assembly reads the HUD back from the facts its analyzer declares (#3425).
public sealed class SdkHudTests
{
    private static readonly SourceSpan At = new(null, 40, 12);

    [Fact]
    public void The_hud_is_the_one_its_analyzer_declares_among_the_programs_facts()
    {
        var hud = SdkHud.Declared([new("Other.Library.Rows", 9, SourceSpan.Program), new(Portable2DIds.HudRowsFactId, 1, At)]);

        Assert.Equal(new SdkHud(1, At), hud);
    }

    [Fact]
    public void A_program_whose_analyzer_declares_no_hud_has_none()
    {
        Assert.Equal(SdkHud.None, SdkHud.Declared([new(Portable2DIds.SpriteEffectDrawFactId, 0, At)]));
    }

    [Theory]
    [InlineData(new[] { 2, 3 }, "Portable2D's HUD analyzer declared the program's HUD more than once.")]
    [InlineData(new[] { 0 }, "Portable2D's HUD analyzer declared a HUD of 0 rows; a HUD has 1 row or more.")]
    public void A_hud_declared_twice_or_without_rows_is_an_internal_error(int[] rows, string message)
    {
        var error = Assert.Throws<InternalCompilerError>(() =>
            SdkHud.Declared(rows.Select(each => new SdkDeclaredFact(Portable2DIds.HudRowsFactId, each, At)).ToArray()));

        Assert.Equal(message, error.Message);
    }
}
