namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class NesSdkPluginIntegrationTests
{
    [Fact]
    public void Target_without_plugin_opt_in_fails_before_lowering()
    {
        var lowered = new List<SdkPluginTargetLoweringContext>();
        var registry = SdkPluginRegistry.Empty.Register(PlatformerPlugin(lowered.Add));

        var exception = DiagnosticAssert.ThrowsCode(() =>
            ExplicitPortable2DTestHost.Nes.CompileSource(Source, sdkPluginRegistry: registry), RetroSharp.Core.DiagnosticCodes.ExternIntrinsicDeclaration);

        Assert.Equal(
            "Target 'nes' does not support SDK plugin feature 'RetroSharp.Platformer2D.TouchProbe' on extern function 'platformer2d_touch_probe'.",
            exception.Message);
        Assert.Empty(lowered);
    }

    private const string Source =
        """
        import RetroSharp.Platformer2D;

        void Main()
        {
            Platformer.TouchProbe();
        }
        """;

    private static SdkPluginDescriptor PlatformerPlugin(Action<SdkPluginTargetLoweringContext> lower, bool provideCapability = true)
    {
        return new SdkPluginDescriptor(
            Id: "RetroSharp.Platformer2D",
            Version: "0.1.0",
            RequiredCompilerAbi: "sdk-plugin-static-v2",
            SourcePackage: new SdkPluginSourcePackageDescriptor(
                ImportPath: "RetroSharp.Platformer2D",
                Source:
                    """
                    [intrinsic("RetroSharp.Platformer2D.TouchProbe")]
                    extern void platformer2d_touch_probe();

                    static class Platformer
                    {
                        static inline void TouchProbe()
                        {
                            platformer2d_touch_probe();
                        }
                    }
                    """),
            ResourceDeclarations: [],
            Operations:
            [
                new SdkPluginOperationDescriptor(
                    OperationId: "RetroSharp.Platformer2D.TouchProbe",
                    ReturnKind: SdkPluginReturnKind.Void,
                    RuntimeArity: 0,
                    CallKind: SdkPluginOperationCallKind.Statement,
                    CompileTimeOperands: [],
                    RequiredCapabilities: ["RetroSharp.Platformer2D.CollisionProbe"]),
            ],
            Capabilities:
            [
                new SdkPluginCapabilityDescriptor("RetroSharp.Platformer2D.CollisionProbe"),
            ],
            Validators:
            [
                new SdkPluginValidatorDescriptor("RetroSharp.Platformer2D.TouchProbe", _ => { }),
            ],
            TargetLoweringHooks:
            [
                new SdkPluginTargetLoweringDescriptor(
                    "gb",
                    "RetroSharp.Platformer2D.TouchProbe",
                    lower,
                    ProvidedCapabilities: provideCapability ? ["RetroSharp.Platformer2D.CollisionProbe"] : []),
            ],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified);
    }
}
