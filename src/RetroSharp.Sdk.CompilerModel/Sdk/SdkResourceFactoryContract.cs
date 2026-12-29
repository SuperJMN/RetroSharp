namespace RetroSharp.Sdk.CompilerModel;

using System.Text;
using RetroSharp.Core;

public enum SdkResourceFactoryOperandRole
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

public sealed record SdkResourceFactoryOperandContract(
    string Name,
    SdkResourceFactoryOperandRole Role,
    int? DefaultValue = null,
    int? Minimum = null,
    int? Maximum = null,
    bool IsVariadic = false);

public sealed record SdkResourceFactoryForm(IReadOnlyList<SdkResourceFactoryOperandContract> Operands);

public sealed record SdkResourceFactoryContract(
    string ResourceId,
    string Factory,
    string DeclarationType,
    IReadOnlyList<SdkResourceFactoryForm> Forms,
    string PackageImportPath,
    SourceSpan Span = default);

public sealed record SdkResourceHandle(
    string Name,
    string ResourceId,
    string DeclarationType,
    string PackageImportPath = "compiler",
    string LexicalOwnerPath = SdkResourceSymbol.TopLevelOwnerPath)
{
    public string Symbol => SdkResourceSymbol.Create(
        PackageImportPath,
        ResourceId,
        LexicalOwnerPath,
        Name);
}

public static class SdkResourceSymbol
{
    public const string Prefix = "__rs_resource_";
    public const string TopLevelOwnerPath = "program/top-level";

    public static string Create(
        string canonicalPackageImportPath,
        string resourceId,
        string lexicalOwnerPath,
        string localName) =>
        string.Join(
            '_',
            Prefix.TrimEnd('_'),
            Encode(canonicalPackageImportPath),
            Encode(resourceId),
            Encode(lexicalOwnerPath),
            Encode(localName));

    private static string Encode(string value) => Convert.ToHexString(Encoding.UTF8.GetBytes(value));
}

public interface SdkTypedResourceDeclaration
{
    SdkResourceHandle Handle { get; }
}

public sealed class SdkResourceHandleResolver
{
    private readonly Dictionary<string, SdkResourceHandle> handles;

    public SdkResourceHandleResolver(IEnumerable<SdkResourceHandle> handles)
    {
        this.handles = handles.ToDictionary(handle => handle.Symbol, StringComparer.Ordinal);
    }

    public IReadOnlyCollection<SdkResourceHandle> Handles => handles.Values;

    public bool HasHandles => handles.Count != 0;

    public bool TryResolve(string symbol, out SdkResourceHandle handle) => handles.TryGetValue(symbol, out handle!);
}
