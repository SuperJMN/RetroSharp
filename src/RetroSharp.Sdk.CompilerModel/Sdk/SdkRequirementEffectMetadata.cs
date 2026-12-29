namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;

public enum SdkRequirementEffectKind
{
    CompileTimeOnly,
    FrameLocal,
    ImmutableAffinity,
    PersistentStart,
    PersistentStop,
    PersistentUnwitnessed,
    PersistentAdvance,
    PersistentActive,
}

/// <summary>
/// A parameter of an operation that consumes a resource, and the resource. <paramref name="Span"/> is the binding in its
/// library's manifest; a plugin's binding has none.
/// </summary>
public sealed record SdkRequirementEffectBinding(
    string ParameterName,
    string ResourceId,
    SourceSpan Span = default);

/// <summary>One operation and its requirements. A manifest records the location of its intrinsicId, a plugin has none.</summary>
public sealed record SdkRequirementEffectMetadata(
    string IntrinsicId,
    SdkRequirementEffectKind Kind,
    string PackageImportPath,
    IReadOnlyList<SdkRequirementEffectBinding>? Bindings,
    string? Channel = null,
    SourceSpan Span = default)
{
    public IReadOnlyList<SdkRequirementEffectBinding> ValidatedBindings => Bindings ?? [];
}
