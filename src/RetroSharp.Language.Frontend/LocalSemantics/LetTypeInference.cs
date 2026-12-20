using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The program with its lets typed, as written (<see cref="Program"/>, which the checks of what each statement stores
/// judge), and the same program with each return converted to its function's type and each argument and default to its
/// parameter's (<see cref="Converted"/>, which the lowerings and the targets read).
/// </summary>
internal sealed record LetTypeInferenceResult(ProgramSyntax Program, IReadOnlyList<Diagnostic> Errors, ProgramSyntax Converted);

internal static class LetTypeInference
{
    public static LetTypeInferenceResult Resolve(ProgramSyntax program, NameBinding binding)
    {
        program = TypeAliasResolver.ResolveAliases(program);
        var errors = new List<Diagnostic>();
        var types = new ExpressionTypes(program, binding);
        var globals = types.ProgramScope(binding.Names);
        var resolver = new Resolver(types, errors, StaticMethodSpellings.Build(program), ProgramFunctions.Of(program));
        var resolvedFunctions = program.Functions
            .Select(function => resolver.ResolveFunction(function, globals))
            .ToList();
        return new LetTypeInferenceResult(
            program.With(functions: resolvedFunctions.Select(function => function.Written).ToList()),
            errors,
            program.With(functions: resolvedFunctions.Select(function => function.Converted).ToList()));
    }

    public static ProgramSyntax ResolveOrThrow(ProgramSyntax program, NameBinding binding)
    {
        var inference = Resolve(program, binding);
        Diagnostics.ThrowIfAny(inference.Errors);

        return inference.Converted;
    }

    private sealed class Resolver(
        ExpressionTypes types,
        List<Diagnostic> errors,
        StaticMethodSpellings spellings,
        IReadOnlyDictionary<string, FunctionSyntax> functions)
    {
        private string owner = "the program";
        private string returnType = "";

        // The values of the function being resolved that a type converts, each with that type, by where they are read: a
        // return's value at its function's type, an argument at its parameter's, a default at its parameter's, an
        // untyped constant arm of a typed integer selection at the selection's and a switch's subject at the width its
        // cases compare it at. A value is keyed by its place, not by its
        // node, which an expansion places at each read of its parameter.
        private readonly Dictionary<ConversionSite, string> conversions = [];

        // The arguments and defaults among those whose conversion keeps their value, which is written implicit.
        private readonly HashSet<ConversionSite> keepingValue = [];

        // The values of the function's selections that convert to the type their selection computes in, each by its
        // selection and its position there: a ?:'s arms 0 and 1, a switch's arms in order and then its default.
        private readonly HashSet<ConversionSite> convertingArms = [];

        // The integer type of each value of the function's selections that is a typed value of one, by its selection and
        // its position there, as convertingArms keys them.
        private readonly Dictionary<ConversionSite, string> armTypes = [];

        public (FunctionSyntax Written, FunctionSyntax Converted) ResolveFunction(FunctionSyntax function, TypeScope globals)
        {
            owner = $"function '{spellings.Spell(function.Name)}'";
            returnType = function.Type;
            conversions.Clear();
            keepingValue.Clear();
            convertingArms.Clear();
            armTypes.Clear();
            var scope = globals.CreateChild();
            foreach (var parameter in function.Parameters)
            {
                scope.Declare(parameter.Name, parameter.Type);
            }

            // An extern's defaults are its target's operands, as its arguments are (ConvertArguments). A default is
            // judged and converted inside as any value written in the body is: its calls' arguments, its selections'
            // values and its switches' subjects.
            if (!function.IsExtern)
            {
                foreach (var parameter in function.Parameters)
                {
                    parameter.DefaultValue.Execute(value =>
                    {
                        CheckMixedWords(value, scope);
                        ConvertArgument(new ConversionSite(parameter, 0), value, parameter.Type, scope);
                    });
                }
            }

            var written = function.WithBlock(ResolveBlock(function.Block, scope));
            return (written, conversions.Count == 0 && convertingArms.Count == 0 && armTypes.Count == 0 ? written : (FunctionSyntax)new ConversionWriter(conversions, keepingValue, convertingArms, armTypes).Rewrite(written));
        }

        // A return stores its value in a value of its function's type, as a local of that type holding it would: an
        // operation computes at that type's width, and a wider value keeps its low bits (#2886). The conversion is written
        // as a cast, as a reference compiler binds one under the return, unless it is an identity.
        private void ConvertReturn(ReturnSyntax returned, TypeScope scope)
        {
            if (returned.Expression.HasValue
                && (ConstantEvaluator.IsIntegerType(returnType) || types.IsEnum(returnType))
                && !IsIdentity(returned.Expression.Value, scope))
            {
                conversions[new ConversionSite(returned, 0)] = returnType;
            }
        }

        // Whether the value already is one of the return type: a selection of such values, or a value of that type that no
        // operation computes.
        private bool IsIdentity(ExpressionSyntax value, TypeScope scope) => value switch
        {
            ConditionalExpressionSyntax selection => IsIdentity(selection.WhenTrue, scope) && IsIdentity(selection.WhenFalse, scope),
            SwitchExpressionSyntax selection => selection.Arms.All(arm => IsIdentity(arm.Value, scope.CreateCase(arm.Patterns))),
            UnaryExpressionSyntax or BinaryExpressionSyntax => false,
            _ => types.Of(value, scope).Type == types.DeclaredValue(returnType).Type,
        };

        // Each argument of a call of a function with a body, at its parameter's type. An extern's arguments are its
        // target's operands, which the target reads at its parameters' types itself; a ref argument is the storage it names.
        private void ConvertArguments(FunctionCall call, TypeScope scope)
        {
            if (!functions.TryGetValue(call.Name, out var function) || function.IsExtern)
            {
                return;
            }

            var parameters = function.Parameters.Select(parameter => parameter.Name).ToList();
            foreach (var (slot, position, value) in ArgumentBinding.Slots(parameters, call.Parameters.ToList()))
            {
                if (value is not RefArgumentSyntax)
                {
                    ConvertArgument(new ConversionSite(call, position), value, function.Parameters[slot].Type, scope);
                }
            }
        }

        // An argument, or a default, is stored in its parameter, as a local of the parameter's type holding it would be: a
        // value the type does not hold keeps its low bits (#2935), and one it holds computes at that type where the body
        // computes with it (#3418). The expansion places the argument at each read of the parameter, so the conversion is
        // written as a cast under the argument, as a reference compiler binds one there: where the argument may hold a
        // value the parameter's type does not, and, implicit, where it keeps the value (KeepsValue).
        private void ConvertArgument(ConversionSite site, ExpressionSyntax value, string type, TypeScope scope)
        {
            if (StoredType(type) is not { } stored)
            {
                return;
            }

            if (MayLeave(value, stored, scope))
            {
                conversions[site] = type;
            }
            else if (KeepsValue(value, stored, type, scope))
            {
                conversions[site] = type;
                keepingValue.Add(site);
            }
        }

        // Whether an argument an integer parameter's type holds takes the implicit conversion to it, which the expansion
        // drops where only the value is read (ParameterSubstitution): a value of another integer type or an untyped
        // constant, whose type would decide what a read of the parameter computes. A parameter of any other type, such
        // as an enum or a resource that an integer stores, takes its argument as it is.
        private bool KeepsValue(ExpressionSyntax value, string stored, string type, TypeScope scope) =>
            ConstantEvaluator.IsIntegerType(type)
            && types.Of(value, scope) is var own && (own.Min is not null || StoredType(own.Type) is { } ownStored && ownStored != stored);

        // Whether the value may be one the integer type does not hold: a constant outside it; a value of a type with values
        // outside it; or an operation over bytes, which a wider expression around its read computes wider, when the type is
        // a byte. The range the store checks prove for a mask or a modulo is the one it has computed at its own type, which
        // the expansion does not do, so only a constant's holds here. A selection may when one of its values may.
        private bool MayLeave(ExpressionSyntax value, string type, TypeScope scope)
        {
            switch (value)
            {
                case ConditionalExpressionSyntax selection:
                    return MayLeave(selection.WhenTrue, type, scope) || MayLeave(selection.WhenFalse, type, scope);
                case SwitchExpressionSyntax selection:
                    return selection.Arms.Any(arm => MayLeave(arm.Value, type, scope.CreateCase(arm.Patterns)))
                           || selection.DefaultValue.HasValue && MayLeave(selection.DefaultValue.Value, type, scope);
            }

            if (ProvenRange.Constant(value, scope) is { } constant)
            {
                return !IntegerRange.Holds(type, constant, constant);
            }

            return StoredType(types.Of(value, scope).Type) is { } own
                   && IntegerRange.TryGet(own, out var min, out var max)
                   && (!IntegerRange.Holds(type, min, max) || value is UnaryExpressionSyntax or BinaryExpressionSyntax && IsByte(own) && IsByte(type));
        }

        // A selection records each of its values that converts to the type it computes in: a typed value of another
        // type, such as a u8 in a u16 selection or either arm of the i16 that holds an i8 and a u8. The arm a constant
        // condition selects stands in its place only when it does not (ConstantFolder). An untyped constant is written
        // as a value of the selection's type when a typed value gives it one, so in its place it computes as the
        // selection does: 200 in a u8 selection wraps where the selection would. In the i16 that yields to a typed word
        // it stays untyped, as that selection does.
        private void RecordConversions(ExpressionSyntax selection, IReadOnlyList<(ExpressionSyntax Value, TypeScope Scope)> values, TypeScope scope)
        {
            var selectionType = types.Of(selection, scope);
            if (selectionType.Type is not { } type)
            {
                return;
            }

            for (var position = 0; position < values.Count; position++)
            {
                var site = new ConversionSite(selection, position);
                // The integer type of a typed value is recorded too: a selection kept for its type keeps only that of the
                // value its constant condition excludes (ConstantFolder). Not that of the i16 that yields to a typed
                // word, which no value written in its place would have.
                var value = types.Of(values[position].Value, values[position].Scope);
                if (value is { Type: { } integer, Min: null, FromConstants: false } && ConstantEvaluator.IsIntegerType(integer))
                {
                    armTypes[site] = integer;
                }

                switch (value)
                {
                    case { Type: { } own, Min: null } when own != type:
                        convertingArms.Add(site);
                        break;
                    case { Min: not null } when selectionType is { FromConstants: false, Min: null } && ConstantEvaluator.IsIntegerType(type):
                        conversions[site] = type;
                        break;
                }
            }
        }

        // A switch compares its subject with every case at one width (ExpressionWidths.Subject), as a reference compiler
        // converts the subject once to the switch's governing type: a byte operator or selection in a switch with a
        // word case is converted to the word of its signedness, so 200 + 101 is 301 against 45 as against 301 (#3854).
        // A subject read by its own type, such as a variable, reads the same at either width and stays as written.
        private void ConvertSubject(ISyntax selection, ExpressionSyntax subject, IEnumerable<SwitchCasePatternSyntax> patterns, TypeScope scope)
        {
            var widths = new ExpressionWidths(types, scope);
            if (widths.TypeAt(subject, widths.Subject(subject, patterns)) is { } type && type != types.Of(subject, scope).Type)
            {
                conversions[new ConversionSite(selection, SubjectPosition)] = type;
                keepingValue.Add(new ConversionSite(selection, SubjectPosition));
            }
        }

        private static bool IsByte(string type) => type is "u8" or "i8";

        // The integer type that stores a value of the type: an integer type itself, the word a wide enum is stored in, or a
        // byte for an enum whose values fit one; null for any other type.
        private string? StoredType(string? type) =>
            type is null ? null
            : types.DeclaredValue(type).Type is { } declared && ConstantEvaluator.IsIntegerType(declared) ? declared
            : types.IsEnum(type) ? "u8"
            : null;

        // Writes each conversion as a cast of the value, rewritten, where it is read: under its return, its argument (a
        // named one keeps its name) or its default; and on each selection, which of its values convert to its type.
        private sealed class ConversionWriter(
            IReadOnlyDictionary<ConversionSite, string> conversions,
            IReadOnlySet<ConversionSite> keepingValue,
            IReadOnlySet<ConversionSite> convertingArms,
            IReadOnlyDictionary<ConversionSite, string> armTypes) : SyntaxRewriter
        {
            protected override ReturnSyntax RewriteReturn(ReturnSyntax node)
            {
                var rewritten = base.RewriteReturn(node);
                return conversions.TryGetValue(new ConversionSite(node, 0), out var type)
                    ? new ReturnSyntax(Maybe<ExpressionSyntax>.From(Cast(new ConversionSite(node, 0), type, rewritten.Expression.Value, node.Expression.Value))).From(node)
                    : rewritten;
            }

            protected override FunctionCall RewriteFunctionCall(FunctionCall node)
            {
                var rewritten = base.RewriteFunctionCall(node);
                var written = node.Parameters.ToList();
                var arguments = rewritten.Parameters.ToList();
                var changed = false;
                for (var index = 0; index < written.Count; index++)
                {
                    var site = new ConversionSite(node, index);
                    if (!conversions.TryGetValue(site, out var type))
                    {
                        continue;
                    }

                    var value = written[index] is NamedArgumentSyntax named ? named.Expression : written[index];
                    arguments[index] = arguments[index] is NamedArgumentSyntax argument
                        ? new NamedArgumentSyntax(argument.Name, Cast(site, type, argument.Expression, value)).From(argument)
                        : Cast(site, type, arguments[index], value);
                    changed = true;
                }

                return changed
                    ? new FunctionCall(node.Name, arguments, node.HasExplicitReceiver) { IsGlobal = node.IsGlobal }.Rebuilt(node)
                    : rewritten;
            }

            protected override ConditionalExpressionSyntax RewriteConditionalExpression(ConditionalExpressionSyntax node)
            {
                var rewritten = base.RewriteConditionalExpression(node);
                return new ConditionalExpressionSyntax(
                    rewritten.Condition,
                    Converted(node, 0, rewritten.WhenTrue, node.WhenTrue),
                    Converted(node, 1, rewritten.WhenFalse, node.WhenFalse))
                {
                    WhenTrueConverts = Converts(node, 0),
                    WhenFalseConverts = Converts(node, 1),
                    WhenTrueType = TypeOf(node, 0),
                    WhenFalseType = TypeOf(node, 1),
                }.From(node);
            }

            protected override SwitchSyntax RewriteSwitch(SwitchSyntax node)
            {
                var rewritten = base.RewriteSwitch(node);
                var subject = Subject(node, rewritten.Subject);
                return ReferenceEquals(subject, rewritten.Subject)
                    ? rewritten
                    : new SwitchSyntax(subject, rewritten.Cases, rewritten.DefaultBlock).From(node);
            }

            protected override SwitchExpressionSyntax RewriteSwitchExpression(SwitchExpressionSyntax node)
            {
                var rewritten = base.RewriteSwitchExpression(node);
                return new SwitchExpressionSyntax(
                    Subject(node, rewritten.Subject),
                    rewritten.Arms
                        .Select((arm, position) => new SwitchExpressionArmSyntax(arm.Patterns, Converted(node, position, arm.Value, node.Arms[position].Value))
                        {
                            Converts = Converts(node, position),
                            Type = TypeOf(node, position),
                        })
                        .ToList(),
                    rewritten.DefaultValue.Map(value => Converted(node, node.Arms.Count, value, node.DefaultValue.Value)))
                {
                    DefaultConverts = Converts(node, node.Arms.Count),
                    DefaultType = TypeOf(node, node.Arms.Count),
                }.From(node);
            }

            // A switch's subject, rewritten, as a cast to the word its cases compare it at, where it converts.
            private ExpressionSyntax Subject(ISyntax selection, ExpressionSyntax subject) =>
                conversions.TryGetValue(new ConversionSite(selection, SubjectPosition), out var type)
                    ? Cast(new ConversionSite(selection, SubjectPosition), type, subject, subject)
                    : subject;

            private bool Converts(ExpressionSyntax selection, int position) => convertingArms.Contains(new ConversionSite(selection, position));

            private string? TypeOf(ExpressionSyntax selection, int position) => armTypes.GetValueOrDefault(new ConversionSite(selection, position));

            // A selection's value, rewritten, as a cast to the selection's type where the value is a constant written in it;
            // a diagnostic quotes the constant as written.
            private ExpressionSyntax Converted(ExpressionSyntax selection, int position, ExpressionSyntax value, ExpressionSyntax written) =>
                conversions.TryGetValue(new ConversionSite(selection, position), out var type)
                    ? new CastSyntax(type, value) { FoldedFrom = written }.From(written)
                    : value;

            protected override ParameterSyntax RewriteParameter(ParameterSyntax node)
            {
                var rewritten = base.RewriteParameter(node);
                if (!conversions.TryGetValue(new ConversionSite(node, 0), out var type))
                {
                    return rewritten;
                }

                return new ParameterSyntax(
                    node.Type,
                    node.Name,
                    Maybe<ExpressionSyntax>.From(Cast(new ConversionSite(node, 0), type, rewritten.DefaultValue.Value, node.DefaultValue.Value)),
                    node.IsReceiver,
                    node.IsRef,
                    node.IsImplicitReceiver)
                {
                    ArrayLength = rewritten.ArrayLength,
                    Attributes = rewritten.Attributes,
                    ResultOf = node.ResultOf,
                    IsCompileTime = node.IsCompileTime,
                }.From(node);
            }

            private CastSyntax Cast(ConversionSite site, string type, ExpressionSyntax value, ExpressionSyntax written) =>
                new CastSyntax(type, value) { IsImplicit = keepingValue.Contains(site) }.From(written);
        }

        // Where a converted value is read: the return, the parameter whose default it is, the call and the position of
        // the argument among those it writes, or the selection and the position of its value (a ?:'s arms 0 and 1, a
        // switch's arms in order and then its default). Syntax nodes compare by reference.
        private readonly record struct ConversionSite(ISyntax Holder, int Position);

        // The position of a switch's subject among the values of its switch, before its arms.
        private const int SubjectPosition = -1;

        private BlockSyntax ResolveBlock(BlockSyntax block, TypeScope scope) => ResolveBlockCore(block, scope).From(block);

        private BlockSyntax ResolveBlockCore(BlockSyntax block, TypeScope scope)
        {
            var statements = new List<StatementSyntax>();
            foreach (var statement in block.Statements)
            {
                statements.Add(ResolveStatement(statement, scope));
            }

            return block.WithStatements(statements);
        }

        private StatementSyntax ResolveStatement(StatementSyntax statement, TypeScope scope) => ResolveStatementCore(statement, scope).From(statement);

        private StatementSyntax ResolveStatementCore(StatementSyntax statement, TypeScope scope)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    return ResolveBlock(nestedBlock, scope.CreateChild());
                case ConstDeclarationSyntax constant:
                    CheckMixedWords(constant.Value, scope);
                    types.DeclareConstant(scope, constant);
                    return constant;
                case DeclarationSyntax declaration:
                    return ResolveDeclaration(declaration, scope);
                case IfElseSyntax ifElse:
                    CheckMixedWords(ifElse.Condition, scope);
                    return new IfElseSyntax(
                        ifElse.Condition,
                        ResolveBlock(ifElse.ThenBlock, scope.CreateChild()),
                        ifElse.ElseBlock.Map(block => ResolveBlock(block, scope.CreateChild())));
                case WhileSyntax whileSyntax:
                    CheckMixedWords(whileSyntax.Condition, scope);
                    return new WhileSyntax(whileSyntax.Condition, ResolveBlock(whileSyntax.Body, scope.CreateChild()));
                case DoWhileSyntax doWhileSyntax:
                    CheckMixedWords(doWhileSyntax.Condition, scope);
                    return new DoWhileSyntax(ResolveBlock(doWhileSyntax.Body, scope.CreateChild()), doWhileSyntax.Condition);
                case RangeForSyntax rangeForSyntax:
                    {
                        var loopScope = scope.CreateChild();
                        CheckMixedWords(rangeForSyntax.Start, scope);
                        CheckMixedWords(rangeForSyntax.End, scope);
                        loopScope.Declare(rangeForSyntax.Identifier, rangeForSyntax.Type);
                        return rangeForSyntax.With(body: ResolveBlock(rangeForSyntax.Body, loopScope));
                    }
                case ForSyntax forSyntax:
                    {
                        var loopScope = scope.CreateChild();
                        var initializer = forSyntax.Initializer.Map(statement => ResolveStatement(statement, loopScope));
                        forSyntax.Condition.Execute(condition => CheckMixedWords(condition, loopScope));
                        forSyntax.Increment.Execute(increment => CheckMixedWords(increment, loopScope));
                        return new ForSyntax(
                            initializer,
                            forSyntax.Condition,
                            forSyntax.Increment,
                            ResolveBlock(forSyntax.Body, loopScope.CreateChild()));
                    }
                case SwitchSyntax switchSyntax:
                    {
                        CheckMixedWords(switchSyntax.Subject, scope);
                        // The conversion of its subject is the resolved switch's, which the conversions are written on.
                        var resolved = new SwitchSyntax(
                            switchSyntax.Subject,
                            switchSyntax.Cases
                                .Select(switchCase => new SwitchCaseSyntax(
                                    switchCase.Patterns,
                                    ResolveBlock(switchCase.Block, scope.CreateCase(switchCase.Patterns))).From(switchCase))
                                .ToList(),
                            switchSyntax.DefaultBlock.Map(block => ResolveBlock(block, scope.CreateChild())));
                        ConvertSubject(resolved, resolved.Subject, resolved.Cases.SelectMany(switchCase => switchCase.Patterns), scope);
                        return resolved;
                    }
                case ReturnSyntax returned:
                    CheckMixedWords(returned, scope);
                    ConvertReturn(returned, scope);
                    return returned;
                default:
                    CheckMixedWords(statement, scope);
                    return statement;
            }
        }

        // Arithmetic and selections in place mean what a let of them means, so one that mixes i16 and u16 is rejected as
        // the let rejects it, once, at the outermost operation that mixes. It sees the scope the statement is in, where it
        // also judges the arguments of each call it meets against their parameters (ConvertArguments).
        private void CheckMixedWords(ISyntax syntax, TypeScope scope) => new MixedWordFinder(this, scope).Visit(syntax);

        private sealed class MixedWordFinder(Resolver resolver, TypeScope scope) : SyntaxWalker
        {
            protected override void VisitFunctionCall(FunctionCall node)
            {
                resolver.ConvertArguments(node, scope);
                base.VisitFunctionCall(node);
            }

            protected override void VisitBinaryExpression(BinaryExpressionSyntax node)
            {
                if (!Mixes(node))
                {
                    base.VisitBinaryExpression(node);
                }
            }

            // `x += v` and the other compounds the parser keeps do the operation `x + v`, as those it writes as
            // `x = x op v` do (CompoundAssignmentSyntax).
            protected override void VisitAssignment(AssignmentSyntax node)
            {
                if (node.LongForm() is not { } operation || !Mixes(operation))
                {
                    base.VisitAssignment(node);
                }
            }

            protected override void VisitConditionalExpression(ConditionalExpressionSyntax node)
            {
                if (!Mixes(node))
                {
                    resolver.RecordConversions(node, [(node.WhenTrue, scope), (node.WhenFalse, scope)], scope);
                    base.VisitConditionalExpression(node);
                }
            }

            protected override void VisitSwitchExpression(SwitchExpressionSyntax node)
            {
                if (!Mixes(node))
                {
                    resolver.ConvertSubject(node, node.Subject, node.Arms.SelectMany(arm => arm.Patterns), scope);
                    resolver.RecordConversions(
                        node,
                        [
                            .. node.Arms.Select(arm => (arm.Value, scope.CreateCase(arm.Patterns))),
                            .. node.DefaultValue.HasValue ? [(node.DefaultValue.Value, scope)] : Array.Empty<(ExpressionSyntax, TypeScope)>(),
                        ],
                        scope);
                    base.VisitSwitchExpression(node);
                }
            }

            // An arm's value is read in its case, which declares the arm's designation.
            protected override void VisitSwitchExpressionArm(SwitchExpressionArmSyntax node)
            {
                foreach (var pattern in node.Patterns)
                {
                    VisitSwitchCasePattern(pattern);
                }

                new MixedWordFinder(resolver, scope.CreateCase(node.Patterns)).Visit(node.Value);
            }

            private bool Mixes(ExpressionSyntax expression) => resolver.ReportMixedWords(expression, scope);
        }

        private bool ReportMixedWords(ExpressionSyntax expression, TypeScope scope)
        {
            if (types.Of(expression, scope).Kind != ExpressionTypes.TypeFailure.MixedWordValues)
            {
                return false;
            }

            errors.Add(Diagnostics.At(expression.Span, DiagnosticCodes.MixedWordValues, MixedWordsMessage(ExpressionSourceText.Write(expression, null, spellings), owner)));
            return true;
        }

        private DeclarationSyntax ResolveDeclaration(DeclarationSyntax declaration, TypeScope scope)
        {
            var type = declaration.Type;
            var inferenceFailed = false;
            if (declaration.IsImmutable && type == DeclarationSyntax.InferredTypeName)
            {
                if (!declaration.Initialization.HasValue)
                {
                    errors.Add(Diagnostics.At(declaration.Span, DiagnosticCodes.CannotInferLetType, $"Cannot infer type of let '{spellings.Variable(declaration.Name)}': an initializer is required."));
                    type = "u8";
                }
                else
                {
                    var inferred = types.Of(declaration.Initialization.Value, scope);
                    if (inferred.Error is not null)
                    {
                        inferenceFailed = true;
                        var (code, message) = inferred.Kind switch
                        {
                            ExpressionTypes.TypeFailure.MixedWordValues => (DiagnosticCodes.MixedWordValues, $"Cannot infer type of let '{spellings.Variable(declaration.Name)}': expression mixes i16 and u16 word values; {MixedWordsAdvice}."),
                            ExpressionTypes.TypeFailure.ConstantOutOfRange =>
                                (DiagnosticCodes.ConstantOutOfRange, $"Cannot infer type of let '{spellings.Variable(declaration.Name)}' from {inferred.Error}; use a constant in that range."),
                            _ => (DiagnosticCodes.CannotInferLetType, $"Cannot infer type of let '{spellings.Variable(declaration.Name)}' safely from {inferred.Error}; add an explicit cast."),
                        };
                        errors.Add(Diagnostics.At(declaration.Initialization.Value.Span, code, message));
                        type = "u8";
                    }
                    else
                    {
                        type = inferred.DeclaredType!;
                    }
                }
            }

            // A let that could not be typed reported its own error, which already names the mixed operation.
            if (!inferenceFailed)
            {
                CheckMixedWords(declaration, scope);
            }

            var resolved = declaration.With(type: type);
            scope.Declare(declaration.Name, type);
            return resolved;
        }
    }

    private const string MixedWordsAdvice = "cast one operand to the type of the other, such as (i16)value";

    // Why an expression that mixes word values has no type, and what to write instead; owner names where it is written.
    internal static string MixedWordsMessage(string quoted, string owner) =>
        $"'{quoted}' in {owner} mixes i16 and u16 word values; {MixedWordsAdvice}.";

    // The built-in scalar types: a value of one is a number, never an aggregate.
    internal static bool IsScalarType(string type) => type is "i8" or "u8" or "i16" or "u16" or "bool";

    // A built-in scalar or an enum the program declares: the one-value types every lowering copies by value.
    internal static bool IsScalarOrEnumType(string type, IEnumerable<string> enumNames) =>
        IsScalarType(type) || enumNames.Contains(type);
}
