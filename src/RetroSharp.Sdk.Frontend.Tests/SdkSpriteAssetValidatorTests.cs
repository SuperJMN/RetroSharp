namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkSpriteAssetValidatorTests
{
    [Theory]
    [InlineData(1, 3, "1")]
    [InlineData(2, 3, "1 or 2")]
    [InlineData(4, 5, "1 to 4")]
    public void Palette_slot_limit_comes_from_the_target_color_capabilities(int limit, int requested, string allowed)
    {
        var capabilities = Capabilities(limit);

        for (var slots = 1; slots <= limit; slots++)
        {
            SdkSpriteAssetValidator.ValidatePaletteSlots(capabilities, "Hero", slots, OperationSpan.At);
        }

        var exception = OperationSpan.Located(DiagnosticCodes.ResourceFactoryArguments, () =>
            SdkSpriteAssetValidator.ValidatePaletteSlots(capabilities, "Hero", requested, OperationSpan.At));

        Assert.Equal($"Sprite asset 'Hero' maxPaletteSlots must be {allowed}; got {requested}.", exception.Message);
    }

    private static Target2DCapabilities Capabilities(int maxPaletteSlotsPerSprite) =>
        new(
            Name: "test",
            ScreenPixels: new Size2D(256, 192),
            ScreenTiles: new Size2D(32, 24),
            TileSize: new Size2D(8, 8),
            BackgroundBufferTiles: new Size2D(32, 28),
            ScrollAxes: ScrollAxes.Horizontal | ScrollAxes.Vertical,
            SupportsFineScrollX: true,
            SupportsFineScrollY: true,
            MaxBackgroundTileWritesPerFrame: 32,
            MaxAttributeWritesPerFrame: 0,
            SpriteCount: 64,
            SpriteSizeModes: SpriteSizeMode.Sprite8x8,
            MaxSpritesPerScanline: 8,
            SpritePaletteSlots: 4,
            BackgroundPaletteSlots: 4,
            SupportedSpriteTransforms: SpriteTransform.None)
        {
            Color = new TargetColorCapabilities(
                ColorsPerPalette: 16,
                BitsPerPixel: 4,
                ColorSpace: TargetColorSpace.Rgb222,
                SpriteTransparentIndex: 0,
                SpritesShareBackgroundPalettes: true,
                MaxPaletteSlotsPerSprite: maxPaletteSlotsPerSprite,
                BackgroundPalettes: 2,
                SpritePalettes: 1,
                BackgroundPalettesShareFirstColor: false),
        };
}
