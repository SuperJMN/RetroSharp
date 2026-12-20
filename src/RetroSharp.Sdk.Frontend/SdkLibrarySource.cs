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

    /// <summary>The files that consume the libraries, as the merge read them (a plain project's text, the generated assets), which a later composition takes as they are.</summary>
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
    /// internal name of each namespaced declaration into the trees read, wherever the bind finds that declaration; a
    /// plain project's files share one scope, as one text (<see cref="ConcatenateSources"/>).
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
        IReadOnlyList<PhysicalNamespaceSourceFile> consumers =
        [
            .. read.Physical is null ? [ConcatenateSources(read.Files).Read()] : Array.Empty<PhysicalNamespaceSourceFile>(),
            .. (generated ?? []).Select(file => file.Read()),
        ];
        return Compose(read.Physical, consumers, ResolveLibrarySourceSets(
            catalog,
            registry,
            read.Imports.Concat(consumers.SelectMany(file => file.Tree!.Imports)).Concat(libraryImportPaths ?? [])));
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
        var duplicate = effects
            .GroupBy(effect => effect.IntrinsicId, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            var packages = duplicate
                .Select(effect => effect.PackageImportPath)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(importPath => importPath, StringComparer.Ordinal);
            throw new InvalidOperationException(
                $"Requirement effect operation '{duplicate.Key}' is declared by more than one source package: {string.Join(", ", packages)}.");
        }

        return effects;
    }

    private static SdkLibrary ResolveLibrary(SdkLibraryRegistry registry, string importPath)
    {
        if (!registry.TryResolve(importPath, out var library))
        {
            throw new InvalidOperationException($"Unknown import '{importPath}'.");
        }

        return library!;
    }

    // The libraries the imports name and those they import in turn, each after the libraries it imports, its files read.
    private static IReadOnlyList<(string ImportPath, SdkLibrarySourceSet SourceSet)> ResolveLibrarySourceSets(
        TargetIntrinsicCatalog catalog,
        SdkLibraryRegistry registry,
        IEnumerable<string> rootImportPaths)
    {
        var sourceSets = new List<(string ImportPath, SdkLibrarySourceSet SourceSet)>();
        var resolved = new HashSet<string>(StringComparer.Ordinal);
        var resolving = new HashSet<string>(StringComparer.Ordinal);

        foreach (var importPath in rootImportPaths.Distinct(StringComparer.Ordinal))
        {
            Visit(importPath);
        }

        return sourceSets;

        void Visit(string importPath)
        {
            if (resolved.Contains(importPath)) return;
            if (!resolving.Add(importPath))
            {
                throw new InvalidOperationException($"SDK library imports contain a cycle at '{importPath}'.");
            }

            var sourceSet = ResolveLibrary(registry, importPath).SourceSetForTarget(catalog);
            sourceSet = sourceSet with { Files = sourceSet.Files.Select(file => file.Read()).ToArray() };
            foreach (var dependency in sourceSet.Files.SelectMany(file => file.Tree!.Imports))
            {
                Visit(dependency);
            }

            resolving.Remove(importPath);
            resolved.Add(importPath);
            sourceSets.Add((importPath, sourceSet));
        }
    }

    /// <summary>
    /// The text of a plain project's files, which share one scope: the header of every file, its imports and usings each
    /// once in project order, as one line, then each file with a line break at its end, its directives blanked in place,
    /// so no line of any file moves. Each part of the text is placed back in the file it comes from; the header, which no
    /// file holds, has no origin.
    /// </summary>
    private static PhysicalNamespaceSourceFile ConcatenateSources(IReadOnlyList<PhysicalNamespaceSourceFile> sourceFiles)
    {
        var imports = new List<string>();
        var usings = new List<string>();
        var bodies = sourceFiles.Select(file =>
        {
            var program = file.Tree!.Program;
            imports.AddRange(file.Tree.Imports.Where(path => !imports.Contains(path)));
            usings.AddRange(program.usingDeclaration().Select(directive => directive.qualifiedIdentifier().GetText()).Where(path => !usings.Contains(path)));
            var blanked = file.Source.ToCharArray();
            foreach (var directive in program.importDeclaration().Concat<Antlr4.Runtime.ParserRuleContext>(program.usingDeclaration()))
            {
                for (var index = directive.Start.StartIndex; index <= directive.Stop.StopIndex; index++)
                {
                    blanked[index] = blanked[index] is '\n' or '\r' ? blanked[index] : ' ';
                }
            }

            return (Text: new string(blanked), file.Origin);
        }).ToArray();

        var header = string.Concat(imports.Select(path => $"import {path};").Concat(usings.Select(path => $"using {path};")));
        var origins = new SourceOriginMap().Append(header.Length, (_, _) => default);
        var composed = new System.Text.StringBuilder(header);
        foreach (var (body, origin) in bodies)
        {
            var text = body.EndsWith('\n') ? body : body + Environment.NewLine;
            origins.Append(body.Length, origin!).Append(text.Length - body.Length, (_, _) => default);
            composed.Append(text);
        }

        return new PhysicalNamespaceSourceFile("", composed.ToString()) { Origin = origins.ToOrigin };
    }
}
