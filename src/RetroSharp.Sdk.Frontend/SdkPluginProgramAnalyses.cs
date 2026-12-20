namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// Runs the plugins' program analyzers (<see cref="SdkPluginProgramAnalyzer"/>) over the view of the program as its author
/// wrote it, once the language has bound it with a value for each of the target's constants (SdkConstantRounds).
/// </summary>
public static class SdkPluginProgramAnalyses
{
    /// <summary>
    /// Runs every analyzer and returns every error they report, each where its element is written, which the caller throws
    /// together once it keeps the run, the warnings they report, placed the same way, the facts they declared for their
    /// libraries, in order, each placed the same way, and the values of the
    /// constants of <paramref name="targetConstants"/> they declared, in the order they did, each once, where an analyzer
    /// reads <paramref name="target"/>, the values the target gives them. Returns too the documents the analyzers added,
    /// each a virtual SDK document <c>&lt;generated {analyzer id}/{name}&gt;</c> read once, with the import path of the
    /// library it is a file of, its plugin's, which the program imports, and the ROM tables they declared, each owned by
    /// its analyzer.
    /// </summary>
    public static SdkPluginProgramAnalysesResult Run(
        SdkPluginRegistry registry,
        SdkPluginProgramViewBuilder view,
        IReadOnlyCollection<string> imported,
        SdkPluginResourceReadings readings,
        TargetConstants targetConstants,
        IReadOnlyDictionary<string, int> target)
    {
        var reported = new List<Diagnostic>();
        var warnings = new List<Diagnostic>();
        var facts = new List<SdkDeclaredFact>();
        var constants = new List<SdkDeclaredConstant>();
        var documents = new List<(string ImportPath, PhysicalNamespaceSourceFile File)>();
        var tables = new List<CompilerGeneratedRomTable>();
        var importedTables = new List<ImportedRomTable>();
        var trackedStorages = new List<SdkTrackedStorageRequest>();
        var sidecars = new List<SdkDeclaredSidecar>();
        var publications = new List<SdkDeclaredPublication>();
        var sidecarOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var analyzers = new Dictionary<SourceFile, string>();
        foreach (var plugin in registry.Plugins)
            foreach (var analyzer in plugin.ProgramAnalyzers)
            {
                var who = $"{SdkPluginHooks.Named(plugin.Id)} program analyzer '{analyzer.Id}'";
                var names = new HashSet<string>(StringComparer.Ordinal);
                SdkPluginHooks.Contract(who, () => analyzer.Analyze(new SdkPluginProgramAnalysis(
                    view.Build,
                    view.Reporter(reported),
                    (at, message) => warnings.Add(Diagnostics.Warning(view.Locate(at), DiagnosticCodes.PluginWarning, message)),
                    (name, value, at, symbols) => facts.Add(plugin.Owns(name)
                        ? new SdkDeclaredFact(name, value, view.Locate(at), [.. symbols.Select(view.ResolveSymbolName)])
                        : throw new SdkPluginContractException($"It declares the fact '{name}', which is not namespaced under its plugin's id '{plugin.Id}'.")),
                    (owner, name) => targetConstants.Analyzed(Constant(owner, name))
                        ? target[Constant(owner, name).Lowered]
                        : throw new SdkPluginContractException($"It reads the constant '{TargetConstants.Spelling(owner, name)}', which the target decides after the program's analyses."),
                    (owner, name, value, at) =>
                    {
                        var constant = Constant(owner, name);
                        if (!targetConstants.Decided(constant))
                            throw new SdkPluginContractException($"It declares the constant '{TargetConstants.Spelling(owner, name)}', which the target alone decides.");
                        if (constants.Any(declared => declared.Name == constant.Lowered))
                            throw new SdkPluginContractException($"It declares the constant '{TargetConstants.Spelling(owner, name)}' more than once.");
                        constants.Add(new SdkDeclaredConstant(constant.Lowered, value, view.Locate(at)));
                    },
                    (name, text) => documents.Add(Document(plugin.SourcePackage.ImportPath, analyzer.Id, name, text)),
                    readings.Resource,
                    readings.Colors,
                    (name, data) => tables.Add(CompilerGeneratedRomTable.Declared(name, data, who) with { ReadInPlace = true }),
                    (name, data) => tables.Add(CompilerGeneratedRomTable.DeclaredBanked(name, data, who)),
                    (name, resource) => importedTables.Add(Imported(plugin.Id, who, name, resource)),
                    place =>
                    {
                        var (rootName, fieldNames) = view.ResolveTrackedStorage(place);
                        var handle = new SdkPluginTrackedStorage(place);
                        trackedStorages.Add(new SdkTrackedStorageRequest(handle, rootName, fieldNames));
                        return handle;
                    },
                    (suffix, render) =>
                    {
                        if (sidecarOwners.TryGetValue(suffix, out var previousOwner))
                        {
                            throw new SdkPluginContractException($"Sidecar suffix '{suffix}' is already declared by {previousOwner}.");
                        }

                        sidecarOwners.Add(suffix, who);
                        sidecars.Add(new SdkDeclaredSidecar(suffix, render, who));
                    },
                    (name, place, describe) =>
                    {
                        if (publications.Any(published => published.Name == name))
                        {
                            throw new SdkPluginContractException($"It publishes the storage '{name}', which is already published.");
                        }

                        publications.Add(new SdkDeclaredPublication(name, place, describe, who));
                    },
                    readings.ProjectFile)));

                (string, PhysicalNamespaceSourceFile) Document(string library, string id, string name, string text)
                {
                    if (!names.Add(name))
                        throw new SdkPluginContractException($"It adds the document '{name}' more than once.");
                    if (!imported.Contains(library))
                        throw new SdkPluginContractException($"It adds the document '{name}' to the library {library}, which the program does not import.");
                    var file = PhysicalNamespaceSourceFile.OfSdk($"<generated {id}/{name}>", text).Read();
                    analyzers.Add(file.Document!, who);
                    return (library, file);
                }
            }

        return new SdkPluginProgramAnalysesResult(reported, warnings, facts, constants, documents, tables, trackedStorages, sidecars, analyzers)
        {
            Publications = publications,
            ImportedTables = importedTables,
        };

        // The table an analyzer names from a top-level resource of its view, with the resource's symbol as the target's
        // resources carry it: the name and the declaration travel as data, so no side rebuilds one from the other.
        ImportedRomTable Imported(string library, string who, string name, SdkPluginSymbol resource)
        {
            if (CompilerGeneratedRomTable.ProblemOf(name, 1, banked: true) is { } problem)
                throw new SdkPluginContractException($"{problem}.");
            var declaration = view.VariableOf(resource)
                ?? throw new SdkPluginContractException($"It declares the ROM table '{name}' from '{resource.Name}', which is no top-level variable of its program view.");
            return new ImportedRomTable(name, library, view.ResolveSymbolName(resource), declaration.Name, declaration.Span, who);
        }

        Parser.DeclarationSymbol Constant(string owner, string name) => targetConstants.Named(owner, name)
            ?? throw new SdkPluginContractException($"It names the constant '{TargetConstants.Spelling(owner, name)}', which the target does not give.");
    }
}

/// <summary>
/// What the analyzers declared to the host: their errors and warnings, the facts they declared for their libraries, the
/// values of the target's constants they decide, their documents, their ROM tables, and the analyzer that added each
/// document, as a contract error names it.
/// </summary>
public sealed record SdkPluginProgramAnalysesResult(
    IReadOnlyList<Diagnostic> Errors,
    IReadOnlyList<Diagnostic> Warnings,
    IReadOnlyList<SdkDeclaredFact> Facts,
    IReadOnlyList<SdkDeclaredConstant> Constants,
    IReadOnlyList<(string ImportPath, PhysicalNamespaceSourceFile File)> Documents,
    IReadOnlyList<CompilerGeneratedRomTable> Tables,
    IReadOnlyList<SdkTrackedStorageRequest> TrackedStorages,
    IReadOnlyList<SdkDeclaredSidecar> Sidecars,
    IReadOnlyDictionary<SourceFile, string> Analyzers)
{
    /// <summary>The ROM tables the analyzers name for their libraries' machine extensions to fill (<see cref="SdkPluginProgramAnalysis.DeclareImportedRomTable"/>).</summary>
    public IReadOnlyList<ImportedRomTable> ImportedTables { get; init; } = [];

    /// <summary>The storage the analyzers publish from their own documents (<see cref="SdkPluginProgramAnalysis.PublishStorage"/>).</summary>
    public IReadOnlyList<SdkDeclaredPublication> Publications { get; init; } = [];

    /// <summary>
    /// The publications with the place of each resolved in the program bound with the analyzers' documents
    /// (<paramref name="view"/>), as <see cref="SdkPluginProgramAnalysis.TrackStorage"/> resolves a place: each place a
    /// static field that a document of the analyzer that publishes it declares.
    /// </summary>
    public IReadOnlyList<SdkPublishedStorageRequest> ResolvePublications(SdkPluginProgramViewBuilder view)
    {
        if (Publications.Count == 0)
        {
            return [];
        }

        var program = view.Build();
        return [.. Publications.Select(publication => SdkPluginHooks.Contract(publication.Owner, () =>
        {
            var field = program.Find(publication.Place).SingleOrDefault(symbol => symbol is { Kind: SdkPluginSymbolKind.Field, IsStatic: true }
                && Analyzers.Any(document => document.Value == publication.Owner && document.Key.Path == symbol.Span?.Path))
                ?? throw new SdkPluginContractException($"It publishes '{publication.Place}', which is no static field of a document it adds.");
            var (rootName, fieldNames) = view.ResolveTrackedStorage(new SdkPluginFieldPath(field, [], false));
            return new SdkPublishedStorageRequest(publication, new SdkTrackedStorageRequest(new SdkPluginTrackedStorage(new SdkPluginFieldPath(field, [], false)), rootName, fieldNames));
        }))];
    }
}

/// <summary>A publication whose place is resolved to the static storage it tracks.</summary>
public sealed record SdkPublishedStorageRequest(SdkDeclaredPublication Publication, SdkTrackedStorageRequest Storage);

/// <summary>A static/global storage place registered via <see cref="SdkPluginProgramAnalysis.TrackStorage"/>.</summary>
public sealed record SdkTrackedStorageRequest(
    SdkPluginTrackedStorage Handle,
    string RootName,
    IReadOnlyList<string> FieldNames);

/// <summary>
/// A fact an analyzer declared of the program (<see cref="SdkPluginProgramAnalysis.DeclareFact"/>): its library's
/// <paramref name="Name"/> for it, its <paramref name="Value"/>, and the element of the program it is at, in the file the
/// author wrote.
/// </summary>
public sealed record SdkDeclaredFact(string Name, int Value, SourceSpan At, IReadOnlyList<string>? Symbols = null)
{
    public IReadOnlyList<string> ResolvedSymbols => Symbols ?? [];
}
