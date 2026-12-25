using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// What <see cref="SharedBodies"/> chose for a function the program would emit two copies or more of:
/// one body every call reaches (<paramref name="Shared"/>), or a copy at each call, with the
/// <paramref name="Reason"/>. A function with a receiver, a <c>ref</c> parameter or an aggregate parameter is chosen
/// for once for each <paramref name="Storage"/> its calls give those parameters, in their order: a variable, a field
/// or a constant element of one, the elements of an array chosen at run time as <c>array[]</c>, and
/// <see cref="SharedBody.ChosenAtRunTime"/> for storage that is none of them. <paramref name="Copies"/> are the copies
/// expansion emits, <paramref name="Bytes"/> the estimate of one, <paramref name="SavedBytes"/> what one body and a
/// call at each copy save, and <paramref name="CyclesAFrame"/> what those calls can add to one pass of the program's
/// outermost loop. A function that returns a value is chosen for as a <c>void</c> one is (#3819, and #3825 for one
/// computed by statements, listed under the value function's name), its result priced as one more slot.
/// </summary>
public sealed record SharedBodyChoice(string Function, IReadOnlyList<string>? Storage, bool Shared, int Copies, int Bytes, int SavedBytes, int CyclesAFrame, string? Reason)
{
    /// <summary>A size retry accepts one byte saved per two extra cycles.</summary>
    public long CompactSaving() => CompactCandidate ? SavedBytes : 0;

    internal bool CompactCandidate { get; init; }

    public const string Inline = "it is inline: written so, or a call must give one of its parameters as a constant";
    public const string StorageChosenAtRunTime = "a call gives its receiver, a ref parameter or an aggregate parameter storage that is not a variable of Main's own block, or a field or an element of one";
    public const string NoRoomForParameters = "the program's RAM has no room for the parameters and results of the shared bodies, which take fixed bytes";
    public const string NoRoomForBodies = "the target has no room for the shared bodies where it keeps them, or for their locals";
    public const string ReadsStorage = "it returns a field, a variable or a constant, which a copy reads where the call stands for less than a call";
    public const string SavesNothing = "its copies cost no more than one body and its calls";
    public const string CallsCostMore = "its calls can cost a frame more than its copies save";
}

/// <summary>
/// What a target has room for of what <see cref="SharedBodies"/> would share: a target that finds its program does
/// not fit asks again with less.
/// </summary>
public enum SharedBodyRoom
{
    /// <summary>Every body the decision shares.</summary>
    All,

    /// <summary>Try to fit a smaller cartridge with the same storage and call safety requirements.</summary>
    Compact,

    /// <summary>Keep shared bodies but prefer the second RAM region for their persistent slots.</summary>
    ExtendedParameters,

    /// <summary>The bodies without a parameter or a result in a slot: the RAM for locals has no room for the slots.</summary>
    WithoutParameters,

    /// <summary>No shared body: where the target keeps them, or the RAM for their locals, has no room for them.</summary>
    None,
}

/// <summary>
/// One body a program may emit once for a function (<see cref="SharedBodies"/>): the <see cref="Function"/> with
/// each of its storage parameters (a receiver, a <c>ref</c> parameter, an aggregate parameter) bound to the storage
/// a call gives it, so a function has one body for each storage its calls name, and a function with no such
/// parameter has one, under its own name. Storage is fixed, or the elements of an array that is (#3805): the body
/// for an array's elements reaches the one a call chooses at run time through its index. A call writes that index,
/// and the body's other parameters, to fixed slots (<see cref="Slots"/>). The body of a function that returns a value
/// hands it back in one more slot (<see cref="Result"/>, #3819), which the call reads once the body has run.
/// </summary>
public sealed class SharedBody
{
    /// <summary>What <see cref="Storage"/> holds for a storage parameter whose calls give storage a body cannot be bound to.</summary>
    public const string ChosenAtRunTime = "?";

    private readonly IReadOnlyDictionary<string, ExpressionSyntax> storage;
    private readonly IReadOnlySet<string> elements;
    private readonly Func<ExpressionSyntax, bool> callsBody;
    private readonly HashSet<string> dropped = new(StringComparer.Ordinal);

    // The parameter that receives the value of a function lowered from a value function computed by statements
    // (InlineValueStatementLowerer.ResultForm); null for any other function.
    private readonly ParameterSyntax? resultParameter;

    // storage holds, by storage parameter, the argument of the call that first named the body: an element chosen at
    // run time there is one in every call that names it, which binds the parameter to the array's elements.
    // callsBody says whether an expression holds a call of a function with a body, and returnsValue whether the
    // function returns a value a slot holds: a scalar or an enum, as one returned expression. A result form is void,
    // and its result parameter gives the slot.
    internal SharedBody(
        string name,
        FunctionSyntax function,
        IReadOnlyDictionary<string, ExpressionSyntax> storage,
        IReadOnlyList<string> paths,
        bool returnsValue,
        Func<ExpressionSyntax, bool> callsBody)
    {
        Name = name;
        Function = function;
        resultParameter = InlineValueStatementLowerer.ResultParameter(function);
        Result = returnsValue || resultParameter is not null ? ($"$result${name}", resultParameter?.Type ?? function.Type) : null;
        this.callsBody = callsBody;
        this.storage = storage;
        elements = storage.Where(given => ElementAtRunTime(given.Value) is not null).Select(given => given.Key).ToHashSet(StringComparer.Ordinal);
        Storage = paths;
    }

    // Whether every storage parameter is bound to storage: only then is the body one a target can emit once.
    internal bool IsFixed => !Storage.Contains(ChosenAtRunTime);

    /// <summary>The name of the body among the program's functions and bodies: the function's, then the storage it is bound to.</summary>
    public string Name { get; }

    public FunctionSyntax Function { get; }

    /// <summary>
    /// The storage each storage parameter is bound to, as the calls write it, in the parameters' order, the elements
    /// of an array as <c>array[]</c>.
    /// </summary>
    public IReadOnlyList<string> Storage { get; }

    /// <summary>
    /// The variables a call writes before it enters the body, in the parameters' order, each with its type: a value
    /// parameter's, and the index of the element a call gives a parameter bound to an array's elements. A target
    /// keeps each at one address no other variable shares. No identifier holds <c>$</c>, so no variable of the
    /// program and no other body and parameter give a slot's name (<see cref="SlotName"/>).
    /// </summary>
    public IEnumerable<(string Name, string Type)> Slots =>
        Function.Parameters.Where(HasSlot).Select(parameter => (SlotName(Name, parameter.Name), SlotType(parameter)));

    /// <summary>
    /// The slot the body of a function that returns a value leaves it in, with the function's type, which a call
    /// reads once the body has run: a variable no other shares and no identifier names, as each of the
    /// <see cref="Slots"/> is. The result form of a value function computed by statements (#3825) leaves it there
    /// too: the slot stands where its result parameter is. Null for any other <c>void</c> function.
    /// </summary>
    public (string Name, string Type)? Result { get; }

    /// <summary>Every variable the body shares with its calls: the <see cref="Slots"/>, then the <see cref="Result"/>.</summary>
    public IEnumerable<(string Name, string Type)> Variables => Result is { } result ? Slots.Append(result) : Slots;

    /// <summary>
    /// What a call writes to each of the <see cref="Slots"/>, in source evaluation order (written arguments in call
    /// order, then omitted defaults in parameter order, with omitted defaults reading already-populated parameter
    /// slots rather than re-evaluating earlier arguments): the argument of a value parameter, and the index of the
    /// element the call gives a parameter bound to an array's elements, evaluated once, at the call.
    /// A call of a function that returns a value stands inside an expression, so an argument can hold a call that
    /// reaches the same body, which would write the slots this call already wrote: a slot is <c>Kept</c> when an
    /// argument after it holds a call of a function with a body, and the call then saves it once written and
    /// restores it after the last argument.
    /// </summary>
    public IEnumerable<(string Slot, string Type, ExpressionSyntax Value, bool Kept)> Arguments(FunctionCall call)
    {
        var ordered = OrderedArguments(call);
        return ordered.Select((argument, at) => (
            argument.Slot,
            argument.Type,
            argument.Value,
            Function.Type != "void" && ordered.Skip(at + 1).Any(later => callsBody(later.Value))));
    }

    // Supplied expressions belong to the caller. Only a default sees this invocation's earlier arguments.
    public IReadOnlyList<(string Slot, string Type, ExpressionSyntax Value, bool IsDefault)> OrderedArguments(FunctionCall call)
    {
        var parameters = Function.Parameters.ToList();
        var supplied = ParameterSubstitution.BindSuppliedArguments(Function, call);
        var slotSubs = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            slotSubs[parameter.Name] = Argument(parameter) is RefArgumentSyntax byRef ? byRef.Target : Argument(parameter);
        }

        var ordered = new List<(string Slot, string Type, ExpressionSyntax Value, bool IsDefault)>();
        foreach (var (slot, _, _) in ArgumentBinding.Slots(parameters.Select(p => p.Name).ToArray(), call.Parameters.ToList()).OrderBy(b => b.Position))
        {
            var parameter = parameters[slot];
            if (!HasSlot(parameter))
            {
                continue;
            }

            var value = elements.Contains(parameter.Name)
                ? ElementAtRunTime(supplied[parameter.Name])!.Value.Element.Index
                : supplied[parameter.Name];
            ordered.Add((SlotName(Name, parameter.Name), SlotType(parameter), value, false));
        }

        for (var slot = 0; slot < parameters.Count; slot++)
        {
            var parameter = parameters[slot];
            if (supplied.ContainsKey(parameter.Name) || !HasSlot(parameter))
            {
                continue;
            }

            var defaultValue = ParameterSubstitution.SubstituteDefault(parameter, slot, parameters, call, slotSubs, spell: null, ConstantNames.None);
            ordered.Add((SlotName(Name, parameter.Name), SlotType(parameter), defaultValue, true));
        }

        return ordered;
    }

    public bool CallsBody(ExpressionSyntax value) => callsBody(value);

    public static bool ReadsAnySlot(ExpressionSyntax value, IReadOnlySet<string> slots) =>
        slots.Count > 0 && ReadCount.RootsIn(value).Overlaps(slots);

    /// <summary>
    /// What a call of a result form runs once the body has returned: the store of the <see cref="Result"/> in the
    /// local the call gives its result parameter, which a copy's returns write directly. Null for any other function.
    /// </summary>
    public ExpressionStatementSyntax? Returned(FunctionCall call) =>
        resultParameter is null || Result is not { } result
            ? null
            : ParameterSubstitution.BindSuppliedArguments(Function, call)[resultParameter.Name] is RefArgumentSyntax { Target: IdentifierSyntax destination }
                ? new ExpressionStatementSyntax(new AssignmentSyntax(new IdentifierLValue(destination.Identifier), new IdentifierSyntax(result.Name)).From(call)).From(call)
                : throw new InternalCompilerError($"A call of '{Function.Name}' gives its result a place that is no local.");

    /// <summary>The slot of the parameter named <paramref name="parameter"/> of the body named <paramref name="body"/>.</summary>
    public static string SlotName(string body, string parameter) => $"$parameter${body}${parameter}";

    /// <summary>
    /// The body's code: the function expanded as at a call that gives each storage parameter its storage and each
    /// other parameter its slot, so it is the code of a copy at such a call. That of a function that returns a value
    /// is the statement that stores the returned expression, substituted as a copy's is, in the <see cref="Result"/>,
    /// and that of a result form its statements, whose returns store the result parameter, which is that slot.
    /// </summary>
    public BlockSyntax Expand(Func<string, string>? spell = null) =>
        ParameterSubstitution.RequireStringsDecided(Result is { } result && resultParameter is null
            ? new BlockSyntax([new ExpressionStatementSyntax(new AssignmentSyntax(
                new IdentifierLValue(result.Name),
                CallExpansion.CopyValue(Function, AtSlots)))])
            : Substitute(spell));

    // The call a body's code is that of a copy at: each storage parameter given its storage, each other its slot.
    private FunctionCall AtSlots => new(Function.Name, Function.Parameters.Select(Argument).ToList());

    // The function expanded, as the decision walks it: the code of a copy at a call that gives each value parameter
    // its slot and, for an array's elements, the element at the index its slot holds, which the copy captures as it
    // does any index read at run time. A storage parameter bound to no storage gets a name of the compiler's, as a
    // value parameter does, which is no variable of Main's. A function that returns a value is walked as its
    // statements too, the return among them: the estimate of a copy is the one the decision had before it chose for
    // such a function (#3819), so the choices for the functions that call it are the ones it made then.
    internal BlockSyntax Substitute(Func<string, string>? spell = null) => CallExpansion.CopyStatement(Function, AtSlots, spell);

    // The call a copy of the body is read at, for the decision to read a body that stays expanded as its copies are
    // written: each storage parameter as the call writes it, and each constant the call gives a value parameter (a
    // literal, a cast of one, an expression of them) in the parameter's place, where the code of the one body has
    // its slot. A constant that reaches an index or a condition is then the constant element, or the arm, the
    // targets emit in that copy. The storage is read as this call writes it because the expansion captures an index
    // by how it is spelled (ParameterSubstitution.NeedsIndexCapture: any index but a literal), so two calls on one
    // element can give the calls inside their copies different storage. What the call computes at run time stays
    // behind the slot, an element's index too: the copy evaluates it where the parameter is used, and the call is
    // counted where it is written.
    internal FunctionCall CopyAt(FunctionCall call)
    {
        // A call the function's parameters do not take gives the decision no argument, as where it binds the call's
        // storage: it is read as the one body is.
        var supplied = ParameterSubstitution.TryBindSuppliedArguments(Function, call, out _);
        var values = supplied is null ? null : ParameterSubstitution.TryBindParameters(Function, call, out _);
        return new FunctionCall(Function.Name, Function.Parameters.Select(parameter =>
            values is null ? Argument(parameter)
            : storage.ContainsKey(parameter.Name) && !elements.Contains(parameter.Name) ? supplied![parameter.Name]
            : !storage.ContainsKey(parameter.Name) && !parameter.IsRef && IsConstant(values[parameter.Name]) ? values[parameter.Name]
            : Argument(parameter)).ToList());
    }

    /// <summary>Whether <paramref name="call"/> supplies a constant value for any value parameter of this body.</summary>
    internal bool HasConstantValueArgument(FunctionCall call)
    {
        var supplied = ParameterSubstitution.TryBindSuppliedArguments(Function, call, out _);
        var values = supplied is null ? null : ParameterSubstitution.TryBindParameters(Function, call, out _);
        return values is not null && Function.Parameters.Any(parameter =>
            !storage.ContainsKey(parameter.Name) && !parameter.IsRef && IsConstant(values[parameter.Name]));
    }

    /// <summary>Whether <paramref name="call"/> supplies a constant value for <paramref name="parameter"/>.</summary>
    internal bool HasConstantArgument(FunctionCall call, ParameterSyntax parameter)
    {
        var supplied = ParameterSubstitution.TryBindSuppliedArguments(Function, call, out _);
        var values = supplied is null ? null : ParameterSubstitution.TryBindParameters(Function, call, out _);
        return values is not null && IsConstant(values[parameter.Name]);
    }

    /// <summary>
    /// Drops value parameters that never appear in the function's body or defaults and receive only compile-time
    /// constants at every call site, avoiding dead parameter slots and dead stores.
    /// </summary>
    internal void DropUnused(IEnumerable<string> names) => dropped.UnionWith(names);

    /// <summary>Whether an expression has a value when the program is compiled, as an index that names one element has.</summary>
    internal static bool IsConstant(ExpressionSyntax expression) => ConstantEvaluator.TryEvaluate(expression, ConstantNames.None, out _);

    // The element of an array a storage argument chooses at run time, itself or through its fields, with those
    // fields, as an expansion reads a selected element. A constant element is a variable at its own address, and no
    // element here.
    internal static (IndexExpressionSyntax Element, IReadOnlyList<MemberAccessSyntax> Members)? ElementAtRunTime(ExpressionSyntax argument) =>
        ParameterSubstitution.TrySplitSelectedElement(argument is RefArgumentSyntax byRef ? byRef.Target : argument, out var element, out var members)
        && !IsConstant(element.Index)
            ? (element, members)
            : null;

    // The result parameter has the result's slot, which the body writes and no call does.
    internal bool HasSlot(ParameterSyntax parameter) =>
        parameter != resultParameter
        && !dropped.Contains(parameter.Name)
        && (!storage.ContainsKey(parameter.Name) || elements.Contains(parameter.Name));

    private string SlotType(ParameterSyntax parameter) =>
        elements.Contains(parameter.Name) ? ParameterSubstitution.ElementIndexType : parameter.Type;

    private ExpressionSyntax Argument(ParameterSyntax parameter)
    {
        if (parameter == resultParameter)
        {
            return new RefArgumentSyntax(new IdentifierSyntax(Result!.Value.Name));
        }

        var slot = new IdentifierSyntax(SlotName(Name, parameter.Name));
        if (!storage.TryGetValue(parameter.Name, out var given))
        {
            return parameter.IsRef ? new RefArgumentSyntax(slot) : slot;
        }

        if (!elements.Contains(parameter.Name))
        {
            return given;
        }

        var (element, members) = ElementAtRunTime(given)!.Value;
        var selected = ParameterSubstitution.WithMembers(element.WithIndex(slot), members);
        return given is RefArgumentSyntax ? new RefArgumentSyntax(selected) : selected;
    }
}

/// <summary>
/// What <see cref="SharedBodies"/> decided for a program: the <see cref="Bodies"/> a target emits once, the body a
/// call enters instead of a copy (<see cref="Of"/>), and the <see cref="Choices"/> for the build report.
/// </summary>
public sealed class SharedBodyPlan
{
    private readonly Func<FunctionSyntax, FunctionCall, SharedBody> bound;
    private readonly Dictionary<string, SharedBody> shared;

    internal SharedBodyPlan(IReadOnlyList<SharedBodyChoice> choices, IEnumerable<SharedBody> shared, Func<FunctionSyntax, FunctionCall, SharedBody> bound)
    {
        Choices = choices;
        Bodies = shared.ToList();
        this.shared = Bodies.ToDictionary(body => body.Name, StringComparer.Ordinal);
        this.bound = bound;
    }

    /// <summary>A program that shares no body.</summary>
    public static SharedBodyPlan None { get; } = new([], [], (_, _) => throw new InternalCompilerError("A program that shares no body binds no call."));

    public IReadOnlyList<SharedBodyChoice> Choices { get; }

    public bool PreferExtendedParameters { get; init; }

    /// <summary>
    /// The bodies emitted once, each after every body that calls it, so that a target that emits them in this order
    /// has seen every call of a body before it places the body's locals above those of its callers.
    /// </summary>
    public IReadOnlyList<SharedBody> Bodies { get; }

    /// <summary>
    /// The shared body a call of <paramref name="function"/> enters, or null for a call expanded where it is: one
    /// whose function is not shared for the storage the call gives it. A call is asked as its expansion writes it,
    /// with the storage arguments of the function it is in already in place, which is how the decision read it.
    /// </summary>
    public SharedBody? Of(FunctionSyntax function, FunctionCall call) =>
        shared.Count > 0 ? shared.GetValueOrDefault(bound(function, call).Name) : null;
}

/// <summary>
/// Decides, once for every target, which functions are emitted once and called instead of expanded at each call
/// (#3485), from the functions a target compiles and before it emits anything: a <c>void</c> function, and one that
/// returns a scalar or an enum as one returned expression (#3819), which is every value function a target compiles
/// but one that returns an aggregate: the frontend calls one computed by statements through its result form, a
/// <c>void</c> function whose result parameter each return stores (#3825), and expands one that returns an aggregate.
/// The body of either leaves its value in one more slot, the result's, which each call reads and the decision prices
/// as a parameter's bytes at a call and twice their cycles: the body stores it and the call loads it. A function shares
/// a body when it is not <c>inline</c>, no layer above gives a reason against it, its copies cost more bytes than
/// one body and a call at each, and those bytes pay for the cycles its calls can add to a frame. Its scalar
/// parameters, the index of each element a call chooses at run time and the value it returns go to fixed slots,
/// which are bytes of RAM no other variable shares: a target whose RAM has no room for them, or that has no room for
/// the bodies where it keeps them, asks again with the <see cref="SharedBodyRoom"/> it has, and what does not fit
/// stays expanded.
/// <para>
/// A receiver, a <c>ref</c> parameter and an aggregate parameter name the caller's storage, which an expansion
/// writes in their place. A function with one has a body for each storage its calls give it (#1479), as a reference
/// compiler clones a function for a constant argument: the calls that give every such parameter fixed storage, a
/// path of fields and constant elements from a variable that lives for the whole program at one address, enter the
/// body compiled for that storage, which is the code of a copy at such a call. Those variables are the ones Main
/// declares in its own block (static fields are placed there) and no block inside Main declares again; an expansion
/// renames every local of a function and captures an index read at run time, so nothing else is spelled like one.
/// </para>
/// <para>
/// An element of an array at such a path that a call chooses at run time, a pool's slot, is storage too (#3805): the
/// calls that give one, or a field of one, enter the body compiled for the array's elements, the generic function
/// beside the clones, with the element's index in a slot, a byte each call writes and the decision prices as a
/// parameter's. That body is the code of a copy at a call whose index is the slot, so it reaches the element as a
/// copy at a run-time index does and costs what that copy costs; a constant element keeps the body compiled for it,
/// which reaches it at its address. A call that gives any other storage, such as a local of the function that calls,
/// is a copy.
/// </para>
/// <para>
/// The sizes are estimates, as a reference compiler's inline cost is: <see cref="NodeBytes"/> for each expression
/// and statement of the body, the functions it calls expanded in it, and the cost of a call the target gives, as
/// cycles of a 6502's frame: <see cref="CallCycles"/> for a plain call and its return, 0.04 % of a frame, and more
/// where a call goes through a helper. Heat is static: a
/// call outside every loop costs a frame nothing, one in the outermost loop, where a game's frames run, costs each
/// frame once, and each loop nested in it multiplies that by its passes, along the chain of calls, every branch
/// taken: a <c>for</c> loop that counts with constants and whose body does not write its variable
/// (<see cref="CountedLoop"/>) by the passes it counts, any other loop by <see cref="LoopPasses"/>.
/// The price of sharing counts only the fraction of this work that fits in a frame.
/// The decision reads the code the targets emit: a shared body once, its storage in place and
/// its parameters in their slots, and a body that stays expanded once for each of its copies, with the constants
/// that copy's call gives in place, as a reference compiler propagates constants into an inlined copy before it
/// decides on the calls inside it. A call is therefore seen with the storage it gives where it is emitted: a
/// parameter used as an index is a constant element in the copy at a call that gives a constant, and an element
/// chosen at run time in a shared body. Functions are decided callers first, so one called from a shared body
/// counts that body's one copy.
/// </para>
/// </summary>
internal static class SharedBodies
{
    /// <summary>The bytes one expression or statement is estimated to emit.</summary>
    public const int NodeBytes = 3;

    /// <summary>The bytes of a call and its return, and of storing one parameter byte in its slot.</summary>
    public const int CallBytes = 4, ParameterByteBytes = 4;

    /// <summary>The cycles of a plain call and its return, and of storing one parameter byte, on a 6502.</summary>
    public const int CallCycles = 12, ParameterByteCycles = 4;

    /// <summary>
    /// Extra bytes and per-call cycles of an array access with a run-time index, or a shift by a run-time count,
    /// compared to a constant address or constant shift that call-site expansion folds (#3486).
    /// </summary>
    public const int RuntimeIndexBytes = 12, RuntimeIndexCycles = 12;

    /// <summary>Extra bytes and per-call cycles of a shift by a run-time count compared to a constant shift.</summary>
    public const int RuntimeShiftBytes = 15, RuntimeShiftCycles = 24;

    /// <summary>The passes a loop nested in the outermost one is taken to make when it does not count them with constants.</summary>
    public const int LoopPasses = 8;

    /// <summary>The bytes a shared body must save for each cycle its calls can add to a frame.</summary>
    public const int BytesACycle = 2;

    // Like CallCycles, the frame and the estimated cost of executing
    // one expression or statement are in 6502 cycles.
    private const int FrameCycles = 29_780, NodeCycles = 4;

    /// <summary>
    /// The decision for <paramref name="functions"/>, with the choice for each body of a function the decision
    /// chooses for that the program would emit two copies or more of. <paramref name="expanded"/> gives, by function, the reason a layer
    /// above has to keep it expanded, <paramref name="callCycles"/> what a call of a shared body and its return cost on
    /// the target, in cycles of a 6502's frame, <paramref name="room"/> what the target has room for, and
    /// <paramref name="externBytes"/> the bytes a target emits inline for an <c>extern</c> call beyond a plain call.
    /// </summary>
    public static SharedBodyPlan Decide(
        ProgramFunctions functions,
        IReadOnlyDictionary<string, string> expanded,
        int callCycles,
        SharedBodyRoom room,
        Func<FunctionSyntax, int>? externBytes = null, int minimumSaving = 0)
    {
        var entry = functions.Values.Single(LanguageFrontend.IsEntry);
        var program = new Program(functions, FixedRoots(entry), externBytes ?? (_ => 0));
        var choices = new List<SharedBodyChoice>();
        var shared = new List<SharedBody>();
        program.Emit(program.Sites(entry.Block), coldEntries: 1, entriesAFrame: 0);

        // Every call of a function is in code of a function before it in this order, so each of its bodies has all
        // its calls when it is chosen for, and a shared body comes after every body that calls it.
        foreach (var function in program.CallersFirst(entry).Skip(1))
        {
            var mentioned = ReadCount.RootsIn(function.Block);
            foreach (var parameter in function.Parameters)
            {
                if (parameter.DefaultValue.HasValue)
                {
                    mentioned.UnionWith(ReadCount.RootsIn(parameter.DefaultValue.Value));
                }
            }

            foreach (var body in program.BodiesOf(function))
            {
                body.Bound.DropUnused(function.Parameters
                    .Where(parameter => !parameter.IsRef
                        && !mentioned.Contains(parameter.Name)
                        && body.Bound.HasSlot(parameter)
                        && body.Calls.All(copy => body.Bound.HasConstantArgument(copy.Call, parameter)))
                    .Select(parameter => parameter.Name));
                body.SharedCost = program.Measure(body.Bound);
                var isShared = false;
                if ((function.Type == "void" || body.Bound.Result is not null) && body.Copies >= 2)
                {
                    var copyCosts = body.Calls.Select(copy => program.MeasureCopy(body.Bound, copy.Call)).ToList();
                    var choice = Choose(body, copyCosts, expanded, callCycles, room, minimumSaving);
                    choices.Add(choice);
                    isShared = choice.Shared;
                }

                if (isShared)
                {
                    shared.Add(body.Bound);
                    program.Emit(program.Sites(body.Bound.Substitute()), body.ColdEntries, body.EntriesAFrame);
                    continue;
                }

                // Each copy is read as it is written, with the constants its call gives: the code the targets emit
                // for it, which decides the storage the calls inside it give.
                foreach (var copy in body.Calls)
                {
                    program.Emit(program.SitesAt(body.Bound, copy.Call), copy.ColdEntries, copy.EntriesAFrame);
                }
            }
        }

        return new SharedBodyPlan(
            choices
                .OrderBy(choice => choice.Function, StringComparer.Ordinal)
                .ThenBy(choice => string.Join(",", choice.Storage ?? []), StringComparer.Ordinal)
                .ToList(),
            shared,
            program.Bound) { PreferExtendedParameters = room is SharedBodyRoom.ExtendedParameters or SharedBodyRoom.Compact };
    }

    // The variables that live for the whole program at one address under one name: those Main declares in its own
    // block and nowhere else, so that the name is that variable wherever Main writes it.
    private static HashSet<string> FixedRoots(FunctionSyntax entry)
    {
        var own = entry.Block.Statements.OfType<DeclarationSyntax>().ToList();
        var declaredAgain = DeclaredNames.In(entry.Block.Statements.Except(own)).All;
        return own
            .GroupBy(declaration => declaration.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1 && !declaredAgain.Contains(group.Key))
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static SharedBodyChoice Choose(
        Body body,
        IReadOnlyList<Cost> copyCosts,
        IReadOnlyDictionary<string, string> expanded,
        int callCycles,
        SharedBodyRoom room, int minimumSaving)
    {
        var function = body.Function;
        var parameterBytes = body.Bound.Slots.Sum(slot => ConstantFolder.ScalarSizes.GetValueOrDefault(slot.Type, 1));
        var resultBytes = body.Bound.Result is { } result ? ConstantFolder.ScalarSizes.GetValueOrDefault(result.Type, 1) : 0;
        var copiesBytes = copyCosts.Sum(cost => cost.Bytes);
        var saved = copiesBytes - body.Bytes - (body.Copies * (CallBytes + (ParameterByteBytes * (parameterBytes + resultBytes)))) - 1;
        var baseCallCycles = callCycles + (ParameterByteCycles * (parameterBytes + (2 * resultBytes)));
        double cycles = 0, work = 0;
        foreach (var (call, copy) in body.Calls.Zip(copyCosts))
        {
            cycles += call.EntriesAFrame * (baseCallCycles + Math.Max(0, body.SharedCost.RuntimeOpCycles - copy.RuntimeOpCycles));
            work += call.EntriesAFrame * (copy.BodyCycles + body.SharedCost.BodyCycles) / 2;
        }

        // Nested loops can predict more work than a frame holds. Price
        // only the fraction that fits. Use the midpoint between the folded
        // and general bodies so neither layout alone decides the budget.
        if (work + cycles > FrameCycles)
        {
            cycles *= FrameCycles / (work + cycles);
        }

        var reason =
            function.IsInline ? SharedBodyChoice.Inline
            : !body.Bound.IsFixed ? SharedBodyChoice.StorageChosenAtRunTime
            : expanded.TryGetValue(function.Name, out var given) ? given
            : room == SharedBodyRoom.None ? SharedBodyChoice.NoRoomForBodies
            : IsRead(InlineValueStatementContract.SingleReturnExpression(function)) ? SharedBodyChoice.ReadsStorage
            : parameterBytes + resultBytes > 0 && room == SharedBodyRoom.WithoutParameters ? SharedBodyChoice.NoRoomForParameters
            : saved <= 0 ? SharedBodyChoice.SavesNothing
            : null;
        bool compactCandidate = false;
        if (reason is null && saved < BytesACycle * cycles)
        {
            compactCandidate = saved * 2 >= cycles;
            if (room != SharedBodyRoom.Compact || !compactCandidate || saved < minimumSaving)
            {
                reason = SharedBodyChoice.CallsCostMore;
            }
        }
        return new SharedBodyChoice(
            function.Name,
            body.Bound.Storage.Count > 0 ? body.Bound.Storage : null,
            reason is null,
            Count(body.Copies),
            Count(body.Bytes),
            Count(saved),
            Count(cycles),
            reason) { CompactCandidate = compactCandidate };
    }

    // Whether a returned expression only reads storage or a constant (`bool IsActive() => on;`): a copy is the read
    // itself, an element chosen at run time included, which no call undercuts whatever the estimate of its nodes
    // says. The frontend has already written the word accessors of this shape in place of their calls
    // (TrivialAccessorSubstitution); the byte and bool ones reach the decision.
    private static bool IsRead(ExpressionSyntax? returned) => returned switch
    {
        ConstantSyntax or IdentifierSyntax => true,
        CastSyntax cast => IsRead(cast.Expression),
        MemberAccessSyntax member => IsRead(member.Target),
        IndexExpressionSyntax element => IsRead(element.Base) && IsRead(element.Index),
        _ => false,
    };

    // The passes of loops nested one in another.
    private static double Passes(IEnumerable<double> loops) => loops.Aggregate(1.0, (product, passes) => product * passes);

    // A count as the report gives it; one past an int is a program no target can emit.
    private static int Count(double value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    // Static bytes, extra cycles for run-time indexing and shifting, and work per entry including those cycles.
    private readonly record struct Cost(double Bytes, double RuntimeOpCycles, double BodyCycles = 0);

    // The functions of a program, the bodies its calls bind and those the entry reaches.
    private sealed class Program(ProgramFunctions functions, IReadOnlySet<string> fixedRoots, Func<FunctionSyntax, int> externBytes)
    {
        private static readonly IReadOnlyDictionary<string, ExpressionSyntax> EmptyStorage = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        private readonly Dictionary<string, SharedBody> bound = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Body> bodies = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Body>> bodiesOf = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Cost> costs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ParameterSyntax[]> storageParametersByFunction = new(StringComparer.Ordinal);

        // A parameter an expansion replaces by the caller's storage, whatever the body does with it.
        // A result parameter names the local a call stores its value in, which a shared body hands back in a slot.
        private bool IsStorage(ParameterSyntax parameter) =>
            parameter.ResultOf is null
            && (parameter.IsReceiver || parameter.IsRef || parameter.ArrayLength.HasValue || !functions.Effects.IsScalar(parameter.Type));

        private ParameterSyntax[] StorageParametersOf(FunctionSyntax function)
        {
            if (storageParametersByFunction.TryGetValue(function.Name, out var cached))
            {
                return cached;
            }

            List<ParameterSyntax>? found = null;
            foreach (var parameter in function.Parameters)
            {
                if (IsStorage(parameter))
                {
                    (found ??= []).Add(parameter);
                }
            }

            return storageParametersByFunction[function.Name] = found is null ? [] : [.. found];
        }

        // The body a call of the function reaches: the function bound to the storage the call gives each storage
        // parameter where a body can be bound to it, and to none where not. The call is one of expanded code, whose
        // locals are renamed, or of Main, so a fixed root it names is that variable.
        public SharedBody Bound(FunctionSyntax function, FunctionCall call)
        {
            var storageParameters = StorageParametersOf(function);
            if (storageParameters.Length == 0)
            {
                return Named(function.Name, function, EmptyStorage, []);
            }

            var arguments = ParameterSubstitution.TryBindSuppliedArguments(function, call, out _);
            var storage = new Dictionary<string, ExpressionSyntax>(storageParameters.Length, StringComparer.Ordinal);
            var paths = new List<string>(storageParameters.Length);
            foreach (var parameter in storageParameters)
            {
                if (arguments is not null && arguments.TryGetValue(parameter.Name, out var argument) && StoragePath(argument) is { } path)
                {
                    storage[parameter.Name] = argument;
                    paths.Add(path);
                }
                else
                {
                    paths.Add(SharedBody.ChosenAtRunTime);
                }
            }

            return Named($"{function.Name}@{string.Join(",", paths)}", function, storage, paths);
        }

        private SharedBody Named(string name, FunctionSyntax function, IReadOnlyDictionary<string, ExpressionSyntax> storage, IReadOnlyList<string> paths) =>
            bound.TryGetValue(name, out var known) ? known : bound[name] = new SharedBody(name, function, storage, paths, ReturnsValue(function), CallsBody);

        // Whether a slot holds what the function returns: a scalar or an enum, as one returned expression.
        private bool ReturnsValue(FunctionSyntax function) =>
            function.Type != "void"
            && functions.Effects.IsScalar(function.Type)
            && InlineValueStatementContract.SingleReturnExpression(function) is not null;

        private bool CallsBody(ExpressionSyntax expression)
        {
            var walk = new CompiledCodeWalker(pruneConstantArms: false);
            walk.Visit(expression);
            return walk.Calls.Any(call => functions.TryGetValue(call.Name, out var callee) && !callee.IsExtern);
        }

        // The storage an argument names, as a body is bound to it: a fixed root, then fields and at most one element,
        // which the grammar allows a path: a constant one, storage of its own (array[2]), or one chosen at run time,
        // which names the array's elements (array[]).
        private string? StoragePath(ExpressionSyntax argument) => argument switch
        {
            RefArgumentSyntax byRef => StoragePath(byRef.Target),
            IdentifierSyntax root => fixedRoots.Contains(root.Identifier) ? root.Identifier : null,
            MemberAccessSyntax member => StoragePath(member.Target) is { } target ? $"{target}.{member.Member}" : null,
            IndexExpressionSyntax element when !ParameterSubstitution.TrySplitSelectedElement(element.Base, out _, out _) && StoragePath(element.Base) is { } array =>
                ConstantEvaluator.TryEvaluate(element.Index, ConstantNames.None, out var index) ? string.Create(CultureInfo.InvariantCulture, $"{array}[{index}]") : $"{array}[]",
            _ => null,
        };

        // The functions the entry reaches, each before every function it calls: the entry first. The frontend refuses
        // recursion before a target compiles. A copy holds no call its function's text does not: an expansion puts
        // constants and storage paths in a body, never a call.
        public IReadOnlyList<FunctionSyntax> CallersFirst(FunctionSyntax entry)
        {
            var calleesFirst = new List<FunctionSyntax>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Visit(FunctionSyntax function)
            {
                if (!seen.Add(function.Name))
                {
                    return;
                }

                foreach (var (call, _) in Sites(function.Block))
                {
                    if (functions.TryGetValue(call.Name, out var callee) && !callee.IsExtern)
                    {
                        Visit(callee);
                    }
                }

                calleesFirst.Add(function);
            }

            Visit(entry);
            calleesFirst.Reverse();
            return calleesFirst;
        }

        // The bodies of a function the emitted code calls, in the order its calls named them.
        public IReadOnlyList<Body> BodiesOf(FunctionSyntax function) => bodiesOf.GetValueOrDefault(function.Name) ?? [];

        // The calls of emitted code, each with the loops around it.
        public IReadOnlyList<(FunctionCall Call, IReadOnlyList<double> Loops)> Sites(BlockSyntax code)
        {
            var walk = new BodyWalk();
            walk.Visit(code);
            return walk.Sites;
        }

        // The calls of the copy of a body at a call.
        public IReadOnlyList<(FunctionCall Call, IReadOnlyList<double> Loops)> SitesAt(SharedBody body, FunctionCall call) =>
            Sites(CallExpansion.ExpandStatement(body.Function, body.CopyAt(call), functions, spell: null));

        // Code emitted once that is entered as its entries say: each call in it is one more copy of the body it
        // gives storage to, entered as often as the code, or as the loops around the call multiply that.
        public void Emit(IReadOnlyList<(FunctionCall Call, IReadOnlyList<double> Loops)> sites, double coldEntries, double entriesAFrame)
        {
            foreach (var (call, loops) in sites)
            {
                if (!functions.TryGetValue(call.Name, out var callee) || callee.IsExtern)
                {
                    continue;
                }

                var binding = Bound(callee, call);
                if (!bodies.TryGetValue(binding.Name, out var body))
                {
                    body = bodies[binding.Name] = new Body(binding);
                    (bodiesOf.TryGetValue(callee.Name, out var ofFunction) ? ofFunction : bodiesOf[callee.Name] = []).Add(body);
                }

                // Code entered outside every loop runs its outermost loop once a frame: the frame loop.
                body.Calls.Add(loops.Count == 0
                    ? (call, coldEntries, entriesAFrame)
                    : (call, 0, (coldEntries * Passes(loops.Skip(1))) + (entriesAFrame * Passes(loops))));
            }
        }

        // The estimate of one shared body, with its parameters in slots and the functions it calls expanded in it.
        public Cost Measure(SharedBody binding)
        {
            if (costs.TryGetValue(binding.Name, out var known))
            {
                return known.Bytes >= 0
                    ? known
                    : throw new InternalCompilerError($"Function '{binding.Function.Name}' reaches itself, which the frontend refuses before a target compiles.");
            }

            costs[binding.Name] = new Cost(-1, 0);
            return costs[binding.Name] = WalkCost(binding.Substitute());
        }

        // The estimate of one expanded copy at a call: identical to the shared body when the call gives no constant
        // value argument, and otherwise evaluated with those constants in place so constant branches, indexes and
        // shifts fold as targets emit them.
        public Cost MeasureCopy(SharedBody binding, FunctionCall call)
        {
            if (!binding.HasConstantValueArgument(call))
            {
                return Measure(binding);
            }

            var copyCall = binding.CopyAt(call);
            ISyntax code = InlineValueStatementContract.SingleReturnExpression(binding.Function) is not null
                ? CallExpansion.ExpandValue(binding.Function, copyCall, functions)
                : CallExpansion.ExpandStatement(binding.Function, copyCall, functions, spell: null);
            return WalkCost(code);
        }

        private Cost WalkCost(ISyntax code)
        {
            double calleeBytes = 0;
            var walk = new BodyWalk(call =>
            {
                if (!functions.TryGetValue(call.Name, out var callee))
                {
                    return 0;
                }

                if (callee.IsExtern)
                {
                    calleeBytes += externBytes(callee);
                    return 0;
                }

                var cost = MeasureCopy(Bound(callee, call), call);
                calleeBytes += cost.Bytes;
                return cost.RuntimeOpCycles;
            });
            walk.Visit(code);
            double totalBytes = (walk.Nodes * NodeBytes) + (walk.RuntimeIndexes * RuntimeIndexBytes) + (walk.RuntimeShifts * RuntimeShiftBytes) + calleeBytes;
            return new Cost(totalBytes, walk.RuntimeOpCycles, walk.ExecutedNodes * NodeCycles + walk.RuntimeOpCycles);
        }
    }

    // A function the emitted code calls, bound to the storage its calls give it.
    private sealed class Body(SharedBody bound)
    {
        public FunctionSyntax Function => Bound.Function;

        public SharedBody Bound { get; } = bound;

        // Its calls in emitted code, a copy each while it is not shared: the call, the chains of calls that reach it
        // outside every loop, and how often those inside one can enter it in a frame.
        public List<(FunctionCall Call, double ColdEntries, double EntriesAFrame)> Calls { get; } = [];

        // The estimate of one shared body, with the functions it calls expanded in it.
        public Cost SharedCost { get; set; }

        public double Bytes => SharedCost.Bytes;

        public double Copies => Calls.Count;

        public double ColdEntries => Calls.Sum(call => call.ColdEntries);

        public double EntriesAFrame => Calls.Sum(call => call.EntriesAFrame);
    }

    // The code a target compiles of one body: how many expressions and statements, its run-time array indexes and
    // run-time shifts, the heaviest path's run-time op cycles (taking the max across mutually exclusive branches),
    // and each call with the loops around it.
    private sealed class BodyWalk(Func<FunctionCall, double>? callRuntimeOpCycles = null) : CompiledCodeWalker(pruneConstantArms: true)
    {
        // The passes of each loop around the node being walked, the outermost first.
        private readonly List<double> loops = [];

        public int Nodes { get; private set; }

        public double ExecutedNodes { get; private set; }

        public int RuntimeIndexes { get; private set; }

        public int RuntimeShifts { get; private set; }

        public double RuntimeOpCycles { get; private set; }

        public List<(FunctionCall Call, IReadOnlyList<double> Loops)> Sites { get; } = [];

        private double LoopMultiplier => Passes(loops);

        protected override void Enter(ISyntax syntax)
        {
            if (syntax is CastSyntax { Expression: ConstantSyntax })
            {
                return;
            }

            if (syntax is ExpressionSyntax or LValue || syntax is StatementSyntax and not (BlockSyntax or ExpressionStatementSyntax))
            {
                Nodes++;
                ExecutedNodes += LoopMultiplier;
            }
        }

        protected override void VisitIndexExpression(IndexExpressionSyntax node)
        {
            if (!SharedBody.IsConstant(node.Index))
            {
                RuntimeIndexes++;
                RuntimeOpCycles += RuntimeIndexCycles * LoopMultiplier;
            }

            base.VisitIndexExpression(node);
        }

        protected override void VisitIndexLValue(IndexLValue node)
        {
            if (!SharedBody.IsConstant(node.Index))
            {
                RuntimeIndexes++;
                RuntimeOpCycles += RuntimeIndexCycles * LoopMultiplier;
            }

            base.VisitIndexLValue(node);
        }

        protected override void VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            if (node.Operator.Symbol is "<<" or ">>" && !SharedBody.IsConstant(node.Right))
            {
                RuntimeShifts++;
                RuntimeOpCycles += RuntimeShiftCycles * LoopMultiplier;
            }

            base.VisitBinaryExpression(node);
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            Sites.Add((node, loops.ToArray()));
            if (callRuntimeOpCycles is not null)
            {
                RuntimeOpCycles += callRuntimeOpCycles(node) * LoopMultiplier;
            }

            base.VisitFunctionCall(node);
        }

        protected override void VisitIfElse(IfElseSyntax node)
        {
            if (ConstantBranchPruner.ConstantCondition(node.Condition) is not null)
            {
                base.VisitIfElse(node);
                return;
            }

            Visit(node.Condition);
            var before = RuntimeOpCycles;
            Visit(node.ThenBlock);
            var thenDelta = RuntimeOpCycles - before;
            RuntimeOpCycles = before;
            var elseDelta = 0.0;
            if (node.ElseBlock.HasValue)
            {
                Visit(node.ElseBlock.Value);
                elseDelta = RuntimeOpCycles - before;
            }

            RuntimeOpCycles = before + Math.Max(thenDelta, elseDelta);
        }

        protected override void VisitSwitch(SwitchSyntax node)
        {
            Visit(node.Subject);
            var before = RuntimeOpCycles;
            var maxDelta = 0.0;
            foreach (var switchCase in node.Cases)
            {
                RuntimeOpCycles = before;
                Visit(switchCase);
                maxDelta = Math.Max(maxDelta, RuntimeOpCycles - before);
            }

            if (node.DefaultBlock.HasValue)
            {
                RuntimeOpCycles = before;
                Visit(node.DefaultBlock.Value);
                maxDelta = Math.Max(maxDelta, RuntimeOpCycles - before);
            }

            RuntimeOpCycles = before + maxDelta;
        }

        protected override void VisitConditionalExpression(ConditionalExpressionSyntax node)
        {
            Visit(node.Condition);
            var before = RuntimeOpCycles;
            Visit(node.WhenTrue);
            var trueDelta = RuntimeOpCycles - before;
            RuntimeOpCycles = before;
            Visit(node.WhenFalse);
            var falseDelta = RuntimeOpCycles - before;
            RuntimeOpCycles = before + Math.Max(trueDelta, falseDelta);
        }

        protected override void VisitWhile(WhileSyntax node) => InLoop(LoopPasses, () => base.VisitWhile(node));

        protected override void VisitDoWhile(DoWhileSyntax node) => InLoop(LoopPasses, () => base.VisitDoWhile(node));

        protected override void VisitFor(ForSyntax node) => InLoop(PassesOf(node), () => base.VisitFor(node));

        protected override void VisitRangeFor(RangeForSyntax node) => InLoop(PassesOf(LanguageFrontend.NormalizeRangeFor(node)), () => base.VisitRangeFor(node));

        // A loop that counts with constants makes the passes it counts, unless its body writes its variable.
        private static double PassesOf(ForSyntax loop) =>
            CountedLoop.Of(loop, Constant) is { } counted && !FunctionEffects.OfNoFunction.AccessOf(loop.Body).MayWrite(counted.Name) ? counted.Iterations : LoopPasses;

        private static int? Constant(ExpressionSyntax expression) =>
            ConstantEvaluator.TryEvaluate(expression, ConstantNames.None, out var value) ? value : null;

        private void InLoop(double passes, Action visit)
        {
            loops.Add(passes);
            visit();
            loops.RemoveAt(loops.Count - 1);
        }
    }
}
