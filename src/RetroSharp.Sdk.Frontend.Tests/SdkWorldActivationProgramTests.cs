namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkWorldActivationProgramTests
{
    private static WorldAssetDeclaration World(string name, string resourceId = Portable2DIds.WorldAssetResourceId) =>
        new(new SdkResourceHandle(name, resourceId, "SceneAsset", "RetroSharp.Portable2D"), $"{name}.tmj", SourceSpan.Program);

    [Fact]
    public void Duplicate_world_declaration_in_catalog_is_an_internal_compiler_error()
    {
        var error = Assert.Throws<InternalCompilerError>(() => new SdkWorldCatalog([World("RoomA"), World("RoomA")]));
        Assert.Contains("declared more than once", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_world_load_entry_in_catalog_is_an_internal_compiler_error()
    {
        var error = Assert.Throws<InternalCompilerError>(() => new SdkWorldCatalog([World("Hero", Portable2DIds.SpriteAssetResourceId)]));
        Assert.Contains("must use resource id 'world_load'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolving_an_unknown_world_handle_is_an_internal_compiler_error()
    {
        var catalog = new SdkWorldCatalog([World("RoomA")]);
        var missing = World("RoomB").Handle;

        var error = Assert.Throws<InternalCompilerError>(() => catalog.Resolve(missing));
        Assert.Contains("Unknown SceneAsset resource 'RoomB'", error.Message, StringComparison.Ordinal);
    }
}
