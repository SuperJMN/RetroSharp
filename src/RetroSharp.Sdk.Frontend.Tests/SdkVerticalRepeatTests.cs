namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkVerticalRepeatTests
{
    // Every signed row offset of a word Y from the camera, plus any top row the camera's cursor can
    // hold, plus the bias, is a non-negative value up to the maximum that keeps its row: the long
    // division by the height then answers the row the screen shows there.
    [Theory]
    [InlineData(10, 10)]
    [InlineData(10, 60)]
    [InlineData(3, 60)]
    [InlineData(24, 24)]
    [InlineData(255, 255)]
    public void Biased_rows_stay_in_range_and_divide_back_to_their_row(int height, int cameraRows)
    {
        var bias = SdkVerticalRepeat.RowBias(height);
        var maximum = SdkVerticalRepeat.RowMaximum(height, cameraRows);
        var steps = SdkVerticalRepeat.DivisionSteps(height, maximum);

        Assert.Equal(0, bias % height);
        Assert.True(maximum <= ushort.MaxValue);
        foreach (var offset in new[] { -4096, -4095, -1, 0, 1, 4095 })
        {
            foreach (var top in new[] { 0, cameraRows - 1 })
            {
                var value = offset + top + bias;
                Assert.InRange(value, 0, maximum);
                foreach (var step in steps)
                {
                    if (value >= step)
                    {
                        value -= step;
                    }
                }

                Assert.Equal((((offset + top) % height) + height) % height, value);
            }
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(8, true)]
    [InlineData(128, true)]
    [InlineData(10, false)]
    [InlineData(60, false)]
    public void Only_a_power_of_two_height_wraps_by_mask(int height, bool mask) =>
        Assert.Equal(mask, SdkVerticalRepeat.WrapsByMask(height));

    // Over a repeating scene a Camera.Init keeps the width it names and shows the scene's rows from the scene's row,
    // whatever stream row and height it names.
    [Fact]
    public void A_repeating_scenes_camera_takes_the_scenes_rows_whatever_its_initialization_names()
    {
        var rules = new SdkCameraInitRules("gb", WorldWidth: 20, WorldHeight: 10) { WorldRow = 1 };

        Assert.Equal(new SdkCameraInitCall(12, 1, 10), SdkVerticalRepeat.Camera(rules, new SdkCameraInitCall(12, 3, 8), OperationSpan.At));
    }

    // What a repeating scene must be is placed on the Camera.Init call that shows it.
    [Fact]
    public void A_repeating_scene_starts_at_the_top_row_and_is_at_most_255_rows_tall()
    {
        SdkVerticalRepeat.RequireScene("gb", OperationSpan.At, sceneRow: 0, height: 255);

        Assert.Equal(
            "Target 'gb' repeats a scene vertically only when the scene starts at the top row; it starts at row 2. Start it at row 0.",
            Refusal("gb", sceneRow: 2, height: 10));
        Assert.Equal(
            "Target 'sms' repeats a scene vertically only up to 255 rows tall; the scene has 300. Use a shorter scene.",
            Refusal("sms", sceneRow: 0, height: 300));
    }

    private static string Refusal(string target, int sceneRow, int height) =>
        OperationSpan.Located(
            DiagnosticCodes.SdkOperationTarget,
            () => SdkVerticalRepeat.RequireScene(target, OperationSpan.At, sceneRow, height)).Diagnostics[0].Message;
}
