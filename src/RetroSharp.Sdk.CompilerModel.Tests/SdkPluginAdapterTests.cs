namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkPluginAdapterTests
{
    [Theory]
    [InlineData(SdkPluginReturnKind.Void, TargetIntrinsicReturnKind.Void)]
    [InlineData(SdkPluginReturnKind.Bool, TargetIntrinsicReturnKind.Bool)]
    [InlineData(SdkPluginReturnKind.U8, TargetIntrinsicReturnKind.U8)]
    [InlineData(SdkPluginReturnKind.I16, TargetIntrinsicReturnKind.I16)]
    [InlineData(SdkPluginReturnKind.Unsigned, TargetIntrinsicReturnKind.Unsigned)]
    public void Adapter_maps_every_plugin_return_kind(SdkPluginReturnKind pluginKind, TargetIntrinsicReturnKind targetKind) =>
        Assert.Equal(targetKind, SdkPluginAdapter.ToTargetReturnKind(pluginKind));

    [Theory]
    [InlineData(SdkPluginOperandRole.AssetRef, TargetIntrinsicOperandRole.AssetRef)]
    [InlineData(SdkPluginOperandRole.ConstPaletteSlot, TargetIntrinsicOperandRole.ConstPaletteSlot)]
    [InlineData(SdkPluginOperandRole.EnumFlags, TargetIntrinsicOperandRole.EnumFlags)]
    [InlineData(SdkPluginOperandRole.FoldedConstant, TargetIntrinsicOperandRole.FoldedConstant)]
    public void Adapter_maps_every_plugin_operand_role(SdkPluginOperandRole pluginRole, TargetIntrinsicOperandRole targetRole)
    {
        var target = SdkPluginAdapter.ToTargetOperand(new(2, pluginRole, "Test.Plugin.Asset"));
        var plugin = SdkPluginAdapter.ToPluginOperand(2, targetRole, "asset", 4);

        Assert.Equal(new TargetIntrinsicCompileTimeOperand(2, targetRole, "Test.Plugin.Asset"), target);
        Assert.Equal(new SdkPluginCompileTimeOperand(2, pluginRole, "asset", 4), plugin);
    }
}
