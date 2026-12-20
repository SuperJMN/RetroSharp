namespace RetroSharp.Sdk.Plugin;

public sealed record SdkPluginSourcePackageDescriptor(string ImportPath, string Source);

public sealed record SdkPluginCapabilityDescriptor(string CapabilityId);

public sealed record SdkPluginAssetImporterDescriptor
{
    public SdkPluginAssetImporterDescriptor(string ResourceId)
        : this(ResourceId, null)
    {
    }

    public SdkPluginAssetImporterDescriptor(
        string ResourceId,
        Func<SdkPluginAssetImportContext, SdkPluginAssetImportResult>? Import)
    {
        this.ResourceId = ResourceId;
        this.Import = Import;
    }

    public string ResourceId { get; }
    public Func<SdkPluginAssetImportContext, SdkPluginAssetImportResult>? Import { get; }
}

/// <summary>
/// A type of the library's source, by its namespace and name as the source writes them (<c>Game.Actors.Pool</c>), whose
/// variables and fields, and those of a type that closes it, the compiler's storage report shows as a group of their own:
/// <paramref name="Name"/> is what the report and a build error call one (<c>"bullet pool"</c>). With
/// <paramref name="SlotsField"/>, the type is a pool: the elements of that array field are its slots, which the report
/// counts one by one, and its other fields are the pool's own; without it the report shows each whole.
/// </summary>
public sealed record SdkPluginStorageGroupDescriptor(string Type, string Name, string? SlotsField = null);

public sealed record SdkPluginCompatibilityDescriptor(string? MinimumCompilerVersion, string? MaximumCompilerVersion)
{
    public static SdkPluginCompatibilityDescriptor Unspecified { get; } = new(null, null);
}

public sealed record SdkPluginDescriptor
{
    public const string StaticCompilerAbi = "sdk-plugin-static-v2";

    public SdkPluginDescriptor(
        string Id,
        string Version,
        string RequiredCompilerAbi,
        SdkPluginSourcePackageDescriptor SourcePackage,
        IReadOnlyList<SdkPluginResourceDeclarationDescriptor> ResourceDeclarations,
        IReadOnlyList<SdkPluginOperationDescriptor> Operations,
        IReadOnlyList<SdkPluginCapabilityDescriptor> Capabilities,
        IReadOnlyList<SdkPluginValidatorDescriptor> Validators,
        IReadOnlyList<SdkPluginTargetLoweringDescriptor> TargetLoweringHooks,
        SdkPluginCompatibilityDescriptor Compatibility,
        IReadOnlyList<SdkPluginAssetImporterDescriptor>? AssetImporters = null,
        IReadOnlyList<SdkPluginProgramAnalyzer>? ProgramAnalyzers = null,
        IReadOnlyList<SdkPluginStorageGroupDescriptor>? StorageGroups = null)
    {
        this.Id = RequireText(Id, nameof(Id));
        this.Version = RequireText(Version, nameof(Version));
        this.RequiredCompilerAbi = RequireText(RequiredCompilerAbi, nameof(RequiredCompilerAbi));
        this.SourcePackage = SourcePackage;
        this.ResourceDeclarations = SdkPluginOperationDescriptor.Snapshot(ResourceDeclarations);
        this.Operations = SdkPluginOperationDescriptor.Snapshot(Operations);
        this.Capabilities = SdkPluginOperationDescriptor.Snapshot(Capabilities);
        this.AssetImporters = SdkPluginOperationDescriptor.Snapshot(AssetImporters ?? []);
        this.Validators = SdkPluginOperationDescriptor.Snapshot(Validators);
        this.TargetLoweringHooks = SdkPluginOperationDescriptor.Snapshot(TargetLoweringHooks);
        this.Compatibility = Compatibility;
        this.ProgramAnalyzers = SdkPluginOperationDescriptor.Snapshot(ProgramAnalyzers ?? []);
        this.StorageGroups = SdkPluginOperationDescriptor.Snapshot(StorageGroups ?? []);
        if (this.ProgramAnalyzers.Any(analyzer => !Owns(analyzer.Id) || analyzer.Analyze is null)
            || this.ProgramAnalyzers.Select(analyzer => analyzer.Id).Distinct(StringComparer.Ordinal).Count() != this.ProgramAnalyzers.Count)
            throw new SdkPluginContractException($"SDK plugin '{Id}' must declare unique namespaced program analyzers.");

        ValidateNamespacedIds();
        ValidateCapabilities();
        ValidateAssetImporters();
        ValidateTargetLoweringHooks();
    }

    public string Id { get; }
    public string Version { get; }
    public string RequiredCompilerAbi { get; }
    public SdkPluginSourcePackageDescriptor SourcePackage { get; }
    public IReadOnlyList<SdkPluginResourceDeclarationDescriptor> ResourceDeclarations { get; }
    public IReadOnlyList<SdkPluginOperationDescriptor> Operations { get; }
    public IReadOnlyList<SdkPluginCapabilityDescriptor> Capabilities { get; }
    public IReadOnlyList<SdkPluginAssetImporterDescriptor> AssetImporters { get; }
    public IReadOnlyList<SdkPluginValidatorDescriptor> Validators { get; }
    public IReadOnlyList<SdkPluginTargetLoweringDescriptor> TargetLoweringHooks { get; }
    public SdkPluginCompatibilityDescriptor Compatibility { get; }

    /// <summary>
    /// Whether <paramref name="id"/> is the plugin's own: namespaced under its id (<c>{plugin id}.{name}</c>), as every
    /// id it declares is, and every fact its analyzers declare.
    /// </summary>
    public bool Owns(string id) => id.StartsWith(Id + ".", StringComparison.Ordinal);

    /// <summary>The analyzers of the program as its author wrote it (<see cref="SdkPluginProgramAnalyzer"/>).</summary>
    public IReadOnlyList<SdkPluginProgramAnalyzer> ProgramAnalyzers { get; }

    /// <summary>The types of the library's source whose storage the compiler's storage report groups.</summary>
    public IReadOnlyList<SdkPluginStorageGroupDescriptor> StorageGroups { get; }

    public bool TryResolveOperation(string operationId, out SdkPluginOperationDescriptor operation)
    {
        operation = Operations.FirstOrDefault(descriptor => descriptor.OperationId == operationId)!;
        return operation is not null;
    }

    public IEnumerable<SdkPluginValidatorDescriptor> ValidatorsFor(string featureId) =>
        Validators.Where(validator => validator.FeatureId == featureId);

    // A resource's id is the name its library's source gives it ([resource("...")]), which the plugin binds and does not
    // choose, so it is not namespaced; the resource registry refuses two plugins that declare one id, and a plugin that
    // takes a built-in id without binding what the built-in binds. Every other id is the plugin's own.
    private void ValidateNamespacedIds()
    {
        foreach (var descriptorId in Operations.Select(operation => operation.OperationId)
                     .Concat(Operations.SelectMany(operation => operation.RequiredCapabilities))
                     .Concat(Capabilities.Select(capability => capability.CapabilityId))
                     .Concat(AssetImporters.Select(importer => importer.ResourceId))
                     .Concat(Validators.Select(validator => validator.FeatureId))
                     .Concat(TargetLoweringHooks.Select(hook => hook.OperationId)))
        {
            RequireNamespaced(descriptorId);
        }
    }

    private void ValidateTargetLoweringHooks()
    {
        var duplicate = TargetLoweringHooks.GroupBy(hook => (hook.TargetId, hook.OperationId)).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new SdkPluginContractException($"SDK plugin target hook '{duplicate.Key.OperationId}' for target '{duplicate.Key.TargetId}' is declared more than once.");
        }

        foreach (var hook in TargetLoweringHooks)
        {
            if (!Operations.Any(operation => operation.OperationId == hook.OperationId))
            {
                throw new SdkPluginContractException($"SDK plugin target hook '{hook.OperationId}' does not match an operation in plugin '{Id}'.");
            }
        }
    }

    private void ValidateAssetImporters()
    {
        var duplicate = AssetImporters.GroupBy(importer => importer.ResourceId, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new SdkPluginContractException($"SDK plugin asset importer '{duplicate.Key}' is declared more than once in plugin '{Id}'.");
        }
    }

    private void ValidateCapabilities()
    {
        var declared = Capabilities.Select(capability => capability.CapabilityId).ToHashSet(StringComparer.Ordinal);
        foreach (var operation in Operations)
        {
            foreach (var capability in operation.RequiredCapabilities)
            {
                if (!declared.Contains(capability))
                {
                    throw new SdkPluginContractException($"SDK plugin operation '{operation.OperationId}' requires capability '{capability}', which plugin '{Id}' does not declare.");
                }
            }
        }

        foreach (var hook in TargetLoweringHooks)
        {
            foreach (var capability in hook.ProvidedCapabilities)
            {
                if (!declared.Contains(capability))
                {
                    throw new SdkPluginContractException($"SDK plugin target hook '{hook.OperationId}' for target '{hook.TargetId}' provides capability '{capability}', which plugin '{Id}' does not declare.");
                }
            }
        }
    }

    private void RequireNamespaced(string descriptorId)
    {
        if (!Owns(descriptorId))
        {
            throw new SdkPluginContractException($"SDK plugin descriptor id '{descriptorId}' must be namespaced under plugin id '{Id}'.");
        }
    }

    private static string RequireText(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value cannot be empty.", parameterName);
        }

        return value.Trim();
    }
}
