using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Validates closed fixed-layout unions and erases them to ordinary explicitly laid-out
/// aggregates plus direct tag branches before SDK and target lowering.
/// </summary>
internal static class FixedUnionLowerer
{
    // Every member the lowering gives a union starts with this prefix: the tag, the payload bytes
    // and the case views over them.
    private const string LoweredMemberPrefix = "__rs_union_";
    internal const string TagFieldName = LoweredMemberPrefix + "tag";
    private const string PayloadFieldPrefix = LoweredMemberPrefix + "payload_";

    /// <summary>The prefix of the physical name of a case field, which lives in the shared payload.</summary>
    private const string CaseFieldPrefix = LoweredMemberPrefix + "case_";

    // The one field of a case of a scalar or enum type.
    private const string ScalarCaseField = "value";

    internal static int? StorageSize(string type, NameBinding binding) =>
        type.StartsWith("ptr<", StringComparison.Ordinal) ? null : ConstantFolder.ScalarSize(type, binding);

    private static string CaseFieldName(int tag, string sourceName) => $"{CaseFieldPrefix}{tag}_{sourceName}";

    public static ProgramSyntax LowerOrThrow(ProgramSyntax program, NameBinding binding) =>
        LowerOrThrow(program, binding, out _);

    public static ProgramSyntax LowerOrThrow(
        ProgramSyntax program,
        NameBinding binding,
        out IReadOnlyDictionary<string, UnionLayout> unionLayouts)
    {
        if (program.Unions.Count == 0)
        {
            if (TypePatternFinder.FirstIn(program) is { } at)
            {
                throw Diagnostics.Error(
                    at,
                    DiagnosticCodes.FixedUnionPattern,
                    "C# type/declaration patterns are only supported when the switch subject is a fixed union.");
            }

            unionLayouts = new Dictionary<string, UnionLayout>(StringComparer.Ordinal);
            return program;
        }

        // A value of a case's type passed for a union parameter is first a local of the union's type, so every argument
        // the lowering meets for one is a union.
        program = UnionArgumentConversion.Convert(program, binding);

        // Only this lowering builds the union a helper returns, and it fills the value of one computed by statements in a
        // union local declared or assigned with it (#3896): every other use of that value is stored first in such a local,
        // where ArgumentEvaluation stores the value of any helper computed by statements.
        if (UnionValuedCalls(program, binding.Names) is { Count: > 0 } unionValued)
        {
            program = ArgumentEvaluation.Evaluate(program, binding, unionValued);
        }

        // A call the lowering expands by name puts each argument wherever the body names its parameter, so an argument
        // with effects is first held as for any other call (#2753): the arguments of the calls it expanded are evaluated
        // where ArgumentEvaluation says, and so is the value of a helper computed by statements that the lowering cannot
        // fill in place (#2929); then the program is lowered again, until the holding changes nothing, since a helper
        // whose expression the holding gives a local is computed by statements in turn.
        var engine = new Engine(program, binding);
        var lowered = engine.Lower();
        while (engine.Expanded.Count != 0)
        {
            var held = ArgumentEvaluation.Evaluate(program, binding, engine.Expanded);
            if (ReferenceEquals(held, program))
            {
                break;
            }

            program = held;
            engine = new Engine(program, binding);
            lowered = engine.Lower();
        }

        unionLayouts = engine.Layouts;
        return lowered;
    }

    // Calls that need a place before union conversion, including a missing aggregate that a union can hold.
    private static HashSet<FunctionCall> UnionValuedCalls(ProgramSyntax program, ConstantNames names)
    {
        var unions = program.Unions.Select(union => union.Name).ToHashSet(StringComparer.Ordinal);
        var helpers = program.Functions
            .Where(function => unions.Contains(function.Type) && InlineValueStatementContract.IsStatementBodiedValueHelper(function, names))
            .Select(function => function.Name)
            .ToHashSet(StringComparer.Ordinal);
        return new HashSet<FunctionCall>(
            program.Functions
                .SelectMany(function => ArgumentCapture.CallCollector.Collect(function.Block))
                .Where(call => helpers.Contains(call.Name) || call.MissingVariant is not null),
            ReferenceEqualityComparer.Instance);
    }

    // The switch that holds a type/declaration pattern, which has no place of its own.
    private sealed class TypePatternFinder : SyntaxWalker
    {
        private SourceSpan? first;

        public static SourceSpan? FirstIn(ProgramSyntax program)
        {
            var finder = new TypePatternFinder();
            finder.Visit(program);
            return finder.first;
        }

        protected override void VisitSwitch(SwitchSyntax node)
        {
            if (node.Cases.Any(@case => @case.Patterns.Any(pattern => pattern.TypePattern.HasValue)))
            {
                first ??= node.Span;
            }

            base.VisitSwitch(node);
        }

        protected override void VisitSwitchExpression(SwitchExpressionSyntax node)
        {
            if (node.Arms.Any(arm => arm.Patterns.Any(pattern => pattern.TypePattern.HasValue)))
            {
                first ??= node.Span;
            }

            base.VisitSwitchExpression(node);
        }
    }

    private sealed class Engine
    {

        private readonly ProgramSyntax program;
        private readonly IReadOnlyDictionary<string, StructSyntax> structures;
        private readonly IReadOnlySet<string> enumTypes;
        private readonly IReadOnlyDictionary<string, UnionLayout> unions;
        private readonly ExpressionTypes types;
        private readonly IReadOnlyDictionary<string, FunctionSyntax> functionsByName;
        private readonly IReadOnlyDictionary<string, FunctionSyntax> receiverFunctionsByName;
        private readonly ProgramFunctions programFunctions;
        private readonly Dictionary<string, UnionProjection> unionProjections = new(StringComparer.Ordinal);
        private readonly UnionScope globals;
        private FunctionSyntax? rewrittenFunction;
        private int generatedStorageCaptureOrdinal;
        private readonly NameBinding binding;

        private const int MaxHoistedCases = 6;
        private const int MaxHoistedExpressionWork = 160;

        private bool IsParameter(string name) => rewrittenFunction?.Parameters.Any(parameter => parameter.Name == name) == true;
        private readonly StaticMethodSpellings spellings;

        // The calls of the program this engine lowers that it expands by name, kept by reference.
        private readonly HashSet<FunctionCall> expanded = new(ReferenceEqualityComparer.Instance);

        // For each call of a body this engine copies by statement, the call of the function's declaration it comes
        // from (#2920), which ParameterSubstitution hands back.
        private readonly Dictionary<FunctionCall, FunctionCall> copiedFrom = new(ReferenceEqualityComparer.Instance);

        private bool recordingExpansions = true;

        public IReadOnlySet<FunctionCall> Expanded => expanded;

        public IReadOnlyDictionary<string, UnionLayout> Layouts => unions;

        // Records that the call is expanded by name, and so, when it is a copy, that the declaration's call it comes
        // from is: holding that call's arguments holds them in every copy. Returns the call.
        private FunctionCall Expand(FunctionCall call)
        {
            if (!recordingExpansions)
            {
                return call;
            }

            expanded.Add(call);
            if (copiedFrom.TryGetValue(call, out var origin))
            {
                expanded.Add(origin);
            }

            return call;
        }

        public Engine(ProgramSyntax program, NameBinding binding)
        {
            this.program = program;
            spellings = StaticMethodSpellings.Build(program);
            structures = program.Structs.ToDictionary(structure => structure.Name, StringComparer.Ordinal);
            enumTypes = program.Enums.Select(enumeration => enumeration.Name).ToHashSet(StringComparer.Ordinal);
            this.binding = binding;
            // Cache the bound functions on program so Fill, Discarded, purity checks and projections read through the one table (#4048).
            programFunctions = ProgramFunctions.Of(program, binding);
            unions = BuildLayouts();
            types = new ExpressionTypes(program, binding);
            globals = new UnionScope(types.ProgramScope(binding.Names));
            functionsByName = program.Functions
                .Where(function => function.Parameters.FirstOrDefault() is not { IsReceiver: true })
                .GroupBy(function => function.Name, StringComparer.Ordinal)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
            receiverFunctionsByName = program.Functions
                .Where(function => function.Parameters.FirstOrDefault() is { IsReceiver: true })
                .GroupBy(function => function.Name, StringComparer.Ordinal)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        }

        public ProgramSyntax Lower()
        {
            PopulateUnionProjections();
            var declarations = program.TopLevelDeclarations
                .Select(declaration => RewriteDeclaration(declaration, globals, declareInScope: false).From(declaration))
                .ToList();
            var functions = program.Functions.Select(RewriteFunction).ToList();
            var aggregates = program.Structs.Select(FlattenUnionFields).ToList();
            var physicalLayouts = unions.Values
                .OrderBy(layout => layout.Ordinal)
                .Select(layout => layout.PhysicalStructure)
                .ToList();

            var lowered = program.With(
                unions: [],
                structs: aggregates.Concat(physicalLayouts).ToList(),
                topLevelDeclarations: declarations,
                functions: functions);
            AssertErased(lowered);
            return lowered;
        }

        // A single union field is spread into the aggregate's own explicit layout. An array of unions
        // stays a field of the union's physical layout, one element per slot, as an aggregate array
        // field does, so field paths such as pool.slots[i] index it like a local union array.
        private StructSyntax FlattenUnionFields(StructSyntax structure)
        {
            if (!structure.Fields.Any(field => unions.ContainsKey(field.Type) && !field.ArrayLength.HasValue))
            {
                return structure;
            }

            foreach (var field in structure.Fields)
            {
                if (field.ArrayLength.HasValue)
                {
                    throw Diagnostics.Error(structure.Span, DiagnosticCodes.FixedUnionLayout,
                        $"Aggregate '{structure.Name}' combines fixed union field storage with array field '{field.Name}'; keep the array in an aggregate without single union fields.");
                }

                if (!unions.ContainsKey(field.Type) && StorageSize(field.Type) is null)
                {
                    throw Diagnostics.Error(structure.Span, DiagnosticCodes.FixedUnionLayout,
                        $"Aggregate '{structure.Name}' combines fixed union field storage with unsupported nested field '{field.Name}' of type '{field.Type}'; arbitrary nested aggregates remain unsupported.");
                }
            }

            // Laid out by the one rule of an aggregate's bytes (StructElementLayout), a union field by its physical
            // layout's bytes, which sizeof and offsetof measure it by too.
            int? FieldBytes(StructFieldSyntax field) =>
                unions.TryGetValue(field.Type, out var union) ? union.PhysicalStructure.ExplicitSize : StorageSize(field.Type);
            var offsets = StructElementLayout.OffsetsOf(structure.Fields, FieldBytes)
                          ?? throw new InternalCompilerError($"A field of '{structure.Name}' was checked before it was laid out.");
            var fields = new List<StructFieldSyntax>();
            foreach (var field in structure.Fields)
            {
                var offset = offsets[field.Name];
                if (unions.TryGetValue(field.Type, out var layout))
                {
                    fields.AddRange(layout.PhysicalStructure.Fields.Select(physical => new StructFieldSyntax(
                        physical.Type,
                        FlattenedName(field.Name, physical.Name),
                        offset + physical.StorageOffset!.Value)
                    {
                        Union = physical.Union! with { SpreadFrom = field.Name, HeldAs = field.Type },
                    }));
                }
                else
                {
                    fields.Add(new StructFieldSyntax(field.Type, field.Name, offset, field.ArrayLength));
                }
            }

            return new StructSyntax(
                structure.Name,
                fields,
                structure.Conformances,
                structure.DeclarationKind,
                explicitSize: StructElementLayout.BytesOf(structure, FieldBytes)
                              ?? throw new InternalCompilerError($"A field of '{structure.Name}' was checked before it was laid out."));
        }

        private IReadOnlyDictionary<string, UnionLayout> BuildLayouts()
        {
            var result = new Dictionary<string, UnionLayout>(StringComparer.Ordinal);
            for (var ordinal = 0; ordinal < program.Unions.Count; ordinal++)
            {
                var union = program.Unions[ordinal];
                if (union.TypeParameters.Count != 0)
                {
                    throw Diagnostics.Error(union.Span, DiagnosticCodes.FixedUnionLayout, $"Open generic union '{union.Name}' reached fixed-union lowering; generic unions must be closed and erased by constrained specialization first.");
                }

                if (union.CaseTypes.Count > 256)
                {
                    throw Diagnostics.Error(union.Span, DiagnosticCodes.FixedUnionLayout, $"Fixed union '{spellings.TypeName(union.Name)}' declares {union.CaseTypes.Count} cases, but its u8 tag supports at most 256.");
                }

                var duplicate = union.CaseTypes.GroupBy(type => type, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
                if (duplicate is not null)
                {
                    throw Diagnostics.Error(union.Span, DiagnosticCodes.FixedUnionLayout, $"Fixed union '{spellings.TypeName(union.Name)}' declares duplicate or equivalent case type '{spellings.TypeName(duplicate.Key)}'; case-to-union conversion would be ambiguous.");
                }

                var cases = union.CaseTypes.Select((caseType, tag) => BuildCase(union, caseType, tag)).ToList();
                var bytes = StructElementLayout.UnionBytesOf(cases.Select(@case => (int?)@case.Size))
                            ?? throw new InternalCompilerError($"Fixed union '{union.Name}' has a case with no measure.");
                var payloadSize = bytes - StructElementLayout.UnionTagBytes;
                var fields = Enumerable.Range(0, payloadSize)
                    .Select(index => LayoutMember("u8", PayloadName(index), StructElementLayout.UnionTagBytes + index, isCaseField: false))
                    .ToList();
                fields.AddRange(cases.SelectMany(@case => @case.Fields.Select(field =>
                    LayoutMember(field.Type, field.PhysicalName, StructElementLayout.UnionTagBytes + field.Offset, isCaseField: true, @case.Type))));
                fields.Add(LayoutMember("u8", TagFieldName, 0, isCaseField: false));
                var physical = new StructSyntax(
                    union.Name,
                    fields,
                    [],
                    AggregateDeclarationKind.Struct,
                    explicitSize: bytes);
                result.Add(union.Name, new UnionLayout(union.Name, ordinal, cases, payloadSize, physical));
            }

            return result;
        }

        private int? StorageSize(string type) => FixedUnionLowerer.StorageSize(type, binding);

        // A case laid out as any value of its type is (StructElementLayout): a scalar or an enum by the bytes sizeof gives
        // it, a struct by its fields one after another, with a nested one's in its place.
        private CaseLayout BuildCase(UnionSyntax union, string caseType, int tag)
        {
            if (StorageSize(caseType) is { } scalarSize)
            {
                return new CaseLayout(
                    caseType,
                    tag,
                    scalarSize,
                    [new CaseField(caseType, [ScalarCaseField], CaseFieldName(tag, ScalarCaseField), 0)],
                    []);
            }

            if (program.Unions.Any(other => other.Name == caseType))
            {
                throw Diagnostics.Error(union.Span, DiagnosticCodes.FixedUnionLayout, $"Fixed union '{union.Name}' case '{caseType}' is another union; a union case cannot hold another union.");
            }

            if (caseType == ExpressionTypes.StringType)
            {
                throw Diagnostics.Error(union.Span, DiagnosticCodes.StringUse, $"Strings are compile-time only for now: union '{union.Name}' would hold one at run time in its case 'string'. Choose by a `const string` or a `string` parameter instead.");
            }

            if (!structures.TryGetValue(caseType, out var structure))
            {
                var managedReason = caseType is "void" || caseType.StartsWith("ptr<", StringComparison.Ordinal)
                    ? " is not a storable fixed value"
                    : " is unknown or is not a concrete fixed-layout struct";
                throw Diagnostics.Error(union.Span, DiagnosticCodes.FixedUnionLayout, $"Fixed union '{union.Name}' case '{caseType}'{managedReason}.");
            }

            var aggregates = new List<CaseAggregate>();
            CheckCaseFields(union, caseType, structure, [], aggregates, [caseType]);
            var layout = StructElementLayout.Of(
                structure,
                structures,
                type => StorageSize(type) ?? throw new InternalCompilerError($"Case field type '{type}' was checked before it was laid out."));
            var fields = layout.Fields.Select(field => new CaseField(field.Type, field.Names, CaseFieldName(tag, field.Path), field.Offset)).ToList();
            return new CaseLayout(caseType, tag, layout.Stride, fields, aggregates);
        }

        // Refuses a case field the layout cannot hold, and records the type of each nested struct by its path,
        // which a case view can name (`pacer.motion`). The case's scalar fields are laid out as StructElementLayout lays
        // out an array element: `Pacer { PatrolMotion motion; bool on; }` holds motion.x, motion.y, motion.steps,
        // motion.facingLeft, then on, the same bytes as a case written with those fields by hand.
        private void CheckCaseFields(
            UnionSyntax union,
            string caseType,
            StructSyntax structure,
            IReadOnlyList<string> prefix,
            List<CaseAggregate> aggregates,
            HashSet<string> enclosing)
        {
            foreach (var field in structure.Fields)
            {
                IReadOnlyList<string> names = [.. prefix, field.Name];
                var path = string.Join('.', names);
                if (field.ArrayLength.HasValue)
                {
                    throw Diagnostics.Error(structure.Span, DiagnosticCodes.FixedUnionLayout,
                        $"Fixed union '{union.Name}' case '{caseType}' field '{path}' is an array; a union case cannot hold an array yet.");
                }

                if (StorageSize(field.Type) is not null)
                {
                    continue;
                }

                if (program.Unions.Any(other => other.Name == field.Type))
                {
                    throw Diagnostics.Error(structure.Span, DiagnosticCodes.FixedUnionLayout,
                        $"Fixed union '{union.Name}' case '{caseType}' field '{path}' is the union '{field.Type}'; a union case cannot hold another union.");
                }

                if (!structures.TryGetValue(field.Type, out var nested))
                {
                    throw Diagnostics.Error(structure.Span, DiagnosticCodes.FixedUnionLayout,
                        $"Fixed union '{union.Name}' case '{caseType}' field '{path}' has unsupported nested or managed type '{field.Type}'; a case holds integers, bools, enums and fixed-layout structs of them.");
                }

                if (nested.ExplicitSize.HasValue)
                {
                    throw Diagnostics.Error(structure.Span, DiagnosticCodes.FixedUnionLayout,
                        $"Fixed union '{union.Name}' case '{caseType}' field '{path}' has type '{field.Type}', which has an explicit layout; a union case holds only structs laid out field after field.");
                }

                if (nested.Fields.Any(member => program.Unions.Any(other => other.Name == member.Type)))
                {
                    throw Diagnostics.Error(structure.Span, DiagnosticCodes.FixedUnionLayout,
                        $"Fixed union '{union.Name}' case '{caseType}' field '{path}' has type '{field.Type}', which holds a union field; a union case cannot hold another union.");
                }

                if (!enclosing.Add(field.Type))
                {
                    throw Diagnostics.Error(structure.Span, DiagnosticCodes.FixedUnionLayout,
                        $"Fixed union '{union.Name}' case '{caseType}' field '{path}' has type '{field.Type}', which contains itself.");
                }

                aggregates.Add(new CaseAggregate(names, field.Type));
                CheckCaseFields(union, caseType, nested, names, aggregates, enclosing);
                enclosing.Remove(field.Type);
            }
        }

        private FunctionSyntax RewriteFunction(FunctionSyntax function)
        {
            rewrittenFunction = function;
            var scope = globals.CreateChild();
            foreach (var parameter in function.Parameters)
            {
                scope.Declare(parameter.Name, parameter.Type);
            }

            var parameters = function.Parameters.Select(parameter => new ParameterSyntax(
                parameter.Type,
                parameter.Name,
                parameter.DefaultValue.Map(value => RewriteExpression(value, scope)),
                parameter.IsReceiver,
                parameter.IsRef, parameter.IsImplicitReceiver)
            {
                ArrayLength = parameter.ArrayLength,
                Attributes = parameter.Attributes,
            }.From(parameter)).ToList();
            return new FunctionSyntax(
                function.Type,
                function.Name,
                parameters,
                RewriteBlock(function.Block, scope, function.Type),
                function.IsExpressionBodied,
                function.IsInline,
                function.IsPure,
                function.IsExtern,
                function.Attributes.Select(attribute => attribute with
                {
                    Arguments = attribute.Arguments.Select(argument => RewriteExpression(argument, scope)).ToList(),
                }).ToList(),
                function.IsCompilerGenerated).From(function).Rebuilt(function);
        }

        private BlockSyntax RewriteBlock(BlockSyntax block, UnionScope scope, string returnType)
        {
            var statements = new List<StatementSyntax>();
            foreach (var statement in block.Statements)
            {
                statements.AddRange(RewriteStatement(statement, scope, returnType));
            }

            return block.WithStatements(statements).From(block);
        }

        private IReadOnlyList<StatementSyntax> RewriteStatement(StatementSyntax statement, UnionScope scope, string returnType)
        {
            var statements = RewriteStatementCore(statement, scope, returnType).ToList();
            var captures = statements.OfType<DeclarationSyntax>()
                .Where(declaration => declaration.IsTransient)
                .Select(declaration => declaration.Name)
                .ToList();
            for (var index = captures.Count - 1; index >= 0; index--)
            {
                statements.Add(new TransientReleaseSyntax(captures[index]));
            }

            statements.ForEach(lowered => lowered.From(statement));
            return statements;
        }

        private IReadOnlyList<StatementSyntax> RewriteStatementCore(StatementSyntax statement, UnionScope scope, string returnType)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    return [RewriteBlock(nestedBlock, scope.CreateChild(), returnType)];
                case ConstDeclarationSyntax constant:
                    {
                        var rewritten = new ConstDeclarationSyntax(
                            constant.TypeAnnotation,
                            constant.Name,
                            RewriteExpression(constant.Value, scope));
                        types.DeclareConstant(scope.Types, constant);
                        return [rewritten];
                    }
                case DeclarationSyntax { Initialization.HasValue: true, Initialization.Value: FunctionCall call } declaration
                    when TryFillValue(declaration, call, declaration.Name, declaration, scope, returnType, out var filled):
                    return filled;
                case ExpressionStatementSyntax { Expression: AssignmentSyntax { Left: IdentifierLValue target, Right: FunctionCall call } }
                    when TryFillValue(statement, call, target.Identifier, null, scope, returnType, out var filled):
                    return filled;
                case DeclarationSyntax declaration:
                    {
                        var prelude = new List<StatementSyntax>();
                        var rewritten = RewriteDeclaration(declaration, scope, declareInScope: true, prelude);
                        return prelude.Append(rewritten).ToList();
                    }
                case ExpressionStatementSyntax { Expression: AssignmentSyntax assignment }
                    when assignment.OperatorSymbol == "=" && TryUnionTarget(assignment.Left, scope, out var layout):
                    return ExpandUnionAssignment(assignment.Left, assignment.Right, layout, scope);
                // `target = S { u: w };` for a struct with a union field: the initializer spreads the union field as a declaration's does.
                case ExpressionStatementSyntax { Expression: AssignmentSyntax { Right: StructInitializerSyntax { Type: not null } } initializerAssignment }
                    when initializerAssignment.OperatorSymbol == "="
                         && LValueTypeOf(initializerAssignment.Left, scope) is { } initializedType
                         && structures.TryGetValue(initializedType, out var initialized)
                         && initialized.Fields.Any(field => unions.ContainsKey(field.Type)):
                    {
                        var prelude = new List<StatementSyntax>();
                        var spread = RewriteAggregateInitializer(initializerAssignment.Right, initialized, scope, prelude);
                        prelude.Add(new ExpressionStatementSyntax(new AssignmentSyntax(RewriteLValue(initializerAssignment.Left, scope), "=", spread)));
                        return prelude;
                    }
                case ExpressionStatementSyntax { Expression: FunctionCall call }
                    when CopiedFunction(call, scope, statement: true) is { } helper:
                    {
                        return [StatementCopy(helper, Expand(call), scope.CreateChild(), returnType)];
                    }
                case ExpressionStatementSyntax expression:
                    {
                        var prelude = new List<StatementSyntax>();
                        var rewritten = new ExpressionStatementSyntax(RewriteExpression(expression.Expression, scope, prelude));
                        return prelude.Append(rewritten).ToList();
                    }
                case IfElseSyntax conditional:
                    {
                        var prelude = new List<StatementSyntax>();
                        var rewritten = new IfElseSyntax(
                            RewriteExpression(conditional.Condition, scope, prelude),
                            RewriteBlock(conditional.ThenBlock, scope.CreateChild(), returnType),
                            conditional.ElseBlock.Map(block => RewriteBlock(block, scope.CreateChild(), returnType)));
                        return prelude.Append<StatementSyntax>(rewritten).ToList();
                    }
                case WhileSyntax loop:
                    return [new WhileSyntax(
                        RewriteScopedExpression(loop.Condition, scope),
                        RewriteBlock(loop.Body, scope.CreateChild(), returnType))];
                case DoWhileSyntax loop:
                    return [new DoWhileSyntax(
                        RewriteBlock(loop.Body, scope.CreateChild(), returnType),
                        RewriteScopedExpression(loop.Condition, scope))];
                case RangeForSyntax loop:
                    {
                        var child = scope.CreateChild();
                        child.Declare(loop.Identifier, loop.Type);
                        return [loop.With(
                            start: RewriteScopedExpression(loop.Start, scope),
                            end: RewriteScopedExpression(loop.End, scope),
                            body: RewriteBlock(loop.Body, child, returnType))];
                    }
                case ForSyntax loop:
                    {
                        var child = scope.CreateChild();
                        var initializers = loop.Initializer.Match(
                            initializer => RewriteStatement(initializer, child, returnType),
                            Array.Empty<StatementSyntax>);
                        var rewrittenBody = RewriteBlock(loop.Body, child.CreateChild(), returnType);
                        var increments = loop.Increment.Match(
                            increment => RewriteStatement(new ExpressionStatementSyntax(increment), child, returnType),
                            Array.Empty<StatementSyntax>);

                        var incrementStatement = increments.Count == 1
                            ? increments[0] as ExpressionStatementSyntax
                            : null;
                        Maybe<ExpressionSyntax> incrementSlot = incrementStatement is null
                            ? Maybe<ExpressionSyntax>.None
                            : Maybe.From(incrementStatement.Expression);

                        if (increments.Count != 0 && incrementSlot.HasNoValue)
                        {
                            // A for increment has one expression slot, while an atomic union
                            // conversion is an ordered payload-clear/copy/tag statement sequence.
                            // Execute that sequence at the normal increment point and before every
                            // continue owned by this loop; nested loops retain their own continues.
                            rewrittenBody = InjectIncrementBeforeContinues(
                                rewrittenBody,
                                () => loop.Increment.Match(
                                    increment => RewriteStatement(new ExpressionStatementSyntax(increment), child, returnType),
                                    Array.Empty<StatementSyntax>));
                            rewrittenBody.Statements.AddRange(increments);
                        }

                        var condition = loop.Condition.Map(value => RewriteScopedExpression(value, child));
                        var rewrittenLoop = InlineValueStatementLowerer.Loop(
                            initializers,
                            slot => new ForSyntax(slot, condition, incrementSlot, rewrittenBody));
                        // Each initializer statement releases the captures it declares itself (RewriteStatement).
                        return [rewrittenLoop];
                    }
                case SwitchSyntax @switch:
                    {
                        var prelude = new List<StatementSyntax>();
                        var subject = CaptureUnionStorage(@switch.Subject, scope, prelude, "switch subject");
                        var rewritten = RewriteSwitch(
                            new SwitchSyntax(subject, @switch.Cases, @switch.DefaultBlock).From(@switch),
                            scope,
                            returnType);
                        return prelude.Append(rewritten).ToList();
                    }
                case ReturnSyntax returned:
                    {
                        var prelude = new List<StatementSyntax>();
                        var rewrittenExpression = returned.Expression.Map(value =>
                            unions.TryGetValue(returnType, out var union)
                                ? ConvertToUnionInitializer(value, union, scope, prelude)
                                : RewriteExpression(value, scope, prelude));
                        return [new ReturnSyntax(rewrittenExpression.Map(value => WrapTransientCaptures(value, prelude)))];
                    }
                case BreakSyntax or ContinueSyntax:
                    return [statement];
                default:
                    throw new InternalCompilerError($"Fixed-union lowering does not recognize statement '{statement.GetType().Name}'.");
            }
        }

        private static BlockSyntax InjectIncrementBeforeContinues(
            BlockSyntax block,
            Func<IReadOnlyList<StatementSyntax>> incrementFactory)
        {
            var statements = new List<StatementSyntax>();
            foreach (var statement in block.Statements)
            {
                switch (statement)
                {
                    case ContinueSyntax:
                        statements.AddRange(incrementFactory());
                        statements.Add(statement);
                        break;
                    case IfElseSyntax conditional:
                        statements.Add(new IfElseSyntax(
                            conditional.Condition,
                            InjectIncrementBeforeContinues(conditional.ThenBlock, incrementFactory),
                            conditional.ElseBlock.Map(elseBlock =>
                                InjectIncrementBeforeContinues(elseBlock, incrementFactory))));
                        break;
                    case SwitchSyntax @switch:
                        statements.Add(new SwitchSyntax(
                            @switch.Subject,
                            @switch.Cases.Select(@case => new SwitchCaseSyntax(
                                @case.Patterns,
                                InjectIncrementBeforeContinues(@case.Block, incrementFactory)).From(@case)).ToList(),
                            @switch.DefaultBlock.Map(defaultBlock =>
                                InjectIncrementBeforeContinues(defaultBlock, incrementFactory))));
                        break;
                    case BlockSyntax nestedBlock:
                        statements.Add(InjectIncrementBeforeContinues(nestedBlock, incrementFactory));
                        break;
                    case ForSyntax or RangeForSyntax or WhileSyntax or DoWhileSyntax:
                        statements.Add(statement);
                        break;
                    default:
                        statements.Add(statement);
                        break;
                }
            }

            return block.WithStatements(statements);
        }

        private DeclarationSyntax RewriteDeclaration(
            DeclarationSyntax declaration,
            UnionScope scope,
            bool declareInScope,
            List<StatementSyntax>? prelude = null)
        {
            Maybe<ExpressionSyntax> initialization;
            if (declaration.Initialization.HasNoValue)
            {
                initialization = Maybe<ExpressionSyntax>.None;
            }
            else if (declaration.IsImmutable && declaration.ArrayLength.HasNoValue)
            {
                // A let holds its value as written, whatever its type: one of an aggregate is reported as such later.
                initialization = Maybe.From(RewriteExpression(declaration.Initialization.Value, scope, prelude));
            }
            else if (unions.TryGetValue(declaration.Type, out var layout))
            {
                initialization = declaration.ArrayLength.HasValue
                    ? Maybe.From<ExpressionSyntax>(RewriteUnionArrayInitializer(declaration.Initialization.Value, layout, scope, prelude))
                    : Maybe.From<ExpressionSyntax>(ConvertToUnionInitializer(declaration.Initialization.Value, layout, scope, prelude));
            }
            else if (structures.TryGetValue(declaration.Type, out var aggregate)
                     && aggregate.Fields.Any(field => unions.ContainsKey(field.Type)))
            {
                initialization = declaration.ArrayLength.HasValue
                    ? Maybe.From<ExpressionSyntax>(RewriteAggregateArrayInitializer(
                        declaration.Initialization.Value,
                        aggregate,
                        scope,
                        prelude))
                    : Maybe.From<ExpressionSyntax>(RewriteAggregateInitializer(
                        declaration.Initialization.Value,
                        aggregate,
                        scope,
                        prelude));
            }
            else
            {
                initialization = Maybe.From(RewriteExpression(declaration.Initialization.Value, scope, prelude));
            }

            var rewritten = declaration.With(arrayLength: declaration.ArrayLength.Map(value => RewriteExpression(value, scope)), initialization: initialization);
            if (declareInScope)
            {
                scope.Declare(declaration.Name, declaration.Type);
            }

            return rewritten;
        }

        private ArrayInitializerSyntax RewriteAggregateArrayInitializer(
            ExpressionSyntax expression,
            StructSyntax aggregate,
            UnionScope scope,
            List<StatementSyntax>? prelude)
        {
            if (expression is not ArrayInitializerSyntax array)
            {
                throw Diagnostics.Error(expression.Span, DiagnosticCodes.FixedUnionConversion,
                    $"Aggregate array of '{aggregate.Name}' with fixed-union fields requires an array initializer.");
            }

            return new ArrayInitializerSyntax(array.Elements.Select(element =>
                element is StructInitializerSyntax
                    ? RewriteAggregateInitializer(element, aggregate, scope, prelude)
                    : RewriteExpression(element, scope, prelude)));
        }

        private StructInitializerSyntax RewriteAggregateInitializer(
            ExpressionSyntax expression,
            StructSyntax aggregate,
            UnionScope scope,
            List<StatementSyntax>? prelude)
        {
            if (expression is not StructInitializerSyntax initializer)
            {
                throw Diagnostics.Error(expression.Span, DiagnosticCodes.FixedUnionConversion,
                    $"Aggregate '{aggregate.Name}' with fixed-union fields requires a named field initializer.");
            }

            var declaredFields = aggregate.Fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
            var fields = new List<StructFieldInitializerSyntax>();
            foreach (var field in initializer.Fields)
            {
                if (!declaredFields.TryGetValue(field.Name, out var declared) || !unions.TryGetValue(declared.Type, out var union))
                {
                    fields.Add(field.With(RewriteExpression(field.Expression, scope, prelude)));
                    continue;
                }

                // Each member of the union's layout, spread into the aggregate's (FlattenUnionFields), is reached through the
                // union field.
                var converted = ConvertToUnionInitializer(field.Expression, union, scope, prelude);
                fields.AddRange(converted.Fields.Select(unionField => new StructFieldInitializerSyntax(
                    [field.Name, .. unionField.Path],
                    unionField.Expression)));
            }

            return new StructInitializerSyntax(fields, initializer.Type);
        }

        private ArrayInitializerSyntax RewriteUnionArrayInitializer(
            ExpressionSyntax expression,
            UnionLayout layout,
            UnionScope scope,
            List<StatementSyntax>? prelude)
        {
            if (expression is not ArrayInitializerSyntax array)
            {
                throw Diagnostics.Error(expression.Span, DiagnosticCodes.FixedUnionConversion, $"Fixed union array of '{layout.Name}' requires an array initializer so every selected case is explicit.");
            }

            return new ArrayInitializerSyntax(array.Elements.Select(element =>
                ConvertToUnionInitializer(element, layout, scope, prelude)));
        }

        private StatementSyntax RewriteSwitch(SwitchSyntax @switch, UnionScope scope, string returnType)
        {
            if (TypeOf(@switch.Subject, scope) is not { } subjectType || !unions.TryGetValue(subjectType, out var layout))
            {
                if (@switch.Cases.SelectMany(@case => @case.Patterns).Any(pattern => pattern.TypePattern.HasValue))
                {
                    throw Diagnostics.Error(@switch.Span, DiagnosticCodes.FixedUnionPattern, "C# type/declaration patterns are only supported when the switch subject is a fixed union.");
                }

                return new SwitchSyntax(
                    RewriteExpression(@switch.Subject, scope),
                    @switch.Cases.Select(@case => new SwitchCaseSyntax(
                        @case.Patterns.Select(pattern => RewriteValuePattern(pattern, scope)).ToList(),
                        RewriteBlock(@case.Block, scope.CreateChild(), returnType)).From(@case)).ToList(),
                    @switch.DefaultBlock.Map(block => RewriteBlock(block, scope.CreateChild(), returnType))).From(@switch);
            }

            RequireStorageSubject(@switch.Subject, layout.Name);
            var matches = AnalyzePatterns(
                layout,
                @switch.Cases.Select((@case, index) => (Patterns: @case.Patterns, Index: index)),
                @switch.DefaultBlock.HasValue,
                @switch.Span);
            var loweredCases = new List<SwitchCaseSyntax>();
            foreach (var match in matches)
            {
                var child = scope.CreateCase(@switch.Cases[match.SourceIndex].Patterns);
                if (match.Pattern.Designation.Length != 0)
                {
                    child.DeclareView(match.Pattern.Designation, new CaseView(@switch.Subject, match.Case));
                }
                loweredCases.Add(new SwitchCaseSyntax(
                    new ConstantSyntax(match.Case.Tag.ToString()),
                    RewriteBlock(@switch.Cases[match.SourceIndex].Block, child, returnType)).From(@switch.Cases[match.SourceIndex]));
            }

            return new SwitchSyntax(
                TagAccess(RewriteExpression(@switch.Subject, scope)),
                loweredCases,
                Maybe<BlockSyntax>.None).From(@switch);
        }

        private ExpressionSyntax RewriteExpression(
            ExpressionSyntax expression,
            UnionScope scope,
            List<StatementSyntax>? prelude = null) =>
            RewriteExpressionCore(expression, scope, prelude).From(expression);

        private ExpressionSyntax RewriteExpressionCore(
            ExpressionSyntax expression,
            UnionScope scope,
            List<StatementSyntax>? prelude)
        {
            if (!scope.InsideHoistedSwitch && TryHoistUnionProjectionSwitch(expression, scope, prelude, out var hoisted))
            {
                return hoisted;
            }

            switch (expression)
            {
                // A name rooted at a case designation, read: the value of the scalar field it names, or of the whole
                // designation or nested struct, wherever a value of that type stands.
                case IdentifierSyntax or MemberAccessSyntax when TryResolveView(expression, scope, out var view, out var field):
                    return field is not null ? CaseFieldValue(view, field) : CaseViewValue(view);
                case AssignmentSyntax assignment:
                    if (TryUnionTarget(assignment.Left, scope, out _))
                    {
                        throw Diagnostics.Error(assignment.Span, DiagnosticCodes.FixedUnionAccess, "Fixed union assignment requires statement position so payload copy and tag commit remain atomic.");
                    }

                    return new AssignmentSyntax(
                        RewriteLValue(assignment.Left, scope),
                        assignment.OperatorSymbol,
                        RewriteExpression(assignment.Right, scope, prelude));
                case PostfixMutationSyntax mutation:
                    return new PostfixMutationSyntax(RewriteLValue(mutation.Target, scope), mutation.OperatorSymbol);
                case BinaryExpressionSyntax binary when binary.Operator == Operator.And || binary.Operator == Operator.Or:
                    return binary.With(
                        RewriteExpression(binary.Left, scope, prelude),
                        RewriteScopedExpression(binary.Right, scope));
                case BinaryExpressionSyntax binary:
                    return binary.With(RewriteExpression(binary.Left, scope, prelude), RewriteExpression(binary.Right, scope, prelude));
                case UnaryExpressionSyntax unary:
                    return new UnaryExpressionSyntax(unary.OperatorSymbol, RewriteExpression(unary.Operand, scope, prelude));
                case ConditionalExpressionSyntax conditional:
                    return new ConditionalExpressionSyntax(
                        RewriteExpression(conditional.Condition, scope, prelude),
                        RewriteScopedExpression(conditional.WhenTrue, scope),
                        RewriteScopedExpression(conditional.WhenFalse, scope));
                case SwitchExpressionSyntax @switch:
                    return RewriteSwitchExpression(@switch, scope, prelude);
                case FunctionCall call:
                    return RewriteFunctionCall(call, scope, prelude);
                case QualifiedCallSyntax call:
                    return call.WithParameters(call.Parameters.Select(parameter => RewriteExpression(parameter, scope, prelude)));
                case NamedArgumentSyntax named:
                    return new NamedArgumentSyntax(named.Name, RewriteExpression(named.Expression, scope, prelude));
                case RefArgumentSyntax reference:
                    return new RefArgumentSyntax(RewritePlace(reference.Target, scope, prelude));
                case CastSyntax cast:
                    return cast.With(RewriteExpression(cast.Expression, scope, prelude));
                case MemberAccessSyntax member when TypeOf(member.Target, scope) is { } unionOwner
                                                    && unions.ContainsKey(unionOwner):
                    throw Diagnostics.Error(member.Span, DiagnosticCodes.FixedUnionAccess,
                        $"Fixed union '{unionOwner}' has no publicly writable tag or payload fields; access a selected case through an exhaustive type/declaration pattern.");
                case MemberAccessSyntax member:
                    return member.With(RewriteExpression(member.Target, scope, prelude));
                case IndexExpressionSyntax index:
                    return index.WithIndex(RewriteExpression(index.Index, scope, prelude));
                case ArrayInitializerSyntax array:
                    return new ArrayInitializerSyntax(array.Elements.Select(element => RewriteExpression(element, scope, prelude)));
                case StructInitializerSyntax structure:
                    return new StructInitializerSyntax(structure.Fields.Select(field =>
                        field.With(RewriteExpression(field.Expression, scope, prelude))), structure.Type);
                case OffsetOfSyntax offset when unions.ContainsKey(offset.Type):
                    throw Diagnostics.Error(offset.Span, DiagnosticCodes.FixedUnionAccess,
                        $"Fixed union '{offset.Type}' has no publicly observable fields; use sizeof({offset.Type}) for its tag-plus-maximum-payload storage cost.");
                case SizeOfSyntax or OffsetOfSyntax or CountOfSyntax or ConstantSyntax or IdentifierSyntax:
                    return expression;
                case BoundArgumentsExpressionSyntax bound:
                    {
                        var innerScope = scope.CreateChild();
                        var bindings = new List<StatementSyntax>(bound.Bindings.Count);
                        foreach (var binding in bound.Bindings)
                        {
                            bindings.AddRange(RewriteStatement(binding, innerScope, "void"));
                        }

                        var inner = RewriteExpression(bound.Expression, innerScope, bindings);
                        return new BoundArgumentsExpressionSyntax(bindings, inner);
                    }
                default:
                    throw new InternalCompilerError($"Fixed-union lowering does not recognize expression '{expression.GetType().Name}'.");
            }
        }

        private ExpressionSyntax RewriteScopedExpression(ExpressionSyntax expression, UnionScope scope)
        {
            var captures = new List<StatementSyntax>();
            var rewritten = RewriteExpression(expression, scope, captures);
            return WrapTransientCaptures(rewritten, captures);
        }

        private static ExpressionSyntax WrapTransientCaptures(
            ExpressionSyntax expression,
            IReadOnlyList<StatementSyntax> captures)
        {
            if (captures.Count == 0)
            {
                return expression;
            }

            var declarations = captures.OfType<DeclarationSyntax>().ToList();
            if (declarations.Count != captures.Count || declarations.Any(declaration => !declaration.IsTransient))
            {
                throw new InternalCompilerError(
                    "Fixed-union scoped expression capture produced non-transient statement IR.");
            }

            return new TransientCaptureExpressionSyntax(declarations, expression);
        }

        private ExpressionSyntax RewriteFunctionCall(
            FunctionCall call,
            UnionScope scope,
            List<StatementSyntax>? prelude)
        {
            if (CopiedFunction(call, scope) is { } copied)
            {
                // A value computed by statements that is not filled in place is stored first (ArgumentEvaluation) and
                // filled in the next round; this round's program is not the one lowered then. One no statement can
                // compute stands where the language needs a constant, which InlineValueStatementLowerer reports.
                if (InlineValueStatementContract.IsStatementBodiedValueHelper(copied, binding.Names))
                {
                    return Expand(call);
                }

                return RewriteExpression(CallExpansion.ExpandValue(copied, Expand(call), programFunctions, origins: recordingExpansions ? copiedFrom : null, caller: rewrittenFunction), scope, prelude);
            }

            if (unionProjections.TryGetValue(call.Name, out var projection)
                && call.Parameters.FirstOrDefault() is { } projectedReceiver
                && call.Parameters.Count() == projection.Function.Parameters.Count
                && !call.Parameters.Any(parameter => parameter is NamedArgumentSyntax or RefArgumentSyntax)
                && scope.TryGetKnownCase(projectedReceiver, out _))
            {
                return RewriteExpression(
                    CallExpansion.ExpandValue(projection.Function, Expand(call), programFunctions, origins: copiedFrom, caller: rewrittenFunction),
                    scope,
                    prelude);
            }

            if (!functionsByName.TryGetValue(call.Name, out var function))
            {
                // The receiver of a call that is not copied passes its storage, which a view has not (RewritePlace).
                var onReceiver = call.HasExplicitReceiver || receiverFunctionsByName.ContainsKey(call.Name);
                return new FunctionCall(
                    call.Name,
                    call.Parameters.Select((parameter, index) => index == 0 && onReceiver
                        ? RewritePlace(parameter, scope, prelude)
                        : RewriteExpression(parameter, scope, prelude)),
                    call.HasExplicitReceiver).Rebuilt(call);
            }

            var rewritten = new List<ExpressionSyntax>();
            foreach (var (argument, parameter, _) in Bound(call, function))
            {
                if (parameter is null || !unions.TryGetValue(parameter.Type, out var layout))
                {
                    rewritten.Add(RewriteExpression(argument, scope, prelude));
                    continue;
                }

                rewritten.Add(RewriteUnionCallArgument(argument, parameter, layout, scope, prelude));
            }

            return new FunctionCall(call.Name, rewritten, call.HasExplicitReceiver).Rebuilt(call);
        }

        // The helper the lowering expands for a call, whatever its modifiers (#3050): one that takes a view of a selected
        // payload, the receiver included (`pacer.motion.IsTurning()`, `counter.Score(a.nested)`), which has no storage to
        // pass otherwise; null for any other call. A call that is a statement is copied as one, and may take the view
        // by ref; the value of any other is copied as an expression's is.
        private FunctionSyntax? CopiedFunction(FunctionCall call, UnionScope scope, bool statement = false) =>
            (functionsByName.TryGetValue(call.Name, out var function) || receiverFunctionsByName.TryGetValue(call.Name, out function))
            && !function.IsExtern
            && BindsView(call, function, scope, byRef: statement)
                ? function
                : null;

        // The helper the call names, when it returns a union.
        private FunctionSyntax? UnionValuedFunction(FunctionCall call) =>
            (functionsByName.TryGetValue(call.Name, out var function) || receiverFunctionsByName.TryGetValue(call.Name, out function))
            && unions.ContainsKey(function.Type)
                ? function
                : null;

        // A helper computed by statements whose value the statement fills in place (InlineValueStatementContract.FillsInPlace),
        // as InlineValueStatementLowerer fills it: its copy, a block of its own, computes the value into the destination,
        // which a declaration declares before it. The helper is one the lowering copies for the view it takes, or one that
        // returns a union, whose returned values only this lowering builds (#3896): each return of the copy is a union
        // assignment to the destination.
        private bool TryFillValue(
            StatementSyntax statement,
            FunctionCall call,
            string destination,
            DeclarationSyntax? declared,
            UnionScope scope,
            string returnType,
            out IReadOnlyList<StatementSyntax> statements)
        {
            statements = [];
            var helper = CopiedFunction(call, scope) ?? UnionValuedFunction(call);
            if (InlineValueStatementContract.StatementValueType(call, helper, types, binding.Names) is not { } result
                || !InlineValueStatementContract.FillsInPlace(
                    statement,
                    call,
                    call,
                    result,
                    name => !IsParameter(name) && scope.IsLocal(name) && scope.Types.TryGet(name, out var type) ? type : null,
                    type => LetTypeInference.IsScalarOrEnumType(type, enumTypes)))
            {
                return false;
            }

            var prelude = new List<StatementSyntax>();
            if (declared is not null)
            {
                var uninitialized = declared.With(initialization: Maybe<ExpressionSyntax>.None);
                prelude.Add(RewriteDeclaration(uninitialized, scope, declareInScope: true, prelude));
            }

            if (call.MissingVariant is not null)
            {
                var unavailable = RewriteExpression(call, scope, prelude);
                statements = [.. prelude, new ExpressionStatementSyntax(unavailable).From(call)];
                return true;
            }

            var copy = InlineValueStatementLowerer.Fill(helper!, Expand(call), ExpressionSourceText.Write(call, rewrittenFunction, spellings), destination, null, null, spellings.Spell, programFunctions, copiedFrom, rewrittenFunction);
            statements = [.. prelude, RewriteBlock(new BlockSyntax([.. copy]), scope.CreateChild(), returnType)];
            return true;
        }

        // A copy of a body called as a statement, a block of its own, so the locals and index captures of two copies in one
        // block are two (#2821). It ends where its returns go, which leave the copy and not the caller (#3028), each
        // running what its returned value does (InlineValueStatementLowerer.Discarded), as any function called as a
        // statement does.
        private BlockSyntax StatementCopy(FunctionSyntax function, FunctionCall call, UnionScope scope, string returnType) =>
            RewriteBlock(
                new BlockSyntax([.. InlineValueStatementLowerer.Discarded(function, call, ExpressionSourceText.Write(call, rewrittenFunction, spellings), null, spellings.Spell, copiedFrom, program, rewrittenFunction)])
                {
                    ExpandedFrom = function,
                },
                scope,
                returnType);

        // Each argument of the call with the parameter it binds to, by position or by name (null for none), and the value
        // it passes.
        private static IEnumerable<(ExpressionSyntax Argument, ParameterSyntax? Parameter, ExpressionSyntax Value)> Bound(
            FunctionCall call,
            FunctionSyntax function)
        {
            var parameters = function.Parameters.ToList();
            var positionalIndex = 0;
            foreach (var argument in call.Parameters)
            {
                var named = argument as NamedArgumentSyntax;
                var parameter = named is not null
                    ? parameters.SingleOrDefault(candidate => candidate.Name == named.Name)
                    : positionalIndex < parameters.Count
                        ? parameters[positionalIndex++]
                        : null;
                yield return (argument, parameter, named?.Expression ?? argument);
            }
        }

        // Whether the call binds a view, a designation or a nested struct of one, to a parameter of its type,
        // the receiver included: the copy of the helper reads and writes it in place.
        private bool BindsView(FunctionCall call, FunctionSyntax function, UnionScope scope, bool byRef) =>
            Bound(call, function).Any(bound =>
                bound.Parameter is { } parameter
                && (byRef || !parameter.IsRef)
                && TryResolveAggregateView(bound.Value is RefArgumentSyntax reference ? reference.Target : bound.Value, scope, out var view)
                && parameter.Type == view.Type);

        private ExpressionSyntax RewriteUnionCallArgument(
            ExpressionSyntax argument,
            ParameterSyntax parameter,
            UnionLayout layout,
            UnionScope scope,
            List<StatementSyntax>? prelude)
        {
            var named = argument as NamedArgumentSyntax;
            var value = named?.Expression ?? argument;
            if (value is RefArgumentSyntax reference)
            {
                if (!parameter.IsRef || TypeOf(reference.Target, scope) is not { } refType || refType != layout.Name)
                {
                    throw Diagnostics.Error(reference.Span, DiagnosticCodes.FixedUnionConversion,
                        $"Case-to-union conversion cannot satisfy ref parameter '{spellings.Variable(parameter.Name)}' of '{layout.Name}'; introduce writable union storage and pass it by ref.");
                }

                var rewrittenReference = new RefArgumentSyntax(RewriteExpression(reference.Target, scope, prelude));
                return named is null ? rewrittenReference : new NamedArgumentSyntax(named.Name, rewrittenReference);
            }

            if (parameter.IsRef)
            {
                throw Diagnostics.Error(argument.Span, DiagnosticCodes.FixedUnionConversion, $"Fixed union parameter '{spellings.Variable(parameter.Name)}' requires a ref union argument.");
            }

            if (TypeOf(value, scope) is not { } sourceType)
            {
                throw Diagnostics.Error(value.Span, DiagnosticCodes.FixedUnionConversion,
                    $"Cannot determine a unique case-to-union conversion for argument '{spellings.Variable(parameter.Name)}' of '{layout.Name}'.");
            }

            // A value of a case's type is a union local by now wherever a statement can declare one (UnionArgumentConversion).
            if (sourceType != layout.Name)
            {
                throw Diagnostics.Error(value.Span, DiagnosticCodes.FixedUnionConversion,
                    $"Case-to-union conversion for argument '{spellings.Variable(parameter.Name)}' of '{layout.Name}' requires statement storage in this context; introduce a union local.");
            }

            var replacement = RewriteExpression(value, scope, prelude);
            return named is null ? replacement : new NamedArgumentSyntax(named.Name, replacement);
        }

        private ExpressionSyntax RewriteSwitchExpression(
            SwitchExpressionSyntax @switch,
            UnionScope scope,
            List<StatementSyntax>? prelude)
        {
            if (TypeOf(@switch.Subject, scope) is not { } subjectType || !unions.TryGetValue(subjectType, out var layout))
            {
                if (@switch.Arms.SelectMany(arm => arm.Patterns).Any(pattern => pattern.TypePattern.HasValue))
                {
                    throw Diagnostics.Error(@switch.Span, DiagnosticCodes.FixedUnionPattern, "C# type/declaration patterns are only supported when the switch expression subject is a fixed union.");
                }

                return new SwitchExpressionSyntax(
                    RewriteExpression(@switch.Subject, scope),
                    @switch.Arms.Select(arm => new SwitchExpressionArmSyntax(
                        arm.Patterns.Select(pattern => RewriteValuePattern(pattern, scope)).ToList(),
                        RewriteScopedExpression(arm.Value, scope))).ToList(),
                    @switch.DefaultValue.Map(value => RewriteScopedExpression(value, scope)));
            }

            if (scope.TryGetKnownCase(@switch.Subject, out var knownCase))
            {
                RequireStorageSubject(@switch.Subject, layout.Name);
                var knownMatches = AnalyzePatterns(
                    layout,
                    @switch.Arms.Select((arm, index) => (Patterns: arm.Patterns, Index: index)),
                    @switch.DefaultValue.HasValue,
                    @switch.Span);
                var matched = knownMatches.Single(match => match.Case.Tag == knownCase.Tag);
                var armScope = scope.CreateCase(@switch.Arms[matched.SourceIndex].Patterns);
                if (matched.Pattern.Designation.Length != 0)
                {
                    armScope.DeclareView(matched.Pattern.Designation, new CaseView(@switch.Subject, matched.Case));
                }

                return RewriteScopedExpression(@switch.Arms[matched.SourceIndex].Value, armScope);
            }

            if (prelude is null)
            {
                RequireStorageSubject(@switch.Subject, layout.Name);
            }

            var subject = prelude is null
                ? @switch.Subject
                : CaptureUnionStorage(@switch.Subject, scope, prelude, "switch expression subject");
            RequireStorageSubject(subject, layout.Name);
            return BuildSwitchResult(subject, EvaluateSwitchArms(@switch, subject, layout, scope));
        }

        private List<(CaseLayout Case, ExpressionSyntax Value)> EvaluateSwitchArms(
            SwitchExpressionSyntax @switch,
            ExpressionSyntax subject,
            UnionLayout layout,
            UnionScope scope)
        {
            var matches = AnalyzePatterns(
                layout,
                @switch.Arms.Select((arm, index) => (Patterns: arm.Patterns, Index: index)),
                @switch.DefaultValue.HasValue,
                @switch.Span);
            var values = new List<(CaseLayout Case, ExpressionSyntax Value)>(matches.Count);
            foreach (var match in matches)
            {
                var child = scope.CreateCase(@switch.Arms[match.SourceIndex].Patterns);
                if (match.Pattern.Designation.Length != 0)
                {
                    child.DeclareView(match.Pattern.Designation, new CaseView(subject, match.Case));
                }

                values.Add((match.Case, RewriteScopedExpression(@switch.Arms[match.SourceIndex].Value, child)));
            }

            return values;
        }

        private ExpressionSyntax BuildSwitchResult(
            ExpressionSyntax subject,
            IReadOnlyList<(CaseLayout Case, ExpressionSyntax Value)> values)
        {
            if (TryCollapseSwitchResult(subject, values, out var collapsed))
            {
                return collapsed;
            }

            var result = values[^1].Value;
            for (var index = values.Count - 2; index >= 0; index--)
            {
                result = new ConditionalExpressionSyntax(
                    TagCondition(subject, values[index].Case.Tag),
                    values[index].Value,
                    result);
            }

            return result;
        }

        // Collapses an exhaustive union switch whose arms all read the same physical payload bytes at the same
        // offset and scalar type (such as Foe.X() when every case places body.x first) or evaluate to the same constant.
        private bool TryCollapseSwitchResult(
            ExpressionSyntax subject,
            IReadOnlyList<(CaseLayout Case, ExpressionSyntax Value)> values,
            out ExpressionSyntax collapsed)
        {
            collapsed = null!;
            if (values.Count == 0)
            {
                return false;
            }

            var first = values[0].Value;
            if (ConstantEvaluator.ValueOf(first, programFunctions.Names) is { } firstConstant
                && values.Skip(1).All(entry => Equals(ConstantEvaluator.ValueOf(entry.Value, programFunctions.Names), firstConstant)))
            {
                collapsed = first;
                return true;
            }

            if (TryCaseFieldRead(first, subject, values[0].Case, out var offset, out var fieldType, out var boolWrapped)
                && values.Skip(1).All(entry =>
                    TryCaseFieldRead(entry.Value, subject, entry.Case, out var otherOffset, out var otherType, out var otherWrapped)
                    && otherOffset == offset
                    && otherType == fieldType
                    && otherWrapped == boolWrapped))
            {
                collapsed = first;
                return true;
            }

            return false;
        }

        private static bool TryCaseFieldRead(
            ExpressionSyntax expression,
            ExpressionSyntax subject,
            CaseLayout @case,
            out int offset,
            out string fieldType,
            out bool boolWrapped)
        {
            offset = 0;
            fieldType = string.Empty;
            boolWrapped = false;
            var candidate = expression;
            if (candidate is BinaryExpressionSyntax { Operator.Symbol: "!=", Right: IdentifierSyntax { Identifier: "false" } } notFalse)
            {
                candidate = notFalse.Left;
                boolWrapped = true;
            }

            if (candidate is not MemberAccessSyntax { Union.IsCaseField: true } access
                || !SameStoragePath(access.Target, subject))
            {
                return false;
            }

            var field = @case.Fields.SingleOrDefault(item => item.PhysicalName == access.Member);
            if (field is null)
            {
                return false;
            }

            offset = field.Offset;
            fieldType = field.Type;
            return true;
        }

        // Decide which pure single-switch union projections still dispatch on the union tag before lowering any
        // function body, directly from TryCollapseSwitchResult with hoisting off, so collapsed tag-free projections
        // (such as common-offset field reads) never trigger hoisting and the table is complete and order-independent.
        private void PopulateUnionProjections()
        {
            var candidates = new List<(FunctionSyntax Function, UnionLayout Layout, SwitchExpressionSyntax Switch)>();
            foreach (var function in programFunctions.Values)
            {
                if (function.IsExtern
                    || function.Parameters.Count == 0
                    || function.Parameters.Any(parameter => parameter.IsRef || parameter.DefaultValue.HasValue)
                    || !unions.TryGetValue(function.Parameters[0].Type, out var layout)
                    || layout.Cases.Count < 2
                    || !programFunctions.Effects.IsPure(function)
                    || InlineValueStatementContract.SingleReturnExpression(function) is not SwitchExpressionSyntax { DefaultValue.HasNoValue: true } @switch
                    || @switch.Subject is not IdentifierSyntax subject
                    || subject.Identifier != function.Parameters[0].Name
                    || @switch.Arms.Any(arm => CallsStatementBodiedHelper(arm.Value)))
                {
                    continue;
                }

                candidates.Add((function, layout, @switch));
            }

            recordingExpansions = false;
            try
            {
                foreach (var (function, layout, @switch) in candidates)
                {
                    rewrittenFunction = function;
                    var parameterScope = globals.CreateHoistedChild();
                    foreach (var parameter in function.Parameters)
                    {
                        parameterScope.Declare(parameter.Name, parameter.Type);
                    }

                    var values = EvaluateSwitchArms(@switch, @switch.Subject, layout, parameterScope);
                    if (!TryCollapseSwitchResult(@switch.Subject, values, out _))
                    {
                        unionProjections.Add(function.Name, new UnionProjection(function, layout));
                    }
                }
            }
            finally
            {
                recordingExpansions = true;
                rewrittenFunction = null;
                generatedStorageCaptureOrdinal = 0;
            }
        }

        private bool CallsStatementBodiedHelper(ExpressionSyntax expression) =>
            ArgumentCapture.CallCollector.Collect(expression).Any(call =>
                programFunctions.TryGetValue(call.Name, out var callee)
                && InlineValueStatementContract.IsStatementBodiedValueHelper(callee, binding.Names));

        // An expression the tag switch may copy into each of its arms: it writes nothing, so it runs as often as it did,
        // and it calls no function computed by statements, whose value would be stored before the statement once per arm.
        private bool IsHoistable(ExpressionSyntax expression) =>
            programFunctions.Effects.WritesNothing(expression) && !CallsStatementBodiedHelper(expression);

        private bool TryHoistUnionProjectionSwitch(
            ExpressionSyntax expression,
            UnionScope scope,
            List<StatementSyntax>? prelude,
            out ExpressionSyntax hoisted)
        {
            hoisted = null!;
            if (expression is BinaryExpressionSyntax { Operator.Symbol: "&&" or "||" } logical)
            {
                var parts = new List<ExpressionSyntax>();
                FlattenLogical(logical, logical.Operator, parts);
                for (var start = 0; start < parts.Count; start++)
                {
                    var suffix = CombineLogical(parts, start, logical.Operator);
                    if (!IsHoistable(suffix) || !TryPickHoistedUnion(suffix, scope, out var target, out var layout))
                    {
                        continue;
                    }

                    var dispatched = EmitHoistedSwitch(target, layout, suffix, scope);
                    if (start == 0)
                    {
                        hoisted = dispatched;
                        return true;
                    }

                    var prefix = RewriteExpression(CombineLogical(parts, 0, start, logical.Operator), scope, prelude);
                    hoisted = new BinaryExpressionSyntax(prefix, dispatched, logical.Operator).From(expression);
                    return true;
                }

                return false;
            }

            if (IsHoistable(expression) && TryPickHoistedUnion(expression, scope, out var singleTarget, out var singleLayout))
            {
                hoisted = EmitHoistedSwitch(singleTarget, singleLayout, expression, scope);
                return true;
            }

            return false;
        }

        private ExpressionSyntax EmitHoistedSwitch(
            ExpressionSyntax subject,
            UnionLayout layout,
            ExpressionSyntax body,
            UnionScope scope)
        {
            var values = new List<(CaseLayout Case, ExpressionSyntax Value)>(layout.Cases.Count);
            foreach (var @case in layout.Cases)
            {
                var child = scope.CreateHoistedChild();
                child.DeclareKnownCase(subject, @case);
                values.Add((@case, RewriteScopedExpression(body, child)));
            }

            return BuildSwitchResult(subject, values);
        }

        private bool TryPickHoistedUnion(
            ExpressionSyntax expression,
            UnionScope scope,
            out ExpressionSyntax target,
            out UnionLayout layout)
        {
            target = null!;
            layout = null!;
            var counts = new List<(ExpressionSyntax Subject, UnionLayout Layout, int Count)>();
            foreach (var call in ArgumentCapture.CallCollector.Collect(expression))
            {
                if (!unionProjections.TryGetValue(call.Name, out var projection)
                    || call.Parameters.FirstOrDefault() is not { } receiver
                    || call.Parameters.Count() != projection.Function.Parameters.Count
                    || call.Parameters.Any(parameter => parameter is NamedArgumentSyntax or RefArgumentSyntax))
                {
                    continue;
                }

                if (!TryPureUnionStorage(receiver, scope, out var candidateLayout)
                    || candidateLayout.Name != projection.Layout.Name
                    || scope.TryGetKnownCase(receiver, out _))
                {
                    continue;
                }

                var index = counts.FindIndex(entry => SameStoragePath(entry.Subject, receiver));
                if (index >= 0)
                {
                    var current = counts[index];
                    counts[index] = (current.Subject, current.Layout, current.Count + 1);
                }
                else
                {
                    counts.Add((receiver, candidateLayout, 1));
                }
            }

            var nodes = CountExpressionNodes(expression);
            (ExpressionSyntax Subject, UnionLayout Layout, int Count)? best = null;
            foreach (var candidate in counts)
            {
                if (candidate.Count < 2
                    || candidate.Layout.Cases.Count > MaxHoistedCases
                    || nodes * candidate.Layout.Cases.Count > MaxHoistedExpressionWork
                    || !MustEvaluateProjectionOn(expression, candidate.Subject))
                {
                    continue;
                }

                if (best is null || candidate.Count > best.Value.Count)
                {
                    best = candidate;
                }
            }

            if (best is null)
            {
                return false;
            }

            target = best.Value.Subject;
            layout = best.Value.Layout;
            return true;
        }

        private bool TryPureUnionStorage(ExpressionSyntax expression, UnionScope scope, out UnionLayout layout)
        {
            layout = null!;
            return IsPureStoragePath(expression, scope)
                   && TypeOf(expression, scope) is { } type
                   && unions.TryGetValue(type, out layout!);
        }

        private bool IsPureStoragePath(ExpressionSyntax expression, UnionScope scope) => expression switch
        {
            IdentifierSyntax { Identifier: not ("true" or "false") } id => !scope.TryGetView(id.Identifier, out _),
            MemberAccessSyntax member => IsPureStoragePath(member.Target, scope),
            IndexExpressionSyntax index => IsPureStoragePath(index.Base, scope) && IsPureStorageIndex(index.Index, scope),
            _ => false,
        };

        private bool IsPureStorageIndex(ExpressionSyntax index, UnionScope scope) => index switch
        {
            ConstantSyntax => true,
            IdentifierSyntax { Identifier: not ("true" or "false") } =>
                TypeOf(index, scope) is { } indexType && StorageSize(indexType) == 1,
            _ => false,
        };

        private bool MustEvaluateProjectionOn(ExpressionSyntax expression, ExpressionSyntax subject) => expression switch
        {
            FunctionCall call when unionProjections.ContainsKey(call.Name)
                                   && call.Parameters.FirstOrDefault() is { } receiver
                                   && SameStoragePath(receiver, subject) => true,
            FunctionCall call => call.Parameters.Any(parameter => MustEvaluateProjectionOn(parameter, subject)),
            NamedArgumentSyntax named => MustEvaluateProjectionOn(named.Expression, subject),
            BinaryExpressionSyntax { Operator.Symbol: "&&" or "||" } logical => MustEvaluateProjectionOn(logical.Left, subject),
            BinaryExpressionSyntax binary => MustEvaluateProjectionOn(binary.Left, subject) || MustEvaluateProjectionOn(binary.Right, subject),
            UnaryExpressionSyntax unary => MustEvaluateProjectionOn(unary.Operand, subject),
            CastSyntax cast => MustEvaluateProjectionOn(cast.Expression, subject),
            ConditionalExpressionSyntax conditional => MustEvaluateProjectionOn(conditional.Condition, subject),
            BoundArgumentsExpressionSyntax bound => bound.Bindings.Count == 0 && MustEvaluateProjectionOn(bound.Expression, subject),
            _ => false,
        };

        private static int CountExpressionNodes(ExpressionSyntax expression)
        {
            var counter = new ExpressionNodeCounter();
            counter.Visit(expression);
            return counter.Count;
        }

        private static void FlattenLogical(ExpressionSyntax expression, Operator op, List<ExpressionSyntax> parts)
        {
            if (expression is BinaryExpressionSyntax binary && binary.Operator == op)
            {
                FlattenLogical(binary.Left, op, parts);
                FlattenLogical(binary.Right, op, parts);
                return;
            }

            parts.Add(expression);
        }

        private static ExpressionSyntax CombineLogical(IReadOnlyList<ExpressionSyntax> parts, int start, Operator op) =>
            CombineLogical(parts, start, parts.Count, op);

        private static ExpressionSyntax CombineLogical(IReadOnlyList<ExpressionSyntax> parts, int start, int end, Operator op)
        {
            var current = parts[start];
            for (var index = start + 1; index < end; index++)
            {
                current = new BinaryExpressionSyntax(current, parts[index], op).From(current);
            }

            return current;
        }

        private sealed class ExpressionNodeCounter : SyntaxWalker
        {
            public int Count { get; private set; }

            protected override void Enter(ISyntax syntax)
            {
                if (syntax is ExpressionSyntax)
                {
                    Count++;
                }
            }
        }

        private IReadOnlyList<PatternMatch> AnalyzePatterns(
            UnionLayout layout,
            IEnumerable<(IReadOnlyList<SwitchCasePatternSyntax> Patterns, int Index)> sources,
            bool hasFallback,
            SourceSpan at)
        {
            var matches = new List<PatternMatch>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                if (source.Patterns.Count != 1)
                {
                    throw Diagnostics.Error(source.Patterns[1].Start.Span, DiagnosticCodes.FixedUnionPattern,
                        $"Fixed union switch over '{layout.Name}' requires one C# type/declaration pattern per arm; value, range, and combined patterns are subsumed by its closed case set.");
                }

                var sourcePattern = source.Patterns[0];
                var pattern = sourcePattern.TypePattern.Match(
                    value => value,
                    () => sourcePattern.End.HasNoValue
                          && sourcePattern.Start is IdentifierSyntax identifier
                          && layout.Cases.Any(candidate => candidate.Type == identifier.Identifier)
                        ? new UnionTypePatternSyntax(identifier.Identifier, string.Empty)
                        : throw Diagnostics.Error(sourcePattern.Start.Span, DiagnosticCodes.FixedUnionPattern,
                            $"Fixed union switch over '{layout.Name}' requires one C# type/declaration pattern per arm; value and range patterns are subsumed by its closed case set."));
                var @case = layout.Cases.SingleOrDefault(candidate => candidate.Type == pattern.Type)
                            ?? throw Diagnostics.Error(sourcePattern.Start.Span, DiagnosticCodes.FixedUnionPattern, $"Type pattern '{pattern.Type}' is not a case of fixed union '{layout.Name}'.");
                if (!seen.Add(pattern.Type))
                {
                    throw Diagnostics.Error(sourcePattern.Start.Span, DiagnosticCodes.FixedUnionPattern, $"Duplicate fixed union case pattern '{pattern.Type}' in switch over '{layout.Name}' is subsumed and unreachable.");
                }

                matches.Add(new PatternMatch(source.Index, pattern, @case));
            }

            var missing = layout.Cases.Where(@case => !seen.Contains(@case.Type)).Select(@case => @case.Type).ToList();
            if (missing.Count != 0)
            {
                throw Diagnostics.Error(at, DiagnosticCodes.FixedUnionPattern, $"Non-exhaustive fixed union switch over '{layout.Name}'; missing case(s): {string.Join(", ", missing)}.");
            }

            if (hasFallback)
            {
                throw Diagnostics.Error(at, DiagnosticCodes.FixedUnionPattern, $"Fixed union switch over '{layout.Name}' has an unreachable fallback because all legal tag values are covered by its case types.");
            }

            return matches;
        }

        private SwitchCasePatternSyntax RewriteValuePattern(SwitchCasePatternSyntax pattern, UnionScope scope)
        {
            if (pattern.TypePattern.HasValue)
            {
                throw new InternalCompilerError("C# type/declaration patterns are only supported for fixed union subjects.");
            }

            var start = RewriteExpression(pattern.Start, scope);
            return pattern.End.Match(
                end => new SwitchCasePatternSyntax(start, RewriteExpression(end, scope)),
                () => new SwitchCasePatternSyntax(start));
        }

        private LValue RewriteLValue(LValue value, UnionScope scope) => value switch
        {
            IdentifierLValue or MemberAccessLValue when TryResolveView(LValueExpression(value), scope, out var view, out var field) =>
                new MemberAccessLValue(ViewPlace(LValueExpression(value), (value as MemberAccessLValue)?.MemberAccess.Span ?? value.Span, view, field)),
            IdentifierLValue => value,
            IndexLValue index => index.WithIndex(RewriteExpression(index.Index, scope)),
            MemberAccessLValue member => new MemberAccessLValue((MemberAccessSyntax)RewriteExpression(member.MemberAccess, scope)),
            PointerDerefLValue pointer => new PointerDerefLValue(RewriteExpression(pointer.Expression, scope)),
            _ => throw new InternalCompilerError($"Fixed-union lowering does not recognize lvalue '{value.GetType().Name}'."),
        };

        // An expression that passes storage when it is a struct: the target of a ref argument and the receiver
        // of a call that is not copied. A view has none to pass (ViewPlace); a scalar there is the value it reads.
        private ExpressionSyntax RewritePlace(ExpressionSyntax place, UnionScope scope, List<StatementSyntax>? prelude) =>
            TryResolveAggregateView(place, scope, out var view)
                ? ViewPlace(place, place.Span, view, null)
                : RewriteExpression(place, scope, prelude);

        // The storage a name rooted at a case designation names: the member of the union's layout that holds the scalar
        // field. A whole struct in the payload has none.
        private MemberAccessSyntax ViewPlace(ExpressionSyntax written, SourceSpan at, CaseView view, CaseField? field)
        {
            var text = ExpressionSourceText.Write(written, null, spellings);
            return field is null
                ? throw Diagnostics.Error(at, DiagnosticCodes.FixedUnionAccess,
                    $"Union case value '{text}' is a '{view.Type}' inside a selected payload, with no storage of its own: assign its fields one by one instead of the whole value, and pass it to a helper without ref where the helper is called in an expression.")
                : (MemberAccessSyntax)CaseFieldAccess(view, field);
        }

        // A value converted to a union, as the members of the union's layout it sets, the tag last: the fields of the
        // case it selects, read however the source is written (CaseSource), those a `Case { ... }` initializer lists
        // (CaseInitializer), or the payload and tag of a union of that type. Every consumer takes it: a declaration,
        // which an argument is by then (UnionArgumentConversion), a return and a union field of an initializer as the
        // initializer it is, and an assignment as the stores into its target (ExpandUnionAssignment), which it names here.
        private StructInitializerSyntax ConvertToUnionInitializer(
            ExpressionSyntax source,
            UnionLayout layout,
            UnionScope scope,
            List<StatementSyntax>? prelude = null,
            ExpressionSyntax? target = null)
        {
            if (source is BoundArgumentsExpressionSyntax bound && prelude is not null)
            {
                foreach (var binding in bound.Bindings)
                {
                    prelude.AddRange(RewriteStatement(binding, scope, "void"));
                }

                return ConvertToUnionInitializer(bound.Expression, layout, scope, prelude, target);
            }

            if (source is FunctionCall call
                && TypeOf(call, scope) == layout.Name
                && functionsByName.TryGetValue(call.Name, out var function))
            {
                var substituted = CallExpansion.ExpandValue(function, Expand(call), ProgramFunctions.Of(program, this.binding), caller: rewrittenFunction);
                return ConvertToUnionInitializer(substituted, layout, scope, prelude, target);
            }

            if (source is StructInitializerSyntax { Type: not null } initializer)
            {
                return CaseInitializer(initializer, layout, scope, prelude, target);
            }

            var conversion = target is null ? "conversion" : "assignment";
            var sourceResult = types.Of(source, scope.Types);
            if (sourceResult.Type is not { } sourceType)
            {
                throw Diagnostics.Error(source.Span, DiagnosticCodes.FixedUnionConversion, $"Cannot determine a unique case-to-union {conversion} to '{layout.Name}' from '{source.GetType().Name}'.");
            }

            if (sourceType == layout.Name)
            {
                RequireStorageSubject(source, layout.Name);
                var unionStorage = CaptureUnionStorage(source, scope, prelude, $"{conversion} source");
                var copyFields = Enumerable.Range(0, layout.PayloadSize)
                    .Select(index => new StructFieldInitializerSyntax(PayloadName(index),
                        PayloadAccess(unionStorage, index)))
                    .ToList();
                copyFields.Add(new StructFieldInitializerSyntax(TagFieldName, TagAccess(unionStorage)));
                return new StructInitializerSyntax(copyFields);
            }

            var selected = SelectCase(source, sourceResult, layout, conversion);
            if (structures.ContainsKey(selected.Type))
            {
                // Each field reads the source, so a struct that is no storage would be evaluated once per field.
                RequireStorageSubject(source, layout.Name);
            }

            var view = CaseSource(source, selected, scope, prelude, $"case {conversion} source");
            var sourceFields = ViewFields(view).ToList();
            var fields = selected.Fields.Select(field => new StructFieldInitializerSyntax(
                field.PhysicalName,
                CaseFieldValue(view, sourceFields.Single(item => item.Path.SequenceEqual(field.SourcePath)).Field))).ToList();
            fields.Add(new StructFieldInitializerSyntax(TagFieldName, new ConstantSyntax(selected.Tag.ToString())));
            return new StructInitializerSyntax(fields);
        }

        // How a value that converts to a case of a union is read, whatever form it has: through the view that a
        // designation or a nested struct of one names, in place, or as a view over the value itself, the
        // storage of a struct captured once and a scalar or an enum as the expression it is.
        private CaseView CaseSource(ExpressionSyntax source, CaseLayout selected, UnionScope scope, List<StatementSyntax>? prelude, string purpose)
        {
            if (TryResolveAggregateView(source, scope, out var view))
            {
                return view;
            }

            return new CaseView(
                structures.ContainsKey(selected.Type) ? CaptureUnionStorage(source, scope, prelude, purpose) : RewriteExpression(source, scope, prelude),
                selected,
                UsesUnionStorage: false);
        }

        // The cases a value may convert to (ArgumentApplicability.CasesTaking).
        private static List<CaseLayout> CasesFor(ExpressionTypes.TypeResult type, UnionLayout layout)
        {
            var cases = ArgumentApplicability.CasesTaking(layout.Cases.Select(@case => @case.Type), type);
            return layout.Cases.Where(@case => cases.Contains(@case.Type)).ToList();
        }

        // The one case a value converts to (CasesFor), or why it has none.
        private CaseLayout SelectCase(ExpressionSyntax source, ExpressionTypes.TypeResult type, UnionLayout layout, string conversion)
        {
            var cases = CasesFor(type, layout);
            if (cases.Count == 1)
            {
                return cases[0];
            }

            var scalarCases = layout.Cases.Where(@case => IntegerRange.TryGet(@case.Type, out _, out _)).ToList();
            if (type.Min is null || scalarCases.Count == 0)
            {
                throw Diagnostics.Error(source.Span, DiagnosticCodes.FixedUnionConversion, $"Case-to-union {conversion} from '{type.Type}' to '{layout.Name}' does not match any declared case; exactly one case must match.");
            }

            var constant = ExpressionSourceText.Write(source, rewrittenFunction, spellings);
            var advice = cases.Count == 0
                ? $"no case of type {string.Join(", ", scalarCases.Select(@case => @case.Type))} holds it"
                : $"more than one case holds it; cast it to the case it stores, as in ({cases[0].Type}){constant}";
            throw Diagnostics.Error(source.Span, DiagnosticCodes.FixedUnionConversion,
                $"Case-to-union {conversion} to '{layout.Name}' from the constant '{constant}': {advice}.");
        }

        // `union = value;`: each member of the union's layout the value sets (ConvertToUnionInitializer) stored into
        // the target, the payload bytes none of them covers cleared, and the tag last.
        private IReadOnlyList<StatementSyntax> ExpandUnionAssignment(
            LValue target,
            ExpressionSyntax source,
            UnionLayout layout,
            UnionScope scope)
        {
            var statements = new List<StatementSyntax>();
            var targetExpression = LValueExpression(CaptureUnionTarget(target, scope, statements));
            var value = ConvertToUnionInitializer(source, layout, scope, statements, targetExpression);
            var members = layout.PhysicalStructure.Fields.ToDictionary(member => member.Name, StringComparer.Ordinal);
            var covered = new HashSet<int>();
            foreach (var field in value.Fields.SkipLast(1))
            {
                var member = members[field.Name];
                covered.UnionWith(Enumerable.Range(member.StorageOffset!.Value, StorageSize(member.Type)!.Value));
                statements.Add(AssignMember(new MemberAccessSyntax(targetExpression, member.Name) { Union = member.Union }, field.Expression));
            }

            statements.AddRange(Enumerable.Range(0, layout.PayloadSize)
                .Where(index => !covered.Contains(StructElementLayout.UnionTagBytes + index))
                .Select(index => AssignMember(PayloadAccess(targetExpression, index), new ConstantSyntax("0"))));
            statements.Add(AssignMember(TagAccess(targetExpression), value.Fields[^1].Expression));
            return statements;
        }

        // `Case { a: 1 }` converted to a union: the value the initializer gives each field it lists; the others stay
        // out, which leaves them zero. Assigned to a target, a value that could read the target's old payload is held
        // first, in the order written, since the stores change it.
        private StructInitializerSyntax CaseInitializer(
            StructInitializerSyntax initializer,
            UnionLayout layout,
            UnionScope scope,
            List<StatementSyntax>? prelude,
            ExpressionSyntax? target)
        {
            var written = initializer.Type!;
            var assigned = target is null ? "" : $"{ExpressionSourceText.Write(target, rewrittenFunction, spellings)} = ";
            var text = $"{assigned}{written} {{ ... }}";
            var inFunction = rewrittenFunction is null ? "" : $" in function '{spellings.Spell(rewrittenFunction.Name)}'";
            var cases = layout.Cases.Where(@case => @case.Type == written).ToList();
            if (cases.Count != 1 || !structures.TryGetValue(written, out var caseStructure))
            {
                var names = string.Join(", ", layout.Cases.Select(@case => $"'{@case.Type}'"));
                var reason = written == layout.Name
                    ? $"'{written}' is the union itself, which has no initializer of its own"
                    : cases.Count == 0 ? $"'{written}' is not a case of the union '{layout.Name}'" : $"'{written}' is no struct, so it has no fields to set";
                throw Diagnostics.Error(initializer.Span, DiagnosticCodes.FixedUnionConversion,
                    $"'{text}'{inFunction} is not a case initializer: {reason}; write one of the cases of '{layout.Name}' ({names}), such as '{assigned}{layout.Cases[0].Type} {{ ... }};'.");
            }

            Diagnostics.ThrowIfAny(new StructInitializerRules(structures)
                .Errors(caseStructure, initializer, $"The initializer in '{text}'{inFunction}", "in statements of their own").ToList());

            var selected = cases[0];
            if (initializer.Fields.FirstOrDefault(listed => selected.Fields.All(field => !field.SourcePath.SequenceEqual(listed.Path))) is { } unknown)
            {
                throw Diagnostics.Error(unknown.Expression.Span, DiagnosticCodes.FixedUnionConversion,
                    $"The initializer in '{text}'{inFunction} sets '{unknown.Name}', which '{written}' does not store as a field of its own; set the scalar fields of '{written}'.");
            }

            var targetPath = target is null ? null : StoragePath.Of(target);
            var overlap = new StorageOverlap(binding, IsParameter, name => !IsParameter(name) && scope.IsLocal(name));
            var values = new Dictionary<CaseField, ExpressionSyntax>();
            foreach (var listed in initializer.Fields)
            {
                var value = RewriteExpression(listed.Expression, scope, prelude);
                var field = selected.Fields.Single(candidate => candidate.SourcePath.SequenceEqual(listed.Path));
                if (target is null || targetPath is not null && overlap.IsStable(value, targetPath))
                {
                    values[field] = value;
                    continue;
                }

                var name = $"$__rs_union_value_{generatedStorageCaptureOrdinal++}";
                prelude!.Add(StructAssignmentLowerer.ValueCapture(
                    field.Type, name, value, ExpressionSourceText.Write(listed.Expression, rewrittenFunction, spellings), listed.Expression.Span, listed.Name, text, "union"));
                scope.Declare(name, field.Type);
                values[field] = new IdentifierSyntax(name);
            }

            var fields = selected.Fields.Where(values.ContainsKey).Select(field => new StructFieldInitializerSyntax(field.PhysicalName, values[field])).ToList();
            fields.Add(new StructFieldInitializerSyntax(TagFieldName, new ConstantSyntax(selected.Tag.ToString())));
            return new StructInitializerSyntax(fields);
        }

        private LValue CaptureUnionTarget(
            LValue target,
            UnionScope scope,
            List<StatementSyntax> prelude) => target switch
            {
                IdentifierLValue => target,
                IndexLValue index => CaptureStorageIndex(index.Index, index.WithIndex, scope, prelude, "assignment target"),
                MemberAccessLValue member => new MemberAccessLValue(
                    member.MemberAccess.With(CaptureUnionStorage(member.MemberAccess.Target, scope, prelude, "assignment target"))),
                _ => RewriteLValue(target, scope),
            };

        private ExpressionSyntax CaptureUnionStorage(
            ExpressionSyntax storage,
            UnionScope scope,
            List<StatementSyntax>? prelude,
            string purpose) => storage switch
            {
                IdentifierSyntax => storage,
                IndexExpressionSyntax index => CaptureStorageIndex(index.Index, index.WithIndex, scope, prelude, purpose),
                MemberAccessSyntax member => member.With(CaptureUnionStorage(member.Target, scope, prelude, purpose)),
                _ => RewriteExpression(storage, scope, prelude),
            };

        // The element (element at index) with its index evaluated once into a transient local, unless it is a constant.
        private T CaptureStorageIndex<T>(
            ExpressionSyntax index,
            Func<ExpressionSyntax, T> element,
            UnionScope scope,
            List<StatementSyntax>? prelude,
            string purpose) where T : Syntax
        {
            var rewritten = RewriteExpression(index, scope, prelude);
            if (rewritten is ConstantSyntax)
            {
                return element(rewritten);
            }

            if (prelude is null)
            {
                throw Diagnostics.Error(index.Span, DiagnosticCodes.FixedUnionAccess,
                    $"Fixed union {purpose} index '{ExpressionSourceText.Write(index, rewrittenFunction, spellings)}' is evaluated once, which needs a statement of its own here; copy the element to a local of its type first.");
            }

            var name = $"$__rs_union_index_{generatedStorageCaptureOrdinal++}";
            var indexType = types.Of(index, scope.Types);
            var quoted = ExpressionSourceText.Write(index, rewrittenFunction, spellings);
            var type = indexType.Type ?? throw (indexType.Kind == ExpressionTypes.TypeFailure.MixedWordValues
                ? Diagnostics.Error(index.Span, DiagnosticCodes.MixedWordValues,
                    LetTypeInference.MixedWordsMessage(quoted, $"function '{(rewrittenFunction is null ? null : spellings.Spell(rewrittenFunction.Name))}'"))
                : Diagnostics.Error(index.Span, DiagnosticCodes.FixedUnionAccess,
                    $"Fixed union {purpose} index '{quoted}' must be a scalar value that can be captured once, but it has no type: {indexType.Error}."));
            if (StorageSize(type) is not { } size)
            {
                throw Diagnostics.Error(index.Span, DiagnosticCodes.FixedUnionAccess,
                    $"Fixed union {purpose} index must be a scalar value that can be captured once, but its type is '{type}'.");
            }
            if (!enumTypes.Contains(type) && size != 1)
            {
                throw Diagnostics.Error(index.Span, DiagnosticCodes.FixedUnionAccess,
                    $"Fixed union {purpose} index type '{type}' is not byte-backed; transient union indices currently require u8, i8, bool, or an enum. "
                    + "Check that the index is between 0 and 255, then convert it to u8 after checking its range.");
            }

            var captured = element(new IdentifierSyntax(name));
            prelude.Add(new DeclarationSyntax(
                type,
                name,
                Maybe<ExpressionSyntax>.None,
                Maybe.From(rewritten),
                false,
                true)
            {
                CompilerStorage = new(quoted, $"index of the union {purpose}, evaluated once", index.Span, Element: captured) { ReadBeforeStores = true },
            });
            scope.Declare(name, type);
            return captured;
        }

        private static ExpressionStatementSyntax AssignMember(MemberAccessSyntax place, ExpressionSyntax value) =>
            new(new AssignmentSyntax(new MemberAccessLValue(place), value));

        private bool TryUnionTarget(LValue target, UnionScope scope, out UnionLayout layout)
        {
            if (LValueTypeOf(target, scope) is { } type && unions.TryGetValue(type, out layout!))
            {
                return true;
            }

            layout = null!;
            return false;
        }

        // The type the expression type rule gives a value or an assignment target, or null when it gives none.
        private string? TypeOf(ExpressionSyntax expression, UnionScope scope) => types.Of(expression, scope.Types).Type;

        private string? LValueTypeOf(LValue value, UnionScope scope) => types.OfLValue(value, scope.Types).Type;

        private static void RequireStorageSubject(ExpressionSyntax expression, string unionName)
        {
            if (expression is IdentifierSyntax or IndexExpressionSyntax or MemberAccessSyntax)
            {
                return;
            }

            throw Diagnostics.Error(expression.Span, DiagnosticCodes.FixedUnionAccess,
                $"Fixed union '{unionName}' requires a simple local, field, parameter, or fixed-array element here so its tag and payload are evaluated exactly once.");
        }

        private static ExpressionSyntax LValueExpression(LValue value) => value switch
        {
            IdentifierLValue identifier => new IdentifierSyntax(identifier.Identifier),
            IndexLValue index => index.Read(),
            MemberAccessLValue member => member.MemberAccess,
            _ => throw new InternalCompilerError("Fixed union storage must be a local, field, parameter, or fixed-array element."),
        };

        private static MemberAccessSyntax TagAccess(ExpressionSyntax subject) => LayoutAccess(subject, TagFieldName, isCaseField: false);

        private static MemberAccessSyntax PayloadAccess(ExpressionSyntax subject, int index) =>
            LayoutAccess(subject, PayloadName(index), isCaseField: false);

        // A member of a union's layout, read in the union's storage: the access says which (MemberAccessSyntax.Union), as the
        // member's declaration does (LayoutMember).
        private static MemberAccessSyntax LayoutAccess(ExpressionSyntax subject, string member, bool isCaseField) =>
            new(subject, member) { Union = new UnionLayoutMember(member, isCaseField) };

        private static BinaryExpressionSyntax TagCondition(ExpressionSyntax subject, int tag) =>
            new(TagAccess(subject), new ConstantSyntax(tag.ToString()), Operator.Equal);

        // What a storage path rooted at a case designation names: one of its scalar fields (`pacer.motion.x`, returned
        // in field; the designation of a scalar or enum case is its one field), or else a view, the designation itself
        // or a nested struct of its case (`pacer.motion`). The path is a designation or a field chain on one.
        // Every use of such a name resolves it here.
        private bool TryResolveView(ExpressionSyntax expression, UnionScope scope, out CaseView view, out CaseField? field)
        {
            view = null!;
            field = null;
            if (NamePath.NamesOf(expression)?.Select(name => name.Identifier).ToList() is not { } path
                || !scope.TryGetView(path[0], out view))
            {
                return false;
            }

            if (path.Count == 1)
            {
                field = structures.ContainsKey(view.Type) ? null : view.Case.Fields.Single();
                return true;
            }

            // A designation views its case, or a struct inside it, so the rest of the path goes on from there.
            IReadOnlyList<string> within = [.. view.Path, .. path[1..]];
            field = view.Case.Fields.SingleOrDefault(candidate => candidate.SourcePath.SequenceEqual(within));
            if (field is not null)
            {
                return true;
            }

            if (view.Case.Aggregates.Any(aggregate => aggregate.Path.SequenceEqual(within)))
            {
                view = view with { Path = within };
                return true;
            }

            // The bind reports a member a case's type does not declare (#2691).
            throw new InternalCompilerError($"Fixed union case '{view.Case.Type}' has no field named '{string.Join('.', within)}', which the bind rules out.");
        }

        // A designation or a nested struct of its case, but not one of its scalar fields.
        private bool TryResolveAggregateView(ExpressionSyntax expression, UnionScope scope, out CaseView view) =>
            TryResolveView(expression, scope, out view, out var field) && field is null;

        // A case field in the union's storage is one member of its layout (`__rs_union_case_0_motion.x`), as a
        // nested field of an explicit layout is. A view over a case value of its own reaches it field by field, or
        // is that value when the case is a scalar or an enum.
        private ExpressionSyntax CaseFieldAccess(CaseView view, CaseField field) =>
            view.UsesUnionStorage ? LayoutAccess(view.Subject, field.PhysicalName, isCaseField: true)
            : structures.ContainsKey(view.Type) ? MemberAccessSyntax.Along(view.Subject, field.SourcePath)
            : view.Subject;

        // A case field read as a value. A bool in the shared payload may hold another case's byte,
        // because a view can still write after the union changed case, so it reads as `!= false`:
        // exactly 0 or 1, at no cost in a condition.
        private ExpressionSyntax CaseFieldValue(CaseView view, CaseField field)
        {
            var access = CaseFieldAccess(view, field);
            return view.UsesUnionStorage && field.Type == "bool"
                ? new BinaryExpressionSyntax(access, new IdentifierSyntax("false"), Operator.NotEqual)
                : access;
        }

        // The scalar fields a view covers, each with its path from the view: all of a case's for a
        // designation, those under motion for `pacer.motion`.
        private static IEnumerable<(IReadOnlyList<string> Path, CaseField Field)> ViewFields(CaseView view) =>
            view.Case.Fields
                .Where(field => field.SourcePath.Take(view.Path.Count).SequenceEqual(view.Path))
                .Select(field => ((IReadOnlyList<string>)field.SourcePath.Skip(view.Path.Count).ToList(), field));

        // A whole view read as a value: its fields, as an initializer of its type gives them.
        private StructInitializerSyntax CaseViewValue(CaseView view) =>
            new(ViewFields(view).Select(item => new StructFieldInitializerSyntax(item.Path, CaseFieldValue(view, item.Field))), view.Type);

        private static string PayloadName(int index) => $"{PayloadFieldPrefix}{index}";

        // A field of a union's layout, which says what it is (StructFieldSyntax.Union).
        private static StructFieldSyntax LayoutMember(string type, string name, int offset, bool isCaseField, string? heldAs = null) =>
            new(type, name, offset) { Union = new UnionLayoutMember(name, isCaseField, HeldAs: heldAs) };

        // The name of a field of a union's physical layout spread into an aggregate's own layout (FlattenUnionFields).
        private static string FlattenedName(string unionField, string physicalField) => $"{unionField}.{physicalField}";

        private static void AssertErased(ProgramSyntax lowered)
        {
            if (lowered.Unions.Count != 0)
            {
                throw new InternalCompilerError("Fixed-union erasure left union declarations.");
            }

            if (TypePatternFinder.FirstIn(lowered) is not null)
            {
                throw new InternalCompilerError("Fixed-union erasure left runtime type/declaration patterns.");
            }
        }
    }

    internal sealed record UnionLayout(
        string Name,
        int Ordinal,
        IReadOnlyList<CaseLayout> Cases,
        int PayloadSize,
        StructSyntax PhysicalStructure);

    // A case's scalar fields, flattened, and each nested struct by its path.
    internal sealed record CaseLayout(
        string Type,
        int Tag,
        int Size,
        IReadOnlyList<CaseField> Fields,
        IReadOnlyList<CaseAggregate> Aggregates);

    // A nested struct of a case, by the names that reach it from the case (`[motion]`), and its type.
    internal sealed record CaseAggregate(IReadOnlyList<string> Path, string Type);

    // A scalar field of a case by the names that reach it from the case (`[motion, x]`), and its name in the union's layout.
    internal sealed record CaseField(string Type, IReadOnlyList<string> SourcePath, string PhysicalName, int Offset);

    // The selected case of a union, or a nested struct of it at Path (`[motion]`): a zero-copy view
    // whose fields read and write the storage of Subject.
    private sealed record CaseView(ExpressionSyntax Subject, CaseLayout Case, bool UsesUnionStorage = true)
    {
        public IReadOnlyList<string> Path { get; init; } = [];

        public string Type => Path.Count == 0 ? Case.Type : Case.Aggregates.Single(aggregate => aggregate.Path.SequenceEqual(Path)).Type;
    }

    private static bool SameStoragePath(ExpressionSyntax left, ExpressionSyntax right) => (left, right) switch
    {
        (IdentifierSyntax a, IdentifierSyntax b) => a.Identifier == b.Identifier,
        (MemberAccessSyntax a, MemberAccessSyntax b) => a.Member == b.Member && SameStoragePath(a.Target, b.Target),
        (IndexExpressionSyntax a, IndexExpressionSyntax b) => SameStoragePath(a.Base, b.Base) && SameStorageIndex(a.Index, b.Index),
        _ => false,
    };

    private static bool SameStorageIndex(ExpressionSyntax left, ExpressionSyntax right) => (left, right) switch
    {
        (ConstantSyntax a, ConstantSyntax b) => Equals(a.Value, b.Value) && a.StringValue == b.StringValue,
        (IdentifierSyntax a, IdentifierSyntax b) => a.Identifier == b.Identifier,
        _ => false,
    };

    private sealed record UnionProjection(FunctionSyntax Function, UnionLayout Layout);

    private sealed record PatternMatch(int SourceIndex, UnionTypePatternSyntax Pattern, CaseLayout Case);

    // A scope of the lowering: the names and their types, in the expression type rule's scope (Types), and what is no
    // type, the case view a designation names and any known case selected by a hoisted pure union switch.
    private sealed class UnionScope(TypeScope types, UnionScope? parent = null, bool insideHoistedSwitch = false)
    {
        private readonly Dictionary<string, CaseView> views = new(StringComparer.Ordinal);
        private readonly List<(ExpressionSyntax Subject, CaseLayout Case)> knownCases = [];

        public TypeScope Types { get; } = types;
        public bool InsideHoistedSwitch { get; } = insideHoistedSwitch || (parent?.InsideHoistedSwitch ?? false);
        public UnionScope CreateChild() => new(Types.CreateChild(), this, InsideHoistedSwitch);
        public UnionScope CreateHoistedChild() => new(Types.CreateChild(), this, insideHoistedSwitch: true);

        // The scope of a switch case or arm, where each designation of its type patterns is a local of its case type.
        public UnionScope CreateCase(IEnumerable<SwitchCasePatternSyntax> patterns) => new(Types.CreateCase(patterns), this, InsideHoistedSwitch);
        public void Declare(string name, string type) => Types.Declare(name, type);

        // Declared inside a function; the root scope holds the globals. The caller tells parameters apart.
        public bool IsLocal(string name) => Types.Owner(name) is { } owner && !ReferenceEquals(owner, Root.Types);
        private UnionScope Root => parent?.Root ?? this;
        public void DeclareView(string name, CaseView view) => views[name] = view;
        public bool TryGetView(string name, out CaseView view) =>
            views.TryGetValue(name, out view!) || parent is not null && parent.TryGetView(name, out view!);
        public void DeclareKnownCase(ExpressionSyntax subject, CaseLayout @case) => knownCases.Add((subject, @case));
        public bool TryGetKnownCase(ExpressionSyntax subject, out CaseLayout @case)
        {
            foreach (var entry in knownCases)
            {
                if (SameStoragePath(entry.Subject, subject))
                {
                    @case = entry.Case;
                    return true;
                }
            }

            // A name shadowed by an inner case view or local declaration no longer names the parent's storage.
            if (parent is not null && !ShadowsStoragePath(subject))
            {
                return parent.TryGetKnownCase(subject, out @case);
            }

            @case = null!;
            return false;
        }

        private bool ShadowsStoragePath(ExpressionSyntax path) => path switch
        {
            IdentifierSyntax id => views.ContainsKey(id.Identifier) || ReferenceEquals(Types.Owner(id.Identifier), Types),
            MemberAccessSyntax member => ShadowsStoragePath(member.Target),
            IndexExpressionSyntax index => ShadowsStoragePath(index.Base) || (index.Index is IdentifierSyntax idx && ShadowsStoragePath(idx)),
            _ => true,
        };
    }
}
