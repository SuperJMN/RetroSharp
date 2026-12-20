namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Shared Z80-family lowering root for Portable2D (Game Boy, Master System, and Game Gear).
/// Portable2D's shared Z80 emitters write through
/// <see cref="RetroSharp.Z80Family.Lowering.IZ80FamilyCodeBuilder"/>.
/// </summary>
public static class Portable2DZ80FamilyLowering
{
    public const string ExtensionId = Portable2DLibrary.PluginId;
}
