namespace RetroSharp.Sdk.Plugin;

public enum SdkPluginOperationCallKind
{
    Statement,
    Value,
}

/// <summary>The language type of an operation's result: a <c>bool</c> or <c>u8</c> leaves a byte the target widens as it widens
/// any byte, an <c>i16</c> a complete word, and an unsigned integer the one of the two that the type its extern declares takes,
/// <c>u8</c> or <c>u16</c>, which an enum of the library may decide program by program. Only an operation the library's own
/// emitter lowers may be <see cref="Unsigned"/>, not one with an integer hook.</summary>
public enum SdkPluginReturnKind
{
    Void,
    Bool,
    U8,
    I16,
    Unsigned,
}

public enum SdkPluginOperandRole
{
    AssetRef,
    ConstPaletteSlot,
    EnumFlags,
    FoldedConstant,
}

public sealed record SdkPluginCompileTimeOperandDescriptor(
    int Slot,
    SdkPluginOperandRole Role,
    string? ExpectedResourceId = null);

/// <summary>Declares the bounded scheduling effect of one SDK operation.</summary>
public enum SdkPluginRequirementEffectKind
{
    CompileTimeOnly,
    FrameLocal,
    ImmutableAffinity,
}

public sealed record SdkPluginRequirementBinding(string ParameterName, string ResourceId);

public sealed record SdkPluginRequirementEffect(
    SdkPluginRequirementEffectKind Kind,
    IReadOnlyList<SdkPluginRequirementBinding> Bindings)
{
    public IReadOnlyList<SdkPluginRequirementBinding> Bindings { get; } =
        SdkPluginOperationDescriptor.Snapshot(Bindings);
}

public sealed record SdkPluginOperationEffect(SdkPluginRequirementEffect? RequirementEffect = null)
{
    public static SdkPluginOperationEffect None { get; } = new();
}

public sealed record SdkPluginOperationDescriptor
{
    public SdkPluginOperationDescriptor(
        string OperationId,
        SdkPluginReturnKind ReturnKind,
        int RuntimeArity,
        SdkPluginOperationCallKind CallKind,
        IReadOnlyList<SdkPluginCompileTimeOperandDescriptor> CompileTimeOperands,
        IReadOnlyList<string> RequiredCapabilities,
        SdkPluginOperationEffect? Effect = null)
    {
        if (RuntimeArity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(RuntimeArity), "Runtime arity cannot be negative.");
        }

        OperationId = OperationId.Trim();
        this.OperationId = OperationId;
        this.ReturnKind = ReturnKind;
        this.RuntimeArity = RuntimeArity;
        this.CallKind = CallKind;
        this.CompileTimeOperands = Snapshot(CompileTimeOperands.OrderBy(operand => operand.Slot));
        this.RequiredCapabilities = Snapshot(RequiredCapabilities
            .Where(capability => !string.IsNullOrWhiteSpace(capability))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal));
        this.Effect = Effect ?? SdkPluginOperationEffect.None;

        var duplicate = this.CompileTimeOperands
            .GroupBy(operand => operand.Slot)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new SdkPluginContractException($"SDK plugin operation '{OperationId}' declares compile-time operand slot {duplicate.Key + 1} more than once.");
        }
    }

    public string OperationId { get; }
    public SdkPluginReturnKind ReturnKind { get; }
    public int RuntimeArity { get; }
    public SdkPluginOperationCallKind CallKind { get; }
    public IReadOnlyList<SdkPluginCompileTimeOperandDescriptor> CompileTimeOperands { get; }
    public IReadOnlyList<string> RequiredCapabilities { get; }
    public SdkPluginOperationEffect Effect { get; }
    /// <summary>Optional authored API name (for example <c>"Camera.Init"</c>) used when reporting compile-time operand diagnostics.</summary>
    public string? DisplayName { get; init; }
    public int Arity => RuntimeArity + CompileTimeOperands.Count;

    internal static IReadOnlyList<T> Snapshot<T>(IEnumerable<T> values) => Array.AsReadOnly(values.ToArray());
}

/// <summary>A resolved runtime operand position, never a parser node or evaluator.</summary>
public sealed record SdkPluginRuntimeOperand(int Slot, string ValueType = "i16", string Position = "");

public sealed record SdkPluginCompileTimeOperand(
    int Slot,
    SdkPluginOperandRole Role,
    string? Identifier,
    int? Constant);
