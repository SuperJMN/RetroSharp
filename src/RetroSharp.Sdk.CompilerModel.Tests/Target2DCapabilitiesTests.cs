using Xunit;

namespace RetroSharp.Sdk.CompilerModel.Tests;

public class Target2DCapabilitiesTests
{
    [Fact]
    public void Descriptor_keeps_portable_2d_limits_without_target_builder_dependencies()
    {
        var capabilities = Capabilities();

        Assert.Equal("test", capabilities.Name);
        Assert.Equal(new Size2D(160, 144), capabilities.ScreenPixels);
        Assert.True(capabilities.SupportsScrollAxis(ScrollAxes.Horizontal));
        Assert.True(capabilities.SupportsScrollAxis(ScrollAxes.Vertical));
        Assert.False(capabilities.SupportsScrollAxis(ScrollAxes.None));
        Assert.True(capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.Horizontal));
        Assert.True(capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.Vertical));
        Assert.False(capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.None));
        Assert.True(capabilities.SupportsSpriteSize(SpriteSizeMode.Sprite8x16));
        Assert.False(capabilities.SupportsSpriteSize(SpriteSizeMode.Sprite16x16));
        Assert.True(capabilities.SupportsSpriteTransform(SpriteTransform.FlipX));
    }

    private static Target2DCapabilities Capabilities()
    {
        return new Target2DCapabilities(
            Name: "test",
            ScreenPixels: new Size2D(160, 144),
            ScreenTiles: new Size2D(20, 18),
            TileSize: new Size2D(8, 8),
            BackgroundBufferTiles: new Size2D(32, 32),
            ScrollAxes: ScrollAxes.Horizontal | ScrollAxes.Vertical,
            SupportsFineScrollX: true,
            SupportsFineScrollY: true,
            MaxBackgroundTileWritesPerFrame: 32,
            MaxAttributeWritesPerFrame: 0,
            SpriteCount: 40,
            SpriteSizeModes: SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite8x16,
            MaxSpritesPerScanline: 10,
            SpritePaletteSlots: 2,
            BackgroundPaletteSlots: 1,
            SupportedSpriteTransforms: SpriteTransform.FlipX | SpriteTransform.FlipY)
        {
            Color = new TargetColorCapabilities(
                ColorsPerPalette: 4,
                BitsPerPixel: 2,
                ColorSpace: TargetColorSpace.Grayscale4,
                SpriteTransparentIndex: 0,
                SpritesShareBackgroundPalettes: false,
                MaxPaletteSlotsPerSprite: 2,
                BackgroundPalettes: 1,
                SpritePalettes: 2,
                BackgroundPalettesShareFirstColor: false),
        };
    }
}
