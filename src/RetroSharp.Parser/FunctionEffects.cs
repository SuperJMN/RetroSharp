using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// The language's one fact of what calling a function reads and writes outside its own locals (#3415): the roots of
/// the variables, storage no name identifies, the target's state, and the parameters it writes. It is read from the
/// function's body, the defaults its calls leave out and its callees' facts, once per function of the program it is
/// built over; an <c>extern</c>, which has no body, reads the target's state and writes it unless it is <c>pure</c>, and a
/// call that runs no function the walk knows reads and writes the target's state and what it takes by <c>ref</c>.
/// A function is pure when it writes nothing its caller can see, whether or not it says so: <c>pure</c> is a promise
/// the contract check holds it to. Every library is composed from source, so a library function's fact is read from its
/// body like any other. Recursion, a cycle of defaults included, is rejected (RS1128) before any reader asks; a function
/// called back while its own fact is being read writes anything, which keeps such a walk finite.
/// It is also the one walk that says what any piece of code reads and writes (<see cref="AccessOf(ISyntax)"/>): the
/// storage paths, the locals of its own it writes and the names it takes by <c>ref</c>.
/// </summary>
public sealed class FunctionEffects
{
    private readonly Dictionary<FunctionSyntax, FunctionAccess> facts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<FunctionSyntax, Access> pathFacts = new(ReferenceEqualityComparer.Instance);
    private readonly Func<string, bool> isScalar;

    // The functions a call runs: by default the one of its name in Functions.
    private readonly CallResolution calls;

    // What tells a named constant, an enum member or a type's constant while the program is not folded (#4048), as
    // its bind does by the symbol: a constant is immutable and reads no storage. Without it the program is folded, and
    // each constant is its literal, which reads nothing either.
    private readonly Func<ExpressionSyntax, bool>? isConstant;

    /// <param name="functions">The functions a call names, by name.</param>
    /// <param name="isScalar">Whether a type is a scalar, a by-value parameter of which is its function's copy.</param>
    /// <param name="isConstant">What tells the constants of a program not yet folded.</param>
    /// <param name="calls">
    /// The functions a call runs, for sources whose calls do not each name one function; by default the one of the call's
    /// name in <paramref name="functions"/>.
    /// </param>
    public FunctionEffects(
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        Func<string, bool> isScalar,
        Func<ExpressionSyntax, bool>? isConstant = null,
        CallResolution? calls = null)
    {
        Functions = functions;
        this.isScalar = isScalar;
        this.isConstant = isConstant;
        this.calls = calls ?? ByName;
    }

    /// <summary>
    /// The fact over no function, for a pass that keeps every call where it stands: each call runs a function it does not
    /// know, so it writes the target's state and what it takes by <c>ref</c>. It is also the fact of a pass that runs
    /// before the program's functions are known, the parser included.
    /// </summary>
    public static FunctionEffects OfNoFunction { get; } = new(new Dictionary<string, FunctionSyntax>(StringComparer.Ordinal), _ => false);

    /// <summary>
    /// Whether the node itself is one the walk reads a call or a write from, for a rewriter that keeps, node by node as
    /// it rebuilds a tree, the answer <see cref="WritesNothing"/> of <see cref="OfNoFunction"/> gives of the whole.
    /// </summary>
    public static bool IsCallOrWrite(ISyntax node) =>
        node is FunctionCall or QualifiedCallSyntax or AssignmentSyntax or PostfixMutationSyntax;

    public IReadOnlyDictionary<string, FunctionSyntax> Functions { get; }

    /// <summary>The functions the walk runs for a call, with the argument each parameter takes; none for a call it knows no function of.</summary>
    public IReadOnlyList<CallTarget> TargetsOf(Syntax call) => calls(call, _ => null);

    /// <summary>
    /// Whether evaluating the node writes nothing its caller can see and has no missing call to diagnose,
    /// so it may be evaluated earlier, later or not at all without changing the result.
    /// </summary>
    public bool WritesNothing(ISyntax node) => AccessOf(node) is { WritesAnything: false, MissingVariant: false };

    public bool IsPure(FunctionSyntax function)
    {
        if (function.IsExtern)
        {
            return function.IsPure;
        }

        var fact = Of(function);
        return !fact.Access.WritesAnything && !fact.Written.Keys.Any(slot => Reaches(function.Parameters[slot]));
    }

    /// <summary>The first node of the function's body that writes what its caller can see; null when it writes nothing.</summary>
    public Syntax? FirstVisibleWrite(FunctionSyntax function) => Of(function).Access.WriteSite;

    /// <summary>
    /// What the function's body reads and writes outside its own locals, and the parameters it writes: a ref, receiver
    /// or aggregate names the caller's storage, a by-value scalar is the body's own copy.
    /// </summary>
    public FunctionAccess Of(FunctionSyntax function)
    {
        if (facts.TryGetValue(function, out var known))
        {
            return known;
        }

        facts[function] = new FunctionAccess(
            new Access { WritesAny = true, ReadsTarget = true, WritesTarget = true, WriteSite = function },
            Enumerable.Range(0, function.Parameters.Count).ToDictionary(slot => slot, _ => new ParameterWrite(function)),
            new Dictionary<int, ParameterWrite>());
        var written = new Dictionary<int, ParameterWrite>();
        var forwarded = new Dictionary<int, ParameterWrite>();
        var fact = new FunctionAccess(new Access(), written, forwarded);
        new AccessWalker(this, fact.Access, new HashSet<string>(), function.Parameters, written, forwarded).Visit(function.Block);
        facts[function] = fact;
        return fact;
    }

    // The storage paths the function's body reads and writes outside its own locals, those of its parameters that name the
    // caller's storage among them. Only a walk made for paths asks for them.
    private Access PathsOf(FunctionSyntax function)
    {
        if (!pathFacts.TryGetValue(function, out var paths))
        {
            pathFacts[function] = new Access(paths: true);
            paths = Walked(function.Block, true, EmptyLocals, function.Parameters, []);
            paths.DropRepeatedPaths();
            pathFacts[function] = paths;
        }

        return paths;
    }

    private static readonly HashSet<string> EmptyLocals = new(StringComparer.Ordinal);
    private readonly Dictionary<FunctionSyntax, string[]> parameterNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>What evaluating a node reads and writes, as a caller sees it.</summary>
    public Access AccessOf(ISyntax node) => Walked(node, false, EmptyLocals, [], null);

    /// <summary>
    /// The same with the storage paths it reads and writes (<see cref="Access.ReadPaths"/>), which no other walk
    /// holds: holding them in every walk took the compile of the largest benchmark over its allocation budget (#4656).
    /// </summary>
    public Access PathsOf(ISyntax node) => Walked(node, true, EmptyLocals, [], null);

    /// <summary>
    /// What evaluating nodes one after another reads and writes, as a caller sees it: a local that one of them declares
    /// is the sequence's own in those after it, as in a block, so a ref local among them writes its target there.
    /// </summary>
    public Access AccessOf(IEnumerable<ISyntax> sequence)
    {
        var access = new Access();
        new AccessWalker(this, access, EmptyLocals, [], null).VisitSequence(sequence);
        return access;
    }

    /// <summary>
    /// What a node of a function's body reads and writes outside the locals, and the parameters it writes. The node's
    /// own declarations are scoped as the language scopes them; locals names those declared outside it.
    /// </summary>
    public Access AccessOf(ISyntax node, IReadOnlySet<string> locals, IList<ParameterSyntax> parameters, Dictionary<int, ParameterWrite> written) =>
        Walked(node, false, locals, parameters, written);

    private Access Walked(ISyntax node, bool paths, IReadOnlySet<string> locals, IList<ParameterSyntax> parameters, Dictionary<int, ParameterWrite>? written)
    {
        var access = new Access(paths);
        new AccessWalker(this, access, locals, parameters, written).Visit(node);
        return access;
    }

    // A call of a name runs the function of that name; a qualified call, an intrinsic of the target, none.
    private IReadOnlyList<CallTarget> ByName(Syntax call, Func<string, NameType?> names) =>
        call is FunctionCall named && Functions.TryGetValue(named.Name, out var callee)
            ? [new CallTarget(callee, ArgumentBinding.Slots(ParameterNamesOf(callee), named.Parameters as IReadOnlyList<ExpressionSyntax> ?? named.Parameters.ToList())
                .Select(argument => (argument.Slot, argument.Value))
                .ToList())]
            : [];

    private string[] ParameterNamesOf(FunctionSyntax callee)
    {
        if (parameterNames.TryGetValue(callee, out var cached))
        {
            return cached;
        }

        var count = callee.Parameters.Count;
        var names = count == 0 ? [] : new string[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = callee.Parameters[i].Name;
        }

        return parameterNames[callee] = names;
    }

    /// <summary>Whether writing the parameter reaches the caller's storage: a ref, a receiver, an array or an aggregate.</summary>
    public bool Reaches(ParameterSyntax parameter) => parameter.IsRef || parameter.IsReceiver || parameter.ArrayLength.HasValue || !IsScalar(parameter.Type);

    public bool IsScalar(string type) => isScalar(type);

    // Whether the node is a constant of a program not yet folded: a named constant, an enum member, a type's constant.
    private bool IsConstant(ExpressionSyntax node) => isConstant?.Invoke(node) == true;

    /// <summary>
    /// The indexes a target or a read of storage names, which are evaluated before what is assigned to it: one at
    /// most, since what is indexed is a name or a field path.
    /// </summary>
    public static IEnumerable<ExpressionSyntax> Indexes(ISyntax target) => target switch
    {
        IndexLValue indexed => [indexed.Index],
        MemberAccessLValue member => Indexes(member.MemberAccess),
        PointerDerefLValue pointer => [pointer.Expression],
        IndexExpressionSyntax indexed => [indexed.Index],
        MemberAccessSyntax member => Indexes(member.Target),
        _ => [],
    };

    // Collects an Access. In a function's body its own locals are skipped, a parameter it reads is the argument the
    // call passes, walked there, and one it writes is recorded in written. A local is the body's own from its
    // declaration to the end of its block, as the language binds names (#2705): it hides a parameter or a top-level
    // variable of its name there, and only there. A ref local is not storage of its own: it reads and writes the
    // storage it names (`ref u8 r = ref n;` writes n), until the ref locals are lowered to that storage. A write of
    // one of its own locals is recorded by the local's declaration (LocalWrites).
    private sealed class AccessWalker(
        FunctionEffects owner,
        Access access,
        IReadOnlySet<string> locals,
        IList<ParameterSyntax> parameters,
        Dictionary<int, ParameterWrite>? written,
        Dictionary<int, ParameterWrite>? forwarded = null) : SyntaxWalker
    {
        // The locals in scope, innermost block last: each name to the storage a ref local names, or to itself.
        private readonly List<Dictionary<string, Local>> scopes = [];

        // Whether the storage the walk reads next is an argument whose paths the function that takes it gives.
        private bool passed;

        public void VisitSequence(IEnumerable<ISyntax> sequence) => InScope(() =>
        {
            foreach (var node in sequence)
            {
                Visit(node);
            }
        });

        protected override void VisitIdentifier(IdentifierSyntax node) => ReadStorage(node);

        protected override void VisitMemberAccess(MemberAccessSyntax node)
        {
            if (!ReadStorage(node))
            {
                base.VisitMemberAccess(node);
            }
        }

        protected override void VisitIndexExpression(IndexExpressionSyntax node)
        {
            if (!ReadStorage(node))
            {
                base.VisitIndexExpression(node);
            }
        }

        protected override void VisitRefArgument(RefArgumentSyntax node)
        {
            if (node.Target is IdentifierSyntax target)
            {
                access.Referenced.Add(target.Identifier);
            }

            base.VisitRefArgument(node);
        }

        // A chain of fields and elements that names storage is one read of it, unless it names a constant, and its
        // indexes are read; any other chain, but a constant, is left to be walked part by part (false).
        private bool ReadStorage(ExpressionSyntax chain)
        {
            if (StoragePath.Root(chain) is null)
            {
                return owner.IsConstant(chain);
            }

            Read(new StorageUse(chain, Passed: passed));
            passed = false;
            foreach (var index in Indexes(chain))
            {
                Visit(index);
            }

            return true;
        }

        // Whether a chain an outside name roots names a constant, whole or by a part.
        private bool NamesConstant(ISyntax? chain) => chain is ExpressionSyntax value && (owner.IsConstant(value) || value switch
        {
            MemberAccessSyntax member => NamesConstant(member.Target),
            IndexExpressionSyntax indexed => NamesConstant(indexed.Base),
            _ => false,
        });

        protected override void VisitBlock(BlockSyntax node) => InScope(() => base.VisitBlock(node));

        protected override void VisitBoundArgumentsExpression(BoundArgumentsExpressionSyntax node) => InScope(() => base.VisitBoundArgumentsExpression(node));

        protected override void VisitFor(ForSyntax node) => InScope(() => base.VisitFor(node));

        protected override void VisitRangeFor(RangeForSyntax node) => InScope(() =>
        {
            Visit(node.Start);
            Visit(node.End);
            Declare(node.Identifier, new Local(null, IsRef: false, node.Type, node));
            Visit(node.Body);
        });

        // Its initializer reads what the name meant before it (#2995).
        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            base.VisitDeclaration(node);
            var type = node.Type == DeclarationSyntax.InferredTypeName ? null : node.Type;
            Declare(node.Name, node is { IsRefLocal: true, Initialization.Value: RefArgumentSyntax reference }
                ? new Local(StoragePath.Root(reference.Target) is null ? null : reference.Target, IsRef: true, type, node)
                : new Local(null, IsRef: false, type, node));
        }

        protected override void VisitAssignment(AssignmentSyntax node)
        {
            var target = new StorageUse(node.Left);
            Write(target, node);
            if (node.OperatorSymbol != "=" && target.Root is not null)
            {
                Read(target);
            }

            foreach (var index in Indexes(node.Left))
            {
                Visit(index);
            }

            Visit(node.Right);
        }

        protected override void VisitPostfixMutation(PostfixMutationSyntax node)
        {
            Write(new StorageUse(node.Target), node);
            base.VisitPostfixMutation(node);
        }

        // A call that runs no function the walk knows, such as the target's intrinsic, reads and writes the target's state,
        // and writes what it takes by ref.
        protected override void VisitQualifiedCall(QualifiedCallSyntax node)
        {
            var targets = owner.calls(node, TypeOf);
            if (targets.Count == 0)
            {
                Unknown(node, node.Parameters);
            }

            base.VisitQualifiedCall(node);
            Run(node, targets);
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            var targets = owner.calls(node, TypeOf);
            foreach (var argument in node.Parameters)
            {
                passed = access.HoldsPaths && StoragePath.Root(argument) is not null && targets.Count != 0 && targets.All(target => GivesPaths(target, argument));
                Visit(argument);
            }

            // Its arguments still run through the walk. There is no callee to attribute writes
            // to, but discarding a live call would also discard the target's diagnostic.
            if (node.MissingVariant is not null)
            {
                access.Calls = true;
                access.MissingVariant = true;
            }
            else if (targets.Count == 0)
            {
                Unknown(node, node.Parameters);
            }

            Run(node, targets);
        }

        // Whether the function's own paths say what it reads and writes of the storage an argument names.
        private bool GivesPaths(CallTarget target, ExpressionSyntax argument)
        {
            var value = argument is NamedArgumentSyntax named ? named.Expression : argument;
            var slots = target.Arguments.Where(bound => ReferenceEquals(bound.Value, value)).ToList();
            return !target.Function.IsExtern && slots.Count != 0 && slots.All(bound => owner.Reaches(target.Function.Parameters[bound.Slot]));
        }

        private void Unknown(Syntax call, IEnumerable<ExpressionSyntax> arguments)
        {
            access.Calls = true;
            access.ReadsTarget = true;
            WritesTarget(call);
            foreach (var argument in arguments.Where(argument => (argument is NamedArgumentSyntax named ? named.Expression : argument) is RefArgumentSyntax))
            {
                Write(new StorageUse(argument), call, new ParameterWrite(call));
            }
        }

        // What running each function the call may run reads and writes; a parameter its body writes writes the argument
        // it binds, and an extern that is not pure, which has no body, writes what it takes by ref.
        private void Run(Syntax call, IReadOnlyList<CallTarget> targets)
        {
            foreach (var (callee, arguments) in targets)
            {
                access.Calls = true;
                VisitOmittedDefaults(callee, arguments, call);
                FunctionAccess? fact = null;
                if (callee.IsExtern)
                {
                    access.ReadsTarget = true;
                    if (!callee.IsPure)
                    {
                        WritesTarget(call);
                    }
                }
                else
                {
                    fact = owner.Of(callee);
                    access.AddNames(fact.Access);
                    if (fact.Access.WritesAnything)
                    {
                        Visible(call);
                    }
                }

                foreach (var (slot, value) in arguments)
                {
                    var parameter = callee.Parameters[slot];
                    if (fact is null ? parameter.IsRef && !callee.IsPure : fact.Written.ContainsKey(slot) && owner.Reaches(parameter))
                    {
                        var given = access.HoldsPaths && StoragePath.Root(value) is not null && fact is not null;
                        Write(new StorageUse(value, Passed: given), call, new ParameterWrite(call, callee, slot));
                    }
                    else if (parameter.IsRef)
                    {
                        Forward(StoragePath.Root(value), new ParameterWrite(call, callee, slot));
                    }
                }

                if (access.HoldsPaths && fact is not null)
                {
                    AddPaths(owner.PathsOf(callee), callee, arguments, call);
                }
            }
        }

        // The paths of a function the walked code calls, those of a parameter being the argument's.
        private void AddPaths(Access called, FunctionSyntax callee, IReadOnlyList<(int Slot, ExpressionSyntax Value)> arguments, Syntax call)
        {
            Each(called.ReadUses, access.Read, Read);
            Each(called.WriteUses, access.Write, storage => Write(storage, call));

            void Each(IEnumerable<StorageUse> uses, Action<StorageUse> own, Action<StorageUse> passed)
            {
                foreach (var use in uses)
                {
                    if (use.Parameter is null)
                    {
                        own(use);
                    }
                    else if (Argument(use) is { } argument)
                    {
                        passed(use.Through(argument));
                    }
                }
            }

            ISyntax? Argument(StorageUse use) =>
                arguments.Where(bound => callee.Parameters[bound.Slot] == use.Parameter && StoragePath.Root(bound.Value) is not null).Select(bound => bound.Value).FirstOrDefault();
        }

        // A default the call leaves out is evaluated there, after the arguments it writes (#3199), in the callee's scope.
        private void VisitOmittedDefaults(FunctionSyntax callee, IReadOnlyList<(int Slot, ExpressionSyntax Value)> arguments, Syntax call)
        {
            HashSet<int>? supplied = null;
            for (var slot = 0; slot < callee.Parameters.Count; slot++)
            {
                if (callee.Parameters[slot].DefaultValue is not { HasValue: true } value)
                {
                    continue;
                }

                supplied ??= arguments.Select(argument => argument.Slot).ToHashSet();
                if (supplied.Contains(slot))
                {
                    continue;
                }

                var effect = owner.Walked(value.Value, access.HoldsPaths, new HashSet<string>(), callee.Parameters, new Dictionary<int, ParameterWrite>());
                access.AddNames(effect);
                AddPaths(effect, callee, arguments, call);
                if (effect.WritesAnything)
                {
                    Visible(call);
                }
            }
        }

        // Storage the walk reads, which a name roots: through a ref local, its target's; a constant reads none.
        private void Read(StorageUse storage)
        {
            var root = storage.Root!;
            if (Lookup(root) is { } local)
            {
                if (local is { IsRef: true, Target: { } target })
                {
                    Read(storage.Through(target));
                }
            }
            else if (!locals.Contains(root) && !NamesConstant(storage.Chain))
            {
                if (ParameterSlot(root) is >= 0 and var slot)
                {
                    access.Read(storage with { Parameter = parameters[slot] });
                    return;
                }

                access.Reads.Add(root);
                access.Read(storage);
            }
        }

        // Storage the walk writes, which no name roots when no name identifies it. How the write names its parameter,
        // when it does: by default directly, at its site.
        private void Write(StorageUse storage, Syntax site, ParameterWrite? how = null)
        {
            var root = storage.Root;
            if (root is not null && Lookup(root) is { } local)
            {
                if (local.IsRef)
                {
                    Write(local.Target is { } target ? storage.Through(target) : default, site, how);
                }
                else
                {
                    access.LocalWrites.Add(local.Declaration);
                }

                return;
            }

            var parameter = root is null ? -1 : ParameterSlot(root);
            if (root is null)
            {
                access.WritesAny = true;
                Visible(site);
            }
            else if (parameter >= 0 && written is not null)
            {
                written.TryAdd(parameter, how ?? new ParameterWrite(site));

                if (owner.Reaches(parameters[parameter]))
                {
                    access.Write(storage with { Parameter = parameters[parameter] });
                    Visible(site);
                }
            }
            else if (!locals.Contains(root))
            {
                access.Writes.Add(root);
                access.Write(storage);
                Visible(site);
            }
        }

        // A parameter the body passes on by ref to a call that does not write it.
        private void Forward(string? root, ParameterWrite how)
        {
            if (root is not null && Lookup(root) is { } local)
            {
                if (local.IsRef)
                {
                    Forward(local.Target is null ? null : StoragePath.Root(local.Target), how);
                }

                return;
            }

            var parameter = root is null ? -1 : ParameterSlot(root);
            if (parameter >= 0)
            {
                forwarded?.TryAdd(parameter, how);
            }
        }

        private int ParameterSlot(string name)
        {
            for (var i = 0; i < parameters.Count; i++)
            {
                if (parameters[i].Name == name)
                {
                    return i;
                }
            }

            return -1;
        }

        private void WritesTarget(Syntax site)
        {
            access.WritesTarget = true;
            Visible(site);
        }

        private void Visible(Syntax site) => access.WriteSite ??= site;

        private void InScope(Action visit)
        {
            scopes.Add(new Dictionary<string, Local>(StringComparer.Ordinal));
            try
            {
                visit();
            }
            finally
            {
                scopes.RemoveAt(scopes.Count - 1);
            }
        }

        // A declaration outside every block of the walk, such as a statement walked alone, is in no scope of its own:
        // locals names it.
        private void Declare(string name, Local local)
        {
            if (scopes.Count != 0)
            {
                scopes[^1][name] = local;
            }
        }

        private Local? Lookup(string name)
        {
            for (var index = scopes.Count - 1; index >= 0; index--)
            {
                if (scopes[index].TryGetValue(name, out var local))
                {
                    return local;
                }
            }

            return null;
        }

        // The type a name of the body declares where the walk is, for a call resolution: a local's, then a parameter's;
        // null for a name the body does not declare.
        private NameType? TypeOf(string name) =>
            Lookup(name) is { } local ? new NameType(local.Type)
            : ParameterSlot(name) is >= 0 and var slot ? new NameType(parameters[slot].Type)
            : null;

        // A local of the body, with the node that declares it: a ref local names the storage it aliases,
        // null when no name identifies it. Its type is null when it is inferred.
        private sealed record Local(ISyntax? Target, bool IsRef, string? Type, Syntax Declaration);
    }
}

/// <summary>
/// What a function's body reads and writes outside its own locals, and for each slot of a parameter it writes, the site
/// that writes it. Forwarded holds the slots of the parameters it passes by ref to a call that does not write them, with
/// the first such call: no write, but a ref argument the language asks to be writable storage.
/// </summary>
public sealed record FunctionAccess(
    Access Access,
    IReadOnlyDictionary<int, ParameterWrite> Written,
    IReadOnlyDictionary<int, ParameterWrite> Forwarded);

/// <summary>
/// Where a body first writes a parameter: the write, or the call that writes it with the function the call runs and the
/// slot of that function's parameter that writes it; a call that runs no function the walk knows names none.
/// </summary>
public sealed record ParameterWrite(Syntax Site, FunctionSyntax? Callee = null, int Slot = -1);

/// <summary>The type a name of a body declares, null when it is inferred.</summary>
public sealed record NameType(string? Type);

/// <summary>A function a call runs, and the argument the call binds to each slot of its parameters (a receiver to 0).</summary>
public sealed record CallTarget(FunctionSyntax Function, IReadOnlyList<(int Slot, ExpressionSyntax Value)> Arguments);

/// <summary>
/// The functions a call may run, given the type each name of the body declares where the call is; none for a call that
/// runs no function of the program, such as the target's intrinsic.
/// </summary>
public delegate IReadOnlyList<CallTarget> CallResolution(Syntax call, Func<string, NameType?> names);

/// <summary>
/// What evaluating a piece of code reads and writes: the variables, by the root names and by the storage paths
/// (<see cref="StoragePath"/>) it names of them, storage no name identifies, such as a parameter of a helper that
/// writes it, and the target's own state, which an extern reads and, unless it is pure, writes. Of the walked code's
/// own locals, which are in none of those, it holds the declarations of those it writes and, with the other variables,
/// the names it takes by <c>ref</c>. The site is the first node of the walked code that writes what its caller can see,
/// for a diagnostic.
/// </summary>
/// <param name="paths">Whether it holds the storage paths, which only a walk made for them does.</param>
public sealed class Access(bool paths = false)
{
    public HashSet<string> Reads { get; init; } = new(StringComparer.Ordinal);

    public HashSet<string> Writes { get; init; } = new(StringComparer.Ordinal);

    // What the walked code, and what it calls, reads and writes of storage, held as it is found, by a walk made for paths,
    // and read into paths only when asked.
    private List<StorageUse>? read;
    private List<StorageUse>? written;
    private HashSet<Syntax>? localWrites;
    private HashSet<string>? referenced;

    /// <summary>The storage paths it reads, itself or through a call; a path may come more than once.</summary>
    public IEnumerable<IReadOnlyList<string>> ReadPaths => Paths(read);

    /// <summary>The storage paths it writes, as <see cref="ReadPaths"/> gives those it reads.</summary>
    public IEnumerable<IReadOnlyList<string>> WritePaths => Paths(written);

    /// <summary>The declarations of the walked code's own locals that it writes.</summary>
    public HashSet<Syntax> LocalWrites => localWrites ??= new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The variables the walked code takes by <c>ref</c>, its own locals included, as a ref local's target or a
    /// <c>ref</c> argument: another name, or a call, may write each of them anywhere after.
    /// </summary>
    public HashSet<string> Referenced => referenced ??= new(StringComparer.Ordinal);

    public bool WritesAny { get; set; }

    /// <summary>Whether the walked code itself calls, so that some of what it reads may be a function's.</summary>
    public bool Calls { get; set; }

    internal bool MissingVariant { get; set; }

    public bool ReadsTarget { get; set; }

    public bool WritesTarget { get; set; }

    public Syntax? WriteSite { get; set; }

    public bool WritesStorage => WritesAny || Writes.Count != 0;

    // Whether it writes what its caller can see: storage or the target's state.
    public bool WritesAnything => WritesStorage || WritesTarget;

    /// <summary>
    /// Whether it may write a variable of the code around the walked one, by its name: a write of it or of a part of
    /// it, through a ref local or a call too, or of storage no name identifies, which a pointer may name whatever it
    /// was taken from.
    /// </summary>
    public bool MayWrite(string name) => WritesAny || Writes.Contains(name);

    /// <summary>
    /// Whether it may write the storage at a path: a write of it or of what holds it, or of storage no name identifies.
    /// </summary>
    public bool MayWrite(IReadOnlyList<string> path) => WritesAny || WritePaths.Any(written => StoragePath.Under(path, written));

    // Whether evaluating the two in either order may give a different result.
    public bool Meets(Access other) => Disturbs(other) || other.Disturbs(this);

    /// <summary>Adds variables read and written as whole ones.</summary>
    public void AddWhole(IReadOnlySet<string> reads, IReadOnlySet<string> writes)
    {
        Reads.UnionWith(reads);
        Writes.UnionWith(writes);
        foreach (var root in reads)
        {
            Read(new StorageUse(null, [root]));
        }

        foreach (var root in writes)
        {
            Write(new StorageUse(null, [root]));
        }
    }

    internal bool HoldsPaths => paths;

    internal IEnumerable<StorageUse> ReadUses => read ?? [];

    internal IEnumerable<StorageUse> WriteUses => written ?? [];

    internal void DropRepeatedPaths()
    {
        read = read?.DistinctBy(use => (use.Parameter, string.Join('.', use.Path))).ToList();
        written = written?.DistinctBy(use => (use.Parameter, string.Join('.', use.Path))).ToList();
    }

    // Another body's reads and writes, but for their paths; its site, its locals and what it takes by ref are in that
    // body, so the caller names its own.
    internal void AddNames(Access other)
    {
        Reads.UnionWith(other.Reads);
        Writes.UnionWith(other.Writes);
        WritesAny |= other.WritesAny;
        ReadsTarget |= other.ReadsTarget;
        WritesTarget |= other.WritesTarget;
        MissingVariant |= other.MissingVariant;
    }

    internal void Read(StorageUse storage) => (paths && !storage.Passed ? read ??= [] : null)?.Add(storage);

    internal void Write(StorageUse storage) => (paths && !storage.Passed ? written ??= [] : null)?.Add(storage);

    private IEnumerable<IReadOnlyList<string>> Paths(List<StorageUse>? uses) => paths
        ? (uses ?? []).Select(use => use.Path)
        : throw new InternalCompilerError("This access was walked without its storage paths; FunctionEffects.PathsOf walks them.");

    private bool Disturbs(Access other) =>
        (WritesAny && (other.Reads.Count != 0 || other.WritesStorage))
        || Writes.Overlaps(other.Reads)
        || Writes.Overlaps(other.Writes)
        || (WritesTarget && (other.ReadsTarget || other.WritesTarget));
}

/// <summary>
/// Storage as the walk meets it: the chain of fields and elements that names it, the whole union for a part of one, or
/// the path a ref local resolves it to; neither when no name identifies it. The path is built only when it is read.
/// </summary>
/// <param name="Passed">Whether it is an argument, whose paths come from the function that takes it.</param>
/// <param name="Parameter">The parameter of the walked function that roots it, when one does.</param>
internal readonly record struct StorageUse(ISyntax? Chain, IReadOnlyList<string>? Resolved = null, bool Passed = false, ParameterSyntax? Parameter = null)
{
    public string? Root => Resolved is not null ? Resolved[0] : Chain is null ? null : StoragePath.Root(Chain);

    public IReadOnlyList<string> Path => Resolved ?? StoragePath.OfTarget(StoragePath.UnionOf(Chain!) ?? Chain!)!;

    /// <summary>
    /// The same storage read through another name of <paramref name="target"/>, a ref local or a parameter: the target's
    /// path, then what is read of it; of a part of a union, the union.
    /// </summary>
    public StorageUse Through(ISyntax target) => StoragePath.UnionOf(target) is { } union
        ? new(union, Passed: Passed)
        : new(null, [.. StoragePath.OfTarget(target)!, .. Path.Skip(1)], Passed);
}
