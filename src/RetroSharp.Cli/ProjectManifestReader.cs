using System.Text.Json;
using RetroSharp.Core;

namespace RetroSharp.Cli;

/// <summary>
/// Reads a `*.retrosharp.json` project manifest and composes its declared source files into the
/// single source blob the compiler consumes, applying physical-namespace rewriting when the
/// manifest opts into it.
/// </summary>
internal static class ProjectManifestReader
{
    internal static RetroSharpProjectManifest ReadManifest(string projectPath)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        var file = new RetroSharp.Core.SourceFile(Path.GetFullPath(projectPath), InputFiles.ReadAllText(projectPath));
        // The syntax is checked first, with the same comment and trailing-comma rules as the options above, so that a
        // failure of the deserializer below is a value of the wrong type.
        try
        {
            using var syntax = JsonDocument.Parse(file.Text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw Invalid(file, ex, "the manifest is not valid JSON.");
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<RetroSharpProjectManifest>(file.Text, options)
                ?? throw Error(file, DiagnosticCodes.ProjectManifestInvalid, "The RetroSharp project is empty.");
            return manifest with { File = file };
        }
        catch (JsonException ex)
        {
            throw Invalid(file, ex, "a value in it has the wrong type.");
        }
    }

    private static CompilerDiagnosticException Invalid(RetroSharp.Core.SourceFile file, JsonException ex, string reason) =>
        new(Diagnostics.At(RetroSharp.Core.JsonLocations.Of(file, ex), DiagnosticCodes.ProjectManifestInvalid, $"Invalid RetroSharp project: {reason}"));

    /// <summary>An error of the project, located at the value of the manifest that causes it (<see cref="RetroSharp.Core.JsonLocations"/>).</summary>
    internal static CompilerDiagnosticException Error(RetroSharp.Core.SourceFile manifest, string code, string message, params object[] at) =>
        Diagnostics.Error(RetroSharp.Core.JsonLocations.Of(manifest, at), code, message);

    internal static RetroSharp.Sdk.PhysicalNamespaceSourceFile ReadSourceFile(string projectDirectory, RetroSharpProjectManifest manifest, int index)
    {
        var sourcePath = manifest.Sources![index];
        var fullSourcePath = ResolveItemPath(projectDirectory, manifest.File, sourcePath, "source", "sources", index);
        if (!File.Exists(fullSourcePath))
        {
            throw Error(manifest.File, DiagnosticCodes.ProjectFileNotFound, $"Source '{sourcePath}' was not found.", "sources", index);
        }

        var source = InputFiles.ReadAllText(fullSourcePath);
        return new RetroSharp.Sdk.PhysicalNamespaceSourceFile(fullSourcePath, source);
    }

    internal static RetroSharp.Sdk.CompilerModel.SdkPluginAssetImportRequest ReadAssetImport(
        string projectDirectory,
        RetroSharp.Core.SourceFile manifest,
        RetroSharpProjectResource resource,
        int index)
    {
        var (resourceId, assetId) = ResolveAssetIdentity(manifest, resource, index);
        var declaredPath = RequireResourceField(manifest, resource.Path, "path", index, assetId);
        var resolvedPath = ResolveItemPath(projectDirectory, manifest, declaredPath, $"resource '{assetId}'", "resources", index, "path");
        if (!File.Exists(resolvedPath))
        {
            throw Error(manifest, DiagnosticCodes.ProjectFileNotFound, $"Resource '{assetId}' path '{declaredPath}' was not found.", "resources", index, "path");
        }

        return new RetroSharp.Sdk.CompilerModel.SdkPluginAssetImportRequest(
            resourceId,
            assetId,
            declaredPath,
            resolvedPath,
            InputFiles.ReadAllBytes(resolvedPath))
        {
            ImporterLocation = JsonLocations.Of(manifest, "resources", index, "importer"),
        };
    }

    internal static (string ResourceId, string AssetId) ResolveAssetIdentity(
        RetroSharp.Core.SourceFile manifest,
        RetroSharpProjectResource resource,
        int index)
    {
        if (resource is null)
            throw Error(manifest, DiagnosticCodes.ProjectFieldInvalid,
                "Resource declaration must be an object with a name, importer and path.", "resources", index);
        var assetId = RequireResourceField(manifest, resource.Name, "name", index);
        var resourceId = RequireResourceField(manifest, resource.Importer, "importer", index, assetId);
        return (resourceId, assetId);
    }

    internal static IReadOnlyList<RetroSharp.Sdk.CompilerModel.ProjectImmutableDataTable> ReadImmutableData(
        string projectDirectory,
        RetroSharp.Core.SourceFile manifest,
        RetroSharpProjectImmutableData data,
        int index)
    {
        var name = RequireImmutableField(manifest, data.Name, "name", index);
        if (!IsIdentifier(name))
        {
            throw Error(manifest, DiagnosticCodes.ProjectFieldInvalid, $"Immutable data name '{name}' is not a valid RetroSharp identifier.", "immutableData", index, "name");
        }

        var declaredPath = RequireImmutableField(manifest, data.Path, "path", index, name);
        var resolvedPath = ResolveItemPath(projectDirectory, manifest, declaredPath, $"immutable data '{name}'", "immutableData", index, "path");
        if (!File.Exists(resolvedPath))
        {
            throw Error(manifest, DiagnosticCodes.ProjectFileNotFound, $"Immutable data '{name}' path '{declaredPath}' was not found.", "immutableData", index, "path");
        }

        return RetroSharp.Sdk.ProjectImmutableDataReader.Read(name, declaredPath, InputFiles.ReadAllText(resolvedPath), resolvedPath);
    }

    private static string RequireImmutableField(RetroSharp.Core.SourceFile manifest, string? value, string field, int index, string? name = null)
    {
        if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        var identity = name is null ? "Immutable data" : $"Immutable data '{name}'";
        throw Error(manifest, DiagnosticCodes.ProjectFieldInvalid, $"{identity} declares an empty {field}.", "immutableData", index, field);
    }

    // The project's source files, each read once, in their namespaces under namespaceMode "physical" or in one shared
    // scope otherwise.
    internal static RetroSharp.Sdk.SdkProjectSources ReadSources(string projectDirectory, RetroSharpProjectManifest manifest)
    {
        var files = (manifest.Sources ?? []).Select((_, index) => ReadSourceFile(projectDirectory, manifest, index)).ToArray();
        return (ReadCompositionMode(projectDirectory, manifest) is { } physical
            ? RetroSharp.Sdk.SdkProjectSources.InNamespaces(files, physical.RootNamespace, physical.SourceRoot)
            : RetroSharp.Sdk.SdkProjectSources.Plain(files)).Read();
    }

    // How the project's sources compose: null for the global namespace, or the root namespace and source root of
    // namespaceMode "physical". Any other namespaceMode is an error.
    internal static (string RootNamespace, string SourceRoot)? ReadCompositionMode(string projectDirectory, RetroSharpProjectManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest.NamespaceMode))
        {
            return null;
        }

        if (!string.Equals(manifest.NamespaceMode, "physical", StringComparison.OrdinalIgnoreCase))
        {
            throw Error(manifest.File, DiagnosticCodes.ProjectFieldInvalid, $"The project declares unsupported namespaceMode '{manifest.NamespaceMode}'.", "namespaceMode");
        }

        var rootNamespace = string.IsNullOrWhiteSpace(manifest.RootNamespace)
            ? DefaultRootNamespace(manifest.File.Path)
            : manifest.RootNamespace;
        RetroSharp.Sdk.PhysicalNamespaceSourceComposer.ValidateRootNamespace(rootNamespace, manifest.File, "rootNamespace", DiagnosticCodes.ProjectFieldInvalid);
        return (rootNamespace, ResolveItemPath(projectDirectory, manifest.File, manifest.SourceRoot ?? "src", "sourceRoot", "sourceRoot"));
    }

    internal static string ResolveItemPath(string projectDirectory, RetroSharp.Core.SourceFile manifest, string itemPath, string itemKind, params object[] at)
    {
        if (string.IsNullOrWhiteSpace(itemPath))
        {
            throw Error(manifest, DiagnosticCodes.ProjectFieldInvalid, $"The project declares an empty {itemKind} path.", at);
        }

        // A NUL is the one character no path can hold; Path.GetFullPath rejects it with an ArgumentException.
        if (itemPath.Contains('\0'))
        {
            throw Error(manifest, DiagnosticCodes.ProjectFieldInvalid, $"The project's {itemKind} path holds a NUL character, which no path can hold.", at);
        }

        return Path.IsPathRooted(itemPath)
            ? Path.GetFullPath(itemPath)
            : Path.GetFullPath(Path.Combine(projectDirectory, itemPath));
    }

    private static string RequireResourceField(
        RetroSharp.Core.SourceFile manifest,
        string? value,
        string field,
        int index,
        string? assetId = null)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value.Trim();
        }

        var resource = assetId is null ? "Resource" : $"Resource '{assetId}'";
        throw Error(manifest, DiagnosticCodes.ProjectFieldInvalid, $"{resource} declares an empty {field}.", "resources", index, field);
    }

    private static bool IsIdentifier(string value) =>
        value.Length != 0
        && (value[0] == '_' || char.IsAsciiLetter(value[0]))
        && value.Skip(1).All(character => character == '_' || char.IsAsciiLetterOrDigit(character));

    private static string DefaultRootNamespace(string projectPath)
    {
        var fileName = Path.GetFileName(projectPath);
        const string projectSuffix = ".retrosharp.json";
        var baseName = fileName.EndsWith(projectSuffix, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^projectSuffix.Length]
            : Path.GetFileNameWithoutExtension(fileName);
        var segments = baseName
            .Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(segment => char.ToUpperInvariant(segment[0]) + segment[1..])
            .ToArray();
        var normalized = new string(string.Concat(segments).Where(char.IsLetterOrDigit).ToArray());
        if (string.IsNullOrEmpty(normalized))
        {
            return "RetroSharpProject";
        }

        return char.IsDigit(normalized[0]) ? "_" + normalized : normalized;
    }
}
