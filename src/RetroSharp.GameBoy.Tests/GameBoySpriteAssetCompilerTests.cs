namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoySpriteAssetCompilerTests
{
    [Fact]
    public void Png_single_frame_preserves_hardware_cell_layout()
    {
        var directory = GameBoyTestSupport.WriteSpritePngAsset("hero.sprite.png", ["1"]);
        var path = Path.Combine(directory, "hero.sprite.png");

        var asset = GameBoySpriteAssetCompiler.Compile(SpriteSheet.Read("hero", "hero", path));

        Assert.Equal(8, asset.Width);
        Assert.Equal(16, asset.Height);
        Assert.Equal(2, asset.TilesPerFrame);
        Assert.Equal(32, asset.TileData.Length);
        Assert.Equal(0x80, asset.TileData[0]);
        Assert.All(asset.TileData.Skip(1), value => Assert.Equal(0, value));
    }
}
