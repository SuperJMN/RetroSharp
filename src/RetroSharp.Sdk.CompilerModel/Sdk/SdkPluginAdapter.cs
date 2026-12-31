namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;

/// <summary>Translates the plugin authoring contract at the compiler-owned target boundary.</summary>
public static class SdkPluginAdapter
{
    public static TargetIntrinsicReturnKind ToTargetReturnKind(SdkPluginReturnKind returnKind) => returnKind switch
    {
        SdkPluginReturnKind.Void => TargetIntrinsicReturnKind.Void,
        SdkPluginReturnKind.Bool => TargetIntrinsicReturnKind.Bool,
        SdkPluginReturnKind.U8 => TargetIntrinsicReturnKind.U8,
        SdkPluginReturnKind.I16 => TargetIntrinsicReturnKind.I16,
        SdkPluginReturnKind.Unsigned => TargetIntrinsicReturnKind.Unsigned,
        _ => throw new InternalCompilerError($"Unsupported SDK plugin return kind '{returnKind}'."),
    };

    public static TargetIntrinsicCompileTimeOperand ToTargetOperand(SdkPluginCompileTimeOperandDescriptor operand) =>
        new(operand.Slot, ToTargetOperandRole(operand.Role), operand.ExpectedResourceId);

    public static SdkPluginCompileTimeOperand ToPluginOperand(int slot, TargetIntrinsicOperandRole role, string? identifier, int? constant) =>
        new(slot, ToPluginOperandRole(role), identifier, constant);

    private static TargetIntrinsicOperandRole ToTargetOperandRole(SdkPluginOperandRole role) => role switch
    {
        SdkPluginOperandRole.AssetRef => TargetIntrinsicOperandRole.AssetRef,
        SdkPluginOperandRole.ConstPaletteSlot => TargetIntrinsicOperandRole.ConstPaletteSlot,
        SdkPluginOperandRole.EnumFlags => TargetIntrinsicOperandRole.EnumFlags,
        SdkPluginOperandRole.FoldedConstant => TargetIntrinsicOperandRole.FoldedConstant,
        _ => throw new InternalCompilerError($"Unsupported SDK plugin operand role '{role}'."),
    };

    private static SdkPluginOperandRole ToPluginOperandRole(TargetIntrinsicOperandRole role) => role switch
    {
        TargetIntrinsicOperandRole.AssetRef => SdkPluginOperandRole.AssetRef,
        TargetIntrinsicOperandRole.ConstPaletteSlot => SdkPluginOperandRole.ConstPaletteSlot,
        TargetIntrinsicOperandRole.EnumFlags => SdkPluginOperandRole.EnumFlags,
        TargetIntrinsicOperandRole.FoldedConstant => SdkPluginOperandRole.FoldedConstant,
        _ => throw new InternalCompilerError($"Unsupported target intrinsic operand role '{role}'."),
    };
}
