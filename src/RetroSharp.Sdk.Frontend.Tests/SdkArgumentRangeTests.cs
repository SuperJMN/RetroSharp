namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using Xunit;

public sealed class SdkArgumentRangeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    public void A_value_at_either_end_of_the_range_is_the_value(int value)
    {
        Assert.Equal(value, SdkArgumentRange.Checked(value, 1, 32, "'Tilemap.Fill' argument 1", SourceSpan.Program));
    }

    // The author reads what the value must be, with the target that rejects it and what the value is there when given.
    [Theory]
    [InlineData(33, null, null, "'Tilemap.Fill' argument 1 must be between 1 and 32.")]
    [InlineData(0, "NES", null, "'Tilemap.Fill' argument 1 must be between 1 and 32 on NES.")]
    [InlineData(33, "Game Boy", "a shade from 1 to 32", "'Tilemap.Fill' argument 1 must be a shade from 1 to 32 on Game Boy.")]
    public void A_value_out_of_range_is_an_error_that_says_what_it_must_be(int value, string? target, string? meaning, string message)
    {
        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkArgumentRange.Checked(value, 1, 32, "'Tilemap.Fill' argument 1", SourceSpan.Program, target, meaning));

        var diagnostic = Assert.Single(exception.Diagnostics);
        Assert.Equal(DiagnosticCodes.SdkArgumentOutOfRange, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
    }
}
