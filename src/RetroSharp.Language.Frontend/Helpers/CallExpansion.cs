using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Expands a user function call and binds each by-value scalar/enum parameter once (#3949): substituted when free,
/// kept at the call on effects/writes/aliasing, or sunk to the outermost guarded region (never inside a loop). The
/// binding is decided by the program's functions (<see cref="ProgramFunctions"/>, #4010), so every expansion of a call
/// binds alike; a copy binds nothing, each parameter its argument as written.
/// </summary>
internal static class CallExpansion
{
    private const string LocalPrefix = "$bound_";
    private const string PlaceholderPrefix = "$bind_param_";

    // With origins, each call the copy builds from one of the body's calls is mapped to that call of the function's
    // declaration (#2920), as a lowered node keeps the syntax it comes from: a call the copy keeps as it is needs no
    // entry, and an argument the copy puts in is the caller's, not the body's.
    public static BlockSyntax ExpandStatement(
        FunctionSyntax function, FunctionCall call, ProgramFunctions program, Func<string, string>? spell,
        IReadOnlySet<string>? preservedDeclarationNames = null, IDictionary<FunctionCall, FunctionCall>? origins = null) =>
        Statement(function, call, program, spell, preservedDeclarationNames, origins);

    public static BlockSyntax CopyStatement(FunctionSyntax function, FunctionCall call, Func<string, string>? spell = null) =>
        Statement(function, call, program: null, spell, preservedDeclarationNames: null, origins: null);

    private static BlockSyntax Statement(
        FunctionSyntax function, FunctionCall call, ProgramFunctions? program, Func<string, string>? spell,
        IReadOnlySet<string>? preservedDeclarationNames, IDictionary<FunctionCall, FunctionCall>? origins)
    {
        var names = NamesOf(program);
        var plan = BuildPlan(function, call, program, captureSelectedElements: true, spell, callSiteOrdinal: null, out var captures, out var substitutions);
        var renamed = preservedDeclarationNames is not null
            ? ParameterSubstitution.RenameLocals(function.Block, function.Name, preservedDeclarationNames, function, names).Block
            : ParameterSubstitution.RenameLocals(function, origins, names);
        var substituted = ParameterSubstitution.SubstituteBlock(renamed, substitutions, origins, names);
        var (prologue, body) = plan is null ? ([], substituted) : BindBlock(function, call, substituted, plan, spell);
        var allPrologue = captures.Concat(prologue).ToList();
        return ParameterSubstitution.AtCall(allPrologue.Count == 0 ? body : new BlockSyntax([.. allPrologue, .. body.Statements]), call);
    }

    // The body of a value function expanded where it is called, ending where each of its returns goes (CopiedReturns):
    // the returned value is assigned to destination or, with no destination, kept for what it does
    // (InlineValueStatementLowerer.KeptEffects). quoted is the call as its author wrote it, for the build report. Without
    // a call-site ordinal the copy's locals are named as a statement copy's are, for a copy that is a block of its own;
    // with origins it hands back the declaration's call of each call it rebuilds.
    public static BlockSyntax ExpandStatementValue(
        FunctionSyntax function, FunctionCall call, string quoted, string? destination, int? callSiteOrdinal, Func<string, string> spell,
        ProgramFunctions program, IDictionary<FunctionCall, FunctionCall>? origins = null, FunctionSyntax? caller = null)
    {
        var plan = BuildPlan(function, call, program, captureSelectedElements: true, spell, callSiteOrdinal, out var captures, out var substitutions, caller);
        var renamed = ParameterSubstitution.RenameForStatementValue(function, callSiteOrdinal, origins, program.Names, out var returnedFlag);
        var substituted = ParameterSubstitution.SubstituteBlock(renamed, substitutions, origins, program.Names);
        var (prologue, body) = plan is null ? ([], substituted) : BindBlock(function, call, substituted, plan, spell);
        var ended = CopiedReturns.EndAtReturns(
            body, returnedFlag, CopiedReturns.Origin(quoted, spell(function.Name), call.Span),
            returned => destination is null
                ? returned.Expression.Map(InlineValueStatementLowerer.KeptEffects).GetValueOrDefault([])
                : [new ExpressionStatementSyntax(new AssignmentSyntax(new IdentifierLValue(destination), returned.Expression.Value))],
            program.Names);
        var allPrologue = captures.Concat(prologue).ToList();
        return ParameterSubstitution.AtCall(allPrologue.Count == 0 ? ended : new BlockSyntax([.. allPrologue, .. ended.Statements]), call);
    }

    // With origins, the copy hands back the declaration's call of each call it rebuilds, through the folding too.
    public static ExpressionSyntax ExpandValue(
        FunctionSyntax function, FunctionCall call, ProgramFunctions program, Func<string, string>? spell = null,
        IDictionary<FunctionCall, FunctionCall>? origins = null, FunctionSyntax? caller = null) =>
        Value(function, call, program, spell, origins, caller);

    public static ExpressionSyntax CopyValue(FunctionSyntax function, FunctionCall call) =>
        Value(function, call, program: null, spell: null, origins: null, caller: null);

    private static ExpressionSyntax Value(
        FunctionSyntax function, FunctionCall call, ProgramFunctions? program, Func<string, string>? spell,
        IDictionary<FunctionCall, FunctionCall>? origins, FunctionSyntax? caller)
    {
        if (InlineValueStatementContract.SingleReturnExpression(function) is not { } returned)
            throw Diagnostics.Error(call.Span, DiagnosticCodes.InlineValueHelperContract, $"Helper '{call.Name}' can be used as a value only when its body is exactly one return expression.");
        var plan = BuildPlan(function, call, program, captureSelectedElements: false, spell, callSiteOrdinal: null, out var captures, out var substitutions, caller);
        if (captures.Count != 0)
            throw Diagnostics.Error(call.Span, DiagnosticCodes.InlineValueHelperContract, $"Indexed ref arguments cannot be used in value helper '{call.Name}'; indexed ref is supported for mutating statement helpers.");

        var names = NamesOf(program);
        var body = ParameterSubstitution.Substitute(returned, substitutions, origins, names);
        if (plan is null)
            return ParameterSubstitution.AtCall(ConstantFolder.FoldConstants(body, origins: origins, names: names), call);

        var (kept, sinkable, resolved) = Decide(body, plan);
        var (prologue, placed) = EmitPlaced(function, call, kept, sinkable, resolved, plan, spell);
        var expr = (ExpressionSyntax)placed;
        var result = prologue.Count == 0 ? expr
            : expr is BoundArgumentsExpressionSyntax inner ? new BoundArgumentsExpressionSyntax([.. prologue, .. inner.Bindings], inner.Expression)
            : new BoundArgumentsExpressionSyntax(prologue, expr);
        return ParameterSubstitution.AtCall(ConstantFolder.FoldConstants(result, origins: origins, names: names), call);
    }

    // The leaves of a constant expression the expansion reads: the bind's while the program is not folded (#4048); a copy,
    // made of a folded program, reads literals alone.
    private static ConstantNames NamesOf(ProgramFunctions? program) => program?.Names ?? ConstantNames.None;

    private static (List<StatementSyntax> Prologue, BlockSyntax Body) BindBlock(
        FunctionSyntax function, FunctionCall call, BlockSyntax body, BindingPlan plan, Func<string, string>? spell)
    {
        var (kept, sinkable, resolved) = Decide(body, plan);
        var (prologue, placed) = EmitPlaced(function, call, kept, sinkable, resolved, plan, spell);
        return (prologue, (BlockSyntax)placed);
    }

    // The substitution of each parameter and, when the call binds an argument, the plan that binds it; a copy (no
    // program) binds nothing.
    private static BindingPlan? BuildPlan(
        FunctionSyntax function, FunctionCall call, ProgramFunctions? program, bool captureSelectedElements, Func<string, string>? spell,
        int? callSiteOrdinal, out IReadOnlyList<StatementSyntax> captures, out IReadOnlyDictionary<string, ExpressionSyntax> substitutions, FunctionSyntax? caller = null)
    {
        var parameters = function.Parameters.ToList();
        var rawSubstitutions = ParameterSubstitution.BuildPlanParts(
            function, call, captureSelectedElements, spell, callSiteOrdinal, out captures, out var supplied, out var keepSpans, NamesOf(program));
        substitutions = rawSubstitutions;
        if (program is null || parameters.Count == 0)
            return null;

        HashSet<string>? usedNames = null;
        HashSet<string> EnsureUsedNames()
        {
            if (usedNames is not null) return usedNames;
            usedNames = ReadCount.RootsIn(call);
            usedNames.UnionWith(DeclaredNames.VariablesIn(new BlockSyntax([new ExpressionStatementSyntax(call)])));
            usedNames.UnionWith(ReadCount.RootsIn(function.Block));
            foreach (var p in parameters.Where(p => p.DefaultValue.HasValue)) usedNames.UnionWith(ReadCount.RootsIn(p.DefaultValue.Value));
            return usedNames;
        }

        var effects = program.Effects;
        var writtenSlots = effects.Of(function).Written;
        var bound = new ParameterSubstitution.ExpansionSubstitutions { KeepsSpans = keepSpans };
        var candidates = new List<Candidate>();

        void Add(int slot, ExpressionSyntax value, ExpressionSyntax written, bool isDefault)
        {
            var parameter = parameters[slot];
            var writes = writtenSlots.ContainsKey(slot);
            var bindable = !parameter.IsRef && !parameter.IsReceiver && !parameter.IsCompileTime && !parameter.ArrayLength.HasValue
                           && written is not RefArgumentSyntax
                           && effects.IsScalar(parameter.Type);
            if (!bindable || (!writes && IsConstantExpression(value, effects))) { bound[parameter.Name] = value; return; }
            var placeholder = FreshName(PlaceholderPrefix, slot, EnsureUsedNames());
            candidates.Add(new Candidate(placeholder, slot, parameter, value, written, isDefault, writes));
            bound[parameter.Name] = new IdentifierSyntax(placeholder);
        }

        foreach (var (slot, _, raw) in ArgumentBinding.Slots(parameters.Select(p => p.Name).ToArray(), call.Parameters.ToList()).OrderBy(b => b.Position))
            Add(slot, rawSubstitutions[parameters[slot].Name], raw, isDefault: false);

        for (var slot = 0; slot < parameters.Count; slot++)
            if (!supplied.ContainsKey(parameters[slot].Name))
            {
                var defaultExpr = ParameterSubstitution.SubstituteDefault(parameters[slot], slot, parameters, call, bound, spell, program.Names);
                Add(slot, defaultExpr, defaultExpr, isDefault: true);
            }

        substitutions = bound;
        if (candidates.Count == 0)
            return null;

        var callerAliases = caller is null ? null : CollectCallerAliases(caller.Block);
        IReadOnlyDictionary<string, string>? callerAliased = null;
        IReadOnlySet<string>? callerUnaliased = null;
        if (caller is { Parameters.Count: > 0 }
            && caller.Parameters.Where(p => p.IsRef || p.IsReceiver || p.ArrayLength.HasValue || !effects.IsScalar(p.Type))
                .ToDictionary(p => p.Name, p => p.Type, StringComparer.Ordinal) is { Count: > 0 } aliased)
        {
            callerAliased = aliased;
            var unaliased = new HashSet<string>(DeclaredNames.VariablesIn(caller.Block), StringComparer.Ordinal);
            if (callerAliases is not null) unaliased.ExceptWith(callerAliases.Keys);
            foreach (var p in caller.Parameters.Where(p => !aliased.ContainsKey(p.Name))) unaliased.Add(p.Name);
            callerUnaliased = unaliased;
        }

        return new BindingPlan(candidates, program, usedNames!, callSiteOrdinal, callerAliased, callerUnaliased, callerAliases);
    }

    private static (List<Candidate> Kept, List<Candidate> Sinkable, ISyntax Body) Decide(ISyntax body, BindingPlan plan)
    {
        var effects = plan.Effects;
        var candidates = plan.Candidates;
        foreach (var c in candidates) c.HasEffects = !effects.WritesNothing(c.Argument);

        var effectful = candidates.Where(c => c.HasEffects).ToList();
        var inPlace = effectful is [var single]
            && !single.WritesParameter
            && candidates.All(other => ReferenceEquals(other, single) || !AccessOf(other.Argument, plan).Meets(AccessOf(single.Argument, plan)))
            && !candidates.Any(other => other.IsDefault && ReadCount.Mentions(other.Argument, single.Placeholder))
            && IsReadInPlace(body, single.Placeholder, single.Argument, plan) ? single : null;

        var bodyWrites = !effects.WritesNothing(body);
        foreach (var c in candidates)
            if (c.WritesParameter || (c.HasEffects && !ReferenceEquals(c, inPlace))
                || (bodyWrites && !c.HasEffects && !IsConstantValue(c.Argument) && ReadsAfterChange(body, c.Placeholder, c.Argument, plan)))
                c.KeepAtCall = true;

        var keptAfter = new Access();
        for (var i = candidates.Count - 1; i >= 0; i--)
        {
            var access = AccessOf(candidates[i].Argument, plan);
            if (!candidates[i].KeepAtCall && access.Meets(keptAfter)) candidates[i].KeepAtCall = true;
            if (candidates[i].KeepAtCall) keptAfter.Add(access);
        }

        void Apply(Dictionary<string, ExpressionSyntax> map, IEnumerable<Candidate> targets)
        {
            if (map.Count == 0) return;
            body = SubstitutePlaceholders(body, map, plan.Program.Names);
            foreach (var c in targets) c.Argument = ParameterSubstitution.Substitute(c.Argument, map, origins: null, plan.Program.Names);
        }

        var substitutedNow = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var c in candidates.Where(c => c.IsDefault && !c.KeepAtCall).Reverse())
        {
            c.Argument = substitutedNow.Count == 0 ? c.Argument : ParameterSubstitution.Substitute(c.Argument, substitutedNow, origins: null, plan.Program.Names);
            var bodyNow = substitutedNow.Count == 0 ? body : SubstitutePlaceholders(body, substitutedNow, plan.Program.Names);
            var reads = CountReadsWeighted(bodyNow, c.Placeholder)
                + candidates.Where(other => !other.Eliminated && !ReferenceEquals(other, c)).Sum(other => CountReadsWeighted(other.Argument, c.Placeholder));
            if (IsFree(c.Argument) || reads <= 1) { substitutedNow[c.Placeholder] = c.Argument; c.Eliminated = true; }
        }

        Apply(substitutedNow, candidates.Where(c => !c.Eliminated));

        var freeSubs = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        List<Candidate> kept = [], sinkable = [];
        foreach (var c in candidates.Where(c => !c.Eliminated))
        {
            if (c.KeepAtCall) kept.Add(c);
            else if (IsFree(c.Argument) || ReferenceEquals(c, inPlace)) freeSubs[c.Placeholder] = c.Argument;
            else sinkable.Add(c);
        }

        Apply(freeSubs, kept.Concat(sinkable));
        return (kept, sinkable, body);
    }

    private static (List<StatementSyntax> Prologue, ISyntax Body) EmitPlaced(
        FunctionSyntax function, FunctionCall call, List<Candidate> kept, List<Candidate> sinkable, ISyntax body, BindingPlan plan, Func<string, string>? spell)
    {
        var prologue = new List<StatementSyntax>();
        var keptSubs = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        for (var i = 0; i < kept.Count; i++)
        {
            var c = kept[i];
            var arg = keptSubs.Count == 0 ? c.Argument : ParameterSubstitution.Substitute(c.Argument, keptSubs, origins: null, plan.Program.Names);
            var used = c.WritesParameter || ReadCount.Mentions(body, c.Placeholder)
                       || kept.Skip(i + 1).Any(l => ReadCount.Mentions(l.Argument, c.Placeholder))
                       || sinkable.Any(o => ReadCount.Mentions(o.Argument, c.Placeholder));
            if (!used) { if (c.HasEffects) prologue.AddRange(InlineValueStatementLowerer.KeptEffects(arg)); continue; }
            keptSubs[c.Placeholder] = EmitBinding(arg, c.Parameter.Type, c.Slot, OriginFor(function, call, c, spell, isSunk: false), plan.UsedNames, plan.CallSiteOrdinal, prologue);
        }

        if (keptSubs.Count != 0)
        {
            body = SubstitutePlaceholders(body, keptSubs, plan.Program.Names);
            foreach (var c in sinkable) c.Argument = ParameterSubstitution.Substitute(c.Argument, keptSubs, origins: null, plan.Program.Names);
        }

        return sinkable.Count == 0 ? (prologue, body) : (prologue, new Regions(function, call, sinkable, plan, spell).Place(body));
    }

    private static IdentifierSyntax EmitBinding(
        ExpressionSyntax argument, string type, int slot, CompilerStorageOrigin origin, HashSet<string> usedNames, int? callSiteOrdinal, List<StatementSyntax> into)
    {
        if (argument is BoundArgumentsExpressionSyntax { Expression: IdentifierSyntax { Identifier: var innerName } } inner
            && inner.Bindings.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Name == innerName) is { IsImmutable: false } innerDecl
            && innerDecl.Type == type
            && DeclaredNames.VariablesIn(new BlockSyntax([.. inner.Bindings])) is var innerDeclared
            && !DeclaredNames.VariablesIn(new BlockSyntax([.. into])).Overlaps(innerDeclared))
        {
            into.AddRange(inner.Bindings);
            usedNames.UnionWith(innerDeclared);
            return new IdentifierSyntax(innerName).Reads(innerDecl.CompilerStorage ?? origin);
        }

        var localName = FreshName(callSiteOrdinal.HasValue ? $"{LocalPrefix}{callSiteOrdinal.Value}_" : LocalPrefix, slot, usedNames);
        into.Add(new DeclarationSyntax(type, localName, Maybe.From(argument)) { CompilerStorage = origin }.From(argument));
        return new IdentifierSyntax(localName).Reads(origin);
    }

    private static CompilerStorageOrigin OriginFor(
        FunctionSyntax function, FunctionCall call, Candidate candidate, Func<string, string>? spell, bool isSunk)
    {
        var rawName = InlineValueStatementLowerer.ResultParameter(function)?.ResultOf ?? function.Name;
        var helperName = spell?.Invoke(rawName) ?? rawName;
        var what = candidate.IsDefault ? "default" : "argument";
        var reason = candidate.HasEffects
            ? $"{what} with effects for {helperName} parameter {candidate.Parameter.Name}, evaluated once"
            : isSunk
                ? $"{what} for {helperName} parameter {candidate.Parameter.Name}, read more than once, evaluated once where it is first read"
                : $"{what} for {helperName} parameter {candidate.Parameter.Name}, held as the value at the call";
        var sourceNode = candidate.IsDefault ? (ExpressionSyntax)call : CastSyntax.AsWritten(candidate.WrittenArgument);
        var construct = sourceNode.Span is { Document: { IsLibrary: false } doc, Start: >= 0, Length: > 0 }
            ? doc.Text.Substring(sourceNode.Span.Start, sourceNode.Span.Length)
            : ExpressionSourceText.Write(sourceNode);
        return new CompilerStorageOrigin(construct, reason, sourceNode.Span, rawName);
    }

    private static bool IsConstantValue(ExpressionSyntax value) => SourceConstants.TryRead(value, out _) || value is ConstantSyntax { StringValue: not null };
    // A value that reads and writes nothing: a constant, which the effects tell by the bind while the program is not folded.
    private static bool IsConstantExpression(ExpressionSyntax value, FunctionEffects effects) =>
        IsConstantValue(value)
        || (value is not BoundArgumentsExpressionSyntax
            && effects.AccessOf(value) is { WritesAnything: false, ReadsTarget: false, Reads.Count: 0 });
    private static bool IsFree(ExpressionSyntax value) => value switch
    {
        IdentifierSyntax => true,
        _ when SourceConstants.TryRead(value, out _) => true,
        CastSyntax cast => IsFree(cast.Expression),
        MemberAccessSyntax member => IsFree(member.Target),
        IndexExpressionSyntax element => SourceConstants.TryRead(element.Index, out _) && IsFree(element.Base),
        _ => false,
    };

    private static int CountReadsWeighted(ISyntax syntax, string name)
    {
        var reads = new WeightedReads(name);
        reads.Visit(syntax);
        return reads.Count;
    }

    // How often a syntax reads a name, a read inside a loop counting twice.
    private sealed class WeightedReads(string name) : SyntaxWalker
    {
        private int loopDepth;
        public int Count { get; private set; }

        protected override void VisitIdentifier(IdentifierSyntax node) { if (node.Identifier == name) Count += loopDepth > 0 ? 2 : 1; }
        protected override void VisitWhile(WhileSyntax node) => InLoop(() => base.VisitWhile(node));
        protected override void VisitDoWhile(DoWhileSyntax node) => InLoop(() => base.VisitDoWhile(node));
        protected override void VisitFor(ForSyntax node) { if (node.Initializer.HasValue) Visit(node.Initializer.Value); InLoop(() => { if (node.Condition.HasValue) Visit(node.Condition.Value); if (node.Increment.HasValue) Visit(node.Increment.Value); Visit(node.Body); }); }
        protected override void VisitRangeFor(RangeForSyntax node) { Visit(node.Start); InLoop(() => { Visit(node.End); Visit(node.Body); }); }
        private void InLoop(Action visit) { loopDepth++; visit(); loopDepth--; }
    }

    // The argument's writes are also those of what its ref locals name (AccessOf with the plan), which an operand
    // evaluated before it may read.
    private static bool IsReadInPlace(ISyntax body, string placeholder, ExpressionSyntax argument, BindingPlan plan)
    {
        var effects = plan.Effects;
        var first = body switch
        {
            ExpressionSyntax expr => expr,
            BlockSyntax block => block.Statements.FirstOrDefault() switch
            {
                ReturnSyntax { Expression.HasValue: true } returned => returned.Expression.Value,
                ExpressionStatementSyntax statement => statement.Expression,
                DeclarationSyntax { Initialization.HasValue: true } declaration => declaration.Initialization.Value,
                IfElseSyntax conditional => conditional.Condition,
                _ => null,
            },
            _ => null,
        };
        if (first is null || CountReadsWeighted(body, placeholder) != 1) return false;
        return Path(first);

        bool Path(ExpressionSyntax expression)
        {
            if (expression is IdentifierSyntax identifier && identifier.Identifier == placeholder) return true;
            IEnumerable<(ExpressionSyntax Operand, bool Conditional)>? operands = expression switch
            {
                FunctionCall call when !effects.Functions.TryGetValue(call.Name, out var callee) || callee.IsExtern =>
                    call.Parameters.Select(arg => (arg is NamedArgumentSyntax named ? named.Expression : arg, false)),
                BinaryExpressionSyntax binary => [(binary.Left, false), (binary.Right, binary.Operator.Symbol is "&&" or "||")],
                UnaryExpressionSyntax unary => [(unary.Operand, false)],
                CastSyntax cast => [(cast.Expression, false)],
                ConditionalExpressionSyntax conditional => [(conditional.Condition, false), (conditional.WhenTrue, true), (conditional.WhenFalse, true)],
                TransientCaptureExpressionSyntax transient => transient.Captures
                    .Where(c => c.Initialization.HasValue)
                    .Select(c => (c.Initialization.Value, false))
                    .Append((transient.Expression, false)),
                AssignmentSyntax { OperatorSymbol: "=", Left: IdentifierLValue } assignment => [(assignment.Right, false)],
                _ => null,
            };
            if (operands is null) return false;

            ExpressionSyntax? next = null;
            foreach (var (operand, conditional) in operands)
            {
                if (ReadCount.Mentions(operand, placeholder))
                {
                    if (next is not null || conditional) return false;
                    next = operand;
                }
                else if (!effects.WritesNothing(operand) || (next is null && AccessOf(operand, plan).Meets(AccessOf(argument, plan))))
                {
                    return false;
                }
            }

            return next is not null && Path(next);
        }
    }

    private static bool ReadsAfterChange(ISyntax body, string placeholder, ExpressionSyntax argument, BindingPlan plan)
    {
        var effects = plan.Effects;
        var argAccess = AccessOf(argument, plan);
        if (!argAccess.ReadsTarget && argAccess.Reads.Count == 0 && !argAccess.WritesAny) return false;

        List<IReadOnlyList<string>>? argumentPaths = null;
        List<IReadOnlyList<string>> ReadPaths() => argumentPaths ??= effects.PathsOf(argument).ReadPaths.ToList();
        var aliased = plan.CallerAliased;
        IReadOnlySet<string>? bodyLocals = null;
        IReadOnlySet<string> BodyLocals() => bodyLocals ??= body is BlockSyntax block ? DeclaredNames.VariablesIn(block) : new HashSet<string>(StringComparer.Ordinal);
        var unaliased = plan.CallerUnaliased;
        var aliases = plan.CallerAliases;
        var program = plan.Program;

        // A root the access names with no path of its own, as the target of a caller's alias, is read or written whole.
        bool PathsReach(string rootType, IEnumerable<IReadOnlyList<string>> paths, string root, string targetType)
        {
            var matching = paths.Where(p => p[0] == root).ToList();
            return matching.Count == 0
                ? ContainsType(rootType, targetType, program.Structs, effects)
                : matching.Any(p => PathReachesType(rootType, p, targetType, program.Structs, effects));
        }

        bool MayAlias(string aliasedRoot, IEnumerable<IReadOnlyList<string>> aliasedPaths, string other, IEnumerable<IReadOnlyList<string>> otherPaths)
        {
            if (aliasedRoot == other || BodyLocals().Contains(other) || unaliased!.Contains(other)) return false;
            var aliasedType = aliased![aliasedRoot];
            if (aliased.TryGetValue(other, out var otherType))
                return PathsReach(aliasedType, aliasedPaths, aliasedRoot, otherType)
                    || PathsReach(otherType, otherPaths, other, aliasedType);
            return !program.Globals.TryGetValue(other, out var globalType)
                || PathsReach(globalType, otherPaths, other, aliasedType);
        }

        bool AliasesOverlap(string a, string b)
        {
            if (aliases is null) return false;
            var hasA = aliases.TryGetValue(a, out var at);
            var hasB = aliases.TryGetValue(b, out var bt);
            return (hasA && at!.Contains(b)) || (hasB && bt!.Contains(a)) || (hasA && hasB && at!.Overlaps(bt!));
        }

        bool Disturbs(ISyntax node)
        {
            var access = AccessOf(node, plan);
            if (access.WritesAny || (access.WritesTarget && argAccess.ReadsTarget)) return true;
            if (access.Writes.Count == 0 || (aliased is null && !access.Writes.Overlaps(argAccess.Reads))) return false;
            var writePaths = effects.PathsOf(node).WritePaths.ToList();
            if (aliased is not null
                && ((argAccess.Reads.Any(r => aliased.ContainsKey(r) && access.Writes.Any(w => MayAlias(r, ReadPaths(), w, writePaths))))
                    || (access.Writes.Any(w => aliased.ContainsKey(w) && argAccess.Reads.Any(r => MayAlias(w, writePaths, r, ReadPaths()))))))
                return true;
            if (!access.Writes.Overlaps(argAccess.Reads)) return false;
            // In this last test, what a function reads for the argument, or writes of its own for the node, is judged
            // by the variable alone. By its paths the argument would be read in place more often, between the body's
            // stores, which took a frozen benchmark over its frame budget (#4656).
            return access.CallWrites || argAccess.Calls || writePaths.Any(w => ReadPaths().Any(r =>
                StoragePath.Under(w, r) || StoragePath.Under(r, w) || AliasesOverlap(w[0], r[0])));
        }

        var disturbed = false;
        return body is StatementSyntax statement ? Scan(statement) : Step(body);

        bool Scan(StatementSyntax stmt) => stmt switch
        {
            BlockSyntax block => block.Statements.Any(Scan),
            IfElseSyntax conditional => ScanBranches(conditional.Condition, conditional.ElseBlock.HasValue ? [conditional.ThenBlock, conditional.ElseBlock.Value] : [conditional.ThenBlock]),
            SwitchSyntax choice => ScanBranches(choice.Subject, choice.Cases.Select(c => c.Block).Concat(choice.DefaultBlock.HasValue ? [choice.DefaultBlock.Value] : [])),
            WhileSyntax or DoWhileSyntax or ForSyntax or RangeForSyntax => ScanLoop(stmt),
            ExpressionStatementSyntax or DeclarationSyntax or ReturnSyntax => Step(stmt),
            _ => (ReadCount.Mentions(stmt, placeholder) && (disturbed || Disturbs(stmt))) || Step(stmt, reads: false),
        };

        bool ScanLoop(StatementSyntax stmt)
        {
            if (!disturbed && Disturbs(stmt)) disturbed = true;
            return disturbed && ReadCount.Mentions(stmt, placeholder);
        }

        bool ScanBranches(ExpressionSyntax head, IEnumerable<BlockSyntax> branches)
        {
            if (Step(head)) return true;
            var before = disturbed;
            var after = before;
            foreach (var branch in branches) { disturbed = before; if (Scan(branch)) return true; after |= disturbed; }
            disturbed = after;
            return false;
        }

        bool Step(ISyntax node, bool reads = true)
        {
            var found = false;
            if (reads) { var walk = new OrderedRead(placeholder, Disturbs, disturbed); walk.Visit(node); found = walk.Found; }
            if (!found && !disturbed && Disturbs(node)) disturbed = true;
            return found;
        }
    }

    private static Access AccessOf(ISyntax node, BindingPlan plan)
    {
        if (plan.AccessCache.TryGetValue(node, out var cached))
        {
            return cached;
        }

        var access = plan.Effects.AccessOf(node);
        if (plan.CallerAliases is { } aliases)
        {
            foreach (var r in access.Reads.ToList()) if (aliases.TryGetValue(r, out var targets)) access.Reads.UnionWith(targets);
            foreach (var w in access.Writes.ToList()) if (aliases.TryGetValue(w, out var targets)) access.Writes.UnionWith(targets);
        }

        plan.AccessCache[node] = access;
        return access;
    }

    private static Dictionary<string, HashSet<string>>? CollectCallerAliases(BlockSyntax block)
    {
        var raw = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Add(string name, ExpressionSyntax target)
        {
            if (!raw.TryGetValue(name, out var set)) raw[name] = set = new HashSet<string>(StringComparer.Ordinal);
            set.UnionWith(ReadCount.RootsIn(target));
        }

        new AliasCollector(Add).Visit(block);
        if (raw.Count == 0) return null;
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var set in raw.Values)
                foreach (var target in set.ToList())
                    if (raw.TryGetValue(target, out var transitive))
                        foreach (var root in transitive) changed |= set.Add(root);
        }

        return raw;
    }

    private sealed class AliasCollector(Action<string, ExpressionSyntax> add) : SyntaxWalker
    {
        protected override void VisitDeclaration(DeclarationSyntax node) { if (node is { IsRefLocal: true, Initialization.Value: RefArgumentSyntax r }) add(node.Name, r.Target); base.VisitDeclaration(node); }
        protected override void VisitSwitch(SwitchSyntax node) { foreach (var c in node.Cases) foreach (var p in c.Patterns) if (p.TypePattern is { HasValue: true, Value.Designation.Length: > 0 }) add(p.TypePattern.Value.Designation, node.Subject); base.VisitSwitch(node); }
        protected override void VisitSwitchExpression(SwitchExpressionSyntax node) { foreach (var a in node.Arms) foreach (var p in a.Patterns) if (p.TypePattern is { HasValue: true, Value.Designation.Length: > 0 }) add(p.TypePattern.Value.Designation, node.Subject); base.VisitSwitchExpression(node); }
    }

    private static ISyntax SubstitutePlaceholders(ISyntax syntax, IReadOnlyDictionary<string, ExpressionSyntax> replacements, ConstantNames names) => syntax switch
    {
        ExpressionSyntax expression => ParameterSubstitution.Substitute(expression, replacements, origins: null, names),
        BlockSyntax block => ParameterSubstitution.SubstituteBlock(block, replacements, origins: null, names),
        _ => throw new InternalCompilerError($"Unexpected syntax '{syntax.GetType().Name}' in CallExpansion."),
    };

    private static string FreshName(string prefix, int slot, HashSet<string> usedNames)
    {
        var candidate = $"{prefix}{slot}";
        if (usedNames.Add(candidate)) return candidate;
        var suffix = 1;
        while (!usedNames.Add($"{candidate}_{suffix}")) suffix++;
        return $"{candidate}_{suffix}";
    }

    private static bool PathReachesType(string rootType, IReadOnlyList<string> path, string targetType, IReadOnlyDictionary<string, StructSyntax> structs, FunctionEffects effects)
    {
        var cur = rootType;
        if (cur == targetType) return true;
        for (var i = 1; i < path.Count; i++)
        {
            if (!structs.TryGetValue(cur, out var s)) return !effects.IsScalar(cur);
            if (s.Fields.FirstOrDefault(f => f.Name == path[i]) is not { } field) return true;
            cur = field.Type;
            if (cur == targetType) return true;
        }
        return ContainsType(cur, targetType, structs, effects);
    }

    private static bool ContainsType(string container, string inner, IReadOnlyDictionary<string, StructSyntax> structs, FunctionEffects effects, int depth = 8) =>
        container == inner || (structs.TryGetValue(container, out var s) ? depth > 0 && s.Fields.Any(f => ContainsType(f.Type, inner, structs, effects, depth - 1)) : !effects.IsScalar(container));

    private sealed record BindingPlan(
        List<Candidate> Candidates, ProgramFunctions Program, HashSet<string> UsedNames, int? CallSiteOrdinal,
        IReadOnlyDictionary<string, string>? CallerAliased, IReadOnlySet<string>? CallerUnaliased, IReadOnlyDictionary<string, HashSet<string>>? CallerAliases)
    {
        public FunctionEffects Effects => Program.Effects;

        public Dictionary<ISyntax, Access> AccessCache { get; } = new(ReferenceEqualityComparer.Instance);
    }

    private sealed class Candidate(string placeholder, int slot, ParameterSyntax parameter, ExpressionSyntax argument, ExpressionSyntax writtenArgument, bool isDefault, bool writesParameter)
    {
        public string Placeholder { get; } = placeholder;
        public int Slot { get; } = slot;
        public ParameterSyntax Parameter { get; } = parameter;
        public ExpressionSyntax Argument { get; set; } = argument;
        public ExpressionSyntax WrittenArgument { get; } = writtenArgument;
        public bool IsDefault { get; } = isDefault;
        public bool WritesParameter { get; } = writesParameter;
        public bool HasEffects, KeepAtCall, Eliminated;
    }

    private sealed class OrderedRead(string name, Func<ISyntax, bool> disturbs, bool disturbed) : ReadCount
    {
        public bool Found { get; private set; }
        protected override void Add(string identifier) { if (disturbed && identifier == name) Found = true; }
        protected override void VisitFunctionCall(FunctionCall node) { if (Found) return; base.VisitFunctionCall(node); if (!Found && !disturbed && disturbs(node)) disturbed = true; }
        protected override void VisitQualifiedCall(QualifiedCallSyntax node) { if (Found) return; base.VisitQualifiedCall(node); if (!Found && !disturbed && disturbs(node)) disturbed = true; }
        protected override void VisitAssignment(AssignmentSyntax node) { if (Found) return; base.VisitAssignment(node); if (!Found && !disturbed && disturbs(node)) disturbed = true; }
        protected override void VisitPostfixMutation(PostfixMutationSyntax node) { if (Found) return; base.VisitPostfixMutation(node); if (!Found && !disturbed && disturbs(node)) disturbed = true; }
    }

    // Unified sinking over expressions (&&, ||, ?:, switch) and statement blocks (if/else, switch).
    private sealed class Regions(FunctionSyntax function, FunctionCall call, IReadOnlyList<Candidate> candidates, BindingPlan plan, Func<string, string>? spell) : SyntaxRewriter
    {
        private readonly Dictionary<string, Candidate> byName = candidates.ToDictionary(c => c.Placeholder, StringComparer.Ordinal);
        private readonly List<Region> created = [];
        private bool writing;
        private int ordinal, nextGroup, loopDepth;
        private Region current = new(0);

        public ISyntax Place(ISyntax body)
        {
            var outermost = Enter(0);
            Rewrite(body);
            // Decide in reverse order so a bound default adds its reads of earlier candidates before those are decided.
            for (var i = candidates.Count - 1; i >= 0; i--) Decide(outermost, candidates[i]);
            // Preserve source/parameter binding order within each region.
            foreach (var region in created) region.Binds.Reverse();

            writing = true;
            ordinal = 0;
            var root = Enter(0);
            return body switch
            {
                ExpressionSyntax expression => WrittenExpression(root, expression),
                BlockSyntax block => WrittenBlock(root, block),
                _ => throw new InternalCompilerError($"Unexpected body '{body.GetType().Name}' in CallExpansion.Regions."),
            };
        }

        private void Decide(Region region, Candidate candidate)
        {
            var reading = region.Inside.Where(r => r.Reads(candidate.Placeholder) > 0).ToList();
            if ((region.Direct.ContainsKey(candidate.Placeholder) && region.Reads(candidate.Placeholder) >= 2) || reading.Select(r => r.Group).Distinct().Count() >= 2)
            {
                region.Binds.Add(candidate);
                foreach (var other in candidates.Where(o => !ReferenceEquals(o, candidate) && ReadCount.Mentions(candidate.Argument, o.Placeholder)))
                    region.Direct[other.Placeholder] = region.Direct.GetValueOrDefault(other.Placeholder) + CountReadsWeighted(candidate.Argument, other.Placeholder);
                return;
            }
            foreach (var inside in reading) Decide(inside, candidate);
        }

        private Region Enter(int group)
        {
            if (writing) return current = created[ordinal++];
            var region = new Region(group);
            created.Add(region);
            return current = region;
        }

        private Region Nested(Region parent, int group)
        {
            var region = Enter(group);
            if (!writing) { parent.Inside.Add(region); region.Around = parent; }
            return region;
        }

        private ExpressionSyntax WrittenExpression(Region region, ExpressionSyntax expression)
        {
            var bindings = writing ? AllocateBindings(region) : [];
            var rewritten = (ExpressionSyntax)Rewrite(expression);
            return !writing || bindings.Count == 0 ? rewritten : new BoundArgumentsExpressionSyntax(bindings, rewritten).From(expression);
        }

        private BlockSyntax WrittenBlock(Region region, BlockSyntax block)
        {
            var bindings = writing ? AllocateBindings(region) : [];
            var rewritten = base.RewriteBlock(block);
            return !writing || bindings.Count == 0 ? rewritten : new BlockSyntax([.. bindings, .. rewritten.Statements]).From(block);
        }

        private List<StatementSyntax> AllocateBindings(Region region)
        {
            if (region.Binds.Count == 0) return [];
            var statements = new List<StatementSyntax>(region.Binds.Count);
            foreach (var candidate in region.Binds)
                region.Locals[candidate.Placeholder] = EmitBinding(
                    ResolveArgument(region, candidate.Argument), candidate.Parameter.Type, candidate.Slot,
                    OriginFor(function, call, candidate, spell, isSunk: true), plan.UsedNames, plan.CallSiteOrdinal, statements);
            return statements;
        }

        private ExpressionSyntax ResolveArgument(Region region, ExpressionSyntax argument)
        {
            var subs = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
            foreach (var other in candidates)
                if (ReadCount.Mentions(argument, other.Placeholder))
                    subs[other.Placeholder] = region.LocalFor(other.Placeholder) is { } local
                        ? new IdentifierSyntax(local.Identifier).Reads(local.CompilerStorage)
                        : ResolveArgument(region, other.Argument);
            return subs.Count == 0 ? argument : ParameterSubstitution.Substitute(argument, subs, origins: null, plan.Program.Names);
        }

        private ExpressionSyntax GuardedExpression(ExpressionSyntax operand, Region parent, int group) =>
            loopDepth > 0 ? (ExpressionSyntax)Rewrite(operand) : InRegion(parent, group, r => WrittenExpression(r, operand));

        private BlockSyntax GuardedBlock(BlockSyntax block, Region parent, int group) =>
            loopDepth > 0 ? base.RewriteBlock(block) : InRegion(parent, group, r => WrittenBlock(r, block));

        private T InRegion<T>(Region parent, int group, Func<Region, T> visit)
        {
            var outer = current;
            var region = Nested(parent, group);
            try { return visit(region); }
            finally { current = outer; }
        }

        protected override ExpressionSyntax RewriteIdentifierValue(IdentifierSyntax node)
        {
            if (!byName.TryGetValue(node.Identifier, out var candidate)) return node;
            if (!writing) { current.Direct[node.Identifier] = current.Direct.GetValueOrDefault(node.Identifier) + (loopDepth > 0 ? 2 : 1); return node; }
            return current.LocalFor(candidate.Placeholder) is { } local
                ? new IdentifierSyntax(local.Identifier).Reads(local.CompilerStorage).From(node)
                : ResolveArgument(current, candidate.Argument);
        }

        protected override ExpressionSyntax RewriteBinaryExpressionValue(BinaryExpressionSyntax node)
        {
            if (node.Operator.Symbol is not ("&&" or "||")) return base.RewriteBinaryExpressionValue(node);
            var parts = new List<ExpressionSyntax>();
            void Flatten(ExpressionSyntax expr) { if (expr is BinaryExpressionSyntax bin && bin.Operator.Symbol == node.Operator.Symbol) { Flatten(bin.Left); Flatten(bin.Right); } else parts.Add(expr); }
            Flatten(node);
            return RewriteChain(parts, 0, node.Operator);
        }

        private ExpressionSyntax RewriteChain(List<ExpressionSyntax> parts, int index, Operator op)
        {
            var left = (ExpressionSyntax)Rewrite(parts[index]);
            if (index == parts.Count - 1) return left;
            if (loopDepth > 0) return new BinaryExpressionSyntax(left, RewriteChain(parts, index + 1, op), op);
            return InRegion(current, ++nextGroup, region =>
            {
                var bindings = writing ? AllocateBindings(region) : [];
                var tail = RewriteChain(parts, index + 1, op);
                var guarded = !writing || bindings.Count == 0 ? tail : new BoundArgumentsExpressionSyntax(bindings, tail).From(parts[index + 1]);
                return new BinaryExpressionSyntax(left, guarded, op);
            });
        }

        protected override ExpressionSyntax RewriteConditionalExpressionValue(ConditionalExpressionSyntax node)
        {
            var (parent, group) = (current, ++nextGroup);
            var (condition, whenTrue, whenFalse) = ((ExpressionSyntax)Rewrite(node.Condition), GuardedExpression(node.WhenTrue, parent, group), GuardedExpression(node.WhenFalse, parent, group));
            return ReferenceEquals(condition, node.Condition) && ReferenceEquals(whenTrue, node.WhenTrue) && ReferenceEquals(whenFalse, node.WhenFalse) ? node : node.With(condition, whenTrue, whenFalse);
        }

        protected override ExpressionSyntax RewriteSwitchExpressionValue(SwitchExpressionSyntax node)
        {
            var (parent, group) = (current, ++nextGroup);
            var subject = (ExpressionSyntax)Rewrite(node.Subject);
            return node.With(subject, node.Arms.Select(a => a.With(a.Patterns, GuardedExpression(a.Value, parent, group))).ToList(), node.DefaultValue.Map(v => GuardedExpression(v, parent, group)));
        }

        protected override IfElseSyntax RewriteIfElse(IfElseSyntax node)
        {
            var (parent, group) = (current, ++nextGroup);
            var (condition, thenBlock, elseBlock) = ((ExpressionSyntax)Rewrite(node.Condition), GuardedBlock(node.ThenBlock, parent, group), node.ElseBlock.Map(b => GuardedBlock(b, parent, group)));
            return ReferenceEquals(condition, node.Condition) && ReferenceEquals(thenBlock, node.ThenBlock) && (!node.ElseBlock.HasValue || ReferenceEquals(elseBlock.Value, node.ElseBlock.Value))
                ? node : new IfElseSyntax(condition, thenBlock, elseBlock).From(node);
        }

        protected override SwitchSyntax RewriteSwitch(SwitchSyntax node)
        {
            var (parent, group) = (current, ++nextGroup);
            var subject = (ExpressionSyntax)Rewrite(node.Subject);
            return new SwitchSyntax(subject, node.Cases.Select(c => new SwitchCaseSyntax(c.Patterns, GuardedBlock(c.Block, parent, group)).From(c)).ToList(), node.DefaultBlock.Map(b => GuardedBlock(b, parent, group))).From(node);
        }

        protected override WhileSyntax RewriteWhile(WhileSyntax node) => InLoop(() => base.RewriteWhile(node));
        protected override DoWhileSyntax RewriteDoWhile(DoWhileSyntax node) => InLoop(() => base.RewriteDoWhile(node));
        protected override ForSyntax RewriteFor(ForSyntax node)
        {
            var init = node.Initializer.Map(s => (StatementSyntax)Rewrite(s));
            return InLoop(() => new ForSyntax(init, node.Condition.Map(e => (ExpressionSyntax)Rewrite(e)), node.Increment.Map(e => (ExpressionSyntax)Rewrite(e)), base.RewriteBlock(node.Body)).From(node));
        }

        protected override RangeForSyntax RewriteRangeFor(RangeForSyntax node)
        {
            var start = (ExpressionSyntax)Rewrite(node.Start);
            return InLoop(() => node.With(start: start, end: (ExpressionSyntax)Rewrite(node.End), body: base.RewriteBlock(node.Body)));
        }

        private T InLoop<T>(Func<T> rewrite) { loopDepth++; try { return rewrite(); } finally { loopDepth--; } }

        private sealed class Region(int group)
        {
            public int Group { get; } = group;
            public Dictionary<string, int> Direct { get; } = new(StringComparer.Ordinal);
            public List<Region> Inside { get; } = [];
            public List<Candidate> Binds { get; } = [];
            public Dictionary<string, IdentifierSyntax> Locals { get; } = new(StringComparer.Ordinal);
            public Region? Around { get; set; }
            public IdentifierSyntax? LocalFor(string placeholder) => Locals.TryGetValue(placeholder, out var local) ? local : Around?.LocalFor(placeholder);
            public int Reads(string name) => Direct.GetValueOrDefault(name) + Inside.Sum(r => r.Reads(name));
        }
    }
}
