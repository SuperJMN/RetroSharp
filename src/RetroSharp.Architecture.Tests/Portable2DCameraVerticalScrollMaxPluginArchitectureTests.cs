namespace RetroSharp.Architecture.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class Portable2DCameraVerticalScrollMaxPluginArchitectureTests
{
    [Fact]
    public void Vertical_scroll_max_is_a_zero_operand_product_value_with_a_separate_limit_port()
    {
        var plugin = Portable2DPlugin.Create();
        var operation = plugin.Operations.Single(candidate => candidate.OperationId == Portable2DPlugin.CameraVerticalScrollMaxOperationId);

        Assert.Equal(SdkPluginReturnKind.U8, operation.ReturnKind);
        Assert.Equal(0, operation.RuntimeArity);
        Assert.Empty(operation.CompileTimeOperands);
        Assert.Equal([Portable2DPlugin.CameraVerticalScrollMaxCapabilityId], operation.RequiredCapabilities);
        Assert.Contains(plugin.Capabilities, capability => capability.CapabilityId == Portable2DPlugin.CameraVerticalScrollMaxCapabilityId);
        Assert.DoesNotContain("CameraVerticalScrollMax", Enum.GetNames<TargetIntrinsicOperation>());
        Assert.DoesNotContain(typeof(TargetIntrinsicDescriptor).GetMethods(), method => method.Name == "CameraVerticalScrollMax");

        var facade = File.ReadAllText(TestRepository.Path("sdk/RetroSharp.Portable2D/src/camera.rcs"));
        Assert.DoesNotContain("[intrinsic(\"camera_vertical_scroll_max\")]", facade, StringComparison.Ordinal);
        Assert.Contains("portable2d_camera_vertical_scroll_max()", facade, StringComparison.Ordinal);

        var limitHooks = plugin.TargetLoweringHooks
            .Where(hook => hook.OperationId == Portable2DPlugin.CameraVerticalScrollMaxOperationId)
            .OrderBy(hook => hook.TargetId, StringComparer.Ordinal)
            .ToArray();
        RegisteredTargets.AssertEveryTargetHas(limitHooks.Select(hook => hook.TargetId), "The camera vertical scroll max hook");
        Assert.All(limitHooks, hook => Assert.Equal([Portable2DPlugin.CameraVerticalScrollMaxCapabilityId], hook.ProvidedCapabilities));
        Assert.All(plugin.Operations.Where(candidate => candidate != operation), candidate =>
            Assert.DoesNotContain(Portable2DPlugin.CameraVerticalScrollMaxCapabilityId, candidate.RequiredCapabilities));
        Assert.All(plugin.TargetLoweringHooks.Where(hook => hook.OperationId != operation.OperationId), hook =>
            Assert.DoesNotContain(Portable2DPlugin.CameraVerticalScrollMaxCapabilityId, hook.ProvidedCapabilities));
    }
}
