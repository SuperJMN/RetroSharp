namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class GameBoyTargetCapabilitiesTests
{
    [Fact]
    public void Descriptor_reports_four_color_2bpp_palettes_with_separate_sprite_palettes()
    {
        var color = GameBoyTarget.Capabilities.Color;

        Assert.Equal(4, color.ColorsPerPalette);
        Assert.Equal(2, color.BitsPerPixel);
        Assert.Equal(TargetColorSpace.Grayscale4, color.ColorSpace);
        Assert.Equal(0, color.SpriteTransparentIndex);
        Assert.False(color.SpritesShareBackgroundPalettes);
        Assert.Equal(2, color.MaxPaletteSlotsPerSprite);
        Assert.Equal(1, color.BackgroundPalettes);
        Assert.Equal(2, color.SpritePalettes);
        Assert.False(color.BackgroundPalettesShareFirstColor);
    }

    [Fact]
    public void Descriptor_reports_dmg_2d_hardware_limits()
    {
        var capabilities = GameBoyTarget.Capabilities;

        Assert.Equal("gb", capabilities.Name);
        Assert.Equal(new Size2D(160, 144), capabilities.ScreenPixels);
        Assert.Equal(new Size2D(20, 18), capabilities.ScreenTiles);
        Assert.Equal(new Size2D(8, 8), capabilities.TileSize);
        Assert.Equal(new Size2D(32, 32), capabilities.BackgroundBufferTiles);
        Assert.True(capabilities.SupportsScrollAxis(ScrollAxes.Horizontal));
        Assert.True(capabilities.SupportsScrollAxis(ScrollAxes.Vertical));
        Assert.True(capabilities.SupportsFineScrollX);
        Assert.True(capabilities.SupportsFineScrollY);
        Assert.Equal(ScrollEdgeWrites.Alternating, capabilities.ScrollEdgeWrites);
        Assert.Equal(21, capabilities.MaxBackgroundTileWritesPerFrame);
        Assert.Equal(0, capabilities.MaxAttributeWritesPerFrame);
        Assert.Equal(40, capabilities.SpriteCount);
        Assert.True(capabilities.SupportsSpriteSize(SpriteSizeMode.Sprite8x8));
        Assert.True(capabilities.SupportsSpriteSize(SpriteSizeMode.Sprite8x16));
        Assert.False(capabilities.SupportsSpriteSize(SpriteSizeMode.Sprite16x16));
        Assert.Equal(10, capabilities.MaxSpritesPerScanline);
        Assert.Equal(2, capabilities.SpritePaletteSlots);
        Assert.Equal(1, capabilities.BackgroundPaletteSlots);
        Assert.True(capabilities.SupportsSpriteTransform(SpriteTransform.FlipX));
        Assert.True(capabilities.SupportsSpriteTransform(SpriteTransform.FlipY));
    }

    [Fact]
    public void Descriptor_reports_game_boy_intrinsic_contracts()
    {
        var waitFrame = ResolveIntrinsic("vblank_wait");
        Assert.Equal(TargetIntrinsicOperation.WaitVBlank, waitFrame.Operation);
        Assert.Equal(TargetIntrinsicReturnKind.Void, waitFrame.ReturnKind);

        Assert.False(GameBoyTarget.Intrinsics.TryResolve("sfx_play", out _));
    }

    [Fact]
    public void Game_boy_catalog_does_not_own_portable_camera_hit_top()
    {
        Assert.False(GameBoyTarget.Intrinsics.TryResolve("camera_aabb_hit_top", out _));
    }

    [Fact]
    public void Descriptor_accepts_one_visible_background_edge_stream_per_frame()
    {
        var capabilities = GameBoyTarget.Capabilities;

        Portable2DChecks.ValidateStreamMapRow(
            capabilities,
            width: capabilities.ScreenTiles.Width + 1);

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            Portable2DChecks.ValidateStreamMapRow(
                capabilities,
                width: capabilities.ScreenTiles.Width + 2));

        Assert.Equal(DiagnosticCodes.SdkOperationTarget, exception.Diagnostics[0].Code);
        Assert.Equal("Target 'gb' supports 21 background tile writes per frame, but 22 are required for streaming a visible map row.", exception.Message);
    }

    [Fact]
    public void Descriptor_accepts_diagonal_camera_movement_by_staggering_visible_edge_streams()
    {
        var capabilities = GameBoyTarget.Capabilities;

        Portable2DChecks.Validate(
            capabilities,
            new SdkCameraSetPositionCall(
                X: 1,
                Y: 1,
                Sets: ScrollAxes.Horizontal | ScrollAxes.Vertical));
    }

    private static TargetIntrinsicDescriptor ResolveIntrinsic(string intrinsicId)
    {
        Assert.True(GameBoyTarget.Intrinsics.TryResolve(intrinsicId, out var descriptor));
        return descriptor;
    }
}
