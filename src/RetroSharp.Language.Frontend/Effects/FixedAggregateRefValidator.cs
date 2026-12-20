using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static class FixedAggregateRefValidator
{
    private static void AddRefViolation(this List<Diagnostic> errors, SourceSpan at, string message) =>
        errors.Add(Diagnostics.At(at, DiagnosticCodes.FixedAggregateRefViolation, message));

    public static IReadOnlyList<Diagnostic> Validate(ProgramSyntax program, ConstantNames? names)
    {
        var errors = new List<Diagnostic>();
        var aggregates = program.Structs.Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
        var structs = program.Structs.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var spellings = StaticMethodSpellings.Build(program);
        var functions = program.Functions
            .GroupBy(function => function.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var globals = Globals(program);
        var walk = new Walk(functions, structs, aggregates, spellings, names, errors);

        foreach (var function in program.Functions)
        {
            // A result parameter is the lowering's (ParameterSyntax.ResultOf): a ref to a scalar or an enum no author writes.
            foreach (var parameter in function.Parameters.Where(parameter => parameter.ResultOf is null))
            {
                if (parameter.IsRef)
                {
                    if (parameter.IsReceiver)
                    {
                        errors.AddRefViolation(parameter.Span, $"Helper '{spellings.Spell(function.Name)}' parameter '{spellings.Variable(parameter.Name)}' is a receiver and must not use ref.");
                    }
                    else if (!aggregates.Contains(parameter.Type) && !parameter.ArrayLength.HasValue)
                    {
                        errors.AddRefViolation(parameter.Span, $"Helper '{spellings.Spell(function.Name)}' parameter '{spellings.Variable(parameter.Name)}' uses ref, but '{spellings.TypeName(parameter.Type)}' is not a fixed aggregate type.");
                    }
                    else if (parameter.DefaultValue.HasValue)
                    {
                        errors.AddRefViolation(parameter.Span, $"Helper '{spellings.Spell(function.Name)}' parameter '{spellings.Variable(parameter.Name)}' uses ref and cannot have a default value; pass 'ref {spellings.Variable(parameter.Name)}' explicitly.");
                    }
                }
                else if (parameter.ArrayLength.HasValue && parameter.DefaultValue.HasValue)
                {
                    errors.AddRefViolation(parameter.Span, $"Helper '{spellings.Spell(function.Name)}' parameter '{spellings.Variable(parameter.Name)}' is an array parameter and cannot have a default value.");
                }
            }

            var scope = globals.Child();
            foreach (var parameter in function.Parameters)
            {
                scope.Declare(parameter.Name, new Symbol(parameter.Type, !parameter.ArrayLength.HasValue || parameter.IsRef, parameter.ArrayLength.HasValue, true, IsParameter: true));
            }

            walk.Block(function.Block, scope);
        }

        foreach (var mutation in FixedAggregateMutationClassifier.Analyze(program, spellings))
        {
            var parameter = mutation.Function.Parameters[mutation.ParameterIndex];
            if (parameter.IsReceiver || parameter.IsRef)
            {
                continue;
            }

            var declaration = parameter.ArrayLength.HasValue
                ? $"ref {spellings.TypeName(parameter.Type)} {spellings.Variable(parameter.Name)}[{ExpressionSourceText.Write(parameter.ArrayLength.Value, mutation.Function, spellings)}]"
                : $"ref {spellings.TypeName(parameter.Type)} {spellings.Variable(parameter.Name)}";
            errors.AddRefViolation(mutation.SiteSpan,
                $"Helper '{spellings.Spell(mutation.Function.Name)}' parameter '{spellings.Variable(parameter.Name)}' is read-only at {mutation.Site}; "
                + $"declare '{declaration}' and pass 'ref {spellings.Variable(parameter.Name)}'.");
        }

        return errors;
    }

    /// <summary>
    /// The storage each ref method returns is what a ref local of the method's type may alias (#3039): a variable, field
    /// or element that is writable and of exactly that type. In the method a parameter it takes by value is its own
    /// read-only copy, so the storage is reached through its receiver, a <c>ref</c> parameter, a global or a static field.
    /// </summary>
    public static IReadOnlyList<Diagnostic> ValidateRefReturns(
        ProgramSyntax program,
        IEnumerable<(FunctionSyntax Method, ExpressionSyntax Target)> returns,
        StaticMethodSpellings spellings)
    {
        var errors = new List<Diagnostic>();
        var structs = program.Structs.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var globals = Globals(program);
        foreach (var (method, target) in returns)
        {
            var scope = globals.Child();
            foreach (var parameter in method.Parameters)
            {
                scope.Declare(parameter.Name, new Symbol(parameter.Type, parameter.IsReceiver || parameter.IsRef, parameter.ArrayLength.HasValue, true));
            }

            var written = ExpressionSourceText.Write(target, method, spellings);
            var prefix = $"'{spellings.Spell(method.Name)}' returns '{written}', which";
            var reason = Judge(target, method.Type, scope, structs, out var info) switch
            {
                AliasFault.NotStorage => $"{prefix} is not storage; a ref method returns a variable, a field or an element: write '=> ref <storage>;'.",
                AliasFault.WholeArray => $"{prefix} is a whole array; return one element with '=> ref {written}[index];'.",
                AliasFault.ReadOnly => $"{prefix} is read-only (a constant, or a parameter '{spellings.Spell(method.Name)}' takes by value), so nothing could be written through it; take the parameter by 'ref', or return the value from a method that does not return 'ref'.",
                AliasFault.OtherType => $"{prefix} has type '{spellings.TypeName(info!.Type)}', not '{spellings.TypeName(method.Type)}'; declare it 'ref {spellings.TypeName(info.Type)} {spellings.Spell(method.Name)}(...)'.",
                _ => null,
            };
            if (reason is not null)
            {
                errors.Add(Diagnostics.At(target.Span.Document is null ? method.Span : target.Span, DiagnosticCodes.RefReturnTarget, reason));
            }
        }

        return errors;
    }

    // The program's globals and static fields, as every function sees them.
    private static Scope Globals(ProgramSyntax program)
    {
        var globals = new Scope();
        foreach (var declaration in program.TopLevelDeclarations)
        {
            globals.Declare(declaration.Name, new Symbol(declaration.Type, !declaration.IsImmutable, declaration.ArrayLength.HasValue, false));
        }

        return globals;
    }

    public static ProgramSyntax ValidateOrThrow(ProgramSyntax program, NameBinding binding)
    {
        Diagnostics.ThrowIfAny(Validate(program, binding.Names));

        return program;
    }

    private sealed class Walk(
        IReadOnlyDictionary<string, List<FunctionSyntax>> functions,
        IReadOnlyDictionary<string, StructSyntax> structs,
        IReadOnlySet<string> aggregates,
        StaticMethodSpellings spellings,
        ConstantNames? names,
        List<Diagnostic> errors)
    {
        public void Block(BlockSyntax block, Scope scope)
        {
            foreach (var statement in block.Statements)
            {
                switch (statement)
                {
                    case BlockSyntax nestedBlock:
                        Block(nestedBlock, scope.Child());
                        break;
                    case DeclarationSyntax { IsRefLocal: true } refLocal:
                        ValidateRefLocal(refLocal, scope, structs, spellings, errors);
                        scope.Declare(refLocal.Name, new Symbol(refLocal.Type, true, false, true));
                        break;
                    case DeclarationSyntax declaration:
                        declaration.Initialization.Execute(expression => Expression(
                            expression,
                            scope,
                            allowInlineStatementValueIndexedRef: !declaration.IsImmutable
                                && !declaration.ArrayLength.HasValue
                                && !aggregates.Contains(declaration.Type)
                                && expression is FunctionCall));
                        scope.Declare(declaration.Name, new Symbol(declaration.Type, !declaration.IsImmutable, declaration.ArrayLength.HasValue, true));
                        break;
                    case ConstDeclarationSyntax constant:
                        Expression(constant.Value, scope);
                        scope.Declare(constant.Name, new Symbol(constant.Type, false, false, true));
                        break;
                    case ExpressionStatementSyntax expression:
                        Expression(
                            expression.Expression,
                            scope,
                            allowInlineStatementValueIndexedRef: expression.Expression is AssignmentSyntax
                            {
                                OperatorSymbol: "=",
                                Left: IdentifierLValue identifier,
                                Right: FunctionCall,
                            }
                            && scope.TryGet(identifier.Identifier, out var destination)
                            && destination.Local
                            && destination.Mutable
                            && !destination.Array
                            && !aggregates.Contains(destination.Type));
                        break;
                    case IfElseSyntax conditional:
                        Expression(conditional.Condition, scope);
                        Block(conditional.ThenBlock, scope.Child());
                        conditional.ElseBlock.Execute(value => Block(value, scope.Child()));
                        break;
                    case WhileSyntax loop:
                        Expression(loop.Condition, scope);
                        Block(loop.Body, scope.Child());
                        break;
                    case DoWhileSyntax loop:
                        Block(loop.Body, scope.Child());
                        Expression(loop.Condition, scope);
                        break;
                    case ForSyntax loop:
                        var forScope = scope.Child();
                        loop.Initializer.Execute(value => Block(new BlockSyntax([value]), forScope));
                        loop.Condition.Execute(value => Expression(value, forScope));
                        loop.Increment.Execute(value => Expression(value, forScope));
                        Block(loop.Body, forScope.Child());
                        break;
                    case RangeForSyntax loop:
                        Expression(loop.Start, scope);
                        Expression(loop.End, scope);
                        Block(loop.Body, scope.Child());
                        break;
                    case SwitchSyntax switchSyntax:
                        Expression(switchSyntax.Subject, scope);
                        foreach (var item in switchSyntax.Cases)
                        {
                            Block(item.Block, scope.Child());
                        }
                        switchSyntax.DefaultBlock.Execute(value => Block(value, scope.Child()));
                        break;
                    case ReturnSyntax returnSyntax:
                        returnSyntax.Expression.Execute(value => Expression(value, scope));
                        break;
                }
            }
        }

        private void Expression(ExpressionSyntax expression, Scope scope, bool allowInlineStatementValueIndexedRef = false)
        {
            switch (expression)
            {
                case FunctionCall call:
                    Call(call.Name, call.Parameters.ToList(), scope, allowInlineStatementValueIndexedRef);
                    foreach (var argument in call.Parameters) Expression(argument, scope);
                    break;
                case QualifiedCallSyntax call:
                    foreach (var argument in call.Parameters) Expression(argument, scope);
                    break;
                case NamedArgumentSyntax named:
                    Expression(named.Expression, scope);
                    break;
                case RefArgumentSyntax reference:
                    Expression(reference.Target, scope);
                    break;
                case AssignmentSyntax assignment:
                    LValue(assignment.Left, scope);
                    Expression(assignment.Right, scope, allowInlineStatementValueIndexedRef);
                    break;
                case BinaryExpressionSyntax binary:
                    Expression(binary.Left, scope);
                    Expression(binary.Right, scope);
                    break;
                case UnaryExpressionSyntax unary: Expression(unary.Operand, scope); break;
                case CastSyntax cast: Expression(cast.Expression, scope); break;
                case MemberAccessSyntax member: Expression(member.Target, scope); break;
                case IndexExpressionSyntax index: Expression(index.Index, scope); break;
                case ConditionalExpressionSyntax conditional:
                    Expression(conditional.Condition, scope);
                    Expression(conditional.WhenTrue, scope);
                    Expression(conditional.WhenFalse, scope);
                    break;
                case ArrayInitializerSyntax array:
                    foreach (var item in array.Elements) Expression(item, scope);
                    break;
                case StructInitializerSyntax initializer:
                    foreach (var field in initializer.Fields) Expression(field.Expression, scope);
                    break;
                case PostfixMutationSyntax postfix:
                    LValue(postfix.Target, scope);
                    break;
                case TransientCaptureExpressionSyntax capture:
                    var captureScope = scope.Child();
                    foreach (var declaration in capture.Captures)
                    {
                        declaration.ArrayLength.Execute(value => Expression(value, captureScope));
                        declaration.Initialization.Execute(value => Expression(value, captureScope));
                        captureScope.Declare(
                            declaration.Name,
                            new Symbol(declaration.Type, !declaration.IsImmutable, declaration.ArrayLength.HasValue, true));
                    }
                    Expression(capture.Expression, captureScope);
                    break;
                case BoundArgumentsExpressionSyntax bound:
                    var boundScope = scope.Child();
                    Block(new BlockSyntax([.. bound.Bindings]), boundScope);
                    Expression(bound.Expression, boundScope);
                    break;
            }
        }

        private void Call(
            string name,
            IReadOnlyList<ExpressionSyntax> arguments,
            Scope scope,
            bool allowInlineStatementValueIndexedRef)
        {
            var call = BindCall(name, arguments, functions);
            var helper = spellings.Spell(name);
            if (call is null)
            {
                return;
            }

            foreach (var parameter in call.Function.Parameters)
            {
                if (parameter.IsReceiver || parameter.ResultOf is not null || !call.Arguments.TryGetValue(parameter.Name, out var value))
                {
                    continue;
                }

                if (parameter.ArrayLength.HasValue)
                {
                    if (parameter.IsRef)
                    {
                        if (value is not RefArgumentSyntax refArray)
                        {
                            continue;
                        }

                        if (!NamePath.Is(refArray.Target))
                        {
                            errors.AddRefViolation(value.Span,
                                $"Helper '{helper}' parameter '{spellings.Variable(parameter.Name)}' requires a fixed array variable or field path; "
                                + $"'{ExpressionSourceText.Write(refArray.Target, null, spellings)}' cannot be passed as an array parameter.");
                            continue;
                        }

                        var arrayInfo = ResolveTarget(refArray.Target, scope, structs);
                        if (arrayInfo is null || !arrayInfo.Array)
                        {
                            errors.AddRefViolation(value.Span,
                                $"Helper '{helper}' parameter '{spellings.Variable(parameter.Name)}' requires a writable fixed array of '{spellings.TypeName(parameter.Type)}'; "
                                + $"'{ExpressionSourceText.Write(refArray.Target, null, spellings)}' is not an array.");
                        }
                        else if (!arrayInfo.Mutable && !arrayInfo.IsParameter)
                        {
                            errors.AddRefViolation(value.Span,
                                $"Helper '{helper}' parameter '{spellings.Variable(parameter.Name)}' requires a writable RAM array; "
                                + $"'{spellings.Variable(arrayInfo.DisplayName)}' is read-only.");
                        }
                    }
                    else if (value is not RefArgumentSyntax && !NamePath.Is(value))
                    {
                        errors.AddRefViolation(value.Span,
                            $"Helper '{helper}' parameter '{spellings.Variable(parameter.Name)}' requires a fixed array variable or field path; "
                            + $"'{ExpressionSourceText.Write(value, null, spellings)}' cannot be passed as an array parameter.");
                    }

                    continue;
                }

                // Whether an argument is passed by ref against its parameter is the bind's verdict; this judges only what a
                // ref argument to a ref parameter targets. A result parameter is given the local its call's value goes to by
                // the lowering that made it (ParameterSyntax.ResultOf), which is a scalar's or an enum's.
                if (!parameter.IsRef || value is not RefArgumentSyntax suppliedRef) continue;
                if (suppliedRef.Target is IndexExpressionSyntax indexed)
                {
                    var inlineStatementValue = allowInlineStatementValueIndexedRef
                        && InlineValueStatementContract.IsStatementBodiedValueHelper(call.Function, names);
                    if (!string.Equals(call.Function.Type, "void", StringComparison.Ordinal) && !inlineStatementValue)
                    {
                        errors.AddRefViolation(value.Span,
                            $"Helper '{helper}' parameter '{spellings.Variable(parameter.Name)}' uses indexed ref, which is supported only for mutating void statement helpers or direct-result statement value helpers.");
                        continue;
                    }

                    ValidateIndexedRefArgument(helper, parameter, indexed, scope, structs, aggregates, spellings, errors);
                    continue;
                }

                var targetInfo = ResolveTarget(suppliedRef.Target, scope, structs);
                if (targetInfo is null)
                {
                    errors.AddRefViolation(value.Span,
                        $"Helper '{helper}' parameter '{spellings.Variable(parameter.Name)}' requires a writable fixed aggregate variable of exact type '{spellings.TypeName(parameter.Type)}'; target expression is not an assignable aggregate.");
                }
                // The applicability rule judges the target's type (including whole arrays passed where one element is expected);
                // this asks only whether it is fixed aggregate storage, which a type the rule does not declare, such as a resource handle, is not.
                else if (!targetInfo.Mutable || !aggregates.Contains(targetInfo.Type))
                {
                    errors.AddRefViolation(value.Span, $"Helper '{helper}' parameter '{spellings.Variable(parameter.Name)}' requires a writable fixed aggregate variable of exact type '{spellings.TypeName(parameter.Type)}'; '{targetInfo.DisplayName}' is not eligible for ref.");
                }
            }
        }

        private void LValue(LValue value, Scope scope)
        {
            if (value is IndexLValue index) Expression(index.Index, scope);
            if (value is MemberAccessLValue member) Expression(member.MemberAccess, scope);
        }
    }

    private static void ValidateRefLocal(
        DeclarationSyntax alias,
        Scope scope,
        IReadOnlyDictionary<string, StructSyntax> structs,
        StaticMethodSpellings spellings,
        List<Diagnostic> errors)
    {
        var written = ExpressionSourceText.Write(((RefArgumentSyntax)alias.Initialization.Value).Target, null, spellings);
        var name = spellings.Variable(alias.Name);
        var prefix = $"The ref local '{name}' aliases '{written}', which";
        var reason = Judge(((RefArgumentSyntax)alias.Initialization.Value).Target, alias.Type, scope, structs, out var target) switch
        {
            AliasFault.NotStorage => $"{prefix} is not storage the compiler can alias; write 'ref {alias.Type} {name} = ref <variable, field or element>;' or copy the value with '{alias.Type} {name} = {written};'.",
            AliasFault.WholeArray => $"{prefix} is a whole array; alias one element with 'ref {alias.Type} {name} = ref {written}[index];'.",
            AliasFault.ReadOnly => $"{prefix} is read-only, so nothing could be written through the alias; copy the value with '{alias.Type} {name} = {written};' instead.",
            AliasFault.OtherType => $"{prefix} has type '{spellings.TypeName(target!.Type)}', not '{spellings.TypeName(alias.Type)}'; declare it as 'ref {spellings.TypeName(target.Type)} {name} = ref {written};'.",
            _ => null,
        };
        if (reason is not null)
        {
            errors.AddRefViolation(alias.Initialization.Value.Span, reason);
        }
    }

    private enum AliasFault { None, NotStorage, WholeArray, ReadOnly, OtherType }

    // What keeps a target from being storage another name may stand for, writable and of exactly the type: the rule of a
    // ref local's target and of a ref method's storage.
    private static AliasFault Judge(ExpressionSyntax expression, string type, Scope scope, IReadOnlyDictionary<string, StructSyntax> structs, out TargetInfo? target)
    {
        target = ResolveTarget(expression, scope, structs);
        return target is null ? AliasFault.NotStorage
            : target.Array ? AliasFault.WholeArray
            : !target.Mutable ? AliasFault.ReadOnly
            : !string.Equals(target.Type, type, StringComparison.Ordinal) ? AliasFault.OtherType
            : AliasFault.None;
    }

    private static void ValidateIndexedRefArgument(
        string helperName,
        ParameterSyntax parameter,
        IndexExpressionSyntax indexed,
        Scope scope,
        IReadOnlyDictionary<string, StructSyntax> structs,
        IReadOnlySet<string> aggregates,
        StaticMethodSpellings spellings,
        List<Diagnostic> errors)
    {
        var arrayTarget = ResolveTarget(indexed.Base, scope, structs);
        if (arrayTarget is null || !arrayTarget.Array)
        {
            errors.AddRefViolation(indexed.Span,
                $"Helper '{helperName}' parameter '{spellings.Variable(parameter.Name)}' requires a writable fixed local array base for indexed ref; "
                + $"'{spellings.Variable(indexed.BaseIdentifier)}' is not an array.");
        }
        else if (!arrayTarget.Local)
        {
            errors.AddRefViolation(indexed.Span,
                $"Helper '{helperName}' parameter '{spellings.Variable(parameter.Name)}' requires a writable fixed local array for indexed ref; "
                + $"'{spellings.Variable(indexed.BaseIdentifier)}' is not local storage.");
        }
        else if (!arrayTarget.Mutable)
        {
            errors.AddRefViolation(indexed.Span,
                $"Helper '{helperName}' parameter '{spellings.Variable(parameter.Name)}' requires a writable fixed {(arrayTarget.IsParameter ? "array" : "local array")} for indexed ref; "
                + $"'{spellings.Variable(indexed.BaseIdentifier)}' is read-only.");
        }
        // As for a direct ref: whether the element is fixed aggregate storage, not whether its type fits.
        else if (!aggregates.Contains(arrayTarget.Type))
        {
            errors.AddRefViolation(indexed.Span,
                $"Helper '{helperName}' parameter '{spellings.Variable(parameter.Name)}' requires a writable fixed aggregate variable of exact type '{spellings.TypeName(parameter.Type)}'; "
                + $"an element of '{spellings.Variable(indexed.BaseIdentifier)}' is not eligible for ref.");
        }
    }

    // The function a call names, with the arguments it supplies by parameter: the first function of the name they bind
    // to by position and name. The applicability rule has already chosen the function by the arguments' types and refused
    // those its parameters do not take, so this binds no type. A receiver call is a function call by now: one left
    // qualified names a method its receiver's type does not have, which ConstantFolder reports.
    private static BoundCall? BindCall(
        string name,
        IReadOnlyList<ExpressionSyntax> arguments,
        IReadOnlyDictionary<string, List<FunctionSyntax>> functions) =>
        functions.GetValueOrDefault(name)?
            .Select(candidate => ParameterSubstitution.TryBindSuppliedArguments(candidate, new FunctionCall(name, arguments), out _) is { } bound
                ? new BoundCall(candidate, bound)
                : null)
            .FirstOrDefault(call => call is not null);

    private static TargetInfo? ResolveTarget(
        ExpressionSyntax expression,
        Scope scope,
        IReadOnlyDictionary<string, StructSyntax> structs)
    {
        switch (expression)
        {
            case IdentifierSyntax identifier:
                return scope.TryGet(identifier.Identifier, out var symbol)
                    ? new TargetInfo(symbol.Type, symbol.Mutable, symbol.Array, symbol.Local, identifier.Identifier, symbol.IsParameter)
                    : null;

            case MemberAccessSyntax memberAccess:
                var parent = ResolveTarget(memberAccess.Target, scope, structs);
                if (parent is null || parent.Array)
                {
                    return null;
                }

                if (structs.TryGetValue(parent.Type, out var structDef))
                {
                    var field = structDef.Fields.FirstOrDefault(f => f.Name == memberAccess.Member);
                    if (field is not null)
                    {
                        return new TargetInfo(
                            field.Type,
                            parent.Mutable,
                            field.ArrayLength.HasValue,
                            parent.Local,
                            $"{parent.DisplayName}.{memberAccess.Member}");
                    }
                }
                return null;

            case IndexExpressionSyntax indexed:
                var baseTarget = ResolveTarget(indexed.Base, scope, structs);
                if (baseTarget is null || !baseTarget.Array)
                {
                    return null;
                }

                return new TargetInfo(
                    baseTarget.Type,
                    baseTarget.Mutable,
                    false,
                    baseTarget.Local,
                    $"{indexed.BaseIdentifier}[...]");

            default:
                return null;
        }
    }

    private sealed record TargetInfo(string Type, bool Mutable, bool Array, bool Local, string DisplayName, bool IsParameter = false);

    private sealed record Symbol(string Type, bool Mutable, bool Array, bool Local, bool IsParameter = false);
    private sealed record BoundCall(
        FunctionSyntax Function,
        IReadOnlyDictionary<string, ExpressionSyntax> Arguments);
    private sealed class Scope(Scope? parent = null)
    {
        private readonly Dictionary<string, Symbol> symbols = new(StringComparer.Ordinal);
        public Scope Child() => new(this);
        public void Declare(string name, Symbol symbol) => symbols[name] = symbol;
        public bool TryGet(string name, out Symbol symbol) => symbols.TryGetValue(name, out symbol!) || parent is not null && parent.TryGet(name, out symbol!);
    }
}
