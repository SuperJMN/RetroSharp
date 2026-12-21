using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Gives an argument a fixed local of its own when a call reads it in place and the argument is not already in a
/// form that call reads in place (#1317, #1358). The policy names those operands: for an extern function and an
/// argument index, the forms the operand reads in place, such as a constant or fixed storage. The argument may reach the operand directly or through the parameters of the helpers
/// that hand it on, such as <c>DrawActor(a.x + 4, ...)</c> whose body passes <c>x</c> on: a helper parameter reads in
/// place when the body passes it, alone, cast, or combined with constants, to such an operand in a form the operand
/// takes, and an argument reaches it in place when that form, with the argument for the parameter, still is one.
/// <para>
/// The statement that evaluates the call is preceded by a declaration of the local, of the type of the i16 or u16
/// parameter the call passes it to, which computes the expression at that width as the call would (#1523), or of the
/// enum parameter, which converts it as the call would, or else of the type <c>let</c> would give the expression, an
/// enum included, initialised with it; the call then passes the local. That is the
/// local a developer would otherwise write by hand: one store, evaluated once before the statement. Captured
/// arguments are evaluated in source order; an argument that already is such an operand is passed as it was and read
/// where the call reads it. An outer (i8) or (u8) cast stays on the call around the local, so the operand keeps its
/// sign extension, and the local takes the type let gives what the cast converts, or the parameter's when let gives
/// none.
/// </para>
/// <para>
/// An i8 variable, field or element passed to a 16-bit parameter that hands it to such an operand is sign-extended
/// there, which the operand, reading the byte where it is stored, would not do: the call passes it as (i8) of it, as a
/// developer would write to keep its sign (#1540). One stored in a local first keeps the cast around the local, and
/// one plus or minus a constant, as a box coordinate reads it in place, is passed as (i8) of it plus or minus the
/// constant. The cast evaluates nothing ahead of the call, so it is added wherever the call stands, a loop condition
/// included.
/// </para>
/// <para>
/// A call is captured wherever its statement evaluates it: the call of an expression statement, an initialiser, a
/// returned value, an <c>if</c> or <c>switch</c> subject, under its condition on the right side of <c>&amp;&amp;</c>
/// and <c>||</c> and in the branches of <c>?:</c> and <c>switch</c> expressions, and in place where a loop evaluates
/// it on each pass after its body. An argument whose type cannot be inferred is reported; what the statement
/// evaluates before the argument keeps its order (<see cref="ArgumentCapture"/>). The body of a value helper stays a
/// single expression, so an argument there that reads none of its parameters is reported too, and one that reads
/// them is judged once the helper is expanded. A program without such arguments is returned unchanged.
/// </para>
/// </summary>
internal sealed class InPlaceOperandCapture : ArgumentCapture
{
    private const string CapturePrefix = "$in_place_operand_";

    private readonly InPlaceOperands operands;
    private readonly Dictionary<FunctionSyntax, List<DeferredArgument>> deferredArguments = new(ReferenceEqualityComparer.Instance);

    private InPlaceOperandCapture(ProgramSyntax program, Func<string, FunctionSyntax, int, Func<ExpressionSyntax, bool>?> policy)
        : base(program, CapturePrefix, binding: null) =>
        operands = new InPlaceOperands(Functions, policy);

    protected override bool HoldsAggregates => false;

    public static ProgramSyntax Capture(
        ProgramSyntax program,
        Func<string, FunctionSyntax, int, Func<ExpressionSyntax, bool>?> policy) =>
        new InPlaceOperandCapture(program, policy).Run();

    // The forms in which each call operand reads in place: those the policy names, then each helper parameter whose
    // body hands it on to one of them, cast or combined with constants, in a form that operand reads in place.
    private sealed class InPlaceOperands
    {
        private readonly IReadOnlyDictionary<string, FunctionSyntax> functions;
        private readonly Func<string, FunctionSyntax, int, Func<ExpressionSyntax, bool>?> policy;
        private readonly Dictionary<(string Callee, int Slot), Func<ExpressionSyntax, bool>?> policyForms = [];
        private readonly Dictionary<(string Callee, int Slot), Func<ExpressionSyntax, bool>?> helperForms = [];
        private readonly HashSet<(string Callee, int Slot)> resolving = [];
        private readonly Dictionary<(string Helper, int Slot), List<Route>> routes = [];

        public InPlaceOperands(
            IReadOnlyDictionary<string, FunctionSyntax> functions,
            Func<string, FunctionSyntax, int, Func<ExpressionSyntax, bool>?> policy)
        {
            this.functions = functions;
            this.policy = policy;
            FindRoutes();
        }

        // How argument slot of a call of callee reads in place, or null when it does not.
        public Func<ExpressionSyntax, bool>? Form(string callee, int slot)
        {
            if (!functions.TryGetValue(callee, out var declaration))
            {
                return null;
            }

            if (declaration.IsExtern)
            {
                return PolicyForm(callee, declaration, slot);
            }

            var key = (callee, slot);
            if (helperForms.TryGetValue(key, out var known))
            {
                return known;
            }

            if (!routes.TryGetValue(key, out var candidates) || !resolving.Add(key))
            {
                return null;
            }

            // A route whose form does not take the parameter itself stores it in a local in the helper's body, so
            // the parameter does not reach that operand.
            var active = candidates
                .Select(route => (Route: route, Form: Form(route.Callee, route.Slot)))
                .Where(candidate => candidate.Form is not null && candidate.Form(candidate.Route.Template))
                .ToList();
            resolving.Remove(key);
            Func<ExpressionSyntax, bool>? form = active.Count == 0
                ? null
                : argument => active.All(candidate =>
                    candidate.Form!(Substitute(candidate.Route.Template, candidate.Route.Parameter, argument)));
            helperForms[key] = form;
            return form;
        }

        public FunctionSyntax? Declaration(string callee) => functions.GetValueOrDefault(callee);

        private Func<ExpressionSyntax, bool>? PolicyForm(string callee, FunctionSyntax declaration, int slot)
        {
            var key = (callee, slot);
            if (!policyForms.TryGetValue(key, out var form))
            {
                form = policy(callee, declaration, slot);
                policyForms[key] = form;
            }

            return form;
        }

        private bool MayReadInPlace(string callee, int slot) =>
            functions.TryGetValue(callee, out var declaration)
            && (declaration.IsExtern ? PolicyForm(callee, declaration, slot) is not null : routes.ContainsKey((callee, slot)));

        private void FindRoutes()
        {
            var helpers = functions.Values
                .Where(function => !function.IsExtern && function.Parameters.Count != 0)
                .Select(function => (
                    Function: function,
                    // A call's arguments may be computed each time they are enumerated, so each is enumerated once
                    // and a route keeps the argument it saw.
                    Calls: CallCollector.Collect(function.Block)
                        .Select(call => (call.Name, Arguments: BoundArguments(Declaration(call.Name), call.Parameters.ToList()).ToList()))
                        .ToList(),
                    Redeclared: DeclaredNames.VariablesIn(function.Block)))
                .ToList();
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var (function, calls, redeclared) in helpers)
                {
                    foreach (var call in calls)
                    {
                        foreach (var (slot, _, argument) in call.Arguments)
                        {
                            if (!MayReadInPlace(call.Name, slot)
                                || TemplateParameter(function, argument, redeclared) is not { } index)
                            {
                                continue;
                            }

                            var key = (function.Name, index);
                            if (!routes.TryGetValue(key, out var known))
                            {
                                known = [];
                                routes[key] = known;
                            }

                            if (!known.Any(route => ReferenceEquals(route.Template, argument) && route.Callee == call.Name && route.Slot == slot))
                            {
                                known.Add(new Route(call.Name, slot, function.Parameters[index].Name, argument));
                                changed = true;
                            }
                        }
                    }
                }
            }
        }

        // The parameter an argument hands on when it is that parameter, cast or combined with constants: the only
        // name it reads, read once. A ref or receiver parameter, and a name the body redeclares, are not handed on.
        private static int? TemplateParameter(FunctionSyntax function, ExpressionSyntax argument, IReadOnlySet<string> redeclared)
        {
            string? name = null;
            if (!Visit(argument) || name is null || redeclared.Contains(name))
            {
                return null;
            }

            var index = IndexOf(function, name);
            return index < 0 || function.Parameters[index].IsRef || function.Parameters[index].IsReceiver || function.Parameters[index].ArrayLength.HasValue ? null : index;

            bool Visit(ExpressionSyntax expression) => expression switch
            {
                ConstantSyntax => true,
                IdentifierSyntax { Identifier: var identifier } when name is null => (name = identifier) is not null,
                CastSyntax cast => Visit(cast.Expression),
                UnaryExpressionSyntax unary => Visit(unary.Operand),
                BinaryExpressionSyntax binary => Visit(binary.Left) && Visit(binary.Right),
                _ => false,
            };
        }

        private static ExpressionSyntax Substitute(ExpressionSyntax template, string parameter, ExpressionSyntax argument) =>
            template switch
            {
                IdentifierSyntax { Identifier: var identifier } when identifier == parameter => argument,
                CastSyntax cast => cast.With(Substitute(cast.Expression, parameter, argument)),
                UnaryExpressionSyntax unary => new UnaryExpressionSyntax(unary.OperatorSymbol, Substitute(unary.Operand, parameter, argument)),
                BinaryExpressionSyntax binary => binary.With(
                    Substitute(binary.Left, parameter, argument),
                    Substitute(binary.Right, parameter, argument)),
                _ => template,
            };

        private sealed record Route(string Callee, int Slot, string Parameter, ExpressionSyntax Template);
    }

    // An operand reads its argument as written, without the implicit conversion to the parameter's type (#3418), as a
    // target intrinsic does: its form, and the type its own declaration gives it, decide how it is read.
    protected override ExpressionSyntax Argument(Site site, FunctionCall call, FunctionSyntax? callee, int slot, int position, ExpressionSyntax argument)
    {
        var value = CastSyntax.AsWritten(argument is NamedArgumentSyntax named ? named.Expression : argument);
        if (callee is null || operands.Form(call.Name, slot) is not { } form || value is RefArgumentSyntax)
        {
            return argument;
        }

        // The sign is spelled first, so a value stored in a local, such as an element with a runtime index, keeps
        // the (i8) around the local.
        var passed = KeepSign(site, value, callee, slot, form);
        if (!form(passed) && Hold(site, passed, value, Target(callee, slot), callee.Parameters[slot].Type, position) is { } local)
        {
            passed = local;
        }

        return ReferenceEquals(passed, value)
            ? argument
            : argument is NamedArgumentSyntax { Name: var name } ? new NamedArgumentSyntax(name, passed) : passed;
    }

    protected override void Arguments(Site site, FunctionCall call, FunctionSyntax? callee, IReadOnlyList<ExpressionSyntax> arguments) =>
        CheckValueHelperBody(call, callee, arguments);

    // The arguments in the body of a value helper that read its parameters and reach an operand read in place in
    // a form it does not read in place as written, which each call of the helper decides.
    private List<DeferredArgument> DeferredArguments(FunctionSyntax helper)
    {
        if (deferredArguments.TryGetValue(helper, out var known))
        {
            return known;
        }

        var names = helper.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        known = [];
        deferredArguments[helper] = known;
        foreach (var call in CallCollector.Collect(helper.Block))
        {
            if (operands.Declaration(call.Name) is not { } declaration)
            {
                continue;
            }

            foreach (var (slot, _, argument) in BoundArguments(declaration, call.Parameters.ToList()))
            {
                var value = CastSyntax.AsWritten(argument);
                if (operands.Form(call.Name, slot) is { } form && value is not RefArgumentSyntax && !form(value) && Mentions(value, names))
                {
                    known.Add(new DeferredArgument(value, form, Target(declaration, slot)));
                }
            }
        }

        return known;
    }

    private sealed record DeferredArgument(ExpressionSyntax Value, Func<ExpressionSyntax, bool> Form, string Target);

    private string Target(FunctionSyntax declaration, int slot) =>
        $"{Spelling(declaration)} parameter {declaration.Parameters[slot].Name}";

    // The body of a value helper cannot hold a local, so an argument there that reads the helper's parameters
    // is judged with the arguments of each call: one that its operand does not read in place even then is
    // reported at the body, where it was written.
    private void CheckValueHelperBody(FunctionCall call, FunctionSyntax? helper, IReadOnlyList<ExpressionSyntax> arguments)
    {
        if (helper is null || helper.IsExtern || !IsValueHelper(helper))
        {
            return;
        }

        var deferred = DeferredArguments(helper);
        if (deferred.Count == 0)
        {
            return;
        }

        var values = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var (slot, _, value) in BoundArguments(helper, arguments))
        {
            values[helper.Parameters[slot].Name] = value;
        }

        foreach (var parameter in helper.Parameters.Where(parameter => !values.ContainsKey(parameter.Name) && parameter.DefaultValue.HasValue))
        {
            values[parameter.Name] = parameter.DefaultValue.Value;
        }

        foreach (var argument in deferred)
        {
            if (SubstituteParameters(argument.Value, values) is not { } substituted)
            {
                continue;
            }

            var expanded = ConstantFolder.FoldConstants(substituted);

            // Within another value helper, its own parameters decide, where that helper is called.
            if ((ValueHelper is not null && Mentions(expanded, Parameters)) || argument.Form(expanded))
            {
                continue;
            }

            throw Diagnostics.Error(argument.Value.Span, DiagnosticCodes.InPlaceCapture,
                $"'{Quote(argument.Value)}' needs a local of its own to reach {argument.Target}, but it is written in the body of value helper " +
                $"'{Spelling(helper)}', which is one expression, and the call '{Quote(call)}' makes it '{Quote(expanded)}'; " +
                "compute it before the call and pass it to the helper as a parameter.");
        }
    }

    // An i8 variable, field or element passed to a 16-bit parameter is sign-extended there, but an operand
    // read in place reads the byte where it is stored, with a high byte of 0: the call passes (i8) of it
    // instead, the cast whose sign extension the operand reads, as it reads one the caller writes (#1540),
    // and one stored in a local first keeps that cast around the local. So does such a byte plus or minus a
    // constant, as a box coordinate reads it in place: b + 4 is passed as (i8)b + 4. A u8 one, a value with
    // an outer byte cast and any other expression, which a local of the parameter's type holds, are passed
    // as they are.
    private static ExpressionSyntax KeepSign(Site site, ExpressionSyntax value, FunctionSyntax declaration, int slot, Func<ExpressionSyntax, bool> form)
    {
        if (declaration.Parameters[slot].Type is not ("i16" or "u16"))
        {
            return value;
        }

        if (IsSignedByte(site, value))
        {
            return new CastSyntax("i8", value);
        }

        ExpressionSyntax? offset = value switch
        {
            BinaryExpressionSyntax { Operator.Symbol: "+" or "-", Right: ConstantSyntax } binary when IsSignedByte(site, binary.Left) =>
                binary.With(new CastSyntax("i8", binary.Left), binary.Right),
            BinaryExpressionSyntax { Operator.Symbol: "+", Left: ConstantSyntax } binary when IsSignedByte(site, binary.Right) =>
                binary.With(binary.Left, new CastSyntax("i8", binary.Right)),
            _ => null,
        };
        return offset is not null && form(offset) ? offset : value;
    }

    // An i8 variable, field or element, or a widening cast of one.
    private static bool IsSignedByte(Site site, ExpressionSyntax value)
    {
        while (value is CastSyntax { Type: "i16" or "u16" } widening)
        {
            value = widening.Expression;
        }

        return site.StorageTypeOf(value) == "i8";
    }

    // The local that holds value, cast as the call casts it, or null when the value is left for the helper's
    // expansion to judge. A report quotes the argument as the caller wrote it, without the sign KeepSign spells.
    // parameterType is the type of the parameter the call passes value to.
    private ExpressionSyntax? Hold(Site site, ExpressionSyntax value, ExpressionSyntax written, string target, string parameterType, int position)
    {
        var text = Quote(written);

        // A parameter can make the argument one the operand reads in place once the helper expands; each call
        // checks it (CheckValueHelperBody).
        if (ValueHelper is not null && Mentions(value, Parameters))
        {
            return null;
        }

        site.Require(value, $"'{text}' needs a local of its own to reach {target}");

        // Storing the argument before the call would run its write before the call reads its other arguments where
        // they are stored, so an argument that writes is reported instead.
        if (WritesStorage(value))
        {
            throw Diagnostics.Error(written.Span, DiagnosticCodes.InPlaceCapture,
                $"'{text}' writes a variable, so it cannot be stored in a local for {target} ahead of the call's other arguments; " +
                "make the write a statement before the call.");
        }

        // A byte cast is read for its sign extension, so the local holds what the cast converts and the call
        // keeps the cast: (i8)(v - 3) passes (i8) of a local, which the operand sign-extends.
        // Without one, a word parameter gives the local its type, so the argument is computed at the width
        // the call computes it at: step * 100 passed to an i16 is 300 for a step of 3 and not its low byte,
        // as let types an expression of bytes and byte-sized constants (#1523). So does an enum parameter,
        // which converts the argument to the enum as the call would, a cast to it included. A byte parameter
        // does not: a variable passed to it keeps its width, so an expression keeps the type let gives it, an
        // enum included. Under a byte cast only the low byte is read, so a
        // value let cannot type, such as i16 + u16, takes the parameter's type.
        var (operand, byteCasts) = SplitByteCasts(value);
        var isEnum = IsScalar(parameterType) && !LetTypeInference.IsScalarType(parameterType);
        var (type, error) = byteCasts.Count == 0 && (parameterType is "i16" or "u16" || isEnum)
            ? (parameterType, null)
            : site.TypeOf(operand);
        if (type is null && byteCasts.Count > 0 && parameterType is "i8" or "u8" or "i16" or "u16")
        {
            type = parameterType;
        }

        if (type is null)
        {
            throw Diagnostics.Error(written.Span, DiagnosticCodes.InPlaceCapture,
                $"'{Quote(operand)}' needs a local of its own to reach {target}, " +
                $"but its type cannot be inferred from {error}; store it in a local first or add an explicit cast.");
        }

        if (!IsScalar(type))
        {
            throw Diagnostics.Error(written.Span, DiagnosticCodes.InPlaceCapture,
                $"'{Quote(operand)}' needs a local of its own to reach {target}, " +
                $"but its type '{type}' is not a scalar type; pass a scalar value.");
        }

        ExpressionSyntax local = site.Store(
            operand,
            type,
            position,
            $"'{text}' needs a local of its own to reach {target}",
            written,
            $"argument for {target}, which reads it in place, stored once before the call");
        foreach (var castType in byteCasts.AsEnumerable().Reverse())
        {
            local = new CastSyntax(castType, local);
        }

        return local;
    }

    // The outer (i8) and (u8) casts, outermost first, and what they convert.
    private static (ExpressionSyntax Operand, List<string> ByteCasts) SplitByteCasts(ExpressionSyntax value)
    {
        var byteCasts = new List<string>();
        while (value is CastSyntax { Type: "i8" or "u8" } cast)
        {
            byteCasts.Add(cast.Type);
            value = cast.Expression;
        }

        return (value, byteCasts);
    }

    // The expression with each parameter replaced by its argument, or null when a parameter sits where its argument
    // cannot stand, such as the array of an element given a value that is no name or field path.
    private static ExpressionSyntax? SubstituteParameters(ExpressionSyntax expression, IReadOnlyDictionary<string, ExpressionSyntax> values)
    {
        ExpressionSyntax? Substitute(ExpressionSyntax node) => node switch
        {
            IdentifierSyntax { Identifier: var name } => values.TryGetValue(name, out var value) ? value : node,
            ConstantSyntax => node,
            CastSyntax cast => Substitute(cast.Expression) is { } inner ? cast.With(inner) : null,
            UnaryExpressionSyntax unary => Substitute(unary.Operand) is { } operand ? new UnaryExpressionSyntax(unary.OperatorSymbol, operand) : null,
            BinaryExpressionSyntax binary => Substitute(binary.Left) is { } left && Substitute(binary.Right) is { } right
                ? binary.With(left, right)
                : null,
            MemberAccessSyntax member => Substitute(member.Target) is { } target ? member.With(target) : null,
            IndexExpressionSyntax indexed => Substitute(indexed.Base) is { } array && NamePath.Is(array) && Substitute(indexed.Index) is { } index
                ? new IndexExpressionSyntax(array, index)
                : null,
            _ => Mentions(node, values.Keys.ToHashSet(StringComparer.Ordinal)) ? null : node,
        };

        return Substitute(expression);
    }
}
