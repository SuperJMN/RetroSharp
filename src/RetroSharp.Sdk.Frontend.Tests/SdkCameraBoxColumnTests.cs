namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkCameraBoxColumnTests
{
    [Fact]
    public void A_box_reads_at_most_the_tile_of_the_largest_fine_x_plus_the_largest_screen_x_past_the_cameras_column() =>
        Assert.Equal(32, SdkCameraBoxColumn.MaxTileOffset);

    [Theory]
    [InlineData(0, true)]
    [InlineData(248, true)]
    [InlineData(249, false)]
    [InlineData(255, false)]
    public void The_pixel_at_a_constant_screen_x_fits_a_byte_while_it_does_with_the_largest_fine_x(int screenX, bool fits) =>
        Assert.Equal(fits, SdkCameraBoxColumn.PixelFitsAByte(screenX));

    [Fact]
    public void The_pixel_at_a_screen_x_the_program_computes_does_not_fit_a_byte() =>
        Assert.False(SdkCameraBoxColumn.PixelFitsAByte(null));

    [Theory]
    [InlineData(0, 223, true)] // a scene of 224 columns: 223 + 32 = 255
    [InlineData(0, 224, false)] // a scene of 225 columns: 224 + 32 = 256
    [InlineData(-64, 159, true)] // 159 + 32 = 191, and -64 is the byte 192
    [InlineData(-64, 160, false)] // 160 + 32 = 192, the byte of -64
    public void The_column_fits_a_byte_while_its_last_value_and_its_first_left_of_column_0_differ_in_one(int first, int last, bool fits) =>
        Assert.Equal(fits, SdkCameraBoxColumn.FitsAByte((first, last)));

    [Fact]
    public void The_column_of_a_camera_that_keeps_a_word_does_not_fit_a_byte() =>
        Assert.False(SdkCameraBoxColumn.FitsAByte(null));
}
