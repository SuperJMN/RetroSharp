namespace RetroSharp.Architecture.Tests;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class Portable2DSfxPlayPluginArchitectureTests
{
    [Theory]
    [MemberData(nameof(RegisteredTargets.AudioTargets), MemberType = typeof(RegisteredTargets))]
    public void Sfx_play_is_a_product_descriptor_with_one_canonical_asset(string targetId)
    {
        var plugin = Portable2DPlugin.Create();
        var operation = Assert.Single(plugin.Operations, item => item.OperationId == Portable2DPlugin.SfxPlayOperationId);
        var hook = Assert.Single(plugin.TargetLoweringHooks, item => item.TargetId == targetId && item.OperationId == operation.OperationId);
        Assert.Equal(SdkPluginOperationCallKind.Statement, operation.CallKind);
        Assert.Equal(0, operation.RuntimeArity);
        Assert.Equal([new SdkPluginCompileTimeOperandDescriptor(0, SdkPluginOperandRole.AssetRef, "sfx_asset")], operation.CompileTimeOperands);
        Assert.Equal([Portable2DPlugin.SfxPlayCapabilityId], operation.RequiredCapabilities);
        Assert.Equal([Portable2DPlugin.SfxPlayCapabilityId], hook.ProvidedCapabilities);
        Assert.True(hook.ByLibraryEmitter);
    }

    [Fact]
    public void Sfx_play_facade_and_manifest_use_the_product_identity_without_a_legacy_fallback()
    {
        var root = TestRepository.Root();
        var facade = File.ReadAllText(Path.Combine(root, "sdk", "RetroSharp.Portable2D", "src", "sfx.rcs"));
        Assert.Contains("[intrinsic(\"RetroSharp.Portable2D.SfxPlay\")]", facade, StringComparison.Ordinal);
        Assert.DoesNotContain("[intrinsic(\"sfx_play\")]", facade, StringComparison.Ordinal);
        var manifest = File.ReadAllText(Path.Combine(root, "sdk", "RetroSharp.Portable2D", "retrosharp-library.json"));
        Assert.Contains("\"intrinsicId\": \"RetroSharp.Portable2D.SfxPlay\"", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("\"intrinsicId\": \"sfx_play\"", manifest, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(RegisteredTargets.AudioTargets), MemberType = typeof(RegisteredTargets))]
    public void Sfx_stop_is_a_product_descriptor_with_the_audio_stop_capability(string targetId)
    {
        var plugin = Portable2DPlugin.Create();
        var operation = Assert.Single(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.SfxStopOperationId);
        var hook = Assert.Single(plugin.TargetLoweringHooks, hook =>
            hook.TargetId == targetId && hook.OperationId == Portable2DPlugin.SfxStopOperationId);
        Assert.Equal([Portable2DPlugin.AudioStopCapabilityId], operation.RequiredCapabilities);
        Assert.Equal([Portable2DPlugin.AudioStopCapabilityId], hook.ProvidedCapabilities);
    }

}
