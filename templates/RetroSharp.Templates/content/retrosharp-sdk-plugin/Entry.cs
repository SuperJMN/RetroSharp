using RetroSharp.Sdk.Plugin;

public sealed class AcmeSdkEntryPoint : ISdkPluginEntryPoint
{
    private const string SdkId = "AcmeSdk";
    private const string TickOperation = "AcmeSdk.Tick";

    public SdkPluginDescriptor CreateDescriptor() => new(
        Id: SdkId,
        Version: "1.0.0",
        RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
        SourcePackage: new SdkPluginSourcePackageDescriptor(
            SdkId,
            """
            [intrinsic("AcmeSdk.Tick")]
            extern void acme_sdk_tick();
            """),
        ResourceDeclarations: [],
        Operations:
        [
            new SdkPluginOperationDescriptor(
                OperationId: TickOperation,
                ReturnKind: SdkPluginReturnKind.Void,
                RuntimeArity: 0,
                CallKind: SdkPluginOperationCallKind.Statement,
                CompileTimeOperands: [],
                RequiredCapabilities: []),
        ],
        Capabilities: [],
        Validators: [],
        TargetLoweringHooks:
        [
            new SdkPluginTargetLoweringDescriptor("gb", TickOperation, LowerGameBoyTick),
            new SdkPluginTargetLoweringDescriptor("nes", TickOperation, LowerNesTick),
        ],
        Compatibility: SdkPluginCompatibilityDescriptor.Unspecified);

    private static void LowerGameBoyTick(SdkPluginTargetLoweringContext context)
    {
        // Preserve AF; increment one dedicated demonstration WRAM byte.
        Emit(context, 0xF5, 0xFA, 0xFE, 0xCF, 0x3C, 0xEA, 0xFE, 0xCF, 0xF1);
    }

    private static void LowerNesTick(SdkPluginTargetLoweringContext context)
    {
        // Preserve flags; increment one dedicated demonstration RAM byte.
        Emit(context, 0x08, 0xEE, 0xFE, 0x07, 0x28);
    }

    private static void Emit(SdkPluginTargetLoweringContext context, params byte[] opcodes)
    {
        foreach (var opcode in opcodes)
        {
            context.Emitter.Emit(opcode);
        }
    }
}
