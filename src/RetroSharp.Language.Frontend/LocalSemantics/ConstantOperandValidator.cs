using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Rejects a constant zero divisor of <c>/</c> or <c>%</c>, a negative constant count of <c>&lt;&lt;</c> or
/// <c>&gt;&gt;</c>, arithmetic or a comparison with a constant that fits no integer type, and arithmetic of constants that
/// overflows. It runs on the folded program, so a literal, a named constant and a constant expression are all seen as the
/// constant they fold to, an operation the folder could not fold is still there to report, and every target reports the
/// same diagnostic; a constant declaration, which the folder needs as a value, reads the same messages. A call whose value
/// is a constant was folded to it, so it is that constant here too. The message quotes the operation as the source spells
/// it, for the reader, and is placed at the span it carries. A constant that reaches an operand later, through a helper a
/// target substitutes, follows the runtime rules instead; an index it makes constant is <see cref="ExpandedIndexRange"/>'s
/// (#3154). An index the fold made constant is judged by the rule of a constant index
/// (<see cref="ArrayIndexRange.OutsideFolded"/>), at the index as written (#3135), and so is one a pass captured into a
/// local of its own that the fold made a literal, through the element the local records
/// (<see cref="CompilerStorageOrigin.Element"/>, #3155).
/// An error of a body is the body's, as a reference compiler reports an error of a generic body once, at its definition: a
/// copy of the body in a caller, which an expansion makes, does not report again what the body reports for the same
/// operation as written (#3145). An operation stands for the one the author wrote through the nodes it was rebuilt from
/// (<see cref="BinaryExpressionSyntax.With"/>), and the body is the function whose bound declaration holds that one
/// (<see cref="NameBinding.BoundNodeOf"/>). An error only a copy has comes from its call and is the caller's.
/// A body that lowering copies or removes is judged once, where it is written (#3147): a copy of an interface's body is
/// named after the interface's member, so the copies each type takes give one error; a ref method, whose storage each call
/// takes once <see cref="RefReturnLowerer"/> drops it, is among the functions judged here, called or not
/// (<see cref="NameBinding.RefMethods"/>).
/// A local the compiler declared in the function, such as one that stores an argument first to keep source order, is
/// quoted as the construct it holds as written (<see cref="CompilerStorageOrigin.Construct"/>), never by its name (#3148).
/// </summary>
internal static class ConstantOperandValidator
{
    public static IReadOnlyList<Diagnostic> Validate(ProgramSyntax program, NameBinding binding)
    {
        var (written, interfaceBodies) = WrittenOperations.Of(binding);
        var walker = new Walker(StaticMethodSpellings.Build(program), written, interfaceBodies, binding);
        walker.Visit(program);
        return walker.Errors();
    }

    public static ProgramSyntax ValidateOrThrow(ProgramSyntax program, NameBinding binding)
    {
        Diagnostics.ThrowIfAny(Validate(program, binding));

        return program;
    }

    /// <summary>
    /// The message for a <c>/</c> or <c>%</c> by a constant zero; <paramref name="owner"/> reads like <c>function 'Main'</c>.
    /// With <paramref name="locals"/>, a local the compiler declared is written as the construct it holds (#3148).
    /// </summary>
    public static string ZeroDivisorMessage(BinaryExpressionSyntax operation, string owner, StaticMethodSpellings? spellings, Func<string, string?>? locals = null) =>
        $"'{ExpressionSourceText.Write(operation, null, spellings, locals)}' divides by the constant zero in {owner}.";

    /// <summary>The message for a <c>&lt;&lt;</c> or <c>&gt;&gt;</c> by a negative constant count.</summary>
    public static string NegativeShiftCountMessage(BinaryExpressionSyntax operation, int count, string owner, StaticMethodSpellings? spellings, Func<string, string?>? locals = null) =>
        $"'{ExpressionSourceText.Write(operation, null, spellings, locals)}' shifts by the negative constant {count} in {owner}.";

    /// <summary>The message for arithmetic or a comparison with a constant that fits no integer type, which a <c>let</c> rejects too.</summary>
    public static string OutOfRangeOperandMessage(BinaryExpressionSyntax operation, int value, string owner, StaticMethodSpellings? spellings, Func<string, string?>? locals = null) =>
        $"'{ExpressionSourceText.Write(operation, null, spellings, locals)}' in {owner} uses {ExpressionTypes.OutOfRangeConstantText(value)}; use a constant in that range.";

    /// <summary>The message for arithmetic of constants whose result <paramref name="value"/> leaves 32 bits.</summary>
    public static string OverflowMessage(ExpressionSyntax operation, long value, string owner, StaticMethodSpellings? spellings) =>
        $"'{ExpressionSourceText.Write(operation, null, spellings)}' in {owner} gives {ExpressionTypes.OutOfRangeConstantText(value)}; use a constant in that range.";

    // Each operation the bodies of the bound program hold, by reference, with the declaration whose body holds it: a
    // function or method, or an interface member's body, which the bind holds as the method it is (LinkedNodes). Each
    // interface member's body is named as its author writes it, the interface's member. A ref method's body is the storage
    // it names with the ref calls it names resolved (NameBinding.RefMethods), so an operation such a call copies into it is
    // the method's too, and a copy of the method at its own call is a copy of that operation.
    private sealed class WrittenOperations : SyntaxWalker
    {
        private readonly Dictionary<Syntax, Syntax> bodies = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Syntax, (string Interface, string Member)> interfaceBodies = new(ReferenceEqualityComparer.Instance);
        private Syntax? body;

        public static (IReadOnlyDictionary<Syntax, Syntax> Bodies, IReadOnlyDictionary<Syntax, (string Interface, string Member)> InterfaceBodies) Of(NameBinding binding)
        {
            var walker = new WrittenOperations();
            walker.Visit(binding.Program);
            foreach (var method in binding.RefMethods)
            {
                walker.In(binding.BoundNodeOf(method), () => walker.Visit(method.Block));
            }

            return (walker.bodies, walker.interfaceBodies);
        }

        protected override void VisitFunction(FunctionSyntax node) => In(node, () => base.VisitFunction(node));

        protected override void VisitInterface(InterfaceSyntax node)
        {
            foreach (var member in node.Methods.Where(member => member.Body is not null))
            {
                interfaceBodies[member.Body!] = (node.Name, member.Name);
            }

            base.VisitInterface(node);
        }

        protected override void VisitInterfaceMethod(InterfaceMethodSyntax node) => In(node.Body, () => base.VisitInterfaceMethod(node));

        protected override void VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            if (body is not null)
            {
                bodies.TryAdd(node, body);
            }

            base.VisitBinaryExpression(node);
        }

        private void In(Syntax? declaration, Action visit)
        {
            var previous = body;
            body = declaration;
            visit();
            body = previous;
        }
    }

    // A report, with the operation as written it stands for, if any, and whether the function it is in is that
    // operation's body (Native) rather than a copy of it.
    // The operations of bodies it copies, nearest first, are those its operation was rebuilt from that a body holds, past
    // its own origin when it is native: a copy of a copy, such as a ref method's call of another, copies each of them.
    private sealed record Report(Diagnostic Diagnostic, Syntax? Origin, bool Native, IReadOnlyList<Syntax> Copied);

    private sealed class Walker(
        StaticMethodSpellings spellings,
        IReadOnlyDictionary<Syntax, Syntax> written,
        IReadOnlyDictionary<Syntax, (string Interface, string Member)> interfaceBodies,
        NameBinding binding) : SyntaxWalker
    {
        private readonly List<Report> reports = [];
        private string owner = "the program";
        private bool inFunction;
        private FunctionSyntax? function;

        // The construct each local the compiler declared in the function holds, as written, by the local's name.
        private Dictionary<string, string> held = [];

        // Every report but a copy's of an error a body it copies reports too.
        public IReadOnlyList<Diagnostic> Errors()
        {
            var reportedByBody = reports.Where(report => report.Native).Select(report => (report.Diagnostic.Code, report.Origin)).ToHashSet();
            return reports
                .Where(report => !report.Copied.Any(copied => reportedByBody.Contains((report.Diagnostic.Code, copied))))
                .Select(report => report.Diagnostic)
                .ToList();
        }

        protected override void VisitFunction(FunctionSyntax node)
        {
            var (previousOwner, previousInFunction, previousFunction, previousHeld) = (owner, inFunction, function, held);
            (owner, inFunction, function, held) = ($"function '{Written(node)}'", true, node, []);
            base.VisitFunction(node);
            (owner, inFunction, function, held) = (previousOwner, previousInFunction, previousFunction, previousHeld);
        }

        // A function's name as its author writes it: a copy of an interface's body is the interface's member.
        private string Written(FunctionSyntax node) =>
            binding.BoundNodeOf(node) is { } declaration && interfaceBodies.TryGetValue(declaration, out var member)
                ? $"{spellings.TypeName(member.Interface)}.{member.Member}"
                : spellings.Spell(node.Name);

        private string? Held(string name) => held.GetValueOrDefault(name);

        private void Add(BinaryExpressionSyntax operation, Diagnostic diagnostic)
        {
            var bodies = operation.AndRebuiltFrom().Where(written.ContainsKey).ToList();
            var origin = bodies.FirstOrDefault();
            var native = origin is not null && function is not null && ReferenceEquals(written[origin], binding.BoundNodeOf(function));
            reports.Add(new Report(diagnostic, origin, native, native ? bodies.Skip(1).ToList() : bodies));
        }

        // A constant and an enum member are named as the folder names them.
        protected override void VisitConstDeclaration(ConstDeclarationSyntax node) => VisitAs($"constant '{spellings.Variable(node.Name)}'", node.Value);

        protected override void VisitEnum(EnumSyntax node)
        {
            foreach (var member in node.Members.Where(member => member.Value.HasValue))
            {
                VisitAs($"constant '{node.Name}.{member.Name}'", member.Value.Value);
            }
        }

        private void VisitAs(string name, ExpressionSyntax value)
        {
            var previousOwner = owner;
            owner = name;
            Visit(value);
            owner = previousOwner;
        }

        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            // A local a pass declared to hold an element's index, evaluated once, is that index (#3155).
            if (node.CompilerStorage?.Element is { } element && node.Initialization.HasValue)
            {
                JudgeIndex(element, node.Initialization.Value);
            }

            if (inFunction)
            {
                base.VisitDeclaration(node);
                if (node.CompilerStorage is { } origin)
                {
                    held[node.Name] = origin.Construct;
                }

                return;
            }

            var previousOwner = owner;
            owner = $"declaration '{node.Name}'";
            base.VisitDeclaration(node);
            owner = previousOwner;
        }

        protected override void VisitIndexExpression(IndexExpressionSyntax node)
        {
            base.VisitIndexExpression(node);
            JudgeIndex(node, node.Index);
        }

        protected override void VisitIndexLValue(IndexLValue node)
        {
            base.VisitIndexLValue(node);
            JudgeIndex(node, node.Index);
        }

        // An index the fold made a literal is judged by the rule of a constant index at the element the author wrote
        // (ArrayIndexRange.OutsideFolded). Copies of one element that report it alike, such as two expansions of a helper
        // with one argument, are one error (Diagnostics.ThrowIfAny).
        private void JudgeIndex(Syntax element, ExpressionSyntax index)
        {
            if (ArrayIndexRange.OutsideFolded(element, index, binding) is { } error)
            {
                reports.Add(new Report(error, null, false, []));
            }
        }

        protected override void VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            base.VisitBinaryExpression(node);

            // An arithmetic or comparison operand, but not a shift count, must have a type, as it must in a let.
            ExpressionSyntax[] typedOperands = node.Operator.Symbol switch
            {
                "+" or "-" or "*" or "/" or "%" or "&" or "|" or "^" or "==" or "!=" or "<" or "<=" or ">" or ">=" => [node.Left, node.Right],
                "<<" or ">>" => [node.Left],
                _ => [],
            };
            foreach (var operand in typedOperands)
            {
                if (operand is ConstantSyntax && SourceConstants.TryRead(operand, out var wide) && ExpressionTypes.FitsNoIntegerType(wide))
                {
                    Add(node, Diagnostics.At(operand.Span, DiagnosticCodes.ConstantOutOfRange, OutOfRangeOperandMessage(node, wide, owner, spellings, Held)));
                    return;
                }
            }

            // Arithmetic the folder left unfolded because the evaluator finds it overflows: an operation over untyped
            // constants alone, whose value fits no integer type. One over a typed constant computes in its type, as over a
            // variable of that type, and wraps. An operand that overflows itself is no constant.
            if (ConstantEvaluator.Overflow(node, ConstantNames.None) is { } overflow)
            {
                Add(node, Diagnostics.At(node.Span, DiagnosticCodes.ConstantOutOfRange, OverflowMessage(node, overflow, owner, spellings)));
                return;
            }

            if (!SourceConstants.TryRead(node.Right, out var value))
            {
                return;
            }

            switch (node.Operator.Symbol)
            {
                case "/" or "%" when value == 0:
                    Add(node, Diagnostics.At(node.Span, DiagnosticCodes.ConstantOperandOutOfRules, ZeroDivisorMessage(node, owner, spellings, Held)));
                    break;
                case "<<" or ">>" when value < 0:
                    Add(node, Diagnostics.At(node.Span, DiagnosticCodes.ConstantOperandOutOfRules, NegativeShiftCountMessage(node, value, owner, spellings, Held)));
                    break;
            }
        }
    }
}
