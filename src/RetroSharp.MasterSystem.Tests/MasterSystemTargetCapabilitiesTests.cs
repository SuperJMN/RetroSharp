namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

public sealed class MasterSystemTargetCapabilitiesTests
{
    [Fact]
    public void Descriptor_reports_master_system_drawing_limits()
    {
        var capabilities = MasterSystemTarget.Capabilities;

        Assert.Equal("sms", capabilities.Name);
        Assert.Equal(new Size2D(256, 192), capabilities.ScreenPixels);
        Assert.Equal(new Size2D(32, 24), capabilities.ScreenTiles);
        Assert.Equal(new Size2D(8, 8), capabilities.TileSize);
        Assert.Equal(new Size2D(32, 28), capabilities.BackgroundBufferTiles);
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
    public void Game_gear_shows_a_160x144_window_with_12_bit_colors_and_the_rest_of_the_master_system()
    {
        var capabilities = MasterSystemTarget.GameGearCapabilities;

        Assert.Equal("gg", capabilities.Name);
        Assert.Equal(new Size2D(160, 144), capabilities.ScreenPixels);
        Assert.Equal(new Size2D(20, 18), capabilities.ScreenTiles);
        Assert.Equal(TargetColorSpace.Rgb444, capabilities.Color.ColorSpace);
        // The window leaves spare name-table columns, so a scrolling camera blanks none.
        Assert.Equal(8, MasterSystemTarget.Capabilities.ScrollingLeftInset);
        Assert.Equal(0, capabilities.ScrollingLeftInset);
        Assert.Equal(
            MasterSystemTarget.Capabilities with { Name = "gg", ScreenPixels = capabilities.ScreenPixels, ScreenTiles = capabilities.ScreenTiles, ScrollingLeftInset = 0, ScreenFadeLevels = 15, PaletteBytes = 64, Color = capabilities.Color },
            capabilities);
        Assert.Equal(MasterSystemTarget.Capabilities.Color with { ColorSpace = TargetColorSpace.Rgb444 }, capabilities.Color);
        Assert.Equal("gg", MasterSystemProfile.GameGear.Intrinsics.TargetId);
        Assert.Equal(".gg", MasterSystemProfile.GameGear.RomExtension);
        Assert.Equal(
            MasterSystemTarget.Intrinsics.Intrinsics.Select(intrinsic => intrinsic.IntrinsicId),
            MasterSystemTarget.GameGearIntrinsics.Intrinsics.Select(intrinsic => intrinsic.IntrinsicId));
    }

    [Fact]
    public void Descriptor_reports_two_sixteen_color_4bpp_palettes_with_sprites_on_a_shared_palette()
    {
        var color = MasterSystemTarget.Capabilities.Color;

        Assert.Equal(16, color.ColorsPerPalette);
        Assert.Equal(4, color.BitsPerPixel);
        Assert.Equal(TargetColorSpace.Rgb222, color.ColorSpace);
        Assert.Equal(0, color.SpriteTransparentIndex);
        Assert.True(color.SpritesShareBackgroundPalettes);
        Assert.Equal(MasterSystemTarget.Capabilities.SpritePaletteSlots, color.MaxPaletteSlotsPerSprite);
        Assert.Equal(2, color.BackgroundPalettes);
        Assert.Equal(1, color.SpritePalettes);
        Assert.False(color.BackgroundPalettesShareFirstColor);
    }

    [Fact]
    public void Descriptor_reports_scroll_and_a_streaming_budget_for_a_full_buffer_column_or_row()
    {
        var capabilities = MasterSystemTarget.Capabilities;

        Assert.True(capabilities.SupportsScrollAxis(ScrollAxes.Horizontal));
        Assert.True(capabilities.SupportsScrollAxis(ScrollAxes.Vertical));
        Assert.True(capabilities.SupportsFineScrollX);
        Assert.True(capabilities.SupportsFineScrollY);
        Assert.True(capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.Horizontal));
        Assert.True(capabilities.SupportsRuntimeBackgroundStreamingAxis(ScrollAxes.Vertical));
        Assert.True(capabilities.MaxBackgroundTileWritesPerFrame >= capabilities.BackgroundBufferTiles.Height);
        Assert.True(capabilities.MaxBackgroundTileWritesPerFrame >= capabilities.BackgroundBufferTiles.Width);
        Assert.Equal(0, capabilities.MaxAttributeWritesPerFrame);
    }

    [Fact]
    public void Descriptor_reports_master_system_intrinsic_contracts()
    {
        Assert.Equal("sms", MasterSystemTarget.Intrinsics.TargetId);

        var waitFrame = ResolveIntrinsic("vblank_wait");
        Assert.Equal(TargetIntrinsicOperation.WaitVBlank, waitFrame.Operation);
        Assert.Equal(TargetIntrinsicReturnKind.Void, waitFrame.ReturnKind);

        Assert.False(MasterSystemTarget.Intrinsics.TryResolve("world_tile_flags_at", out _));
        Assert.False(MasterSystemTarget.Intrinsics.TryResolve("sfx_play", out _));
        Assert.False(MasterSystemTarget.Intrinsics.TryResolve("camera_aabb_hit_top", out _));
    }

    [Theory]
    [InlineData("button_just_pressed")]
    [InlineData("button_just_released")]
    [InlineData("button_hold_ticks")]
    public void Master_system_catalog_does_not_own_portable_button_queries(string intrinsicId)
    {
        Assert.False(MasterSystemTarget.Intrinsics.TryResolve(intrinsicId, out _));
    }

    private static TargetIntrinsicDescriptor ResolveIntrinsic(string intrinsicId)
    {
        Assert.True(MasterSystemTarget.Intrinsics.TryResolve(intrinsicId, out var descriptor));
        return descriptor;
    }
}
