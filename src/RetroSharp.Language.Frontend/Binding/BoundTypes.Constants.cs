using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The leaves of a constant expression the bind reads from the declarations its symbols name (#3109): an array's length
/// (countof), which is the program's one answer and the generic specialization writes for every countof (#3110); and, as
/// the fold reads them from the lowered program, a const array's elements, the bytes of a type whose layout is the same on
/// every target (sizeof, offsetof), a generic struct instance's through its arguments (#3113), and a const type parameter's
/// value under a substitution. The bind's evaluator and its type rule read them as they read an enum member's value (#2837).
/// </summary>
internal sealed partial class BoundTypes
{
    // What is being measured, in the bind's root: a length and the elements of a const array by their node, a struct by
    // its type. A length, an element or a struct that reads itself has no value.
    private readonly HashSet<Syntax> measuring = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ResolvedType> measuringTypes = [];
    private readonly Dictionary<(DeclarationSyntax Array, int Index), ConstantValue?> elements = [];

    // The generic struct instances being closed, by the specializer's rule, and those closed, in the bind's root.
    private readonly GenericExpansion<NameSymbol, ResolvedType> closingStructs = new(type => type.Arguments);
    private readonly HashSet<ResolvedType> closedStructs = [];

    /// <summary>
    /// The declaration of the array a name or a member path names where a value would be (<see cref="Declared.Array"/>):
    /// found through the bind's symbols (a local, a const array, a static field, a field its type's method names) or as a
    /// field of the value's type (<c>bag.items</c>). Null for a name of no array.
    /// </summary>
    public Syntax? ArrayOf(Syntax name) => Of(name)?.Array?.Declaration;

    /// <summary>
    /// The length of the array a name or a member path names, as countof gives it: its declaration's (<see cref="ArrayOf"/>),
    /// or, for countof alone, a field of a struct type the path names (<c>Table.cells</c>), which is no value. Null when the
    /// bind cannot tell.
    /// </summary>
    public int? LengthOf(ExpressionSyntax array)
    {
        if (Of(array)?.Array is { } named)
        {
            return named is { Declaration: StructFieldSyntax field, Through: { } owner } ? FieldLength(field, owner) : DeclaredLength(named.Declaration, this);
        }

        return array is MemberAccessSyntax access
               && binding.SymbolOf(access.Target) is { } type && type is AggregateSymbol or TypeSymbol { Parameter: null }
               && Declarations(Resolved(type)).FirstOrDefault(declaration => declaration is StructSyntax or AggregateSyntax { IsStatic: false }) is { } structure
               && DeclaredBy(structure) is var through
               && FieldOf(through.Symbol, access.Member) is { } member && member.Declarations[0].Node is StructFieldSyntax declared
            ? FieldLength(declared, through)
            : null;
    }

    /// <summary>The element at <paramref name="index"/> of the const array an element read names, as the fold values it; null otherwise.</summary>
    public ConstantValue? ElementAt(IndexExpressionSyntax element, int index) =>
        binding.SymbolOf(element.Base)?.Declarations.FirstOrDefault()?.Node is DeclarationSyntax { IsConstArray: true } declaration
            ? ElementAt(declaration, index)
            : null;

    /// <summary>The bytes a value of a type as written takes, as sizeof gives them, where its layout is the same on every target; null otherwise.</summary>
    public int? BytesOf(TypeSyntax? written) => written is null ? null : BytesOf(TypeOf(written));

    /// <summary>The offset of each field of a struct type as written, as offsetof gives them, where its layout is the same on every target; null otherwise.</summary>
    public IReadOnlyDictionary<string, int>? OffsetsOf(TypeSyntax? written) => written is null ? null : OffsetsOf(TypeOf(written));

    /// <summary>The offset of each field of a struct type, as <see cref="OffsetsOf(TypeSyntax?)"/> gives them for the type written.</summary>
    public IReadOnlyDictionary<string, int>? OffsetsOf(ResolvedType type) =>
        FieldsOf(type) is { } fields && Closes(type, layout: true)
            ? MeasuredType(type, null, () => StructElementLayout.OffsetsOf(fields, field => FieldBytes(field, type)))
            : null;

    /// <summary>The value a name of a const type parameter has under a substitution that maps it to one, as clang substitutes a template's non-type parameter; null otherwise.</summary>
    public ConstantValue? ParameterValue(Syntax name) =>
        binding.SymbolOf(name) is LocalSymbol { Parameter.IsConst: true } parameter
        && substitution.TryGetValue(parameter, out var argument) && argument.IsValue
        && int.TryParse(argument.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? ConstantValue.Untyped(value)
            : null;

    // A field's length through a value of a type, in the terms of the declaration that declares it: under the value's
    // type arguments for a generic type's field, as Through reads its type; else in the code being typed. Null when the
    // type does not give the declaration's parameters.
    private int? FieldLength(StructFieldSyntax field, ResolvedType through)
    {
        var owner = Declarations(through.Symbol).FirstOrDefault(declaration => declaration is StructSyntax or AggregateSyntax);
        if (owner is null || OwnParameters(owner).Count == 0)
        {
            return DeclaredLength(field, this);
        }

        return OwnArguments(owner, through) is { } arguments ? DeclaredLength(field, Root.Under(binding.Under(arguments), arguments)) : null;
    }

    /// <summary>The declared length of an array parameter, evaluated with the bind's constants; null for a non-array parameter or when unresolved.</summary>
    public int? DeclaredLengthOf(ParameterSyntax parameter) => DeclaredLength(parameter, this);

    // The length a declaration of an array writes, read with the given names; null for a declaration of no array.
    private int? DeclaredLength(Syntax declaration, BoundTypes names)
    {
        var length = declaration switch
        {
            DeclarationSyntax { ArrayLength.HasValue: true } array => array.ArrayLength.Value,
            StructFieldSyntax { ArrayLength.HasValue: true } array => array.ArrayLength.Value,
            ParameterSyntax { ArrayLength.HasValue: true } array => array.ArrayLength.Value,
            _ => null,
        };
        return length is null
            ? null
            : Measured<int?>(length, null, () => ConstantEvaluator.ValueOf(length, names)?.Number);
    }

    /// <summary>The type an expression has as a call argument or text-sink hole: its value type, or <c>T[N]</c> for a whole array.</summary>
    public ResolvedType? ArgumentTypeOf(ExpressionSyntax expression) =>
        ValueType(expression) is { } value ? ResolvedOf(value)
        : ArrayArgumentType(expression) is { } array ? ResolvedOf(array)
        : null;

    // The fixed-size array type T[N] of a whole-array expression (unwrapping ref), or null if the expression is not an array.
    internal ExpressionTypes.TypeResult? ArrayArgumentType(ExpressionSyntax expression)
    {
        var target = expression is RefArgumentSyntax reference ? reference.Target : expression;
        if (Of(target) is not { Array: { } named, Storage: { Error: null, Type: not null } storage })
        {
            return null;
        }

        var element = ResolvedOf(storage);
        var length = LengthOf(target) is { } count
            ? Value(count, count.ToString(CultureInfo.InvariantCulture))
            : SymbolicLengthOf(named);
        return length is null ? null : ExpressionTypes.TypeResult.Of(ResolvedType.Array(element, length));
    }

    // The symbolic length of an array whose length depends on a const type parameter not yet substituted to an integer.
    private ResolvedType? SymbolicLengthOf(NamedArray named)
    {
        if (named is { Declaration: StructFieldSyntax { ArrayLength.HasValue: true } field, Through: { } owner })
        {
            var ownerDecl = Declarations(owner.Symbol).FirstOrDefault(declaration => declaration is StructSyntax or AggregateSyntax);
            if (ownerDecl is not null && OwnArguments(ownerDecl, owner) is { } arguments)
            {
                return ArrayLengthType(field.ArrayLength.Value, Root.Under(binding.Under(arguments), arguments));
            }

            return ArrayLengthType(field.ArrayLength.Value, this);
        }

        return named.Declaration switch
        {
            ParameterSyntax { ArrayLength.HasValue: true } parameter => ArrayLengthType(parameter.ArrayLength.Value, this),
            DeclarationSyntax { ArrayLength.HasValue: true } declaration => ArrayLengthType(declaration.ArrayLength.Value, this),
            StructFieldSyntax { ArrayLength.HasValue: true } structField => ArrayLengthType(structField.ArrayLength.Value, this),
            _ => null,
        };
    }

    // Keep an open length as its operation over bound operands. Substitution can then compare N + 1 and
    // M + 1 in the same type parameters. The spelling of the operation is only for diagnostics.
    private ResolvedType ArrayLengthType(ExpressionSyntax length, BoundTypes names)
    {
        if (Measured<int?>(length, null, () => ConstantEvaluator.ValueOf(length, names)?.Number) is { } count)
        {
            return Value(count, count.ToString(CultureInfo.InvariantCulture));
        }

        if (length is IdentifierSyntax id && binding.SymbolOf(id) is LocalSymbol { Parameter.IsConst: true } parameter)
        {
            return names.substitution.TryGetValue(parameter, out var given)
                ? given
                : new ResolvedType(id.Identifier, parameter);
        }

        return length switch
        {
            BinaryExpressionSyntax binary => Operation(binary.Operator.Symbol, Operand(binary.Left), Operand(binary.Right)),
            UnaryExpressionSyntax unary => Operation(unary.OperatorSymbol, Operand(unary.Operand)),
            ConditionalExpressionSyntax conditional => Operation("?:", Operand(conditional.Condition), Operand(conditional.WhenTrue), Operand(conditional.WhenFalse)),
            CastSyntax cast => Operation("()", new ResolvedType(cast.Type, null), Operand(cast.Expression)),
            CountOfSyntax countOf => Operation("countof", Operand(countOf.Base)),
            IndexExpressionSyntax index => Operation("index", Operand(index.Base), Operand(index.Index)),
            SizeOfSyntax { WrittenType: { } size } => Operation("sizeof", names.TypeOf(size)),
            OffsetOfSyntax { WrittenType: { } type } offset => Operation("offsetof", names.TypeOf(type), new ResolvedType(offset.Field, null)),
            _ => new ResolvedType(ExpressionSourceText.Write(length), binding.SymbolOf(length)),
        };

        ResolvedType Operand(ExpressionSyntax expression) => ArrayLengthType(expression, names);
        ResolvedType Operation(string operation, params ResolvedType[] operands) =>
            new(ExpressionSourceText.Write(length), null) { LengthExpression = (operation, operands) };
    }

    // A const array's element, once, when first read, stored into its element type as the fold stores it: the one its
    // author wrote, or 0 after them, up to its length (ConstantFolder.ConstArrayElement). Each element is valued alone, so
    // one that reads another element of its array through other declarations has a value; one that reads itself has
    // none, nor one outside the array.
    private ConstantValue? ElementAt(DeclarationSyntax declaration, int index)
    {
        if (!elements.TryGetValue((declaration, index), out var value))
        {
            var length = DeclaredLength(declaration, this);
            var written = ConstantFolder.ConstArrayElement(declaration, index, length);
            value = !ConstantFolder.InConstArray(declaration, index, length) ? null
                : written is null ? ConstantFolder.ConstArrayPadding
                : Measured(written, (ConstantValue?)null, () => ConstantEvaluator.TryStore(written, Of(declaration.Type, declaration.WrittenType).Name, this));
            elements[(declaration, index)] = value;
        }

        return value;
    }

    // The bytes a value of a type takes, the one computation sizeof reads (#4049): a scalar's bytes, a pointer's, an
    // enum's (its storage type's, read from its declaration, however the type is named: Stored), a struct's, a type's or
    // a union's, by the one layout rule (StructElementLayout), each field or case read through the type, so a generic
    // one's under its arguments. A type takes its instance fields one after another, as the struct its lowering makes of
    // it (AggregateLowerer). An interface has no size, and a type parameter has its argument's under a substitution. A
    // type that holds itself, or a generic instance the specializer refuses (Closes), has none: the fold or the
    // specializer reports it.
    public int? BytesOf(ResolvedType type)
    {
        type = Stored(type);
        if (type.Symbol is null)
        {
            return type is { Head: "ptr", Arguments.Count: 1 } ? ConstantFolder.PointerSize
                : ConstantFolder.ScalarSizes.TryGetValue(type.Name, out var scalar) ? scalar
                : null;
        }

        var declarations = Declarations(type.Symbol).ToList();
        if (declarations.Count > 0 && declarations.All(declaration => declaration is EnumSyntax))
        {
            return 1;
        }

        Func<int?>? measure = FieldsOf(type) is { } fields
            ? () => StructElementLayout.FieldBytesOf(fields, field => FieldBytes(field, type))
            : UnionOf(type) is { } union
                ? () => StructElementLayout.UnionBytesOf(Root.CaseTypesOf(union, type).Select(Root.BytesOf))
                : null;
        return measure is not null && Closes(type, layout: true) ? MeasuredType(type, null, measure) : null;
    }

    // Whether a type closes as the specializer closes it (GenericSpecializationLowerer.CloseTypeReference), so that a
    // generic struct or union instance that expands without end is never measured: a pointer's target without
    // being laid out; a generic struct or union instance by its arguments first, laid out, then, unless closed
    // already, refused when it is being closed where it is laid out or when it grows from one being closed, else by the
    // types it holds through it (its fields, a union's cases), laid out. A type with no arguments closes on its own, with
    // nothing being closed, as the specializer closes it. Only closed instances are kept: a refusal is relative to the
    // walk that meets it.
    private bool Closes(ResolvedType type, bool layout)
    {
        if (type is { Head: "ptr", Arguments: [var target] })
        {
            return Closes(target, layout: false);
        }

        if (type.Arguments.Count == 0 || Root.closedStructs.Contains(type))
        {
            return true;
        }

        if (!type.Arguments.All(argument => Closes(argument, layout: true)))
        {
            return false;
        }

        if (HeldTypes(type) is not { } held)
        {
            return true;
        }

        var closing = Root.closingStructs;
        if (closing.Closing(type.Symbol!, type.Arguments))
        {
            return !layout;
        }

        if (closing.GrownFrom(type.Symbol!, type.Arguments) is not null)
        {
            return false;
        }

        closing.Enter(type.Symbol!, type.Arguments);
        var closes = held.All(part => part is null || Closes(part, layout: true));
        closing.Leave();
        if (closes)
        {
            Root.closedStructs.Add(type);
        }

        return closes;
    }

    // The fields of the one struct declaration of a type, which the bind lays out one after another: a source
    // struct has no explicit layout, which only the union lowering, after the bind, gives one.
    private static IList<StructFieldSyntax>? FieldsOf(ResolvedType type) => Declarations(type.Symbol).ToList() switch
    {
        [StructSyntax structure] => structure.Fields,
        [AggregateSyntax source] => source.Fields,
        _ => null,
    };

    // The one union declaration of a type, which the bind lays out.
    private static UnionSyntax? UnionOf(ResolvedType type) =>
        Declarations(type.Symbol).ToList() is [UnionSyntax union] ? union : null;

    // The cases of a union through a value of its type: each written case under the type's arguments, so a generic
    // union's closed by them.
    internal IEnumerable<ResolvedType> CaseTypesOf(UnionSyntax union, ResolvedType type) =>
        union.WrittenCaseTypes.Select(written => Written(written).Substitute(OwnArguments(union, type) ?? []));

    // The types a struct or union holds through a value of its type, as Closes walks them: each field's (null for
    // a field the bind gives no type) or each case; null for any other type.
    private IEnumerable<ResolvedType?>? HeldTypes(ResolvedType type) =>
        FieldsOf(type) is { } fields
            ? fields.Select(field => Root.Through(field, type) is { Storage: { Type: not null } storage } ? ResolvedOf(storage) : null)
            : UnionOf(type) is { } union
                ? Root.CaseTypesOf(union, type)
                : null;

    // The bytes a field takes through a value of its struct's type: its type's, times its length for an array,
    // each read under the type's arguments for a generic one's field. A non-array field written with a type a later stage
    // stores as a scalar (WholeProgram.ScalarFields), through an alias too, takes that scalar's, as that stage lowers it.
    private int? FieldBytes(StructFieldSyntax field, ResolvedType owner)
    {
        if (!field.ArrayLength.HasValue && binding.ScalarFields.TryGetValue(resolve(field.Type), out var scalar))
        {
            return ConstantFolder.ScalarSizes.TryGetValue(scalar, out var stored) ? stored : null;
        }

        return Root.Through(field, owner) is { Storage: { Type: not null } storage } && Root.BytesOf(ResolvedOf(storage)) is { } bytes
            ? field.ArrayLength.HasValue ? bytes * Root.FieldLength(field, owner) : bytes
            : null;
    }

    // A measure of a struct's type, or none while the same type is being measured: it holds itself.
    private T MeasuredType<T>(ResolvedType type, T none, Func<T> measure)
    {
        if (!Root.measuringTypes.Add(type))
        {
            return none;
        }

        try
        {
            return measure();
        }
        finally
        {
            Root.measuringTypes.Remove(type);
        }
    }

    private readonly Dictionary<EnumSyntax, (string? Type, long Min, long Max)> enumStorages = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyDictionary<string, EnumSyntax>? enumsByName;
    private BoundTypes? preLayoutView;

    // A measure of a node, or none while the same node is being measured.
    private T Measured<T>(Syntax node, T none, Func<T> measure)
    {
        if (!Root.measuring.Add(node))
        {
            return none;
        }

        try
        {
            return measure();
        }
        finally
        {
            Root.measuring.Remove(node);
        }
    }

    // The integer type that stores an enum: the smallest one holding all its pre-layout member values, or "u8" when
    // empty or any member needs a layout (sizeof, offsetof, countof, const-array element) or cannot be valued;
    // Type is null when values span no integer type.
    private (string? Type, long Min, long Max) EnumStorageOf(EnumSyntax enumeration)
    {
        if (!Root.enumStorages.TryGetValue(enumeration, out var storage))
        {
            var view = Root.preLayoutView ??= new BoundTypes(Root);
            var values = Enumerable.Range(0, enumeration.Members.Count)
                .Select(position => view.ValueOf(enumeration, position))
                .TakeWhile(value => value.HasValue)
                .Select(value => (long)value!.Value)
                .ToList();
            storage = values.Count > 0 && values.Count == enumeration.Members.Count
                ? (ExpressionTypes.TypeResult.Constant(values.Min(), values.Max()).Type, values.Min(), values.Max())
                : ("u8", 0L, 0L);
            Root.enumStorages[enumeration] = storage;
        }

        return storage;
    }

    private EnumSyntax? EnumNamed(string name) =>
        (Root.enumsByName ??= program.Enums.DistinctBy(syntax => syntax.Name, StringComparer.Ordinal).ToDictionary(syntax => syntax.Name, StringComparer.Ordinal))
            .GetValueOrDefault(name);

    private string? WideStorageOf(EnumSyntax enumeration) => EnumStorageOf(enumeration).Type is ("u16" or "i16") and var storage ? storage : null;

    /// <summary>The storage type of a wide enum (<c>u16</c> or <c>i16</c>) by name; null for a byte enum or non-enum.</summary>
    public string? WideStorageOf(string name) => EnumNamed(name) is { } enumeration ? WideStorageOf(enumeration) : null;

    /// <summary>The type of an enum's members (its storage type when wide, else the enum itself); null for a non-enum.</summary>
    public string? EnumMemberTypeOf(string name) => EnumNamed(name) is { } enumeration ? WideStorageOf(enumeration) ?? name : null;

    /// <summary>The integer type that stores an enum (<c>u8</c>, <c>u16</c>, or <c>i16</c>); null for a non-enum.</summary>
    public string? EnumStorageOf(string name) => EnumNamed(name) is { } enumeration ? WideStorageOf(enumeration) ?? "u8" : null;

    /// <summary>Every wide enum mapped to its storage type, rejecting any enum whose values span no integer type.</summary>
    public IReadOnlyDictionary<string, string> WideEnums()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var enumeration in program.Enums)
        {
            var (type, min, max) = EnumStorageOf(enumeration);
            if (type is null)
            {
                throw Diagnostics.Error(
                    enumeration.Span,
                    DiagnosticCodes.EnumValueRange,
                    $"Enum '{enumeration.Name}' has values from {min} to {max}, which no integer type holds: " +
                    "an enum is stored in u8 when its values fit 0..255, otherwise in u16 when they fit 0..65535 or in i16 " +
                    "when they fit -32768..32767. Give its members values in one of these ranges.");
            }

            if (WideStorageOf(enumeration) is { } wide)
            {
                result[enumeration.Name] = wide;
            }
        }

        return result;
    }
}
