using RetroSharp.Language.Frontend;
using System.Text;
using System.Text.Json.Nodes;

namespace RetroSharp.LanguageServer;

/// <summary>
/// A Language Server Protocol server for RetroSharp sources over a pair of streams. Definition, references, hover and
/// semantic tokens, completion and signature help answer from the compiler's bind of the layout's files
/// (<see cref="BoundWorkspace"/>); document and workspace symbols from the parsed sources. Diagnostics
/// report syntax errors per file at once; when every file of a program parses, the host compiles it and
/// the compiler's errors and warnings are anchored in the source.
/// </summary>
public sealed class RetroSharpLanguageServer
{
    private const int MethodNotFound = -32601;
    private const int InternalError = -32603;
    private static readonly IReadOnlyList<string> FallbackTargets = ["gb", "nes"];
    private static readonly string[] TokenTypes =
        ["struct", "class", "enum", "interface", "type", "function", "method", "property", "enumMember", "parameter", "variable"];
    private static readonly string[] TokenModifiers = ["declaration", "static", "readonly"];

    private readonly LspTransport transport;
    private readonly IWorkspaceHost host;
    private readonly TimeSpan checkDelay;
    private readonly string? version;
    private readonly object gate = new();
    private readonly Dictionary<string, string> openDocuments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourceDocument> parsedDocuments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoundWorkspace> boundWorkspaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WorkspaceLayout> knownLayouts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> pendingChecks = new(StringComparer.Ordinal);
    private readonly HashSet<Task> runningChecks = [];
    private readonly Dictionary<string, int> generations = new(StringComparer.Ordinal);
    private readonly HashSet<string> showingSyntaxErrors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> publishedPaths = new(StringComparer.Ordinal);
    private readonly object publishing = new();
    private IReadOnlyList<string> defaultTargets = FallbackTargets;
    private bool shutdownRequested;

    /// <param name="version">The version reported in <c>serverInfo</c>, so a client can name the build that serves it.</param>
    public RetroSharpLanguageServer(Stream input, Stream output, IWorkspaceHost host, TimeSpan? checkDelay = null, string? version = null)
    {
        transport = new LspTransport(input, output);
        this.host = host;
        this.checkDelay = checkDelay ?? TimeSpan.FromMilliseconds(200);
        this.version = version;
    }

    /// <summary>Serves until the client sends <c>exit</c> or closes the input. Returns the process exit code.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        while (await transport.ReadAsync(cancellationToken) is { } message)
        {
            var method = message["method"]?.GetValue<string>();
            var id = message["id"]?.DeepClone();
            if (method == "exit")
            {
                break;
            }

            if (method is null)
            {
                continue;
            }

            try
            {
                var result = Handle(method, message["params"] as JsonObject, out var handled);
                if (id is not null)
                {
                    await transport.WriteAsync(handled
                        ? new JsonObject { ["id"] = id, ["result"] = result }
                        : Error(id, MethodNotFound, $"Unsupported method '{method}'."), cancellationToken);
                }
            }
            catch (Exception exception)
            {
                // A failed notification has no response to carry the error; report it and keep serving.
                await transport.WriteAsync(id is not null
                    ? Error(id, InternalError, exception.Message)
                    : new JsonObject
                    {
                        ["method"] = "window/logMessage",
                        ["params"] = new JsonObject { ["type"] = 1, ["message"] = $"{method}: {exception.Message}" },
                    }, cancellationToken);
            }
        }

        Task[] checks;
        lock (gate)
        {
            foreach (var pending in pendingChecks.Values)
            {
                pending.Cancel();
            }

            checks = runningChecks.ToArray();
        }

        // Cancelled checks stop their compiler processes; give them a moment so none outlive the server.
        await Task.WhenAny(Task.WhenAll(checks), Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
        return shutdownRequested ? 0 : 1;
    }

    private JsonNode? Handle(string method, JsonObject? parameters, out bool handled)
    {
        handled = true;
        switch (method)
        {
            case "initialize":
                return Initialize(parameters);
            case "shutdown":
                shutdownRequested = true;
                return null;
            case "textDocument/didOpen":
                Open(PathOf(parameters?["textDocument"]), parameters?["textDocument"]?["text"]?.GetValue<string>());
                return null;
            case "textDocument/didChange":
                Open(PathOf(parameters?["textDocument"]),
                    (parameters?["contentChanges"] as JsonArray)?.LastOrDefault()?["text"]?.GetValue<string>());
                return null;
            case "textDocument/didSave":
                Save(PathOf(parameters?["textDocument"]), parameters?["text"]?.GetValue<string>());
                return null;
            case "textDocument/didClose":
                Close(PathOf(parameters?["textDocument"]));
                return null;
            case "textDocument/definition":
                return Definition(parameters);
            case "textDocument/references":
                return References(parameters);
            case "textDocument/hover":
                return Hover(parameters);
            case "textDocument/completion":
                return Completion(parameters);
            case "textDocument/signatureHelp":
                return SignatureHelp(parameters);
            case "textDocument/semanticTokens/full":
                return SemanticTokens(parameters, range: null);
            case "textDocument/semanticTokens/range":
                return SemanticTokens(parameters, RangeOf(parameters?["range"]));
            case "textDocument/documentSymbol":
                return DocumentSymbols(parameters);
            case "workspace/symbol":
                return WorkspaceSymbols(parameters?["query"]?.GetValue<string>() ?? string.Empty);
            default:
                handled = method == "initialized" || method.StartsWith("$/", StringComparison.Ordinal) ||
                    method.StartsWith("workspace/didChange", StringComparison.Ordinal);
                return null;
        }
    }

    private JsonObject Initialize(JsonObject? parameters)
    {
        if (parameters?["initializationOptions"]?["defaultTargets"] is JsonArray targets)
        {
            var configured = targets.Select(target => target?.GetValue<string>()).OfType<string>()
                .Where(target => !string.IsNullOrWhiteSpace(target)).ToArray();
            if (configured.Length > 0)
            {
                defaultTargets = configured;
            }
        }

        return new JsonObject
        {
            ["capabilities"] = new JsonObject
            {
                ["textDocumentSync"] = new JsonObject
                {
                    ["openClose"] = true,
                    ["change"] = 1,
                    ["save"] = new JsonObject { ["includeText"] = false },
                },
                ["definitionProvider"] = true,
                ["referencesProvider"] = true,
                ["hoverProvider"] = true,
                ["completionProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray(".") },
                ["signatureHelpProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray("(", ",") },
                ["semanticTokensProvider"] = new JsonObject
                {
                    ["legend"] = new JsonObject
                    {
                        ["tokenTypes"] = new JsonArray(TokenTypes.Select(type => (JsonNode)type).ToArray()),
                        ["tokenModifiers"] = new JsonArray(TokenModifiers.Select(modifier => (JsonNode)modifier).ToArray()),
                    },
                    ["full"] = true,
                    ["range"] = true,
                },
                ["documentSymbolProvider"] = true,
                ["workspaceSymbolProvider"] = true,
            },
            ["serverInfo"] = version is null
                ? new JsonObject { ["name"] = "retrosharp" }
                : new JsonObject { ["name"] = "retrosharp", ["version"] = version },
        };
    }

    private void Open(string path, string? text)
    {
        if (text is not null)
        {
            lock (gate)
            {
                openDocuments[path] = text;
            }
        }

        Analyze(path);
    }

    private void Save(string path, string? text)
    {
        lock (gate)
        {
            if (text is not null)
            {
                openDocuments[path] = text;
            }
            else if (openDocuments.ContainsKey(path) && File.Exists(path))
            {
                openDocuments[path] = RetroSharp.Core.InputFiles.ReadAllText(path);
            }
        }

        Analyze(path);
    }

    private void Close(string path)
    {
        lock (gate)
        {
            openDocuments.Remove(path);
        }
    }

    private void Analyze(string path)
    {
        var layout = LayoutOf(path);
        var documents = ProgramDocuments(layout);
        var edited = documents.FirstOrDefault(document => document.Path == path) ?? Document(path);
        if (edited is null)
        {
            return;
        }

        var generation = StartGeneration(layout.Key);
        if (layout.Kind == WorkspaceLayoutKind.Library || documents.Any(document => document.SyntaxErrors.Count > 0))
        {
            Publish(layout, generation, syntaxErrors: true, documents
                .SelectMany(document => document.SyntaxErrors.Select(error =>
                    new LocatedDiagnostic(document.Path, TextRange.Of(error.Location), error.Message, error.Severity)))
                .ToArray());
            return;
        }

        // The compiler reads the files on disk; until unsaved edits reach it, its messages would describe other text.
        // Only syntax errors the edit has fixed are cleared meanwhile.
        if (documents.Any(HasUnsavedChanges))
        {
            if (IsShowingSyntaxErrors(layout.Key))
            {
                Publish(layout, generation, syntaxErrors: false, []);
            }

            return;
        }

        var cancellation = new CancellationTokenSource();
        lock (gate)
        {
            pendingChecks[layout.Key] = cancellation;
            var check = Task.Run(() => CheckAsync(layout, generation, cancellation.Token));
            runningChecks.Add(check);
            check.ContinueWith(finished =>
            {
                lock (gate)
                {
                    runningChecks.Remove(finished);
                }
            }, TaskScheduler.Default);
        }
    }

    private async Task CheckAsync(
        WorkspaceLayout layout,
        int generation,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(checkDelay, cancellationToken);
            var report = await host.CheckAsync(layout, defaultTargets, cancellationToken);
            Publish(layout, generation, syntaxErrors: false, DiagnosticPlacement.Place(report, layout));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Publish(layout, generation, syntaxErrors: false, DiagnosticPlacement.Place(
                new CheckReport([], $"RetroSharp could not check this program: {exception.Message}"), layout));
        }
    }

    /// <summary>Starts a new analysis of the layout: a pending check becomes stale and is cancelled.</summary>
    private int StartGeneration(string key)
    {
        lock (gate)
        {
            if (pendingChecks.Remove(key, out var pending))
            {
                pending.Cancel();
            }

            var generation = generations.GetValueOrDefault(key) + 1;
            generations[key] = generation;
            return generation;
        }
    }

    private bool IsShowingSyntaxErrors(string key)
    {
        lock (gate)
        {
            return showingSyntaxErrors.Contains(key);
        }
    }

    /// <summary>
    /// Replaces every diagnostic of the layout: files without a diagnostic now are cleared. A publication from
    /// an analysis that a newer one has superseded is dropped, so a slow check never hides newer results.
    /// </summary>
    private void Publish(WorkspaceLayout layout, int generation, bool syntaxErrors, IReadOnlyList<LocatedDiagnostic> diagnostics)
    {
        var byPath = diagnostics.GroupBy(diagnostic => diagnostic.Path, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        lock (publishing)
        {
            HashSet<string> previous;
            lock (gate)
            {
                if (generations.GetValueOrDefault(layout.Key) != generation)
                {
                    return;
                }

                previous = publishedPaths.GetValueOrDefault(layout.Key) ?? [];
                publishedPaths[layout.Key] = byPath.Keys.ToHashSet(StringComparer.Ordinal);
                if (syntaxErrors && byPath.Count > 0)
                {
                    showingSyntaxErrors.Add(layout.Key);
                }
                else
                {
                    showingSyntaxErrors.Remove(layout.Key);
                }
            }

            foreach (var path in byPath.Keys.Union(previous).Union(layout.SourcePaths).Distinct(StringComparer.Ordinal))
            {
                var items = new JsonArray(byPath.GetValueOrDefault(path, []).Select(diagnostic => (JsonNode)new JsonObject
                {
                    ["range"] = Range(diagnostic.Range),
                    ["severity"] = (int)diagnostic.Severity,
                    ["source"] = "retrosharp",
                    ["message"] = diagnostic.Message,
                    ["relatedInformation"] = new JsonArray(diagnostic.Notes.Select(note => (JsonNode)new JsonObject
                    {
                        ["location"] = new JsonObject { ["uri"] = UriOf(note.Path), ["range"] = Range(note.Range ?? default) },
                        ["message"] = note.Message,
                    }).ToArray()),
                }).ToArray());
                transport.WriteAsync(new JsonObject
                {
                    ["method"] = "textDocument/publishDiagnostics",
                    ["params"] = new JsonObject { ["uri"] = UriOf(path), ["diagnostics"] = items },
                }).GetAwaiter().GetResult();
            }
        }
    }

    private JsonNode Definition(JsonObject? parameters)
    {
        var (workspace, symbol) = SymbolAt(parameters);
        return new JsonArray(symbol is null
            ? []
            : workspace.LocationsOf(symbol, declarations: true, references: false).Select(location => (JsonNode)Location(location.Path, location.Range)).ToArray());
    }

    private JsonNode References(JsonObject? parameters)
    {
        var (workspace, symbol) = SymbolAt(parameters);
        var includeDeclaration = parameters?["context"]?["includeDeclaration"]?.GetValue<bool>() ?? true;
        return new JsonArray(symbol is null
            ? []
            : workspace.LocationsOf(symbol, includeDeclaration, references: true).Select(location => (JsonNode)Location(location.Path, location.Range)).ToArray());
    }

    private JsonNode? Hover(JsonObject? parameters)
    {
        var (workspace, symbol) = SymbolAt(parameters);
        var declarations = symbol is null ? [] : workspace.DeclarationsOf(symbol).ToArray();
        if (declarations.Length == 0)
        {
            return null;
        }

        var markdown = string.Join("\n\n---\n\n", declarations.Select(Describe));
        return new JsonObject { ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = markdown } };
    }

    private JsonNode Completion(JsonObject? parameters)
    {
        var (path, position) = Locate(parameters);
        var candidates = Workspace(LayoutOf(path)).CompletionsAt(path, position);
        return new JsonArray(candidates.Select(candidate =>
        {
            var item = new JsonObject
            {
                ["label"] = candidate.Name,
                ["kind"] = candidate.Declaration is { } declaration ? CompletionItemKind(declaration.Kind) : 14,
                ["detail"] = candidate.Declaration?.Signature ?? candidate.Detail,
                ["sortText"] = $"{candidate.Rank}{candidate.Name}",
            };
            if (candidate.Declaration?.Documentation is { } documentation)
            {
                item["documentation"] = Markdown(documentation);
            }

            return (JsonNode)item;
        }).ToArray());
    }

    private JsonNode? SignatureHelp(JsonObject? parameters)
    {
        var (path, position) = Locate(parameters);
        if (Workspace(LayoutOf(path)).SignaturesAt(path, position) is not { } call)
        {
            return null;
        }

        var signatures = call.Signatures.Select(signature =>
        {
            var label = signature.Function.Signature;
            var information = new JsonObject
            {
                ["label"] = label,
                ["parameters"] = new JsonArray(ParameterLabels(label, signature).Select(parameter => (JsonNode)new JsonObject { ["label"] = parameter }).ToArray()),
                // An argument no parameter takes highlights none.
                ["activeParameter"] = signature.ActiveParameter >= 0 ? signature.ActiveParameter : signature.Parameters.Count,
            };
            if (signature.Function.Documentation is { } documentation)
            {
                information["documentation"] = Markdown(documentation);
            }

            return (JsonNode)information;
        });
        return new JsonObject
        {
            ["signatures"] = new JsonArray(signatures.ToArray()),
            ["activeSignature"] = call.ActiveSignature,
        };
    }

    /// <summary>
    /// Each parameter as its offsets in the signature label, so the editor highlights the text the source wrote;
    /// the parameter's own text when the label does not hold it.
    /// </summary>
    private static IEnumerable<JsonNode> ParameterLabels(string label, CallSignature signature)
    {
        var name = label.IndexOf(signature.Function.Name + "(", StringComparison.Ordinal) is var plain and >= 0
            ? plain
            : label.IndexOf(signature.Function.Name, StringComparison.Ordinal);
        var cursor = Math.Max(0, label.IndexOf('(', Math.Max(0, name)));
        var labels = new List<JsonNode>();
        foreach (var parameter in signature.Parameters)
        {
            var start = label.IndexOf(parameter.Signature, cursor, StringComparison.Ordinal);
            if (start < 0)
            {
                return signature.Parameters.Select(each => (JsonNode)JsonValue.Create(each.Signature)!);
            }

            cursor = start + parameter.Signature.Length;
            labels.Add(new JsonArray(start, cursor));
        }

        return labels;
    }

    /// <summary>
    /// The names the bind gives a symbol, those that overlap the range when one is given, each as five relative integers:
    /// line, start, length, type and modifiers.
    /// </summary>
    private JsonNode SemanticTokens(JsonObject? parameters, TextRange? range)
    {
        var path = PathOf(parameters?["textDocument"]);
        var data = new JsonArray();
        var previous = new TextPosition(0, 0);
        foreach (var name in Workspace(LayoutOf(path)).NamesIn(path)
                     .Where(name => range is not { } limit || (name.Range.End > limit.Start && name.Range.Start < limit.End)))
        {
            var start = name.Range.Start;
            data.Add(start.Line - previous.Line);
            data.Add(start.Line == previous.Line ? start.Column - previous.Column : start.Column);
            data.Add(name.Range.End.Column - start.Column);
            data.Add(Array.IndexOf(TokenTypes, TokenType(name.Declaration.Kind)));
            data.Add((name.IsDeclaration ? 1 : 0) | (name.Declaration.IsStatic ? 2 : 0) | (name.Declaration.Kind == DeclarationKind.Constant ? 4 : 0));
            previous = start;
        }

        return new JsonObject { ["data"] = data };
    }

    private static string TokenType(DeclarationKind kind) => kind switch
    {
        DeclarationKind.Struct => "struct",
        DeclarationKind.StaticClass => "class",
        DeclarationKind.Enum => "enum",
        DeclarationKind.Interface => "interface",
        DeclarationKind.Union or DeclarationKind.TypeAlias => "type",
        DeclarationKind.Function => "function",
        DeclarationKind.Method or DeclarationKind.InterfaceMethod => "method",
        DeclarationKind.Field => "property",
        DeclarationKind.EnumMember => "enumMember",
        DeclarationKind.Parameter => "parameter",
        _ => "variable",
    };

    private static TextRange? RangeOf(JsonNode? range) => range is null
        ? null
        : new TextRange(
            new TextPosition(range["start"]!["line"]!.GetValue<int>(), range["start"]!["character"]!.GetValue<int>()),
            new TextPosition(range["end"]!["line"]!.GetValue<int>(), range["end"]!["character"]!.GetValue<int>()));

    private JsonNode DocumentSymbols(JsonObject? parameters)
    {
        var document = Document(PathOf(parameters?["textDocument"]));
        if (document is null)
        {
            return new JsonArray();
        }

        var declarations = document.Declarations.Where(declaration => !declaration.IsLocal).ToArray();
        return new JsonArray(declarations.Where(declaration => declaration.Container is null).Select(declaration => (JsonNode)new JsonObject
        {
            ["name"] = declaration.Name,
            ["detail"] = declaration.Signature,
            ["kind"] = SymbolKind(declaration.Kind),
            ["range"] = Range(declaration.Range),
            ["selectionRange"] = Range(declaration.NameRange),
            ["children"] = new JsonArray(declarations
                .Where(member => member.Container == declaration.Name && declaration.Range.Contains(member.Range))
                .Select(member => (JsonNode)new JsonObject
                {
                    ["name"] = member.Name,
                    ["detail"] = member.Signature,
                    ["kind"] = SymbolKind(member.Kind),
                    ["range"] = Range(member.Range),
                    ["selectionRange"] = Range(member.NameRange),
                }).ToArray()),
        }).ToArray());
    }

    private JsonNode WorkspaceSymbols(string query)
    {
        WorkspaceLayout[] layouts;
        lock (gate)
        {
            layouts = knownLayouts.Values.DistinctBy(layout => layout.Key).ToArray();
        }

        var symbols = layouts
            .SelectMany(layout => LayoutDocuments(layout).SelectMany(document => document.Declarations))
            .Where(declaration => !declaration.IsLocal && declaration.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .Take(500)
            .Select(declaration => (JsonNode)new JsonObject
            {
                ["name"] = declaration.Name,
                ["kind"] = SymbolKind(declaration.Kind),
                ["location"] = Location(declaration.Path, declaration.NameRange),
                ["containerName"] = declaration.Container,
            });
        return new JsonArray(symbols.ToArray());
    }

    /// <summary>The file and the position a request asks about.</summary>
    private static (string Path, TextPosition Position) Locate(JsonObject? parameters) => (
        PathOf(parameters?["textDocument"]),
        new TextPosition(
            parameters?["position"]?["line"]?.GetValue<int>() ?? 0,
            parameters?["position"]?["character"]?.GetValue<int>() ?? 0));

    /// <summary>The bound workspace of the position's file and the symbol it names or declares there.</summary>
    private (BoundWorkspace Workspace, NameSymbol? Symbol) SymbolAt(JsonObject? parameters)
    {
        var (path, position) = Locate(parameters);
        var workspace = Workspace(LayoutOf(path));
        return (workspace, workspace.SymbolAt(path, position));
    }

    /// <summary>The layout's files bound together, bound again when the text of one of them or their namespaces change.</summary>
    private BoundWorkspace Workspace(WorkspaceLayout layout)
    {
        var documents = LayoutDocuments(layout);
        lock (gate)
        {
            if (boundWorkspaces.TryGetValue(layout.Key, out var known) && known.Binds(documents, layout))
            {
                return known;
            }
        }

        var workspace = new BoundWorkspace(documents, layout);
        lock (gate)
        {
            boundWorkspaces[layout.Key] = workspace;
        }

        return workspace;
    }

    /// <summary>The library files, then the program's, as the compilation joins them; each file once.</summary>
    private IReadOnlyList<SourceDocument> LayoutDocuments(WorkspaceLayout layout) =>
        layout.LibrarySourcePaths.Concat(layout.SourcePaths).Select(Document).OfType<SourceDocument>()
            .DistinctBy(document => document.Path).ToArray();

    private WorkspaceLayout LayoutOf(string path)
    {
        WorkspaceLayout layout;
        try
        {
            layout = host.ResolveLayout(path);
        }
        catch (Exception exception) when (exception is RetroSharp.Core.CompilerDiagnosticException or IOException or UnauthorizedAccessException)
        {
            layout = new WorkspaceLayout(path, WorkspaceLayoutKind.StandaloneSource, [path], []);
        }

        lock (gate)
        {
            knownLayouts[layout.Key] = layout;
        }

        return layout;
    }

    private bool HasUnsavedChanges(SourceDocument document)
    {
        lock (gate)
        {
            if (!openDocuments.ContainsKey(document.Path))
            {
                return false;
            }
        }

        return !File.Exists(document.Path) || RetroSharp.Core.InputFiles.ReadAllText(document.Path) != document.Text;
    }

    private IReadOnlyList<SourceDocument> ProgramDocuments(WorkspaceLayout layout) =>
        layout.SourcePaths.Select(Document).OfType<SourceDocument>().ToArray();

    /// <summary>The parsed file: the client's text for an open document, otherwise the file on disk.</summary>
    private SourceDocument? Document(string path)
    {
        string? text;
        lock (gate)
        {
            text = openDocuments.GetValueOrDefault(path);
        }

        if (text is null)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            text = RetroSharp.Core.InputFiles.ReadAllText(path);
        }

        lock (gate)
        {
            if (parsedDocuments.TryGetValue(path, out var cached) && cached.Text == text)
            {
                return cached;
            }
        }

        var parsed = SourceDocument.Parse(path, text);
        lock (gate)
        {
            parsedDocuments[path] = parsed;
        }

        return parsed;
    }

    private static string Describe(Declaration declaration)
    {
        var description = new StringBuilder();
        description.Append("```csharp\n").Append(declaration.Signature).Append("\n```\n\n");
        description.Append(KindLabel(declaration.Kind));
        if (declaration.Container is not null)
        {
            description.Append(" of `").Append(declaration.Container).Append('`');
        }

        // The full path lets a reader open a declaration that lives outside the workspace, such as the bundled SDK.
        description.Append(" — ").Append(declaration.Path).Append(':').Append(declaration.NameRange.Start.Line + 1);
        if (declaration.Documentation is not null)
        {
            description.Append("\n\n").Append(declaration.Documentation);
        }

        return description.ToString();
    }

    private static string KindLabel(DeclarationKind kind) => kind switch
    {
        DeclarationKind.EnumMember => "enum member",
        DeclarationKind.InterfaceMethod => "interface method",
        DeclarationKind.TypeAlias => "type alias",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static JsonObject Markdown(string value) => new() { ["kind"] = "markdown", ["value"] = value };

    private static int CompletionItemKind(DeclarationKind kind) => kind switch
    {
        DeclarationKind.Function => 3,
        DeclarationKind.Method or DeclarationKind.InterfaceMethod => 2,
        DeclarationKind.Struct => 22,
        DeclarationKind.StaticClass or DeclarationKind.Union or DeclarationKind.TypeAlias => 7,
        DeclarationKind.Enum => 13,
        DeclarationKind.EnumMember => 20,
        DeclarationKind.Interface => 8,
        DeclarationKind.Field => 5,
        DeclarationKind.Constant => 21,
        _ => 6,
    };

    private static int SymbolKind(DeclarationKind kind) => kind switch
    {
        DeclarationKind.Function => 12,
        DeclarationKind.Method or DeclarationKind.InterfaceMethod => 6,
        DeclarationKind.Struct => 23,
        DeclarationKind.StaticClass or DeclarationKind.Union or DeclarationKind.TypeAlias => 5,
        DeclarationKind.Enum => 10,
        DeclarationKind.EnumMember => 22,
        DeclarationKind.Interface => 11,
        DeclarationKind.Field => 8,
        DeclarationKind.Constant => 14,
        _ => 13,
    };

    private static JsonObject Location(string path, TextRange range) =>
        new() { ["uri"] = UriOf(path), ["range"] = Range(range) };

    private static JsonObject Range(TextRange range) => new()
    {
        ["start"] = new JsonObject { ["line"] = range.Start.Line, ["character"] = range.Start.Column },
        ["end"] = new JsonObject { ["line"] = range.End.Line, ["character"] = range.End.Column },
    };

    private static JsonObject Error(JsonNode id, int code, string message) => new()
    {
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private static string PathOf(JsonNode? textDocument)
    {
        var uri = textDocument?["uri"]?.GetValue<string>() ?? throw new InvalidDataException("Missing textDocument.uri.");
        return System.IO.Path.GetFullPath(new Uri(uri).LocalPath);
    }

    private static string UriOf(string path) => new Uri(path).AbsoluteUri;
}
