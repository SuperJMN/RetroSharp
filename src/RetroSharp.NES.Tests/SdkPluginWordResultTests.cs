namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkPluginWordResultTests
{
    [Fact]
    public void Complete_word_plugin_results_preserve_257_and_ffff_in_a_x()
    {
        var prg = NesRomCompiler.CompileSource(Source, sdkPluginRegistry: Registry()).Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA9, 0x01, 0xA2, 0x01, 0x85, 0x00, 0x86, 0x01]),
            "A complete 257 result must remain in A:X through the word store.");
        Assert.True(ContainsSequence(prg, [0xA9, 0xFF, 0xA2, 0xFF, 0x85, 0x02, 0x86, 0x03]),
            "A complete FFFF result must remain in A:X through the word store.");
    }

    private static SdkPluginRegistry Registry()
    {
        const string pluginId = "Test.Results";
        var operations = new[]
        {
            new SdkPluginOperationDescriptor("Test.Results.Word257", SdkPluginReturnKind.I16, 0, SdkPluginOperationCallKind.Value, [], []),
            new SdkPluginOperationDescriptor("Test.Results.WordFfff", SdkPluginReturnKind.I16, 0, SdkPluginOperationCallKind.Value, [], []),
        };
        var hooks = new[]
        {
            SdkPluginTargetLoweringDescriptor.Integer("nes", "Test.Results.Word257", context => context.Result.EmitWord(0x0101), []),
            SdkPluginTargetLoweringDescriptor.Integer("nes", "Test.Results.WordFfff", context => context.Result.EmitWord(0xffff), []),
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
