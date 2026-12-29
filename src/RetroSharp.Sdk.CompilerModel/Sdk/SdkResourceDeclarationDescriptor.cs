namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;

/// <summary>A resource a plugin declares (<see cref="SdkPluginResourceDeclarationDescriptor"/>), with the plugin's id.</summary>
public sealed record SdkResourceDeclarationDescriptor(string PluginId, SdkPluginResourceDeclarationDescriptor Declaration)
{
    internal SourceSpan Origin { get; init; }

    public string ResourceId => Declaration.ResourceId;

    /// <summary>
    /// Whether a declaration through the resource's factory names it, and a call of its function is no statement of its
    /// own: a call of such a function stands only for that declaration.
    /// </summary>
    public bool DeclaresNamedResource => !string.IsNullOrEmpty(Declaration.Factory) && !Declaration.Statement;
}

public sealed class SdkResourceDeclarationRegistry
{
    private readonly Dictionary<string, SdkResourceDeclarationDescriptor> descriptors;
    private readonly SdkResourceFactoryContract[] factories;
    private readonly SdkResourceHandleResolver? handleResolver;
    private readonly IReadOnlyDictionary<string, IReadOnlyCollection<RetroSharp.Core.SourceFile>> packageDocuments;
    private readonly HashSet<RetroSharp.Core.SourceFile> factoryPackageDocuments;

    /// <summary>The registry of no resource, which a plugin's <see cref="Register"/> adds to.</summary>
    public static SdkResourceDeclarationRegistry Default { get; } = new([]);

    public SdkResourceDeclarationRegistry(
        IEnumerable<SdkResourceDeclarationDescriptor> descriptors,
        IEnumerable<SdkResourceFactoryContract>? factories = null,
        SdkResourceHandleResolver? handleResolver = null,
        IReadOnlyDictionary<string, IReadOnlyCollection<RetroSharp.Core.SourceFile>>? packageDocuments = null)
    {
        this.descriptors = new Dictionary<string, SdkResourceDeclarationDescriptor>(StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            if (!this.descriptors.TryAdd(descriptor.ResourceId, descriptor))
            {
                throw SdkPluginRegistry.DuplicateDeclaration(
                    this.descriptors[descriptor.ResourceId].PluginId, descriptor.PluginId, "the resource declaration", descriptor.ResourceId, descriptor.Origin);
            }
        }

        this.factories = factories?.ToArray() ?? [];
        RequireUniqueFactories(this.factories);

        this.handleResolver = handleResolver;
        this.packageDocuments = packageDocuments ?? new Dictionary<string, IReadOnlyCollection<RetroSharp.Core.SourceFile>>();
        factoryPackageDocuments = this.factories
            .SelectMany(factory => this.packageDocuments.TryGetValue(factory.PackageImportPath, out var documents) ? documents : [])
            .ToHashSet();
    }

    /// <summary>A factory is unique in its package, both in the manifest alone and with the plugin's factories.</summary>
    public static void RequireUniqueFactories(IEnumerable<SdkResourceFactoryContract> factories)
    {
        var seen = new HashSet<(string PackageImportPath, string Factory)>();
        foreach (var factory in factories)
        {
            if (seen.Add((factory.PackageImportPath, factory.Factory))) continue;
            var message = $"Package '{factory.PackageImportPath}' declares resource factory '{factory.Factory}' more than once. "
                + "Keep one declaration and list its alternatives in forms.";
            throw factory.Span.Document is null
                ? new InternalCompilerError(message)
                : Diagnostics.Error(factory.Span, DiagnosticCodes.SdkLibraryManifestInvalid, message);
        }
    }

    public SdkResourceDeclarationRegistry Register(SdkPluginDescriptor plugin, SourceSpan origin = default)
    {
        return new SdkResourceDeclarationRegistry(
            descriptors.Values.Concat(plugin.ResourceDeclarations.Select(resource =>
                new SdkResourceDeclarationDescriptor(plugin.Id, resource) { Origin = origin })),
            factories.Concat(plugin.ResourceDeclarations
                .Where(resource => !string.IsNullOrWhiteSpace(resource.Factory))
                .Select(resource => new SdkResourceFactoryContract(
                    resource.ResourceId,
                    resource.Factory,
                    resource.DeclarationType,
                    resource.Forms.Select(form => new SdkResourceFactoryForm(
                        form.Operands.Select(operand => new SdkResourceFactoryOperandContract(
                            operand.Name,
                            operand.Role switch
                            {
                                SdkPluginResourceOperandRole.AssetPath => SdkResourceFactoryOperandRole.AssetPath,
                                SdkPluginResourceOperandRole.PositiveConstant => SdkResourceFactoryOperandRole.PositiveConstant,
                                SdkPluginResourceOperandRole.PaletteLimit => SdkResourceFactoryOperandRole.PaletteLimit,
                                SdkPluginResourceOperandRole.Text => SdkResourceFactoryOperandRole.Text,
                                SdkPluginResourceOperandRole.Resource => SdkResourceFactoryOperandRole.Resource,
                                _ => SdkResourceFactoryOperandRole.CompileTimeConstant,
                            },
                            operand.DefaultValue,
                            operand.Minimum,
                            operand.Maximum,
                            operand.IsVariadic)).ToArray())).ToArray(),
                    plugin.SourcePackage.ImportPath))),
            handleResolver,
            packageDocuments);
    }

    /// <summary>
    /// The registry with the factories of the source packages, and the documents of each package's files by its import
    /// path, which say what code a factory's package holds.
    /// </summary>
    public SdkResourceDeclarationRegistry RegisterFactories(
        IEnumerable<SdkResourceFactoryContract> resourceFactories,
        IReadOnlyDictionary<string, IReadOnlyCollection<RetroSharp.Core.SourceFile>>? packageDocuments = null) =>
        new(descriptors.Values, factories.Concat(resourceFactories), handleResolver, packageDocuments ?? this.packageDocuments);

    public SdkResourceDeclarationRegistry WithResourceHandles(IEnumerable<SdkResourceHandle> handles) =>
        new(descriptors.Values, factories, new SdkResourceHandleResolver(handles), packageDocuments);

    /// <summary>Whether the code at <paramref name="span"/> is written in the source package of a resource factory, such as a facade over it.</summary>
    public bool IsInFactoryPackage(RetroSharp.Core.SourceSpan span) =>
        span.Document is { } document && factoryPackageDocuments.Contains(document);

    /// <summary>The resources the plugins declare.</summary>
    public IReadOnlyCollection<SdkResourceDeclarationDescriptor> Descriptors => descriptors.Values;

    public bool HasResourceHandles => handleResolver is { HasHandles: true };

    public IReadOnlyCollection<SdkResourceHandle> ResourceHandles => handleResolver?.Handles ?? [];

    public bool TryResolveHandle(string symbol, out SdkResourceHandle handle)
    {
        handle = null!;
        return handleResolver is not null && handleResolver.TryResolve(symbol, out handle);
    }

    /// <summary>The handle of <paramref name="symbol"/>, which must be a resource of <paramref name="expectedResourceId"/>.</summary>
    public SdkResourceHandle ResolveHandle(string symbol, string expectedResourceId, SourceSpan span)
    {
        if (!TryResolveHandle(symbol, out var handle))
        {
            throw UnknownResource(span, expectedResourceId, symbol);
        }

        return string.Equals(handle.ResourceId, expectedResourceId, StringComparison.Ordinal)
            ? handle
            : throw UnknownResource(span, expectedResourceId, handle.Name);
    }

    /// <summary>
    /// The error of a resource reference that names no resource of <paramref name="resourceId"/>. It names the
    /// declaration type the plugin that declares the resource gives its factory, or the id of a resource without one.
    /// </summary>
    public CompilerDiagnosticException UnknownResource(SourceSpan span, string resourceId, string name)
    {
        var declarationType = descriptors.TryGetValue(resourceId, out var descriptor) && descriptor.Declaration.DeclarationType.Length != 0
            ? descriptor.Declaration.DeclarationType
            : resourceId;
        return Diagnostics.Error(span, DiagnosticCodes.ResourceSymbolUse, $"Unknown {declarationType} resource '{name}'.");
    }

    public IReadOnlyCollection<SdkResourceFactoryContract> ResourceFactoryContracts => factories;

    public bool TryResolveFactory(string factory, SourceSpan span, out SdkResourceFactoryContract contract) =>
        TryResolveUniqueFactory(
            factories.Where(candidate => string.Equals(candidate.Factory, factory, StringComparison.Ordinal)),
            $"factory '{factory}'",
            span,
            out contract);

    /// <summary>
    /// The contract of the resource a factory function declares (<c>[resource]</c>) at <paramref name="factory"/>: that of
    /// the package whose documents hold the function when one declares the resource, otherwise the one package that does.
    /// </summary>
    public bool TryResolveFactoryByResourceId(string resourceId, SourceSpan factory, SourceSpan span, out SdkResourceFactoryContract contract)
    {
        var candidates = factories.Where(candidate => string.Equals(candidate.ResourceId, resourceId, StringComparison.Ordinal)).ToArray();
        var own = candidates.Where(candidate => factory.Document is { } document
            && packageDocuments.TryGetValue(candidate.PackageImportPath, out var documents) && documents.Contains(document)).ToArray();
        return TryResolveUniqueFactory(own.Length != 0 ? own : candidates, $"resourceId '{resourceId}'", span, out contract);
    }

    public bool TryResolveFactoryByResourceId(
        string packageImportPath,
        string resourceId,
        out SdkResourceFactoryContract contract)
    {
        contract = factories.SingleOrDefault(candidate =>
            string.Equals(candidate.PackageImportPath, packageImportPath, StringComparison.Ordinal)
            && string.Equals(candidate.ResourceId, resourceId, StringComparison.Ordinal))!;
        return contract is not null;
    }

    private static bool TryResolveUniqueFactory(
        IEnumerable<SdkResourceFactoryContract> candidates,
        string identity,
        SourceSpan span,
        out SdkResourceFactoryContract contract)
    {
        var matches = candidates.OrderBy(candidate => candidate.PackageImportPath, StringComparer.Ordinal).ToArray();
        if (matches.Length > 1)
        {
            throw Diagnostics.Error(span, DiagnosticCodes.ResourceDeclaration,
                $"SDK resource {identity} is ambiguous across packages: {string.Join(", ", matches.Select(match => match.PackageImportPath))}.");
        }

        contract = matches.SingleOrDefault()!;
        return contract is not null;
    }

    public bool TryResolve(string resourceId, out SdkResourceDeclarationDescriptor descriptor)
    {
        return descriptors.TryGetValue(resourceId, out descriptor!);
    }
}
