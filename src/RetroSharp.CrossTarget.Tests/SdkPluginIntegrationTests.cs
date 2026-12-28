namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkPluginIntegrationTests
{
    [Fact]
    public void Game_boy_compiles_platformer2d_plugin_operation_through_target_hook()
    {
        var lowered = new List<SdkPluginTargetLoweringContext>();
        var registry = SdkPluginRegistry.Empty.Register(PlatformerPlugin(context =>
        {
            context.Emitter.Emit(0x3E, 0x42);
            lowered.Add(context);
        }));

        var rom = ExplicitPortable2DTestHost.GameBoy.CompileSource(Source, sdkPluginRegistry: registry);

        Assert.Equal(32 * 1024, rom.Length);
        Assert.True(
            ContainsSequence(rom, [0x3E, 0x42]),
            "Plugin hook did not emit its Game Boy instruction bytes.");
        var context = Assert.Single(lowered);
        Assert.Equal("gb", context.TargetId);
        Assert.Equal("RetroSharp.Platformer2D.TouchProbe", context.Operation.OperationId);
        Assert.Empty(context.RuntimeOperands);
        Assert.Empty(context.CompileTimeOperands);
    }

    private const string Source =
        """
        import RetroSharp.Platformer2D;

        void Main()
        {
            Platformer.TouchProbe();
        }
        """;

    [Fact]
    public void Game_boy_rejects_plugin_operation_when_target_hook_omits_required_capability()
    {
        var lowered = new List<SdkPluginTargetLoweringContext>();
        var registry = SdkPluginRegistry.Empty.Register(PlatformerPlugin(lowered.Add, provideCapability: false));

        var exception = DiagnosticAssert.ThrowsCode(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSource(Source, sdkPluginRegistry: registry), RetroSharp.Core.DiagnosticCodes.ExternIntrinsicDeclaration);

        Assert.Equal(
            "Target 'gb' does not provide SDK plugin capability 'RetroSharp.Platformer2D.CollisionProbe' required by feature 'RetroSharp.Platformer2D.TouchProbe' on extern function 'platformer2d_touch_probe'.",
            exception.Message);
        Assert.Empty(lowered);
    }

    [Fact]
    public void Plugin_validator_rejects_invalid_compile_time_operand_before_lowering()
    {
        var lowered = new List<SdkPluginTargetLoweringContext>();
        var registry = SdkPluginRegistry.Empty.Register(ClampPlugin(lowered.Add));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSource(ClampSource(9), sdkPluginRegistry: registry));

        Assert.Equal(
            "SDK plugin feature 'RetroSharp.Platformer2D.ClampProbe' rejects collision slot 9; valid range is 0..3.",
            exception.Message);
        Assert.Empty(lowered);
    }

    [Fact]
    public void A_validator_that_breaks_the_plugin_contract_is_an_internal_error_naming_the_plugin()
    {
        var registry = SdkPluginRegistry.Empty.Register(ClampPlugin(_ => { }, validate: _ => throw new SdkPluginContractException("operand shape")));

        var error = Assert.Throws<InternalCompilerError>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSource(ClampSource(2), sdkPluginRegistry: registry));

        Assert.Equal("SDK plugin 'RetroSharp.Platformer2D' broke the plugin API's contract: operand shape", error.Message);
    }

    [Fact]
    public void A_lowering_hook_that_breaks_the_plugin_contract_is_an_internal_error_naming_the_plugin()
    {
        var registry = SdkPluginRegistry.Empty.Register(ClampPlugin(_ => throw new SdkPluginContractException("requires folded flags")));

        var error = Assert.Throws<InternalCompilerError>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSource(ClampSource(2), sdkPluginRegistry: registry));

        Assert.Equal("SDK plugin 'RetroSharp.Platformer2D' broke the plugin API's contract: requires folded flags", error.Message);
    }

    [Fact]
    public void Plugin_validator_accepts_valid_compile_time_operand()
    {
        var lowered = new List<SdkPluginTargetLoweringContext>();
        var registry = SdkPluginRegistry.Empty.Register(ClampPlugin(lowered.Add));

        var rom = ExplicitPortable2DTestHost.GameBoy.CompileSource(ClampSource(2), sdkPluginRegistry: registry);

        Assert.Equal(32 * 1024, rom.Length);
        var context = Assert.Single(lowered);
        var operand = Assert.Single(context.CompileTimeOperands);
        Assert.Equal(2, operand.Constant);
    }

    private static string ClampSource(int slot) =>
        $$"""
        import RetroSharp.Platformer2D;

        void Main()
        {
            Platformer.ClampProbe({{slot}});
        }
        """;

    private static SdkPluginDescriptor ClampPlugin(Action<SdkPluginTargetLoweringContext> lower, Action<SdkPluginValidationContext>? validate = null)
    {
        return new SdkPluginDescriptor(
            Id: "RetroSharp.Platformer2D",
            Version: "0.1.0",
            RequiredCompilerAbi: "sdk-plugin-static-v2",
            SourcePackage: new SdkPluginSourcePackageDescriptor(
                ImportPath: "RetroSharp.Platformer2D",
                Source:
                    """
                    [intrinsic("RetroSharp.Platformer2D.ClampProbe")]
                    extern void platformer2d_clamp_probe(i16 slot);

                    static class Platformer
                    {
                        static inline void ClampProbe(i16 slot)
                        {
                            platformer2d_clamp_probe(slot);
                        }
                    }
                    """),
            ResourceDeclarations: [],
            Operations:
            [
                new SdkPluginOperationDescriptor(
                    OperationId: "RetroSharp.Platformer2D.ClampProbe",
                    ReturnKind: SdkPluginReturnKind.Void,
                    RuntimeArity: 0,
                    CallKind: SdkPluginOperationCallKind.Statement,
                    CompileTimeOperands: [new SdkPluginCompileTimeOperandDescriptor(0, SdkPluginOperandRole.ConstPaletteSlot)],
                    RequiredCapabilities: ["RetroSharp.Platformer2D.CollisionProbe"]),
            ],
            Capabilities:
            [
                new SdkPluginCapabilityDescriptor("RetroSharp.Platformer2D.CollisionProbe"),
            ],
            Validators:
            [
                new SdkPluginValidatorDescriptor("RetroSharp.Platformer2D.ClampProbe", validate ?? (context =>
                {
                    var slot = context.CompileTimeOperands[0].Constant;
                    if (slot is < 0 or > 3)
                    {
                        throw new InvalidOperationException(
                            $"SDK plugin feature 'RetroSharp.Platformer2D.ClampProbe' rejects collision slot {slot}; valid range is 0..3.");
                    }
                })),
            ],
            TargetLoweringHooks:
            [
                new SdkPluginTargetLoweringDescriptor(
                    "gb",
                    "RetroSharp.Platformer2D.ClampProbe",
                    lower,
                    ProvidedCapabilities: ["RetroSharp.Platformer2D.CollisionProbe"]),
            ],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified);
    }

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
