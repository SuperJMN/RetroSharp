namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;

public sealed class SdkPluginRegistry
{
    private readonly Dictionary<string, SdkPluginDescriptor> plugins;
    private readonly Dictionary<string, (string PluginId, SdkPluginAssetImporterDescriptor Importer)> importers = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<string, UserStorageGroup> storageGroups;

    public static SdkPluginRegistry Empty { get; } = new([]);

    public SdkPluginRegistry(IEnumerable<SdkPluginDescriptor> plugins)
    {
        this.plugins = new Dictionary<string, SdkPluginDescriptor>(StringComparer.Ordinal);
        foreach (var plugin in plugins)
        {
            if (!string.Equals(plugin.RequiredCompilerAbi, SdkPluginDescriptor.StaticCompilerAbi, StringComparison.Ordinal))
            {
                throw new InternalCompilerError(
                    $"SDK plugin '{plugin.Id}' requires compiler ABI '{plugin.RequiredCompilerAbi}', but this compiler supports '{SdkPluginDescriptor.StaticCompilerAbi}'.");
            }

            if (!this.plugins.TryAdd(plugin.Id, plugin))
            {
                throw new InternalCompilerError($"SDK plugin '{plugin.Id}' is registered more than once.");
            }

            foreach (var importer in plugin.AssetImporters)
            {
                if (!importers.TryAdd(importer.ResourceId, (plugin.Id, importer)))
                    throw DuplicateDeclaration(importers[importer.ResourceId].PluginId, plugin.Id, "the asset importer", importer.ResourceId);
            }
        }

        var storage = this.plugins.Values
            .SelectMany(plugin => plugin.StorageGroups.Select(group => (Plugin: plugin.Id, Policy: group)))
            .ToArray();
        RejectDuplicates(storage, item => [item.Policy.Type], "the storage group of the type");
        storageGroups = storage.ToDictionary(
            item => item.Policy.Type,
            item => new UserStorageGroup(item.Policy.Name, item.Policy.SlotsField),
            StringComparer.Ordinal);
    }

    // The one wording of a duplicate declaration; the error names the plugin or plugins.
    internal static InternalCompilerError DuplicateDeclaration(string first, string second, string what, string key) =>
        new(first == second
            ? $"SDK plugin '{first}' declares {what} '{key}' more than once."
            : $"SDK plugins '{first}' and '{second}' both declare {what} '{key}'.");

    // Two plugins, or one twice, may not declare the same key; the error names them.
    private static void RejectDuplicates<T>(IEnumerable<(string Plugin, T Policy)> items, Func<(string Plugin, T Policy), string[]> keysOf, string what)
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            foreach (var key in keysOf(item))
            {
                if (!owners.TryAdd(key, item.Plugin))
                {
                    throw DuplicateDeclaration(owners[key], item.Plugin, what, key);
                }
            }
        }
    }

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
