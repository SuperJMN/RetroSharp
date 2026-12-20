namespace RetroSharp.Sdk.CompilerModel.Tests;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

public sealed class AssetValueValidationTests
{
    [Fact]
    public void Required_string_returns_a_string_property()
    {
        using var document = JsonDocument.Parse("""{ "path": "stage.vgm" }""");

        var value = AssetValueValidation.RequiredString(
            document.RootElement,
            "path",
            "/music/stage.music.json",
            "Music asset");

        Assert.Equal("stage.vgm", value);
    }

    [Fact]
    public void A_missing_required_string_is_an_error_in_the_asset_file()
    {
        using var document = JsonDocument.Parse("""{ "path": 7 }""");

        var exception = DiagnosticAssert.ThrowsInFile(
            () => AssetValueValidation.RequiredString(document.RootElement, "path", "/music/stage.music.json", "Portable music asset"),
            DiagnosticCodes.ResourceContentInvalid,
            "/music/stage.music.json");

        Assert.Equal(
            "Portable music asset 'stage.music.json' must declare string property 'path'.",
            exception.Diagnostics[0].Message);
    }

    [Theory]
    [InlineData(4, 4, 0)]
    [InlineData(4, 259, 255)]
    public void Checked_frame_delta_returns_a_byte_sized_forward_delta(int currentFrame, int nextFrame, byte expected)
    {
        Assert.Equal(
            expected,
            AssetValueValidation.CheckedFrameDelta("/music/stage.vgm", currentFrame, nextFrame, "delta out of range"));
    }

    [Fact]
    public void Checked_frame_delta_places_the_supplied_out_of_range_message_in_the_file()
    {
        const int currentFrame = 4;
        const int nextFrame = 260;
        var exception = DiagnosticAssert.ThrowsInFile(
            () => AssetValueValidation.CheckedFrameDelta("/music/stage.vgm", currentFrame, nextFrame, "adapter-specific message"),
            DiagnosticCodes.ResourceLimitExceeded,
            "/music/stage.vgm");

        Assert.Equal("adapter-specific message", exception.Diagnostics[0].Message);
    }

    [Fact]
    public void Checked_frame_delta_of_frames_out_of_order_is_an_internal_error()
    {
        Assert.Throws<InternalCompilerError>(
            () => AssetValueValidation.CheckedFrameDelta("/music/stage.vgm", 4, 3, "unused"));
    }
}
