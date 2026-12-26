using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>The width a place computes its value at: 8 bits, 16 bits, or none the frontend can give.</summary>
internal enum ComputedWidth
{
    None,
    Byte,
    Word,
}

/// <summary>
/// Where a value stands in its statement: the width it is computed at, and the type of its destination when it is
/// that destination's whole value (the value of a declaration, an assignment, an argument or a return).
/// </summary>
internal readonly record struct ValuePlace(ComputedWidth Width, string? Destination)
{
    /// <summary>A condition a statement tests, or an operand of a logical operator: a byte, of its own type.</summary>
    public static readonly ValuePlace Tested = new(ComputedWidth.Byte, null);
}

/// <summary>
/// The width an expression computes at, read top-down from its statement: an expression computes at the width of its
/// destination, so the same <c>a + b</c> over two bytes is a byte in a <c>u8</c> and a word in a <c>u16</c>. The
/// targets decide it as they emit, by the entry they evaluate a destination with and the predicates of
/// <see cref="OperandTypes"/> on the way down; this is the same descent over the frontend's types, for a pass that
/// moves a value out of its statement and must keep what it computes (<see cref="ArgumentCapture"/>).
/// <para>
/// A place is asked for, not kept on a node: what surrounds a node decides it, and that changes after the passes that
/// would write it, since a value helper's body is expanded into its caller's statement and constants are folded.
/// </para>
/// </summary>
internal sealed class ExpressionWidths(ExpressionTypes types, NameTypes names)
{
    private readonly OperandTypes operands = new(types, names);

    /// <summary>The width a destination of a type computes its value at; none for a type that is no scalar.</summary>
    public ComputedWidth Of(string? type) => type is null ? ComputedWidth.None
        : types.DeclaredValue(type) switch
        {
            { Type: "i16" or "u16" } => ComputedWidth.Word,
            { Type: "i8" or "u8" or "bool" } => ComputedWidth.Byte,
            _ when types.IsEnum(type) => ComputedWidth.Byte,
            _ => ComputedWidth.None,
        };

    /// <summary>The place of the whole value of a destination of a type; none for no type or one not yet inferred.</summary>
    public ValuePlace For(string? destination) =>
        destination is null or DeclarationSyntax.InferredTypeName ? default : new ValuePlace(Of(destination), destination);

    /// <summary>
    /// Records in <paramref name="places"/> where <paramref name="value"/>, which stands at <paramref name="place"/>,
    /// and each value inside it stand: the operands of its operators, what a cast converts, an index, of a value
    /// read or of a target written or passed by <c>ref</c>, the values of a <c>?:</c>, what an assignment stores and
    /// the elements and fields of an initializer. The arguments of a call and the subject and arms of a switch
    /// expression stand where the parameters and the patterns say, which their reader gives (<see cref="For"/>,
    /// <see cref="Subject"/>); a value reached by none of these has no place.
    /// </summary>
    public void Place(ExpressionSyntax value, ValuePlace place, IDictionary<ISyntax, ValuePlace> places)
    {
        places[value] = place;
        switch (value)
        {
            case NamedArgumentSyntax named:
                Place(named.Expression, place, places);
                break;
            case BinaryExpressionSyntax binary:
                Place(binary.Left, new ValuePlace(Operand(binary, binary.Left, place.Width), null), places);
                Place(binary.Right, new ValuePlace(Operand(binary, binary.Right, place.Width), null), places);
                break;
            case UnaryExpressionSyntax { OperatorSymbol: "!" } not:
                Place(not.Operand, ValuePlace.Tested, places);
                break;
            case UnaryExpressionSyntax { OperatorSymbol: "-" or "~" or "+" } unary:
                Place(unary.Operand, place with { Destination = null }, places);
                break;
            case CastSyntax cast:
                // What a cast converts is computed at the width of the cast's type, and keeps its own type.
                Place(cast.Expression, new ValuePlace(Of(cast.Type), null), places);
                break;
            case IndexExpressionSyntax or MemberAccessSyntax or RefArgumentSyntax or PostfixMutationSyntax:
                Target(value, places);
                break;
            case ArrayInitializerSyntax array:
                foreach (var element in array.Elements)
                {
                    Place(element, place, places);
                }

                break;
            case StructInitializerSyntax initializer:
                foreach (var field in initializer.Fields)
                {
                    Place(field.Expression, For(FieldType(place.Destination ?? initializer.Type, field.Path)), places);
                }

                break;
            case ConditionalExpressionSyntax conditional:
                Place(conditional.Condition, ValuePlace.Tested, places);
                Place(conditional.WhenTrue, place, places);
                Place(conditional.WhenFalse, place, places);
                break;
            case AssignmentSyntax assignment:
                // A compound assignment computes its value as an operand of the operator it applies to its target.
                Target(assignment.Left, places);
                var target = For(types.OfLValue(assignment.Left, names).DeclaredType);
                Place(
                    assignment.Right,
                    assignment.LongForm() is { } applied ? new ValuePlace(Operand(applied, assignment.Right, target.Width), null) : target,
                    places);
                break;
        }
    }

    /// <summary>
    /// The width an operator computes an operand at, when the operator computes at <paramref name="width"/>
    /// (<see cref="OperandTypes.ComputesAtWord"/>); none for arithmetic whose own width is not known.
    /// </summary>
    public ComputedWidth Operand(BinaryExpressionSyntax binary, ExpressionSyntax operand, ComputedWidth width) =>
        width == ComputedWidth.None && binary.Operator.Symbol is not ("&&" or "||") && !BoolValues.IsComparison(binary.Operator.Symbol) ? ComputedWidth.None
        : operands.ComputesAtWord(binary, operand, width == ComputedWidth.Word) ? ComputedWidth.Word
        : ComputedWidth.Byte;

    /// <summary>
    /// The width a switch computes its subject at, one for every case, as a reference compiler converts a switch's
    /// subject once to its governing type: 16 bits when the subject is a word or a case's constant (a value, or a
    /// range's start or end) fits no byte, so <c>a + b</c> over two bytes is 301 against <c>45</c> as against
    /// <c>301</c>; 8 bits otherwise. A type pattern compares no number.
    /// </summary>
    public ValuePlace Subject(ExpressionSyntax subject, IEnumerable<SwitchCasePatternSyntax> patterns) =>
        new(
            patterns
                .Where(pattern => pattern.TypePattern is not { HasValue: true })
                .SelectMany(pattern => pattern.End.HasValue ? new[] { pattern.Start, pattern.End.Value } : [pattern.Start])
                .Prepend(subject)
                .Any(operands.IsWord)
                ? ComputedWidth.Word
                : ComputedWidth.Byte,
            null);

    // The indexes of the storage a value reads or a target names: each is a byte, an array holding 255 elements at most.
    private void Target(ISyntax target, IDictionary<ISyntax, ValuePlace> places)
    {
        switch (target)
        {
            case IndexExpressionSyntax element:
                Target(element.Base, places);
                Place(element.Index, Index, places);
                break;
            case IndexLValue element:
                Target(element.Base, places);
                Place(element.Index, Index, places);
                break;
            case MemberAccessSyntax member:
                Target(member.Target, places);
                break;
            case MemberAccessLValue member:
                Target(member.MemberAccess, places);
                break;
            case RefArgumentSyntax reference:
                Target(reference.Target, places);
                break;
            case PostfixMutationSyntax mutation:
                Target(mutation.Target, places);
                break;
        }
    }

    /// <summary>The place of an index: a byte, of its own type.</summary>
    public static readonly ValuePlace Index = new(ComputedWidth.Byte, null);

    // The type of the field a path of names reaches from a struct or a class; null when a name is no field of it.
    private string? FieldType(string? type, IEnumerable<string> path) =>
        path.Aggregate(type, (owner, name) => owner is not null && types.FieldsOf(owner)?.GetValueOrDefault(name) is { } field ? field : null);

    /// <summary>
    /// The type of a local that holds <paramref name="value"/> as the place computes it, so that reading the local
    /// there gives what the value gives; null when no type does. The whole value of a destination has the
    /// destination's type. A value that is no number, is a word, or is read by
    /// its own type (a variable, a call, a cast, a comparison) has the type <c>let</c> gives it wherever it stands. An
    /// operator or a selection of a byte type keeps it in a byte, and computed at 16 bits is a word of its signedness,
    /// which the operators around it then read as they read the value (<see cref="Typed"/>). A place that gives no
    /// width, a destination that is no number such as a union, holds a value of its own type, the case the union
    /// lowering stores it in, so a byte operator there computes as a byte.
    /// </summary>
    public string? TypeAt(ExpressionSyntax value, ValuePlace place)
    {
        if (place.Destination is not null || types.Of(value, names).Type is not { } type)
        {
            return place.Destination;
        }

        return type is not ("i8" or "u8") || !IsComputed(value) ? type
            : place.Width switch
            {
                ComputedWidth.Byte => type,
                ComputedWidth.Word => WordOf(type),
                _ => type,
            };
    }

    /// <summary>
    /// <paramref name="rewritten"/>, an operator or a selection some of whose operands a pass replaced with locals of
    /// the type their place computes them at (<see cref="TypeAt"/>), read by what stands around it as
    /// <paramref name="original"/> was. The type rule gives an operator's type from its operands', a word winning, so a
    /// <c>u16</c> local where a <c>u8</c> value stood would make a signed operation above it unsigned, an operation with
    /// an <c>i16</c> a mix of words, and a comparison with an <c>i16</c> test its sign first. A cast gives the type
    /// back where one of those would change: to a word in a word, to the original type in a byte, neither of which
    /// changes a bit there. What comes back has the bits of the original and its type or the word of its signedness.
    /// </summary>
    public ExpressionSyntax Typed(ExpressionSyntax original, ExpressionSyntax rewritten, ComputedWidth width)
    {
        if (ReferenceEquals(original, rewritten))
        {
            return rewritten;
        }

        if (original is BinaryExpressionSyntax comparison && rewritten is BinaryExpressionSyntax compared && BoolValues.IsComparison(comparison.Operator.Symbol))
        {
            // Signed before: a u16 local where a byte value stood would compare unsigned, or test the other side's sign.
            var signed = operands.IsSignedComparison(comparison);
            var left = signed ? Signed(comparison.Left, compared.Left) : compared.Left;
            var right = signed ? Signed(comparison.Right, compared.Right) : compared.Right;
            return ReferenceEquals(left, compared.Left) && ReferenceEquals(right, compared.Right) ? compared : compared.With(left, right);
        }

        if (types.Of(original, names).Type is not { } type || type is not ("i8" or "u8" or "i16" or "u16"))
        {
            return rewritten;
        }

        var wanted = width == ComputedWidth.Word ? WordOf(type) : type;
        var typed = rewritten switch
        {
            // An i16 beside a u16 was a signed operation of an i16 or an i8 before, so it stays one.
            BinaryExpressionSyntax binary when Mixes(binary) => binary.With(As("i16", binary.Left), As("i16", binary.Right)),
            ConditionalExpressionSyntax conditional when Mixes(conditional) =>
                conditional.With(conditional.Condition, As(WordOf(type), conditional.WhenTrue), As(WordOf(type), conditional.WhenFalse)),
            SwitchExpressionSyntax selection when Mixes(selection) => selection.With(
                selection.Subject,
                selection.Arms.Select(arm => arm.With(arm.Patterns, As(WordOf(type), arm.Value))).ToList(),
                selection.DefaultValue.Map(value => As(WordOf(type), value))),
            _ => rewritten,
        };
        return types.Of(typed, names).Type == wanted ? typed : new CastSyntax(wanted, typed);
    }

    private bool Mixes(ExpressionSyntax value) => types.Of(value, names).Kind == ExpressionTypes.TypeFailure.MixedWordValues;

    // The operand as an i16 when it became a u16 that it was not: the comparison was signed over what it held.
    private ExpressionSyntax Signed(ExpressionSyntax original, ExpressionSyntax rewritten) =>
        types.Of(rewritten, names).Type == "u16" && types.Of(original, names).Type != "u16" ? new CastSyntax("i16", rewritten) : rewritten;

    // A word of the other signedness read as type, which changes no bit of it; any other value as it is.
    private ExpressionSyntax As(string type, ExpressionSyntax value) =>
        types.Of(value, names) is { Type: "i16" or "u16", FromConstants: false } word && word.Type != type ? new CastSyntax(type, value) : value;

    // Whether the value's width is its place's: an arithmetic operator or a selection, not a value read by its own type.
    private static bool IsComputed(ExpressionSyntax value) => value switch
    {
        BinaryExpressionSyntax binary => binary.Operator.Symbol is not ("&&" or "||") && !BoolValues.IsComparison(binary.Operator.Symbol),
        UnaryExpressionSyntax unary => unary.OperatorSymbol is "-" or "~" or "+",
        ConditionalExpressionSyntax or SwitchExpressionSyntax => true,
        _ => false,
    };

    private static string WordOf(string type) => type is "i8" or "i16" ? "i16" : "u16";
}
