namespace RetroSharp.Sdk.Plugin;

public sealed record SdkPluginValidationContext
{
    public SdkPluginValidationContext(
        string TargetId,
        SdkPluginOperationDescriptor Operation,
        IReadOnlyList<SdkPluginRuntimeOperand> RuntimeOperands,
        IReadOnlyList<SdkPluginCompileTimeOperand> CompileTimeOperands)
    {
        this.TargetId = TargetId;
        this.Operation = Operation;
        this.RuntimeOperands = SdkPluginOperationDescriptor.Snapshot(RuntimeOperands);
        this.CompileTimeOperands = SdkPluginOperationDescriptor.Snapshot(CompileTimeOperands);
    }

    public string TargetId { get; }
    public SdkPluginOperationDescriptor Operation { get; }
    public IReadOnlyList<SdkPluginRuntimeOperand> RuntimeOperands { get; }
    public IReadOnlyList<SdkPluginCompileTimeOperand> CompileTimeOperands { get; }
}

public sealed record SdkPluginValidatorDescriptor(string FeatureId, Action<SdkPluginValidationContext> Validate);
