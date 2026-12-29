namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;

public sealed class SdkPluginRegistry
{
    private readonly Dictionary<string, SdkPluginDescriptor> plugins;
    private readonly Dictionary<string, (string PluginId, SdkPluginAssetImporterDescriptor Importer)> importers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UserStorageGroup> storageGroups = new(StringComparer.Ordinal);

    public static SdkPluginRegistry Empty { get; } = new(Array.Empty<SdkPluginDescriptor>());

    public SdkPluginRegistry(IEnumerable<SdkPluginDescriptor> plugins)
        : this(plugins.Select(plugin => (plugin, default(SourceSpan))))
    {
    }

    /// <summary>Register each selected product with the location that names its plugin assembly.</summary>
    public static SdkPluginRegistry FromPackages(IEnumerable<(SdkPluginDescriptor Plugin, SourceSpan Origin)> packages) =>
        new(packages);

    private SdkPluginRegistry(IEnumerable<(SdkPluginDescriptor Plugin, SourceSpan Origin)> packages)
    {
        plugins = new Dictionary<string, SdkPluginDescriptor>(StringComparer.Ordinal);
        var imports = new Dictionary<string, string>(StringComparer.Ordinal);
        var operations = new Dictionary<string, string>(StringComparer.Ordinal);
        var storage = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (plugin, origin) in packages)
        {
            void Claim(Dictionary<string, string> owners, string what, string key)
            {
                if (!owners.TryAdd(key, plugin.Id))
                    throw DuplicateDeclaration(owners[key], plugin.Id, what, key, origin);
            }

            if (!string.Equals(plugin.RequiredCompilerAbi, SdkPluginDescriptor.StaticCompilerAbi, StringComparison.Ordinal))
            {
                throw new InternalCompilerError(
                    $"SDK plugin '{plugin.Id}' requires compiler ABI '{plugin.RequiredCompilerAbi}', but this compiler supports '{SdkPluginDescriptor.StaticCompilerAbi}'.");
            }

            if (!plugins.TryAdd(plugin.Id, plugin))
            {
                throw new InternalCompilerError($"SDK plugin '{plugin.Id}' is registered more than once.");
            }

            Claim(imports, "the import", plugin.SourcePackage.ImportPath);
            foreach (var operation in plugin.Operations)
                Claim(operations, "the operation", operation.OperationId);
            foreach (var importer in plugin.AssetImporters)
            {
                if (!importers.TryAdd(importer.ResourceId, (plugin.Id, importer)))
                    throw DuplicateDeclaration(importers[importer.ResourceId].PluginId, plugin.Id, "the asset importer", importer.ResourceId, origin);
            }
            foreach (var group in plugin.StorageGroups)
            {
                Claim(storage, "the storage group of the type", group.Type);
                storageGroups.Add(group.Type, new UserStorageGroup(group.Name, group.SlotsField));
            }

            ResourceDeclarations = ResourceDeclarations.Register(plugin, origin);
        }
    }

    // Only a collision between distinct products is a choice the user can correct.
    internal static InvalidOperationException DuplicateDeclaration(string first, string second, string what, string key, SourceSpan origin)
    {
        if (first == second)
            return new InternalCompilerError($"SDK plugin '{first}' declares {what} '{key}' more than once.");

        var message = $"SDK plugins '{first}' and '{second}' both declare {what} '{key}'.";
        return origin.Document is null
            ? new InternalCompilerError(message)
            : Diagnostics.Error(origin, DiagnosticCodes.SdkCompositionConflict, message + " Select one of these plugins.");
    }

    public SdkResourceDeclarationRegistry ResourceDeclarations { get; } = SdkResourceDeclarationRegistry.Default;

    public IReadOnlyCollection<SdkPluginDescriptor> Plugins => Array.AsReadOnly(plugins.Values.ToArray());

    /// <summary>
    /// The group of the storage report each type the plugins declare one for is in, as its plugin declares it, by the
    /// type's namespace and name as its library's source writes them (<see cref="SdkPluginStorageGroupDescriptor"/>).
    /// </summary>
    public IReadOnlyDictionary<string, UserStorageGroup> StorageGroups => storageGroups;

    public SdkPluginRegistry Register(SdkPluginDescriptor plugin) => new(plugins.Values.Append(plugin));

    public bool TryResolve(string pluginId, out SdkPluginDescriptor plugin) => plugins.TryGetValue(pluginId, out plugin!);

    public bool TryResolveImporter(string resourceId, out (string PluginId, SdkPluginAssetImporterDescriptor Importer) importer) =>
        importers.TryGetValue(resourceId, out importer);

    public bool TryResolveOperation(string operationId, out SdkPluginDescriptor plugin, out SdkPluginOperationDescriptor operation)
    {
        foreach (var candidate in plugins.Values)
        {
            if (candidate.TryResolveOperation(operationId, out operation!))
            {
                plugin = candidate;
                return true;
            }
        }

        plugin = null!;
        operation = null!;
        return false;
    }

    public SdkPluginTargetSupport TargetSupportFor(string targetId)
    {
        var supported = new List<TargetIntrinsicDescriptor>();
        var unsupported = new Dictionary<string, TargetIntrinsicPluginUnsupportedReason>(StringComparer.Ordinal);
        foreach (var plugin in plugins.Values)
        {
            foreach (var operation in plugin.Operations)
            {
                var hook = plugin.TargetLoweringHooks.FirstOrDefault(candidate =>
                    candidate.TargetId == targetId && candidate.OperationId == operation.OperationId);
                if (hook is null)
                {
                    unsupported[operation.OperationId] = TargetIntrinsicPluginUnsupportedReason.MissingHook(operation.OperationId);
                    continue;
                }

                var missingCapability = operation.RequiredCapabilities
                    .FirstOrDefault(capability => !hook.ProvidedCapabilities.Contains(capability));
                if (missingCapability is not null)
                {
                    unsupported[operation.OperationId] = TargetIntrinsicPluginUnsupportedReason.MissingCapability(operation.OperationId, missingCapability);
                    continue;
                }

                supported.Add(TargetIntrinsicDescriptor.FromPluginOperation(plugin.Id, operation, hook, plugin.ValidatorsFor(operation.OperationId)));
            }
        }

        return new SdkPluginTargetSupport(supported, unsupported);
    }
}

public sealed record SdkPluginTargetSupport(
    IReadOnlyList<TargetIntrinsicDescriptor> SupportedDescriptors,
    IReadOnlyDictionary<string, TargetIntrinsicPluginUnsupportedReason> UnsupportedOperations);
