namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoySpriteAssetCompilerTests
{
    [Fact]
    public void Png_single_frame_preserves_hardware_cell_layout()
    {
        var directory = GameBoyTestSupport.WriteSpritePngAsset("hero.sprite.png", ["1"]);
        var path = Path.Combine(directory, "hero.sprite.png");

        var asset = GameBoySpriteAssetCompiler.CompileFromFile("hero", path, firstTile: 0);

        Assert.Equal(8, asset.Width);
        Assert.Equal(16, asset.Height);
        Assert.Equal(2, asset.TilesPerFrame);
        Assert.Equal(32, asset.TileData.Length);
        Assert.Equal(0x80, asset.TileData[0]);
        Assert.All(asset.TileData.Skip(1), value => Assert.Equal(0, value));
    }

    [Fact]
    public void Indexed_json_sprite_source_is_rejected()
    {
        var path = WriteJson("{}");

        var exception = DiagnosticAssert.ThrowsInFile(
            () => GameBoySpriteAssetCompiler.CompileFromFile("hero", path, firstTile: 0),
            DiagnosticCodes.ResourceFileInvalid,
            path);

        Assert.Equal($"Game Boy sprite asset '{path}' must be a .png file.", exception.Message);
    }

    private static string WriteJson(string json)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-gb-sprite-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "hero.sprite.json");
        File.WriteAllText(path, json);
        return path;
    }
}
