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
        var directory = GameBoyTestSupport.WriteSpriteAsset("hero.sprite.png", ["1"]);
        var path = Path.Combine(directory, "hero.sprite.png");

        var asset = GameBoySpriteAssetCompiler.Compile(SpriteSheet.Read("hero", "hero", path));

        Assert.Single(Assert.Single(asset.Frames).Pieces);
        Assert.Equal(32, asset.TileData.Length);
        Assert.Equal(0x80, asset.TileData[0]);
        Assert.All(asset.TileData.Skip(1), value => Assert.Equal(0, value));
    }

    // A paged asset stores its list once for each buffer when every frame shows its pieces at the same places.
    [Theory]
    [InlineData(8, true)]
    [InlineData(0, false)]
    public void Frames_share_their_places_when_their_pixels_fill_the_same_cells(int secondFrameX, bool shares)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("RetroSharp.SharedPlaces-").FullName, "hero.aseprite");
        TestSprite.Write(path, 16, 16, 2, (x, y) => (x % 16) / 8 * 8 == (x < 16 ? 8 : secondFrameX) ? (255, 255, 255) : null);

        Assert.Equal(shares, GameBoySpriteAssetCompiler.Compile(AsepriteFile.Read(path).Sheet("hero", "Hero")).SharesPlaces);
    }
}
