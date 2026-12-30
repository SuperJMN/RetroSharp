namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The program the author's project and the libraries it imports make, each file its own tree, and what the libraries'
/// manifests declare.
/// </summary>
public sealed record SdkLibraryMergeResult(
    ProgramSyntax Program,
    IReadOnlyList<SdkResourceFactoryContract> ResourceFactoryContracts,
    IReadOnlyList<SdkRequirementEffectMetadata> RequirementEffects)
{
    /// <summary>
    /// The declarations of the files in namespaces, the physical libraries' and the author's, as their authors wrote them
    /// and as the program names them; none when the merge composed no namespace.
    /// </summary>
    public IReadOnlyList<NamespacedDeclaration> Definitions { get; init; } = [];

    /// <summary>The documents of each imported library's files, by its import path.</summary>
    public IReadOnlyDictionary<string, IReadOnlyCollection<SourceFile>> LibraryDocuments { get; init; } =
        new Dictionary<string, IReadOnlyCollection<SourceFile>>(StringComparer.Ordinal);

    /// <summary>The author's project when its files are in namespaces, read, which a later composition takes as it is.</summary>
    internal PhysicalNamespaceSourceGroup? Project { get; init; }

    /// <summary>The files that consume the libraries, as the merge read them (a plain project's files, the generated assets), which a later composition takes as they are.</summary>
    internal IReadOnlyList<PhysicalNamespaceSourceFile> Consumers { get; init; } = [];

    /// <summary>The imported libraries' source sets, their files read, each after those it imports.</summary>
    public IReadOnlyList<(string ImportPath, SdkLibrarySourceSet SourceSet)> Libraries { get; init; } = [];
}

public static class SdkLibrarySource
{
    /// <summary>
    /// Parses the author's project and <paramref name="generated"/> files with the libraries they import, or that
    /// <paramref name="libraryImportPaths"/> names, each file read once, in its own document, as its own tree. The
    /// program's order is the files' order: the files of the physical libraries, then those of the plain libraries in
    /// import order, then the author's, then the generated ones. A project whose files are in namespaces is composed in
    /// them with the physical libraries (<see cref="PhysicalNamespaceSourceComposer.ComposeProgram"/>), which writes the
    /// internal name of each namespaced declaration into the trees read, wherever the bind finds that declaration. Plain
    /// files share top-level declarations and each keeps its own using directives.
    /// </summary>
    public static SdkLibraryMergeResult Merge(
        TargetIntrinsicCatalog catalog,
        SdkProjectSources project,
        SdkLibraryRegistry? registry = null,
        IReadOnlyList<string>? libraryImportPaths = null,
        IReadOnlyList<PhysicalNamespaceSourceFile>? generated = null)
    {
        registry ??= SdkLibraryRegistry.Default;
        var read = project.Read();
        var imports = read.Imports;
        var assets = (generated ?? []).Select(file => file.Read()).ToArray();
        IReadOnlyList<PhysicalNamespaceSourceFile> consumers =
        [
            .. read.Physical is null ? read.Files : [],
            .. assets,
        ];
        var locations = read.ImportLocations(registry, libraryImportPaths ?? []);
        var requests = imports.Concat(assets.SelectMany(file => file.Tree!.Imports))
            .Select(import => (import.Path, import.Span))
            .Concat((libraryImportPaths ?? []).Select(path => (path, locations.GetValueOrDefault(path))));
        return Compose(read.Physical, consumers, ResolveLibrarySourceSets(catalog, registry, requests));
    }

    /// <summary>
    /// The program of what <paramref name="merged"/> read, its project, its consumers and its libraries' files as they
    /// are, with <paramref name="added"/> appended to the files of the library of each import path: no file is read
    /// again, and each keeps its document.
    /// </summary>
    public static SdkLibraryMergeResult Compose(SdkLibraryMergeResult merged, IReadOnlyList<(string ImportPath, PhysicalNamespaceSourceFile File)> added) =>
        Compose(merged.Project, merged.Consumers, merged.Libraries.Select(library => (library.ImportPath, library.SourceSet with
        {
            Files = [.. library.SourceSet.Files, .. added.Where(file => file.ImportPath == library.ImportPath).Select(file => file.File.Read())],
        })).ToArray());

    private static SdkLibraryMergeResult Compose(
        PhysicalNamespaceSourceGroup? project,
        IReadOnlyList<PhysicalNamespaceSourceFile> consumers,
        IReadOnlyList<(string ImportPath, SdkLibrarySourceSet SourceSet)> libraries)
    {
        var librarySourceSets = libraries.Select(library => library.SourceSet).ToArray();
        var physicalLibrarySourceGroups = librarySourceSets
            .Select(sourceSet => sourceSet.PhysicalNamespace)
            .OfType<PhysicalNamespaceSourceGroup>()
            .ToArray();
        var plainLibraryFiles = librarySourceSets
            .Where(sourceSet => sourceSet.Physical is null)
            .SelectMany(sourceSet => sourceSet.Files)
            .ToArray();
        var composition = physicalLibrarySourceGroups.Length == 0 && project is null
            ? null
            : PhysicalNamespaceSourceComposer.ComposeProgram(physicalLibrarySourceGroups, plainLibraryFiles, project, consumers);
        return new SdkLibraryMergeResult(
            composition?.Program ?? Parse([.. plainLibraryFiles, .. consumers]),
            librarySourceSets.SelectMany(sourceSet => sourceSet.ResourceFactoryContracts).ToArray(),
            MergeRequirementEffects(librarySourceSets))
        {
            Definitions = composition?.Definitions ?? [],
            LibraryDocuments = libraries.ToDictionary(
                library => library.ImportPath,
                IReadOnlyCollection<SourceFile> (library) => library.SourceSet.Files.Select(file => file.Document!).ToHashSet(),
                StringComparer.Ordinal),
            Project = project,
            Consumers = consumers,
            Libraries = libraries,
        };
    }

    private static ProgramSyntax Parse(IReadOnlyList<PhysicalNamespaceSourceFile> files)
    {
        var parse = new RetroSharpParser().Parse(files.Select(file => file.Tree!).ToArray());
        if (parse.IsFailure)
        {
            throw parse.Error;
        }

        return parse.Value;
    }

    private static IReadOnlyList<SdkRequirementEffectMetadata> MergeRequirementEffects(
        IReadOnlyList<SdkLibrarySourceSet> sourceSets)
    {
        var effects = sourceSets
            .SelectMany(sourceSet => sourceSet.RequirementEffects)
            .OrderBy(effect => effect.IntrinsicId, StringComparer.Ordinal)
            .ToArray();
        SdkRequirementEffectContractValidator.RequireUniqueOperations(effects);
        return effects;
    }

    // The libraries the imports name and those they import in turn, each after the libraries it imports, its files read.
    private static IReadOnlyList<(string ImportPath, SdkLibrarySourceSet SourceSet)> ResolveLibrarySourceSets(
        TargetIntrinsicCatalog catalog,
        SdkLibraryRegistry registry,
        IEnumerable<(string Path, SourceSpan Span)> imports)
    {
        var sourceSets = new List<(string ImportPath, SdkLibrarySourceSet SourceSet)>();
        var resolved = new HashSet<string>(StringComparer.Ordinal);
        var resolving = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (path, span) in imports)
        {
            Visit(path, span);
        }

        return sourceSets;

        void Visit(string importPath, SourceSpan span)
        {
            if (resolved.Contains(importPath)) return;
            if (!resolving.Add(importPath))
            {
                throw Diagnostics.Error(span, DiagnosticCodes.SdkCompositionConflict,
                    $"Importing '{importPath}' here creates a cycle. Remove this import or move shared declarations into another library.");
            }

            if (!registry.TryResolve(importPath, out var library))
            {
                throw Diagnostics.Error(span.Document is null ? SourceSpan.Program : span, DiagnosticCodes.SdkUnknownImport,
                    $"Unknown import '{importPath}'. Check the library name or add its package to the project.");
            }

            var sourceSet = library!.SourceSetForTarget(catalog, span);
            sourceSet = sourceSet with { Files = sourceSet.Files.Select(file => file.Read()).ToArray() };
            foreach (var dependency in sourceSet.Files.SelectMany(file => file.Tree!.Imports))
            {
                Visit(dependency.Path, dependency.Span);
            }

            resolving.Remove(importPath);
            resolved.Add(importPath);
            sourceSets.Add((importPath, sourceSet));
        }
    }
}
