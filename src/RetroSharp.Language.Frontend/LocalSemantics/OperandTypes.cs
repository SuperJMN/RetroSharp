using RetroSharp.Core;
using TypeResult = RetroSharp.Language.Frontend.ExpressionTypes.TypeResult;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The target-neutral rule for the constants and the type of an operand a target evaluates: whether it takes a byte
/// or a word, and whether it compares and computes as signed. An operand has the type a <c>let</c> of it would have:
/// the expression type rule (<see cref="ExpressionTypes"/>) types it, over the declared type the target gives each leaf
/// (a variable, field, element or call) through <paramref name="leafType"/> and over the target's
/// <paramref name="enums"/>, so it means the same in place. A target refuses each cast it cannot evaluate in
/// <paramref name="checkCast"/>; it keeps only how it emits the operation.
/// </summary>
public sealed class OperandTypes
{
    private readonly ExpressionTypes types;
    private readonly NameTypes leaves;
    private readonly Action<CastSyntax> checkCast;

    // How the frontend reads a constant before the fold makes it a literal; null for a target, which reads literals.
    private readonly Func<ExpressionSyntax, int?>? constantOf;

    public OperandTypes(Func<ExpressionSyntax, string?> leafType, Action<CastSyntax> checkCast, IEnumerable<EnumSyntax> enums)
    {
        // A wide enum's type is its storage type by now (TypeAliasResolver), so each enum a target sees is stored in a byte.
        types = new ExpressionTypes(new ProgramSyntax([], []), type => type, ExpressionTypes.ByteEnums(enums));
        leaves = new TargetLeaves(leafType);
        this.checkCast = checkCast;
    }

    /// <summary>
    /// The same rule over the frontend's own types and names, for a pass that must know, before the targets run, what
    /// they will answer (<see cref="ExpressionWidths"/>): a constant is read as the fold will leave it, and a value the
    /// rule cannot type has no type, since the pass runs on programs the type checks have yet to refuse.
    /// </summary>
    internal OperandTypes(ExpressionTypes types, NameTypes names)
    {
        this.types = types;
        leaves = names;
        checkCast = _ => { };
        constantOf = expression => ConstantEvaluator.KnownInteger(expression, names);
    }

    /// <summary>
    /// Reads a constant every target reads as one value: an integer literal, <c>true</c> or <c>false</c>, or a cast
    /// of one. Each cast on the way goes to the target's cast check, outermost first. A literal that is not an
    /// integer, such as a string, is refused as not a constant integer.
    /// </summary>
    public bool TryConstant(ExpressionSyntax expression, out int value) =>
        SourceConstants.TryRead(expression, out value, checkCast, literalContext: "constant");

    /// <summary>
    /// The operand's type, as a <c>let</c> of it would have it. None for <c>true</c> or <c>false</c>, and for a
    /// constant the target reads by its value, whose value decides its type: an unsuffixed literal.
    /// </summary>
    public string? TypeOf(ExpressionSyntax expression)
    {
        if (expression is IdentifierSyntax { Identifier: "true" or "false" })
        {
            return null;
        }

        var type = types.Of(expression, leaves);
        if (type.Error is not null)
        {
            // The frontend rejects a value the rule cannot type, such as arithmetic that mixes i16 and u16 words.
            return constantOf is not null
                ? null
                : throw new InternalCompilerError($"Internal compiler error: a target evaluates an operand the language rejects: {type.Error}.");
        }

        return type.Min is not null && (constantOf is not null ? constantOf(expression) is not null : SourceConstants.TryRead(expression, out _)) ? null : type.Type;
    }

    /// <summary>Whether an operation over the operand computes as signed: its type is <c>i8</c> or <c>i16</c>.</summary>
    public bool IsSignedArithmetic(ExpressionSyntax expression) => TypeOf(expression) is "i8" or "i16";

    /// <summary>
    /// Whether a shift shifts its sign bits in: it is a <c>&gt;&gt;</c> of a signed type. A shift has its left operand's
    /// type, and a shifted constant the type it gives arithmetic, so <c>-16 &gt;&gt; n</c> is an <c>i16</c> that gives
    /// -4, as folded, while <c>200 &gt;&gt; n</c> and a <c>u16</c> value shift logically.
    /// </summary>
    public bool IsArithmeticShift(BinaryExpressionSyntax shift) =>
        shift.Operator.Symbol == ">>" && IsSignedArithmetic(shift);

    /// <summary>
    /// Whether a comparison compares words: either operand is a word constant or of a word type, or the operands are
    /// mixed-sign bytes (<see cref="IsMixedSignBytes"/>), which no byte compares, so both compare as an <c>i16</c>.
    /// </summary>
    public bool IsWordComparison(BinaryExpressionSyntax comparison) =>
        IsWord(comparison.Left) || IsWord(comparison.Right) || IsMixedSignBytes(comparison);

    /// <summary>
    /// Whether neither operand is of a word type and a signed operand meets an unsigned byte that may exceed 127.
    /// The signed operand is a value of an <c>i8</c> type, byte arithmetic that computes as signed, or a negative
    /// constant that no cast types, so <c>b200 &gt; -1</c> and <c>b200 &gt; -300</c> hold for a <c>u8 b200</c> of
    /// 200; a cast's own type decides instead, so <c>(u8)-1</c> is 255.
    /// </summary>
    private bool IsMixedSignBytes(BinaryExpressionSyntax comparison) =>
        WordType(TypeOf(comparison.Left)) is null && WordType(TypeOf(comparison.Right)) is null
        && ((IsSignedByte(comparison.Left) && IsUnsignedByte(comparison.Right))
            || (IsSignedByte(comparison.Right) && IsUnsignedByte(comparison.Left)));

    // Whether an operand holds values below 0: a byte that computes as signed, or a negative constant no cast types.
    private bool IsSignedByte(ExpressionSyntax expression) =>
        IsSignedArithmetic(expression) || IsNegativeUntypedConstant(expression);

    /// <summary>
    /// The operand a target evaluates for a side of a word comparison. When no operand is a word and the comparison
    /// is a word only because a signed byte meets an unsigned one, a computed operand is the byte it gives, wrapped
    /// at 8 bits and extended by <see cref="IsSignedArithmetic"/>, as a byte variable holding it would be, so it
    /// means the same whatever it is compared with: it comes back as a cast to <c>i8</c> or <c>u8</c>, which a
    /// target already computes as a byte and widens by that type. Every other operand comes back as it is: a
    /// variable, field, element, cast or constant, which the target reads by its own type or value, and every
    /// operand of a comparison with a word operand, whose arithmetic computes at 16 bits.
    /// </summary>
    public ExpressionSyntax ByteComparand(BinaryExpressionSyntax comparison, ExpressionSyntax operand) =>
        operand is IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax or CastSyntax
        || IsWord(comparison.Left) || IsWord(comparison.Right)
        || Constant(operand) is not null
            ? operand
            : new CastSyntax(IsSignedArithmetic(operand) ? "i8" : "u8", operand);

    // Whether a byte operand holds values above 127: a constant 128..255, or a value that computes as unsigned.
    private bool IsUnsignedByte(ExpressionSyntax expression) =>
        Constant(expression) is { } value ? value is > sbyte.MaxValue and <= byte.MaxValue : !IsSignedArithmetic(expression);

    /// <summary>Whether the operand is a word: a constant that fits no byte, or a value of a word type.</summary>
    internal bool IsWord(ExpressionSyntax expression) =>
        (Constant(expression) is { } value && IsWordConstant(value)) || WordType(TypeOf(expression)) is not null;

    /// <summary>
    /// The type a target gives the word it computes an operand in: the operand's own when it is a word, and
    /// <c>u16</c> for an operand of a byte type computed at 16 bits.
    /// </summary>
    public string WordTypeOf(ExpressionSyntax expression) => WordType(TypeOf(expression)) ?? "u16";

    /// <summary>
    /// Whether an operator computes an operand at 16 bits, when the operator itself computes in a word
    /// (<paramref name="inWord"/>) or in a byte: the one answer the targets emit by and the frontend stores a value
    /// by (<see cref="ExpressionWidths"/>). A logical operand is a bool. A comparison compares words or bytes by its
    /// operands alone, and a computed operand of one that is a word only for its mixed signs is still a byte
    /// (<see cref="ByteComparand"/>). Arithmetic in a word is a word, and in a byte a byte, but for <c>/</c>,
    /// <c>%</c> and the shifts when they read every bit of a word operand.
    /// </summary>
    public bool ComputesAtWord(BinaryExpressionSyntax binary, ExpressionSyntax operand, bool inWord)
    {
        var symbol = binary.Operator.Symbol;
        return symbol is not ("&&" or "||")
               && (BoolValues.IsComparison(symbol)
                   ? IsWordComparison(binary) && ReferenceEquals(ByteComparand(binary, operand), operand)
                   : inWord || (IsRuntimeArithmetic(symbol) && RequiresWordWidth(binary)));
    }

    // Whether a multiply, divide or shift in a byte needs word width to give its result.
    private bool RequiresWordWidth(BinaryExpressionSyntax binary)
    {
        // The low byte of a product depends only on the low bytes of its operands.
        if (binary.Operator.Symbol == "*")
        {
            return false;
        }

        if (IsWord(binary.Left) || IsWord(binary.Right))
        {
            return true;
        }

        // A constant outside -128..255 is already a word above, and so is a constant cast to a word
        // type. A shifted byte constant shifts as its own type says (IsArithmeticShift), so a byte
        // holds it: `-16 >> count` is an i16 whose sign the byte's bit 7 shifts in. A byte constant
        // that does not fit a division's signedness still changes the result at word width:
        // 128..255 in a signed `/` or `%`, such as `value / 200` over an `i8`; -128..-1 in an
        // unsigned one, such as `value % -3` over a `u8`.
        var signed = IsSignedArithmetic(binary.Left) || IsSignedArithmetic(binary.Right);
        return binary.Operator.Symbol switch
        {
            "/" or "%" => (Constant(binary.Left) is { } left && !FitsByte(left, signed))
                          || (Constant(binary.Right) is { } right && !FitsByte(right, signed)),
            _ => false,
        };
    }

    /// <summary>
    /// A comparison of an operand with a constant that no 16-bit comparison holds beside it has a fixed answer: a
    /// <c>u16</c> lies above a negative constant, and an <c>i8</c> or <c>i16</c> below a constant only a <c>u16</c>
    /// holds (above 32767), whatever the operand holds. So <c>w &gt; -1</c> and <c>n &lt; 40000</c> are true, as are
    /// <c>!=</c> and each comparison read the other way round, and <c>==</c> is false. A constant counts only when
    /// its value keeps at any width (<see cref="ConstantEvaluator.KnownInteger"/>), so <c>(i16)40000</c> is -25536 and
    /// <c>(u16)-1</c> is 65535, while <c>(i16)32767 + 1</c> is left to the target. It comes back as the equivalent
    /// comparison of the operand with its type's minimum (<c>&gt;=</c> it or <c>&lt;</c> it), which still evaluates
    /// the operand; any other expression comes back as it is.
    /// </summary>
    public ExpressionSyntax WithFixedAnswer(ExpressionSyntax expression)
    {
        if (expression is not BinaryExpressionSyntax { Operator.Symbol: "<" or "<=" or ">" or ">=" or "==" or "!=" } comparison)
        {
            return expression;
        }

        var constantOnLeft = ConstantEvaluator.KnownInteger(comparison.Left, ConstantNames.None) is not null;
        var operand = constantOnLeft ? comparison.Right : comparison.Left;
        if (ConstantEvaluator.KnownInteger(constantOnLeft ? comparison.Left : comparison.Right, ConstantNames.None) is not { } value
            || TypeOf(operand) is not { } type
            || !IntegerRange.TryGet(type, out var min, out _))
        {
            return expression;
        }

        bool operandBelow;
        if (type == "u16" && value < 0)
        {
            operandBelow = false;
        }
        else if (type is "i8" or "i16" && value > short.MaxValue)
        {
            operandBelow = true;
        }
        else
        {
            return expression;
        }

        // `<` and `<=` hold when the operand is below and on the left, or above and on the right.
        var symbol = comparison.Operator.Symbol;
        var alwaysTrue = symbol == "!=" || (symbol is "<" or "<=" && operandBelow != constantOnLeft)
                                        || (symbol is ">" or ">=" && operandBelow == constantOnLeft);
        return new BinaryExpressionSyntax(
            operand,
            new ConstantSyntax(min.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            alwaysTrue ? Operator.GreaterThanOrEqual : Operator.LessThan);
    }

    private bool IsNegativeUntypedConstant(ExpressionSyntax expression) =>
        expression is not CastSyntax && Constant(expression) is < 0;

    /// <summary>
    /// Whether a comparison compares as signed: the operands are mixed-sign bytes (<see cref="IsMixedSignBytes"/>),
    /// such as a <c>u8</c> and a negative constant, or either operand computes as signed
    /// (<see cref="IsSignedArithmetic"/>, so a sum of <c>i8</c> values is signed as the <c>i8</c> it adds). A signed
    /// operand against a constant only a <c>u16</c> holds has a fixed answer (<see cref="WithFixedAnswer"/>) instead,
    /// and one against a value of type <c>u16</c> compares unsigned once its sign is tested
    /// (<see cref="SignedWordOperand"/>).
    /// </summary>
    public bool IsSignedComparison(BinaryExpressionSyntax comparison) =>
        SignedWordOperand(comparison) is null
        && (IsMixedSignBytes(comparison) || IsSignedArithmetic(comparison.Left) || IsSignedArithmetic(comparison.Right));

    /// <summary>
    /// Which operand of a comparison computes as signed (<see cref="IsSignedArithmetic"/>) while the other is a value
    /// of type <c>u16</c>, or null: true for the left one, false for the right one. No 16-bit comparison holds both
    /// ranges, so the target tests the signed operand's sign first: a negative one is below every <c>u16</c>, and one
    /// of 0 or more compares with the <c>u16</c> unsigned. So <c>n &lt; w</c> holds for an <c>i16 n</c> of -1 and a
    /// <c>u16 w</c> of 40000, as in C#. A constant has no type here (<see cref="TypeOf"/>); against one,
    /// <see cref="WithFixedAnswer"/> decides.
    /// </summary>
    public bool? SignedWordOperand(BinaryExpressionSyntax comparison) =>
        IsSignedArithmetic(comparison.Left) && TypeOf(comparison.Right) == "u16" ? true
        : IsSignedArithmetic(comparison.Right) && TypeOf(comparison.Left) == "u16" ? false
        : null;

    /// <summary>The operators a target computes with a multiply, divide or shift sequence: <c>*</c>, <c>/</c>, <c>%</c>, <c>&lt;&lt;</c> and <c>&gt;&gt;</c>.</summary>
    internal static bool IsRuntimeArithmetic(string op) => op is "*" or "/" or "%" or "<<" or ">>";

    private static string? WordType(string? type) => type is "i16" or "u16" ? type : null;

    // The value of a constant operand, or null.
    private int? Constant(ExpressionSyntax expression) =>
        constantOf is not null ? constantOf(expression) : TryConstant(expression, out var value) ? value : null;

    private static bool FitsByte(int value, bool signed) => IntegerRange.Holds(signed ? "i8" : "u8", value, value);

    // A constant that fits neither a signed nor an unsigned byte needs a word.
    private static bool IsWordConstant(int value) => ExpressionTypes.ConstantWordType(value, value) is not null;

    // The leaves of an operand, typed by the target: a variable, field, element or call, a byte when the target gives
    // it no type, as a raw target call's value. The target folds the constants it reads, and every case of a union is
    // lowered before it.
    private sealed class TargetLeaves(Func<ExpressionSyntax, string?> leafType) : NameTypes
    {
        public override TypeResult? TypeOf(Syntax name) => name switch
        {
            IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax or FunctionCall =>
                TypeResult.Success(leafType((ExpressionSyntax)name) ?? "u8"),
            IdentifierLValue identifier => TypeResult.Success(leafType(new IdentifierSyntax(identifier.Identifier)) ?? "u8"),
            IndexLValue indexed => TypeResult.Success(leafType(indexed.Read()) ?? "u8"),
            _ => null,
        };

        public override TypeResult? StorageTypeOf(Syntax name) => TypeOf(name);

        public override ConstantValue? ConstantOf(Syntax name) => null;

        public override IReadOnlyList<IMethodSignature>? FunctionsOf(Syntax call) => null;

        public override NameTypes CreateCase(IEnumerable<SwitchCasePatternSyntax> patterns) => this;
    }
}
