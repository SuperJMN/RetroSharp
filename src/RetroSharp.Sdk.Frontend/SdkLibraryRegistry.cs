namespace RetroSharp.Sdk;

using System.Text.Json;
using System.Text.Json.Serialization;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>What a library manifest calls its import and where it declares that name.</summary>
public sealed record SdkLibraryImportDeclaration(string Name, SourceSpan Location)
{
    public string ManifestPath => Location.Document!.Path;
}

public sealed class SdkLibraryRegistry
{
    private const string ManifestFileName = "retrosharp-library.json";

    private readonly Dictionary<string, SdkLibrary> libraries;

    /// <summary>
    /// Gets the empty registry used by generic compiler and frontend entry points.
    /// Hosts compose source libraries explicitly; this type never discovers a bundled SDK.
    /// </summary>
    public static SdkLibraryRegistry Default { get; } = new([]);

    public SdkLibraryRegistry(IEnumerable<SdkLibrary> libraries)
    {
        this.libraries = new Dictionary<string, SdkLibrary>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            // FromDirectories reports an import two manifests declare at the second one.
            if (this.libraries.ContainsKey(library.ImportPath))
            {
                throw new InternalCompilerError($"Library import '{library.ImportPath}' is composed more than once.");
            }

            this.libraries.Add(library.ImportPath, library);
        }
    }

    public bool TryResolve(string importPath, out SdkLibrary? library)
    {
        return libraries.TryGetValue(importPath, out library);
    }

    // A plugin's source package is a file of the library of its import path, the only file of a library of its own, marked
    // as the package (PhysicalNamespaceSourceFile.IsPluginPackage). The files are read here, once, and the merge keeps them.
    public SdkLibraryRegistry WithSdkPlugins(SdkPluginRegistry pluginRegistry)
    {
        var composed = libraries.ToDictionary(pair => pair.Key, pair => new SdkLibrary(pair.Key, (catalog, request) =>
        {
            var source = pair.Value.SourceSetForTarget(catalog, request);
            return source with { Files = source.Files.Select(file => file.Read()).ToArray() };
        }), StringComparer.Ordinal);
        foreach (var plugin in pluginRegistry.Plugins)
        {
            var package = plugin.SourcePackage;
            composed.TryGetValue(package.ImportPath, out var existing);
            composed[package.ImportPath] = new SdkLibrary(package.ImportPath, (catalog, request) =>
            {
                var sourceSet = existing?.SourceSetForTarget(catalog, request) ?? new SdkLibrarySourceSet([], [], []);
                var pluginFile = (PhysicalNamespaceSourceFile.OfSdk($"<sdk plugin {package.ImportPath}>", package.Source) with { IsPluginPackage = true }).Read();
                return sourceSet with { Files = [.. sourceSet.Files, pluginFile] };
            });
        }

        return new SdkLibraryRegistry(composed.Values);
    }

    public static SdkLibraryRegistry FromDirectories(IEnumerable<string> libraryPaths)
    {
        var resolvedLibraries = new List<SdkLibrary>();
        var declaredBy = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var manifestPath in libraryPaths
            .SelectMany(DiscoverManifests)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal))
        {
            var manifest = ReadManifest(manifestPath);
            var layout = Layout(manifest);
            if (!declaredBy.TryAdd(layout.ImportPath, manifestPath))
            {
                throw manifest.Error(DiagnosticCodes.SdkCompositionConflict,
                    $"Library import '{layout.ImportPath}' is also declared by '{declaredBy[layout.ImportPath]}'. Select one SDK product.", manifest.Value.ImportProperty);
            }

            resolvedLibraries.Add(LoadManifest(manifest, layout));
        }

        return new SdkLibraryRegistry(resolvedLibraries);
    }

    /// <summary>
    /// The library manifests a library path names: the file itself, the directory's <c>retrosharp-library.json</c>, or
    /// else that of each of its subdirectories, in order.
    /// </summary>
    public static IEnumerable<string> DiscoverManifests(string libraryPath) => DiscoverManifests(libraryPath, SourceSpan.Program);

    public static IEnumerable<string> DiscoverManifests(string libraryPath, SourceSpan declaredAt)
    {
        var fullPath = Path.GetFullPath(libraryPath);
        if (File.Exists(fullPath))
        {
            yield return fullPath;
            yield break;
        }

        if (!Directory.Exists(fullPath))
        {
            throw Diagnostics.Error(declaredAt, DiagnosticCodes.SdkFileNotFound, $"Library path '{libraryPath}' does not exist.");
        }

        var manifestPath = Path.Combine(fullPath, ManifestFileName);
        if (File.Exists(manifestPath))
        {
            yield return manifestPath;
            yield break;
        }

        foreach (var directory in Directory.EnumerateDirectories(fullPath).OrderBy(path => path, StringComparer.Ordinal))
        {
            var childManifestPath = Path.Combine(directory, ManifestFileName);
            if (File.Exists(childManifestPath))
            {
                yield return childManifestPath;
            }
        }
    }

    /// <summary>
    /// What a library manifest says of its source files: the name code imports it by, the files, resolved inside its
    /// package, and, for <c>namespaceMode</c> <c>"physical"</c>, the root namespace (its import unless it names one) and the
    /// source root (<c>src</c> unless it names one) that give each file its namespace
    /// (<see cref="PhysicalNamespaceSourceComposer.NamespaceOf"/>).
    /// </summary>
    public static SdkLibraryLayout ReadLayout(string manifestPath) => Layout(ReadManifest(manifestPath));
    /// <summary>
    /// A library manifest, with its text, which places each error of the author's at the value that causes it
    /// (<see cref="JsonLocations"/>).
    /// </summary>
    private sealed record LibraryManifest(SourceFile File, SdkLibraryManifest Value)
    {
        public CompilerDiagnosticException Error(string code, string message, params object[] at) =>
            Diagnostics.Error(JsonLocations.Of(File, at), code, message);
    }

    private static LibraryManifest ReadManifest(string manifestPath)
    {
        var (file, manifest) = Deserialize<SdkLibraryManifest>(manifestPath);
        return new LibraryManifest(file, manifest);
    }

    /// <summary>
    /// The manifest at <paramref name="manifestPath"/> as <typeparamref name="T"/>, which reads only the properties it
    /// declares: a value it does not declare, of whatever kind, is not read.
    /// </summary>
    private static (SourceFile File, T Value) Deserialize<T>(string manifestPath)
        where T : SdkLibraryImport
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        };
        var file = new SourceFile(Path.GetFullPath(manifestPath), InputFiles.ReadAllText(manifestPath));
        try
        {
            return (file, JsonSerializer.Deserialize<T>(file.Text, options)
                ?? throw Diagnostics.Error(JsonLocations.Of(file), DiagnosticCodes.SdkLibraryManifestInvalid, "The RetroSharp library manifest is empty."));
        }
        catch (JsonException ex)
        {
            throw Diagnostics.Error(JsonLocations.Of(file, ex), DiagnosticCodes.SdkLibraryManifestInvalid,
                "Invalid RetroSharp library manifest. Check the JSON syntax and value types at the highlighted entry.", ex);
        }
    }

    /// <summary>
    /// The name code imports a library by: its manifest's <c>importPath</c>, else its <c>import</c>. Only the import is
    /// read, so composing the products of a project does not fail on a library the build later rejects for another reason.
    /// </summary>
    public static SdkLibraryImportDeclaration ReadImport(string manifestPath)
    {
        var (file, declared) = Deserialize<SdkLibraryImport>(manifestPath);
        return new(ImportOf(file, declared), JsonLocations.Of(file, declared.ImportProperty));
    }

    /// <summary>
    /// The name code imports the library at <paramref name="manifestPath"/> by (<see cref="ReadImport"/>), which must
    /// support each of <paramref name="targetIds"/>, as a build for that target requires it. Only its import and its
    /// targets are read.
    /// </summary>
    public static SdkLibraryImportDeclaration ReadImportFor(string manifestPath, IEnumerable<string> targetIds,
        IReadOnlyDictionary<string, SourceSpan>? requests = null)
    {
        var (file, declared) = Deserialize<SdkLibraryTargets>(manifestPath);
        var importPath = ImportOf(file, declared);
        var targets = TargetsOf(declared);
        foreach (var targetId in targetIds)
        {
            ValidateTarget(file, importPath, targets, targetId, requests?.GetValueOrDefault(importPath) ?? default);
        }

        return new(importPath, JsonLocations.Of(file, declared.ImportProperty));
    }

    /// <summary>The targets declared by a library in the dependency inventory.</summary>
    public static IReadOnlyList<string> ReadTargets(string manifestPath) =>
        Deserialize<SdkLibraryTargets>(manifestPath).Value.Targets ?? [];

    private static IReadOnlySet<string> TargetsOf(SdkLibraryTargets declared) => (declared.Targets ?? [])
        .Where(target => !string.IsNullOrWhiteSpace(target))
        .ToHashSet(StringComparer.Ordinal);

    private static string ImportOf(SourceFile file, SdkLibraryImport declared)
    {
        var importPath = (declared.ImportPath ?? declared.Import)?.Trim();
        return !string.IsNullOrWhiteSpace(importPath)
            ? importPath
            : throw Diagnostics.Error(JsonLocations.Of(file, declared.ImportProperty), DiagnosticCodes.SdkLibraryManifestInvalid,
                "The RetroSharp library manifest must declare an import path.");
    }

    private static SdkLibraryLayout Layout(LibraryManifest read)
    {
        var manifest = read.Value;
        var importPath = ImportOf(read.File, read.Value);
        var sources = manifest.Sources ?? [];
        if (sources.Length == 0)
        {
            throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid, "The RetroSharp library manifest must list at least one source file.", "sources");
        }

        var directory = Path.GetDirectoryName(read.File.Path)
            ?? throw new InternalCompilerError($"The library manifest '{read.File.Path}' has no directory.");
        var resolved = sources.Select((sourcePath, index) => (Declared: sourcePath, Path: ResolvePackageItemPath(read, directory, sourcePath, "source path", "sources", index))).ToArray();
        if (string.IsNullOrWhiteSpace(manifest.NamespaceMode))
        {
            return new SdkLibraryLayout(importPath, resolved, null);
        }

        if (!string.Equals(manifest.NamespaceMode, "physical", StringComparison.OrdinalIgnoreCase))
        {
            throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid, $"The RetroSharp library manifest declares unsupported namespaceMode '{manifest.NamespaceMode}'.", "namespaceMode");
        }

        var sourceRoot = ResolvePackageItemPath(read, directory, manifest.SourceRoot ?? "src", "sourceRoot", "sourceRoot");
        var rootNamespace = string.IsNullOrWhiteSpace(manifest.RootNamespace)
            ? importPath
            : manifest.RootNamespace;
        PhysicalNamespaceSourceComposer.ValidateRootNamespace(rootNamespace, read.File,
            string.IsNullOrWhiteSpace(manifest.RootNamespace) ? manifest.ImportProperty : "rootNamespace", DiagnosticCodes.SdkLibraryManifestInvalid);
        return new SdkLibraryLayout(importPath, resolved, (rootNamespace, sourceRoot));
    }

    private static SdkLibrary LoadManifest(LibraryManifest read, SdkLibraryLayout layout)
    {
        var manifest = read.Value;
        var importPath = layout.ImportPath;
        var targets = TargetsOf(manifest);
        var resourceFactoryContracts = ReadResourceFactoryContracts(read, importPath);
        var requirementEffects = ReadRequirementEffects(read, importPath);
        var sourceFiles = layout.DeclaredSources.Select((source, index) => ReadPackageSourceFile(read, source.Declared, source.Path, index)).ToArray();

        SdkLibrarySourceSet sourceSet;
        if (layout.Physical is { } physical)
        {
            var sourceGroup = new PhysicalNamespaceSourceGroup(sourceFiles, physical.RootNamespace, physical.SourceRoot);
            var composition = PhysicalNamespaceSourceComposer.ComposeProgram([sourceGroup], [], null, []);
            ValidateRequirementEffectSourceContracts(composition.Program, requirementEffects);
            sourceSet = SdkLibrarySourceSet.Of(sourceGroup) with
            {
                ResourceFactoryContracts = resourceFactoryContracts,
                RequirementEffects = requirementEffects,
            };
        }
        else
        {
            ValidateRequirementEffectSourceContracts(
                new RetroSharpParser().Parse(sourceFiles.Select(file => file.Read().Tree!).ToArray()).Value,
                requirementEffects);
            sourceSet = new SdkLibrarySourceSet(sourceFiles, resourceFactoryContracts, requirementEffects);
        }

        return new SdkLibrary(
            importPath,
            (catalog, request) =>
            {
                ValidateTarget(read.File, importPath, targets, catalog.TargetId, request);
                return sourceSet;
            });
    }

    private static void ValidateRequirementEffectSourceContracts(
        ProgramSyntax program,
        IReadOnlyList<SdkRequirementEffectMetadata> requirementEffects)
    {
        if (requirementEffects.Count == 0)
        {
            return;
        }

        SdkRequirementEffectContractValidator.ValidateSource(LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(program)), requirementEffects);
    }

    private static IReadOnlyList<SdkRequirementEffectMetadata> ReadRequirementEffects(LibraryManifest read, string importPath)
    {
        var effects = new List<SdkRequirementEffectMetadata>();
        var declared = read.Value.RequirementEffects ?? [];
        for (var index = 0; index < declared.Length; index++)
        {
            var effect = declared[index];
            if (effect is null
                || string.IsNullOrWhiteSpace(effect.IntrinsicId)
                || !Enum.TryParse<SdkRequirementEffectKind>(effect.Kind, ignoreCase: true, out var kind))
            {
                throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                    $"Package '{importPath}' requirement effect metadata must declare a valid intrinsicId and kind.", "requirementEffects", index);
            }

            var intrinsicId = effect.IntrinsicId.Trim();
            if (effect.Bindings is null)
            {
                throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                    $"Package '{importPath}' requirement effect operation '{intrinsicId}' must declare bindings (use [] when it consumes no resource).", "requirementEffects", index);
            }

            var bindings = new List<SdkRequirementEffectBinding>();
            for (var bindingIndex = 0; bindingIndex < effect.Bindings.Length; bindingIndex++)
            {
                var binding = effect.Bindings[bindingIndex];
                object[] at = ["requirementEffects", index, "bindings", bindingIndex];
                var parameterName = binding?.Parameter?.Trim();
                var resourceId = binding?.ResourceId?.Trim();
                if (string.IsNullOrWhiteSpace(parameterName) || string.IsNullOrWhiteSpace(resourceId))
                {
                    throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                        $"Package '{importPath}' requirement effect operation '{intrinsicId}' has a binding with an empty or invalid parameter or resourceId.", at);
                }

                if (bindings.Any(candidate => string.Equals(candidate.ParameterName, parameterName, StringComparison.Ordinal)))
                {
                    throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                        $"Package '{importPath}' requirement effect operation '{intrinsicId}' declares parameter binding '{parameterName}' more than once.", at);
                }

                // Whether a factory of the package produces the resource, its manifest's or a loaded plugin's, the
                // preparation decides, which knows the plugins.
                bindings.Add(new SdkRequirementEffectBinding(parameterName, resourceId, JsonLocations.Of(read.File, at)));
            }

            var persistent = kind is
                SdkRequirementEffectKind.PersistentStart or
                SdkRequirementEffectKind.PersistentStop or
                SdkRequirementEffectKind.PersistentUnwitnessed or
                SdkRequirementEffectKind.PersistentAdvance or
                SdkRequirementEffectKind.PersistentActive;
            if (persistent && string.IsNullOrWhiteSpace(effect.Channel))
            {
                throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                    $"Package '{importPath}' persistent requirement effect operation '{intrinsicId}' must declare a channel.", "requirementEffects", index);
            }

            if (effects.Any(earlier => string.Equals(earlier.IntrinsicId, intrinsicId, StringComparison.Ordinal)))
            {
                throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                    $"Package '{importPath}' declares requirement effect operation '{intrinsicId}' more than once.", "requirementEffects", index);
            }

            effects.Add(new SdkRequirementEffectMetadata(
                intrinsicId,
                kind,
                importPath,
                bindings,
                string.IsNullOrWhiteSpace(effect.Channel) ? null : effect.Channel.Trim(),
                JsonLocations.Of(read.File, "requirementEffects", index, "intrinsicId")));
        }

        return effects.OrderBy(effect => effect.IntrinsicId, StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<SdkResourceFactoryContract> ReadResourceFactoryContracts(LibraryManifest read, string importPath)
    {
        var contracts = new List<SdkResourceFactoryContract>();
        var declared = read.Value.ResourceFactories ?? [];
        for (var index = 0; index < declared.Length; index++)
        {
            var factory = declared[index];
            if (factory is null
                || string.IsNullOrWhiteSpace(factory.ResourceId)
                || string.IsNullOrWhiteSpace(factory.Factory)
                || string.IsNullOrWhiteSpace(factory.DeclarationType))
            {
                throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                    "The resource factory metadata must declare resourceId, factory, and declarationType.", "resourceFactories", index);
            }

            if (factory.Forms is not { Length: > 0 })
            {
                throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                    $"Resource factory '{factory.Factory}' must declare at least one form.", "resourceFactories", index, "forms");
            }

            var forms = factory.Forms.Select((form, formIndex) =>
            {
                if (form is null)
                {
                    throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                        $"Resource factory '{factory.Factory}' declares a null form; a form without operands is {{ }}.", "resourceFactories", index, "forms", formIndex);
                }

                return new SdkResourceFactoryForm((form.Operands ?? []).Select((operand, operandIndex) =>
                {
                    if (operand is null
                        || string.IsNullOrWhiteSpace(operand.Name)
                        || !Enum.TryParse<SdkResourceFactoryOperandRole>(operand.Role, ignoreCase: true, out var role))
                    {
                        throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid,
                            $"Resource factory '{factory.Factory}' has an operand with an invalid name or role '{operand?.Role}'.",
                            "resourceFactories", index, "forms", formIndex, "operands", operandIndex);
                    }

                    return new SdkResourceFactoryOperandContract(
                        operand.Name,
                        role,
                        operand.DefaultValue,
                        operand.Minimum,
                        operand.Maximum,
                        operand.Variadic);
                }).ToArray());
            }).ToArray();
            contracts.Add(new SdkResourceFactoryContract(
                factory.ResourceId,
                factory.Factory,
                factory.DeclarationType,
                forms,
                importPath,
                JsonLocations.Of(read.File, "resourceFactories", index, "factory")));
        }

        SdkResourceDeclarationRegistry.RequireUniqueFactories(contracts);
        return contracts;
    }

    private static void ValidateTarget(SourceFile file, string importPath, IReadOnlySet<string> targets, string targetId, SourceSpan request)
    {
        if (targets.Count != 0 && !targets.Contains(targetId))
        {
            throw Diagnostics.Error(request.Document is null ? JsonLocations.Of(file, "targets") : request, DiagnosticCodes.SdkTargetUnsupported,
                $"Library '{importPath}' does not support target '{targetId}'. Choose a supported target ({string.Join(", ", targets)}) or use a different library.");
        }
    }

    private static PhysicalNamespaceSourceFile ReadPackageSourceFile(LibraryManifest read, string sourcePath, string fullSourcePath, int index)
    {
        if (!File.Exists(fullSourcePath))
        {
            throw read.Error(DiagnosticCodes.SdkFileNotFound, $"RetroSharp library source '{sourcePath}' was not found.", "sources", index);
        }

        return ReadValidatedSource(new PhysicalNamespaceSourceFile(fullSourcePath, InputFiles.ReadAllText(fullSourcePath)) { IsLibrary = true });
    }

    // A library file is read once, where it is loaded, and checked there, so its errors are placed in it: its syntax,
    // and the rules of the language its declarations break, which the bind reports.
    private static PhysicalNamespaceSourceFile ReadValidatedSource(PhysicalNamespaceSourceFile file)
    {
        var read = file.Read();
        var parse = new RetroSharpParser().Parse([read.Tree!]);
        if (parse.IsFailure)
        {
            throw parse.Error;
        }

        LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(parse.Value));
        return read;
    }

    private static string ResolvePackageItemPath(LibraryManifest read, string directory, string path, string pathKind, params object[] at)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid, $"The {pathKind} must be a non-empty path.", at);
        }

        // A NUL is the one character no path can hold; Path.GetFullPath rejects it with an ArgumentException.
        if (path.Contains('\0'))
        {
            throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid, $"The {pathKind} holds a NUL character, which no path can hold.", at);
        }

        if (Path.IsPathRooted(path))
        {
            throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid, $"The {pathKind} '{path}' must be relative.", at);
        }

        var fullPath = Path.GetFullPath(Path.Combine(directory, path));
        if (fullPath != directory
            && !fullPath.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw read.Error(DiagnosticCodes.SdkLibraryManifestInvalid, $"The {pathKind} '{path}' must stay inside the package directory.", at);
        }

        return fullPath;
    }

    /// <summary>The part of a library manifest that names its import, which can be read without the rest.</summary>
    private record SdkLibraryImport
    {
        public string? Import { get; init; }
        public string? ImportPath { get; init; }

        /// <summary>The property that names the import: <c>importPath</c>, else <c>import</c>.</summary>
        public string ImportProperty => ImportPath is not null ? "importPath" : "import";
    }

    /// <summary>The part of a library manifest that names its import and the targets it supports.</summary>
    private record SdkLibraryTargets : SdkLibraryImport
    {
        public string[]? Targets { get; init; }
    }

    private sealed record SdkLibraryManifest : SdkLibraryTargets
    {
        public string[]? Sources { get; init; }
        public string? RootNamespace { get; init; }
        public string? SourceRoot { get; init; }
        public string? NamespaceMode { get; init; }
        public SdkLibraryResourceFactoryManifest[]? ResourceFactories { get; init; }
        public SdkLibraryRequirementEffectManifest[]? RequirementEffects { get; init; }
    }

    private sealed record SdkLibraryRequirementEffectManifest
    {
        public string? IntrinsicId { get; init; }
        public string? Kind { get; init; }
        public string? Channel { get; init; }
        public SdkLibraryRequirementEffectBindingManifest[]? Bindings { get; init; }
    }

    private sealed record SdkLibraryRequirementEffectBindingManifest
    {
        public string? Parameter { get; init; }
        public string? ResourceId { get; init; }
    }

    private sealed record SdkLibraryResourceFactoryManifest
    {
        public string? ResourceId { get; init; }
        public string? Factory { get; init; }
        public string? DeclarationType { get; init; }
        public SdkLibraryResourceFactoryFormManifest[]? Forms { get; init; }
    }

    private sealed record SdkLibraryResourceFactoryFormManifest
    {
        public SdkLibraryResourceFactoryOperandManifest[]? Operands { get; init; }
    }

    private sealed record SdkLibraryResourceFactoryOperandManifest
    {
        public string? Name { get; init; }
        public string? Role { get; init; }

        [JsonPropertyName("default")]
        public int? DefaultValue { get; init; }

        [JsonPropertyName("min")]
        public int? Minimum { get; init; }

        [JsonPropertyName("max")]
        public int? Maximum { get; init; }

        public bool Variadic { get; init; }
    }
}

/// <summary>What a library manifest says of its source files (<see cref="SdkLibraryRegistry.ReadLayout"/>).</summary>
/// <param name="DeclaredSources">Each source as the manifest writes it and its full path.</param>
/// <param name="Physical">The root namespace and source root of <c>namespaceMode</c> <c>"physical"</c>; null otherwise.</param>
public sealed record SdkLibraryLayout(
    string ImportPath,
    IReadOnlyList<(string Declared, string Path)> DeclaredSources,
    (string RootNamespace, string SourceRoot)? Physical)
{
    /// <summary>The full path of each source, in the manifest's order.</summary>
    public IEnumerable<string> Sources => DeclaredSources.Select(source => source.Path);
}
