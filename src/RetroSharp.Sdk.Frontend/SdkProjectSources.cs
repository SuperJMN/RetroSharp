namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// The author's project as the compilation reads it: its files in project order and, for a project whose folders are
/// namespaces (<c>namespaceMode</c> <c>"physical"</c>), the project as a physical group, whose files the library merge
/// composes in their namespaces with the libraries' (<see cref="SdkLibrarySource.Merge"/>). A plain project's files share
/// declarations, with separate using directives. A text is a project of one plain file, in a virtual document of its own.
/// </summary>
public sealed class SdkProjectSources
{
    private SdkProjectSources(IReadOnlyList<PhysicalNamespaceSourceFile> files, PhysicalNamespaceSourceGroup? physical,
        IReadOnlyDictionary<string, SourceSpan>? declaredLibraries = null)
    {
        Files = files;
        Physical = physical;
        DeclaredLibraries = declaredLibraries;
    }

    /// <summary>The author's files, in project order.</summary>
    public IReadOnlyList<PhysicalNamespaceSourceFile> Files { get; }

    /// <summary>The project as a physical group, when its folders are namespaces.</summary>
    public PhysicalNamespaceSourceGroup? Physical { get; }

    /// <summary>Locations of explicit library imports in the project manifest, in declaration order.</summary>
    internal IReadOnlyDictionary<string, SourceSpan>? DeclaredLibraries { get; }

    public SdkProjectSources WithDeclaredLibraries(IReadOnlyDictionary<string, SourceSpan> libraries) =>
        new(Files, Physical, libraries);

    /// <summary>A project whose files declare names in the global namespace.</summary>
    public static SdkProjectSources Plain(IReadOnlyList<PhysicalNamespaceSourceFile> files) => new(files, null);

    /// <summary>A project each of whose files is in the namespace its folder under <paramref name="sourceRoot"/> gives.</summary>
    public static SdkProjectSources InNamespaces(IReadOnlyList<PhysicalNamespaceSourceFile> files, string rootNamespace, string sourceRoot) =>
        new(files, new PhysicalNamespaceSourceGroup(files, rootNamespace, sourceRoot));

    /// <summary>A text: a project of one plain file.</summary>
    public static implicit operator SdkProjectSources(string source) =>
        Plain([PhysicalNamespaceSourceFile.OfText("", source, isLibrary: false)]);

    /// <summary>
    /// The project with each file read once, in its own document; the syntax errors of all of them, lexer ones included,
    /// are thrown together in project order. A file already read is not read again.
    /// </summary>
    public SdkProjectSources Read()
    {
        var read = Files.Select(file => file.Read()).ToArray();
        var syntaxErrors = read.SelectMany(file => file.Tree!.SyntaxErrors).ToArray();
        if (syntaxErrors.Length > 0)
        {
            throw new CompilerDiagnosticException(syntaxErrors);
        }

        return new SdkProjectSources(read, Physical is { } group ? group with { Files = read } : null, DeclaredLibraries);
    }

    /// <summary>The imports of the files, once per path, in project order.</summary>
    internal IReadOnlyList<ImportSyntax> Imports => Read().Files.SelectMany(file => file.Tree!.Imports).DistinctBy(import => import.Path).ToArray();

    /// <summary>
    /// The requests already present in source, before plugin execution. A build may load a dependency automatically
    /// before the library that imports it. Preserve composition order and prefer the directive to the manifest entry.
    /// </summary>
    public IReadOnlyDictionary<string, SourceSpan> ImportLocations(SdkLibraryRegistry registry, IEnumerable<string> roots)
    {
        var locations = Imports.ToDictionary(import => import.Path, import => import.Span, StringComparer.Ordinal);
        var pending = new Queue<string>(locations.Keys.Concat(roots));
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryDequeue(out var name))
        {
            if (!visited.Add(name) || !registry.TryResolve(name, out var library)) continue;
            foreach (var import in library!.DeclaredImports)
                if (locations.TryAdd(import.Path, import.Span)) pending.Enqueue(import.Path);
        }

        if (DeclaredLibraries is not null)
            foreach (var (name, location) in DeclaredLibraries) locations.TryAdd(name, location);
        return locations;
    }

    /// <summary>The files' documents, in project order: the order of the bind's errors and of the tile names.</summary>
    public IReadOnlyList<SourceFile> Documents => Read().Files.Select(file => file.Document).OfType<SourceFile>().ToArray();
}
