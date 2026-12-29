using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static class ParameterSubstitution
{
    // What the expansion copies from the helper's body is written where the call is; an argument keeps its own span,
    // and a default value the place in the helper's declaration where it is written.
    internal static T AtCall<T>(T expansion, FunctionCall call, FunctionSyntax function) where T : ISyntax =>
        SpanInheritance.FillMissing(expansion, call.Span, call.ExpansionName ?? (function.Span.IsAuthored ? null
            : InlineValueStatementLowerer.ResultParameter(function)?.ResultOf ?? function.Name));

    internal static IReadOnlyDictionary<string, ExpressionSyntax> BuildPlanParts(
        FunctionSyntax function,
        FunctionCall call,
        bool captureByValueElements,
        Func<string, string>? spell,
        int? callSiteOrdinal,
        out IReadOnlyList<(int Slot, DeclarationSyntax Index)> captures,
        out Dictionary<string, ExpressionSyntax> supplied,
        out bool keepSpans,
        ConstantNames names)
    {
        var parameters = function.Parameters.ToList();
        supplied = BindArguments(parameters, call);
        captures = CaptureIndexedRefArguments(function.Name, parameters, call, supplied, captureByValueElements, spell, callSiteOrdinal, names);
        keepSpans = call.Span.Document is null || function.Span.IsAuthored;
        // The first library expansion knows which parameter each written argument supplies. Keep that
        // binding through other library calls, even when two parameters take the very same expression.
        if (!keepSpans && call.ExpansionName is null)
        {
            for (var slot = 0; slot < parameters.Count; slot++)
            {
                var parameter = parameters[slot];
                if (!parameter.IsReceiver && supplied.TryGetValue(parameter.Name, out var value))
                    supplied[parameter.Name] = value.AtArgument(slot + (parameters[0].IsReceiver ? 0 : 1));
            }
        }

        return BuildSubstitutions(parameters, supplied, call, spell, names, keepSpans);
    }

    internal static ExpressionSyntax SubstituteDefault(
        ParameterSyntax parameter,
        int index,
        IReadOnlyList<ParameterSyntax> parameters,
        FunctionCall call,
        IReadOnlyDictionary<string, ExpressionSyntax> substitutions,
        Func<string, string>? spell,
        ConstantNames names)
    {
        if (parameter.DefaultValue.HasValue)
        {
            var unavailableReference = parameters
                .Skip(index)
                .Select(candidate => candidate.Name)
                .FirstOrDefault(candidate => ReadCount.Mentions(parameter.DefaultValue.Value, candidate));
            if (unavailableReference is not null)
            {
                throw Diagnostics.Error(
                    parameter.DefaultValue.Value.Span,
                    DiagnosticCodes.FunctionContractViolation,
                    $"Helper '{spell?.Invoke(call.Name) ?? call.Name}' parameter '{parameter.Name}' default value cannot reference parameter '{unavailableReference}' before it is available.");
            }
        }

        return ArgumentFor(parameter, index, new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal), call, substitutions, names);
    }

    internal static BlockSyntax RenameLocals(FunctionSyntax function, IDictionary<FunctionCall, FunctionCall>? origins, ConstantNames names) =>
        LocalBindingRenamer.Rename(function, origins, names);

    internal static (BlockSyntax Block, IReadOnlyDictionary<string, string> Renamed) RenameLocals(
        BlockSyntax block,
        string name,
        IReadOnlySet<string> preservedDeclarationNames,
        FunctionSyntax? expanded,
        ConstantNames names) =>
        LocalBindingRenamer.Rename(block, name, preservedDeclarationNames, names, expanded);

    internal static BlockSyntax RenameForStatementValue(
        FunctionSyntax function,
        int? callSiteOrdinal,
        IDictionary<FunctionCall, FunctionCall>? origins,
        ConstantNames names,
        out string returnedFlag) =>
        LocalBindingRenamer.Rename(function, callSiteOrdinal, origins, names, out returnedFlag);

    internal static BlockSyntax SubstituteBlock(
        BlockSyntax block,
        IReadOnlyDictionary<string, ExpressionSyntax> substitutions,
        IDictionary<FunctionCall, FunctionCall>? origins,
        ConstantNames names) =>
        Substitute(block, substitutions, origins, names);

    /// <summary>
    /// Binds call arguments (positional, named, and defaults) to parameters using exactly the rules
    /// inline substitution uses, so an observer can classify argument shape without duplicating them.
    /// </summary>
    public static IReadOnlyDictionary<string, ExpressionSyntax> BindParameters(
        FunctionSyntax function,
        FunctionCall call,
        Func<string, string>? spell = null,
        ConstantNames? names = null)
    {
        var bound = TryBindParameters(function, call, out var rejection, spell, names);
        return bound ?? throw new CompilerDiagnosticException(rejection!);
    }

    /// <summary>
    /// The binding <see cref="BindParameters"/> makes, or null with the diagnostic that rejects the
    /// call; nothing is thrown for a call the rules reject. A default is folded with <paramref name="names"/>, the bind's
    /// of a program not yet folded (#4048); without them, of a folded program.
    /// </summary>
    public static IReadOnlyDictionary<string, ExpressionSyntax>? TryBindParameters(
        FunctionSyntax function,
        FunctionCall call,
        out Diagnostic? rejection,
        Func<string, string>? spell = null,
        ConstantNames? names = null)
    {
        var parameters = function.Parameters.ToList();
        var arguments = TryBindArguments(parameters, call, out rejection);
        return arguments is null ? null : TryBuildSubstitutions(parameters, arguments, call, out rejection, spell, names ?? ConstantNames.None);
    }

    /// <summary>
    /// The arguments the call supplies, by parameter, or null with the diagnostic that rejects the call's shape: an
    /// argument that is extra, unknown, given twice or positional after a named one, none for a parameter without a
    /// default, or one passed by ref or not against its parameter. Defaults are not bound, so a call is judged by what
    /// it writes.
    /// </summary>
    internal static IReadOnlyDictionary<string, ExpressionSyntax>? TryBindCallShape(
        FunctionSyntax function,
        FunctionCall call,
        out Diagnostic? rejection) =>
        TryBindCallShape(function.Parameters.ToList(), call, out rejection);

    /// <summary>The same over a parameter list, such as an interface member's or a function's past its receiver.</summary>
    internal static IReadOnlyDictionary<string, ExpressionSyntax>? TryBindCallShape(
        IReadOnlyList<ParameterSyntax> parameters,
        FunctionCall call,
        out Diagnostic? rejection)
    {
        var arguments = TryBindArguments(parameters, call, out rejection);
        for (var index = 0; arguments is not null && index < parameters.Count; index++)
        {
            rejection = ShapeRejection(parameters[index], index, arguments, call.Name, call.Span);
            if (rejection is not null)
            {
                return null;
            }
        }

        return arguments;
    }

    internal static IReadOnlyDictionary<string, ExpressionSyntax> BindSuppliedArguments(
        FunctionSyntax function,
        FunctionCall call) =>
        BindArguments(function.Parameters.ToList(), call);

    /// <summary>
    /// The arguments the call supplies, by parameter, or null with the diagnostic that rejects the call.
    /// </summary>
    internal static IReadOnlyDictionary<string, ExpressionSyntax>? TryBindSuppliedArguments(
        FunctionSyntax function,
        FunctionCall call,
        out Diagnostic? rejection) =>
        TryBindArguments(function.Parameters.ToList(), call, out rejection);

    /// <summary>The name and the parameters of a function or of an interface's member.</summary>
    internal static (string Name, IReadOnlyList<ParameterSyntax> Parameters) Signature(Syntax callee) => callee is InterfaceMethodSyntax member
        ? (member.Name, member.Parameters.ToList())
        : (((FunctionSyntax)callee).Name, ((FunctionSyntax)callee).Parameters.ToList());

    /// <summary>
    /// The arguments the call supplies, by parameter, over a parameter list, such as an interface member's or a
    /// function's past its receiver; null where they do not bind.
    /// </summary>
    internal static IReadOnlyDictionary<string, ExpressionSyntax>? TryBindSuppliedArguments(
        IReadOnlyList<ParameterSyntax> parameters,
        FunctionCall call) =>
        TryBindArguments(parameters, call, out _);

    internal static IReadOnlyDictionary<string, ExpressionSyntax> BindParametersPreservingIndexedRefEvaluation(
        FunctionSyntax function,
        FunctionCall call,
        Func<string, string>? spell,
        ConstantNames names)
    {
        var parameters = function.Parameters.ToList();
        var suppliedArguments = BindArguments(parameters, call);
        var defaultArguments = new Dictionary<string, ExpressionSyntax>(suppliedArguments, StringComparer.Ordinal);
        for (var index = 0; index < parameters.Count; index++)
        {
            var parameter = parameters[index];
            if (!suppliedArguments.TryGetValue(parameter.Name, out var argument)
                || argument is not RefArgumentSyntax refArgument
                || !TrySplitSelectedElement(refArgument.Target, out var indexed, out var members)
                || !NeedsIndexCapture(indexed))
            {
                continue;
            }

            defaultArguments[parameter.Name] = new RefArgumentSyntax(
                WithMembers(
                    indexed.WithIndex(new IdentifierSyntax($"{PendingElementIndexCapturePrefix}{index}")),
                    members));
        }

        var substitutions = BuildSubstitutions(
                parameters,
                defaultArguments,
                call,
                spell,
                names)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        for (var index = 0; index < parameters.Count; index++)
        {
            var parameter = parameters[index];
            if (!suppliedArguments.ContainsKey(parameter.Name))
            {
                continue;
            }

            substitutions[parameter.Name] = ArgumentFor(
                parameter,
                index,
                suppliedArguments,
                call,
                substitutions,
                names);
        }

        return substitutions;
    }

    private static IReadOnlyDictionary<string, ExpressionSyntax> BuildSubstitutions(
        IReadOnlyList<ParameterSyntax> parameters,
        IReadOnlyDictionary<string, ExpressionSyntax> arguments,
        FunctionCall call,
        Func<string, string>? spell,
        ConstantNames names,
        bool keepSpans = false) =>
        TryBuildSubstitutions(parameters, arguments, call, out var rejection, spell, names, keepSpans)
        ?? throw new CompilerDiagnosticException(rejection!);

    private static IReadOnlyDictionary<string, ExpressionSyntax>? TryBuildSubstitutions(
        IReadOnlyList<ParameterSyntax> parameters,
        IReadOnlyDictionary<string, ExpressionSyntax> arguments,
        FunctionCall call,
        out Diagnostic? rejection,
        Func<string, string>? spell,
        ConstantNames names,
        bool keepSpans = false)
    {
        rejection = null;
        var substitutions = new ExpansionSubstitutions { KeepsSpans = keepSpans };
        for (var index = 0; index < parameters.Count; index++)
        {
            var parameter = parameters[index];
            if (parameter.DefaultValue.HasValue)
            {
                string? unavailableReference = null;
                for (var j = index; j < parameters.Count; j++)
                {
                    if (ReadCount.Mentions(parameter.DefaultValue.Value, parameters[j].Name))
                    {
                        unavailableReference = parameters[j].Name;
                        break;
                    }
                }

                if (unavailableReference is not null)
                {
                    rejection = Diagnostics.At(
                        parameter.DefaultValue.Value.Span,
                        DiagnosticCodes.FunctionContractViolation,
                        $"Helper '{spell?.Invoke(call.Name) ?? call.Name}' parameter '{parameter.Name}' default value cannot reference parameter '{unavailableReference}' before it is available.");
                    return null;
                }
            }

            var argument = TryArgumentFor(
                parameter,
                index,
                arguments,
                call,
                substitutions,
                names,
                out rejection);
            if (argument is null)
            {
                return null;
            }

            substitutions.Add(parameter.Name, argument);
        }

        return substitutions;
    }

    // An element of a fixed array that a call selects through a runtime index, passed with ref, as
    // the receiver or to a parameter that takes it whole, is selected once, when the call starts:
    // the index is evaluated into compiler-owned fixed storage that the body only reads, so a write
    // to the index inside the body does not move the body to another element (#1272). A single
    // expression keeps a by-value element in place, and a built-in scalar parameter keeps reading
    // the element where the body names it.
    private static IReadOnlyList<(int Slot, DeclarationSyntax Index)> CaptureIndexedRefArguments(
        string helper,
        IReadOnlyList<ParameterSyntax> parameters,
        FunctionCall call,
        IDictionary<string, ExpressionSyntax> arguments,
        bool captureByValueElements,
        Func<string, string>? spell,
        int? callSiteOrdinal,
        ConstantNames names)
    {
        List<(int, DeclarationSyntax)>? captures = null;
        HashSet<string>? namesInArguments = null;

        // An argument may name the capture this call makes for another parameter before it exists,
        // as a default that reads a ref element does; it is renamed to the capture once named.
        Dictionary<string, ExpressionSyntax>? pendingCaptures = null;

        foreach (var (parameterIndex, _, _) in ArgumentBinding.Slots(parameters.Select(p => p.Name).ToArray(), call.Parameters.ToList()))
        {
            var parameterName = parameters[parameterIndex].Name;
            var argument = arguments[parameterName];
            var isRef = argument is RefArgumentSyntax;
            var selected = argument switch
            {
                RefArgumentSyntax refArgument => refArgument.Target,
                _ when captureByValueElements && SelectsAggregate(parameters[parameterIndex]) => argument,
                _ => null,
            };
            if (selected is null || !TrySplitSelectedElement(selected, out var indexed, out var members))
            {
                continue;
            }

            // A constant index or one a caller already captured stays fixed for the call, and an
            // argument that names this parameter's pending capture reads it instead.
            if (!NeedsIndexCapture(indexed))
            {
                (pendingCaptures ??= new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal))[$"{PendingElementIndexCapturePrefix}{parameterIndex}"] = indexed.Index;
                continue;
            }

            if (namesInArguments is null)
            {
                namesInArguments = new HashSet<string>(StringComparer.Ordinal);
                foreach (var arg in call.Parameters)
                {
                    namesInArguments.UnionWith(ReadCount.RootsIn(arg));
                }
            }

            var captureName = callSiteOrdinal.HasValue
                ? $"{ElementIndexCapturePrefix}{callSiteOrdinal.Value}_{parameterIndex}"
                : $"{ElementIndexCapturePrefix}{parameterIndex}";
            // A nested call may forward an element its caller captured under the same name; the
            // new capture must shadow no name an argument reads.
            if (namesInArguments.Contains(captureName))
            {
                var suffix = 1;
                while (namesInArguments.Contains($"{captureName}_{suffix}"))
                {
                    suffix++;
                }

                captureName = $"{captureName}_{suffix}";
            }

            var (capture, captured) = CaptureElementIndex(
                indexed,
                members,
                captureName,
                new(
                    ExpressionSourceText.Write(selected),
                    $"index of the element passed to '{spell?.Invoke(helper) ?? helper}', fixed for the call",
                    selected.Span,
                    helper));
            (captures ??= []).Add((parameterIndex, capture));
            arguments[parameterName] = isRef ? new RefArgumentSyntax(captured) : captured;
            (pendingCaptures ??= new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal))[$"{PendingElementIndexCapturePrefix}{parameterIndex}"] = new IdentifierSyntax(captureName).Reads(capture.CompilerStorage);
        }

        if (pendingCaptures is { Count: > 0 })
        {
            foreach (var name in arguments.Keys.ToList())
            {
                arguments[name] = Substitute(arguments[name], pendingCaptures, origins: null, names);
            }
        }

        return captures ?? (IReadOnlyList<(int, DeclarationSyntax)>)[];
    }

    // The names ref locals stand for their targets with. Only they may stand for an element where a name is
    // written, as in `e++`: a by-value parameter given an element keeps being rejected there.
    private sealed class AliasSubstitutions(IEnumerable<KeyValuePair<string, ExpressionSyntax>> targets)
        : Dictionary<string, ExpressionSyntax>(targets, StringComparer.Ordinal);

    // The statement with every use of the ref local name replaced by its target.
    internal static StatementSyntax SubstituteAlias(StatementSyntax statement, string name, ExpressionSyntax target, ConstantNames names) =>
        Substitute(new Substitution(new AliasSubstitutions([new(name, target)]), names: names), statement);

    // The expression with every use of each name that stands for storage, as a ref local does, replaced by that storage.
    internal static ExpressionSyntax SubstituteAliases(ExpressionSyntax expression, IReadOnlyDictionary<string, ExpressionSyntax> targets, ConstantNames names) =>
        Substitute(new Substitution(new AliasSubstitutions(targets), names: names), expression);

    // The block with each local it declares renamed, except those in preservedDeclarationNames, together
    // with their uses, and each new name of a local its author declared with the name it replaced; name is made part
    // of the new names. A local the compiler declared is renamed too, but is not among those returned: no author wrote it.
    internal static (BlockSyntax Block, IReadOnlyDictionary<string, string> Renamed) RenameLocals(
        BlockSyntax block, string name, IReadOnlySet<string> preservedDeclarationNames, ConstantNames names) =>
        LocalBindingRenamer.Rename(block, name, preservedDeclarationNames, names);

    // A constant index or one already captured stays fixed where it is.
    internal static bool NeedsIndexCapture(IndexExpressionSyntax indexed) =>
        indexed.Index is not ConstantSyntax && !SelectedElementAnalysis.ReadsCapture(indexed.Index);

    // Evaluates the runtime index of a selected element once, into a compiler-owned byte named
    // captureName, and gives the element read through that byte, whose index reads the capture
    // (CompilerStorageOrigin.SelectsElement). The calls that pass an element with ref and the ref
    // locals that name one both capture it this way.
    internal static (DeclarationSyntax Capture, ExpressionSyntax Selected) CaptureElementIndex(
        IndexExpressionSyntax indexed,
        IReadOnlyList<MemberAccessSyntax> members,
        string captureName,
        CompilerStorageOrigin origin)
    {
        var index = new IdentifierSyntax(captureName);
        var element = indexed.WithIndex(index);
        var storage = origin with { Element = element, SelectsElement = true };
        index.Reads(storage);
        return (new DeclarationSyntax(ElementIndexType, captureName, Maybe.From(indexed.Index)) { CompilerStorage = storage },
            WithMembers(element, members));
    }

    // The element an argument selects: an indexed element (slots[i]) or a field of one reached
    // through members (slots[i].motion, #1311), split into the element and the accesses of those
    // members, the element's first.
    internal static bool TrySplitSelectedElement(
        ExpressionSyntax expression,
        out IndexExpressionSyntax element,
        out IReadOnlyList<MemberAccessSyntax> members)
    {
        var path = new List<MemberAccessSyntax>();
        while (expression is MemberAccessSyntax memberAccess)
        {
            path.Insert(0, memberAccess);
            expression = memberAccess.Target;
        }

        members = path;
        if (expression is IndexExpressionSyntax index)
        {
            element = index;
            return true;
        }

        element = null!;
        return false;
    }

    // The type a selected element's index is held at, in a capture and in a shared body's slot.
    internal const string ElementIndexType = "u8";

    // The same members of another element.
    internal static ExpressionSyntax WithMembers(ExpressionSyntax element, IReadOnlyList<MemberAccessSyntax> members) =>
        members.Aggregate(element, (target, member) => member.With(target));

    // A receiver, or a parameter of any type but a built-in scalar, takes an element as a whole:
    // the body may read its members, pass it on, compare it or copy it. An enum or a one-byte union
    // parameter is taken whole too, which only fixes the index for the call. A built-in scalar
    // parameter takes the element's value and keeps reading it where the body names it.
    private static bool SelectsAggregate(ParameterSyntax parameter) =>
        parameter.IsReceiver || parameter.ArrayLength.HasValue || !LetTypeInference.IsScalarType(parameter.Type);

    internal const string ElementIndexCapturePrefix = "$indexed_ref_";

    // The name an argument uses for the capture that the same call makes for parameter N.
    private const string PendingElementIndexCapturePrefix = "$indexed_ref_pending_";

    // The prefix of the fresh name an expanded helper's own declarations take.
    private const string LocalBindingPrefix = "$substitution_";

    /// <summary>
    /// The roots of the names that <paramref name="functions"/> use without binding them: what is
    /// left of a body's identifiers after the renaming an expansion applies, other than its
    /// parameters. Binding is lexical, so these are the globals, constants and types a body names,
    /// which it reads and writes wherever it is expanded.
    /// </summary>
    internal static IReadOnlySet<string> FreelyNamedRoots(IEnumerable<FunctionSyntax> functions, ConstantNames names)
    {
        var free = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in functions)
        {
            var parameters = function.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
            var (block, bound) = LocalBindingRenamer.Bound(function, names);
            free.UnionWith(ReadCount.RootsIn(block).Where(root => !parameters.Contains(root) && !bound.Contains(root)));
        }

        return free;
    }

    // The first name of a target's storage name (`A::arr[5]`, #2834); an identifier is one name and is never split.
    internal static string RootOf(string path)
    {
        var end = path.IndexOfAny(['.', '[']);
        return end < 0 ? path : path[..end];
    }

    private static Dictionary<string, ExpressionSyntax> BindArguments(
        IReadOnlyList<ParameterSyntax> parameters,
        FunctionCall call) =>
        TryBindArguments(parameters, call, out var rejection) ?? throw new CompilerDiagnosticException(rejection!);

    private static Dictionary<string, ExpressionSyntax>? TryBindArguments(
        IReadOnlyList<ParameterSyntax> parameters,
        FunctionCall call,
        out Diagnostic? rejection) =>
        TryBindArguments(parameters, call.Parameters, call.Name, out rejection);

    /// <summary>
    /// Why a parameter list does not take the arguments of a call of <paramref name="function"/>, as its message names
    /// it: an argument that is extra, unknown, given twice or positional after a named one, or passed by ref or not
    /// against its parameter, at that argument, or none for a parameter without a default, at the call; null when it
    /// takes them. The bind judges each call it names by it, and argument binding after it binds by the same rule.
    /// </summary>
    internal static Diagnostic? ArgumentShapeRejection(
        IReadOnlyList<ParameterSyntax> parameters,
        IEnumerable<ExpressionSyntax> arguments,
        string function,
        SourceSpan call)
    {
        var supplied = TryBindArguments(parameters, arguments, function, out var rejection);
        return rejection ?? parameters.Select((parameter, index) => ShapeRejection(parameter, index, supplied!, function, call))
            .FirstOrDefault(refused => refused is not null);
    }

    private static Dictionary<string, ExpressionSyntax>? TryBindArguments(
        IReadOnlyList<ParameterSyntax> parameters,
        IEnumerable<ExpressionSyntax> supplied,
        string function,
        out Diagnostic? rejection)
    {
        rejection = null;
        var arguments = new Dictionary<string, ExpressionSyntax>(parameters.Count, StringComparer.Ordinal);
        var positionalIndex = 0;
        var namedArgumentSeen = false;

        foreach (var argument in supplied)
        {
            if (argument is NamedArgumentSyntax namedArgument)
            {
                namedArgumentSeen = true;
                var found = false;
                for (var i = 0; i < parameters.Count; i++)
                {
                    if (parameters[i].Name == namedArgument.Name)
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    rejection = Diagnostics.At(namedArgument.Span, DiagnosticCodes.CallArgumentMismatch, $"Call '{function}' has no parameter named '{namedArgument.Name}'.");
                    return null;
                }

                if (!arguments.TryAdd(namedArgument.Name, namedArgument.Expression))
                {
                    rejection = Diagnostics.At(namedArgument.Span, DiagnosticCodes.CallArgumentMismatch, $"Call '{function}' supplies parameter '{namedArgument.Name}' more than once.");
                    return null;
                }

                continue;
            }

            if (namedArgumentSeen)
            {
                rejection = Diagnostics.At(argument.Span, DiagnosticCodes.CallArgumentMismatch, $"Call '{function}' cannot use positional arguments after named arguments.");
                return null;
            }

            if (positionalIndex >= parameters.Count)
            {
                rejection = Diagnostics.At(argument.Span, DiagnosticCodes.CallArgumentMismatch, $"Expected at most {parameters.Count} argument(s) for '{function}', but got {supplied.Count()}.");
                return null;
            }

            arguments.Add(parameters[positionalIndex].Name, argument);
            positionalIndex++;
        }

        return arguments;
    }

    // Why a parameter does not take what the call supplies for it: an argument passed by ref or not against it, or none
    // for a parameter without a default; null when it takes it.
    private static Diagnostic? ShapeRejection(
        ParameterSyntax parameter,
        int index,
        IReadOnlyDictionary<string, ExpressionSyntax> arguments,
        string function,
        SourceSpan call)
    {
        if (arguments.TryGetValue(parameter.Name, out var argument))
        {
            var expected = parameter.IsRef ? $"ref {parameter.Name}" : parameter.Name;
            return parameter.IsRef == argument is RefArgumentSyntax
                ? null
                : Diagnostics.At(
                    argument.Span,
                    DiagnosticCodes.FixedAggregateRefViolation,
                    parameter.IsRef
                        ? $"Helper '{function}' parameter '{parameter.Name}' requires argument '{expected}'."
                        : $"Helper '{function}' parameter '{parameter.Name}' does not accept ref; pass '{expected}' without ref.");
        }

        return parameter.DefaultValue.HasValue
            ? null
            : Diagnostics.At(call, DiagnosticCodes.CallArgumentMismatch, $"Expected argument {index + 1} for '{function}' because parameter '{parameter.Name}' has no default value.");
    }

    private static ExpressionSyntax ArgumentFor(
        ParameterSyntax parameter,
        int index,
        IReadOnlyDictionary<string, ExpressionSyntax> arguments,
        FunctionCall call,
        IReadOnlyDictionary<string, ExpressionSyntax> substitutions,
        ConstantNames names) =>
        TryArgumentFor(parameter, index, arguments, call, substitutions, names, out var rejection)
        ?? throw new CompilerDiagnosticException(rejection!);

    private static ExpressionSyntax? TryArgumentFor(
        ParameterSyntax parameter,
        int index,
        IReadOnlyDictionary<string, ExpressionSyntax> arguments,
        FunctionCall call,
        IReadOnlyDictionary<string, ExpressionSyntax> substitutions,
        ConstantNames names,
        out Diagnostic? rejection)
    {
        rejection = ShapeRejection(parameter, index, arguments, call.Name, call.Span);
        if (rejection is not null)
        {
            return null;
        }

        if (arguments.TryGetValue(parameter.Name, out var argument))
        {
            return argument is RefArgumentSyntax refArgument ? refArgument.Target : argument;
        }

        // A default is written in the callee's declaration, not at the call: it keeps its own spans. When the arguments
        // bound so far do not fit it, the call is rejected with the diagnostic the substitution gives.
        return TrySubstitute(
            new Substitution(new ExpansionSubstitutions(substitutions) { KeepsSpans = true }, names: names, foldAll: true),
            parameter.DefaultValue.Value,
            out rejection);
    }

    // The block with each name's uses replaced by its value. The block is the expansion's own and is not placed, so the
    // statements it holds are written at the call when they have no place of their own.
    private static BlockSyntax Substitute(
        BlockSyntax block,
        IReadOnlyDictionary<string, ExpressionSyntax> substitutions,
        IDictionary<FunctionCall, FunctionCall>? origins,
        ConstantNames names) =>
        new(Substitute(new Substitution(substitutions, origins, names), block).Statements);

    /// <summary>
    /// The expression with each name the substitutions hold replaced by its value, as an expansion substitutes a
    /// parameter; what that makes constant is folded with <paramref name="names"/>, the bind's of a program not yet folded
    /// (#4048), or with none once it is folded.
    /// </summary>
    internal static ExpressionSyntax Substitute(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, ExpressionSyntax> substitutions,
        IDictionary<FunctionCall, FunctionCall>? origins,
        ConstantNames names) =>
        Substitute(new Substitution(substitutions, origins, names), expression);

    // The node rewritten by the substitution, which throws the diagnostic that rejects it.
    private static T Substitute<T>(Substitution substitution, T node) where T : class, ISyntax =>
        TrySubstitute(substitution, node, out var rejection) ?? throw new CompilerDiagnosticException(rejection!);

    // The node rewritten by the substitution, or null with the diagnostic that rejects it: a value that cannot stand
    // where its name is used.
    private static T? TrySubstitute<T>(Substitution substitution, T node, out Diagnostic? rejection) where T : class, ISyntax
    {
        var rewritten = node is ExpressionSyntax expression
            ? (T)(ISyntax)substitution.RewriteExpression(expression, out _, selectArms: substitution.FoldAll).Node
            : (T)substitution.Rewrite(node);
        rejection = substitution.Rejection;
        return rejection is null ? rewritten : null;
    }

    /// <summary>
    /// Maps a call that a copy of a body builds from the call written to the call of the function's declaration it comes
    /// from (#2920): the written call's own origin when it is a copy itself, else the written call. A call the copy keeps
    /// as it is needs no entry.
    /// </summary>
    internal static void RecordOrigin(IDictionary<FunctionCall, FunctionCall>? origins, ISyntax written, ISyntax copy)
    {
        if (origins is not null && written is FunctionCall call && copy is FunctionCall built && !ReferenceEquals(built, call))
        {
            origins[built] = origins.TryGetValue(call, out var origin) ? origin : call;
        }
    }

    // Replaces each use of a name with its value: a parameter's argument, a ref local's target or a local's new name.
    // What it makes constant is folded bottom-up in this single pass through ConstantFolder's single-step evaluators,
    // reading names (the bind's while the program is not folded (#4048), none once it is), with call/write effects
    // tracked from FunctionEffects.IsCallOrWrite as each node is placed.
    private class Substitution(
        IReadOnlyDictionary<string, ExpressionSyntax> substitutions,
        IDictionary<FunctionCall, FunctionCall>? origins = null,
        ConstantNames? names = null,
        bool foldAll = false) : SyntaxRewriter
    {
        protected readonly ConstantNames names = names ?? ConstantNames.None;
        private readonly bool foldAll = foldAll;
        private Dictionary<string, (ConstantValue? Value, bool HasEffects)>? argumentInfo;
        private bool subtreeHasEffects;

        protected virtual IReadOnlyDictionary<string, ExpressionSyntax> Substitutions => substitutions;

        public bool FoldAll => foldAll;

        // The first value found that cannot stand where its name is used. The rewrite leaves that use as written and
        // goes on, so it ends normally; its result is not used.
        public Diagnostic? Rejection { get; private set; }

        private bool Aliases => Substitutions is AliasSubstitutions;

        // An expansion located at its call copies every node it keeps from the helper's body without its span, so
        // that AtCall writes it at the call and the shared definition is never marked.
        private bool Relocates => Substitutions is ExpansionSubstitutions { KeepsSpans: false };

        // Elsewhere a node the substitution rebuilds is written where the one it replaces is. A value is placed where
        // its name is used (RewriteIdentifierCore). The node placed is the one the copy holds, so a call's origin is
        // mapped here: a call an earlier rewrite of the same copy built keeps the declaration's call it comes from.
        protected override ISyntax Place(ISyntax rewritten, ISyntax original)
        {
            var placed = !Relocates ? base.Place(rewritten, original)
                : original is IdentifierSyntax use && Substitutions.ContainsKey(use.Identifier) || rewritten is not Syntax node ? rewritten
                : original is CastSyntax && node is CastSyntax { Expression.ArgumentPosition: not null } cast
                    ? cast.WithoutSpan().From(cast.Expression)
                    : node.WithoutSpan();
            subtreeHasEffects |= FunctionEffects.IsCallOrWrite(placed);
            RecordOrigin(origins, original, placed);
            return placed;
        }

        public ConstantFolder.FoldedNode RewriteExpression(ExpressionSyntax expression, out bool hasEffects, bool selectArms = false)
        {
            var outerEffects = subtreeHasEffects;
            subtreeHasEffects = false;
            ConstantFolder.FoldedNode result;
            if (TryRewriteExpressionCore(expression, selectArms, out var core))
            {
                var placed = (ExpressionSyntax)Place(core.Node, expression);
                result = ReferenceEquals(placed, core.Node) ? core : core with { Node = placed };
            }
            else
            {
                result = new((ExpressionSyntax)Rewrite(expression), IsConstant: false);
            }

            hasEffects = subtreeHasEffects;
            subtreeHasEffects = outerEffects || hasEffects;
            return result;
        }

        private bool TryRewriteExpressionCore(ExpressionSyntax expression, bool selectArms, out ConstantFolder.FoldedNode result)
        {
            switch (expression)
            {
                case ConstantSyntax:
                    result = ConstantFolder.FoldLeafStep(expression, names, fold: foldAll);
                    return true;
                case IdentifierSyntax identifier:
                    result = RewriteIdentifierCore(identifier);
                    return true;
                case MemberAccessSyntax memberAccess:
                    result = RewriteMemberAccessCore(memberAccess, selectArms);
                    return true;
                case IndexExpressionSyntax indexExpression:
                    result = RewriteIndexCore(indexExpression, selectArms);
                    return true;
                case SizeOfSyntax or OffsetOfSyntax:
                    result = ConstantFolder.FoldLeafStep(expression, names, fold: foldAll);
                    return true;
                case CountOfSyntax countOf:
                    result = RewriteCountOfCore(countOf);
                    return true;
                case CastSyntax cast:
                    result = RewriteCastCore(cast, selectArms);
                    return true;
                case UnaryExpressionSyntax unary:
                    result = RewriteUnaryCore(unary);
                    return true;
                case BinaryExpressionSyntax binary:
                    result = RewriteBinaryCore(binary);
                    return true;
                case ConditionalExpressionSyntax conditional:
                    result = RewriteConditionalCore(conditional, selectArms);
                    return true;
                case SwitchExpressionSyntax switchExpression:
                    result = RewriteSwitchCore(switchExpression, selectArms);
                    return true;
                default:
                    result = default;
                    return false;
            }
        }

        protected virtual ConstantFolder.FoldedNode RewriteIdentifierCore(IdentifierSyntax node)
        {
            if (!Substitutions.TryGetValue(node.Identifier, out var value))
            {
                return ConstantFolder.FoldLeafStep(node, names, fold: foldAll);
            }

            var result = Aliases || value.Span.Document is null ? value.WithoutSpan() : value;
            if (value is ConstantSyntax)
            {
                return new(result, IsConstant: true);
            }

            if (value is IdentifierSyntax id)
            {
                var leaf = ConstantFolder.FoldLeafStep(id, names, fold: foldAll);
                return ReferenceEquals(leaf.Node, id) ? leaf with { Node = result } : leaf;
            }

            if (value is CastSyntax { Expression: ConstantSyntax } cast && ConstantEvaluator.IsIntegerType(cast.Type))
            {
                return new(result, IsConstant: true);
            }

            var info = InspectSubstitutedArgument(node.Identifier, value);
            if (info.HasEffects)
            {
                subtreeHasEffects = true;
            }

            return new(result, info.Value is not null, info.Value);
        }

        private (ConstantValue? Value, bool HasEffects) InspectSubstitutedArgument(string parameter, ExpressionSyntax value)
        {
            if (argumentInfo is not null && argumentInfo.TryGetValue(parameter, out var cached))
            {
                return cached;
            }

            var constant = ConstantEvaluator.ValueOf(value, names);
            var effects = constant is null && !FunctionEffects.OfNoFunction.WritesNothing(value);
            var computed = (constant, effects);
            // LocalBindingRenamer only binds IdentifierSyntax, so non-trivial arguments belong to a fixed map.
            (argumentInfo ??= new Dictionary<string, (ConstantValue?, bool)>(StringComparer.Ordinal))[parameter] = computed;
            return computed;
        }

        // A value is shared by every use of its name, so it is never marked in place: an alias, which stands for its
        // target where the use is written, and a value with no span of its own are substituted as a copy located at
        // the use, or at the call when the expansion is. A value with its own span, such as a helper's argument, keeps it.
        protected override ExpressionSyntax RewriteIdentifierValue(IdentifierSyntax node) => RewriteIdentifierCore(node).Node;

        protected override LValue RewriteIdentifierTarget(IdentifierLValue node)
        {
            if (!Substitutions.TryGetValue(node.Identifier, out var value))
            {
                return node;
            }

            return CastSyntax.AsWritten(value) switch
            {
                IdentifierSyntax replacement => new IdentifierLValue(replacement.Identifier),
                MemberAccessSyntax replacement => new MemberAccessLValue(replacement),
                IndexExpressionSyntax replacement when Aliases => replacement.Target(),
                _ => Reject(node, Diagnostics.At(
                    value.Span,
                    DiagnosticCodes.CallArgumentMismatch,
                    $"Parameter '{node.Identifier}' must bind to an assignable identifier or field when used as an lvalue.")),
            };
        }

        // A string has no storage, so once an expansion gives each string parameter its argument, every comparison of
        // strings is a constant (#2978): it is written as its value, which every target reads as any constant condition.
        // An operation the arguments make constant is its value, as the fold writes it, so the target meets the constant
        // an argument written untyped gave before it took its parameter's type (#3418).
        protected override ExpressionSyntax RewriteBinaryExpressionValue(BinaryExpressionSyntax node) => RewriteBinaryCore(node).Node;

        private ConstantFolder.FoldedNode RewriteBinaryCore(BinaryExpressionSyntax node)
        {
            var left = RewriteExpression(node.Left, out var leftEffects, selectArms: true);
            var right = RewriteExpression(node.Right, out var rightEffects, selectArms: true);
            var myEffects = leftEffects || rightEffects;
            var rewritten = ReferenceEquals(left.Node, node.Left) && ReferenceEquals(right.Node, node.Right)
                ? node
                : node.With(left.Node, right.Node);

            // A comparison of two values compares them at any width, so it takes the arguments it compares as written, as it
            // would without the helper: an implicit conversion (#3418) stays where an operand computes, since the comparison's
            // type is where the operation computes (docs/RetroSharp.Language.md).
            if (rewritten.Operator.Symbol is "==" or "!=" or "<" or "<=" or ">" or ">=")
            {
                var unwrappedLeft = CastSyntax.AsWritten(rewritten.Left);
                var unwrappedRight = CastSyntax.AsWritten(rewritten.Right);
                if (!ReferenceEquals(unwrappedLeft, rewritten.Left) || !ReferenceEquals(unwrappedRight, rewritten.Right))
                {
                    var candidateLeftVal = ReferenceEquals(unwrappedLeft, rewritten.Left)
                        ? left.Resolve(names)
                        : ConstantEvaluator.ValueOf(unwrappedLeft, names);
                    var candidateRightVal = ReferenceEquals(unwrappedRight, rewritten.Right)
                        ? right.Resolve(names)
                        : ConstantEvaluator.ValueOf(unwrappedRight, names);
                    if (IsValue(unwrappedLeft, candidateLeftVal) && IsValue(unwrappedRight, candidateRightVal))
                    {
                        rewritten = rewritten.With(unwrappedLeft, unwrappedRight);
                        left = new(unwrappedLeft, candidateLeftVal is not null, candidateLeftVal);
                        right = new(unwrappedRight, candidateRightVal is not null, candidateRightVal);
                    }
                }
            }

            var fold = (foldAll || !ReferenceEquals(node, rewritten)) && !myEffects;
            return ConstantFolder.FoldBinaryStep(rewritten, left, right, names, fold);
        }

        protected override ExpressionSyntax RewriteUnaryExpressionValue(UnaryExpressionSyntax node) => RewriteUnaryCore(node).Node;

        private ConstantFolder.FoldedNode RewriteUnaryCore(UnaryExpressionSyntax node)
        {
            var operand = RewriteExpression(node.Operand, out var operandEffects, selectArms: true);
            var rewritten = ReferenceEquals(operand.Node, node.Operand) ? node : new UnaryExpressionSyntax(node.OperatorSymbol, operand.Node);
            var fold = (foldAll || !ReferenceEquals(node, rewritten)) && !operandEffects;
            return ConstantFolder.FoldUnaryStep(rewritten, operand, names, fold);
        }

        protected override ExpressionSyntax RewriteConditionalExpressionValue(ConditionalExpressionSyntax node) => RewriteConditionalCore(node, selectArms: foldAll).Node;

        private ConstantFolder.FoldedNode RewriteConditionalCore(ConditionalExpressionSyntax node, bool selectArms)
        {
            var condition = RewriteExpression(node.Condition, out var condEffects, selectArms);
            var whenTrue = RewriteExpression(node.WhenTrue, out var trueEffects, selectArms);
            var whenFalse = RewriteExpression(node.WhenFalse, out var falseEffects, selectArms);
            var myEffects = condEffects || trueEffects || falseEffects;
            var rewritten = ReferenceEquals(condition.Node, node.Condition)
                            && ReferenceEquals(whenTrue.Node, node.WhenTrue)
                            && ReferenceEquals(whenFalse.Node, node.WhenFalse)
                ? node
                : node.With(condition.Node, whenTrue.Node, whenFalse.Node);
            var fold = (foldAll || (selectArms && !ReferenceEquals(node, rewritten))) && !myEffects;
            return ConstantFolder.FoldConditionalStep(rewritten, condition, whenTrue, whenFalse, names, out _, fold, selectArm: fold);
        }

        protected override ExpressionSyntax RewriteSwitchExpressionValue(SwitchExpressionSyntax node) => RewriteSwitchCore(node, selectArms: foldAll).Node;

        private ConstantFolder.FoldedNode RewriteSwitchCore(SwitchExpressionSyntax node, bool selectArms)
        {
            var outerEffects = subtreeHasEffects;
            subtreeHasEffects = false;
            var rewritten = base.RewriteSwitchExpression(node);
            var myEffects = subtreeHasEffects;
            subtreeHasEffects = outerEffects || myEffects;
            if ((foldAll || (selectArms && !ReferenceEquals(node, rewritten))) && !myEffects
                && !rewritten.Arms.Any(arm => arm.Patterns.Any(pattern => pattern.TypePattern.HasValue)))
            {
                return RewriteExpression(SwitchExpressionLowerer.Lower(rewritten), out _, selectArms: true);
            }

            return new(rewritten, IsConstant: false);
        }

        protected override CastSyntax RewriteCast(CastSyntax node) => (CastSyntax)RewriteCastCore(node, selectArms: foldAll).Node;

        private ConstantFolder.FoldedNode RewriteCastCore(CastSyntax node, bool selectArms)
        {
            var inner = RewriteExpression(node.Expression, out _, selectArms);
            var rewritten = ReferenceEquals(inner.Node, node.Expression) ? node : node.With(inner.Node);
            return ConstantFolder.FoldCastStep(rewritten, inner, names);
        }

        protected override ExpressionSyntax RewriteMemberAccessValue(MemberAccessSyntax node) => RewriteMemberAccessCore(node, selectArms: foldAll).Node;

        private ConstantFolder.FoldedNode RewriteMemberAccessCore(MemberAccessSyntax node, bool selectArms)
        {
            var target = RewriteExpression(node.Target, out var targetEffects, selectArms);
            var rewritten = ReferenceEquals(target.Node, node.Target) ? node : node.With(target.Node).From(node);
            return ConstantFolder.FoldLeafStep(rewritten, names, fold: foldAll && !targetEffects);
        }

        protected override ExpressionSyntax RewriteIndexExpressionValue(IndexExpressionSyntax node) => RewriteIndexCore(node, selectArms: foldAll).Node;

        private ConstantFolder.FoldedNode RewriteIndexCore(IndexExpressionSyntax node, bool selectArms)
        {
            var array = Path(node.Base);
            var index = Indexed(RewriteExpression(node.Index, out var indexEffects, selectArms));
            var rewritten = ReferenceEquals(array, node.Base) && ReferenceEquals(index.Node, node.Index) ? node : node.With(array, index.Node);
            return ConstantFolder.FoldElementStep(rewritten, index, names, fold: foldAll && !indexEffects);
        }

        protected override SizeOfSyntax RewriteSizeOf(SizeOfSyntax node) => node;

        protected override OffsetOfSyntax RewriteOffsetOf(OffsetOfSyntax node) => node;

        protected override CountOfSyntax RewriteCountOf(CountOfSyntax node) => (CountOfSyntax)RewriteCountOfCore(node).Node;

        private ConstantFolder.FoldedNode RewriteCountOfCore(CountOfSyntax node)
        {
            var array = Path(node.Base);
            var rewritten = ReferenceEquals(array, node.Base) ? node : new CountOfSyntax(array).Rebuilt(node);
            return ConstantFolder.FoldLeafStep(rewritten, names, fold: foldAll);
        }

        // An element's index reads the argument for its value alone, so it takes one that is a value as written.
        private ConstantFolder.FoldedNode Indexed(ConstantFolder.FoldedNode rewritten)
        {
            var unwrapped = CastSyntax.AsWritten(rewritten.Node);
            if (ReferenceEquals(unwrapped, rewritten.Node))
            {
                return rewritten;
            }

            var unwrappedVal = ConstantEvaluator.ValueOf(unwrapped, names);
            return IsValue(unwrapped, unwrappedVal)
                ? new(unwrapped, unwrappedVal is not null, unwrappedVal)
                : rewritten;
        }

        // Whether the expression is a value whatever the type it is read at: not an operation or a selection, whose
        // type is where it computes, nor a negative untyped constant, which takes the type of what it meets.
        private static bool IsValue(ExpressionSyntax value, ConstantValue? constant) =>
            value is not (UnaryExpressionSyntax or BinaryExpressionSyntax or ConditionalExpressionSyntax or SwitchExpressionSyntax)
            && constant is not { Type: null, Integer: < 0 };

        // A receiver the substitution replaces a name in is no longer the one its author wrote.
        protected override FunctionCall RewriteFunctionCall(FunctionCall node)
        {
            var rewritten = base.RewriteFunctionCall(node);
            return rewritten.HasExplicitReceiver && ReadCount.RootsIn(node.Parameters.First()).Overlaps(Substitutions.Keys)
                ? new FunctionCall(rewritten.Name, rewritten.Parameters).Rebuilt(rewritten)
                : rewritten;
        }

        protected override RefArgumentSyntax RewriteRefArgument(RefArgumentSyntax node) =>
            base.RewriteRefArgument(node) is { Target: IdentifierSyntax or IndexExpressionSyntax or MemberAccessSyntax } rewritten
                ? rewritten
                : throw new InternalCompilerError("A ref argument must remain a fixed aggregate identifier or indexed element during parameter substitution.");

        // A receiver, an element's array and a countof operand are name paths, which their nodes' constructors require,
        // so the substituted path is checked before the node is rebuilt with it.
        // A ref local runs after the engine, which lowers every call on a value whose type has the method, so a call
        // on an alias of an element, such as `mine` for `slots[i]`, names a method the element's type lacks: it keeps
        // the receiver as written, for ConstantFolder to report it.
        protected override QualifiedCallSyntax RewriteQualifiedCall(QualifiedCallSyntax node)
        {
            var receiver = Path(node.Receiver, keepsUnlessPath: Aliases);
            var parameters = node.Parameters.Select(parameter => (ExpressionSyntax)Rewrite(parameter)).ToList();
            return ReferenceEquals(receiver, node.Receiver) && parameters.SequenceEqual(node.Parameters, ReferenceEqualityComparer.Instance)
                ? node
                : node.With(receiver, parameters);
        }

        protected override IndexLValue RewriteIndexLValue(IndexLValue node)
        {
            var array = Path(node.Base);
            var index = Indexed(RewriteExpression(node.Index, out _)).Node;
            return ReferenceEquals(array, node.Base) && ReferenceEquals(index, node.Index) ? node : node.With(array, index);
        }

        // The pattern is shared with the helper's body: an expansion located at its call writes it again without a place.
        protected override SwitchCasePatternSyntax RewriteSwitchCasePattern(SwitchCasePatternSyntax node) =>
            node.TypePattern.HasValue && Relocates
                ? new SwitchCasePatternSyntax(node.TypePattern.Value.Type, node.TypePattern.Value.Designation)
                : base.RewriteSwitchCasePattern(node);

        private ExpressionSyntax Path(ExpressionSyntax path, bool keepsUnlessPath = false) =>
            (ExpressionSyntax)Rewrite(path) is var rewritten && NamePath.Is(rewritten) ? rewritten
            : keepsUnlessPath ? path
            : Reject(path, NotANamePath(NamePath.NamesOf(path)![0].Identifier));

        private Diagnostic NotANamePath(string parameter) =>
            Diagnostics.At(
                Substitutions[parameter].Span,
                DiagnosticCodes.CallArgumentMismatch,
                $"Parameter '{parameter}' must bind to an identifier when used as a qualified receiver, indexed base, or countof operand.");

        private T Reject<T>(T written, Diagnostic rejection)
        {
            Rejection ??= rejection;
            return written;
        }
    }

    private static bool IsString(ExpressionSyntax operand) => operand switch
    {
        ConstantSyntax { StringValue: not null } => true,
        ConditionalExpressionSyntax conditional => IsString(conditional.WhenTrue) && IsString(conditional.WhenFalse),
        _ => false,
    };

    /// <summary>
    /// Refuses a choice of strings left without a value in folded code (<see cref="UndecidedStringChoices"/>): it is
    /// chosen at run time, where no string exists. The program refuses one no call can decide
    /// (<see cref="CompileTimeParameters"/>); a target checks each expansion of a function, whose choices over its
    /// parameters only the call decides. The error is at the innermost such choice.
    /// </summary>
    internal static T RequireStringsDecided<T>(T code) where T : ISyntax
    {
        if (UndecidedStringChoices(code) is [var innermost, ..])
        {
            throw StringChosenAtRunTime(innermost);
        }

        return code;
    }

    /// <summary>
    /// The choices of strings left without a value in folded code, innermost first: each <c>?:</c> of strings (a switch
    /// expression is one by then) whose condition is no constant.
    /// </summary>
    internal static IReadOnlyList<ConditionalExpressionSyntax> UndecidedStringChoices(ISyntax code)
    {
        var walker = new StringChoices();
        walker.Visit(code);
        return walker.Found;
    }

    internal static CompilerDiagnosticException StringChosenAtRunTime(ConditionalExpressionSyntax choice) =>
        Diagnostics.Error(choice.Span, DiagnosticCodes.StringUse,
            "Strings are compile-time only for now: this choice of strings is made at run time, where no string exists. Pass each string in a branch of its own, as in `if (flag) { Take(\"a\"); } else { Take(\"b\"); }`.");

    private sealed class StringChoices : SyntaxWalker
    {
        public List<ConditionalExpressionSyntax> Found { get; } = [];

        protected override void VisitConditionalExpression(ConditionalExpressionSyntax node)
        {
            base.VisitConditionalExpression(node);
            if (IsString(node) && ConstantEvaluator.ValueOf(node.Condition, ConstantNames.None) is null)
            {
                Found.Add(node);
            }
        }
    }

    // The substitutions of a helper expansion. Only they copy the nodes the expansion keeps from the helper's
    // body, so that AtCall can locate them at the call: the definition stays shared and keeps its own spans. A call
    // no source wrote has no place to locate them at, such as a union's dispatch to a case, the body expansion of a
    // Z80 subroutine, or any call a lowering builds without a span. A helper the author wrote (SourceSpan.IsAuthored)
    // needs no other place either: its own spans are where its errors are. In both cases the expansion keeps the
    // spans of the helper's body (KeepsSpans). A default value keeps its spans the same way: it is written in the
    // helper's declaration, not at the call.
    internal sealed class ExpansionSubstitutions : Dictionary<string, ExpressionSyntax>
    {
        public ExpansionSubstitutions()
            : base(StringComparer.Ordinal)
        {
        }

        public ExpansionSubstitutions(IReadOnlyDictionary<string, ExpressionSyntax> values)
            : base(values, StringComparer.Ordinal)
        {
        }

        public bool KeepsSpans { get; init; }
    }

    // Renames each local a block declares, except preserved names, together with its uses, in the scope that declares it.
    private sealed class LocalBindingRenamer : Substitution
    {
        private static readonly IReadOnlySet<string> NoPreservedNames = new HashSet<string>(StringComparer.Ordinal);
        private static readonly IReadOnlyDictionary<string, ExpressionSyntax> EmptySubstitutions = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);

        private readonly Dictionary<string, ExpressionSyntax> currentScope = new(StringComparer.Ordinal);
        private readonly List<(string Name, ExpressionSyntax? Previous)> scopeUndo = [];
        private readonly string functionName;
        private readonly int? callSiteOrdinal;
        private readonly FunctionSyntax? expanded;
        private readonly IReadOnlySet<string> preservedDeclarationNames;
        private readonly bool trackRenamed;
        private readonly bool trackBound;
        private Dictionary<string, string>? renamed;
        private HashSet<string>? bound;
        private HashSet<string>? constants;
        private string? prefix;
        private int nextBinding;
        private int captureDepth;

        // A renamer of the locals of the function expanded in place, when there is one, records it on each local it renames.
        private LocalBindingRenamer(
            string functionName,
            FunctionSyntax? expanded,
            int? callSiteOrdinal,
            IReadOnlySet<string> preservedDeclarationNames,
            ConstantNames names,
            IDictionary<FunctionCall, FunctionCall>? origins = null,
            bool trackRenamed = false,
            bool trackBound = false)
            : base(EmptySubstitutions, origins, names)
        {
            this.functionName = functionName;
            this.callSiteOrdinal = callSiteOrdinal;
            this.expanded = expanded;
            this.preservedDeclarationNames = preservedDeclarationNames;
            this.trackRenamed = trackRenamed;
            this.trackBound = trackBound;
        }

        public static BlockSyntax Rename(FunctionSyntax function, IDictionary<FunctionCall, FunctionCall>? origins, ConstantNames names) =>
            Rename(function.Block, new LocalBindingRenamer(function.Name, function, null, NoPreservedNames, names, origins));

        // The function's block renamed, and the new names its locals took.
        public static (BlockSyntax Block, IReadOnlySet<string> Bound) Bound(FunctionSyntax function, ConstantNames names)
        {
            var renamer = new LocalBindingRenamer(function.Name, function, null, NoPreservedNames, names, trackBound: true);
            return (Rename(function.Block, renamer), renamer.bound ?? NoPreservedNames);
        }

        public static (BlockSyntax Block, IReadOnlyDictionary<string, string> Renamed) Rename(
            BlockSyntax block,
            string functionName,
            IReadOnlySet<string> preservedDeclarationNames,
            ConstantNames names,
            FunctionSyntax? expanded = null)
        {
            var renamer = new LocalBindingRenamer(functionName, expanded, null, preservedDeclarationNames, names, trackRenamed: true);
            return (Rename(block, renamer), renamer.renamed ?? new Dictionary<string, string>(StringComparer.Ordinal));
        }

        // returnedFlag is a fresh name among the copy's locals, for the flag that ends the copy at its returns.
        public static BlockSyntax Rename(
            FunctionSyntax function,
            int? callSiteOrdinal,
            IDictionary<FunctionCall, FunctionCall>? origins,
            ConstantNames names,
            out string returnedFlag)
        {
            var renamer = new LocalBindingRenamer(function.Name, function, callSiteOrdinal, NoPreservedNames, names, origins);
            var renamed = Rename(function.Block, renamer);
            returnedFlag = renamer.FreshBinding("returned");
            return renamed;
        }

        private static BlockSyntax Rename(BlockSyntax block, LocalBindingRenamer renamer) => Substitute(renamer, block);

        // The function a renamed local is a copy of: the one this renamer expands, so a helper's local copied into another
        // helper that is expanded in turn is the outer one's, where the program calls it; a renamer that expands no
        // function keeps what the local already held.
        private FunctionSyntax? ExpandedFrom(FunctionSyntax? held) => expanded ?? held;

        // Every name bound in an enclosing scope.
        protected override IReadOnlyDictionary<string, ExpressionSyntax> Substitutions => currentScope;

        protected override BlockSyntax RewriteBlock(BlockSyntax node)
        {
            var mark = scopeUndo.Count;
            var rewritten = base.RewriteBlock(node);
            ExitScope(mark);
            return rewritten;
        }

        protected override BoundArgumentsExpressionSyntax RewriteBoundArgumentsExpression(BoundArgumentsExpressionSyntax node)
        {
            var mark = scopeUndo.Count;
            var rewritten = base.RewriteBoundArgumentsExpression(node);
            ExitScope(mark);
            return rewritten;
        }

        // A for's initializer declares its local for the whole loop.
        protected override ForSyntax RewriteFor(ForSyntax node)
        {
            var mark = scopeUndo.Count;
            var rewritten = base.RewriteFor(node);
            ExitScope(mark);
            return rewritten;
        }

        // The bounds are read before the loop's variable exists.
        protected override RangeForSyntax RewriteRangeFor(RangeForSyntax node)
        {
            var start = (ExpressionSyntax)Rewrite(node.Start);
            var end = (ExpressionSyntax)Rewrite(node.End);
            var mark = scopeUndo.Count;
            var renamedLocal = Bind(node.Identifier, FreshAuthoredBinding(node.Identifier));
            var rewritten = node.With(identifier: renamedLocal, start: start, end: end, body: (BlockSyntax)Rewrite(node.Body), expandedFrom: ExpandedFrom(node.ExpandedFrom));
            ExitScope(mark);
            return rewritten;
        }

        // A transient capture keeps its name: it is the expression's own, not a local of the block.
        protected override TransientCaptureExpressionSyntax RewriteTransientCaptureExpression(TransientCaptureExpressionSyntax node)
        {
            captureDepth++;
            var rewritten = base.RewriteTransientCaptureExpression(node);
            captureDepth--;
            return rewritten;
        }

        protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
        {
            var rewritten = base.RewriteDeclaration(node);
            if (captureDepth > 0)
            {
                return rewritten;
            }

            var renamedLocal = Bind(
                node.Name,
                preservedDeclarationNames.Contains(node.Name) ? node.Name
                : rewritten.CompilerStorage is null ? FreshAuthoredBinding(node.Name)
                : FreshBinding(node.Name),
                rewritten.CompilerStorage);
            return renamedLocal == node.Name
                ? rewritten
                : rewritten.With(name: renamedLocal, expandedFrom: ExpandedFrom(rewritten.ExpandedFrom));
        }

        protected override ConstDeclarationSyntax RewriteConstDeclaration(ConstDeclarationSyntax node)
        {
            var rewritten = base.RewriteConstDeclaration(node);
            var renamedLocal = Bind(node.Name, FreshAuthoredBinding(node.Name));
            (constants ??= new HashSet<string>(StringComparer.Ordinal)).Add(renamedLocal);
            return new ConstDeclarationSyntax(rewritten.TypeAnnotation, renamedLocal, rewritten.Value);
        }

        // A read of a renamed constant, and a write to one, is rebuilt from the node it copies, so the bind knows it as that
        // node's constant (NameBinding.BoundNodeOf): the fold knows a constant only by its symbol.
        protected override ConstantFolder.FoldedNode RewriteIdentifierCore(IdentifierSyntax node)
        {
            var rewritten = base.RewriteIdentifierCore(node);
            if (constants is not null && rewritten.Node is IdentifierSyntax renamedLocal && constants.Contains(renamedLocal.Identifier))
            {
                var rebuilt = new IdentifierSyntax(renamedLocal.Identifier).Rebuilt(node);
                return ConstantFolder.FoldLeafStep(rebuilt, names, fold: false);
            }

            return rewritten;
        }

        protected override LValue RewriteIdentifierTarget(IdentifierLValue node)
        {
            var rewritten = base.RewriteIdentifierTarget(node);
            return constants is not null && rewritten is IdentifierLValue renamedLocal && constants.Contains(renamedLocal.Identifier)
                ? new IdentifierLValue(renamedLocal.Identifier).Rebuilt(node)
                : rewritten;
        }

        // The release of a capture names the capture's new name.
        protected override TransientReleaseSyntax RewriteTransientRelease(TransientReleaseSyntax node) =>
            currentScope.GetValueOrDefault(node.Capture) is IdentifierSyntax renamedLocal ? new TransientReleaseSyntax(renamedLocal.Identifier) : node;

        private void ExitScope(int mark)
        {
            for (var i = scopeUndo.Count - 1; i >= mark; i--)
            {
                var (name, previous) = scopeUndo[i];
                if (previous is null)
                {
                    currentScope.Remove(name);
                }
                else
                {
                    currentScope[name] = previous;
                }
            }

            if (scopeUndo.Count > mark)
            {
                scopeUndo.RemoveRange(mark, scopeUndo.Count - mark);
            }
        }

        // Each use of a compiler local reads it under its new name (IdentifierSyntax.CompilerStorage).
        private string Bind(string name, string renamedLocal, CompilerStorageOrigin? local = null)
        {
            currentScope.TryGetValue(name, out var previous);
            scopeUndo.Add((name, previous));
            currentScope[name] = new IdentifierSyntax(renamedLocal).Reads(local);
            if (trackBound)
            {
                (bound ??= new HashSet<string>(StringComparer.Ordinal)).Add(renamedLocal);
            }

            return renamedLocal;
        }

        private string Prefix()
        {
            if (prefix is not null)
            {
                return prefix;
            }

            // A static method keeps the ':' of its name (Type::Method), as the symbol file names it.
            var safeFunctionName = string.Create(functionName.Length, functionName, static (chars, source) =>
            {
                for (var i = 0; i < source.Length; i++)
                {
                    var ch = source[i];
                    chars[i] = char.IsLetterOrDigit(ch) || ch == ':' ? ch : '_';
                }
            });
            return prefix = callSiteOrdinal.HasValue
                ? $"{LocalBindingPrefix}{safeFunctionName}_{callSiteOrdinal.Value}"
                : $"{LocalBindingPrefix}{safeFunctionName}";
        }

        private string FreshBinding(string name) => $"{Prefix()}_{nextBinding++}_{name}";

        // A local its author declared, under the new name it takes; one the compiler declared says why instead.
        private string FreshAuthoredBinding(string name)
        {
            var fresh = FreshBinding(name);
            if (trackRenamed)
            {
                (renamed ??= new Dictionary<string, string>(StringComparer.Ordinal))[fresh] = name;
            }

            return fresh;
        }
    }
}
