namespace RetroSharp.Architecture.Tests;

using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class Portable2DWorldAssetPluginArchitectureTests
{
    [Fact]
    public void World_asset_descriptor_and_portable_binding_are_owned_by_portable2d()
    {
        var plugin = Portable2DPlugin.Create();
        var resource = Assert.Single(plugin.ResourceDeclarations,
            candidate => candidate.ResourceId == Portable2DPlugin.WorldAssetResourceId);

        Assert.Equal(("Scene.Load", "SceneAsset"), (resource.Factory, resource.DeclarationType));
        Assert.Equal([1], resource.Forms.Select(form => form.Operands.Count));

        var root = TestRepository.Root();
        var binder = File.ReadAllText(Path.Combine(root, "src/RetroSharp.Sdk.Frontend/SdkResourceBinder.cs"));
        Assert.DoesNotContain("\"world_load\" => BindPathAsset", binder, StringComparison.Ordinal);
    }
}
