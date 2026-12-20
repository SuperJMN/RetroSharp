namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkPluginWordResultTests
{
    [Fact]
    public void Complete_word_plugin_results_preserve_257_and_ffff_in_hl()
    {
        var rom = GameBoyRomCompiler.CompileSource(Source, sdkPluginRegistry: Registry());

        Assert.True(ContainsSequence(rom, [0x21, 0x01, 0x01, 0x7D, 0xEA, 0x00, 0xC0, 0x7C, 0xEA, 0x01, 0xC0]),
            "A complete 257 result must remain in HL through the word store.");
        Assert.True(ContainsSequence(rom, [0x21, 0xFF, 0xFF, 0x7D, 0xEA, 0x02, 0xC0, 0x7C, 0xEA, 0x03, 0xC0]),
            "A complete FFFF result must remain in HL through the word store.");
    }

    [Fact]
    public void Complete_word_plugin_result_without_a_compatible_terminal_fails_before_its_hook()
    {
        var invoked = 0;
        var program = RetroSharp.GameBoy.GameBoyRomCompiler.PrepareVideoProgram(Portable2DFrontend.Instance, Source, null, null, null, Registry(() => invoked++));

        var exception = Assert.Throws<NotSupportedException>(() => PluginCallLowering.Preflight(
            program.MainBlock, program.Functions, program.TargetIntrinsics, program.ResourceDeclarations));

        Assert.Equal("The target integer result port does not support I16.", exception.Message);
        Assert.Equal(0, invoked);
    }

    private static SdkPluginRegistry Registry(Action? completeWordInvoked = null)
    {
        const string pluginId = "Test.Results";
        var operations = new[]
        {
            new SdkPluginOperationDescriptor("Test.Results.Word257", SdkPluginReturnKind.I16, 0, SdkPluginOperationCallKind.Value, [], []),
            new SdkPluginOperationDescriptor("Test.Results.WordFfff", SdkPluginReturnKind.I16, 0, SdkPluginOperationCallKind.Value, [], []),
        };
        var hooks = new[]
        {
            SdkPluginTargetLoweringDescriptor.Integer("gb", "Test.Results.Word257", context => { completeWordInvoked?.Invoke(); context.Result.EmitWord(0x0101); }, []),
            SdkPluginTargetLoweringDescriptor.Integer("gb", "Test.Results.WordFfff", context => context.Result.EmitWord(0xffff), []),
        };
        return new SdkPluginRegistry([new SdkPluginDescriptor(
            pluginId, "1.0", SdkPluginDescriptor.StaticCompilerAbi, new(pluginId, ""), [], operations, [], [], hooks,
            SdkPluginCompatibilityDescriptor.Unspecified)]);
    }

    private const string Source = """
        [intrinsic("Test.Results.Word257")] extern i16 word_257();
        [intrinsic("Test.Results.WordFfff")] extern i16 word_ffff();
        void Main() {
            i16 above = word_257();
            i16 minusOne = word_ffff();
        }
        """;
}
