using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The rules of interpolated text and of the text sinks that take it (#1224), judged on the bound program from the bind's
/// types, as Roslyn binds an interpolated string to a handler. A text sink is a type marked <c>[text_sink]</c>: a
/// parameter of its type takes text, a string or <c>$"..."</c>, whose parts its members write in order (<c>Begin</c>, then
/// <c>Text</c>, <c>Unsigned</c>, <c>Signed</c> or <c>Value</c> for each part). Interpolated text stands only as such an
/// argument; its holes are <c>u8</c>, <c>i8</c>, <c>u16</c>, <c>i16</c>, strings or values of the type the sink's
/// <c>Value</c> takes, with the widths and formats <see cref="Read"/> takes. A function with a sink parameter returns nothing, and a parameter attribute <c>[text_sink_args]</c> names the
/// parameters before it that <c>Begin</c> takes. <see cref="TextSinkLowerer"/> lowers what this judges.
/// </summary>
internal sealed class InterpolatedText : SyntaxWalker
{
    /// <summary>The parameter attribute that names the parameters a text sink's <c>Begin</c> takes.</summary>
    public const string ArgumentsAttribute = "text_sink_args";

    private readonly NameBinding binding;
    private readonly List<Diagnostic> errors = [];
    private readonly HashSet<InterpolatedStringSyntax> passed = new(ReferenceEqualityComparer.Instance);
    private readonly List<InterpolatedStringSyntax> written = [];

    // The function whose body the walk is in, and what the program's functions write, found once when a sink is passed on.
    private FunctionSyntax? function;
    private FunctionEffects? effects;

    private InterpolatedText(NameBinding binding) => this.binding = binding;

    /// <summary>The errors of the rules in the bound program.</summary>
    public static IReadOnlyList<Diagnostic> Judge(NameBinding binding)
    {
        var judge = new InterpolatedText(binding);
        judge.Visit(binding.Program);
        foreach (var text in judge.written.Where(text => !judge.passed.Contains(text)))
        {
            judge.errors.Add(Diagnostics.At(text.Span, DiagnosticCodes.InterpolatedText,
                "Interpolated text makes no string: it is passed only to a parameter that takes text, and cannot be stored, returned, compared or passed to any other parameter."));
        }

        foreach (var type in binding.Program.Aggregates)
        {
            judge.JudgeAggregate(type);
        }

        foreach (var type in binding.Program.Enums)
        {
            judge.JudgeAttributes(type, type.Name, type.Attributes, EnumSyntax.OpaqueAttribute);
        }

        foreach (var function in binding.Program.Functions.Concat(binding.Program.Aggregates.SelectMany(type => type.InstanceMethods.Concat(type.StaticMethods))))
        {
            judge.JudgeSignature(function);
        }

        return judge.errors;
    }

    /// <summary>The text sink a parameter's type is, as the bind resolves it; null for any other parameter.</summary>
    public static AggregateSyntax? SinkOf(NameBinding binding, ParameterSyntax? parameter) =>
        parameter?.WrittenType is { } written ? SinkOf(binding.TypeOf(written)) : null;

    /// <summary>The text sink a type is; null for any other type.</summary>
    private static AggregateSyntax? SinkOf(ResolvedType? type) =>
        type?.Symbol?.Declarations.Select(declaration => declaration.Node).OfType<AggregateSyntax>().FirstOrDefault(each => each.IsTextSink);

    /// <summary>
    /// The text sink parameter each function a call names gives an argument, the same sink for all; null when one of them
    /// takes it otherwise.
    /// </summary>
    public static (AggregateSyntax Sink, ParameterSyntax Parameter)? SinkArgument(NameBinding binding, Syntax call, ExpressionSyntax argument)
    {
        var sinks = binding.FunctionOf(call)
            .Select(callee => binding.ParameterOf(call, callee, argument) is { } parameter && SinkOf(binding, parameter) is { } sink ? (sink, parameter) : default)
            .ToList();
        return sinks.Count != 0 && sinks.All(each => each.sink is not null) && sinks.Select(each => each.sink).Distinct().Count() == 1
            ? sinks[0]
            : null;
    }

    /// <summary>The types of the single-parameter <c>Value</c> methods of <paramref name="sink"/>, spelled for diagnostics.</summary>
    public static IReadOnlyList<string> ValueTypeNames(NameBinding binding, AggregateSyntax sink) =>
        sink.InstanceMethods
            .Where(method => method.Name == "Value" && method.IsKeptFor(binding.Target) && method.Parameters is [var parameter] && parameter.WrittenType is not null)
            .Select(method => binding.Spell(binding.ParameterTypeOf(method.Parameters[0])))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    // The English indefinite article for a spelled type name: "a u8[4]" / "a u16" (consonant "yoo" sound),
    // "an i8" / "an IconAsset" (vowel sound), "a Shape".
    private static string Article(string name) =>
        name is "u8" or "u16"
        || name.StartsWith("u8[", StringComparison.Ordinal)
        || name.StartsWith("u16[", StringComparison.Ordinal) ? "a"
        : "AEIOUaeiou".Contains(name[0]) ? "an"
        : "a";

    private static string AcceptedHoleTypes(IReadOnlyList<string> valueTypes)
    {
        var items = new List<string> { "a u8", "i8", "u16", "i16", "a string" };
        items.AddRange(valueTypes.Select(name => $"{Article(name)} {name}"));
        return $"{string.Join(", ", items.Take(items.Count - 1))} or {items[^1]}.";
    }

    /// <summary>
    /// How a hole is written to <paramref name="sink"/>, from its type and its width and format; null with the reason when
    /// the language does not take it. A string is text; a <c>u8</c> or <c>u16</c>, and any number written with <c>X</c>, is
    /// unsigned; an <c>i8</c> or <c>i16</c> otherwise signed; a value of the type the sink's <c>Value</c> takes is that
    /// member's, as C# binds a hole to a handler's <c>AppendFormatted</c> (#3376). A width is a number from -127 to 127, as
    /// C#'s alignment: positive right aligns in that many characters, negative left aligns. A format is <c>D</c> or
    /// <c>X</c>, decimal or hexadecimal, with at most two digits, the least number of digits, padded with zeros; a string
    /// and a <c>Value</c>'s value take neither.
    /// </summary>
    public static TextHole? Read(
        NameBinding binding,
        AggregateSyntax sink,
        InterpolationPart hole,
        ResolvedType? type,
        out string? error,
        (long Min, long Max)? provenRange = null)
    {
        error = null;
        var written = ExpressionSourceText.Write(hole.Hole!);
        var name = type is { Symbol: null, IsArray: false } ? type.Name : null;
        if (name == ExpressionTypes.StringType)
        {
            error = hole.Alignment is null && hole.Format is null ? null : $"'{written}' is a string, which takes no width or format: write the text as it should show.";
            return error is null ? new TextHole(TextHoleKind.Text, 0, 0, 10, null, 0) : null;
        }

        if (name is not ("u8" or "i8" or "u16" or "i16"))
        {
            if (type is not null)
            {
                var matched = binding.MatchTextSinkValue(sink, hole.Hole!);
                if (matched.Method is { } method)
                {
                    var spelled = binding.Spell(type);
                    error = hole.Alignment is null && hole.Format is null ? null : $"'{written}' is {Article(spelled)} {spelled}, which takes no width or format: write it as it should show.";
                    return error is null ? new TextHole(TextHoleKind.Value, 0, 0, 10, null, 0, method, matched.TypeArguments) : null;
                }

                if (matched.IsAmbiguous)
                {
                    error = $"'{written}' of type '{binding.Spell(type)}' matches more than one 'Value' method of text sink '{sink.Name}'.";
                    return null;
                }

                if (matched.ConstraintFailure is { } broken)
                {
                    error = binding.ConstraintError(binding, sink, broken);
                    return null;
                }
            }

            error = $"'{written}' is a value of type '{(type is null ? "unknown" : binding.Spell(type))}', which interpolated text does not show: a hole takes {AcceptedHoleTypes(ValueTypeNames(binding, sink))}";
            return null;
        }

        var alignment = hole.Width ?? 0;
        if (hole.Alignment is { } width && hole.Width is not (>= -127 and <= 127))
        {
            error = $"The width '{width}' of '{written}' is no number from -127 to 127: write {{{written},5}} to right-align it in 5 characters, or {{{written},-5}} to left-align it.";
            return null;
        }

        var format = hole.Formatting;
        if (hole.Format is not null && format is null)
        {
            error = $"The format '{hole.Format}' of '{written}' is none interpolated text takes: write D or X, decimal or hexadecimal, with the least number of digits after it, such as {{{written}:D6}} or {{{written}:X2}}.";
            return null;
        }

        var digits = format?.Digits ?? 0;
        var hexadecimal = format?.Hexadecimal == true;
        var signed = name[0] == 'i';
        var bytes = name[1..] == "8" ? 1 : 2;
        IntegerRange.TryGet(name, out var typeMin, out var typeMax);
        var (min, max) = provenRange is { } proven
            && Math.Max(proven.Min, typeMin) is var low
            && Math.Min(proven.Max, typeMax) is var high
            && low <= high
            ? (low, high)
            : ((long)typeMin, (long)typeMax);
        if (hexadecimal)
        {
            var own = signed && min < 0 ? bytes * 2 : DigitCount(max, 16);
            return new TextHole(TextHoleKind.Unsigned, alignment, digits, 16, signed ? "u" + name[1..] : null, Math.Max(Math.Abs(alignment), Math.Max(digits, own)));
        }

        var ownDecimal = DigitCount(Math.Max(Math.Abs(min), Math.Abs(max)), 10);
        var sign = signed && min < 0 ? 1 : 0;
        var total = Math.Max(Math.Abs(alignment), sign + Math.Max(digits, ownDecimal));
        return signed
            ? new TextHole(TextHoleKind.Signed, alignment, digits, 10, null, total)
            : new TextHole(TextHoleKind.Unsigned, alignment, digits, 10, null, total);
    }

    private static int DigitCount(long value, int radix)
    {
        var count = 1;
        while (value >= radix)
        {
            value /= radix;
            count++;
        }

        return count;
    }

    protected override void VisitInterpolatedString(InterpolatedStringSyntax node)
    {
        written.Add(node);
        base.VisitInterpolatedString(node);
    }

    protected override void VisitFunctionCall(FunctionCall node)
    {
        Pass(node, node.Parameters);
        base.VisitFunctionCall(node);
    }

    protected override void VisitQualifiedCall(QualifiedCallSyntax node)
    {
        Pass(node, node.Parameters);
        base.VisitQualifiedCall(node);
    }

    // Text passed to a sink parameter: interpolated text is allowed there, and each part needs the member that writes it.
    // A call no function answers is its own error, which a later stage names: the text it passes is not judged.
    private void Pass(Syntax call, IEnumerable<ExpressionSyntax> arguments)
    {
        var answered = binding.FunctionOf(call).Any();
        foreach (var argument in arguments)
        {
            var value = argument is NamedArgumentSyntax named ? named.Expression : argument;
            if (!answered && value is InterpolatedStringSyntax unjudged)
            {
                passed.Add(unjudged);
                continue;
            }

            if (SinkArgument(binding, call, argument) is not var (sink, _))
            {
                continue;
            }

            if (binding.TypeOf(value) is not { Symbol: null, Name: ExpressionTypes.StringType })
            {
                if (SinkOf(binding.TypeOf(value)) == sink)
                {
                    PassOn(call, argument, arguments, value);
                }

                continue;
            }

            Require(sink, "Begin", value, "every text it takes starts with", "void Begin(...)");
            if (value is not InterpolatedStringSyntax text)
            {
                Require(sink, "Text", value, $"the text '{ExpressionSourceText.Write(value)}' needs", "void Text(string text)");
                continue;
            }

            passed.Add(text);
            foreach (var part in text.Parts)
            {
                if (part.Hole is null)
                {
                    Require(sink, "Text", value, $"the text \"{part.Text}\" needs", "void Text(string text)", part.Span);
                    continue;
                }

                // A hole that is no number, such as an array, a struct's or a type parameter's value, is the value rule's
                // error already unless a Value method of the sink accepts it.
                var type = binding.ArgumentTypeOf(part.Hole);
                if ((binding.ArrayOf(part.Hole) is not null || ValuePositions.IsNoNumber(binding, type))
                    && !binding.MatchTextSinkValue(sink, part.Hole).IsHandled)
                {
                    continue;
                }

                if (Read(binding, sink, part, type, out var error) is not { } hole)
                {
                    errors.Add(Diagnostics.At(part.Span, DiagnosticCodes.InterpolatedText, error!));
                    continue;
                }

                var (member, signature) = hole.Kind switch
                {
                    TextHoleKind.Text => ("Text", "void Text(string text)"),
                    TextHoleKind.Unsigned => ("Unsigned", "void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width)"),
                    TextHoleKind.Signed => ("Signed", "void Signed(i16 value, i8 alignment, u8 digits, u8 width)"),
                    _ => ("Value", $"void Value({type!.Name} value)"),
                };
                Require(sink, member, value, $"'{ExpressionSourceText.Write(part.Hole)}', {(type!.Name == ExpressionTypes.StringType ? "a string" : $"a{(type.Name == "u8" ? "" : "n")} {type.Name}")}{(hole.Radix == 16 ? " in hexadecimal" : "")}, needs", signature, part.Span);
            }
        }
    }

    // A sink passed to a sink parameter instead of text (#3419): a text started once, where a call wrote it, so it is the
    // text of a sink parameter of the function the call stands in, or a sink one of its fields holds, which its holder's
    // Begin started; and a sink parameter passed on goes with the start it was written with, the function's parameters its
    // [text_sink_args] names, unwritten, to those the receiving parameter's names, in order, as Roslyn passes a handler on
    // without constructing it again.
    private void PassOn(Syntax call, ExpressionSyntax argument, IEnumerable<ExpressionSyntax> arguments, ExpressionSyntax value)
    {
        var root = value;
        while (root is MemberAccessSyntax access)
        {
            root = access.Target;
        }

        if (function is null
            || binding.SymbolOf(root)?.Declarations is not [{ Node: ParameterSyntax parameter }]
            || SinkOf(binding, parameter) is null)
        {
            errors.Add(Diagnostics.At(call.Span, DiagnosticCodes.TextSinkDeclaration,
                $"'{ExpressionSourceText.Write(value)}' is no text a call wrote, so nothing started it: pass the text itself, a string or $\"...\", or, in a function that takes text, its text parameter."));
            return;
        }

        // A name that is no parameter is the signature's error (JudgeSignature).
        var named = StartOf(parameter);
        var start = named.Select(name => function.Parameters.FirstOrDefault(each => each.Name == name)).OfType<ParameterSyntax>().ToList();
        if (!ReferenceEquals(root, value) || start.Count != named.Count)
        {
            return;
        }

        var written = (effects ??= LanguageFrontend.BoundEffects(binding.Program, binding)).Of(function).Written;
        foreach (var callee in binding.FunctionOf(call))
        {
            var names = StartOf(binding.ParameterOf(call, callee, argument)!);
            var keeps = names.Count == start.Count && names.Zip(start).All(pair =>
                arguments.FirstOrDefault(each => binding.ParameterOf(call, callee, each)?.Name == pair.First) is { } passed
                && binding.SymbolOf(passed is NamedArgumentSyntax named ? named.Expression : passed)?.Declarations is [{ Node: var declared }]
                && ReferenceEquals(declared, pair.Second)
                && !written.ContainsKey(function.Parameters.IndexOf(pair.Second)));
            if (!keeps)
            {
                errors.Add(Diagnostics.At(call.Span, DiagnosticCodes.TextSinkDeclaration,
                    $"'{parameter.Name}' is the text a call of '{function.Name}' wrote, which started at the {Names(start.Select(each => each.Name))} that call gave '{function.Name}', so it shows only there: pass them on as its {Names(names)}, as '{function.Name}' was given them and without writing them, and choose where the text shows at the call that writes it."));
                return;
            }
        }
    }

    /// <summary>The names a sink parameter's <c>[text_sink_args]</c> gives, as written, in order: the start of its text.</summary>
    public static IReadOnlyList<ExpressionSyntax> StartNames(ParameterSyntax parameter) =>
        parameter.Attributes.Where(attribute => attribute.Name == ArgumentsAttribute).SelectMany(attribute => attribute.Arguments).ToList();

    /// <summary>The parameters a sink parameter's <c>[text_sink_args]</c> names, in order; a name that is no string is the signature's error.</summary>
    public static IReadOnlyList<string> StartOf(ParameterSyntax parameter) =>
        StartNames(parameter).Select(name => (name as ConstantSyntax)?.StringValue).OfType<string>().ToList();

    // 'x', 'y' and 'z'.
    private static string Names(IEnumerable<string> names)
    {
        var quoted = names.Select(name => $"'{name}'").ToList();
        return quoted.Count < 2 ? string.Concat(quoted) : $"{string.Join(", ", quoted.SkipLast(1))} and {quoted[^1]}";
    }

    protected override void VisitFunction(FunctionSyntax node)
    {
        var outer = function;
        function = node;
        base.VisitFunction(node);
        function = outer;
    }

    private void Require(AggregateSyntax sink, string member, ExpressionSyntax text, string need, string signature, SourceSpan? at = null)
    {
        if (!sink.InstanceMethods.Any(method => method.Name == member))
        {
            errors.Add(Diagnostics.At(at ?? text.Span, DiagnosticCodes.TextSinkDeclaration,
                $"Text sink '{sink.Name}' declares no '{member}', which {need}: declare {signature}."));
        }
    }

    // A struct takes the one attribute [text_sink], and an enum the one attribute [opaque].
    private void JudgeAttributes(Syntax type, string name, IReadOnlyList<AttributeSyntax> attributes, string supported)
    {
        foreach (var attribute in attributes.Where(attribute => attribute.Name != supported))
        {
            errors.Add(Diagnostics.At(type.NameSpan, DiagnosticCodes.TextSinkDeclaration,
                $"Type '{name}' has the attribute [{attribute.Name}]. The only supported attribute is [{supported}]."));
        }
    }

    // [text_sink] makes a struct whose one instance the program writes text through.
    private void JudgeAggregate(AggregateSyntax type)
    {
        JudgeAttributes(type, type.Name, type.Attributes, AggregateSyntax.TextSinkAttribute);
        if (type.IsTextSink && (type.IsStatic || type.TypeParameters.Count != 0))
        {
            errors.Add(Diagnostics.At(type.NameSpan, DiagnosticCodes.TextSinkDeclaration,
                $"Text sink '{type.Name}' is {(type.IsStatic ? "static" : "generic")}, but the program writes all its text through one instance of it: declare it as a struct without type parameters."));
        }

        if (type.IsTextSink)
        {
            var seen = new List<(FunctionSyntax Method, ResolvedType Resolved)>();
            foreach (var method in type.InstanceMethods
                .Where(each => each.Name == "Value" && each.IsKeptFor(binding.Target) && each.Parameters is [{ WrittenType: not null }])
                .OrderBy(each => each.Span.Start))
            {
                var parameterType = binding.ParameterTypeOf(method.Parameters[0]);
                var placeholders = binding.TypeParametersOf(method)
                    .Select((symbol, index) => (symbol, Placeholder: new ResolvedType($"#{index}", null)))
                    .ToDictionary(entry => entry.symbol, entry => entry.Placeholder);
                var resolved = placeholders.Count == 0 ? parameterType : parameterType.Substitute(placeholders);
                if (seen.Any(before => before.Resolved.Equals(resolved) && before.Method.VariantTarget() is null && method.VariantTarget() is null))
                {
                    errors.Add(Diagnostics.At(method.Span, DiagnosticCodes.DuplicateMember,
                        $"Struct '{type.Name}' already declares 'Value'; give the method another name."));
                }

                seen.Add((method, resolved));
            }
        }
    }

    // A function takes text through one text sink parameter and returns nothing, so its call stands as a statement, after
    // the calls that write its text; [text_sink_args] goes on that parameter and names, for Begin's values, parameters
    // written before it, as many as Begin takes.
    private void JudgeSignature(FunctionSyntax function)
    {
        var parameters = function.Parameters.ToList();
        var sinks = parameters.Where(parameter => SinkOf(binding, parameter) is not null).ToList();
        if (sinks.Count != 0 && function.Type != "void")
        {
            errors.Add(Diagnostics.At(function.NameSpan, DiagnosticCodes.TextSinkDeclaration,
                $"'{function.Name}' takes text through '{sinks[0].Name}', so it returns nothing: its call stands as a statement, after the calls that write its text. Declare it void."));
        }

        if (sinks.Count > 1)
        {
            errors.Add(Diagnostics.At(function.NameSpan, DiagnosticCodes.TextSinkDeclaration,
                $"'{function.Name}' takes text through '{sinks[0].Name}' and '{sinks[1].Name}', but a call writes one text: take the text through one parameter, and the other text in a call of its own."));
        }

        foreach (var (parameter, index) in parameters.Select((parameter, index) => (parameter, index)))
        {
            var sink = SinkOf(binding, parameter);
            var names = StartNames(parameter);
            if (sink is null)
            {
                foreach (var attribute in parameter.Attributes.Where(attribute => attribute.Name == ArgumentsAttribute))
                {
                    errors.Add(Diagnostics.At(parameter.Span, DiagnosticCodes.TextSinkDeclaration,
                        $"[{ArgumentsAttribute}] goes on a parameter of a text sink type, which '{parameter.Name}' of '{function.Name}' is not."));
                }

                continue;
            }

            foreach (var name in names)
            {
                var named = (name as ConstantSyntax)?.StringValue;
                var before = parameters.Take(index).FirstOrDefault(each => each.Name == named);
                if (before is null || before.IsReceiver)
                {
                    errors.Add(Diagnostics.At(name.Span, DiagnosticCodes.TextSinkDeclaration, before is null
                        ? $"[{ArgumentsAttribute}] names {ExpressionSourceText.Write(name)}, which is no parameter of '{function.Name}' before '{parameter.Name}': name, as strings, the parameters written before the text that Begin takes."
                        : $"[{ArgumentsAttribute}] names {ExpressionSourceText.Write(name)}, the receiver of '{function.Name}', which Begin cannot take: take the value Begin needs as a parameter written before '{parameter.Name}'."));
                }
            }

            if (sink.InstanceMethods.FirstOrDefault(method => method.Name == "Begin") is { } begin && begin.Parameters.Count(each => !each.IsReceiver) is var taken && taken != names.Count)
            {
                errors.Add(Diagnostics.At(parameter.Span, DiagnosticCodes.TextSinkDeclaration,
                    $"Begin of text sink '{sink.Name}' takes {Values(taken)}, but [{ArgumentsAttribute}] on '{parameter.Name}' of '{function.Name}' names {Values(names.Count)}: name, as strings, the parameters written before '{parameter.Name}' whose values Begin takes, in its order."));
            }
        }
    }

    private static string Values(int count) => count switch { 0 => "no value", 1 => "1 value", _ => $"{count} values" };
}

/// <summary>Which member of a text sink writes a part: <c>Text</c>, <c>Unsigned</c>, <c>Signed</c> or <c>Value</c>.</summary>
internal enum TextHoleKind
{
    Text,
    Unsigned,
    Signed,
    Value,
}

/// <summary>
/// How a hole is written (<see cref="InterpolatedText.Read"/>): the member, its alignment, least digits and radix, and,
/// for a signed number shown in hexadecimal, the unsigned type of its width its bits are passed as. A number's
/// <paramref name="Width"/> is the characters of its widest form (#3235, #4036): its alignment's, or its least digits
/// or the digit count of its proven value range (<see cref="ProvenRange"/>) — falling back to its type's full range
/// (3 for a byte and 5 for a word in decimal, 2 and 4 in hexadecimal) — with one more for the sign when a signed decimal
/// range can be negative, whichever is more; a sink that keeps a place for the hole keeps that many.
/// </summary>
internal sealed record TextHole(
    TextHoleKind Kind,
    int Alignment,
    int Digits,
    int Radix,
    string? UnsignedAs,
    int Width,
    FunctionSyntax? ValueMethod = null,
    IReadOnlyList<ResolvedType>? TypeArguments = null);
