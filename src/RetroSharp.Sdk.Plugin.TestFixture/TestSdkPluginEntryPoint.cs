namespace RetroSharp.Sdk.Plugin.TestFixture;

using RetroSharp.Sdk.Plugin;

public enum TestSdkPluginMode
{
    Success,
    ConstructionFailure,
    DescriptorFailure,
    DescriptorContractViolation,
    IncompatibleCompilerAbi,
}

public static class TestSdkPluginFixture
{
    // The fixture is loaded from bytes into a fresh private ALC on every load, so its static fields are never the
    // test's. A named thread data slot lives in CoreLib, shared by every ALC, and holds a value per thread: the loader
    // runs the entry point on the calling test's thread, so a test sets the mode only for itself. The slot holds an
    // int: each ALC has its own TestSdkPluginMode type, so a boxed enum would not match across them.
    private static readonly LocalDataStoreSlot ModeSlot = Thread.GetNamedDataSlot("RetroSharp.TestPlugin.Mode");

    public static TestSdkPluginMode Mode
    {
        get => Thread.GetData(ModeSlot) is int mode ? (TestSdkPluginMode)mode : TestSdkPluginMode.Success;
        set => Thread.SetData(ModeSlot, (int)value);
    }
}

public sealed class TestSdkPluginEntryPoint : ISdkPluginEntryPoint
{
    public const string PluginId = "RetroSharp.TestPlugin";
    public const string OperationId = "RetroSharp.TestPlugin.Ping";

    public TestSdkPluginEntryPoint()
    {
        if (TestSdkPluginFixture.Mode == TestSdkPluginMode.ConstructionFailure)
        {
            throw new InvalidOperationException("Deliberate test fixture construction failure.");
        }
    }

    public SdkPluginDescriptor CreateDescriptor()
    {
        return TestSdkPluginFixture.Mode switch
        {
            TestSdkPluginMode.DescriptorFailure =>
                throw new InvalidOperationException("Deliberate test fixture descriptor failure."),
            TestSdkPluginMode.DescriptorContractViolation =>
                throw new SdkPluginContractException("Deliberate contract violation."),
            TestSdkPluginMode.IncompatibleCompilerAbi => Create("unsupported-test-abi"),
            _ => Create(SdkPluginDescriptor.StaticCompilerAbi),
        };
    }

    private static SdkPluginDescriptor Create(string compilerAbi)
    {
        return new SdkPluginDescriptor(
            Id: PluginId,
            Version: "1.0.0-test",
            RequiredCompilerAbi: compilerAbi,
            SourcePackage: new SdkPluginSourcePackageDescriptor(
                ImportPath: PluginId,
                Source: """
                    [intrinsic("RetroSharp.TestPlugin.Ping")]
                    extern void test_plugin_ping();

                    static class TestPlugin
                    {
                        static inline void Ping()
                        {
                            test_plugin_ping();
                        }
                    }
                    """),
            ResourceDeclarations: [],
            Operations:
            [
                new SdkPluginOperationDescriptor(
                    OperationId,
                    SdkPluginReturnKind.Void,
                    RuntimeArity: 0,
                    SdkPluginOperationCallKind.Statement,
                    CompileTimeOperands: [],
                    RequiredCapabilities: []),
            ],
            Capabilities: [],
            Validators: [],
            TargetLoweringHooks:
            [
                new SdkPluginTargetLoweringDescriptor(
                    TargetId: "gb",
                    OperationId,
                    context => context.Emitter.Emit(0x00)),
            ],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified);
    }
}

internal static class HiddenEntryPointContainer
{
    public sealed class HiddenSdkPluginEntryPoint : ISdkPluginEntryPoint
    {
        public SdkPluginDescriptor CreateDescriptor() => new TestSdkPluginEntryPoint().CreateDescriptor();
    }
}

public sealed class OpenGenericSdkPluginEntryPoint<T> : ISdkPluginEntryPoint
{
    public SdkPluginDescriptor CreateDescriptor() => new TestSdkPluginEntryPoint().CreateDescriptor();
}
