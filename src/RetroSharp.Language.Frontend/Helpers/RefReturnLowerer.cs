using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// A method declared <c>ref T</c> returns the storage its one <c>return ref</c> names (#3039). It has no code: each call of
/// it is that storage written where the call is, with the method's parameters replaced by the call's arguments (a
/// <c>ref</c> argument by the storage it names), as a ref local is its target written where it is used. So
/// <c>Body().x = 0</c>, <c>Step(ref Body())</c> and <c>ref EnemyBody b = ref Body();</c> are <c>body.x = 0</c>,
/// <c>Step(ref body)</c> and <c>ref EnemyBody b = ref body;</c>, and no later pass sees a ref method or a call of one,
/// but the finalization's constant operand rules, which judge each method's body where it is written, called or not
/// (<see cref="NameBinding.RefMethods"/>, #3147).
/// </summary>
/// <remarks>
/// <para>
/// It runs once every call is bound to one function (generics closed, interface bodies copied to each type, receiver
/// calls lowered), so a call names its method by the method's own name. A method's storage may be another ref method's
/// call, as an interface body's always is (<c>ref u8 PosX() =&gt; ref Body().x;</c>): those are resolved first, in the
/// order they need each other, and a method that needs itself is an error. The storage is then judged as a ref local's
/// target is (<see cref="FixedAggregateRefValidator.ValidateRefReturns"/>): writable, of exactly the method's type, and
/// reached through the receiver, a <c>ref</c> parameter, a global or a static field.
/// </para>
/// <para>
/// A name the storage reads that is not one of the method's parameters, such as a global, is written where the call
/// is, where a local or a parameter of the calling function with that name would take its place: that is reported at
/// the call, as a hidden <c>global::</c> name is (#2973). An argument stands where the storage reads its parameter, so
/// one with effects runs where it is read, as a value helper's does.
/// </para>
/// <para>
/// A call that is not a ref method's names no storage: writing through it, passing it by <c>ref</c> or aliasing it is
/// an error. Reading a member of its value or calling a method on it is a value helper's call like any other.
/// </para>
/// </remarks>
internal static class RefReturnLowerer
{
    public static ProgramSyntax LowerOrThrow(ProgramSyntax program, NameBinding binding)
    {
        foreach (var function in program.Functions.Where(function => !function.ReturnsRef))
        {
            if (ReturnsStorage(function))
            {
                throw new InternalCompilerError($"Function '{function.Name}' returns 'ref' but lost its 'ref' return type in a rebuild.");
            }
        }

        var methods = ProgramFunctions.Of(program).Values.Where(function => function.ReturnsRef).ToDictionary(function => function.Name, StringComparer.Ordinal);
        var spellings = StaticMethodSpellings.Build(program);
        var errors = new List<Diagnostic>();
        var storage = new Storage(methods, spellings, errors, binding.Names);
        foreach (var method in methods.Values)
        {
            storage.Of(method);
        }

        errors.AddRange(FixedAggregateRefValidator.ValidateRefReturns(
            program,
            methods.Values.Where(method => storage.Of(method) is not null).Select(method => (method, storage.Of(method)!)),
            spellings));
        Diagnostics.ThrowIfAny(errors);

        // Each method goes from the program, so the finalization judges its body where it is written, called or not, as a
        // function of its own (#3147): its storage with the ref calls it names resolved, so a call's copy in it is a copy.
        binding.Lowered(methods.Values
            .Select(method => method.WithBlock(new BlockSyntax([new ReturnSyntax(new RefArgumentSyntax(storage.Of(method)!).From(method.Block))]).From(method.Block)))
            .ToList());

        var functions = program.Functions
            .Where(function => !function.ReturnsRef)
            .Select(function => (FunctionSyntax)new CallSites(storage, function, spellings, errors).Rewrite(function))
            .ToList();
        Diagnostics.ThrowIfAny(errors);
        return program.With(functions: functions);
    }

    private static bool ReturnsStorage(FunctionSyntax function) =>
        NameBinder.ReturnsIn(function.Block).Any(returned => returned.Expression is { HasValue: true, Value: RefArgumentSyntax });

    // The storage each ref method returns, with the ref calls it names resolved; names are the bind's, which a call's
    // arguments and the defaults it leaves out are folded with (#4048).
    private sealed class Storage(
        IReadOnlyDictionary<string, FunctionSyntax> methods,
        StaticMethodSpellings spellings,
        List<Diagnostic> errors,
        ConstantNames names)
    {
        public ConstantNames Names => names;

        private readonly Dictionary<string, ExpressionSyntax?> resolved = new(StringComparer.Ordinal);
        private readonly List<string> resolving = [];

        public bool IsRefMethod(string name) => methods.ContainsKey(name);

        public FunctionSyntax Method(string name) => methods[name];

        // The storage the method names, or null when it has none: an error already reported.
        public ExpressionSyntax? Of(FunctionSyntax method)
        {
            if (resolved.TryGetValue(method.Name, out var known))
            {
                return known;
            }

            if (resolving.Contains(method.Name))
            {
                var cycle = resolving.SkipWhile(name => name != method.Name).Append(method.Name).Select(name => $"'{spellings.Spell(name)}'");
                errors.Add(Diagnostics.At(
                    method.Span,
                    DiagnosticCodes.RefReturnTarget,
                    $"'{spellings.Spell(method.Name)}' returns the storage that it returns itself, through {string.Join(" -> ", cycle)}: a ref method names a variable, a field or an element."));
                resolved[method.Name] = null;
                return null;
            }

            resolving.Add(method.Name);
            var written = ((RefArgumentSyntax)((ReturnSyntax)method.Block.Statements[0]).Expression.Value).Target;
            var target = (ExpressionSyntax)new CallSites(this, method, spellings, errors).Rewrite(written);
            resolving.Remove(method.Name);
            if (resolved.TryGetValue(method.Name, out var failed) && failed is null)
            {
                return null;
            }

            resolved[method.Name] = target;
            return target;
        }
    }

    // Writes each call of a ref method in a function as the storage it names, and reports a call that names none where
    // storage is needed.
    private sealed class CallSites(Storage storage, FunctionSyntax caller, StaticMethodSpellings spellings, List<Diagnostic> errors) : SyntaxRewriter
    {
        // The names a calling function declares, which would take the place of a global of the same name.
        private readonly HashSet<string> declared = DeclaredNames.In(caller.Block.Statements).All
            .Concat(caller.Parameters.Select(parameter => parameter.Name))
            .ToHashSet(StringComparer.Ordinal);

        // The calls of ref methods whose error is already reported, which no later error repeats.
        private readonly HashSet<ExpressionSyntax> failed = new(ReferenceEqualityComparer.Instance);

        // The ref local whose target is being rewritten, whose own error a call that names no storage is.
        private DeclarationSyntax? alias;

        protected override ExpressionSyntax RewriteFunctionCallExpression(FunctionCall node)
        {
            var call = RewriteFunctionCall(node);
            if (!storage.IsRefMethod(call.Name))
            {
                // A receiver written as a ref call is now its storage, which is not the receiver the author wrote.
                return call.HasExplicitReceiver && !ReferenceEquals(call.Parameters.First(), node.Parameters.First())
                    ? new FunctionCall(call.Name, call.Parameters) { IsGlobal = call.IsGlobal }.From(call).Rebuilt(call)
                    : call;
            }

            if (Named(call) is { } named)
            {
                return named;
            }

            failed.Add(call);
            return call;
        }

        protected override ExpressionStatementSyntax RewriteExpressionStatement(ExpressionStatementSyntax node) =>
            node.Expression is FunctionCall call && storage.IsRefMethod(call.Name)
                ? throw Diagnostics.Error(call.Span, DiagnosticCodes.DroppedValueNotStatement, $"'{spellings.Spell(call.Name)}' returns storage and does nothing else, so a call of it is no statement: read or write what it returns.")
                : base.RewriteExpressionStatement(node);

        protected override LValue RewriteCallTarget(CallLValue node)
        {
            var call = (ExpressionSyntax)Rewrite(node.Call);
            return call switch
            {
                IdentifierSyntax variable => new IdentifierLValue(variable.Identifier).From(node),
                MemberAccessSyntax member => new MemberAccessLValue(member).From(node),
                IndexExpressionSyntax element => element.Target().From(node),
                _ => Reported(node.Call, node),
            };
        }

        protected override LValue RewriteMemberAccessTarget(MemberAccessLValue node)
        {
            var rewritten = base.RewriteMemberAccessTarget(node);
            return rewritten is MemberAccessLValue { MemberAccess: var member } && RootCall(member) is { } call ? Reported(call, rewritten) : rewritten;
        }

        protected override RefArgumentSyntax RewriteRefArgument(RefArgumentSyntax node)
        {
            var rewritten = base.RewriteRefArgument(node);
            if (RootCall(rewritten.Target) is { } call && !failed.Contains(call))
            {
                errors.Add(alias is { } local
                    ? Diagnostics.At(
                        node.Span,
                        DiagnosticCodes.RefLocalNotAlias,
                        $"The ref local '{spellings.Variable(local.Name)}' must alias storage, and the result of '{ExpressionSourceText.Write(call, caller, spellings)}' is a value, not storage: declare its method 'ref {local.Type}' to return storage, or copy the value with '{local.Type} {spellings.Variable(local.Name)} = ...;'.")
                    : NotStorage(call));
            }

            return rewritten;
        }

        protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
        {
            alias = node.IsRefLocal ? node : null;
            try
            {
                return base.RewriteDeclaration(node);
            }
            finally
            {
                alias = null;
            }
        }

        // The storage a ref method's call names, written at the call, or null when the call cannot name it.
        private ExpressionSyntax? Named(FunctionCall call)
        {
            var method = storage.Method(call.Name);
            if (storage.Of(method) is not { } target)
            {
                return null;
            }

            var bound = ParameterSubstitution.TryBindParameters(method, call, out var rejection, names: storage.Names);
            if (bound is null)
            {
                errors.Add(rejection!);
                return null;
            }

            // An array the storage indexes through a parameter is a path the parameter's argument must be.
            if (IndexedBases(target).FirstOrDefault(root => bound.TryGetValue(root, out var argument) && !NamePath.Is(argument)) is { } parameter)
            {
                errors.Add(Diagnostics.At(
                    call.Span,
                    DiagnosticCodes.RefReturnTarget,
                    $"'{spellings.Spell(method.Name)}' returns an element of an array of '{parameter}', so '{parameter}' is a variable or a field here, not '{ExpressionSourceText.Write(bound[parameter], caller, spellings)}': bind it to a ref local first."));
                return null;
            }

            var parameters = method.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
            if (ReadCount.RootsIn(target).FirstOrDefault(name => !parameters.Contains(name) && declared.Contains(name)) is { } hidden)
            {
                errors.Add(Diagnostics.At(
                    call.Span,
                    DiagnosticCodes.RefReturnTarget,
                    $"'{spellings.Spell(method.Name)}' returns storage named by the global '{hidden}', but '{hidden}' here is a local or a parameter of '{spellings.Spell(caller.Name)}', which would take its place: rename it."));
                return null;
            }

            return SpanInheritance.FillMissing(ParameterSubstitution.Substitute(target, bound, origins: null, storage.Names), call.Span);
        }

        private LValue Reported(ExpressionSyntax call, LValue at)
        {
            if (!failed.Contains(call))
            {
                errors.Add(NotStorage(call));
            }

            return at;
        }

        private Diagnostic NotStorage(ExpressionSyntax call) =>
            Diagnostics.At(
                call.Span,
                DiagnosticCodes.CallResultNotStorage,
                $"The result of '{ExpressionSourceText.Write(call, caller, spellings)}' is a value, not storage, so nothing can be written through it or passed by ref: declare its method 'ref T' to return storage, or store the value in a local.");

        // The call a path starts at, as in 'Make().x', or null for a path that starts at a name.
        private static ExpressionSyntax? RootCall(ExpressionSyntax path) => path switch
        {
            MemberAccessSyntax member => RootCall(member.Target),
            FunctionCall or QualifiedCallSyntax => path,
            _ => null,
        };

        // The roots of the arrays a path indexes.
        private static IEnumerable<string> IndexedBases(ExpressionSyntax path) => path switch
        {
            MemberAccessSyntax member => IndexedBases(member.Target),
            IndexExpressionSyntax element => NamePath.NamesOf(element.Base) is [var root, ..] ? [root.Identifier] : [],
            _ => [],
        };
    }
}
