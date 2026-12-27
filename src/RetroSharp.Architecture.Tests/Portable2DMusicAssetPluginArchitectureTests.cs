namespace RetroSharp.Architecture.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class Portable2DMusicAssetPluginArchitectureTests
{
    [Theory]
    [MemberData(nameof(RegisteredTargets.AudioTargets), MemberType = typeof(RegisteredTargets))]
    public void Music_play_is_a_product_descriptor_with_one_canonical_asset(string targetId)
    {
        var plugin = Portable2DPlugin.Create();
        var operation = Assert.Single(plugin.Operations, item => item.OperationId == Portable2DPlugin.MusicPlayOperationId);
        var hook = Assert.Single(plugin.TargetLoweringHooks, item => item.TargetId == targetId && item.OperationId == operation.OperationId);
        Assert.Equal(SdkPluginOperationCallKind.Statement, operation.CallKind);
        Assert.Equal(0, operation.RuntimeArity);
        Assert.Equal([new SdkPluginCompileTimeOperandDescriptor(0, SdkPluginOperandRole.AssetRef, Portable2DPlugin.MusicAssetResourceId)], operation.CompileTimeOperands);
        Assert.Equal([Portable2DPlugin.MusicPlayCapabilityId], operation.RequiredCapabilities);
        Assert.Equal([Portable2DPlugin.MusicPlayCapabilityId], hook.ProvidedCapabilities);
        Assert.True(hook.ByLibraryEmitter);
    }

    [Fact]
    public void Music_asset_contract_is_product_owned_without_a_compiler_builtin_fallback()
    {
        var plugin = Portable2DPlugin.Create();
        var music = Assert.Single(plugin.ResourceDeclarations, resource => resource.ResourceId == Portable2DPlugin.MusicAssetResourceId);

        Assert.Equal(("Music.Asset", "MusicAsset"), (music.Factory, music.DeclarationType));

        var root = TestRepository.Root();
        foreach (var path in new[]
                 {
                     "src/RetroSharp.Sdk.CompilerModel/Sdk/SdkResourceDeclarationDescriptor.cs",
                     "src/RetroSharp.Sdk.Frontend/SdkResourceBinder.cs",
                 })
        {
            var source = File.ReadAllText(Path.Combine(root, path));
            Assert.DoesNotContain("MusicAssetDeclaration", source, StringComparison.Ordinal);
        }
    }
}
