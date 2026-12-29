namespace RetroSharp.Sdk.Plugin;

/// <summary>
/// The source-level shape of one compile-time resource factory.  Resource
/// declarations are compiler-host data only; none of these values enter a ROM.
/// </summary>
public sealed record SdkPluginResourceOperandDescriptor(
    string Name,
    SdkPluginResourceOperandRole Role,
    int? DefaultValue = null,
    int? Minimum = null,
    int? Maximum = null,
    bool IsVariadic = false);

public enum SdkPluginResourceOperandRole
{
    AssetPath,
    CompileTimeConstant,
    PositiveConstant,
    PaletteLimit,

    /// <summary>A compile-time constant string, such as a font's characters.</summary>
    Text,

    /// <summary>The name of another resource, such as the sprite asset a clip animates.</summary>
    Resource,
}

public sealed record SdkPluginResourceFormDescriptor(IReadOnlyList<SdkPluginResourceOperandDescriptor> Operands)
{
    public IReadOnlyList<SdkPluginResourceOperandDescriptor> Operands { get; } =
        SdkPluginOperationDescriptor.Snapshot(Operands);
}

/// <summary>
/// A resource a library declares: the id its <c>[resource]</c> functions name, and, when a declaration declares it, the
/// factory, the type of that declaration and the forms of its operands. The plugin declares the shape only: the
/// library's compile-time assembly binds a declaration to what it means, by this id (#3424).
/// </summary>
/// <param name="Statement">
/// Whether a call of the resource's factory is also a statement the library reads where it stands, such as a setup
/// call, so that it declares no named resource; a resource without a factory declares none anyway.
/// </param>
/// <param name="BlockLocal">Whether a straight-line block of <c>Main</c> may declare it, its handle scoped to that block.</param>
public sealed record SdkPluginResourceDeclarationDescriptor
{
    public SdkPluginResourceDeclarationDescriptor(
        string ResourceId,
        string Factory = "",
        string DeclarationType = "",
        IReadOnlyList<SdkPluginResourceFormDescriptor>? Forms = null,
        IReadOnlyList<SdkPluginRequirementBinding>? ConsumedResources = null,
        bool Statement = false,
        bool BlockLocal = false,
        IReadOnlyList<int>? RuntimeOperands = null)
    {
        this.ResourceId = ResourceId;
        this.Factory = Factory;
        this.DeclarationType = DeclarationType;
        this.Forms = SdkPluginOperationDescriptor.Snapshot(Forms ?? []);
        this.ConsumedResources = SdkPluginOperationDescriptor.Snapshot(ConsumedResources ?? []);
        this.Statement = Statement;
        this.BlockLocal = BlockLocal;
        this.RuntimeOperands = SdkPluginOperationDescriptor.Snapshot(RuntimeOperands ?? []);
    }

    public string ResourceId { get; }
    public string Factory { get; }
    public string DeclarationType { get; }
    public IReadOnlyList<SdkPluginResourceFormDescriptor> Forms { get; }

    /// <summary>
    /// The parameters of a call of this resource that name a declared resource, such as a print's font, bound as an
    /// operation's requirement bindings are: a game passes the resource's name there, directly or through its helpers.
    /// </summary>
    public IReadOnlyList<SdkPluginRequirementBinding> ConsumedResources { get; }

    public bool Statement { get; }
    public bool BlockLocal { get; }

    /// <summary>Zero-based slots of scalar arguments evaluated in written order before target emission.</summary>
    public IReadOnlyList<int> RuntimeOperands { get; }
}
