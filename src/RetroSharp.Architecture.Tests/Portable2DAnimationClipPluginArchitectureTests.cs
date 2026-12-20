namespace RetroSharp.Architecture.Tests;

using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class Portable2DAnimationClipPluginArchitectureTests
{
    [Fact]
    public void Animation_clip_contract_is_owned_by_the_external_portable2d_plugin()
    {
        var plugin = Portable2DPlugin.Create();
        var resource = Assert.Single(plugin.ResourceDeclarations, resource => resource.ResourceId == Portable2DPlugin.AnimationClipResourceId);

        Assert.Equal(("Animation.Clip", "AnimationClip"), (resource.Factory, resource.DeclarationType));
        var form = Assert.Single(resource.Forms);
        Assert.Equal(("firstFrame", "frameDurations"), (form.Operands[0].Name, form.Operands[1].Name));
        Assert.True(form.Operands[1].IsVariadic);

        var root = TestRepository.Root();
        foreach (var path in new[]
                 {
                     "src/RetroSharp.Sdk.CompilerModel/Sdk/SdkResourceFactoryContract.cs",
                     "src/RetroSharp.Sdk.CompilerModel/Sdk/SdkResourceDeclarationDescriptor.cs",
                     "src/RetroSharp.Sdk.Frontend/SdkResourceBinder.cs",
                 })
        {
            var source = File.ReadAllText(Path.Combine(root, path));
            Assert.DoesNotContain("AnimationClipDeclaration", source, StringComparison.Ordinal);
            Assert.DoesNotContain("case \"animation_clip\"", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Animation_frame_is_a_namespaced_value_contract()
    {
        var plugin = Portable2DPlugin.Create();
        var operation = Assert.Single(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.AnimationFrameOperationId);
        Assert.Equal(SdkPluginReturnKind.U8, operation.ReturnKind);
        Assert.Equal(SdkPluginOperationCallKind.Value, operation.CallKind);
        Assert.Equal(1, operation.RuntimeArity);
        Assert.Equal(new SdkPluginCompileTimeOperandDescriptor(0, SdkPluginOperandRole.AssetRef, Portable2DPlugin.AnimationClipResourceId), Assert.Single(operation.CompileTimeOperands));
        Assert.Equal(SdkPluginRequirementEffectKind.ImmutableAffinity, operation.Effect.RequirementEffect!.Kind);
        Assert.Equal(new SdkPluginRequirementBinding("name", Portable2DPlugin.AnimationClipResourceId), Assert.Single(operation.Effect.RequirementEffect.Bindings));
        RegisteredTargets.AssertEveryTargetHas(plugin.TargetLoweringHooks.Where(hook => hook.OperationId == operation.OperationId).Select(hook => hook.TargetId), "The animation frame hook");

        var root = TestRepository.Root();
        string[] paths =
        [
            "src/RetroSharp.Sdk.CompilerModel/Sdk/TargetIntrinsicCatalog.cs",
            "src/RetroSharp.GameBoy/GameBoyTarget.cs",
            "src/RetroSharp.NES/NesTarget.cs",
            .. ArchitecturePhysicalAssertions.Portable2DAnalysisFiles(),
            "src/RetroSharp.Z80Family/LanguageCore/Z80FamilyLanguageCompiler.Expressions.cs",
            "src/RetroSharp.GameBoy/GameBoyRuntimeCompiler.TargetLowering.cs",
            "src/RetroSharp.NES/NesRuntimeCompiler.Calls.cs",
        ];
        foreach (var path in paths)
        {
            Assert.DoesNotContain("ReadAnimationFrame", File.ReadAllText(Path.Combine(root, path)), StringComparison.Ordinal);
        }
    }
}
