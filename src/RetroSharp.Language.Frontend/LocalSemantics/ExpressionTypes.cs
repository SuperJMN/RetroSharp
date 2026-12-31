using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The one rule that gives an expression its type, read in a scope the caller fills (a union case's designation through
/// <see cref="TypeScope.CreateCase"/>): the type arguments generic specialization infers, the type a
/// <c>let</c> takes (<see cref="LetTypeInference"/>), the type the bool and enum checks read
/// (<see cref="BoolConversionValidator"/>) and the type of a value a lowering captures. A name enters the scope with
/// <see cref="TypeScope.Declare"/>, or <see cref="DeclareConstant"/> for a constant, so every reader gives it one type.
/// The program's type aliases must already be resolved, or resolve through the resolution it is given: on the tree as
/// written, the names an expression reads are the bind's symbols (<see cref="BoundTypes"/>).
/// </summary>
internal sealed class ExpressionTypes
{
    private static readonly HashSet<string> ComparisonOperators =
    [
        "==", "!=", "<", "<=", ">", ">=", "&&", "||",
    ];

    private const string MixedWordsText = "an expression that mixes i16 and u16 word values";

    /// <summary>The type of a string: a compile-time constant with no storage (#2978).</summary>
    public const string StringType = ConstantValue.StringType;

    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> structs;
    private readonly Func<string, string?> enumMemberType;
    private readonly IReadOnlyDictionary<string, List<FunctionSyntax>> functions;
    private readonly IReadOnlySet<string> aggregates;
    private readonly IReadOnlySet<string> unions;
    private readonly TypeKinds kinds;
    private readonly Func<string, string> resolve;
    private readonly ProgramSyntax program;

    public ExpressionTypes(ProgramSyntax program, NameBinding? binding, bool rejectsUnstorable = true)
        : this(program, type => type, binding is null ? ByteEnums(program.Enums) : EnumMembers(binding, rejectsUnstorable))
    {
    }

    internal static Func<string, string?> ByteEnums(IEnumerable<EnumSyntax> enums)
    {
        var names = enums.Select(syntax => syntax.Name).ToHashSet(StringComparer.Ordinal);
        return type => names.Contains(type) ? type : null;
    }

    private static Func<string, string?> EnumMembers(NameBinding binding, bool rejectsUnstorable)
    {
        if (rejectsUnstorable)
        {
            binding.WideEnums();
        }

        return binding.EnumMemberTypeOf;
    }

    /// <summary>
    /// The rule over a program whose type names <paramref name="resolve"/> resolves, with <paramref name="enumMemberType"/>
    /// giving each enum's member type (its storage type when wide, else the enum itself; null for any other type).
    /// </summary>
    internal ExpressionTypes(ProgramSyntax program, Func<string, string> resolve, Func<string, string?> enumMemberType)
    {
        this.resolve = resolve;
        this.program = program;
        structs = program.Structs.Select(syntax => (syntax.Name, Fields: (IEnumerable<StructFieldSyntax>)syntax.Fields))
            .Concat(program.Aggregates.Select(syntax => (syntax.Name, Fields: (IEnumerable<StructFieldSyntax>)syntax.Fields)))
            .GroupBy(syntax => syntax.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => FieldTypes(group.First().Fields), StringComparer.Ordinal);
        // A member of an enum stored in a byte is a value of that enum; one of a wider enum, of its storage type and
        // that enum (TypeResult.Enum).
        this.enumMemberType = enumMemberType;
        functions = program.Functions
            .GroupBy(function => function.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        unions = program.Unions.Select(union => union.Name).ToHashSet(StringComparer.Ordinal);
        aggregates = structs.Keys.Concat(unions).ToHashSet(StringComparer.Ordinal);
        kinds = new TypeKinds(aggregates.Contains, program.Enums.Where(syntax => syntax.IsOpaque).Select(syntax => syntax.Name).ToHashSet(StringComparer.Ordinal).Contains);
    }

    private IReadOnlyDictionary<string, string> FieldTypes(IEnumerable<StructFieldSyntax> fields) => fields
        .GroupBy(field => field.Name, StringComparer.Ordinal)
        .ToDictionary(field => field.Key, field => resolve(field.First().Type), StringComparer.Ordinal);

    /// <summary>
    /// The scope of the program's globals: each constant's type, each top-level declaration (a top-level <c>let</c> keeps
    /// <see cref="DeclarationSyntax.InferredTypeName"/>, which is no type) and each static field. Every constant value,
    /// enum member, const-array element, <c>sizeof</c>, <c>offsetof</c> and declared-constant check comes from
    /// <paramref name="bound"/>: the bind's names (<see cref="NameBinding.Names"/>) while the program is unfolded,
    /// none after, when none is left.
    /// </summary>
    public TypeScope ProgramScope(ConstantNames bound)
    {
        var globals = new TypeScope(this, bound);
        foreach (var constant in program.Constants)
        {
            globals.DeclareConstant(constant.Name, () => ConstantType(constant, globals));
        }

        // A static field is a variable of the whole program wherever its storage sits: once placed, among Main's own
        // variables, which every function names (StaticFieldStorage).
        foreach (var declaration in program.TopLevelDeclarations.Concat(StaticFieldStorage.Placed(program)))
        {
            globals.Declare(declaration.Name, declaration.Type);
        }

        return globals;
    }

    /// <summary>The fields of a struct the program declares, by name, with their types; null for any other type.</summary>
    public IReadOnlyDictionary<string, string>? FieldsOf(string type) => structs.GetValueOrDefault(type);

    // What the types a program declares make a selection of their values: an aggregate's, or an opaque enum's.
    private sealed record TypeKinds(Func<string, bool> IsAggregate, Func<string, bool> IsOpaque);

    /// <summary>Whether the type is an opaque enum the program declares (<see cref="EnumSyntax.IsOpaque"/>).</summary>
    public bool IsOpaque(string? type) => type is not null && kinds.IsOpaque(type);

    /// <summary>Whether the type is an enum the program declares.</summary>
    public bool IsEnum(string? type) => type is not null && enumMemberType(type) is not null;

    /// <summary>Whether the type is a struct or union the program declares.</summary>
    public bool IsAggregate(string? type) => type is not null && aggregates.Contains(type);

    /// <summary>Whether the type is a union the program declares.</summary>
    public bool IsUnion(string? type) => type is not null && unions.Contains(type);

    /// <summary>A value of a type as a declaration names it (<see cref="TypeResult.Declared"/>), with aliases resolved.</summary>
    public TypeResult DeclaredValue(string type)
    {
        var resolved = resolve(type);
        return TypeResult.Declared(resolved, enumMemberType(resolved));
    }

    /// <summary>
    /// Declares a constant's type in <paramref name="scope"/> (<see cref="ConstantType(ConstDeclarationSyntax, NameTypes)"/>),
    /// over the names declared before it. Its value is the bind's.
    /// </summary>
    public void DeclareConstant(TypeScope scope, ConstDeclarationSyntax constant) =>
        scope.DeclareConstant(constant.Name, ConstantType(constant, scope));

    /// <summary>
    /// The type and the value of a constant, read in <paramref name="scope"/>: of its annotated type, or else of the type
    /// its value gives, so an integer constant reads as the literal it folds to; its value stored at that type
    /// (<see cref="ConstantEvaluator.Store"/>), a bool when its type is one, as for <c>const B = 3 &gt; 2;</c> or
    /// <c>const bool B = 1;</c>, and null when it has none.
    /// </summary>
    public (TypeResult Type, ConstantValue? Value) Declared(ConstDeclarationSyntax constant, NameTypes scope)
    {
        var value = ConstantEvaluator.TryStore(constant.Value, constant.TypeAnnotation.HasValue ? DeclaredValue(resolve(constant.TypeAnnotation.Value)).Type : null, scope);
        var type = ConstantType(constant, scope, () => value?.Integer);
        return (type, value is not null && type.Type == ConstantValue.BoolType ? value with { Type = ConstantValue.BoolType } : value);
    }

    // The type of a constant: its annotated type, or else the type its value gives, so an integer constant reads as the
    // literal it folds to, or else that of the value it folds to.
    private TypeResult ConstantType(ConstDeclarationSyntax constant, NameTypes scope) =>
        ConstantType(constant, scope, () => ConstantEvaluator.ValueOf(constant.Value, scope)?.Integer);

    private TypeResult ConstantType(ConstDeclarationSyntax constant, NameTypes scope, Func<int?> value) =>
        constant.TypeAnnotation.HasValue
            ? Written(resolve(constant.TypeAnnotation.Value), scope.Bound(constant.WrittenType))
            : Of(constant.Value, scope) is { Error: null } valueType
                ? valueType
                : value() is { } folded ? TypeResult.Constant(folded, folded) : TypeResult.Success("u8");

    /// <summary>
    /// The type of an expression, or why it has none. A constant has the type of its value, which the one evaluator gives
    /// over the scope's leaves (<see cref="ConstantEvaluator"/>): an untyped integer, such as <c>countof(T) * 100</c>,
    /// takes the smallest type that holds it, and one that fits no integer type has none. A typed one, an enum's, a bool
    /// and an expression the rule rejects keep the type the rule gives them, which the evaluator computes a typed
    /// constant by.
    /// </summary>
    public TypeResult Of(ExpressionSyntax expression, NameTypes scope)
    {
        var type = OfOperands(expression, scope);
        return type is not { Error: null, Type: not ConstantValue.BoolType } || IsEnum(type.DeclaredType) ? type
            : ConstantEvaluator.ValueOf(expression, scope) is { Type: null, Integer: { } value, Wraps: ConstantWrap.None } ? TypeResult.Constant(value, value)
            : ConstantEvaluator.Overflow(expression, scope) is { } overflow ? TypeResult.Constant(overflow, overflow)
            : type;
    }

    // The type of an expression from its operands' and its leaves' types.
    private TypeResult OfOperands(ExpressionSyntax expression, NameTypes scope)
    {
        // A literal true or false that folding left as a constant.
        if (expression is ConstantSyntax { Value: bool or "true" or "false" })
        {
            return TypeResult.Success("bool");
        }

        switch (expression)
        {
            case IdentifierSyntax { Identifier: "true" or "false" }:
                return TypeResult.Success("bool");
            case IdentifierSyntax identifier:
                return scope.TypeOf(identifier) ?? TypeResult.Failure($"unknown symbol '{identifier.Identifier}'");
            case MemberAccessSyntax memberAccess:
                return MemberType(memberAccess, scope);
            case IndexExpressionSyntax indexExpression:
                return scope.TypeOf(indexExpression)
                       ?? Storage(indexExpression.Base, scope)
                       ?? TypeResult.Failure($"unknown indexed symbol '{indexExpression.BaseIdentifier}'");
            case CastSyntax cast:
                return resolve(cast.Type) is var castType && (LetTypeInference.IsScalarType(castType) || IsEnum(castType))
                    ? Written(castType, scope.Bound(cast.WrittenType))
                    : TypeResult.Failure($"non-scalar cast type '{cast.Type}'");
            case FunctionCall call:
                return scope.TypeOf(call) ?? ReturnType(call, call.Name, scope);
            // A dot call is typed by the functions the scope names it, the bind's, never by its name alone.
            case QualifiedCallSyntax call when scope.TypeOf(call) is { } typed:
                return typed;
            case QualifiedCallSyntax call when scope.FunctionsOf(call) is { Count: > 0 }:
                return ReturnType(call, call.Method, scope);
            case NamedArgumentSyntax namedArgument:
                return Of(namedArgument.Expression, scope);
            case RefArgumentSyntax refArgument:
                return Of(refArgument.Target, scope);
            case SizeOfSyntax or OffsetOfSyntax or CountOfSyntax:
                return TypeResult.Success("u8");
            // An initializer that names its type builds a value of it; one that does not takes the declared type.
            case StructInitializerSyntax { Type: { } built } initializer:
                return Written(resolve(built), scope.Bound(initializer.WrittenType));
            // Interpolated text is text, which a text sink takes as a string (InterpolatedText).
            case InterpolatedStringSyntax:
                return TypeResult.Success(StringType);
            case AssignmentSyntax assignment:
                return OfLValue(assignment.Left, scope);
            case PostfixMutationSyntax postfix:
                return OfLValue(postfix.Target, scope);
            case TransientCaptureExpressionSyntax capture:
                return Of(capture.Expression, scope);
            case BoundArgumentsExpressionSyntax bound:
                return Of(bound.Expression, WithBindings(scope, bound.Bindings));
            default:
                return OperatorType(expression, operand => Of(operand, scope), operand => ConstantEvaluator.KnownInteger(operand, scope),
                           arm => Of(arm.Value, scope.CreateCase(arm.Patterns)), kinds)
                       ?? TypeResult.Failure($"unsupported expression '{expression.GetType().Name}'");
        }
    }

    /// <summary>The type an assignment target is declared with, or why it has none.</summary>
    public TypeResult OfLValue(LValue lValue, NameTypes scope) => lValue switch
    {
        IdentifierLValue identifier when scope.StorageTypeOf(identifier) is { } type => type,
        IndexLValue index when (scope.StorageTypeOf(index) ?? Storage(index.Base, scope)) is { } type => type,
        MemberAccessLValue member => MemberType(member.MemberAccess, scope),
        _ => TypeResult.Failure("an lvalue without a known scalar type"),
    };

    /// <summary>
    /// The type a variable, field or element that an expression names is declared with; null for any other
    /// expression or an unknown name.
    /// </summary>
    public string? StorageOf(ExpressionSyntax expression, NameTypes scope) => Storage(expression, scope)?.Type;

    // A member the scope names, as a field of a value the bind types, is declared as the scope says, and else as the
    // struct of its target's name declares it.
    private TypeResult? Storage(ExpressionSyntax expression, NameTypes scope) => expression switch
    {
        IdentifierSyntax identifier => scope.StorageTypeOf(identifier),
        IndexExpressionSyntax element => Storage(element.Base, scope),
        MemberAccessSyntax member when scope.StorageTypeOf(member) is { } named => named,
        MemberAccessSyntax member when scope.TypeOf(member) is not null => null,
        MemberAccessSyntax member => StorageOf(member.Target, scope) is { } target
                                     && structs.TryGetValue(target, out var fields)
                                     && fields.TryGetValue(member.Member, out var type)
            ? DeclaredValue(type)
            : null,
        _ => null,
    };

    private TypeResult MemberType(MemberAccessSyntax memberAccess, NameTypes scope)
    {
        // A member the scope names itself, such as a static field through its type or an enum member the bind names.
        if (scope.TypeOf(memberAccess) is { } named)
        {
            return named;
        }

        // A scope that types names by their names reads the lowered program, which writes no value by an enum's name (the
        // bind names such a value apart, NameBinder.NameApart): there, 'E.M' is the enum's member.
        if (memberAccess.Target is IdentifierSyntax enumIdentifier && enumMemberType(enumIdentifier.Identifier) is not null)
        {
            return DeclaredValue(enumIdentifier.Identifier);
        }

        var target = Of(memberAccess.Target, scope);
        if (target.Error is not null)
        {
            return target;
        }

        return structs.TryGetValue(target.Type!, out var fields) && fields.TryGetValue(memberAccess.Member, out var fieldType)
            ? DeclaredValue(fieldType)
            : TypeResult.Failure($"member '{memberAccess.Member}' without a known scalar field type");
    }

    // A call's value has the return type its declarations declare when every one it may name declares the same type, and
    // not void: those the scope says it names, a function or an interface's member, or else the functions of its name.
    // Those are the variants of one declaration, declared in one scope, where one text names one type: the first one's
    // type as written is theirs.
    private TypeResult ReturnType(Syntax call, string name, NameTypes scope)
    {
        if ((scope.FunctionsOf(call) ?? functions.GetValueOrDefault(name)) is not { Count: > 0 } candidates)
        {
            // A let can still take the return type on which the other targets agree. The missing
            // implementation is an error only if this target emits the call.
            if (call is FunctionCall { MissingVariant: { } missing })
            {
                return missing.ResultType is not (null or "void")
                    ? DeclaredValue(missing.ResultType)
                    : TypeResult.Failure($"function '{missing.Name}' without one known return type");
            }

            return TypeResult.Failure($"unknown function '{name}'");
        }

        var returnTypes = candidates.Select(candidate => resolve(candidate.Type)).Distinct(StringComparer.Ordinal).ToList();
        return returnTypes.Count == 1 && returnTypes[0] != "void"
            ? Written(returnTypes[0], scope.Bound(candidates[0].WrittenType))
            : TypeResult.Failure($"function '{name}' without one known return type");
    }

    // A type as written: as the scope's bind resolves it, when it reads one, and else by its name.
    private TypeResult Written(string type, ResolvedType? bound) => bound is null ? DeclaredValue(type) : TypeResult.Of(bound);

    // The scope of a bound-arguments expression, which declares the locals its bindings introduce before its value reads them.
    private NameTypes WithBindings(NameTypes scope, IReadOnlyList<StatementSyntax> bindings)
    {
        var locals = bindings.OfType<DeclarationSyntax>().ToDictionary(
            declaration => declaration.Name,
            declaration => DeclaredValue(resolve(declaration.Type)),
            StringComparer.Ordinal);
        return locals.Count == 0 ? scope : new BindingTypes(scope, locals);
    }

    private sealed class BindingTypes(NameTypes outer, IReadOnlyDictionary<string, TypeResult> locals) : NameTypes
    {
        public override TypeResult? TypeOf(Syntax name) =>
            name is IdentifierSyntax identifier && locals.TryGetValue(identifier.Identifier, out var type)
                ? type
                : outer.TypeOf(name);

        public override TypeResult? StorageTypeOf(Syntax name) =>
            name is IdentifierSyntax identifier && locals.TryGetValue(identifier.Identifier, out var type)
                ? type
                : outer.StorageTypeOf(name);

        public override ConstantValue? ConstantOf(Syntax name) =>
            name is IdentifierSyntax identifier && locals.ContainsKey(identifier.Identifier)
                ? null
                : outer.ConstantOf(name);

        public override IReadOnlyList<IMethodSignature>? FunctionsOf(Syntax call) => outer.FunctionsOf(call);

        public override NameTypes CreateCase(IEnumerable<SwitchCasePatternSyntax> patterns) => outer.CreateCase(patterns);

        public override ResolvedType? Bound(TypeSyntax? written) => outer.Bound(written);
    }

    /// <summary>
    /// The type the rule gives an operator over constant operands whose values <paramref name="operand"/> gives, as the
    /// constant evaluator reads it of an operation over constants, each typed by its value and read as a mask as the
    /// rule reads one; null for any other expression.
    /// </summary>
    internal static TypeResult? OperationType(ExpressionSyntax operation, Func<ExpressionSyntax, ConstantValue> operand) =>
        OperatorType(
            operation,
            each => operand(each).OperandType,
            each => operand(each) is { Wraps: ConstantWrap.None, Integer: { } value } ? value : null,
            _ => TypeResult.Failure("a switch arm"),
            new TypeKinds(_ => false, _ => false));

    /// <summary>
    /// The type of a string or a suffixed literal, or of an operator or a selection (a <c>?:</c> or a <c>switch</c>
    /// expression) over operands whose types <paramref name="operandType"/> gives, a mask reading its constant operand's
    /// value through <paramref name="readConstant"/>; null for any other expression. An unsuffixed literal is a constant,
    /// which <see cref="Of"/> types by its value. A value of a type <paramref name="kinds"/> calls an aggregate is no operand of
    /// arithmetic, and a selection keeps it only when every value has that one type.
    /// </summary>
    private static TypeResult? OperatorType(
        ExpressionSyntax expression,
        Func<ExpressionSyntax, TypeResult> operandType,
        Func<ExpressionSyntax, int?> readConstant,
        Func<SwitchExpressionArmSyntax, TypeResult> armType,
        TypeKinds kinds)
    {
        switch (expression)
        {
            case ConstantSyntax { StringValue: not null }:
                return TypeResult.Success(StringType);
            case ConstantSyntax constant:
                {
                    var text = Convert.ToString(constant.Value);
                    return IntegerLiteral.TryGetSuffixType(text, out var suffixType)
                        ? TypeResult.Success(suffixType)
                        : TypeResult.Success("u8");
                }
            case UnaryExpressionSyntax unary:
                {
                    if (unary.OperatorSymbol == "!")
                    {
                        return TypeResult.Success("bool");
                    }

                    var operand = NumericResult(operandType(unary.Operand));
                    if (operand.Type is { } type && kinds.IsAggregate(type))
                    {
                        return AggregateOperand(type);
                    }

                    return unary.OperatorSymbol switch
                    {
                        "+" => operand,
                        // A selection's values, negated, or complemented as -1 - x, as a constant is.
                        "-" when operand is { Min: { } min, Max: { } max } => TypeResult.Constant(-max, -min),
                        "~" when operand is { Min: { } min, Max: { } max } => TypeResult.Constant(-1 - max, -1 - min),
                        _ => operand,
                    };
                }
            case BinaryExpressionSyntax binary:
                return BinaryType(binary, operandType, readConstant, kinds);
            case ConditionalExpressionSyntax conditional:
                return CombineTypes(
                    [operandType(conditional.WhenTrue), operandType(conditional.WhenFalse)],
                    keepsType: true,
                    selection: true,
                    kinds);
            case SwitchExpressionSyntax switchExpression:
                {
                    var values = switchExpression.Arms.Select(arm => armType(arm)).ToList();
                    if (switchExpression.DefaultValue.HasValue)
                    {
                        values.Add(operandType(switchExpression.DefaultValue.Value));
                    }

                    return CombineTypes(values, keepsType: true, selection: true, kinds);
                }
            default:
                return null;
        }
    }

    private static TypeResult BinaryType(BinaryExpressionSyntax binary, Func<ExpressionSyntax, TypeResult> operandType, Func<ExpressionSyntax, int?> constant, TypeKinds kinds)
    {
        if (ComparisonOperators.Contains(binary.Operator.Symbol))
        {
            return TypeResult.Success("bool");
        }

        var left = operandType(binary.Left);
        var right = operandType(binary.Right);

        if (new[] { left, right }.FirstOrDefault(operand => operand.Type is { } type && kinds.IsAggregate(type)) is { Type: { } aggregate })
        {
            return AggregateOperand(aggregate);
        }

        // A shift takes its left operand's type, and a shifted constant the word type it gives arithmetic, so
        // `512 >> s` is an i16 as `512 - s` is, while a negative byte constant stays an i16.
        if (binary.Operator.Symbol is "<<" or ">>")
        {
            if (left.Error is not null)
            {
                return left;
            }

            var type = left is { Min: { } min, Max: { } max }
                ? ConstantWordType(min, max) ?? left.Type!
                : left.Type!;
            return NumericResult(left with { Type = type, Min = null, Max = null });
        }

        // `&`, `|` and `^` on two bools are a bool, as in C#, and on two values of one enum a value of that enum.
        var combined = CombineTypes(
            [left, right],
            keepsType: binary.Operator.Symbol is "&" or "|" or "^",
            selection: false,
            kinds);
        return combined.Type == "i8" && IsByteMask(binary, operand => (ReferenceEquals(operand, binary.Left) ? left : right).Type == ConstantValue.BoolType ? null : constant(operand))
            ? TypeResult.Success("u8")
            : combined;
    }

    // Whether the operation masks with a byte constant, which leaves a value that is never negative, whatever the
    // signedness of its operand; constant reads a constant operand, and a bool is none.
    private static bool IsByteMask(BinaryExpressionSyntax binary, Func<ExpressionSyntax, int?> constant) =>
        MaskRange(binary, constant, _ => null) is { Max: <= 0xFF };

    /// <summary>
    /// The values a mask by a constant <c>K &gt;= 0</c> gives, either operand order: 0 to K, or 0 to the other operand's
    /// maximum when that operand is never negative (<paramref name="range"/>, null when unknown) and its maximum is
    /// lower; one that may be negative keeps its sign bits under the mask, so <c>-1 &amp; 0xF0</c> is 240. Null for any
    /// other operation.
    /// </summary>
    internal static (long Min, long Max)? MaskRange(
        BinaryExpressionSyntax binary,
        Func<ExpressionSyntax, int?> constant,
        Func<ExpressionSyntax, (long Min, long Max)?> range)
    {
        if (binary.Operator.Symbol != "&")
        {
            return null;
        }

        var (mask, operand) = constant(binary.Right) is { } right ? (right, binary.Left) : (constant(binary.Left), binary.Right);
        return mask is not { } k || k < 0 ? null
            : range(operand) is { Min: >= 0 } known ? (0, Math.Min(k, known.Max))
            : (0, k);
    }

    private static TypeResult AggregateOperand(string type) => TypeResult.Failure($"arithmetic on a value of the aggregate '{type}'");

    // Arithmetic on a bool is a number, never a bool: `a << 1` is 2 when `a` is true.
    private static TypeResult NumericResult(TypeResult result) =>
        result.Type == "bool" ? TypeResult.Success("u8") : result;

    // Arithmetic combines its operands' types; a selection (a ternary or a switch) its values' types. With keepsType, values
    // that all have one type that is no number (bools, or one enum) keep it.
    private static TypeResult CombineTypes(IReadOnlyList<TypeResult> types, bool keepsType, bool selection, TypeKinds kinds)
    {
        var error = types.FirstOrDefault(type => type.Error is not null);
        if (error?.Error is not null)
        {
            return error;
        }

        // A selection over values of one aggregate type is that type; over an aggregate and another type, none.
        if (types.Any(type => kinds.IsAggregate(type.Type!)))
        {
            var distinct = types.Select(type => type.Type!).Distinct(StringComparer.Ordinal).ToList();
            return distinct.Count == 1 && types.All(type => type.Bound is null || Equals(type.Bound, types[0].Bound))
                ? types[0]
                : TypeResult.Failure($"a selection of {string.Join(" and ", distinct.Select(type => $"'{type}'"))}");
        }

        // A number and a value of another enum convert to the opaque enum a selection gives; two such enums, to none.
        if (selection && types.Where(type => kinds.IsOpaque(type.DeclaredType!)).ToList() is [var opaque, .. var others])
        {
            return others.FirstOrDefault(other => other.DeclaredType != opaque.DeclaredType) is { } other
                ? TypeResult.Failure($"a selection of '{opaque.DeclaredType}' and '{other.DeclaredType}'")
                : opaque;
        }

        // A selection of constants holds each of them, so it takes the smallest type that holds them all.
        if (selection && types.Count > 0 && types.All(type => type.Min is not null))
        {
            return TypeResult.Constant(types.Min(type => type.Min!.Value), types.Max(type => type.Max!.Value));
        }

        // A word type from a typed value decides; one that only constants give yields to it.
        var wordTypes = types
            .Where(type => !type.FromConstants)
            .Select(type => type.Type!)
            .Where(IsWordType)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (wordTypes.Count > 1)
        {
            return TypeResult.MixedWordValuesFailure();
        }

        if (wordTypes.Count == 1)
        {
            // With keepsType, values of one enum stored in a word keep it, as values of one stored in a byte keep their type below.
            return keepsType && types.All(type => type.Enum is not null && type.Enum == types[0].Enum)
                ? types[0]
                : TypeResult.Success(wordTypes[0]);
        }

        // With no typed word value, a constant that fits no byte makes arithmetic an i16, or a u16 when it
        // is above what an i16 holds, while a selection must hold each value as it stands.
        var constantWordTypes = types
            .Where(type => type.FromConstants)
            .Select(type => selection ? type.Type! : type.OperandType)
            .Where(IsWordType)
            .ToList();
        if (constantWordTypes.Count != 0)
        {
            return TypeResult.FromConstantsOf(constantWordTypes.Contains("u16") ? "u16" : "i16");
        }

        // No byte holds both an i8 value and an unsigned one above 127, so a selection of the two is an i16 that
        // holds each as it stands. Like a constant's word type, it yields to a typed word value it meets, as the
        // i8 in it would.
        if (selection && types.Any(type => type.Type == "i8") && types.Any(MayExceedSignedByte))
        {
            return TypeResult.FromConstantsOf("i16");
        }

        return keepsType && types.Count > 0 && types.All(type => !type.FromConstants && type.Type == types[0].Type)
            ? types[0]
            // Byte arithmetic or a selection is signed when an operand or an arm is.
            : TypeResult.Success(types.Any(type => type.Type == "i8") ? "i8" : "u8");
    }

    // Whether a byte value may be above 127: a constant above it, or any typed unsigned byte but a bool.
    private static bool MayExceedSignedByte(TypeResult type) =>
        type.Max is { } max ? max > sbyte.MaxValue : type.Type == "u8";

    private static bool IsWordType(string type) => type is "i16" or "u16";

    /// <summary>
    /// The word type a constant from <paramref name="min"/> to <paramref name="max"/> gives the arithmetic it is an
    /// operand of, whatever the other operand: none when a byte holds it, <c>u16</c> when only <c>u16</c> holds it,
    /// otherwise <c>i16</c>.
    /// </summary>
    internal static string? ConstantWordType(long min, long max) =>
        min >= sbyte.MinValue && max <= byte.MaxValue ? null : max > short.MaxValue ? "u16" : "i16";

    /// <summary>Whether a constant fits no integer type, so arithmetic with it has none either.</summary>
    internal static bool FitsNoIntegerType(long value) => value is < short.MinValue or > ushort.MaxValue;

    /// <summary>Names a constant that fits no integer type, for the message that rejects it.</summary>
    internal static string OutOfRangeConstantText(long value) =>
        $"the constant {value}, which fits no integer type (allowed -32768..65535)";

    /// <summary>
    /// The type an expression has, or why it has none. A word type that only constants, or a
    /// selection of an <c>i8</c> and an unsigned byte, give (<see cref="FromConstants"/>) yields to a typed word
    /// value it meets. A constant whose values are known,
    /// from <see cref="Min"/> to <see cref="Max"/>, takes the smallest type that holds them, while as an
    /// operand of arithmetic it is a byte when it fits one (<see cref="OperandType"/>). <see cref="Bound"/> is the type as
    /// the bind resolves it, a symbol and its arguments, where the rule took it from a type as written or a declaration
    /// in a scope that reads the bind's symbols (<see cref="BoundTypes"/>); its name is then <see cref="Type"/>.
    /// </summary>
    internal sealed record TypeResult(string? Type, string? Error, bool FromConstants = false, long? Min = null, long? Max = null, TypeFailure Kind = TypeFailure.None)
    {
        public ResolvedType? Bound { get; init; }

        /// <summary>
        /// The enum a value is when that enum is stored in a word (<see cref="NameBinding.WideEnums"/>): its
        /// <see cref="Type"/> is then that word, which the rule computes with, and the enum check reads this. A value of an
        /// enum stored in a byte has the enum as its type, which the rule computes with as a byte.
        /// </summary>
        public string? Enum { get; init; }

        public static TypeResult Success(string type) => new(type, null);

        /// <summary>
        /// A value of a type as a declaration names it: an enum stored in a word, <paramref name="stored"/> giving the
        /// type of its members (<see cref="NameBinding.EnumStorageOf"/>), is that word and that enum; any other type is itself.
        /// </summary>
        public static TypeResult Declared(string type, string? stored) =>
            stored is not null && stored != type ? Success(stored) with { Enum = type } : Success(type);

        /// <summary>The type a declaration of the value names: its enum when a word stores that enum, else its type.</summary>
        public string? DeclaredType => Enum ?? Type;

        /// <summary>The enum the value is, stored in a byte or in a word; null for a value of any other type.</summary>
        public string? EnumOf(Func<string, bool> isEnum) => Enum ?? (Type is { } type && isEnum(type) ? type : null);

        /// <summary>A value of the type as the bind resolves it.</summary>
        public static TypeResult Of(ResolvedType type) => Success(type.Name) with { Bound = type };
        public static TypeResult Failure(string error) => new(null, error, Kind: TypeFailure.CannotInfer);
        public static TypeResult MixedWordValuesFailure() => new(null, MixedWordsText, Kind: TypeFailure.MixedWordValues);
        public static TypeResult FromConstantsOf(string type) => new(type, null, FromConstants: true);

        public static TypeResult Constant(long min, long max)
        {
            if (FitsNoIntegerType(min) || FitsNoIntegerType(max))
            {
                return new(null, OutOfRangeConstantText(min < short.MinValue ? min : max), Kind: TypeFailure.ConstantOutOfRange);
            }

            if (min < 0 && max > short.MaxValue)
            {
                return MixedWordValuesFailure();
            }

            var type = min >= 0 ? max <= byte.MaxValue ? "u8" : "u16" : "i16";
            return new(type, null, FromConstants: true, min, max);
        }

        public string OperandType => Min is { } min && Max is { } max
            ? ConstantWordType(min, max) ?? "u8"
            : Type!;
    }

    /// <summary>
    /// The type of a failed inference, so a diagnostic is chosen by it and not by the failure's text. Arithmetic on a
    /// struct or union value, or a selection over one, has no type and no type of its own: the bind reports the
    /// value where it stands (<see cref="ValuePositions"/>).
    /// </summary>
    internal enum TypeFailure { None, CannotInfer, ConstantOutOfRange, MixedWordValues }
}

/// <summary>
/// What <see cref="ExpressionTypes"/> reads of the names an expression uses: by their names, in a scope the pipeline
/// fills (<see cref="TypeScope"/>), or by the bind's symbols, on the tree as written (<see cref="BoundTypes"/>).
/// </summary>
internal abstract class NameTypes : ConstantNames
{
    /// <summary>
    /// The type a leaf gives, when the scope names it: a name or a member access, or an element or a call where the
    /// scope types those itself; null otherwise.
    /// </summary>
    public abstract ExpressionTypes.TypeResult? TypeOf(Syntax name);

    /// <summary>The type the variable, field or array a name or a member access names is declared with; null otherwise.</summary>
    public abstract ExpressionTypes.TypeResult? StorageTypeOf(Syntax name);

    /// <summary>
    /// The declarations a call may name, functions or interface members, or null when the rule finds
    /// them by its name.
    /// </summary>
    public abstract IReadOnlyList<IMethodSignature>? FunctionsOf(Syntax call);

    /// <summary>The scope of a switch case or arm, where each designation of a union type pattern is a local of its case type.</summary>
    public abstract NameTypes CreateCase(IEnumerable<SwitchCasePatternSyntax> patterns);

    /// <summary>The range a scope narrowed <paramref name="name"/> to; null when none.</summary>
    public virtual (long Min, long Max)? RangeOf(string name) => null;

    /// <summary>
    /// The type a type as written in the code being typed is, as a scope that reads the bind's symbols resolves it
    /// (<see cref="BoundTypes"/>); null in a scope that types names by their names.
    /// </summary>
    public virtual ResolvedType? Bound(TypeSyntax? written) => null;
}

/// <summary>
/// The names an expression of <see cref="ExpressionTypes"/> reads, by scope: each variable with its declared type, and
/// each constant with the type its declaration gives it (global constants lazily, so declaration order does not matter
/// and one that reads itself has none). A member access and a call name nothing here: the rule types them by their
/// names. Every constant value (named constant, enum member, const-array element, <c>sizeof</c>, <c>offsetof</c>) and
/// declared-constant check comes from the <see cref="ConstantNames"/> the program's scope was given
/// (the bind's <see cref="NameBinding.Names"/> while unfolded, <see cref="ConstantNames.None"/> after the fold): the
/// scope keeps no constant value of its own (#4062). A scope may narrow a name to the range a check proves
/// (<see cref="Narrow"/>).
/// </summary>
internal sealed class TypeScope : NameTypes
{
    private readonly TypeScope? parent;
    private readonly ExpressionTypes types;
    private readonly ConstantNames bound;
    private readonly Dictionary<string, string> symbols = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Declaration<ExpressionTypes.TypeResult>> constants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (long Min, long Max)> narrowed = new(StringComparer.Ordinal);

    public TypeScope(TypeScope parent)
    {
        this.parent = parent;
        types = parent.types;
        bound = parent.bound;
    }

    /// <summary>
    /// The scope of a program's globals, delegating every constant value, enum member, const-array element, layout and
    /// declared-constant check to <paramref name="bound"/> (the bind's names).
    /// </summary>
    internal TypeScope(ExpressionTypes types, ConstantNames bound)
    {
        this.types = types;
        this.bound = bound;
    }

    public TypeScope CreateChild() => new(this);

    public override ConstantValue? ConstantOf(Syntax name) => bound.ConstantOf(name);

    public override bool IsConstant(Syntax name) => bound.IsConstant(name);

    public override ConstantValue? EnumMemberOf(MemberAccessSyntax member) => bound.EnumMemberOf(member);

    public override ConstantValue? ElementOf(IndexExpressionSyntax element, int index) => bound.ElementOf(element, index);

    public override int? SizeOf(SizeOfSyntax size) => bound.SizeOf(size);

    public override IReadOnlyDictionary<string, int>? FieldOffsetsOf(OffsetOfSyntax offset) => bound.FieldOffsetsOf(offset);

    public override int? CountOf(CountOfSyntax countOf) => bound.CountOf(countOf);

    /// <summary>
    /// Narrows a name to the values from <paramref name="min"/> to <paramref name="max"/> in this scope and its children,
    /// within what an outer scope proves of it; a declaration of the name in this scope ends it.
    /// </summary>
    public void Narrow(string name, long min, long max) =>
        narrowed[name] = RangeOf(name) is { } outer ? (Math.Max(min, outer.Min), Math.Min(max, outer.Max)) : (min, max);

    /// <summary>The range a scope narrowed the name to, from the innermost scope that declares or narrows it; null when none.</summary>
    public override (long Min, long Max)? RangeOf(string name) =>
        Owner(name, includeNarrowing: true) is { } owner
        && owner.narrowed.TryGetValue(name, out var range)
            ? range
            : null;

    public override TypeScope CreateCase(IEnumerable<SwitchCasePatternSyntax> patterns)
    {
        var child = CreateChild();
        foreach (var pattern in patterns.Where(pattern => pattern.TypePattern is { HasValue: true, Value.Designation.Length: > 0 }))
        {
            child.Declare(pattern.TypePattern.Value.Designation, pattern.TypePattern.Value.Type);
        }

        return child;
    }

    public void Declare(string name, string type)
    {
        symbols[name] = type;
        constants.Remove(name);
        narrowed.Remove(name);
    }

    internal void DeclareConstant(string name, ExpressionTypes.TypeResult type) =>
        DeclareConstant(name, () => type);

    /// <summary>Declares a constant whose type <paramref name="declare"/> gives when it is first read.</summary>
    internal void DeclareConstant(string name, Func<ExpressionTypes.TypeResult> declare)
    {
        symbols[name] = DeclarationSyntax.InferredTypeName;
        constants[name] = new Declaration<ExpressionTypes.TypeResult>(declare);
        narrowed.Remove(name);
    }

    public override ExpressionTypes.TypeResult? TypeOf(Syntax name) => name is IdentifierSyntax identifier ? TypeOf(identifier.Identifier) : null;

    public override ExpressionTypes.TypeResult? StorageTypeOf(Syntax name) =>
        name switch { IdentifierSyntax identifier => identifier.Identifier, IdentifierLValue target => target.Identifier, _ => null } is { } named
        && TryGet(named, out var type) && type != DeclarationSyntax.InferredTypeName
            ? Declared(type)
            : null;

    public override IReadOnlyList<IMethodSignature>? FunctionsOf(Syntax call) => null;

    // The type a name gives: a constant's as its declaration gives it, any other name's its declared type; null when no
    // scope declares it. A let declared before let types exist hides an outer name but has no type yet, and a constant
    // read while its own type is being read has none.
    internal ExpressionTypes.TypeResult? TypeOf(string name) =>
        Owner(name) is not { } owner ? null
        : owner.constants.TryGetValue(name, out var constant) ? constant.Read() ?? ExpressionTypes.TypeResult.Failure($"constant '{name}', which reads itself")
        : owner.symbols[name] == DeclarationSyntax.InferredTypeName ? ExpressionTypes.TypeResult.Failure($"let '{name}', whose type is not known here")
        : Declared(owner.symbols[name]);

    // A value of a type a declaration names, an enum stored in a word as that word and that enum.
    private ExpressionTypes.TypeResult Declared(string type) => types.DeclaredValue(type);

    // The innermost scope that declares name, or null when none does.
    public TypeScope? Owner(string name) => Owner(name, includeNarrowing: false);

    private TypeScope? Owner(string name, bool includeNarrowing)
    {
        for (var scope = this; scope is not null; scope = scope.parent)
        {
            if (scope.symbols.ContainsKey(name) || (includeNarrowing && scope.narrowed.ContainsKey(name)))
            {
                return scope;
            }
        }

        return null;
    }

    /// <summary>The type a scope declares the name with, a constant's the type its declaration gives; false when no scope declares it.</summary>
    public bool TryGet(string name, out string type)
    {
        var owner = Owner(name);
        type = owner is null ? string.Empty
            : owner.constants.TryGetValue(name, out var constant) ? constant.Read()?.Type ?? "u8"
            : owner.symbols[name];
        return owner is not null;
    }

    private sealed class Declaration<T>(Func<T> make)
        where T : class
    {
        private bool made;
        private bool making;
        private T? value;

        public T? Read()
        {
            if (!made && !making)
            {
                making = true;
                try
                {
                    value = make();
                    made = true;
                }
                finally
                {
                    making = false;
                }
            }

            return made ? value : default;
        }
    }
}

/// <summary>
/// The names of a lowering's <see cref="TypeScope"/>, and the functions the lowering binds each call to
/// (<paramref name="functions"/>, null where the rule finds them by the call's name): what <see cref="ExpressionTypes"/>
/// reads of a program as a lowering rewrites it. It holds no names of its own.
/// </summary>
internal sealed class BindingScope(TypeScope names, Func<Syntax, IReadOnlyList<IMethodSignature>?> functions) : NameTypes
{
    public TypeScope Names { get; } = names;
    public BindingScope CreateChild() => new(Names.CreateChild(), functions);
    public override BindingScope CreateCase(IEnumerable<SwitchCasePatternSyntax> patterns) => new(Names.CreateCase(patterns), functions);
    public void Declare(string name, string type) => Names.Declare(name, type);
    public override (long Min, long Max)? RangeOf(string name) => Names.RangeOf(name);
    public override ExpressionTypes.TypeResult? TypeOf(Syntax name) => Names.TypeOf(name);
    public override ExpressionTypes.TypeResult? StorageTypeOf(Syntax name) => Names.StorageTypeOf(name);
    public override ConstantValue? ConstantOf(Syntax name) => Names.ConstantOf(name);
    public override ConstantValue? EnumMemberOf(MemberAccessSyntax member) => Names.EnumMemberOf(member);
    public override ConstantValue? ElementOf(IndexExpressionSyntax element, int index) => Names.ElementOf(element, index);
    public override int? SizeOf(SizeOfSyntax size) => Names.SizeOf(size);
    public override IReadOnlyDictionary<string, int>? FieldOffsetsOf(OffsetOfSyntax offset) => Names.FieldOffsetsOf(offset);
    public override int? CountOf(CountOfSyntax countOf) => Names.CountOf(countOf);
    public override IReadOnlyList<IMethodSignature>? FunctionsOf(Syntax call) => functions(call);
}
