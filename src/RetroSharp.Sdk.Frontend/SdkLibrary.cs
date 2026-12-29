namespace RetroSharp.Sdk;

using System.Collections.Immutable;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public sealed class SdkLibrary
{
    private readonly Func<TargetIntrinsicCatalog, SourceSpan, SdkLibrarySourceSet> sourceFactory;

    public SdkLibrary(string importPath, Func<TargetIntrinsicCatalog, string> sourceFactory)
        : this(importPath, catalog => SdkLibrarySourceSet.FromSource(importPath, sourceFactory(catalog)))
    {
    }

    public SdkLibrary(string importPath, Func<TargetIntrinsicCatalog, SdkLibrarySourceSet> sourceFactory)
        : this(importPath, (catalog, _) => sourceFactory(catalog))
    {
        ArgumentNullException.ThrowIfNull(sourceFactory);
    }

    internal SdkLibrary(string importPath, Func<TargetIntrinsicCatalog, SourceSpan, SdkLibrarySourceSet> sourceFactory)
    {
        if (string.IsNullOrWhiteSpace(importPath) || !string.Equals(importPath, importPath.Trim(), StringComparison.Ordinal))
        {
            throw new InternalCompilerError("SDK library importPath must be non-empty and canonical.");
        }

        ImportPath = importPath;
        this.sourceFactory = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
    }

    public string ImportPath { get; }

    /// <summary>Imports already read from the package's files, before a build activates its plugins.</summary>
    internal IReadOnlyList<ImportSyntax> DeclaredImports { get; init; } = [];

    public SdkLibrarySourceSet SourceSetForTarget(TargetIntrinsicCatalog catalog, SourceSpan request = default)
    {
        var sourceSet = sourceFactory(catalog, request)
            ?? throw new InternalCompilerError($"SDK library '{ImportPath}' returned no source set.");
        var contracts = sourceSet.ResourceFactoryContracts.Select(contract =>
        {
            ValidatePackageIdentity(contract.PackageImportPath, "resource factory", contract.Factory);
            return contract with
            {
                Forms = contract.Forms
                    .Select(form => form with { Operands = form.Operands.ToImmutableArray() })
                    .ToImmutableArray(),
            };
        }).ToImmutableArray();
        var effects = sourceSet.RequirementEffects.Select(effect =>
        {
            ValidatePackageIdentity(effect.PackageImportPath, "requirement effect operation", effect.IntrinsicId);
            return effect with
            {
                Bindings = effect.Bindings?.ToImmutableArray(),
            };
        }).ToImmutableArray();
        return sourceSet with
        {
            ResourceFactoryContracts = contracts,
            RequirementEffects = effects,
        };
    }

    private void ValidatePackageIdentity(string packageImportPath, string contractKind, string contractId)
    {
        if (!string.Equals(packageImportPath, ImportPath, StringComparison.Ordinal))
        {
            throw new InternalCompilerError(
                $"SDK library '{ImportPath}' {contractKind} '{contractId}' declares mismatched package importPath '{packageImportPath}'.");
        }
    }
}

/// <summary>
/// A library's source for one target: its files, each its own tree in the program, and what its manifest declares. A
/// physical library also has the namespace its files' folders are under, and the folder that is that namespace.
/// </summary>
public sealed record SdkLibrarySourceSet(
    IReadOnlyList<PhysicalNamespaceSourceFile> Files,
    IReadOnlyList<SdkResourceFactoryContract> ResourceFactoryContracts,
    IReadOnlyList<SdkRequirementEffectMetadata> RequirementEffects)
{
    public (string RootNamespace, string SourceRoot)? Physical { get; init; }

    public PhysicalNamespaceSourceGroup? PhysicalNamespace =>
        Physical is { } physical ? new PhysicalNamespaceSourceGroup(Files, physical.RootNamespace, physical.SourceRoot) : null;

    /// <summary>A physical library of the files of <paramref name="group"/>.</summary>
    public static SdkLibrarySourceSet Of(PhysicalNamespaceSourceGroup group) =>
        new(group.Files, [], []) { Physical = (group.RootNamespace, group.SourceRoot) };

    /// <summary>A plain library of one text, the virtual document <c>&lt;sdk library <paramref name="importPath"/>&gt;</c>.</summary>
    public static SdkLibrarySourceSet FromSource(string importPath, string source) =>
        new([PhysicalNamespaceSourceFile.OfSdk($"<sdk library {importPath}>", source)], [], []);
}
