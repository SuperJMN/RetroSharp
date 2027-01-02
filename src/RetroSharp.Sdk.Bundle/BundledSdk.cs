namespace RetroSharp.Sdk.Bundle;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// Pairs each machine's frontend policy with the extensions selected for this build. A compiler-only
/// installation uses the same pairs when the project supplies the plugin itself.
/// </summary>
public static class BundledSdk
{
    public static (ITargetFrontend Frontend, RetroSharp.MegaDrive.MegaDriveMachineExtension? Extension) ForMegaDrive(SdkPluginRegistry plugins) =>
        (Portable2D.MegaDrive.Portable2DMegaDriveLowering.Frontend, Portable2DLibrary.IsActiveIn(plugins) ? new Portable2D.MegaDrive.Portable2DMegaDriveLowering() : null);

    public const string PluginId = Portable2DLibrary.PluginId;

    public static (ITargetFrontend Frontend, MachineExtensionSet<GameBoyMachineExtension> Extensions) ForGameBoy(SdkPluginRegistry plugins) =>
        (Portable2DGameBoyExtension.Frontend, Portable2DGameBoyLowering.ForPlugins(plugins));

    public static (ITargetFrontend Frontend, MachineExtensionSet<MasterSystemMachineExtension> Extensions) ForMasterSystem(SdkPluginRegistry plugins) =>
        (Portable2DMasterSystemExtension.Frontend, Portable2DMasterSystemLowering.ForPlugins(plugins));

    public static (ITargetFrontend Frontend, MachineExtensionSet<NesMachineExtension> Extensions) ForNes(SdkPluginRegistry plugins) =>
        (Portable2DNesExtension.Frontend, Portable2DNesLowering.ForPlugins(plugins));
}
