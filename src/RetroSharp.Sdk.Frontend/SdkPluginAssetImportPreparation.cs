namespace RetroSharp.Sdk;

using System.Text;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Parser;

public sealed record SdkPluginAssetImportPreparationResult(
    string GeneratedSource,
    IReadOnlyList<CompilerGeneratedRomTable> GeneratedRomTables);

public static class SdkPluginAssetImportPreparation
{
    internal const string GeneratedDocumentPath = "<generated assets>";

    /// <summary>The generated asset code as a file of the program, in its own document, or none when the importers generated no code.</summary>
    public static IReadOnlyList<PhysicalNamespaceSourceFile> GeneratedFiles(SdkPluginAssetImportPreparationResult result) =>
        result.GeneratedSource.Length == 0 ? [] : [PhysicalNamespaceSourceFile.OfSdk(GeneratedDocumentPath, result.GeneratedSource)];

    public static SdkPluginAssetImportPreparationResult Prepare(
        SdkPluginRegistry pluginRegistry,
        IReadOnlyList<SdkPluginAssetImportRequest>? requests)
    {
        if (requests is null || requests.Count == 0)
        {
            return new SdkPluginAssetImportPreparationResult(string.Empty, []);
        }

        ValidateUniqueAssetIdentities(requests);

        var generatedSource = new StringBuilder();
        var generatedRomTables = new List<CompilerGeneratedRomTable>();
        foreach (var request in requests
                     .OrderBy(request => request.ResourceId, StringComparer.Ordinal)
                     .ThenBy(request => request.AssetId, StringComparer.Ordinal)
                     .ThenBy(request => request.DeclaredPath, StringComparer.Ordinal))
        {
            ValidateRequest(request);
            var (pluginId, importer) = ResolveImporter(pluginRegistry, request);
            var import = importer.Import
                ?? throw AssetError(
                    request,
                    $"SDK plugin asset importer '{request.ResourceId}' does not provide an executable import hook.");

            var (source, tables) = Import(request, pluginId, import);
            AppendGeneratedSource(generatedSource, source);
            generatedRomTables.AddRange(tables);
        }

        return new SdkPluginAssetImportPreparationResult(generatedSource.ToString(), generatedRomTables);
    }

    /// <summary>
    /// The asset's generated source and ROM tables, each table owned by the asset. An error the importer raises about the
    /// asset (<see cref="SdkPluginAuthorException"/>) is the author's, in the asset's file; a contract it breaks, its own
    /// or the host's rules of its result, is an internal error naming the importer and the asset. Nothing else is caught.
    /// </summary>
    private static (string Source, IReadOnlyList<CompilerGeneratedRomTable> Tables) Import(
        SdkPluginAssetImportRequest request,
        string pluginId,
        Func<SdkPluginAssetImportContext, SdkPluginAssetImportResult> import)
    {
        var who = $"{SdkPluginHooks.Named(pluginId)} asset importer '{request.ResourceId}' importing {Owner(request)}";
        return SdkPluginHooks.At(ResourceFiles.Whole(request.ResolvedPath), DiagnosticCodes.ResourceContentInvalid, who, () =>
        {
            var result = import(new SdkPluginAssetImportContext(
                    request.ResourceId,
                    request.AssetId,
                    request.DeclaredPath,
                    request.ResolvedPath,
                    request.Bytes))
                ?? throw new SdkPluginContractException("The importer returned no result.");
            IReadOnlyList<CompilerGeneratedRomTable> tables =
                [.. result.Tables.Select(table => CompilerGeneratedRomTable.Declared(table.FunctionName, table.Bytes, Owner(request)))];
            return (result.GeneratedSource, tables);
        });
    }

    private static void ValidateUniqueAssetIdentities(IReadOnlyList<SdkPluginAssetImportRequest> requests)
    {
        var duplicate = requests
            .GroupBy(request => (request.ResourceId, request.AssetId))
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is null)
        {
            return;
        }

        var paths = string.Join(", ", duplicate.Select(request => $"'{request.DeclaredPath}'"));
        throw new InvalidOperationException(
            $"SDK plugin asset '{duplicate.Key.AssetId}' for resource '{duplicate.Key.ResourceId}' is declared more than once: {paths}.");
    }

    private static void ValidateRequest(SdkPluginAssetImportRequest request)
    {
        RequireText(request.ResourceId, nameof(request.ResourceId));
        RequireText(request.AssetId, nameof(request.AssetId));
        RequireText(request.DeclaredPath, nameof(request.DeclaredPath));
        RequireText(request.ResolvedPath, nameof(request.ResolvedPath));
    }

    /// <summary>The one importer of the request's resource, with the id of the plugin that registers it.</summary>
    private static (string PluginId, SdkPluginAssetImporterDescriptor Importer) ResolveImporter(
        SdkPluginRegistry pluginRegistry,
        SdkPluginAssetImportRequest request)
    {
        var importers = pluginRegistry.Plugins
            .SelectMany(plugin => plugin.AssetImporters.Select(importer => (plugin.Id, importer)))
            .Where(candidate => candidate.importer.ResourceId == request.ResourceId)
            .ToArray();
        return importers.Length switch
        {
            1 => importers[0],
            0 => throw AssetError(
                request,
                $"No SDK plugin asset importer is registered for resource '{request.ResourceId}'."),
            _ => throw AssetError(
                request,
                $"More than one SDK plugin asset importer is registered for resource '{request.ResourceId}'."),
        };
    }

    private static void AppendGeneratedSource(StringBuilder destination, string source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return;
        }

        if (destination.Length != 0 && destination[^1] != '\n')
        {
            destination.Append('\n');
        }

        destination.Append(source);
        if (destination[^1] != '\n')
        {
            destination.Append('\n');
        }
    }

    private static void RequireText(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"SDK plugin asset import request field '{field}' cannot be empty.");
        }
    }

    private static InvalidOperationException AssetError(SdkPluginAssetImportRequest request, string message) =>
        new($"{Owner(request)} failed: {message}");

    private static string Owner(SdkPluginAssetImportRequest request) =>
        $"SDK plugin asset '{request.AssetId}' declared at '{request.DeclaredPath}' (resolved to '{request.ResolvedPath}')";
}
