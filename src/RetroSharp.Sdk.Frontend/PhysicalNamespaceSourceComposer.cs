namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using RetroSharp.Core;

/// <summary>
/// Composes the files of physical namespaces, each file's namespace given by its folder under the group's source root,
/// with the files that consume them: each declaration of a namespace takes its internal name
/// (<see cref="NamespaceCoinage"/>), and that name is written wherever the bind of the program finds the declaration, into
/// the trees read (<see cref="ComposeProgram"/>). It resolves no name itself.
/// </summary>
public static class PhysicalNamespaceSourceComposer
{
    /// <summary>
    /// The program the physical groups and their consumers make, each file read once, with every internal name written
    /// into its tree, and the physical files' declarations as their authors wrote them and as the program names them.
    /// </summary>
    internal sealed record ProgramComposition(ProgramSyntax Program, IReadOnlyList<NamespacedDeclaration> Definitions);

    /// <summary>
    /// The program of the physical libraries, the plain libraries' files, the author's project when its files are in
    /// namespaces, and the files that consume them all, in that order, as the language reads it: each file read once, its
    /// nodes where their author wrote them, the physical files each in its namespace. The libraries' roots are the
    /// namespaces every file opens, and the project's files are the author's (<see cref="NamespaceCoinage.Authored"/>). The
    /// coinage names each namespaced declaration, rejecting a name two declarations would share at the later one, and the
    /// bind every name; the lowering writes each internal name into the trees read.
    /// </summary>
    internal static ProgramComposition ComposeProgram(
        IReadOnlyList<PhysicalNamespaceSourceGroup> libraries,
        IReadOnlyList<PhysicalNamespaceSourceFile> plainLibraries,
        PhysicalNamespaceSourceGroup? project,
        IReadOnlyList<PhysicalNamespaceSourceFile> consumers)
    {
        var libraryGroups = libraries.Select(NormalizeSourceGroup).ToList();
        var projectGroup = project is null ? null : NormalizeSourceGroup(project);
        var libraryUnits = libraryGroups
            .SelectMany(group => group.Files.Select(file => SourceUnit.FromPhysical(file, group.RootNamespace, group.SourceRoot)))
            .ToList();
        var projectUnits = projectGroup?.Files.Select(file => SourceUnit.FromPhysical(file, projectGroup.RootNamespace, projectGroup.SourceRoot)).ToList() ?? [];
        var physicalUnits = libraryUnits.Concat(projectUnits).ToList();
        var units = libraryUnits
            .Concat(plainLibraries.Select(SourceUnit.FromConsumer))
            .Concat(projectUnits)
            .Concat(consumers.Select(SourceUnit.FromConsumer))
            .ToList();
        var parse = new RetroSharpParser().Parse(units.Select(unit => unit.Tree).ToArray());
        if (parse.IsFailure)
        {
            throw parse.Error;
        }

        var coinage = NamespaceCoinage.Coin(
            parse.Value,
            libraryGroups.Select(group => group.RootNamespace).ToArray(),
            projectUnits.Select(unit => unit.Tree.File).ToHashSet());
        if (coinage.Collision() is { } collision)
        {
            throw RetroSharp.Core.Diagnostics.Error(collision.At.Span, collision.Code, collision.Message);
        }

        var physicalFiles = physicalUnits.Select(unit => unit.Tree.File).ToHashSet();
        return new ProgramComposition(
            coinage.Lower(coinage.Bind()),
            coinage.Declarations.Where(declaration => declaration.Node.Span.Document is { } document && physicalFiles.Contains(document)).ToList());
    }

    /// <summary>The root namespace, name by name: the namespace of a physical group's virtual files, such as a plugin's source package.</summary>
    public static IReadOnlyList<string> NormalizeRootNamespace(string rootNamespace) =>
        TryNormalizeRootNamespace(rootNamespace) ?? throw new InternalCompilerError("Physical namespace mode requires a root namespace.");

    /// <summary>Check the effective root while the manifest property that supplied it is known.</summary>
    public static void ValidateRootNamespace(string rootNamespace, SourceFile file, string property, string code)
    {
        if (TryNormalizeRootNamespace(rootNamespace) is null)
            throw Diagnostics.Error(JsonLocations.Of(file, property), code,
                "A physical namespace needs at least one name. Set rootNamespace to a name such as 'Game'.");
    }

    /// <summary>The root namespace, name by name, as <see cref="NormalizeRootNamespace"/> gives it; null when it names nothing.</summary>
    private static IReadOnlyList<string>? TryNormalizeRootNamespace(string rootNamespace)
    {
        var segments = rootNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return segments.Length == 0 ? null : segments.Select(NamespaceCoinage.NormalizeIdentifier).ToList();
    }

    /// <summary>A root namespace as the coinage names it (<see cref="NamespaceCoinage.Roots"/>), such as <c>Game</c> or a library's root namespace.</summary>
    public static string RootNamespaceOf(string rootNamespace) => string.Join(".", NormalizeRootNamespace(rootNamespace));

    // A virtual file, such as a plugin's source package, is in the root namespace.
    private static IReadOnlyList<string> NamespaceForFile(PhysicalNamespaceSourceFile file, string rootNamespace, string sourceRoot) =>
        file.Document is { IsVirtual: true } ? NormalizeRootNamespace(rootNamespace) : NamespaceOf(file.Path, rootNamespace, sourceRoot);

    /// <summary>
    /// The namespace, name by name, of a file of a physical group: the root namespace, then the folders from the source
    /// root to the file, each spelled as <see cref="NamespaceCoinage.NormalizeSegment"/> spells it; a file outside the
    /// source root is in the root namespace.
    /// </summary>
    public static IReadOnlyList<string> NamespaceOf(string path, string rootNamespace, string sourceRoot)
    {
        var root = NormalizeRootNamespace(rootNamespace);
        sourceRoot = Path.GetFullPath(sourceRoot);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? sourceRoot;
        var relativeDirectory = Path.GetRelativePath(sourceRoot, directory);
        if (relativeDirectory == "." || relativeDirectory.StartsWith("..", StringComparison.Ordinal))
        {
            return root;
        }

        var segments = relativeDirectory
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Where(segment => !string.IsNullOrWhiteSpace(segment))
            .Select(NamespaceCoinage.NormalizeSegment);
        return root.Concat(segments).ToList();
    }

    /// <summary>The file as read once; a syntax error is the parser's, placed where the author wrote the file's text.</summary>
    internal static PhysicalNamespaceSourceFile Read(PhysicalNamespaceSourceFile file)
    {
        var read = file.Read();
        return read.Tree!.SyntaxErrors.Count == 0 ? read : throw new RetroSharp.Core.CompilerDiagnosticException(read.Tree.SyntaxErrors);
    }

    private static PhysicalNamespaceSourceGroup NormalizeSourceGroup(PhysicalNamespaceSourceGroup sourceGroup)
    {
        return new PhysicalNamespaceSourceGroup(
            sourceGroup.Files,
            RootNamespaceOf(sourceGroup.RootNamespace),
            Path.GetFullPath(sourceGroup.SourceRoot));
    }

    /// <summary>A file of the composition, as read, and its tree with its namespace (empty for a consumer).</summary>
    private sealed record SourceUnit(PhysicalNamespaceSourceFile File, IReadOnlyList<string> Namespace)
    {
        public SourceTree Tree { get; } = File.Tree! with { Namespace = Namespace };

        public static SourceUnit FromPhysical(PhysicalNamespaceSourceFile file, string rootNamespace, string sourceRoot)
        {
            var read = Read(file);
            return new SourceUnit(read, NamespaceForFile(read, rootNamespace, sourceRoot));
        }

        public static SourceUnit FromConsumer(PhysicalNamespaceSourceFile file) => new(Read(file), []);
    }
}

public sealed record PhysicalNamespaceSourceFile(string Path, string Source)
{
    /// <summary>Where the file's text comes from when it is not the file itself, such as a virtual document or a plain project's concatenated text.</summary>
    internal Func<int, int, SourceSpan>? Origin { get; init; }

    /// <summary>The document the origin answers with, when the file is a document and already has an origin.</summary>
    public RetroSharp.Core.SourceFile? Document { get; init; }

    /// <summary>Whether the file is the SDK's source rather than code the author wrote.</summary>
    internal bool IsLibrary { get; init; }

    /// <summary>Whether the file is a plugin's source package, whose extension points are the services of the plugin's loop.</summary>
    public bool IsPluginPackage { get; init; }

    /// <summary>Text the SDK supplies that no file on disk holds, such as a plugin's source package: a virtual library document of its own.</summary>
    internal static PhysicalNamespaceSourceFile OfSdk(string name, string text) => OfText(name, text, isLibrary: true);

    /// <summary>Text no file on disk holds, in a virtual document of its own: the SDK's, or a text the author's project is.</summary>
    internal static PhysicalNamespaceSourceFile OfText(string name, string text, bool isLibrary)
    {
        var document = new RetroSharp.Core.SourceFile(name, text) { IsLibrary = isLibrary, IsVirtual = true };
        return new PhysicalNamespaceSourceFile(name, text) { Origin = SourceOrigin.InDocument(document), Document = document, IsLibrary = isLibrary };
    }

    /// <summary>The file as the grammar read it, once <see cref="Read"/> has; a copy with other text reads its own.</summary>
    internal SourceTree? Tree { get; private init; }

    /// <summary>
    /// The file read once: its document fixed, so every span and origin of it names the same one, and its grammar tree,
    /// syntax errors included. The tree is read in the file's document when that is the file's text, otherwise in a
    /// virtual document of the text, whose ranges its origin places.
    /// </summary>
    internal PhysicalNamespaceSourceFile Read()
    {
        if (Tree is { } tree && tree.File.Text == Source) return this;
        var (origin, document) = Resolve();
        var read = document is not null && document.Text == Source ? document : new RetroSharp.Core.SourceFile(Path, Source) { IsVirtual = true };
        return this with { Origin = origin, Document = document, Tree = new RetroSharp.Parser.RetroSharpParser().Read(read, SourceOrigin.Placed(origin)) };
    }

    /// <summary>Where the file's text comes from and, when it is the file itself, the document the origin answers with.</summary>
    private (Func<int, int, SourceSpan> Origin, RetroSharp.Core.SourceFile? Document) Resolve()
    {
        if (Origin is not null) return (Origin, Document);
        var document = new RetroSharp.Core.SourceFile(System.IO.Path.GetFullPath(Path), Source) { IsLibrary = IsLibrary };
        return (SourceOrigin.InDocument(document), document);
    }
}

public sealed record PhysicalNamespaceSourceGroup(
    IReadOnlyList<PhysicalNamespaceSourceFile> Files,
    string RootNamespace,
    string SourceRoot);
