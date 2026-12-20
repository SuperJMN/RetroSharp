using System.Diagnostics.CodeAnalysis;
using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

public static class LanguageFrontend
{
    public static ILanguageFrontend Default { get; } = new DefaultLanguageFrontend(_ => []);

    /// <summary>
    /// The language frontend seeded with <paramref name="readAtCompileTime"/>, the parameters of an extern function
    /// that something outside the language reads at compile time, so expanded calls keep those parameters, and the
    /// parameters that reach them, substituted as written rather than binding them into run-time locals, and a target
    /// emits no function that has one as a body shared by its calls (<see cref="ParameterSyntax.IsCompileTime"/>).
    /// </summary>
    public static ILanguageFrontend WithCompileTimeParameters(
        Func<FunctionSyntax, IEnumerable<string>> readAtCompileTime,
        IReadOnlySet<string>? trackedStorageRoots = null)
    {
        ArgumentNullException.ThrowIfNull(readAtCompileTime);
        return new DefaultLanguageFrontend(readAtCompileTime, trackedStorageRoots);
    }

    /// <summary>Whether the type is a built-in scalar (<c>i8</c>, <c>u8</c>, <c>i16</c>, <c>u16</c> or <c>bool</c>): a number, never an aggregate.</summary>
    public static bool IsScalarType(string type) => LetTypeInference.IsScalarType(type);

    /// <summary>
    /// Whether the type is one the language has built in (<c>void</c>, a scalar, <c>string</c>, <c>ptr&lt;T&gt;</c>), which it
    /// knows wherever it is written; any other type a program reaches a target with is one it declares, since the bind
    /// reports a type that names nothing in scope.
    /// </summary>
    public static bool IsBuiltInType(string type) => ArgumentApplicability.BuiltInTypes.Contains(ClosedTypeReference.Parse(type).Name);

    /// <summary>
    /// Returns the value of a call-free branch condition that is a compile-time constant, or
    /// null. Targets emit only the taken arm, also after an inlined call's arguments are substituted.
    /// </summary>
    public static bool? ConstantCondition(ExpressionSyntax condition) =>
        ConstantBranchPruner.ConstantCondition(condition);

    /// <summary>
    /// The program without the arm of each <c>if</c> that the given named constants decide, and the body of each
    /// <c>while</c> they make false, such as a target's facts; a loop or an <c>if</c> that reads none of them stays whole.
    /// </summary>
    public static ProgramSyntax RemoveBranchesDecidedBy(ProgramSyntax program, IReadOnlyDictionary<string, int> constants) =>
        ConstantBranchRemover.Remove(RequireLowered(program), constants);

    /// <summary>
    /// The value of a compile-time constant expression, as Roslyn's <c>SemanticModel.GetConstantValue</c> gives it, by the
    /// language's one evaluator: an <see cref="int"/> for an integer or a bool (0 or 1), a <see cref="string"/> for a
    /// string; null for an expression with no constant value, or an integer whose value depends on the width it is
    /// computed at, such as <c>(i16)32767 + 1</c>. With the bind, an expression of the bound program, or one a lowering
    /// rebuilt from it, reads its names through the bind's symbols: named constants of the top level and of a class, enum
    /// members, const arrays' elements, <c>sizeof</c>, <c>offsetof</c> and <c>countof</c>. Without it, an expression of
    /// a program the fold has lowered (<see cref="ILanguageFrontend.FinalizeGeneratedProgram"/>), where each of them, and
    /// an inline function's argument, is already its literal, such as <c>16 + 1</c> once a helper's argument is substituted.
    /// </summary>
    public static object? ConstantValue(ExpressionSyntax expression, NameBinding? binding = null) =>
        (binding is null ? ConstantEvaluator.ValueOf(expression, ConstantNames.None) : binding.ConstantOf(expression)) switch
        {
            { Value: string text } => text,
            { Wraps: ConstantWrap.None, Number: { } number } => number,
            _ => null,
        };

    /// <summary>
    /// The program without what its constant conditions remove, as the targets emit it: the arm of each <c>if</c> its
    /// condition does not select, the taken arm staying under its <c>if</c>, and each <c>while</c> whose condition is
    /// false, in the program as written. An arm that only an argument decides stays: a target may emit the helper once
    /// for every call.
    /// </summary>
    public static ProgramSyntax RemoveConstantBranches(ProgramSyntax program) =>
        ConstantBranchRemover.Remove(RequireLowered(program), constants: null);

    /// <summary>
    /// Replaces zero-argument calls to functions named in <paramref name="values"/> with typed <c>i16</c> literals
    /// and folds enclosing constant expressions, leaving functions without matching calls unchanged.
    /// </summary>
    public static ProgramSyntax SubstituteConstantCalls(ProgramSyntax program, IReadOnlyDictionary<string, int> values) =>
        ConstantFolder.SubstituteConstantCalls(RequireLowered(program), values);

    /// <summary>
    /// Whether evaluating an expression writes nothing its caller can see, by the fact of what each function of
    /// <paramref name="functions"/> it calls writes, <c>pure</c> or not; an extern by its <c>pure</c>, and a call of no
    /// function there writes the target's state. A target may then evaluate it earlier or later without changing the
    /// result. A program whose enums are lowered reads a by-value parameter of an enum type it no longer knows as one its
    /// caller may see written.
    /// </summary>
    public static Func<ExpressionSyntax, bool> SideEffectFree(IReadOnlyDictionary<string, FunctionSyntax> functions) =>
        ProgramEffects.Of(functions, []).WritesNothing;

    /// <summary>
    /// What the code of a program reads and writes before the static interface lowering names one function in each call:
    /// a call runs the functions of the program the bind chose for it (<see cref="FunctionEffects.TargetsOf"/>), so a
    /// local a call writes through its receiver is written however the call is spelled (#4662), and one a call only reads
    /// through it is not. A pass over the lowered program asks <see cref="ProgramFunctions.Effects"/>.
    /// </summary>
    public static FunctionEffects BoundEffects(ProgramSyntax program, NameBinding binding) => new BoundCalls(program, binding).Effects;

    /// <summary>
    /// The slot among <paramref name="callee"/>'s parameters the call's first argument binds: 1 after the receiver a
    /// qualified call passes to a function that takes one, written or a class method's implicit one, else 0.
    /// </summary>
    public static int FirstArgumentSlot(Syntax call, FunctionSyntax callee) => BoundCalls.FirstArgumentSlot(call, callee);

    /// <summary>
    /// Whether the expression is a value the language keeps at exactly 0 or 1, given the declared
    /// type <paramref name="leafType"/> reports for a variable, field, element or call. A target
    /// may then flip, combine or compare it as one bit.
    /// </summary>
    public static bool IsBoolValue(ExpressionSyntax expression, Func<ExpressionSyntax, string?> leafType) =>
        BoolValues.IsBool(expression, leafType);

    /// <summary>Whether the operator compares its operands: <c>==</c>, <c>!=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c> or <c>&gt;=</c>.</summary>
    public static bool IsComparisonOperator(string symbol) => BoolValues.IsComparison(symbol);

    /// <summary>
    /// Whether a word operation takes the operator's runtime sequence or bitwise form: <c>*</c>, <c>/</c>, <c>%</c>,
    /// <c>&lt;&lt;</c>, <c>&gt;&gt;</c>, <c>&amp;</c>, <c>|</c> or <c>^</c>.
    /// </summary>
    public static bool IsWordArithmeticOrBitwiseOperator(string symbol) =>
        OperandTypes.IsRuntimeArithmetic(symbol) || BoolValues.IsBitwise(symbol);

    /// <summary>The relational operator that compares the same operands swapped: <c>a &lt; b</c> is <c>b &gt; a</c>.</summary>
    public static string SwappedRelationalOperator(string symbol) => BoolValues.SwappedRelational(symbol);

    /// <summary>
    /// The branchless form of <c>!operand</c> as a value: compute <paramref name="value"/>, then flip
    /// bit 0 when <paramref name="flipBit"/>. A comparison <paramref name="value"/> is the inverted
    /// comparison and needs a branchless form of its own.
    /// </summary>
    public static bool TryPlanBoolNegation(
        ExpressionSyntax operand,
        Func<ExpressionSyntax, string?> leafType,
        out ExpressionSyntax value,
        out bool flipBit) =>
        BoolValues.TryPlanNegation(operand, leafType, out value, out flipBit);

    /// <summary>
    /// <c>==</c> or <c>!=</c> between two bools as <c>left ^ right</c> (or <c>left</c> alone when
    /// <paramref name="right"/> is null), flipped once more when <paramref name="flip"/>.
    /// </summary>
    public static bool TryPlanBoolEquality(
        BinaryExpressionSyntax binary,
        Func<ExpressionSyntax, string?> leafType,
        out ExpressionSyntax left,
        out ExpressionSyntax? right,
        out bool flip) =>
        BoolValues.TryPlanEquality(binary, leafType, out left, out right, out flip);

    /// <summary>
    /// Expands a statement helper using the language's argument binding, default, capture, and
    /// fresh-local rules. Targets retain only the decision whether the helper is expanded. Each comparison of strings
    /// is its value there, and one a run-time condition leaves without a value is an error at that condition.
    /// </summary>
    public static BlockSyntax ExpandStatementHelper(
        FunctionSyntax function,
        FunctionCall call,
        ProgramFunctions functions,
        Func<string, string>? spell = null) =>
        ParameterSubstitution.RequireStringsDecided(CallExpansion.ExpandStatement(function, call, functions, spell));

    /// <summary>
    /// Expands a statement helper while retaining the specified declaration identities. This is
    /// intended for source products whose fixed storage names are part of a separately validated
    /// host contract; every other helper-local binding still receives a fresh name.
    /// </summary>
    public static BlockSyntax ExpandStatementHelper(
        FunctionSyntax function,
        FunctionCall call,
        IReadOnlySet<string> preservedDeclarationNames,
        ProgramFunctions functions) =>
        ParameterSubstitution.RequireStringsDecided(CallExpansion.ExpandStatement(function, call, functions, spell: null, preservedDeclarationNames));

    /// <summary>
    /// Whether a statement is a statement helper expansion's capture of the runtime index that selects
    /// an array element passed to a parameter, with or without <c>ref</c>, the receiver included. The
    /// expansion reads the capture only as the index of that array and never writes it.
    /// </summary>
    public static bool IsElementIndexCapture(StatementSyntax statement, out DeclarationSyntax capture) =>
        SelectedElementAnalysis.IsElementIndexCapture(statement, out capture);

    /// <summary>
    /// The storage path a capture may read in place of its own copy, or null. That is an index that
    /// the statements in the capture's scope cannot write and that no body of
    /// <paramref name="functions"/> can name on its own: a helper local, another capture, or a
    /// variable whose root no body names as a global, such as a field of the game the entry function
    /// declares. Reading it then gives the value the capture would hold.
    /// </summary>
    public static string? InPlaceElementIndex(
        DeclarationSyntax capture,
        IReadOnlyList<StatementSyntax> scope,
        ProgramFunctions functions) =>
        SelectedElementAnalysis.InPlaceIndex(capture, scope, functions.FreelyNamedRoots, functions.Effects);

    /// <summary>
    /// The array elements that statements access through an index capture, with how many accesses
    /// they spell and whether every path through them accesses the element.
    /// </summary>
    public static IReadOnlyList<(ExpressionSyntax ArrayBase, string IndexCapture, int Accesses, bool AccessedOnEveryPath)> SelectedElements(
        IReadOnlyList<StatementSyntax> statements) =>
        SelectedElementAnalysis.Find(statements)
            .Select(element => (element.ArrayBase, element.IndexCapture, element.Accesses, element.AccessedOnEveryPath))
            .ToList();

    /// <summary>
    /// Expands a value helper using the language's argument binding and substitution rules.
    /// </summary>
    public static ExpressionSyntax ExpandValueHelper(
        FunctionSyntax function,
        FunctionCall call,
        ProgramFunctions functions,
        Func<string, string>? spell = null) =>
        ParameterSubstitution.RequireStringsDecided(CallExpansion.ExpandValue(function, call, functions, spell));

    /// <summary>
    /// Gives each argument that reaches an operand a call reads in place, directly or through the parameters of the
    /// helpers that hand it on, a fixed local of its own when it is not already in a form that operand reads in
    /// place: the statement that evaluates the call is preceded by a declaration of the type of the <c>i16</c> or
    /// <c>u16</c> parameter it is passed to, or else of the type <c>let</c> would give the argument, and the call
    /// passes the local instead. <paramref name="policy"/> names the operands and their forms: for a callee, the
    /// extern function it names, and an argument index, the forms that argument is read in place in, or null when
    /// it is evaluated as any other. Only a call its
    /// statement evaluates once is captured, under the condition that decides whether it runs; an argument that needs
    /// a local where a loop evaluates the call again after its body, that writes a variable, whose statement writes one it reads, or whose type
    /// cannot be inferred, is reported at the argument. An outer <c>(i8)</c> or <c>(u8)</c> cast stays
    /// on the call around the local. An <c>i8</c> variable, field or element passed there through a 16-bit parameter
    /// is passed as <c>(i8)</c> of it, so the operand keeps the sign the parameter would give it. Functions
    /// <c>Main</c> never calls are left as written. A program without such arguments is returned as it was.
    /// </summary>
    public static ProgramSyntax CaptureInPlaceOperands(
        ProgramSyntax program,
        Func<string, FunctionSyntax, int, Func<ExpressionSyntax, bool>?> policy)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(policy);
        return InPlaceOperandCapture.Capture(RequireLowered(program), policy);
    }

    /// <summary>
    /// The one wording of the error for a type name declared twice in a namespace. This frontend raises it for the
    /// merged program and the physical-namespace composer, which sees the names before they are renamed apart,
    /// raises it with the authored names.
    /// </summary>
    public static string DuplicateTypeNameMessage(string declaring, string existing) =>
        $"Cannot declare '{declaring}': the program already declares '{existing}'; choose another name.";

    /// <summary>
    /// A use of a variable after the block that declares it has ended. The compilers give a block's
    /// bytes to the blocks that follow it (#1433), so the variable's value is gone.
    /// </summary>
    public static string OutOfScopeVariableMessage(string name) =>
        $"Use of variable '{name}' outside the block that declares it.";

    /// <summary>
    /// Each local a lowering named apart from its author's name (<see cref="DeclarationKind.Local"/>), by its name in the lowered
    /// program, as its author wrote it: <c>x</c> for <c>x::1</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> AuthoredLocals(IEnumerable<DeclarationSymbol> declarations) =>
        StaticMethodSpellings.AuthoredLocals(declarations);

    /// <summary>A local of <paramref name="program"/> as its author spells it (<see cref="AuthoredLocals"/>).</summary>
    public static string SpellLocal(ProgramSyntax program, string name) => SpellVariable(name, AuthoredLocals(program.Declarations)) ?? name;

    /// <summary>
    /// A target's storage name, such as <c>A::arr[5]</c> or <c>G::h.a</c>, as its author spells it when its root is a variable the
    /// compiler names apart from its author, given by the name its author reads it by: <c>A.arr[5]</c>, <c>G.h.a</c>.
    /// Null for a path whose root is no such variable.
    /// </summary>
    public static string? SpellVariable(string path, IReadOnlyDictionary<string, string> authoredNames)
    {
        var root = ParameterSubstitution.RootOf(path);
        return authoredNames.TryGetValue(root, out var authored) ? authored + path[root.Length..] : null;
    }

    /// <summary>
    /// The expression as source spells it, for a message that quotes it, so the reader sees which expression it is
    /// about.
    /// </summary>
    public static string SourceText(ExpressionSyntax expression) => ExpressionSourceText.Write(expression);

    /// <summary>
    /// For a pass over a program whose classes are lowered and that still declares its aliases, the type each type name
    /// stands for: an alias the type <paramref name="binding"/>, the program's bind, follows its chain to, a built-in
    /// alias and an enum whose values fit no byte the type that stores it.
    /// </summary>
    public static Func<string, string> TypeResolution(ProgramSyntax program, NameBinding binding) =>
        TypeAliasResolver.Resolution(RequireLowered(program), binding);

    /// <summary>
    /// Writes an expression of a lowered program as the author of <c>function</c> wrote it, for a message that quotes it:
    /// without the receiver the frontend gives a method, and with each call spelled as source spells it,
    /// <c>Fx.Pick(frames)</c> and <c>a.Level()</c>.
    /// </summary>
    public static Func<ExpressionSyntax, FunctionSyntax?, string> SourceTextWriter(
        IEnumerable<FunctionSyntax> functions,
        IEnumerable<StructSyntax> structs,
        IReadOnlyList<DeclarationSymbol> declarations)
    {
        var spellings = StaticMethodSpellings.Build(new ProgramSyntax(structs.ToList(), functions.ToList()) { Declarations = declarations });
        return (expression, function) => ExpressionSourceText.Write(expression, function, spellings);
    }

    /// <summary>
    /// Spells each function of a lowered program as its author does, for a report that names it: a static method as
    /// <c>Geometry.Move</c>, a method two classes declare as <c>B.Sync</c>, and any other under its own name.
    /// </summary>
    public static Func<string, string> FunctionSpelling(
        IEnumerable<FunctionSyntax> functions,
        IEnumerable<StructSyntax> structs,
        IReadOnlyList<DeclarationSymbol> declarations) =>
        StaticMethodSpellings.Build(new ProgramSyntax(structs.ToList(), functions.ToList()) { Declarations = declarations }).Spell;

    /// <summary>
    /// Spells a variable of a lowered program, or a path that starts with one, as its author does, for a report that
    /// names it: a static field as <c>Score.points</c>, a local named apart under its author's name, and any other
    /// under its own.
    /// </summary>
    public static Func<string, string> VariableSpelling(
        IEnumerable<FunctionSyntax> functions,
        IEnumerable<StructSyntax> structs,
        IReadOnlyList<DeclarationSymbol> declarations) =>
        StaticMethodSpellings.Build(new ProgramSyntax(structs.ToList(), functions.ToList()) { Declarations = declarations }).Variable;

    /// <summary>
    /// Spells a declared type of a lowered program as its author does, for a diagnostic that names it: a specialization
    /// as <c>Box&lt;Coin&gt;</c>, a namespaced type with its namespace where ambiguous, and any other under its own name.
    /// </summary>
    public static Func<string, string> TypeSpelling(
        IEnumerable<FunctionSyntax> functions,
        IEnumerable<StructSyntax> structs,
        IReadOnlyList<DeclarationSymbol> declarations) =>
        StaticMethodSpellings.Build(new ProgramSyntax(structs.ToList(), functions.ToList()) { Declarations = declarations }).TypeName;

    /// <summary>
    /// Binds positional, named, and default arguments without choosing a target ABI or storage.
    /// </summary>
    public static IReadOnlyDictionary<string, ExpressionSyntax> BindHelperArguments(
        FunctionSyntax function,
        FunctionCall call) =>
        ParameterSubstitution.BindParameters(function, call);

    /// <summary>
    /// The binding <see cref="BindHelperArguments"/> makes, or false with the diagnostic that rejects the
    /// call in <paramref name="rejection"/>. The binding rules are a "no": unknown, repeated, misplaced,
    /// missing or extra arguments, and a default the bound arguments cannot be substituted into. Only a
    /// failure of the compiler propagates.
    /// </summary>
    public static bool TryBindHelperArguments(
        FunctionSyntax function,
        FunctionCall call,
        [NotNullWhen(true)] out IReadOnlyDictionary<string, ExpressionSyntax>? bound,
        [NotNullWhen(false)] out Diagnostic? rejection)
    {
        bound = ParameterSubstitution.TryBindParameters(function, call, out rejection);
        return bound is not null;
    }

    /// <summary>
    /// Normalizes the half-open range syntax when a consumer is traversing generated code before
    /// the complete generated-program phase can run.
    /// </summary>
    public static ForSyntax NormalizeRangeFor(RangeForSyntax loop) => RangeForLowerer.Lower(loop);

    /// <summary>
    /// Whether a for loop's condition is known to hold on entry, because its initializer declares
    /// the loop variable with a constant the condition then accepts, so a target may run the body
    /// before the first test.
    /// </summary>
    public static bool ForConditionHoldsOnEntry(ForSyntax loop) => LoopEntry.ConditionHolds(loop);

    /// <summary>
    /// The finalized program as the targets reserve its storage: only the static fields the code a target compiles
    /// names, and each struct initializer of a declaration split into the declaration and the stores of its fields. It
    /// is the last language step, which the SDK frontend applies after its own passes over the finalized program, as
    /// <see cref="CaptureInPlaceOperands"/>: those passes also read code no target compiles, which may name a field the
    /// step drops, and an initializer as the author wrote it.
    /// </summary>
    public static ProgramSyntax ReserveStorage(ProgramSyntax program, IReadOnlySet<string>? pinnedStaticFields = null)
    {
        ArgumentNullException.ThrowIfNull(program);

        // Before the split, whose stores of a field's initializer would name the field.
        var reserved = StaticFieldStorage.DropUnnamed(RequireLowered(program), pinnedStaticFields);
        return SpanInheritance.FillMissing(StructDeclarationInitializerSplitter.Split(reserved));
    }

    /// <summary>
    /// Lowers the classes of the program a bind (<see cref="Bind"/>) bound, as the parser returns it; whoever parses
    /// source binds and lowers it right after parsing. The binding's errors are thrown together first. The bind and the
    /// lowering are one: a reader of the program as written, such as the SDK's plugin view, reads the same binding.
    /// </summary>
    public static ProgramSyntax LowerClasses(NameBinding binding) => StaticClassLowerer.LowerClasses(binding);

    /// <summary>
    /// Gives each type of a program whose classes are lowered the bodies of the interface members it does not write, as
    /// methods of its own, and returns the interfaces without bodies (#3023). Run it once the program's functions are its
    /// target's, before any pass that reads only the program's functions.
    /// </summary>
    public static ProgramSyntax ExpandInterfaceBodies(ProgramSyntax program, NameBinding binding) => InterfaceBodies.Expand(RequireLowered(program), binding);

    /// <summary>
    /// Whether a function is the program's entry, the one the language starts it from and holds its static fields in:
    /// <c>Main</c> with no parameters. The bind refuses a <c>Main</c> the build keeps that takes parameters (RS1016), so
    /// once receiver functions are lowered, every function named <c>Main</c> in a program a target compiles is the entry.
    /// </summary>
    public static bool IsEntry(FunctionSyntax function) => function is { Name: "Main", Parameters.Count: 0 };

    /// <summary>The error of a program that has no entry where it needs one (RS1010), which says what to declare.</summary>
    public static CompilerDiagnosticException MissingEntry() =>
        Diagnostics.Error(SourceSpan.Program, DiagnosticCodes.MissingMain, "The program has no entry; declare 'void Main()', where it starts.");

    /// <summary>
    /// Whether a generic's type arguments grow out of those of an instance of the same generic being closed around it: one
    /// of them strictly contains one of <paramref name="closing"/> (<c>Wrap&lt;T&gt;</c> around <c>T</c>), which would close
    /// without end, as the specializer refuses it (RS1304).
    /// </summary>
    public static bool GrowsFrom(IReadOnlyList<ResolvedType> arguments, IReadOnlyList<ResolvedType> closing) =>
        GenericExpansion<object, ResolvedType>.Grows(arguments, closing, type => type.Arguments);

    /// <summary>
    /// What the compiler decides for <paramref name="functions"/>, the functions a target compiles: the bodies emitted
    /// once, which the calls of their functions enter, and the choice for each body of a <c>void</c> function that the
    /// program would emit two copies or more of, shared or a copy at each call with the reason
    /// (<see cref="Language.Frontend.SharedBodies"/>, #3485). <paramref name="expanded"/> gives, by function, the reason
    /// a layer above has to keep it expanded, and <paramref name="callCycles"/> what a call of a shared body and its
    /// return cost on the target, in cycles of a 6502's frame (29,780): <see cref="PlainCallCycles"/> for a plain call.
    /// A shared body's parameters take bytes of RAM of their own, and a target keeps the bodies where it can: a target
    /// whose program does not fit asks again with the <paramref name="room"/> it has, and what does not fit stays
    /// expanded.
    /// </summary>
    public static SharedBodyPlan SharedBodies(
        ProgramFunctions functions,
        IReadOnlyDictionary<string, string> expanded,
        int callCycles = PlainCallCycles,
        SharedBodyRoom room = SharedBodyRoom.All,
        Func<FunctionSyntax, int>? externBytes = null) =>
        Language.Frontend.SharedBodies.Decide(functions, expanded, callCycles, room, externBytes);

    /// <summary>What a plain call and its return cost, in cycles of a 6502's frame: 0.04 % of a frame.</summary>
    public const int PlainCallCycles = Language.Frontend.SharedBodies.CallCycles;

    /// <summary>
    /// The function each call of a lowered program names, by its name, which static interface lowering makes one
    /// function's; a program that holds two functions of one name throws <see cref="InternalCompilerError"/>.
    /// </summary>
    public static ProgramFunctions FunctionsByName(ProgramSyntax program) => ProgramFunctions.Of(program);

    /// <summary>
    /// Throws together the errors of a bind (<see cref="Bind"/>), as <see cref="LowerClasses"/> does first: for a reader
    /// of the binding that runs before the lowering, such as the SDK's plugin view.
    /// </summary>
    public static void ThrowErrors(NameBinding binding) => Diagnostics.ThrowIfAny(binding.Errors);

    /// <summary>
    /// Binds the names of a program as the parser returns it, without lowering it: what each name refers to and what
    /// each declaration introduces, as symbols with their declarations. The author's name of a declaration the namespace
    /// coinage named is among the program's <see cref="ProgramSyntax.Declarations"/>. A program the target declares constants in
    /// later, such as <c>Viewport::Width</c>, gives them as <paramref name="targetConstants"/>, so the author's
    /// <c>Viewport.Width</c> names its constant, and the declarations of those whose values it already knows as
    /// <paramref name="targetValues"/>, each named as its constant's lowered name: the bind gives such a constant that
    /// type and value, as a constant the program declares, so a condition or an argument over it has a value. A program
    /// with errors binds too; its errors are in <see cref="NameBinding.Errors"/>, which <see cref="LowerClasses"/> throws.
    /// </summary>
    public static NameBinding Bind(
        ProgramSyntax program,
        WholeProgram? whole = null,
        IReadOnlyList<DeclarationSymbol>? targetConstants = null,
        IReadOnlyList<ConstDeclarationSyntax>? targetValues = null) =>
        StaticClassLowerer.Bind(program, whole, targetConstants, targetValues: targetValues);

    /// <summary>
    /// Audits caller-visible aggregate parameter effects across a composed set of sources.
    /// </summary>
    public static IReadOnlyList<string> AuditAggregateParameterRefs(
        IReadOnlyList<LanguageSourceProgram> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var aggregateTypes = sources
            .SelectMany(source => source.Program.Structs)
            .Select(structure => structure.Name)
            .ToHashSet(StringComparer.Ordinal);
        var aliases = SourceCallResolution.Aliases(sources.Select(source => source.Program));
        var mutations = FixedAggregateMutationClassifier.Analyze(sources.Select(source => source.Program).ToArray());
        var effects = mutations.ToLookup(
            mutation => (mutation.Function, mutation.ParameterIndex));
        var violations = new List<string>();

        foreach (var source in sources)
        {
            foreach (var function in source.Program.Functions)
            {
                if (source.IsGenerated || function.IsCompilerGenerated)
                {
                    continue;
                }

                for (var index = 0; index < function.Parameters.Count; index++)
                {
                    var parameter = function.Parameters[index];
                    if (parameter.IsReceiver || !aggregateTypes.Contains(SourceCallResolution.Normalize(parameter.Type, aliases)))
                    {
                        continue;
                    }

                    var effect = effects[(function, index)].FirstOrDefault();
                    if (!parameter.IsRef && effect is not null)
                    {
                        violations.Add($"{source.Name}: helper '{function.Name}' mutates aggregate parameter '{parameter.Name}' without 'ref' ({effect.Site}).");
                    }
                    else if (parameter.IsRef && effect is null)
                    {
                        violations.Add($"{source.Name}: helper '{function.Name}' gives aggregate parameter '{parameter.Name}' unnecessary 'ref' (no caller-visible mutation).");
                    }
                }
            }
        }

        return violations;
    }

    // A stage after the lowering of classes reads a class only as the struct and functions it lowers to: one still as
    // written is a pipeline that skipped LowerClasses.
    private static ProgramSyntax RequireLowered(ProgramSyntax program) =>
        program.Classes.Count == 0
            ? program
            : throw new InternalCompilerError($"Class '{program.Classes[0].Name}' reached a stage after the lowering of classes; lower the program's classes first.");

    private sealed class DefaultLanguageFrontend(
        Func<FunctionSyntax, IEnumerable<string>> readAtCompileTime,
        IReadOnlySet<string>? trackedStorageRoots = null) : ILanguageFrontend
    {
        public AuthoredProgramPreparation PrepareAuthoredProgram(
            ProgramSyntax program,
            NameBinding binding,
            IReadOnlyDictionary<string, string>? specializations = null)
        {
            ArgumentNullException.ThrowIfNull(program);
            ArgumentNullException.ThrowIfNull(binding);
            RequireLowered(program);

            // Before any pass indexes the types by name. A program the SDK prepares has its interface bodies expanded
            // already, right after the selection of its target's functions, so this finds none left.
            DuplicateTypeNameValidator.ValidateOrThrow(program);
            var prepared = InterfaceBodies.Expand(program, binding);

            // Before any pass judges a call's arguments by the lowered program's types: a text sink's parameter then
            // receives the sink's instance, a value of its type, after the calls that write the text.
            prepared = TextSinkLowerer.Lower(prepared, binding);
            (prepared, var pureImplementations) = StaticInterfaceLowerer.LowerOrThrow(prepared, binding, specializations ?? new Dictionary<string, string>());

            // Once every call names one function, and before any pass reads a call's value or a target: each call of a
            // ref method becomes the storage it names, and the ref methods go.
            prepared = RefReturnLowerer.LowerOrThrow(prepared, binding);

            // The union lowering copies a helper called on a case designation where it is called, so the program it
            // copies holds no recursion, as the targets' programs do not (LanguageRulesValidator). Before the contracts,
            // so a recursive pure function reports its recursion: what a function writes is read from its callees.
            LanguageRulesValidator.ThrowIfRecursive(prepared);

            // Before the type checks, so a call that does not resolve is reported as that.
            ValidateFunctionContracts(prepared, pureImplementations);

            // The lets take their types and the bool and enum checks read the same rule, on the program as written
            // once generics and interfaces are lowered and receivers bound: their errors are reported together. Before
            // the unions are lowered, so a call on a case designation is checked as the call it is, not as the body
            // the union lowering substitutes for it. The union lowering binds the type patterns, so its errors come
            // first: a pattern that names no case of its union leaves its block without the types it reads.
            // The checks judge each return as written; the lowerings, which expand helpers, read it converted to its
            // function's type.
            var typed = LetTypeInference.Resolve(prepared, binding);
            Diagnostic[] typeErrors = [.. typed.Errors, .. BoolConversionValidator.Validate(typed.Program, binding)];
            var preAlias = typed.Converted;
            prepared = AggregateSelectionLowerer.Lower(TypeAliasResolver.Resolve(preAlias, binding), binding);
            var preUnion = prepared;
            prepared = FixedUnionLowerer.LowerOrThrow(prepared, binding, out var unionLayouts);
            Diagnostics.ThrowIfAny(typeErrors);
            var trackedStorageLayouts = TrackedStorageLayoutRecorder.Record(preUnion, preAlias, binding, unionLayouts, trackedStorageRoots);

            // Before the ref locals are lowered, which checks their targets, and before anything else sees them.
            prepared = FixedAggregateRefValidator.ValidateOrThrow(prepared, binding);
            prepared = RefLocalLowerer.LowerOrThrow(prepared, binding);

            // After union lowering, on the composed program, so it sees every type the libraries declare. The
            // struct assignments come first, since an initializer assigned to a struct clears the aggregate
            // fields it omits through the zero form. Both run before value helpers are expanded, so a helper's body is
            // lowered and reported as written, once, and again after, where they meet only the copies and zero forms an
            // expansion of a struct or class value adds.
            var warnings = new List<Diagnostic>();
            var captures = 0;
            prepared = StructAssignmentLowerer.LowerOrThrow(prepared, binding, warnings, ref captures);
            prepared = StorageZeroLowerer.LowerOrThrow(prepared, binding);
            prepared = CompileTimeParameters.Mark(prepared, readAtCompileTime);
            prepared = InlineValueStatementLowerer.LowerOrThrow(prepared, binding);
            prepared = StructAssignmentLowerer.LowerOrThrow(prepared, binding, warnings, ref captures);
            prepared = StorageZeroLowerer.LowerOrThrow(prepared, binding);
            return new AuthoredProgramPreparation(SpanInheritance.FillMissing(prepared), warnings.Distinct().ToArray(), binding.Names, trackedStorageLayouts);
        }

        public TargetProgramFinalization FinalizeGeneratedProgram(ProgramSyntax program, NameBinding binding)
        {
            ArgumentNullException.ThrowIfNull(program);
            ArgumentNullException.ThrowIfNull(binding);

            var finalized = LetTypeInference.ResolveOrThrow(RequireLowered(program), binding);
            finalized = FixedAggregateRefValidator.ValidateOrThrow(finalized, binding);
            ValidateFunctionContracts(finalized, []);
            finalized = InlineValueStatementLowerer.LowerOrThrow(finalized, binding);
            // With the ref methods the preparation lowered, so each body is folded and judged as a function of its own,
            // where it is written, called or not (#3147); they go once judged.
            finalized = ConstantFolder.Fold(finalized.With(functions: [.. finalized.Functions, .. binding.RefMethods]), binding);

            // After folding, so a static field's initializer that names a constant is its value.
            finalized = StaticFieldStorage.Lower(finalized);

            // The constant operands are validated before the arms of constant ?: are selected, so an error in the arm a
            // condition does not select is reported, as in an if (false) branch. The passes below read the selected arm.
            finalized = ConstantOperandValidator.ValidateOrThrow(finalized, binding);
            finalized = finalized.With(functions: finalized.Functions.Where(function => !function.ReturnsRef).ToList());
            finalized = ConstantFolder.SelectConstantArms(finalized);

            // Every constant condition has selected its arm, so a choice of strings left in a function is decided by its
            // parameters at each call, which expands that function there, or by nothing. The marks of the parameters decided
            // at compile time are taken again here, on the program the SDK bound and the fold reduced, and are final: a
            // target's shared-body decision reads them.
            finalized = CompileTimeParameters.Expand(finalized, readAtCompileTime);

            // Once every function a call must decide is inline, and while a const array is still an element of its
            // declaration: an index a call's expansion makes constant is judged as the fold's are.
            finalized = ExpandedIndexRange.JudgeOrThrow(finalized, binding);

            // After folding, which already made a call whose value is a constant that constant, and wrote a named
            // constant index of a field path as its value.
            finalized = TrivialAccessorSubstitution.Substitute(finalized);

            // After folding, so a const array's length, elements and constant indexes are literals.
            (finalized, var constArrayTables) = ConstArrayLowerer.Lower(finalized);
            finalized = ConstantOperandValidator.ValidateOrThrow(finalized, binding);
            finalized = LanguageRulesValidator.ValidateOrThrow(finalized, binding);
            finalized = UnaryArithmeticLowerer.Lower(finalized);

            // The targets trust bool storage, so the program they receive must keep the rule too.
            BoolConversionValidator.AssertGenerated(finalized);
            LinkedNodes.Require(finalized, binding);
            return new TargetProgramFinalization(SpanInheritance.FillMissing(finalized), constArrayTables);
        }

        private static void ValidateFunctionContracts(ProgramSyntax program, IReadOnlyList<PureImplementation> pureImplementations)
        {
            Diagnostics.ThrowIfAny(FunctionContractValidator.ValidateProgram(program, pureImplementations));
        }
    }
}
