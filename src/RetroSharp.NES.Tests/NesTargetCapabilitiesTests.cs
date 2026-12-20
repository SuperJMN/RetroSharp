namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

public sealed class NesTargetCapabilitiesTests
{
    [Fact]
    public void Descriptor_reports_four_color_2bpp_palettes_with_separate_sprite_palettes()
    {
        var color = NesTarget.Capabilities.Color;

        Assert.Equal(4, color.ColorsPerPalette);
        Assert.Equal(2, color.BitsPerPixel);
        Assert.Equal(TargetColorSpace.Indexed64, color.ColorSpace);
        Assert.Equal(0, color.SpriteTransparentIndex);
        Assert.False(color.SpritesShareBackgroundPalettes);
        Assert.Equal(2, color.MaxPaletteSlotsPerSprite);
        Assert.Equal(4, color.BackgroundPalettes);
        Assert.Equal(4, color.SpritePalettes);
        Assert.True(color.BackgroundPalettesShareFirstColor);
    }

    [Fact]
    public void Descriptor_reports_current_static_nes_drawing_limits()
    {
        var capabilities = NesTarget.Capabilities;

        Assert.Equal("nes", capabilities.Name);
        Assert.Equal(new Size2D(256, 240), capabilities.ScreenPixels);
        Assert.Equal(new Size2D(32, 30), capabilities.ScreenTiles);
        Assert.Equal(new Size2D(8, 8), capabilities.TileSize);
        Assert.Equal(new Size2D(64, 60), capabilities.BackgroundBufferTiles);
        Assert.Equal(64, capabilities.SpriteCount);
        Assert.True(capabilities.SupportsSpriteSize(SpriteSizeMode.Sprite8x8));
        Assert.True(capabilities.SupportsSpriteSize(SpriteSizeMode.Sprite8x16));
        Assert.False(capabilities.SupportsSpriteSize(SpriteSizeMode.Sprite16x16));
        Assert.Equal(8, capabilities.MaxSpritesPerScanline);
        Assert.Equal(4, capabilities.SpritePaletteSlots);
        Assert.Equal(4, capabilities.BackgroundPaletteSlots);
        Assert.True(capabilities.SupportsSpriteTransform(SpriteTransform.FlipX));
        Assert.True(capabilities.SupportsSpriteTransform(SpriteTransform.FlipY));
    }

    [Fact]
    public void Descriptor_reports_free_scroll_streaming_budget_for_large_worlds()
    {
        var capabilities = NesTarget.Capabilities;

        Assert.True(capabilities.SupportsScrollAxis(ScrollAxes.Horizontal));
        Assert.True(capabilities.SupportsScrollAxis(ScrollAxes.Vertical));
        Assert.True(capabilities.SupportsFineScrollX);
        Assert.True(capabilities.SupportsFineScrollY);
        Assert.Equal(32, capabilities.MaxBackgroundTileWritesPerFrame);
        Assert.True(capabilities.MaxAttributeWritesPerFrame > 0);
        Assert.True(capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.Horizontal));
        Assert.True(capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.Vertical));
        Assert.True(CanStreamVisibleColumn(capabilities));
        Assert.True(CanStreamVisibleRow(capabilities));
    }

    [Fact]
    public void Descriptor_reports_nes_intrinsic_contracts()
    {
        var waitFrame = ResolveIntrinsic("vblank_wait");
        Assert.Equal(TargetIntrinsicOperation.WaitVBlank, waitFrame.Operation);
        Assert.Equal(TargetIntrinsicReturnKind.Void, waitFrame.ReturnKind);

        Assert.DoesNotContain(NesTarget.Intrinsics.Intrinsics, descriptor => descriptor.IntrinsicId == "background_animation_set_enabled");


        Assert.False(NesTarget.Intrinsics.TryResolve("sfx_play", out _));

        Assert.False(NesTarget.Intrinsics.TryResolve("camera_aabb_hit_top", out _));

        Assert.False(NesTarget.Intrinsics.TryResolve("world_tile_flags_at", out _));
    }

    [Theory]
    [InlineData("button_just_pressed")]
    [InlineData("button_just_released")]
    [InlineData("button_hold_ticks")]
    public void Nes_catalog_does_not_own_portable_button_queries(string intrinsicId)
    {
        Assert.False(NesTarget.Intrinsics.TryResolve(intrinsicId, out _));
    }

    private static bool CanStreamVisibleColumn(Target2DCapabilities capabilities)
    {
        return capabilities.SupportsScrollAxis(ScrollAxes.Horizontal)
               && capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.Horizontal)
               && capabilities.MaxBackgroundTileWritesPerFrame >= capabilities.ScreenTiles.Height;
    }

    private static bool CanStreamVisibleRow(Target2DCapabilities capabilities)
    {
        return capabilities.SupportsScrollAxis(ScrollAxes.Vertical)
               && capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.Vertical)
               && capabilities.MaxBackgroundTileWritesPerFrame >= capabilities.ScreenTiles.Width;
    }

    private static TargetIntrinsicDescriptor ResolveIntrinsic(string intrinsicId)
    {
        Assert.True(NesTarget.Intrinsics.TryResolve(intrinsicId, out var descriptor));
        return descriptor;
    }
}
