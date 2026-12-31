namespace RetroSharp.Sdk.Plugin;

/// <summary>
/// Where an element of the view is written: a file's path, the 1-based line and column of its start, and its range of
/// UTF-16 code units. The host hands out each one with the element it locates, and a policy reports at it
/// (<see cref="SdkPluginProgramAnalysis.Report"/>); a span the host did not hand out is no place it knows.
/// </summary>
public sealed class SdkPluginSourceSpan(string path, int line, int column, int start, int length)
{
    public string Path { get; } = path;
    public int Line { get; } = line;
    public int Column { get; } = column;
    public int Start { get; } = start;
    public int Length { get; } = length;
}

/// <summary>What a <see cref="SdkPluginSymbol"/> is.</summary>
public enum SdkPluginSymbolKind
{
    Type,

    /// <summary>A free function, an extern, or a static or instance method of a type.</summary>
    Function,

    /// <summary>A field of a struct, or a static field of a type (whose <see cref="SdkPluginSymbol.Container"/> is its type).</summary>
    Field,

    /// <summary>A constant or a const array.</summary>
    Constant,
    EnumMember,

    /// <summary>A top-level variable: a resource. Globals belong to no namespace.</summary>
    Global,

    /// <summary>A parameter of a function, an instance method's implicit receiver included.</summary>
    Parameter,
    Local,

    /// <summary>A type parameter of a generic function or type, a <c>const</c> one included (<c>N</c> in <c>ActorSlots&lt;T, N&gt;</c>).</summary>
    TypeParameter,
}

/// <summary>What a type symbol declares.</summary>
public enum SdkPluginTypeKind
{
    None,
    Struct,
    StaticClass,
    Enum,
    Union,
    Interface,
}

/// <summary>
/// A declared thing of the program as its author wrote it: one object for each, so two symbols are the same only when
/// they are one object, as the language's bind gives them. Its kind, name and namespace are known at once; the rest is
/// read from the program the first time it is asked.
/// </summary>
public sealed class SdkPluginSymbol
{
    private readonly Lazy<SdkPluginSymbolFacts> facts;

    public SdkPluginSymbol(SdkPluginSymbolKind kind, string name, string @namespace, Func<SdkPluginSymbolFacts> facts)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(@namespace);
        ArgumentNullException.ThrowIfNull(facts);
        Kind = kind;
        Name = name;
        Namespace = @namespace;
        this.facts = new Lazy<SdkPluginSymbolFacts>(facts);
    }

    public SdkPluginSymbolKind Kind { get; }

    /// <summary>The name its author wrote, without its namespace or container.</summary>
    public string Name { get; }

    /// <summary>The namespace of the file that declares it, or of its container; empty for none.</summary>
    public string Namespace { get; }

    /// <summary>The type that declares a member, the enum of an enum member; null for a top-level declaration.</summary>
    public SdkPluginSymbol? Container => facts.Value.Container;

    /// <summary>The import path of the library whose source declares it; null for the author's own.</summary>
    public string? Package => facts.Value.Package;

    /// <summary>The intrinsic an extern binds, for the build's target.</summary>
    public string? IntrinsicId => facts.Value.IntrinsicId;

    /// <summary>Where its name is written; null for one the program declares without writing it, as an implicit receiver.</summary>
    public SdkPluginSourceSpan? Span => facts.Value.Span;

    public SdkPluginTypeKind TypeKind => facts.Value.TypeKind;

    /// <summary>A type's fields, methods, enum members or union cases, as written.</summary>
    public IReadOnlyList<SdkPluginSymbol> Members => facts.Value.Members;

    /// <summary>The interfaces a type implements, as written.</summary>
    public IReadOnlyList<SdkPluginSymbol> Conformances => facts.Value.Conformances;

    /// <summary>
    /// The type of a field, constant, global, parameter or local, a function's return type, or for an enum symbol its
    /// compiler-decided storage integer type (<c>u8</c>, <c>u16</c>, or <c>i16</c>).
    /// </summary>
    public SdkPluginTypeReference? Type => facts.Value.Type;

    /// <summary>A function's parameters, an instance method's implicit receiver first.</summary>
    public IReadOnlyList<SdkPluginSymbol> Parameters => facts.Value.Parameters;

    /// <summary>
    /// The type parameters of a generic function or type (<c>struct</c> or <c>union</c>, <c>const</c>
    /// parameters included), in declaration order. For a function, in the order a call's
    /// <see cref="SdkPluginCall.TypeArguments"/> give them: a method's type's first, then its own, then an implicit
    /// one, with no span, for each parameter of an interface type, which the language specializes the function for as
    /// for a type parameter: a function that is not generic may have those.
    /// </summary>
    public IReadOnlyList<SdkPluginSymbol> TypeParameters => facts.Value.TypeParameters;

    /// <summary>Whether a field or a method of a type is static: one per program rather than one per value of its type.</summary>
    public bool IsStatic => facts.Value.IsStatic;

    /// <summary>
    /// Whether a function is an extension point (<c>[extension]</c>): a top-level function of SDK library source whose body
    /// is a default a generated document of its library may replace, and which only its library's source calls.
    /// </summary>
    public bool IsExtensionPoint => facts.Value.IsExtensionPoint;

    /// <summary>Whether a field, a global or a local is declared as an array (<c>u8 cells[4];</c>), whose type is its element's.</summary>
    public bool IsArray => facts.Value.IsArray;

    /// <summary>
    /// The declared length of an array field, global, or local when it is a compile-time constant integer; null when the
    /// symbol is not an array or its length depends on an enclosing generic <c>const</c> type parameter.
    /// </summary>
    public int? ArrayLength => facts.Value.ArrayLength;

    /// <summary>
    /// For a <c>union</c> type, its authored case types in declaration order, preserving scalar cases and generic type
    /// arguments; empty for other symbols.
    /// </summary>
    public IReadOnlyList<SdkPluginTypeReference> CaseTypes => facts.Value.CaseTypes;

    /// <summary>Whether a parameter is passed by reference.</summary>
    public bool IsRef => facts.Value.IsRef;

    /// <summary>Whether a parameter is a receiver: a receiver function's <c>this</c> parameter or an instance method's implicit one.</summary>
    public bool IsReceiver => facts.Value.IsReceiver;

    /// <summary>
    /// The value of a constant or an enum member, the value a field of a resource type holds when it names a top-level
    /// resource handle (<c>SceneAsset Hall = Scene.Load("hall.tmj")</c>), none for the resource a statement loads, which no
    /// source names, or a parameter's default value when it is a
    /// constant, which a call that leaves the parameter out passes (<see cref="int"/>, <see cref="bool"/> or
    /// <see cref="string"/>).
    /// </summary>
    public object? Value => facts.Value.Value;

    /// <summary>
    /// The arguments a top-level variable's declaration passes its factory, in the order it writes them: <c>Hero</c> and
    /// <c>"walk"</c> for <c>AnimationClip Walk = Animation.Clip(Hero, "walk")</c>; none for any other symbol.
    /// </summary>
    public IReadOnlyList<SdkPluginArgument> Arguments => facts.Value.Arguments;

    /// <summary>A function's body, for the build's target, in evaluation order; null for an extern or a method without one.</summary>
    public SdkPluginFlow? Body => facts.Value.Body;

    /// <summary>Its name with its namespace and its containers: <c>Game.Level.Board.Reset</c>.</summary>
    public string QualifiedName => string.Join(".", Path().Reverse().Where(part => part.Length > 0));

    /// <summary>
    /// The name a generated document writes for a top-level declaration or a member a path names (an enum member, a
    /// static member), which names it from any file whatever the library's namespaces and the file's own declarations:
    /// <c>global::Game.Player</c>; a member's is its container's and its own name. It is for a document's text, not for a
    /// message, which names a declaration by its <see cref="QualifiedName"/>.
    /// </summary>
    public string GlobalName => Container is { } container ? container.GlobalName + "." + Name : "global::" + QualifiedName;

    private IEnumerable<string> Path()
    {
        for (var symbol = this; symbol is not null; symbol = symbol.Container)
        {
            yield return symbol.Name;
            if (symbol.Container is null)
            {
                yield return symbol.Namespace;
            }
        }
    }
}

/// <summary>
/// What <see cref="SdkPluginSymbol"/> reads when it is first asked: the facts the host gives of one symbol. The host fills
/// it; a plugin reads <see cref="SdkPluginSymbol"/>.
/// </summary>
public sealed record SdkPluginSymbolFacts(
    SdkPluginSymbol? Container,
    string? Package,
    string? IntrinsicId,
    SdkPluginSourceSpan? Span,
    SdkPluginTypeKind TypeKind,
    IReadOnlyList<SdkPluginSymbol> Members,
    IReadOnlyList<SdkPluginSymbol> Conformances,
    SdkPluginTypeReference? Type,
    IReadOnlyList<SdkPluginSymbol> Parameters,
    bool IsRef,
    bool IsReceiver,
    object? Value,
    SdkPluginFlow? Body)
{
    public IReadOnlyList<SdkPluginSymbol> TypeParameters { get; init; } = [];

    public bool IsStatic { get; init; }

    public bool IsArray { get; init; }

    public int? ArrayLength { get; init; }

    public IReadOnlyList<SdkPluginTypeReference> CaseTypes { get; init; } = [];

    public bool IsExtensionPoint { get; init; }

    public IReadOnlyList<SdkPluginArgument> Arguments { get; init; } = [];
}

/// <summary>
/// A type: its name as its author declared it (a built-in type's as the language names it), the symbol it names (null
/// for a built-in type and a constant argument) and its type arguments: <c>ActorSlots&lt;Bat, 4&gt;</c> has <c>Bat</c> and
/// <c>4</c>, as has <c>ActorSlots&lt;Bat, MaxBats&gt;</c> where the program declares <c>MaxBats</c> as 4, since a constant
/// argument is its value, and inside a generic declaration <c>ActorSlots&lt;T, N&gt;</c> has its type parameters.
/// Within one program view, compare types by reference. Aliases share their target's reference, each specialization
/// has its own, and implicit type parameters are distinct even when they stand for the same interface.
/// </summary>
public sealed record SdkPluginTypeReference(string Name, SdkPluginSymbol? Symbol, IReadOnlyList<SdkPluginTypeReference> Arguments)
{
    /// <summary>
    /// The type as a generated document writes it, naming each declared type by its <see cref="SdkPluginSymbol.GlobalName"/>:
    /// <c>global::Game.ActorSlots&lt;global::Game.Bat, 4&gt;</c>.
    /// </summary>
    public string GlobalName =>
        (Symbol is { Kind: not SdkPluginSymbolKind.TypeParameter } symbol ? symbol.GlobalName : Name)
        + (Arguments.Count == 0 ? "" : $"<{string.Join(", ", Arguments.Select(argument => argument.GlobalName))}>");
}

/// <summary>What a node of a function's flow is.</summary>
public enum SdkPluginFlowKind
{
    /// <summary>Its children in order.</summary>
    Sequence,

    /// <summary>
    /// A call (<see cref="SdkPluginFlow.Call"/>), after the flow of its arguments, which are its children: those written,
    /// then each default value it leaves out, in parameter order, as written in its function.
    /// </summary>
    Call,

    /// <summary>A store (<see cref="SdkPluginFlow.Write"/>), after the flow of the value stored, its children.</summary>
    Write,

    /// <summary>
    /// <c>if</c> or <c>?:</c>: the condition, the branch taken when it holds, the other (an empty sequence when none). A
    /// condition is a sequence with the condition's span, whether its value is known or not.
    /// </summary>
    Branch,

    /// <summary>
    /// <c>while</c> or <c>for</c>: the condition, the body, then what runs after each pass. The condition is a sequence
    /// with its span, as a <see cref="Branch"/>'s; a <c>for</c> with none has a true one, with the span of the <c>for</c>,
    /// and a range <c>for</c> an empty sequence with no span.
    /// </summary>
    Loop,

    /// <summary><c>do</c>: the condition, a sequence with its span, the body (which runs first), and an empty sequence.</summary>
    DoLoop,

    /// <summary>A <c>switch</c>: each case, then the default (an empty sequence when none).</summary>
    Choice,
    Return,
    Break,
    Continue,

    /// <summary><c>!</c> over its one child, a condition as a <see cref="Branch"/>'s is.</summary>
    Not,

    /// <summary><c>&amp;&amp;</c> over its two children, each a condition as a <see cref="Branch"/>'s is.</summary>
    And,

    /// <summary><c>||</c> over its two children, each a condition as a <see cref="Branch"/>'s is.</summary>
    Or,

    /// <summary>A condition whose value is known (<see cref="SdkPluginFlow.Constant"/>).</summary>
    Constant,
}

/// <summary>
/// A function's control flow and the order it evaluates its calls and stores in, without the language's syntax: a
/// policy follows the paths a call or a store lies on.
/// </summary>
public sealed record SdkPluginFlow(SdkPluginFlowKind Kind, IReadOnlyList<SdkPluginFlow> Children, SdkPluginSourceSpan? Span)
{
    public SdkPluginCall? Call { get; init; }

    public SdkPluginFieldPath? Write { get; init; }

    /// <summary>
    /// The place whose value a <see cref="SdkPluginFlowKind.Return"/> returns, when its value is a place
    /// (<c>return body.x;</c>, the body of <c>=&gt; body.x</c>), as a store's <see cref="Write"/> names its own; null for
    /// one that returns nothing or a value it computes, a call's result included.
    /// </summary>
    public SdkPluginFieldPath? Read { get; init; }

    public object? Constant { get; init; }

    /// <summary>
    /// Whether it runs on the build's target as far as the constant conditions tell, as folding keeps it: false in the arm
    /// of an <c>if</c> or <c>?:</c> that a <see cref="SdkPluginFlowKind.Constant"/> condition does not take, and in the
    /// body and step of a loop whose condition is constant false; true elsewhere. Exits are not considered: code after a
    /// <c>return</c> stays reachable.
    /// </summary>
    public bool IsReachable { get; init; } = true;
}

/// <summary>
/// A call: the function the language's bind resolves it to, among the declarations of its name the one the arguments
/// apply to on the build's target (null when it resolves none), and its arguments as written,
/// each with the parameter it binds (<see cref="SdkPluginArgument.Parameter"/>). A call through a value of a type
/// parameter or an interface targets the interface's method. The value a call passes as the receiver or the first
/// parameter comes first, whichever form passes it: the value of <c>x.M()</c>, the receiver of the method a bare call of
/// a member of its type is written in (an instance method, a receiver function written for the type, or a body it takes
/// from an interface). A
/// parameter the call leaves to its default value has no argument; the call's flow node holds the default's flow.
/// </summary>
public sealed class SdkPluginCall
{
    public SdkPluginCall(
        SdkPluginSymbol? target,
        IReadOnlyList<SdkPluginArgument> arguments,
        SdkPluginSourceSpan span,
        IReadOnlyList<SdkPluginTypeReference>? typeArguments,
        IReadOnlyList<SdkPluginSymbol> runs)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(span);
        ArgumentNullException.ThrowIfNull(runs);
        Target = target;
        Arguments = arguments;
        Span = span;
        TypeArguments = typeArguments;
        Runs = runs;
    }

    /// <summary>The overload the bind selected for the build's target, or null when unresolved.</summary>
    public SdkPluginSymbol? Target { get; }

    public IReadOnlyList<SdkPluginArgument> Arguments { get; }

    public SdkPluginSourceSpan Span { get; }

    /// <summary>
    /// The type arguments of a call, in the order of its target's <see cref="SdkPluginSymbol.TypeParameters"/>: those of a
    /// generic function, written or inferred, then, for each interface-typed parameter, the type of the argument it takes;
    /// a type parameter of the function the call is written in, an implicit one included, stands for itself, except in
    /// the body of a run (<see cref="SdkPluginRun.Body"/>), where it is the run's argument. Empty for a call to a function
    /// with no type parameters; null for a generic call whose type arguments the language knows only once the generic is
    /// specialized.
    /// </summary>
    public IReadOnlyList<SdkPluginTypeReference>? TypeArguments { get; }

    /// <summary>
    /// The functions the call may run: for a call through a value of a union, each case's function of its name; otherwise
    /// its target. Empty when it resolves none.
    /// </summary>
    public IReadOnlyList<SdkPluginSymbol> Runs { get; }
}

/// <summary>
/// A function as the language compiles it for one specialization: its type arguments, in the order of its
/// <see cref="SdkPluginSymbol.TypeParameters"/>, each a type for a type parameter or, for an interface-typed parameter,
/// the type of its value. The host gives one run for each function and type arguments, so two runs are one
/// specialization exactly when they are one object: types the same by their symbols, built-in ones by name, constant
/// arguments by value however written.
/// </summary>
public sealed class SdkPluginRun
{
    private readonly Lazy<SdkPluginFlow?> body;
    private readonly Lazy<IReadOnlyList<SdkPluginRunCall>> calls;
    private readonly Lazy<IReadOnlyDictionary<SdkPluginFlow, SdkPluginRunCall>> byNode;

    /// <param name="body">What <see cref="Body"/> gives, read the first time it is asked.</param>
    /// <param name="calls">What <see cref="Calls"/> gives, read the first time it is asked.</param>
    public SdkPluginRun(
        SdkPluginSymbol function,
        IReadOnlyList<SdkPluginTypeReference> typeArguments,
        Func<SdkPluginFlow?> body,
        Func<IReadOnlyList<SdkPluginRunCall>> calls)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(typeArguments);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(calls);
        Function = function;
        TypeArguments = typeArguments;
        this.body = new Lazy<SdkPluginFlow?>(body);
        this.calls = new Lazy<IReadOnlyList<SdkPluginRunCall>>(calls);
        byNode = new Lazy<IReadOnlyDictionary<SdkPluginFlow, SdkPluginRunCall>>(() =>
            Calls.ToDictionary(call => call.Node, ReferenceEqualityComparer.Instance as IEqualityComparer<SdkPluginFlow>));
    }

    public SdkPluginSymbol Function { get; }

    /// <summary>Empty for a function with no type parameters, and for a run whose type arguments the language does not give.</summary>
    public IReadOnlyList<SdkPluginTypeReference> TypeArguments { get; }

    /// <summary>
    /// The function's body as the language binds it under the type arguments: each call's target, looked up again through
    /// a value (a struct's method, a struct's receiver function), its <see cref="SdkPluginCall.Runs"/>, arguments, paths and
    /// type arguments, and each condition whose value they decide, with what it leaves out
    /// (<see cref="SdkPluginFlow.IsReachable"/>). A run with no type arguments has its function's
    /// <see cref="SdkPluginSymbol.Body"/> itself. Null for an extern or a method without one.
    /// </summary>
    public SdkPluginFlow? Body => body.Value;

    /// <summary>The calls of <see cref="Body"/>, in evaluation order, every arm included, each with the runs it enters.</summary>
    public IReadOnlyList<SdkPluginRunCall> Calls => calls.Value;

    /// <summary>The call of a call node of <see cref="Body"/>; a node of another body breaks the contract.</summary>
    public SdkPluginRunCall Of(SdkPluginFlow node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return byNode.Value.TryGetValue(node, out var call)
            ? call
            : throw new SdkPluginContractException("An SDK plugin asked a run for a call node of another body.");
    }
}

/// <summary>
/// A call of a run's body (<see cref="Node"/>, whose <see cref="SdkPluginFlow.Call"/> is the call under the run) and the
/// runs it enters: its target with the call's type arguments, or for a call through a value of a union each case's
/// function with the type arguments the language takes it with for that case. A call that would enter a run of a function
/// whose type arguments grow out of those of a run that led to it, which the language refuses (RS1304), enters none.
/// </summary>
public sealed record SdkPluginRunCall(SdkPluginFlow Node, IReadOnlyList<SdkPluginRun> Runs);

/// <summary>
/// An argument as written: its value when it is constant, the declaration it names (a constant, an enum member, a
/// global, a static field, or a constant, enum member or global held by an unmodified local alias), and its field path
/// when it is one.
/// </summary>
public sealed record SdkPluginArgument(object? Constant, SdkPluginSymbol? Symbol, SdkPluginFieldPath? Path, SdkPluginSourceSpan Span)
{
    /// <summary>
    /// The parameter of the function the bind chooses for the call that takes it, positional or named, as the bind took
    /// it when it chose the function; a method's receiver, the method's <c>this</c>. One of the target's
    /// <see cref="SdkPluginSymbol.Parameters"/>. Null when the bind chooses no function for the
    /// call, or for an argument past its parameters, such as those of a resource declaration the SDK binds later.
    /// </summary>
    public SdkPluginSymbol? Parameter { get; init; }

    /// <summary>
    /// The constant values it can take: <see cref="Constant"/> alone when it has one, else the values of each branch of
    /// a conditional and each arm, the default included, of a switch expression, recursively, when every one is constant
    /// (a value may repeat). Null when a part has no constant value, such as a stored or computed value.
    /// </summary>
    public IReadOnlyList<object>? Values { get; init; }

    /// <summary>
    /// The type of its value as the bind gives it, before the conversion to its parameter's type, as Roslyn's
    /// <c>IConversionOperation.Operand.Type</c>: <c>Mode</c> for a member or a value of <c>enum Mode</c> passed to a
    /// <c>u8</c> parameter, the type a cast casts to. Null for an implicit receiver.
    /// </summary>
    public SdkPluginTypeReference? Type { get; init; }
}

/// <summary>
/// A place a value is stored in: a root (a parameter, a local, a static field or a global) and the fields after it, up
/// to the first element index (<see cref="Indexed"/>), whose element is not known. A <c>ref</c> local is the place its
/// declaration binds.
/// </summary>
public sealed record SdkPluginFieldPath(SdkPluginSymbol Root, IReadOnlyList<SdkPluginSymbol> Fields, bool Indexed);

/// <summary>
/// The program as its author wrote it, for the build's target, as the language's bind resolves it: its declarations,
/// their members, and the flow, calls and stores of each function. A narrow view of facts, not the syntax tree.
/// </summary>
public sealed class SdkPluginProgramView
{
    private readonly Lazy<ILookup<string, SdkPluginSymbol>> qualified;
    private readonly Func<SdkPluginSymbol, string, IReadOnlyList<SdkPluginRun>> runsNamed;
    private readonly Lazy<SdkPluginRun?> main;
    private readonly Func<SdkPluginSymbol, IReadOnlyList<SdkPluginTypeReference>, SdkPluginRun> run;

    /// <param name="declarations">What <see cref="Declarations"/> gives.</param>
    /// <param name="runsNamed">What <see cref="RunsNamed"/> answers: the language's lookup.</param>
    /// <param name="main">What <see cref="Main"/> gives, read the first time it is asked.</param>
    /// <param name="run">What <see cref="Run"/> answers.</param>
    public SdkPluginProgramView(
        IReadOnlyList<SdkPluginSymbol> declarations,
        Func<SdkPluginSymbol, string, IReadOnlyList<SdkPluginRun>> runsNamed,
        Func<SdkPluginRun?> main,
        Func<SdkPluginSymbol, IReadOnlyList<SdkPluginTypeReference>, SdkPluginRun> run)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        ArgumentNullException.ThrowIfNull(runsNamed);
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(run);
        Declarations = declarations;
        this.runsNamed = runsNamed;
        this.main = new Lazy<SdkPluginRun?>(main);
        this.run = run;
        qualified = new Lazy<ILookup<string, SdkPluginSymbol>>(() =>
            declarations.Concat(declarations.SelectMany(declaration => declaration.Members))
                .ToLookup(symbol => symbol.QualifiedName, StringComparer.Ordinal));
    }

    /// <summary>
    /// The top-level types, functions, constants and globals of the program, the libraries' included, and a global for
    /// the resource a statement the program runs loads (<c>Scene.Load("level.tmj");</c>), one of each type no top-level
    /// declaration has, of the declaration the compiler writes for it, named by the call with its file.
    /// </summary>
    public IReadOnlyList<SdkPluginSymbol> Declarations { get; }

    /// <summary>
    /// The run of the program's entry, the function the language starts it from, <c>Main</c> with no parameters, of its
    /// declarations the one for the build's target; null for a program without one. What the program runs is what its
    /// calls enter, run by run (<see cref="SdkPluginRun.Calls"/>).
    /// </summary>
    public SdkPluginRun? Main => main.Value;

    /// <summary>
    /// The run of a function with these type arguments, in the order of its <see cref="SdkPluginSymbol.TypeParameters"/>,
    /// such as one a generated document calls: the one object for that specialization. It takes only type references the
    /// view handed out, and throws <see cref="SdkPluginContractException"/> for any other.
    /// </summary>
    public SdkPluginRun Run(SdkPluginSymbol function, IReadOnlyList<SdkPluginTypeReference> typeArguments)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(typeArguments);
        return run(function, typeArguments);
    }

    /// <summary>
    /// The declarations of a name with its namespace and container (<see cref="SdkPluginSymbol.QualifiedName"/>), such as
    /// <c>Game.Level.Board.Reset</c>: every one, since receiver functions for two types share one.
    /// </summary>
    public IReadOnlyList<SdkPluginSymbol> Find(string qualifiedName) => qualified.Value[qualifiedName].ToList();

    /// <summary>
    /// The runs a call <c>value.name(...)</c> through a value of the type enters, as the language's lookup finds their
    /// functions: the type's own method (a struct's method or a struct's receiver function, with a receiver function over a
    /// type parameter whose constraints the type meets), else the body it takes from an interface it conforms to, whose
    /// container is that interface; several where one step of the lookup gives several, such as two interfaces' bodies,
    /// which the language reports at the type; empty where it names none. A member the type writes for another target only
    /// does not count. Each run has the type arguments such a call gives its function: the type, for an interface body's
    /// receiver or for the type parameter a receiver function over one takes its receiver as, so its calls through the
    /// receiver enter the type's own functions.
    /// </summary>
    public IReadOnlyList<SdkPluginRun> RunsNamed(SdkPluginSymbol type, string name)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(name);
        return runsNamed(type, name);
    }
}
