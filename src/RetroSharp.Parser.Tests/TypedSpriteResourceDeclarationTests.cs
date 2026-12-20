namespace RetroSharp.Parser.Tests;

public sealed class TypedSpriteResourceDeclarationTests
{
    [Fact]
    public void Typed_sprite_resource_declaration_is_preserved_by_the_generic_parser()
    {
        const string source = """
                              SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");

                              void Main()
                              {
                                  Sprite.Draw(PlayerRun, 8, 16, 0);
                              }
                              """;

        var result = new RetroSharpParser().Parse(source);

        result.Should().Succeed();
        result.Value.ToSyntaxString().Should().BeEquivalentToIgnoringWhitespace(source);
    }
}
