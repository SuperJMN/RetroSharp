using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The one rule that judges a value against the position it is written in (#3810), on the tree as written. Every
/// position that holds an expression says once what it takes (<see cref="Positions"/>): a number or a bool, the
/// declared type, the subject of a switch, a value with members, an array by its name, or nothing, as a statement does.
/// <see cref="Judge(Syntax, string, ResolvedType?, Syntax?, Takes, bool)"/> then judges what the type rule says the
/// value is against it, and reports at the value: an array's name, which is no value (C11 6.3.2.1p3, with no
/// conversion to a pointer, #2850); a value of a type parameter without a constraint, which is only stored, passed and
/// passed by reference, as C#'s (#2966); and a value of a struct, a union or a constrained type parameter,
/// which is no number and no bool (#3774), nor is one of an <c>[opaque]</c> enum, which is only compared and cast
/// (#429). The datum is the bind's: the declarations of the symbol of the value's type
/// (<see cref="NameBinding.TypeOf(ExpressionSyntax)"/>) and the array a name names (<see cref="NameBinding.ArrayOf"/>),
/// whatever names the value or writes its type. A generic's body is judged once, as written, under its constraints, as
/// Roslyn judges a type parameter's value, and again under each instantiation, where a field of a type parameter's
/// value has a declaration. A value of an interface type is the interface lowering's, and the conversion of a store is
/// the store rule's, which needs each number's proven range (<see cref="BoolConversionValidator"/>).
/// </summary>
internal sealed class ValuePositions(NameBinding binding) : SyntaxWalker
{
    private const string UseFields = "Use one of its fields instead.";

    private readonly Dictionary<Syntax, Takes> positions = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Syntax> refusedOperators = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SourceSpan> reported = [];
    private readonly HashSet<TypeSyntax> named = new(ReferenceEqualityComparer.Instance);
    private readonly List<Diagnostic> errors = [];
    private FunctionSyntax? function;

    /// <summary>The errors of the rule in the bound program.</summary>
    public static IReadOnlyList<Diagnostic> Judge(NameBinding binding) => Judge(binding.Program, binding);

    /// <summary>The errors of the rule in a declaration of the bound program, such as a generic's, under a bind.</summary>
    public static IReadOnlyList<Diagnostic> Judge(Syntax declaration, NameBinding binding)
    {
        var judge = new ValuePositions(binding);
        judge.Visit(declaration);
        return judge.errors;
    }

    /// <summary>Whether a value of the type is one the rule refuses where a number or a bool is needed.</summary>
    public static bool IsNoNumber(NameBinding binding, ResolvedType? type) =>
        new ValuePositions(binding) is var rule && (rule.KindOf(type) is not null || rule.Unconstrained(type) is not null);

    // A variant of another target is not in the build; a bind with no target keeps no variant.
    protected override void VisitFunction(FunctionSyntax node)
    {
        if (node.IsKeptFor(binding.Target))
        {
            var outer = function;
            function = node;
            base.VisitFunction(node);
            function = outer;
        }
    }

    protected override void VisitInterfaceMethod(InterfaceMethodSyntax node)
    {
        var outer = function;
        function = node.Body;
        base.VisitInterfaceMethod(node);
        function = outer;
    }

    // Each expression a node holds is given what its position takes and judged against it, before the walk enters it:
    // one the walk enters with no position is a slot Positions does not list.
    protected override void Enter(ISyntax syntax)
    {
        if (syntax is ExpressionSyntax entered && !positions.ContainsKey(entered))
        {
            throw new InternalCompilerError($"The value rule lists no position for the {entered.GetType().Name} '{ExpressionSourceText.Write(entered)}' (ValuePositions.Positions).");
        }

        switch (syntax)
        {
            case AssignmentSyntax { OperatorSymbol: "=" } assignment:
                Target(assignment.Left, new Written());
                break;
            case AssignmentSyntax assignment:
                Target(assignment.Left, new Scalar($"apply '{assignment.OperatorSymbol}' to", Operator: assignment));
                break;
            case PostfixMutationSyntax mutation:
                Target(mutation.Target, new Scalar($"apply '{mutation.OperatorSymbol}' to"));
                break;
            case CastSyntax cast:
                CastType(cast);
                break;
            case TypeAliasSyntax { WrittenType: { } target }:
                named.Add(target);
                break;
            case TypeSyntax type:
                Storage(type);
                break;
        }

        foreach (var (value, takes) in Positions(syntax))
        {
            positions[value] = takes;
            Judge(value, takes);
        }
    }

    /// <summary>What a position takes of the value written in it.</summary>
    private abstract record Takes;

    /// <summary>A number or a bool: 'Cannot <c>Verb</c> <c>value</c>, a value of type T<c>Role</c>: ...'; one error for the operands of <c>Operator</c>. With <c>TakesOpaque</c>, also a value of an opaque enum.</summary>
    private sealed record Scalar(string Verb, string Role = "", string Advice = UseFields, Syntax? Operator = null, string? Authored = null, bool TakesOpaque = false) : Takes;

    /// <summary>A value of a selection: values of an aggregate or type parameter must all have that one type.</summary>
    private sealed record Selected(ExpressionSyntax Selection) : Takes;

    /// <summary>The declared type of a target, or with <c>Inferred</c> the value's own, as a <c>let</c> does.</summary>
    private sealed record Stored(ResolvedType? Target, bool Inferred = false) : Takes;

    /// <summary>The type of the parameter that takes the argument of a call.</summary>
    private sealed record Passed(Syntax Call, ExpressionSyntax Argument) : Takes;

    /// <summary>What <c>ref</c> names: storage of the type its position takes, an array by its name included.</summary>
    private sealed record Referenced(Takes Storage) : Takes;

    /// <summary>The subject of a switch: a number when a case is a value or a range pattern, a union when its cases are type patterns.</summary>
    private sealed record Subject(bool ByValue, bool ByType, bool ByRange) : Takes;

    /// <summary>A value with members: the field read through it, or with none the receiver of a call.</summary>
    private sealed record Owner(string? Field) : Takes;

    /// <summary>An array by its name.</summary>
    private sealed record Named : Takes;

    /// <summary>The array initializer of an array's declaration.</summary>
    private sealed record Elements(DeclarationSyntax Array) : Takes;

    /// <summary>The target of <c>=</c>, which takes no value.</summary>
    private sealed record Written : Takes;

    /// <summary>Nothing: a statement, which is a call, an assignment or a mutation.</summary>
    private sealed record Statement : Takes;

    /// <summary>A pattern that names a type, which is no value.</summary>
    private sealed record TypeName : Takes;

    /// <summary>An interpolated text hole handled by a text sink's <c>Value</c> method, which may take a struct or a fixed-size array.</summary>
    private sealed record SinkValue : Takes;

    private static Scalar Use(string role) => new("use", $", {role}");

    // The list of positions, once: each expression a node holds, with what its position takes.
    private IEnumerable<(ExpressionSyntax Value, Takes Takes)> Positions(ISyntax syntax)
    {
        switch (syntax)
        {
            case ConstDeclarationSyntax node:
                return [(node.Value, node.WrittenType is { } type ? new Stored(binding.TypeOf(type)) : new Stored(null, Inferred: true))];
            case EnumMemberSyntax node:
                return Optional(node.Value, Use("as an enum member's value"));
            case StructFieldSyntax node:
                return Optional(node.ArrayLength, Use("as an array length"));
            case DeclarationSyntax node:
                return
                [
                    .. Optional(node.ArrayLength, Use("as an array length")),
                    .. Optional(node.Initialization, node.ArrayLength.HasValue ? new Elements(node)
                        : node.Type == DeclarationSyntax.InferredTypeName ? new Stored(null, Inferred: true)
                        : StoredAs(node.WrittenType)),
                ];
            case ParameterSyntax node:
                return [.. Attributes(node.Attributes), .. Optional(node.ArrayLength, Use("as an array length")), .. Optional(node.DefaultValue, StoredAs(node.WrittenType))];
            case FunctionSyntax node:
                return Attributes(node.Attributes);
            case ReturnSyntax node:
                return Optional(node.Expression, StoredAs(function?.WrittenType));
            case ExpressionStatementSyntax node:
                return [(node.Expression, new Statement())];
            case ArrayInitializerSyntax node:
                return node.Elements.Select(element => (element, (Takes)new Stored(null)));

            // Each field stores into that field of the type the initializer writes, or else of its target's.
            case StructInitializerSyntax node:
                {
                    var built = node.WrittenType is { } written ? binding.TypeOf(written) : (positions.GetValueOrDefault(node) as Stored)?.Target;
                    return node.Fields.Select(field => (field.Expression, (Takes)new Stored(built is null ? null : binding.TypeOfField(built, field.Name))));
                }

            case QualifiedCallSyntax node:
                return [(node.Receiver, new Owner(null)), .. node.Parameters.Select(argument => (argument, (Takes)new Passed(node, argument)))];

            // The compiler's zero form clears the storage it names, an array whole included (StorageZeroLowerer).
            case FunctionCall node:
                return node.Name == StorageZeroLowerer.FormName && node.Parameters.ToList() is [var storage]
                    ? [(storage, new Named())]
                    : node.Parameters.Select(argument => (argument, (Takes)new Passed(node, argument)));
            case NamedArgumentSyntax node:
                return [(node.Expression, positions[node])];
            case RefArgumentSyntax node:
                return [(node.Target, new Referenced(positions[node]))];
            case AssignmentSyntax { OperatorSymbol: "=" } node:
                return [(node.Right, new Stored(TargetType(node.Left)))];
            case AssignmentSyntax node:
                return [(node.Right, new Scalar($"apply '{node.OperatorSymbol}' to", Operator: node))];
            case CallLValue node:
                return [(node.Call, new Written())];
            case PointerDerefLValue node:
                return [(node.Expression, Use("as a pointer"))];
            case IndexLValue node:
                return [(node.Base, new Named()), (node.Index, Use("as an index"))];
            case IndexExpressionSyntax node:
                return [(node.Base, new Named()), (node.Index, Use("as an index"))];
            case MemberAccessSyntax node:
                return [(node.Target, new Owner(node.Member))];
            case CountOfSyntax node:
                return [(node.Base, new Named())];
            case InterpolatedStringSyntax node:
                {
                    var passed = positions.GetValueOrDefault(node) as Passed;
                    // Single-file SDK pre-composition validation binds each library file in isolation, so a call to a
                    // text-sink function declared in another file has no candidates and no failure yet.
                    var unresolved = passed is not null
                        && binding.FunctionOf(passed.Call).Count == 0
                        && binding.FailureOf(passed.Call, binding.Target) is null;
                    var sink = passed is not null
                        && InterpolatedText.SinkArgument(binding, passed.Call, passed.Argument) is var (found, _)
                        ? found
                        : null;
                    return node.Parts.Select(part => part.Hole).OfType<ExpressionSyntax>().Select(hole =>
                        (hole, unresolved || (sink is not null && binding.MatchTextSinkValue(sink, hole).IsHandled)
                            ? (Takes)new SinkValue()
                            : Use("in interpolated text")));
                }

            // A cast to an interface type is the interface rule's, as a value of one is (StaticInterfaceLowerer).
            case CastSyntax node:
                {
                    var cast = node.WrittenType is { } written ? binding.TypeOf(written) : null;
                    return [(node.Expression, BoundTypes.IsInterface(cast?.Symbol) ? new Stored(cast) : new Scalar("cast", TakesOpaque: true))];
                }

            case UnaryExpressionSyntax node:
                return [(node.Operand, new Scalar($"apply '{node.OperatorSymbol}' to"))];

            // One error for an operator, at its first operand of such a type. A compound assignment the parser wrote as its
            // long form (CompoundAssignmentSyntax) is named as its author wrote it, and so is its target.
            case BinaryExpressionSyntax node:
                {
                    var symbol = node.Compound?.Symbol ?? node.Operator.Symbol;
                    var operand = new Scalar($"apply '{symbol}' to", Advice: symbol is "==" or "!=" or "<" or "<=" or ">" or ">=" ? "Compare its fields instead." : UseFields, Operator: node, TakesOpaque: symbol is "==" or "!=");
                    return [(node.Left, operand with { Authored = node.Compound?.AuthoredTarget }), (node.Right, operand)];
                }

            case ConditionalExpressionSyntax node:
                return [(node.Condition, Use("as a condition")), (node.WhenTrue, new Selected(node)), (node.WhenFalse, new Selected(node))];
            case SwitchExpressionSyntax node:
                return
                [
                    (node.Subject, SubjectOf(node.Arms.SelectMany(arm => arm.Patterns))),
                    .. node.Arms.SelectMany(arm => arm.Patterns).SelectMany(Pattern),
                    .. node.Arms.Select(arm => (arm.Value, (Takes)new Selected(node))),
                    .. Optional(node.DefaultValue, new Selected(node)),
                    .. node.RepeatedDefaults.Select(repeated => (repeated.Value, (Takes)new Selected(node))),
                ];
            case SwitchSyntax node:
                return [(node.Subject, SubjectOf(node.Cases.SelectMany(each => each.Patterns)))];
            case SwitchCaseSyntax node:
                return node.Patterns.SelectMany(Pattern);
            case IfElseSyntax node:
                return [(node.Condition, Use("as a condition"))];
            case WhileSyntax node:
                return [(node.Condition, Use("as a condition"))];
            case DoWhileSyntax node:
                return [(node.Condition, Use("as a condition"))];
            case ForSyntax node:
                return [.. Optional(node.Condition, Use("as a condition")), .. Optional(node.Increment, new Statement())];
            case RangeForSyntax node:
                return [(node.Start, Use("as a range bound")), (node.End, Use("as a range bound"))];
            default:
                return [];
        }
    }

    private static IEnumerable<(ExpressionSyntax, Takes)> Optional(Maybe<ExpressionSyntax> value, Takes takes) =>
        value.HasValue ? [(value.Value, takes)] : [];

    private static IEnumerable<(ExpressionSyntax, Takes)> Attributes(IEnumerable<AttributeSyntax> attributes) =>
        attributes.SelectMany(attribute => attribute.Arguments).Select(argument => (argument, (Takes)Use("as an attribute's argument")));

    private Stored StoredAs(TypeSyntax? written) => new(written is null ? null : binding.TypeOf(written));

    // A pattern with a designation names a type, and so may a pattern of one name, which the bind's symbol says.
    private bool NamesType(SwitchCasePatternSyntax pattern) =>
        pattern.TypePattern.HasValue || pattern.End.HasNoValue && binding.SymbolOf(pattern.Start) is TypeSymbol or AggregateSymbol;

    private Subject SubjectOf(IEnumerable<SwitchCasePatternSyntax> patterns)
    {
        var all = patterns.ToList();
        return new(all.Any(pattern => !NamesType(pattern)), all.Any(NamesType), all.Any(pattern => pattern.End.HasValue));
    }

    private IEnumerable<(ExpressionSyntax, Takes)> Pattern(SwitchCasePatternSyntax pattern) => NamesType(pattern)
        ? [(pattern.Start, new TypeName())]
        : [(pattern.Start, CaseValue(pattern)), .. Optional(pattern.End, CaseValue(pattern))];

    // A case value is compared with ==, and a range's bounds by their order.
    private static Scalar CaseValue(SwitchCasePatternSyntax pattern) => Use("as a case value") with { TakesOpaque = pattern.End.HasNoValue };

    // The target of an assignment or a mutation: an expression the walk enters is judged as one; a name and an element
    // are judged here, by the type they are declared with.
    private void Target(LValue target, Takes takes)
    {
        switch (target)
        {
            case MemberAccessLValue member:
                positions[member.MemberAccess] = takes;
                Judge(member.MemberAccess, () => Authored(member.MemberAccess), binding.TypeOf(member.MemberAccess), binding.ArrayOf(member.MemberAccess), takes, written: true);
                break;
            case IdentifierLValue or IndexLValue:
                Judge(target, () => ExpressionSourceText.Write(target, function: null), TargetType(target), target is IdentifierLValue ? binding.ArrayOf(target) : null, takes, written: true);
                break;
        }
    }

    // The type an assignment's or a mutation's target is declared with, as the bind gives it.
    private ResolvedType? TargetType(LValue target) => target switch
    {
        IdentifierLValue name => binding.TypeOfName(name),
        MemberAccessLValue member => binding.TypeOf(member.MemberAccess),
        IndexLValue element => binding.TypeOf(element.Read()),
        _ => null,
    };

    // A statement is a call, an assignment or a mutation, whatever its type; a wrapper of an argument is judged as the
    // value it holds.
    private void Judge(ExpressionSyntax value, Takes takes)
    {
        if (takes is Statement)
        {
            if (value is not (FunctionCall or QualifiedCallSyntax or AssignmentSyntax or PostfixMutationSyntax))
            {
                Report(value, DiagnosticCodes.ValueStatement, $"'{Authored(value)}' is a value, not a statement: a statement is a call, an assignment, '++' or '--'. Store the value or remove it.");
            }
        }
        else if (value is not (NamedArgumentSyntax or RefArgumentSyntax))
        {
            Judge(value, () => Authored(value), binding.TypeOf(value), binding.ArrayOf(value), takes, written: false);
        }
    }

    // The one judgement: what the value is, by the type rule, against what its position takes. The value's text is
    // written only for a report: most values have none.
    private void Judge(Syntax at, Func<string> authored, ResolvedType? type, Syntax? array, Takes takes, bool written)
    {
        if (array is not null)
        {
            if (takes is not (Named or Referenced or SinkValue) && !(takes is Passed passed && PassedToArrayParameter(passed)))
            {
                ReportArray(at, authored(), array, written);
            }

            return;
        }

        if (takes is SinkValue)
        {
            return;
        }

        if (takes is Referenced reference)
        {
            takes = reference.Storage;
        }

        var parameter = Unconstrained(type);
        switch (takes)
        {
            case Elements elements when at is not ArrayInitializerSyntax:
                {
                    var aggregate = elements.Array.WrittenType is { } element && binding.TypeOf(element).Symbol?.Declarations.Any(declaration => declaration.Node is StructSyntax or AggregateSyntax) == true;
                    Report(at, DiagnosticCodes.WholeArrayUse, $"Array '{elements.Array.Name}' takes an array initializer, not a single value; write '[ {(aggregate ? $"{elements.Array.Type} {{ ... }}" : "a, b")}, ... ]'.");
                    return;
                }

            // A value of another type stored into a target of a type parameter is a conversion; a struct initializer's
            // fields are each a store of their own.
            case Stored stored when at is not StructInitializerSyntax:
                if (!stored.Inferred && (Unconstrained(stored.Target) is not { } target || parameter != target) && (Unconstrained(stored.Target) ?? parameter) is { } unstored)
                {
                    ReportUnconstrained(at, authored(), unstored, null);
                }

                return;
            case Passed passed when parameter is not null:
                if (Refusal(passed.Call, passed.Argument, (ExpressionSyntax)at) is { } reason)
                {
                    ReportUnconstrained(at, authored(), parameter, reason.Length == 0 ? null : reason);
                }

                return;
        }

        if (parameter is not null)
        {
            if (takes is not (Written or TypeName))
            {
                ReportUnconstrained(at, authored(), parameter, null);
            }

            return;
        }

        if (KindOf(type) is not { } kind)
        {
            return;
        }

        var spelled = binding.Spell(type!);
        switch (takes)
        {
            case Scalar scalar when !(kind.IsOpaque && scalar.TakesOpaque) && (scalar.Operator is null || refusedOperators.Add(scalar.Operator)):
                Report(at, DiagnosticCodes.AggregateOperand, $"Cannot {scalar.Verb} '{scalar.Authored ?? authored()}', a value of type '{spelled}'{scalar.Role}: {kind.Value} is no number or bool. {kind.Advice ?? scalar.Advice}");
                break;
            case Selected { Selection: var selection } when SelectionOther(selection, type!) is { } other && refusedOperators.Add(selection):
                Report(selection, DiagnosticCodes.AggregateOperand,
                    $"Cannot select '{authored()}', a value of type '{spelled}', alongside a value of type '{binding.Spell(other)}' with '{(selection is ConditionalExpressionSyntax ? "?:" : "switch")}': "
                    + $"every value of a selection of '{spelled}' must have type '{spelled}'. Use values of one type, or assign each value in {(selection is ConditionalExpressionSyntax ? "an 'if'/'else'" : "a 'switch' statement")} instead.");
                break;
            case Subject { ByValue: false, ByType: true } when kind.HasFields:
                Report(at, DiagnosticCodes.AggregateOperand, $"Cannot switch on '{authored()}', a value of type '{spelled}', by type patterns: {kind.Value} has one type, and type patterns select the cases of a union. {UseFields}");
                break;
            case Subject { ByValue: true } when kind.HasFields:
                Report(at, DiagnosticCodes.AggregateOperand, $"Cannot switch on '{authored()}', a value of type '{spelled}': {kind.Value} is no number or bool. {UseFields}");
                break;
            case Subject { ByValue: true } when kind.IsParameter:
                Report(at, DiagnosticCodes.AggregateOperand, $"Cannot switch on '{authored()}', a value of type '{spelled}', by a case value: {kind.Value} is no number or bool, and is selected by type patterns, as in 'case Bat bat'. {kind.Advice}");
                break;
            case Subject { ByRange: true } when kind.IsOpaque:
                Report(at, DiagnosticCodes.AggregateOperand, $"Cannot switch on '{authored()}', a value of type '{spelled}', by a range of values: {kind.Value} has no order. Write each value as a case, or switch on its number with a cast, as in (u8){authored()}.");
                break;
            case Owner { Field: { } field } when kind.IsUnion:
                Report(at, DiagnosticCodes.AggregateOperand, $"Cannot read '{field}' of '{authored()}', a value of type '{spelled}': a union has no fields. {kind.Advice}");
                break;
        }
    }

    // A cast makes a number, an enum or a bool: one to a type parameter without a constraint or to a struct or a
    // union makes no value. A cast to an interface type is the interface rule's, as a value of one is.
    private void CastType(CastSyntax cast)
    {
        var type = cast.WrittenType is { } written ? binding.TypeOf(written) : null;
        if (Unconstrained(type) is { } parameter)
        {
            ReportUnconstrained(cast, Authored(cast), parameter, null);
        }
        else if (!BoundTypes.IsInterface(type?.Symbol) && KindOf(type) is { IsOpaque: false } kind
                 && (binding.TypeOf(cast.Expression) is var from && KindOf(from) is { IsOpaque: true } || !IsNoNumber(binding, from)))
        {
            Report(cast, DiagnosticCodes.AggregateOperand, $"Cannot cast '{Authored(cast.Expression)}' to '{binding.Spell(type!)}': a cast makes a number, an enum or a bool, and '{binding.Spell(type!)}' is {kind.Type}.");
        }
    }

    // A static class has no instances, so nothing is of its type (#3277), as Roslyn's CS0723 and CS0718: wherever a type
    // is written (a declaration, a type argument, a union's case, a pattern, a cast, sizeof), a static class is an error
    // at its name; but not as the type an alias names, which is another name of it, nor as the path before a name, as in
    // the type argument 'Rules.K'.
    private void Storage(TypeSyntax written)
    {
        if (written.Qualifier is { } path)
        {
            named.Add(path);
        }

        if (!named.Contains(written) && binding.TypeOf(written) is { Symbol: { } symbol } type && symbol.Declarations.Any(declaration => declaration.Node is AggregateSyntax { IsStatic: true }))
        {
            Report(written, DiagnosticCodes.StaticClassStorage, $"Nothing can be of type '{binding.Spell(type)}': it is a static class, which has no instances. Use its members through its name, as in '{binding.Spell(type)}.Member'.");
        }
    }

    // Why a call does not take an argument of a type parameter without a constraint, "" when it gives no reason of its
    // own, or null when it takes it: where its parameter takes it in every function or interface member the call names
    // on its targets (NameBinding.FunctionOf), as a parameter of the value's type parameter, or of a type parameter of
    // the callee with no constraint that the call infers as it there.
    private string? Refusal(Syntax call, ExpressionSyntax argument, ExpressionSyntax value)
    {
        var functions = binding.FunctionOf(call);

        // A function whose parameter list declares a name twice takes no call's values, an error the bind reports at the
        // list alone (NameBinding.Misdeclared).
        if (functions.Any(binding.Misdeclared.Contains))
        {
            return null;
        }

        if (functions.Count == 0)
        {
            return "the call names no one function here, so the bind cannot tell which type it is passed as";
        }

        var taken = functions.Select(callee => PassedAs(call, callee, argument, value)).ToList();
        return taken.All(type => type == true) ? null
            : taken.Any(type => type is null) ? "no parameter of the function it names takes it here"
            : "";
    }

    // Whether a function or an interface's member the call names takes the argument, whose value is given, as of its type
    // parameter; null where none of its parameters takes it (NameBinding.ParameterOf).
    private bool? PassedAs(Syntax call, Syntax callee, ExpressionSyntax argument, ExpressionSyntax value)
    {
        if (binding.ParameterOf(call, callee, argument)?.WrittenType is not { } written)
        {
            return null;
        }

        var type = binding.TypeOf(written).Symbol;
        var index = type is null ? -1 : binding.TypeParametersOf(callee).ToList().IndexOf(type);
        return index >= 0 && Unconstrained(type) is not null && binding.TypeArgumentsOf(call, callee) is { } vector && index < vector.Count
               && ReferenceEquals(vector[index].Symbol, Unconstrained(binding.TypeOf(value)));
    }

    // The value as its author wrote it: a local the parser stores a part of a compound assignment's target in
    // (CompoundAssignmentSyntax) is the value it holds.
    private string Authored(ExpressionSyntax value) =>
        binding.SymbolOf(value)?.Declarations.FirstOrDefault()?.Node is DeclarationSyntax { CompilerStorage: not null, Initialization: { HasValue: true } stored }
            ? ExpressionSourceText.Write(stored.Value)
            : ExpressionSourceText.Write(value);

    // The type parameter without a constraint a type is, or null.
    // The first type among a selection's values that differs from type; null when every typed value matches.
    private ResolvedType? SelectionOther(ExpressionSyntax selection, ResolvedType type) =>
        SelectionValues(selection).Select(binding.TypeOf).FirstOrDefault(other => other is not null && !Equals(other, type)
            // A number and a value of another enum convert to the opaque enum the selection gives.
            && !(KindOf(type) is { IsOpaque: true } && KindOf(other) is null));

    private static IEnumerable<ExpressionSyntax> SelectionValues(ExpressionSyntax selection) => selection switch
    {
        ConditionalExpressionSyntax conditional => [conditional.WhenTrue, conditional.WhenFalse],
        SwitchExpressionSyntax switchExpression =>
        [
            .. switchExpression.Arms.Select(arm => arm.Value),
            .. switchExpression.DefaultValue.HasValue ? [switchExpression.DefaultValue.Value] : Array.Empty<ExpressionSyntax>(),
            .. switchExpression.RepeatedDefaults.Select(repeated => repeated.Value),
        ],
        _ => [],
    };

    private NameSymbol? Unconstrained(ResolvedType? type) => Unconstrained(type?.Symbol);

    private NameSymbol? Unconstrained(NameSymbol? symbol) =>
        symbol is not null && binding.TypeParameterOf(symbol) is { IsConst: false, Constraints.Count: 0 } ? symbol : null;

    // What the declarations of a type's symbol make its values: a struct's have fields to use; a union's and
    // a constrained type parameter's are reached through a case or a member, and an opaque enum's is only compared and
    // cast. Null for any other type: a number, a bool, a plain enum, an interface, a type parameter without a constraint
    // or a type the language does not declare.
    private Kind? KindOf(ResolvedType? type)
    {
        if (type?.Symbol is not { } symbol)
        {
            return null;
        }

        if (binding.TypeParameterOf(symbol) is { } parameter)
        {
            return parameter.Constraints.Count > 0
                ? new Kind("a type parameter", "a value of a type parameter", "Call one of its members instead.") { IsParameter = true }
                : null;
        }

        // A type's name has one declaration: a second one is an error of its own (DuplicateTypeNameValidator).
        return symbol.Declarations.Select(declaration => declaration.Node).FirstOrDefault() switch
        {
            StructSyntax or AggregateSyntax { IsStatic: false } => new Kind("a struct", "a struct", null),
            UnionSyntax => new Kind("a union", "a union", "Select one of its cases with a type pattern and use that case instead.") { IsUnion = true },
            EnumSyntax { IsOpaque: true } => new Kind("an opaque enum", "an opaque enum", "Compare it with == or !=, or cast it, as in (u8)value, to use its number.") { IsOpaque = true },
            _ => null,
        };
    }

    // An array argument is permitted where the callee's parameter declares an array (so length/element mismatches
    // report CallArgumentMismatch instead of WholeArrayUse), or where the callee is unresolved in a partial single-file
    // bind (e.g. a cross-file SDK call validated before composition); passing an array to a known non-array parameter
    // stays RS1138.
    private bool PassedToArrayParameter(Passed passed)
    {
        var functions = binding.FunctionOf(passed.Call);
        if (functions.Count != 0)
        {
            return functions.All(callee => binding.ParameterOf(passed.Call, callee, passed.Argument)?.ArrayLength.HasValue == true);
        }

        return binding.FailureOf(passed.Call, binding.Target) is not { } failure
               || failure.Candidates.Any(candidate => binding.ParameterOf(passed.Call, candidate, passed.Argument)?.ArrayLength.HasValue == true);
    }

    private void ReportArray(Syntax at, string name, Syntax declaration, bool written)
    {
        if (declaration is not DeclarationSyntax { IsConstArray: true } constant)
        {
            Report(at, DiagnosticCodes.WholeArrayUse, $"Array '{name}' can only be read or written one element at a time, as in '{name}[index]'.");
        }
        else if (written)
        {
            var owner = binding.SymbolOf(at) is StaticValueSymbol symbol ? symbol.Entry.Owner : null;
            Report(at, DiagnosticCodes.ConstArrayWrite, ConstArrayLowerer.WriteMessage(name, constant.Type, constant.Name, owner));
        }
        else
        {
            Report(at, DiagnosticCodes.WholeArrayUse, $"Const array '{name}' can only be read one element at a time, as in '{name}[index]'.");
        }
    }

    private void ReportUnconstrained(Syntax at, string value, NameSymbol parameter, string? reason)
    {
        var name = binding.TypeParameterOf(parameter)!.Name;
        Report(at, DiagnosticCodes.GenericTypeUse,
            $"'{value}' is a value of type parameter '{name}', which has no constraint: such a value is only stored, passed and passed by reference"
            + (reason is null ? "" : $", and {reason}")
            + $"; constrain '{name}' with an interface ('where {name} : I').");
    }

    // One error at each place as written, though the parser reads the target of a desugared compound
    // assignment (`cells[s] *= 2`) again, so the bind's errors, which an editor shows as they are, hold it once.
    private void Report(Syntax at, string code, string message)
    {
        if (reported.Add(at.Span))
        {
            errors.Add(Diagnostics.At(at.Span, code, message));
        }
    }

    /// <summary>What a type is, what a value of it is, and what to write instead of the value when its fields are not it; with fields when that is null.</summary>
    private sealed record Kind(string Type, string Value, string? Advice)
    {
        public bool HasFields => Advice is null;

        public bool IsUnion { get; init; }

        public bool IsParameter { get; init; }

        public bool IsOpaque { get; init; }
    }
}
