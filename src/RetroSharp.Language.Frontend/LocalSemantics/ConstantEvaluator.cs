using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The value of a constant: an integer, with the type a cast, a suffix, a declaration or an operation over typed values
/// gave it, or none when it is untyped, which <c>true</c>, <c>false</c>, a comparison and a logical operator give as 1 or
/// 0; a bool, as 0 or 1, once a constant's type says it is one (<see cref="ExpressionTypes.Typed"/>); or a string, its
/// value, of type <see cref="StringType"/>. <see cref="Type"/> alone says what
/// <see cref="Value"/> holds. An integer is its exact value: <see cref="Wraps"/> says how far a target, which computes a
/// typed operation at the width of its use, gives that value.
/// </summary>
internal sealed record ConstantValue(object Value, string? Type)
{
    public const string BoolType = "bool";
    public const string StringType = "string";

    public static ConstantValue Untyped(int value) => new(value, null);

    /// <summary>Whether only constants give <see cref="Type"/>, as to <c>Two - 300</c>, an <c>i16</c> that yields to a typed word, as the type rule says.</summary>
    public bool FromConstants { get; init; }

    /// <summary>How far the exact value holds where a target computes it (<see cref="ConstantWrap"/>).</summary>
    public ConstantWrap Wraps { get; init; }

    /// <summary>The value of an integer constant, typed or not; null for a bool or any other literal.</summary>
    public int? Integer => Type is null || ConstantEvaluator.IsIntegerType(Type) ? Value as int? : null;

    /// <summary>The value of an integer or a bool constant, which arithmetic and conditions read; null for any other literal.</summary>
    public int? Number => Type is not StringType && Value is int value ? value : null;

    /// <summary>The type of an integer of an integer type, written as one; null for an untyped one or one whose type only constants give.</summary>
    public string? WrittenType => Integer is not null && Type is not null && !FromConstants ? Type : null;

    /// <summary>The literal of its value: an integer or a bool as a number, another literal as written.</summary>
    public string Text => Value is int value && Type is not StringType
        ? value.ToString(CultureInfo.InvariantCulture)
        : Convert.ToString(Value, CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>
    /// What the fold writes for it, from <paramref name="from"/>: its literal, with the suffix of its integer type when
    /// it has one, which keeps the type where the target reads it, as a variable of that type.
    /// </summary>
    public ExpressionSyntax Written(ExpressionSyntax from) => Value is string text && Type is StringType
        ? ConstantSyntax.OfString(text, from)
        : new ConstantSyntax(Text + WrittenType) { FoldedFrom = from };

    /// <summary>The type the expression type rule reads of it as an operand.</summary>
    public ExpressionTypes.TypeResult OperandType => (Type, Integer) switch
    {
        (null, { } value) => ExpressionTypes.TypeResult.Constant(value, value),
        ({ } type, _) when FromConstants => ExpressionTypes.TypeResult.FromConstantsOf(type),
        ({ } type, _) => ExpressionTypes.TypeResult.Success(type),
        _ => ExpressionTypes.TypeResult.Failure("no value"),
    };
}

/// <summary>
/// How far the exact value of a constant holds where a target computes it, at the width of its use, as it computes the
/// same operation over a variable of its type.
/// </summary>
internal enum ConstantWrap
{
    /// <summary>Every typed operation in it gives a value of its type: it is that value at any width.</summary>
    None,

    /// <summary>
    /// A typed operation left its type, and only <c>+ - * &amp; | ^ &lt;&lt;</c> and unary <c>- ~</c>, whose low bits do
    /// not depend on the width, came after: the value converted to the destination it is stored in is what the target
    /// stores there.
    /// </summary>
    LowBits,

    /// <summary>A division, a right shift, a comparison or a condition read a value that left its type: the width decides.</summary>
    Width,
}

/// <summary>
/// What <see cref="ConstantEvaluator"/> reads of the leaves of a constant expression, each by its node: the fold's
/// tables, a type scope's constants, or the bind's symbols. A leaf it does not know is no constant, and
/// <see cref="None"/> knows none: it reads an expression the fold already wrote as literals.
/// </summary>
internal abstract class ConstantNames
{
    public static readonly ConstantNames None = new NoNames();

    /// <summary>The value of the named constant a name or a member access names; null for anything else.</summary>
    public abstract ConstantValue? ConstantOf(Syntax name);

    /// <summary>Whether the node names a declared constant (including one whose value could not be computed).</summary>
    public virtual bool IsConstant(Syntax name) => ConstantOf(name) is not null;

    /// <summary>The value of the enum member a member access names; null for anything else.</summary>
    public virtual ConstantValue? EnumMemberOf(MemberAccessSyntax member) => null;

    /// <summary>The element at <paramref name="index"/> of the const array an element read names; null otherwise.</summary>
    public virtual ConstantValue? ElementOf(IndexExpressionSyntax element, int index) => null;

    /// <summary>
    /// The bytes a value of the type a <c>sizeof</c> names takes; null when unknown. The bind's one computation, by the
    /// type as its author wrote it (<see cref="BoundTypes.BytesOf(TypeSyntax?)"/>), which every other reader asks by the node.
    /// </summary>
    public virtual int? SizeOf(SizeOfSyntax size) => null;

    /// <summary>The offset of each field of the struct or class type an <c>offsetof</c> names; null when unknown. The bind's, as <see cref="SizeOf"/>.</summary>
    public virtual IReadOnlyDictionary<string, int>? FieldOffsetsOf(OffsetOfSyntax offset) => null;

    /// <summary>The length of the array a <c>countof</c> names; null when unknown. The bind's, as <see cref="SizeOf"/>.</summary>
    public virtual int? CountOf(CountOfSyntax countOf) => null;

    /// <summary>The program's spellings, which name a constant in a diagnostic as its author does.</summary>
    public virtual StaticMethodSpellings? Spellings => null;

    private sealed class NoNames : ConstantNames
    {
        public override ConstantValue? ConstantOf(Syntax name) => null;
    }
}

/// <summary>Why an operation on two constants has no value.</summary>
internal enum ConstantFailure { None, ZeroDivisor, NegativeShiftCount, Overflow, NotConstant }

/// <summary>
/// The value an operation on two constants gives, in 64 bits so that one that leaves the 32 bits a constant holds keeps its
/// value for the message that rejects it, or why it has none.
/// </summary>
internal readonly record struct ConstantOperation(long Value, ConstantFailure Failure);

/// <summary>
/// The one evaluator of a constant expression: a literal, a named constant, an enum member, an element of a const array,
/// <c>sizeof</c>, <c>offsetof</c>, <c>countof</c>, a cast, a <c>?:</c> and an operation on constants, each leaf read from
/// the <see cref="ConstantNames"/> it is given. The fold, the type scopes, the bind, the validators and the expression
/// type rule, which types a constant by its value, read their constant values from it.
/// </summary>
internal static class ConstantEvaluator
{
    /// <summary>The value of a constant expression, or the diagnostic that says why it has none; <paramref name="context"/> names what it initializes.</summary>
    public static Result<ConstantValue, Diagnostic> Evaluate(ExpressionSyntax expression, ConstantNames names, string context) =>
        TryEvaluate(expression, names, context, words: false, out var error) is { } value ? value : error!;

    /// <summary>
    /// The value a store of a constant expression into <paramref name="type"/> gives, as a store of the same expression
    /// over variables of its constants' types gives it, typed with <paramref name="type"/>; or the diagnostic that says
    /// why it has none. Without an integer type, a value that left its type is stored in that type, as in a <c>let</c>, and
    /// any other is the value as it is. A value the width decides has none where no word destination computes it.
    /// </summary>
    public static Result<ConstantValue, Diagnostic> Store(ExpressionSyntax expression, string? type, ConstantNames names, string context) =>
        TryStore(expression, type, names, context, out var error) is { } value ? value : error!;

    /// <summary>The value <see cref="Store"/> gives, or null when the expression has none, without building a diagnostic.</summary>
    public static ConstantValue? TryStore(ExpressionSyntax expression, string? type, ConstantNames names) =>
        TryStore(expression, type, names, context: null, out _);

    private static ConstantValue? TryStore(ExpressionSyntax expression, string? type, ConstantNames names, string? context, out Diagnostic? error)
    {
        var exact = TryEvaluate(expression, names, context, words: false, out error);
        if (exact is null || exact.Integer is not { } value)
        {
            return exact;
        }

        var destination = type is not null && IsIntegerType(type) ? type
            : exact.Wraps != ConstantWrap.None ? exact.Type
            : null;
        if (destination is null || IntegerCast(destination) is not { } wrap)
        {
            if (exact.Wraps == ConstantWrap.Width)
            {
                if (context is not null)
                {
                    error = Diagnostics.At(expression.Span, DiagnosticCodes.ConstantNotComputable, WidthMessage(expression, type ?? "value", context, names));
                }

                return null;
            }

            return exact;
        }

        // A word destination computes each typed operation at 16 bits, widening each operand by its own type; a byte one
        // at 8 bits, where only the low bits of a value that left its type are known here.
        if (exact.Wraps != ConstantWrap.None && IsWordType(destination))
        {
            var word = TryEvaluate(expression, names, context, words: true, out error);
            if (word is null)
            {
                return null;
            }

            exact = word;
            value = word.Integer ?? value;
        }

        if (exact.Wraps == ConstantWrap.Width)
        {
            if (context is not null)
            {
                error = Diagnostics.At(expression.Span, DiagnosticCodes.ConstantNotComputable, WidthMessage(expression, destination, context, names));
            }

            return null;
        }

        return new ConstantValue(wrap(value), destination);
    }

    /// <summary>
    /// The message of a constant whose value depends on the width the target computes it at. It names the outermost
    /// operation that leaves its type and the cast that keeps it in that type, as a variable of the type computes it; a
    /// word type is offered too when no comparison, logical operator or condition reads the value, so a word store
    /// computes it whole.
    /// </summary>
    private static string WidthMessage(ExpressionSyntax expression, string type, string context, ConstantNames names)
    {
        string Write(ExpressionSyntax node) => ExpressionSourceText.Write(node, null, names.Spellings);
        var leaving = LeavesItsType(expression, names);
        var (where, fix) = leaving is ({ } node, { } own)
            ? ($"{Write(node)} leaves its {own} type", $"({own})({Write(node)})")
            : ("an operation in it leaves its type", $"({type})(...) around the operation that leaves its type");
        var word = ReadsTruth(expression) ? string.Empty : ", or declare the constant with a word type";
        return $"Constant '{context}' cannot hold {Write(expression)} as a {type}: {where} before a division, a right shift or a comparison reads it, so its value depends on the width the target computes it at. " +
            $"Write {fix} to compute it in its type, as a variable of that type does{word}.";
    }

    // The outermost operation whose value leaves its type, with that type; a cast keeps what it holds in its own type.
    private static (ExpressionSyntax Node, string Type)? LeavesItsType(ExpressionSyntax expression, ConstantNames names)
    {
        if (expression is not (BinaryExpressionSyntax or UnaryExpressionSyntax or ConditionalExpressionSyntax))
        {
            return null;
        }

        if (ValueOf(expression, names) is { Wraps: ConstantWrap.LowBits, Type: { } type })
        {
            return (expression, type);
        }

        ExpressionSyntax[] parts = expression switch
        {
            BinaryExpressionSyntax binary => [binary.Left, binary.Right],
            UnaryExpressionSyntax unary => [unary.Operand],
            ConditionalExpressionSyntax conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
            _ => [],
        };
        return parts.Select(part => LeavesItsType(part, names)).FirstOrDefault(found => found is not null);
    }

    // Whether a comparison, a logical operator, a ! or a ?: condition reads a part of it, which no word store widens.
    private static bool ReadsTruth(ExpressionSyntax expression) => expression switch
    {
        BinaryExpressionSyntax binary => BoolValues.IsComparison(binary.Operator.Symbol) || binary.Operator.Symbol is "&&" or "||"
            || ReadsTruth(binary.Left) || ReadsTruth(binary.Right),
        UnaryExpressionSyntax unary => unary.OperatorSymbol == "!" || ReadsTruth(unary.Operand),
        ConditionalExpressionSyntax => true,
        CastSyntax cast => ReadsTruth(cast.Expression),
        _ => false,
    };

    /// <summary>The value of a literal or a signed literal (<c>+n</c> / <c>-n</c>); null when invalid or out of its suffix range.</summary>
    public static ConstantValue? TryLiteral(ExpressionSyntax literal) => TryLiteral(literal, context: null, out _);

    /// <summary>The value of a const array element from its already-evaluated index; null when not constant.</summary>
    public static ConstantValue? TryElement(IndexExpressionSyntax index, ConstantValue? indexValue, ConstantNames names) =>
        indexValue?.Number is { } position ? names.ElementOf(index, position) : null;

    /// <summary>The value of a cast from its already-evaluated operand (at <c>words: false</c>); null when not constant.</summary>
    public static ConstantValue? TryCast(CastSyntax cast, ConstantValue operand, ConstantNames names)
    {
        if (IntegerCast(cast.Type) is not { } wrap)
        {
            return null;
        }

        // Only a typed sub-expression that left its narrow type can yield a different result when widened to 16 bits.
        if (IsWordType(cast.Type) && operand.Wraps != ConstantWrap.None)
        {
            if (TryEvaluate(cast.Expression, names, context: null, words: true, out _) is not { } widened)
            {
                return null;
            }

            operand = widened;
        }

        return FinishCast(cast, wrap, operand, context: null, out _);
    }

    /// <summary>The value of a unary operation from its already-evaluated operand; null when not constant.</summary>
    public static ConstantValue? TryUnary(UnaryExpressionSyntax unary, ConstantValue operand, ConstantNames names) =>
        TryUnary(unary, operand, names, context: null, words: false, out _);

    /// <summary>The value of a binary operation from its already-evaluated operands; null when not constant.</summary>
    public static ConstantValue? TryBinary(BinaryExpressionSyntax binary, ConstantValue left, ConstantValue right, ConstantNames names) =>
        TryBinary(binary, left, right, names, context: null, words: false, out _);

    /// <summary>The value of a conditional expression from its already-evaluated condition and arms; null when not constant.</summary>
    public static ConstantValue? TryConditional(
        ConditionalExpressionSyntax conditional,
        ConstantValue condition,
        ConstantValue whenTrue,
        ConstantValue whenFalse) =>
        TryConditional(conditional, condition, whenTrue, whenFalse, context: null, out _);

    private static ConstantValue? TryEvaluate(ExpressionSyntax expression, ConstantNames names, string? context, bool words, out Diagnostic? error)
    {
        error = null;
        switch (expression)
        {
            case UnaryExpressionSyntax { OperatorSymbol: "-" or "+", Operand: ConstantSyntax } signed:
                return TryLiteral(signed, context, out error);
            case ConstantSyntax constant:
                return TryLiteral(constant, context, out error);
            case IdentifierSyntax { Identifier: "true" }:
                return ConstantValue.Untyped(1);
            case IdentifierSyntax { Identifier: "false" }:
                return ConstantValue.Untyped(0);
            case IdentifierSyntax when names.ConstantOf(expression) is { } named:
                return named;
            case MemberAccessSyntax when names.ConstantOf(expression) is { } namedMember:
                return namedMember;
            case MemberAccessSyntax member when names.EnumMemberOf(member) is { } enumMember:
                return enumMember;
            case BinaryExpressionSyntax binary:
                return EvaluateBinary(binary, names, context, words, out error);
            case ConditionalExpressionSyntax conditional:
                return EvaluateConditional(conditional, names, context, words, out error);
            case UnaryExpressionSyntax unary:
                return EvaluateUnary(unary, names, context, words, out error);
            case CastSyntax cast when IntegerCast(cast.Type) is { } wrap:
                return EvaluateCast(cast, wrap, names, context, out error);
            case SizeOfSyntax sizeOf:
                return TrySizeOf(sizeOf, names, context, out error) is { } size ? ConstantValue.Untyped(size) : null;
            case OffsetOfSyntax offsetOf:
                return TryOffsetOf(offsetOf, names, context, out error) is { } offset ? ConstantValue.Untyped(offset) : null;
            case CountOfSyntax countOf:
                return TryCountOf(countOf, names, context, out error) is { } count ? ConstantValue.Untyped(count) : null;
            case IndexExpressionSyntax index:
                return EvaluateElement(index, names, context, out error);
            default:
                if (context is not null)
                {
                    error = NotLiteral(expression, context);
                }

                return null;
        }
    }

    // A cast computes its operand at its own width, a word one at 16 bits, and keeps the bits of its type: a value that
    // only left its type is known there, one the width decides is not.
    private static ConstantValue? EvaluateCast(CastSyntax cast, Func<int, int> wrap, ConstantNames names, string? context, out Diagnostic? error)
    {
        var operand = TryEvaluate(cast.Expression, names, context, words: IsWordType(cast.Type), out error);
        return operand is null ? null : FinishCast(cast, wrap, operand, context, out error);
    }

    private static ConstantValue? FinishCast(CastSyntax cast, Func<int, int> wrap, ConstantValue operand, string? context, out Diagnostic? error)
    {
        if (!TryNumeric(operand, cast.Expression, context, out var value, out error))
        {
            return null;
        }

        return new ConstantValue(wrap(value), cast.Type)
        {
            Wraps = operand.Wraps == ConstantWrap.Width ? ConstantWrap.Width : ConstantWrap.None,
        };
    }

    private static bool IsWordType(string type) => type is "u16" or "i16";

    // The word type an operation of an integer type computes in at a word width: its signedness, at 16 bits.
    private static string WordOf(string type) => type is "i8" or "i16" ? "i16" : "u16";

    /// <summary>
    /// The value of a constant integer that keeps it at any width: a literal or a cast of one, but not an operation the
    /// width decides, such as <c>(i16)32767 + 1</c>, which wraps where it is computed. Null for any other expression.
    /// </summary>
    public static int? KnownInteger(ExpressionSyntax expression, ConstantNames names) =>
        ValueOf(expression, names) is { Wraps: ConstantWrap.None, Integer: { } value } ? value : null;

    /// <summary>The value of a constant expression, or null when it has none.</summary>
    public static ConstantValue? ValueOf(ExpressionSyntax expression, ConstantNames names) =>
        TryEvaluate(expression, names, context: null, words: false, out _);

    /// <summary>
    /// The exact value of an untyped operation on constants (a binary operator or a unary minus) that leaves the 32 bits a
    /// constant holds, which no integer type holds and which the evaluator refuses as an overflow; null for any other
    /// expression. A typed operation computes in its type and never overflows.
    /// </summary>
    public static long? Overflow(ExpressionSyntax expression, ConstantNames names)
    {
        var (symbol, left, right) = expression switch
        {
            BinaryExpressionSyntax binary => (binary.Operator.Symbol, binary.Left, binary.Right),
            UnaryExpressionSyntax { OperatorSymbol: "-" } unary => ("-", null, unary.Operand),
            _ => (null, null, null),
        };
        if (symbol is null || right is null)
        {
            return null;
        }

        var leftValue = left is null ? ConstantValue.Untyped(0) : TryOperand(left, names, context: null, words: false, out _);
        if (leftValue is null)
        {
            return null;
        }

        var rightValue = TryOperand(right, names, context: null, words: false, out _);
        return rightValue is not null
               && Typed(expression, symbol, left is null ? rightValue : leftValue, left is null ? null : rightValue) is null
               && Operate(symbol, leftValue.Number!.Value, rightValue.Number!.Value) is { Failure: ConstantFailure.Overflow } operation
            ? operation.Value
            : null;
    }

    /// <summary>The value of a constant integer expression, typed or not; false for any other expression.</summary>
    public static bool TryEvaluate(ExpressionSyntax expression, ConstantNames names, out int value)
    {
        var integer = ValueOf(expression, names)?.Integer;
        value = integer ?? 0;
        return integer is not null;
    }

    /// <summary>The integer or bool value of a constant expression, or the diagnostic that says why it has none.</summary>
    public static Result<int, Diagnostic> Integer(ExpressionSyntax expression, ConstantNames names, string context)
    {
        var value = TryEvaluate(expression, names, context, words: false, out var error);
        if (value is null)
        {
            return error!;
        }

        return TryNumeric(value, expression, context, out var number, out error) ? number : error!;
    }

    private static bool TryNumeric(ConstantValue value, ExpressionSyntax expression, string? context, out int number, out Diagnostic? error)
    {
        error = null;
        if (value.Number is { } numeric)
        {
            number = numeric;
            return true;
        }

        if (context is not null)
        {
            error = Diagnostics.At(expression.Span, DiagnosticCodes.ConstantNotLiteral, $"Constant '{context}' must be initialized with an integer or boolean literal, earlier constant, or constant integer expression.");
        }

        number = 0;
        return false;
    }

    // An operand's integer or bool value, or null (with diagnostic when context is non-null).
    private static ConstantValue? TryOperand(ExpressionSyntax expression, ConstantNames names, string? context, bool words, out Diagnostic? error)
    {
        var value = TryEvaluate(expression, names, context, words, out error);
        if (value is null)
        {
            return null;
        }

        return TryNumeric(value, expression, context, out _, out error) ? value : null;
    }

    /// <summary>
    /// The value of <paramref name="symbol"/> on two constants, as C# folds an <c>int</c> operation, shift counts masked to 5
    /// bits; a comparison or a logical operator gives 1 or 0. A zero divisor, a negative shift count and an operator constants
    /// do not take give no value, and a value that leaves 32 bits is an overflow.
    /// </summary>
    public static ConstantOperation Operate(string symbol, int left, int right) => symbol switch
    {
        "/" or "%" when right == 0 => new(0, ConstantFailure.ZeroDivisor),
        "<<" or ">>" when right < 0 => new(0, ConstantFailure.NegativeShiftCount),
        "+" => Wide((long)left + right),
        "-" => Wide((long)left - right),
        "*" => Wide((long)left * right),
        "/" => Wide((long)left / right),
        "%" => Wide((long)left % right),
        "<<" => Wide((long)left << (right & 31)),
        ">>" => Wide(left >> (right & 31)),
        "&" => Wide(left & right),
        "^" => Wide(left ^ right),
        "|" => Wide(left | right),
        "==" => Truth(left == right),
        "!=" => Truth(left != right),
        "<" => Truth(left < right),
        "<=" => Truth(left <= right),
        ">" => Truth(left > right),
        ">=" => Truth(left >= right),
        "&&" => Truth(left != 0 && right != 0),
        "||" => Truth(left != 0 || right != 0),
        _ => new(0, ConstantFailure.NotConstant),
    };

    private static ConstantOperation Wide(long value) =>
        new(value, value is < int.MinValue or > int.MaxValue ? ConstantFailure.Overflow : ConstantFailure.None);

    private static ConstantOperation Truth(bool value) => new(value ? 1 : 0, ConstantFailure.None);

    /// <summary>The bytes of a type, as <c>sizeof</c> gives them, or null (with diagnostic when context is non-null).</summary>
    private static int? TrySizeOf(SizeOfSyntax sizeOf, ConstantNames names, string? context, out Diagnostic? error)
    {
        error = null;
        if (names.SizeOf(sizeOf) is { } size)
        {
            return size;
        }

        if (context is not null)
        {
            error = Unstored(sizeOf.Type, context, sizeOf);
        }

        return null;
    }

    /// <summary>The diagnostic for a type no value of which takes bytes the compiler can count, where <paramref name="context"/> needs them.</summary>
    public static Diagnostic Unstored(string type, string context, Syntax at) =>
        type == ConstantValue.StringType
            ? Diagnostics.At(at.Span, DiagnosticCodes.StringUse, $"Strings are compile-time only for now: no string is stored, so sizeof(string) in '{context}' has no size.")
            : Diagnostics.At(at.Span, DiagnosticCodes.ConstantNotComputable, $"Cannot compute sizeof({type}) for '{context}'.");

    private static Diagnostic NotLiteral(ExpressionSyntax expression, string context) =>
        Diagnostics.At(expression.Span, DiagnosticCodes.ConstantNotLiteral, $"Constant '{context}' must be initialized with a literal, earlier constant, or constant integer expression.");

    // A literal as written: an integer with the type its suffix gives it, true or false as 1 or 0, or a string, its value.
    // A suffixed literal outside its suffix type has no value, so no constant holds it and no store reads it: the literal's
    // own diagnostic is the only one.
    private static ConstantValue? TryLiteral(ExpressionSyntax literal, string? context, out Diagnostic? error)
    {
        error = null;
        var (sign, operand) = literal switch
        {
            UnaryExpressionSyntax { Operand: ConstantSyntax signed } unary => (unary.OperatorSymbol, signed),
            ConstantSyntax constant => (string.Empty, constant),
            _ => throw new InternalCompilerError($"Constant '{context ?? "expression"}' has no value."),
        };
        if (operand.Value is int number && sign.Length == 0)
        {
            return ConstantValue.Untyped(number);
        }

        if (operand.StringValue is { } stringValue && sign.Length == 0)
        {
            return new ConstantValue(stringValue, ConstantValue.StringType);
        }

        var written = operand.Value as string
                      ?? Convert.ToString(operand.Value, CultureInfo.InvariantCulture)
                      ?? throw new InternalCompilerError($"Constant '{context ?? "expression"}' has no value.");
        var normalized = written switch { "true" => "1", "false" => "0", _ => written };
        var text = sign.Length == 0 ? normalized : sign + normalized;
        if (!IntegerLiteral.TryParse(text, out var value, out var suffix))
        {
            if (context is not null)
            {
                error = NotLiteral(literal, context);
            }

            return null;
        }

        if (suffix is null)
        {
            return ConstantValue.Untyped(value);
        }

        if (IsIntegerType(suffix) && !Fits(value, suffix))
        {
            if (context is not null)
            {
                error = Diagnostics.At(literal.Span, DiagnosticCodes.ConstantOutOfRange, $"Constant '{context}' holds integer literal {text}, which does not fit {suffix}.");
            }

            return null;
        }

        return new ConstantValue(value, suffix);
    }

    public static bool IsIntegerType(string type) => IntegerCast(type) is not null;

    /// <summary>The value a store of <paramref name="value"/> into the integer type <paramref name="type"/> gives: its low bits, read as that type reads them.</summary>
    public static int Wrap(int value, string type) =>
        IntegerCast(type)?.Invoke(value) ?? throw new InternalCompilerError($"Internal compiler error: '{type}' is no integer type.");

    /// <summary>Whether a value of type <paramref name="type"/> holds <paramref name="value"/>: an integer type within its range, <c>bool</c> 0 or 1.</summary>
    public static bool Fits(int value, string type) =>
        type == ConstantValue.BoolType ? value is 0 or 1 : IntegerCast(type) is { } wrap && wrap(value) == value;

    // The value a cast to an integer type gives a constant: its low 8 or 16 bits, read as that type reads them.
    private static Func<int, int>? IntegerCast(string type) => type switch
    {
        "u8" => value => (byte)value,
        "i8" => value => (sbyte)value,
        "u16" => value => (ushort)value,
        "i16" => value => (short)value,
        _ => null,
    };

    // A ?: is a constant only when its condition and both arms are, as in C#: an error in the arm the condition does not
    // select is the conditional's, though that arm never runs. It is the value of the arm it selects, in the type the
    // expression type rule gives the selection when an arm is typed; a condition the width decides leaves the selection
    // to it. A selection of strings is the string its condition selects.
    private static ConstantValue? EvaluateConditional(ConditionalExpressionSyntax conditional, ConstantNames names, string? context, bool words, out Diagnostic? error)
    {
        var condition = TryOperand(conditional.Condition, names, context, words: false, out error);
        if (condition is null)
        {
            return null;
        }

        // A string is the same at any width, so each arm is evaluated once, at the selection's.
        var trueValue = TryEvaluate(conditional.WhenTrue, names, context, words, out error);
        if (trueValue is null)
        {
            return null;
        }

        if (trueValue.Number is null && trueValue.Type != ConstantValue.StringType)
        {
            TryNumeric(trueValue, conditional.WhenTrue, context, out _, out error);
            return null;
        }

        var falseValue = TryEvaluate(conditional.WhenFalse, names, context, words, out error);
        if (falseValue is null)
        {
            if (trueValue.Type == ConstantValue.StringType)
            {
                TryNumeric(trueValue, conditional.WhenTrue, context, out _, out error);
            }

            return null;
        }

        return TryConditional(conditional, condition, trueValue, falseValue, context, out error);
    }

    private static ConstantValue? TryConditional(
        ConditionalExpressionSyntax conditional,
        ConstantValue condition,
        ConstantValue trueValue,
        ConstantValue falseValue,
        string? context,
        out Diagnostic? error)
    {
        if (!TryNumeric(condition, conditional.Condition, context, out var conditionNumber, out error))
        {
            return null;
        }

        if (trueValue is { Type: ConstantValue.StringType, Value: string left }
            && falseValue is { Type: ConstantValue.StringType, Value: string right })
        {
            return new ConstantValue(conditionNumber != 0 ? left : right, ConstantValue.StringType);
        }

        if (!TryNumeric(trueValue, conditional.WhenTrue, context, out _, out error)
            || !TryNumeric(falseValue, conditional.WhenFalse, context, out _, out error))
        {
            return null;
        }

        var selected = conditionNumber != 0 ? trueValue : falseValue;
        var wraps = condition.Wraps == ConstantWrap.None ? selected.Wraps : ConstantWrap.Width;
        var type = IsTypedInteger(trueValue) || IsTypedInteger(falseValue)
            ? ExpressionTypes.OperationType(conditional, operand => ReferenceEquals(operand, conditional.WhenTrue) ? trueValue : falseValue)
            : null;
        return type is { Error: null, Type: { } name } && IsIntegerType(name) && selected.Integer is { } value
            ? new ConstantValue(value, name) { FromConstants = type.FromConstants, Wraps = wraps }
            : selected with { Wraps = wraps };
    }

    private static ConstantValue? EvaluateBinary(BinaryExpressionSyntax binary, ConstantNames names, string? context, bool words, out Diagnostic? error)
    {
        var symbol = binary.Operator.Symbol;
        // A comparison or a logical operator reads its operands as they are, never at the width of a store around it.
        var truth = BoolValues.IsComparison(symbol) || symbol is "&&" or "||";
        var leftValue = TryEvaluate(binary.Left, names, context, words && !truth, out error);
        if (leftValue is null)
        {
            return null;
        }

        var leftIsString = leftValue.Type == ConstantValue.StringType;
        if (leftValue.Number is null && !(symbol is "==" or "!=" && leftIsString))
        {
            TryNumeric(leftValue, binary.Left, context, out _, out error);
            return null;
        }

        var rightValue = TryEvaluate(binary.Right, names, context, words && !truth, out error);
        if (rightValue is null)
        {
            if (leftIsString)
            {
                TryNumeric(leftValue, binary.Left, context, out _, out error);
            }

            return null;
        }

        return TryBinary(binary, leftValue, rightValue, names, context, words, out error);
    }

    private static ConstantValue? TryBinary(
        BinaryExpressionSyntax binary,
        ConstantValue leftValue,
        ConstantValue rightValue,
        ConstantNames names,
        string? context,
        bool words,
        out Diagnostic? error)
    {
        error = null;
        var symbol = binary.Operator.Symbol;
        // Strings compare as C# compares them, ordinal.
        if (symbol is "==" or "!="
            && leftValue is { Type: ConstantValue.StringType, Value: string first }
            && rightValue is { Type: ConstantValue.StringType, Value: string second })
        {
            return ConstantValue.Untyped(string.Equals(first, second, StringComparison.Ordinal) == (symbol == "==") ? 1 : 0);
        }

        if (!TryNumeric(leftValue, binary.Left, context, out var a, out error)
            || !TryNumeric(rightValue, binary.Right, context, out var b, out error))
        {
            return null;
        }

        if (Typed(binary, symbol, leftValue, rightValue) is { } type)
        {
            if (symbol is "/" or "%" && b == 0)
            {
                if (context is not null)
                {
                    error = Diagnostics.At(binary.Span, DiagnosticCodes.ConstantOperandOutOfRules, ConstantOperandValidator.ZeroDivisorMessage(binary, $"constant '{context}'", names.Spellings));
                }

                return null;
            }

            if (symbol is "<<" or ">>" && b < 0)
            {
                if (context is not null)
                {
                    error = Diagnostics.At(binary.Span, DiagnosticCodes.ConstantOperandOutOfRules, ConstantOperandValidator.NegativeShiftCountMessage(binary, b, $"constant '{context}'", names.Spellings));
                }

                return null;
            }

            return TypedValue(type, TypedOperate(symbol, a, b), Wrap(symbol, leftValue.Wraps, rightValue.Wraps), words);
        }

        var operation = Operate(symbol, a, b);
        if (operation.Failure != ConstantFailure.None)
        {
            if (context is not null)
            {
                var owner = $"constant '{context}'";
                error = operation.Failure switch
                {
                    ConstantFailure.ZeroDivisor => Diagnostics.At(binary.Span, DiagnosticCodes.ConstantOperandOutOfRules, ConstantOperandValidator.ZeroDivisorMessage(binary, owner, names.Spellings)),
                    ConstantFailure.NegativeShiftCount => Diagnostics.At(binary.Span, DiagnosticCodes.ConstantOperandOutOfRules, ConstantOperandValidator.NegativeShiftCountMessage(binary, b, owner, names.Spellings)),
                    ConstantFailure.Overflow => Diagnostics.At(binary.Span, DiagnosticCodes.ConstantOutOfRange, ConstantOperandValidator.OverflowMessage(binary, operation.Value, owner, names.Spellings)),
                    _ => Diagnostics.At(binary.Span, DiagnosticCodes.ConstantOperandOutOfRules, $"Constant '{context}' uses unsupported constant operator '{symbol}'."),
                };
            }

            return null;
        }

        var marks = Wrap(symbol, leftValue.Wraps, rightValue.Wraps);
        return ConstantValue.Untyped((int)operation.Value) with { Wraps = marks };
    }

    private static ConstantValue? EvaluateUnary(UnaryExpressionSyntax unary, ConstantNames names, string? context, bool words, out Diagnostic? error)
    {
        var value = TryOperand(unary.Operand, names, context, words && unary.OperatorSymbol != "!", out error);
        return value is null ? null : TryUnary(unary, value, names, context, words, out error);
    }

    private static ConstantValue? TryUnary(
        UnaryExpressionSyntax unary,
        ConstantValue value,
        ConstantNames names,
        string? context,
        bool words,
        out Diagnostic? error)
    {
        if (!TryNumeric(value, unary.Operand, context, out var operand, out error))
        {
            return null;
        }

        if (unary.OperatorSymbol is "-" or "~" && Typed(unary, unary.OperatorSymbol, value, null) is { } type)
        {
            // -x and ~x compute as 0 - x and -1 - x.
            return TypedValue(type, TypedOperate("-", unary.OperatorSymbol == "-" ? 0 : -1, operand), Wrap("-", value.Wraps, ConstantWrap.None), words);
        }

        switch (unary.OperatorSymbol)
        {
            case "+":
                return value;
            case "-":
                if (Operate("-", 0, operand) is { Failure: ConstantFailure.Overflow } wide)
                {
                    if (context is not null)
                    {
                        error = Diagnostics.At(unary.Span, DiagnosticCodes.ConstantOutOfRange, ConstantOperandValidator.OverflowMessage(unary, wide.Value, $"constant '{context}'", names.Spellings));
                    }

                    return null;
                }

                return ConstantValue.Untyped(-operand) with { Wraps = value.Wraps };
            case "~":
                return ConstantValue.Untyped(~operand) with { Wraps = value.Wraps };
            case "!":
                return ConstantValue.Untyped(operand == 0 ? 1 : 0) with { Wraps = Wrap("!", value.Wraps, ConstantWrap.None) };
            default:
                if (context is not null)
                {
                    error = Diagnostics.At(unary.Span, DiagnosticCodes.ConstantOperandOutOfRules, $"Constant '{context}' uses unsupported constant operator '{unary.OperatorSymbol}'.");
                }

                return null;
        }
    }

    // The type the expression type rule gives an arithmetic or bitwise operation over a typed integer operand, which then
    // computes as a variable of its type would; null for one over untyped constants alone, for a comparison, a logical
    // operator, and for one of another type, such as bools, all of which fold as constants.
    private static ExpressionTypes.TypeResult? Typed(ExpressionSyntax operation, string symbol, ConstantValue left, ConstantValue? right)
    {
        if (BoolValues.IsComparison(symbol) || symbol is "&&" or "||" || !IsTypedInteger(left) && (right is null || !IsTypedInteger(right)))
        {
            return null;
        }

        var type = ExpressionTypes.OperationType(operation, operand => operand == OperandOf(operation, left: true) ? left : right!);
        return type is { Error: null, Type: { } name } && IsIntegerType(name) ? type : null;
    }

    private static ExpressionSyntax OperandOf(ExpressionSyntax operation, bool left) => operation switch
    {
        BinaryExpressionSyntax binary => left ? binary.Left : binary.Right,
        UnaryExpressionSyntax unary => unary.Operand,
        _ => operation,
    };

    private static bool IsTypedInteger(ConstantValue value) => value.Type is { } type && IsIntegerType(type);

    // The value of an operation of an integer type: its exact value, which a word width computes in its type's word type,
    // and how far it holds, with the mark of its operands: a value that leaves its type is known in its low bits.
    private static ConstantValue TypedValue(ExpressionTypes.TypeResult type, long exact, ConstantWrap operands, bool words)
    {
        var name = type.Type!;
        var value = words ? IntegerCast(WordOf(name))!((int)exact) : (int)exact;
        var leaves = !words && !Fits(value, name) ? ConstantWrap.LowBits : ConstantWrap.None;
        return new ConstantValue(value, name)
        {
            FromConstants = type.FromConstants,
            Wraps = (ConstantWrap)Math.Max((int)operands, (int)leaves),
        };
    }

    // How far an operation over values marked as given holds: an operation whose low bits do not depend on the width keeps
    // its operands' mark, and any other one, which reads a value that left its type, leaves it to the width.
    private static ConstantWrap Wrap(string symbol, ConstantWrap left, ConstantWrap right)
    {
        var marked = (ConstantWrap)Math.Max((int)left, (int)right);
        return marked == ConstantWrap.None || symbol is "+" or "-" or "*" or "&" or "|" or "^" or "<<" ? marked : ConstantWrap.Width;
    }

    // A typed operation's exact value in its low 32 bits, which are all a value that leaves its type keeps: a shift
    // by 32 or more gives 0, as at any width the target computes it at.
    private static long TypedOperate(string symbol, int left, int right) => symbol switch
    {
        "+" => (int)((long)left + right),
        "-" => (int)((long)left - right),
        "*" => (int)((long)left * right),
        "/" => (int)((long)left / right),
        "%" => (int)((long)left % right),
        "<<" => right >= 32 ? 0 : (int)((long)left << right),
        ">>" => left >> Math.Min(right, 31),
        "&" => left & right,
        "^" => left ^ right,
        "|" => left | right,
        _ => throw new InternalCompilerError($"Internal compiler error: '{symbol}' is no typed constant operation."),
    };

    // An element of a const array read at a constant index.
    private static ConstantValue? EvaluateElement(IndexExpressionSyntax index, ConstantNames names, string? context, out Diagnostic? error)
    {
        var position = TryOperand(index.Index, names, context, words: false, out error);
        if (position is null)
        {
            return null;
        }

        if (names.ElementOf(index, position.Number!.Value) is { } element)
        {
            return element;
        }

        if (context is not null)
        {
            error = NotLiteral(index, context);
        }

        return null;
    }

    private static int? TryOffsetOf(OffsetOfSyntax offsetOf, ConstantNames names, string? context, out Diagnostic? error)
    {
        error = null;
        if (names.FieldOffsetsOf(offsetOf) is not { } fields)
        {
            if (context is not null)
            {
                error = Diagnostics.At(offsetOf.Span, DiagnosticCodes.ConstantNotComputable, $"Cannot compute offsetof({offsetOf.Type}, {offsetOf.Field}) for '{context}'.");
            }

            return null;
        }

        if (fields.TryGetValue(offsetOf.Field, out var offset))
        {
            return offset;
        }

        if (context is not null)
        {
            error = MissingField(offsetOf, offsetOf.Type);
        }

        return null;
    }

    /// <summary>The diagnostic for an <c>offsetof</c> of a field its type, laid out, does not hold.</summary>
    public static Diagnostic MissingField(OffsetOfSyntax offsetOf, string type) =>
        Diagnostics.At(offsetOf.Span, DiagnosticCodes.ConstantNotComputable, $"Type '{type}' does not contain field '{offsetOf.Field}', so offsetof({type}, {offsetOf.Field}) has no value.");

    private static int? TryCountOf(CountOfSyntax countOf, ConstantNames names, string? context, out Diagnostic? error)
    {
        error = null;
        if (names.CountOf(countOf) is { } length)
        {
            return length;
        }

        if (context is not null)
        {
            error = Diagnostics.At(countOf.Span, DiagnosticCodes.ConstantNotComputable, $"Cannot compute {ExpressionSourceText.Write(countOf, null, names.Spellings)} for '{context}'.");
        }

        return null;
    }
}
