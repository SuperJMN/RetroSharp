namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkPaletteValidatorTests
{
    [Fact]
    public void Accepts_palette_slots_with_four_colors_inside_target_capabilities()
    {
        var capabilities = Capabilities();

        SdkPaletteValidator.Validate(capabilities, PaletteKind.Background, slot: 0, colorCount: 4, At, "Game Boy", "'Palette.Background'");
        SdkPaletteValidator.Validate(capabilities, PaletteKind.Sprite, slot: 1, colorCount: 4, At, "Game Boy", "'Palette.Sprite'");
    }

    [Fact]
    public void Rejects_palette_declarations_that_do_not_have_four_colors()
    {
        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkPaletteValidator.Validate(Capabilities(), PaletteKind.Sprite, slot: 0, colorCount: 3, At, "Game Boy", "'Palette.Sprite'"));

        Assert.Equal("palette declarations must contain exactly 4 colors, got 3.", exception.Message);
        AssertAt(exception, DiagnosticCodes.SdkArgumentForm);
    }

    [Fact]
    public void Accepts_four_tone_declarations_on_a_two_by_sixteen_color_4bpp_profile()
    {
        var capabilities = Capabilities(
            new TargetColorCapabilities(
                ColorsPerPalette: 16,
                BitsPerPixel: 4,
                ColorSpace: TargetColorSpace.Rgb222,
                SpriteTransparentIndex: 0,
                SpritesShareBackgroundPalettes: true,
                MaxPaletteSlotsPerSprite: 4,
                BackgroundPalettes: 2,
                SpritePalettes: 1,
                BackgroundPalettesShareFirstColor: false),
            spritePaletteSlots: 4,
            backgroundPaletteSlots: 4);

        SdkPaletteValidator.Validate(capabilities, PaletteKind.Background, slot: 3, colorCount: SdkLogicalPalette.ToneCount, At, "Game Boy", "'Palette.Background'");
        SdkPaletteValidator.Validate(capabilities, PaletteKind.Sprite, slot: 3, colorCount: SdkLogicalPalette.ToneCount, At, "Game Boy", "'Palette.Sprite'");
        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkPaletteValidator.Validate(capabilities, PaletteKind.Sprite, slot: 0, colorCount: 16, At, "Game Boy", "'Palette.Sprite'"));
        Assert.Equal("palette declarations must contain exactly 4 colors, got 16.", exception.Message);
        AssertAt(exception, DiagnosticCodes.SdkArgumentForm);
    }

    [Fact]
    public void Rejects_palette_declarations_on_targets_with_fewer_colors_than_logical_tones()
    {
        var capabilities = Capabilities(new TargetColorCapabilities(
            ColorsPerPalette: 2,
            BitsPerPixel: 1,
            ColorSpace: TargetColorSpace.Grayscale4,
            SpriteTransparentIndex: 0,
            SpritesShareBackgroundPalettes: false,
            MaxPaletteSlotsPerSprite: 1,
            BackgroundPalettes: 1,
            SpritePalettes: 2,
            BackgroundPalettesShareFirstColor: false));

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkPaletteValidator.Validate(capabilities, PaletteKind.Background, slot: 0, colorCount: 4, At, "Game Boy", "'Palette.Background'"));

        Assert.Equal(
            "Game Boy palettes hold 2 colors, fewer than the 4 logical tones of a palette declaration.",
            exception.Message);
        AssertAt(exception, DiagnosticCodes.SdkOperationTarget);
    }

    [Fact]
    public void Rejects_sprite_palette_slot_outside_target_capabilities()
    {
        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkPaletteValidator.Validate(Capabilities(), PaletteKind.Sprite, slot: 2, colorCount: 4, At, "Game Boy", "'Palette.Sprite'"));

        Assert.Equal("'Palette.Sprite' argument 1 must be between 0 and 1 on Game Boy.", exception.Message);
        AssertAt(exception, DiagnosticCodes.SdkArgumentOutOfRange);
    }

    [Fact]
    public void Rejects_background_palette_slot_outside_target_capabilities()
    {
        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkPaletteValidator.Validate(Capabilities(), PaletteKind.Background, slot: 1, colorCount: 4, At, "Game Boy", "'Palette.Background'"));

        Assert.Equal("'Palette.Background' argument 1 must be 0 on Game Boy.", exception.Message);
        AssertAt(exception, DiagnosticCodes.SdkArgumentOutOfRange);
    }

    // The declaration the errors are placed on.
    private static readonly SourceSpan At = new(new SourceFile("palette.retrosharp", "Palette.Sprite(0, 1, 2, 3, 0);"), 0, 29);

    private static void AssertAt(CompilerDiagnosticException exception, string code)
    {
        Assert.Equal(code, exception.Diagnostics[0].Code);
        Assert.Equal(At, exception.Diagnostics[0].Location);
    }

    private static readonly TargetColorCapabilities FourShades = new(
        ColorsPerPalette: 4,
        BitsPerPixel: 2,
        ColorSpace: TargetColorSpace.Grayscale4,
        SpriteTransparentIndex: 0,
        SpritesShareBackgroundPalettes: false,
        MaxPaletteSlotsPerSprite: 2,
        BackgroundPalettes: 1,
        SpritePalettes: 2,
        BackgroundPalettesShareFirstColor: false);

    private static Target2DCapabilities Capabilities(TargetColorCapabilities? color = null, int spritePaletteSlots = 2, int backgroundPaletteSlots = 1)
    {
        return new Target2DCapabilities(
            Name: "gb",
            ScreenPixels: new Size2D(160, 144),
            ScreenTiles: new Size2D(20, 18),
            TileSize: new Size2D(8, 8),
            BackgroundBufferTiles: new Size2D(32, 32),
            ScrollAxes: ScrollAxes.Horizontal | ScrollAxes.Vertical,
            SupportsFineScrollX: true,
            SupportsFineScrollY: true,
            MaxBackgroundTileWritesPerFrame: 20,
            MaxAttributeWritesPerFrame: 0,
            SpriteCount: 40,
            SpriteSizeModes: SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite8x16,
            MaxSpritesPerScanline: 10,
            SpritePaletteSlots: spritePaletteSlots,
            BackgroundPaletteSlots: backgroundPaletteSlots,
            SupportedSpriteTransforms: SpriteTransform.FlipX | SpriteTransform.FlipY)
        {
            Color = color ?? FourShades,
        };
    }
}
