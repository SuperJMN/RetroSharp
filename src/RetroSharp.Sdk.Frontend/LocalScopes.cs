namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>A bound leaf in a machine runtime, with its byte locations and bounded temporary storage.</summary>
public sealed record RuntimeRoutine(BlockSyntax Body, IReadOnlyDictionary<string, ushort> Bytes, RuntimeRamRange Scratch);

/// <summary>
/// The one scope rule of every backend: the name each local takes in the scope that declares it, the
/// locals that cannot be assigned, and the type a name holds there. An inlined body prefixes every
/// local it declares; a block, and <c>Main</c> outside every block, prefix only a local whose name was
/// declared before, by an enclosing scope it hides or by a block that has ended (#3806). A prefix starts with
/// <c>$</c>, which no identifier holds, so a prefixed name never meets one its author wrote. A scope gives
/// its storage back when it closes (#1433), so a name read after that fails rather than read bytes
/// another local may own now.
/// </summary>
public sealed class LocalScopes(
    ScopedLocalStorage storage,
    IReadOnlyDictionary<string, string> variableTypes,
    IEnumerable<DeclarationSymbol> declarations,
    IReadOnlyDictionary<string, UserStorageGroup> storageGroupTypes)
{
    private readonly Stack<Scope> scopes = [];
    // Main outside every block: never opened or closed, and the scope a name is declared in when no other is open.
    private readonly Scope main = new("$main", alwaysPrefix: false);
    private readonly HashSet<string> declaredVariables = [];
    private readonly HashSet<string> immutableVariables = [];
    // The variables the compiler names apart from their authors: a static field as it is declared, and a local the
    // lowering of classes named apart from the variable it hides (#2995) from the start.
    private readonly Dictionary<string, string> authoredNames = new(LanguageFrontend.AuthoredLocals(declarations), StringComparer.Ordinal);
    private int nextScopeId;
    private int nextOwner;

    internal int NewOwner() => ++nextOwner;

    /// <summary>Whether a block or an inlined body is open.</summary>
    public bool IsInsideScope => scopes.Count > 0;

    /// <summary>Whether declarations made now live for the whole program (outside every scope and detached body).</summary>
    public bool IsProgramLifetime => storage.IsProgramLifetime;

    /// <summary>The underlying user RAM allocator shared by this scope tracker and <see cref="Statements{TWord, TLoop, TFlow}"/>.</summary>
    internal ScopedLocalStorage Storage => storage;

    // Runtime leaves share a hardware-reserved scratch range, disjoint from all callers.
    // Keep their scopes separate from the program's preallocated storage plan.
    private RuntimeRamRange? scratch;
    private int used;
    private int runtimeScope;

    public void EmitRuntime(RuntimeRamRange range, Action emit)
    {
        scratch = range;
        used = 0;
        PushInlineScope();
        try { emit(); }
        finally
        {
            PopScope();
            scratch = null;
        }
    }

    private int ScopeId => scratch is null ? ++nextScopeId : --runtimeScope;

    internal int? Scratch(int size)
    {
        if (scratch is not { } range) return null;
        used += size;
        if (used > range.Length) throw new InternalCompilerError($"{range.Name} requires {used} bytes of scratch.");
        return range.Start + used - size;
    }

    public void PushInlineScope()
    {
        storage.Enter();
        scopes.Push(new Scope($"$inline_{ScopeId}", alwaysPrefix: true));
    }

    public void PushBlockScope()
    {
        storage.Enter();
        scopes.Push(new Scope($"$block_{ScopeId}", alwaysPrefix: scratch is not null));
    }

    public void PopScope()
    {
        scopes.Pop();
        storage.Leave();
    }

    /// <summary>Marks a scoped name declared; false when it already was.</summary>
    public bool MarkDeclared(string scopedName) => declaredVariables.Add(scopedName);

    public string DeclareScopedVariableName(string name)
    {
        var scope = Innermost;
        if (scope.Names.TryGetValue(name, out var scopedName))
        {
            return scopedName;
        }

        scopedName = scope.AlwaysPrefix || declaredVariables.Contains(name)
            ? $"{scope.Prefix}_{name}"
            : name;
        scope.Names.Add(name, scopedName);
        storage.Declare(scopedName);
        return scopedName;
    }

    public void MapScopedVariableName(string name, string scopedName) => Innermost.Names[name] = scopedName;

    public string ScopedVariableName(string name)
    {
        foreach (var scope in scratch is null ? scopes.Append(main) : scopes)
        {
            if (scope.Names.TryGetValue(name, out var scopedName))
            {
                return scopedName;
            }
        }

        // The separately bound runtime parameters cannot refer to game storage.
        if (scratch is not null) return $"$runtime_{name}";

        // Its bytes may belong to another local now (#1433): the bind reports a read after its block (RS3101).
        if (storage.IsDead(name))
        {
            throw new InternalCompilerError($"'{name}' is read after the block that declares it, which the bind reports.");
        }

        return name;
    }

    public string VariableStorageType(string name)
    {
        var scopedName = ScopedVariableName(name);
        if (!variableTypes.TryGetValue(scopedName, out var type))
        {
            throw NoStorage(name);
        }

        return type;
    }

    /// <summary>Names a variable the compiler declares for one of the author's, as a static field, as its author reads it.</summary>
    public void NameAuthored(string name, string authored) => authoredNames[name] = authored;

    /// <summary>
    /// The group of the storage report a variable of the type is in, as its library declares it, such as the pool group of
    /// a closed <c>ActorSlots&lt;Walker, 4&gt;</c>, or null for a type in none.
    /// </summary>
    public UserStorageGroup? StorageGroupOf(string type) =>
        storageGroupTypes.TryGetValue(type, out var group) ? group : null;

    /// <summary>A path as its author spells it, through the name its author reads the root by.</summary>
    public string Spell(string path) => LanguageFrontend.SpellVariable(path, authoredNames) ?? path;

    /// <summary>
    /// The error of a name with no storage in the scope open now: the bind reports an undeclared name, member or element and
    /// a whole array before any backend (#2691, #2850), so only the compiler can write one.
    /// </summary>
    public static InternalCompilerError NoStorage(string name) => new($"'{name}' names no storage here, which the bind rules out.");

    public void TrackImmutable(DeclarationSyntax declaration)
    {
        if (declaration.IsImmutable)
        {
            immutableVariables.Add(ScopedVariableName(declaration.Name));
        }
    }

    /// <summary>Fails an assignment whose root is a local declared immutable.</summary>
    public void RequireMutable(string name, SourceSpan location)
    {
        if (immutableVariables.Contains(ScopedVariableName(name)))
        {
            throw Diagnostics.Error(location, DiagnosticCodes.ImmutableLocalWrite, $"Cannot assign to immutable local '{Spell(name)}'.");
        }
    }

    private Scope Innermost => scopes.TryPeek(out var scope) ? scope : main;

    private sealed class Scope(string prefix, bool alwaysPrefix)
    {
        public string Prefix { get; } = prefix;

        public bool AlwaysPrefix { get; } = alwaysPrefix;

        public Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);
    }
}
