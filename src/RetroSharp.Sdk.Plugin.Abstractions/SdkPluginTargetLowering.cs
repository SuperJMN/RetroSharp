namespace RetroSharp.Sdk.Plugin;

/// <summary>Emits a <c>u8</c> or <c>i16</c> result, as its operation declares, at the authored expression through the
/// target's integer result port.</summary>
public sealed record SdkPluginIntegerLoweringContext
{
    public SdkPluginIntegerLoweringContext(
        string TargetId,
        SdkPluginOperationDescriptor Operation,
        IReadOnlyList<SdkPluginCompileTimeOperand> CompileTimeOperands,
        IReadOnlyList<SdkPluginRuntimeOperand>? RuntimeOperands = null,
        SdkPluginIntegerResultTargetPort? Result = null)
    {
        this.TargetId = TargetId;
        this.Operation = Operation;
        this.CompileTimeOperands = SdkPluginOperationDescriptor.Snapshot(CompileTimeOperands);
        this.RuntimeOperands = SdkPluginOperationDescriptor.Snapshot(RuntimeOperands ?? []);
        this.Result = (Result ?? new SdkPluginIntegerResultTargetPort()).For(Operation.ReturnKind);
    }

    public string TargetId { get; }
    public SdkPluginOperationDescriptor Operation { get; }
    public IReadOnlyList<SdkPluginCompileTimeOperand> CompileTimeOperands { get; }
    public IReadOnlyList<SdkPluginRuntimeOperand> RuntimeOperands { get; }
    public SdkPluginIntegerResultTargetPort Result { get; }
}

public sealed record SdkPluginTargetLoweringContext
{
    public SdkPluginTargetLoweringContext(
        string TargetId,
        SdkPluginOperationDescriptor Operation,
        IReadOnlyList<SdkPluginRuntimeOperand> RuntimeOperands,
        IReadOnlyList<SdkPluginCompileTimeOperand> CompileTimeOperands,
        SdkPluginTargetEmitter Emitter)
    {
        this.TargetId = TargetId;
        this.Operation = Operation;
        this.RuntimeOperands = SdkPluginOperationDescriptor.Snapshot(RuntimeOperands);
        this.CompileTimeOperands = SdkPluginOperationDescriptor.Snapshot(CompileTimeOperands);
        this.Emitter = Emitter;
    }

    public string TargetId { get; }
    public SdkPluginOperationDescriptor Operation { get; }
    public IReadOnlyList<SdkPluginRuntimeOperand> RuntimeOperands { get; }
    public IReadOnlyList<SdkPluginCompileTimeOperand> CompileTimeOperands { get; }
    public SdkPluginTargetEmitter Emitter { get; }
}

public sealed record SdkPluginTargetEmitter(Action<IReadOnlyList<byte>> EmitBytes)
{
    public void Emit(params byte[] bytes) => EmitBytes(Array.AsReadOnly(bytes.ToArray()));
}

/// <summary>
/// How a target lowers one of the plugin's operations: through a hook of the plugin (a statement's
/// <see cref="Lower"/> or a value's <see cref="LowerInteger"/>), or, when <see cref="ByLibraryEmitter"/> is set, through
/// the library's own compile-time emitter (ADR 0019 D4), which the target reaches and the plugin does not. Either way
/// the descriptor says the target supports the operation and which capabilities it provides.
/// </summary>
public sealed record SdkPluginTargetLoweringDescriptor
{
    public static SdkPluginTargetLoweringDescriptor Integer(
        string TargetId,
        string OperationId,
        Action<SdkPluginIntegerLoweringContext> lower,
        IReadOnlyList<string> ProvidedCapabilities) =>
        new(TargetId, OperationId, ProvidedCapabilities) { LowerInteger = lower ?? throw new ArgumentNullException(nameof(lower)) };

    /// <summary>The target lowers the operation with the library's own compile-time emitter; the plugin has no hook for it.</summary>
    public static SdkPluginTargetLoweringDescriptor LibraryEmitter(
        string TargetId,
        string OperationId,
        IReadOnlyList<string> ProvidedCapabilities) =>
        new(TargetId, OperationId, ProvidedCapabilities) { ByLibraryEmitter = true };

    public SdkPluginTargetLoweringDescriptor(
        string TargetId,
        string OperationId,
        Action<SdkPluginTargetLoweringContext> Lower,
        IReadOnlyList<string>? ProvidedCapabilities = null)
        : this(TargetId, OperationId, ProvidedCapabilities ?? []) =>
        this.Lower = Lower;

    private SdkPluginTargetLoweringDescriptor(string TargetId, string OperationId, IReadOnlyList<string> ProvidedCapabilities)
    {
        this.TargetId = TargetId;
        this.OperationId = OperationId;
        this.ProvidedCapabilities = SdkPluginOperationDescriptor.Snapshot(ProvidedCapabilities
            .Where(capability => !string.IsNullOrWhiteSpace(capability))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal));
    }

    public string TargetId { get; }
    public string OperationId { get; }
    public Action<SdkPluginTargetLoweringContext> Lower { get; } = _ => throw new SdkPluginContractException("A specialized hook cannot emit a generic statement.");
    public Action<SdkPluginIntegerLoweringContext>? LowerInteger { get; private init; }
    public bool ByLibraryEmitter { get; private init; }
    public IReadOnlyList<string> ProvidedCapabilities { get; }
}
