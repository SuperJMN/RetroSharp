namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class GameBoySdkOperationBoundaryTests
{
    [Fact]
    public void Collects_byte_operands_as_typed_storage_locations()
    {
        const string source = """
                              struct Actor { u8 x; }

                              SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Actor actor = { x: 24 };
                                  u8 frames[3] = [0, 1, 2];
                                  Sprite.Draw(PlayerRun, actor.x, frames[2], 0);
                              }
                              """;

        var operation = Assert.Single(GameBoyRomCompiler.CollectSdkOperations(source, WriteSpriteAsset()));
        var draw = Assert.IsType<SpriteDraw>(operation);

        Assert.Equal(WordField(LocalLocation("actor"), "x"), draw.X);
        Assert.Equal(WordIndexed("frames", 2), draw.Y);
    }

    internal static string WriteSpriteAsset()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-gb-sdk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        GameBoyTestSupport.WriteSpritePngFile(
            Path.Combine(directory, "player.sprite.png"),
            Enumerable.Repeat("01230123", 16).ToArray());
        return directory;
    }

    internal static SdkByteExpression.Variable Local(string name)
    {
        return new SdkByteExpression.Variable(LocalLocation(name));
    }

    internal static SdkWordExpression.Variable WordLocal(string name)
    {
        return new SdkWordExpression.Variable(LocalLocation(name));
    }

    internal static SdkWordExpression.Variable WordField(SdkStorageLocation target, string fieldName) => new SdkWordExpression.Variable(new SdkStorageLocation.Field(target, fieldName));
    internal static SdkByteExpression.Variable Field(SdkStorageLocation target, string fieldName)
    {
        return new SdkByteExpression.Variable(new SdkStorageLocation.Field(target, fieldName));
    }

    internal static SdkWordExpression.Variable WordIndexed(string name, int index) => new SdkWordExpression.Variable(new SdkStorageLocation.IndexedElement(name, index));
    internal static SdkByteExpression.Variable Indexed(string baseName, int index)
    {
        return new SdkByteExpression.Variable(new SdkStorageLocation.IndexedElement(baseName, index));
    }

    internal static SdkByteExpression.Variable RuntimeIndexedField(string baseName, string indexName, string fieldName)
    {
        return new SdkByteExpression.Variable(new SdkStorageLocation.RuntimeIndexedField(baseName, Local(indexName), fieldName));
    }

    internal static SdkStorageLocation.Local LocalLocation(string name)
    {
        return new SdkStorageLocation.Local(name);
    }
}
