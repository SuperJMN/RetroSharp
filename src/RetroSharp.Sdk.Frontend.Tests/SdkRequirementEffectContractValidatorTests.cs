namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

public sealed class SdkRequirementEffectContractValidatorTests
{
    // A plugin's binding has no place in an author's file: one that names no factory of its package is a defect of the
    // plugin, not an error of the program.
    [Fact]
    public void A_plugin_binding_no_factory_of_its_package_declares_is_an_internal_error()
    {
        var program = new RetroSharpParser().Parse("[intrinsic(\"acme_play\")] extern void play(u8 sound);").Value;
        var effect = new SdkRequirementEffectMetadata(
            "acme_play",
            SdkRequirementEffectKind.FrameLocal,
            "Acme.Audio",
            [new SdkRequirementEffectBinding("sound", "acme_sound")]);

        var error = Assert.Throws<InternalCompilerError>(() => SdkRequirementEffectContractValidator.Validate(program, [effect], []));

        Assert.Contains("binds resourceId 'acme_sound'", error.Message, StringComparison.Ordinal);
    }

    // The externs are checked for a plugin's effects too, which no manifest load saw.
    [Fact]
    public void A_plugin_binding_of_a_parameter_its_extern_lacks_is_refused()
    {
        var program = new RetroSharpParser().Parse("[intrinsic(\"acme_play\")] extern void play(u8 sound);").Value;
        var effect = new SdkRequirementEffectMetadata(
            "acme_play",
            SdkRequirementEffectKind.FrameLocal,
            "Acme.Audio",
            [new SdkRequirementEffectBinding("missing", "acme_sound")]);
        var factory = new SdkResourceFactoryContract(
            "acme_sound",
            "Sound.Load",
            "SoundAsset",
            [new SdkResourceFactoryForm([new SdkResourceFactoryOperandContract("path", SdkResourceFactoryOperandRole.AssetPath)])],
            "Acme.Audio");

        var error = Assert.Throws<InvalidOperationException>(() => SdkRequirementEffectContractValidator.Validate(program, [effect], [factory]));

        Assert.Contains("binds unknown source parameter 'missing'", error.Message, StringComparison.Ordinal);
    }
}
