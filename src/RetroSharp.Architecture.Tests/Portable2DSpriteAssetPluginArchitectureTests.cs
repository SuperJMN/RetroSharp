namespace RetroSharp.Architecture.Tests;

using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class Portable2DSpriteAssetPluginArchitectureTests
{
    [Fact]
    public void Sprite_asset_contract_is_owned_by_the_external_portable2d_plugin()
    {
        var plugin = Portable2DPlugin.Create();
        var resource = Assert.Single(plugin.ResourceDeclarations, resource => resource.ResourceId == Portable2DPlugin.SpriteAssetResourceId);

        Assert.Equal(Portable2DPlugin.SpriteAssetResourceId, resource.ResourceId);
        Assert.Equal(("Sprite.Asset", "SpriteAsset"), (resource.Factory, resource.DeclarationType));
        Assert.Equal([1, 2, 3, 4, 8], resource.Forms.Select(form => form.Operands.Count));
        Assert.True(resource.BlockLocal);

        var root = TestRepository.Root();
        foreach (var path in new[]
                 {
                     "src/RetroSharp.Sdk.CompilerModel/Sdk/SdkResourceFactoryContract.cs",
                     "src/RetroSharp.Sdk.CompilerModel/Sdk/SdkResourceDeclarationDescriptor.cs",
                     "src/RetroSharp.Sdk.Frontend/SdkResourceBinder.cs",
                 })
        {
            var source = File.ReadAllText(Path.Combine(root, path));
            Assert.DoesNotContain("SpriteAssetDeclaration", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Portable2D_plugin_source_holds_no_emitter_or_target_sprite_address()
    {
        var pluginSource = File.ReadAllText(Path.Combine(
            TestRepository.Root(),
            "src/RetroSharp.Sdk.Plugins.Portable2D/Portable2DPlugin.cs"));
        Assert.DoesNotContain(".Emitter", pluginSource, StringComparison.Ordinal);
        Assert.DoesNotContain("0xC200", pluginSource, StringComparison.Ordinal);
        Assert.DoesNotContain("0x0200", pluginSource, StringComparison.Ordinal);
    }
}
