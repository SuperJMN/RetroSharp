namespace RetroSharp.Architecture.Tests;

using RetroSharp.GameBoy;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class Portable2DCameraAabbHitTopPluginArchitectureTests
{
    [Fact]
    public void Camera_aabb_hit_top_has_no_central_intrinsic_catalog_factory_or_collector_fallback()
    {
        Assert.DoesNotContain("CameraAabbHitTop", Enum.GetNames<TargetIntrinsicOperation>());
        Assert.DoesNotContain(typeof(TargetIntrinsicDescriptor).GetMethods(), method => method.Name == "CameraAabbHitTop");

        foreach (var intrinsic in new[] { "camera_aabb_hit_top", Portable2DPlugin.CameraAabbHitTopOperationId })
        {
            Assert.False(GameBoyTarget.Intrinsics.TryResolve(intrinsic, out _));
            Assert.False(NesTarget.Intrinsics.TryResolve(intrinsic, out _));
        }

        var collector = ArchitecturePhysicalAssertions.Portable2DAnalysisSource();
        Assert.DoesNotContain("case TargetIntrinsicOperation.CameraAabbHitTop", collector, StringComparison.Ordinal);
    }
}
