namespace RetroSharp.Sdk.Plugin.TestFixture.Multiple;

using RetroSharp.Sdk.Plugin;

public sealed class FirstSdkPluginEntryPoint : ISdkPluginEntryPoint
{
    public SdkPluginDescriptor CreateDescriptor() => Create("Test.Multiple.First");

    private static SdkPluginDescriptor Create(string id) => new(
        id,
        "1.0.0-test",
        SdkPluginDescriptor.StaticCompilerAbi,
        new SdkPluginSourcePackageDescriptor(id, ""),
        [], [], [], [], [],
        SdkPluginCompatibilityDescriptor.Unspecified);
}

public sealed class SecondSdkPluginEntryPoint : ISdkPluginEntryPoint
{
    public SdkPluginDescriptor CreateDescriptor() => new(
        "Test.Multiple.Second",
        "1.0.0-test",
        SdkPluginDescriptor.StaticCompilerAbi,
        new SdkPluginSourcePackageDescriptor("Test.Multiple.Second", ""),
        [], [], [], [], [],
        SdkPluginCompatibilityDescriptor.Unspecified);
}
