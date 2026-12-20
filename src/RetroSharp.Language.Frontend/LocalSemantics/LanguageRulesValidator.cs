using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Rejects what no target can compile, once and alike for every target: a <c>break</c> or <c>continue</c> outside a
/// loop of its function, a function that calls itself, directly or through others and the default values its calls
/// leave to their parameters, a default value that needs itself, an array of structs over the
/// <see cref="MaxStructArrayBytes"/> an index reaches, when its element can be laid out, and a local initializer list with more elements than its array,
/// or with a field its struct does not have, has twice or holds as a whole aggregate or array.
/// It runs on the folded program, so an array length is a literal, and on the program the targets receive, so they
/// compile it without these checks. A message quotes the construct and names its function for the reader, and is
/// placed at the span it carries.
/// </summary>
internal static class LanguageRulesValidator
{
    /// <summary>The bytes an array of structs holds at most: an element is reached through a one-byte offset.</summary>
    private const int MaxStructArrayBytes = 255;

    public static ProgramSyntax ValidateOrThrow(ProgramSyntax program, NameBinding binding)
    {
        var spellings = StaticMethodSpellings.Build(program);
        var walker = new Walker(program, binding, spellings);
        walker.Visit(program);
        Diagnostics.ThrowIfAny(walker.Errors.Concat(RecursionErrors(program, spellings)).ToList());

        return program;
    }

    /// <summary>
    /// The recursion of the program as written, before a lowering copies a helper's body where it is called: a copy of
    /// a body that calls itself holds the call again, so the copying would never end (#3029).
    /// </summary>
    public static void ThrowIfRecursive(ProgramSyntax program) =>
        Diagnostics.ThrowIfAny(RecursionErrors(program, StaticMethodSpellings.Build(program)).ToList());

    // A function keeps its locals and parameters in fixed storage, so a call cannot start while another call of the
    // same function still runs. A default value is evaluated where a call leaves its argument out, so it is a node of
    // the call graph of its own, which that call reaches, and a cycle of defaults alone never finishes expanding. Each
    // cycle is reported once, at the call that returns to its first function, or to its first default when it has no
    // function.
    private static IEnumerable<Diagnostic> RecursionErrors(ProgramSyntax program, StaticMethodSpellings spellings)
    {
        var functions = ProgramFunctions.Of(program).Values.Where(function => !function.IsExtern).ToDictionary(function => function.Name, StringComparer.Ordinal);

        var edges = new Dictionary<CallNode, IReadOnlyList<CallEdge>>();
        foreach (var (name, function) in functions)
        {
            edges[new CallNode(name, null)] = Edges(function.Block);
            foreach (var parameter in function.Parameters.Where(parameter => parameter.DefaultValue.HasValue))
            {
                edges[new CallNode(name, parameter.Name)] = Edges(parameter.DefaultValue.Value);
            }
        }

        var finished = new HashSet<CallNode>();
        var path = new List<CallEdge>();
        var errors = new List<Diagnostic>();
        foreach (var name in functions.Keys)
        {
            Visit(new CallEdge(new CallNode(name, null), null));
        }

        return errors;

        // The nodes each call in the syntax reaches: its function, and the default of each parameter it leaves out,
        // as substitution binds its arguments; a call that binding rejects is reported by its own pass. The first call
        // to a node stands for the others.
        IReadOnlyList<CallEdge> Edges(ISyntax syntax) => ArgumentCapture.CallCollector.Collect(syntax)
            .Where(call => functions.ContainsKey(call.Name))
            .SelectMany(call => Reached(functions[call.Name], call).Select(node => new CallEdge(node, call)))
            .DistinctBy(edge => edge.To)
            .ToList();

        void Visit(CallEdge edge)
        {
            if (finished.Contains(edge.To))
            {
                return;
            }

            var onPath = path.FindIndex(entered => entered.To == edge.To);
            if (onPath >= 0)
            {
                // The edge into each node of the cycle: the one that closes it into its first, the path's into the others.
                var cycle = path.Skip(onPath).Select((entered, index) => index == 0 ? edge : entered).ToList();
                var first = Math.Max(cycle.FindIndex(entered => entered.To.Parameter is null), 0);
                var ordered = cycle.Skip(first).Concat(cycle.Take(first)).ToList();
                errors.Add(Diagnostics.At(
                    ordered[0].Call!.Span,
                    DiagnosticCodes.RecursiveFunction,
                    RecursionMessage(ordered.Select(entered => entered.To).ToList(), spellings)));
                return;
            }

            path.Add(edge);
            foreach (var next in edges[edge.To])
            {
                Visit(next);
            }

            path.RemoveAt(path.Count - 1);
            finished.Add(edge.To);
        }
    }

    private static IEnumerable<CallNode> Reached(FunctionSyntax callee, FunctionCall call)
    {
        yield return new CallNode(callee.Name, null);
        if (ParameterSubstitution.TryBindSuppliedArguments(callee, call, out _) is not { } supplied)
        {
            yield break;
        }

        foreach (var parameter in callee.Parameters.Where(parameter => parameter.DefaultValue.HasValue && !supplied.ContainsKey(parameter.Name)))
        {
            yield return new CallNode(callee.Name, parameter.Name);
        }
    }

    private static string RecursionMessage(IReadOnlyList<CallNode> cycle, StaticMethodSpellings spellings)
    {
        var through = cycle.Count == 1 ? "" : $" through {string.Join(", ", cycle.Skip(1).Select(Spell))}";
        return cycle[0].Parameter is null
            ? $"Function '{spellings.Spell(cycle[0].Function)}' calls itself{through}; a function keeps its locals and parameters in fixed storage, which a call that has not returned would lose, so write the repetition as a loop."
            : $"The default value of '{cycle[0].Parameter}' of '{spellings.Spell(cycle[0].Function)}' needs itself{through}; a default value is evaluated where a call leaves its argument out, so pass the argument in the call that leaves it out.";

        string Spell(CallNode node) => node.Parameter is null
            ? $"'{spellings.Spell(node.Function)}'"
            : $"the default value of '{node.Parameter}' of '{spellings.Spell(node.Function)}'";
    }

    // A function of the call graph, or the default value of one of its parameters.
    private readonly record struct CallNode(string Function, string? Parameter);

    // A node, and the call that reaches it: none for a function the walk starts at.
    private readonly record struct CallEdge(CallNode To, FunctionCall? Call);

    private sealed class Walker(ProgramSyntax program, NameBinding binding, StaticMethodSpellings spellings) : SyntaxWalker
    {
        private readonly IReadOnlyDictionary<string, StructSyntax> structs = program.Structs
            .GroupBy(structure => structure.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        private StructInitializerRules? initializerRules;

        private string? function;
        private int loops;

        public List<Diagnostic> Errors { get; } = [];

        protected override void VisitFunction(FunctionSyntax node)
        {
            (function, loops) = (spellings.Spell(node.Name), 0);
            base.VisitFunction(node);
            function = null;
        }

        protected override void VisitWhile(WhileSyntax node) => InLoop(() => base.VisitWhile(node));

        protected override void VisitDoWhile(DoWhileSyntax node) => InLoop(() => base.VisitDoWhile(node));

        protected override void VisitFor(ForSyntax node) => InLoop(() => base.VisitFor(node));

        protected override void VisitRangeFor(RangeForSyntax node) => InLoop(() => base.VisitRangeFor(node));

        protected override void VisitBreak(BreakSyntax node) => RequireLoop(
            node.Span,
            "break",
            "leaves the innermost while, do or for loop, so move it into one, or use 'return' to leave the function");

        protected override void VisitContinue(ContinueSyntax node) => RequireLoop(
            node.Span,
            "continue",
            "starts the next pass of the innermost while, do or for loop, so move it into one, or use 'return' to leave the function");

        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            base.VisitDeclaration(node);
            CheckStructArrays(node.Span, node.Name, node.Type, node.ArrayLength);
            if (function is not null && !node.IsTransient && node.Initialization.HasValue)
            {
                CheckInitializer(node, node.Initialization.Value);
            }
        }

        private int Scalar(string type) =>
            ConstantFolder.ScalarSize(type, binding) ?? throw new InternalCompilerError($"Field type '{type}' was checked before it was laid out.");

        // An array of structs, declared or held as a field of a declared struct at any depth.
        private void CheckStructArrays(SourceSpan at, string name, string type, Maybe<ExpressionSyntax> arrayLength)
        {
            if (!structs.TryGetValue(type, out var structure))
            {
                return;
            }

            if (arrayLength.HasValue)
            {
                // An element the shared layout refuses fails where it is laid out, naming the field to change first. The
                // array's bytes are those the back ends reach its elements by: the stride of the lowered element.
                if (StructElementLayout.Refusal(structure, structs) is null
                    && SourceConstants.TryReadLiteral(arrayLength.Value, out var length)
                    && length * StructElementLayout.Of(structure, structs, Scalar).Stride is var bytes and > MaxStructArrayBytes)
                {
                    var place = function is null ? "" : $" in function '{function}'";
                    Errors.Add(Diagnostics.At(at, DiagnosticCodes.StructArrayTooLarge, $"Struct array '{name}'{place} takes {bytes} bytes, but an element of an array of structs is reached through a one-byte offset, so the array holds at most {MaxStructArrayBytes} bytes; shorten it or split it into smaller arrays."));
                }

                return;
            }

            foreach (var field in structure.Fields)
            {
                CheckStructArrays(at, $"{name}.{field.Name}", field.Type, field.ArrayLength);
            }
        }

        private void InLoop(Action visit)
        {
            loops++;
            visit();
            loops--;
        }

        private void RequireLoop(SourceSpan at, string keyword, string meaning)
        {
            if (loops == 0)
            {
                Errors.Add(Diagnostics.At(at, DiagnosticCodes.JumpOutsideLoop, $"'{keyword}' in function '{function}' is not inside a loop; '{keyword}' {meaning}."));
            }
        }

        private void CheckInitializer(DeclarationSyntax declaration, ExpressionSyntax initialization)
        {
            var structure = structs.GetValueOrDefault(declaration.Type);
            if (!declaration.ArrayLength.HasValue)
            {
                if (structure is not null)
                {
                    CheckStructInitializer(declaration, structure, initialization, element: null);
                }

                return;
            }

            // A value of another kind is a target's to compile or refuse.
            if (initialization is not ArrayInitializerSyntax array)
            {
                return;
            }

            if (SourceConstants.TryReadLiteral(declaration.ArrayLength.Value, out var length) && array.Elements.Count > length)
            {
                Errors.Add(Diagnostics.At(array.Span, DiagnosticCodes.ArrayInitializerTooLong, $"Array initializer for '{spellings.Variable(declaration.Name)}' in function '{function}' has {array.Elements.Count} element(s), but the array length is {length}; remove elements or lengthen the array."));
            }

            if (structure is null)
            {
                return;
            }

            for (var index = 0; index < array.Elements.Count; index++)
            {
                CheckStructInitializer(declaration, structure, array.Elements[index], index);
            }
        }

        private void CheckStructInitializer(DeclarationSyntax declaration, StructSyntax structure, ExpressionSyntax initialization, int? element)
        {
            var subject = element is { } index
                ? $"Element {index} of the initializer for struct array '{spellings.Variable(declaration.Name)}' in function '{function}'"
                : $"Struct initializer for '{spellings.Variable(declaration.Name)}' in function '{function}'";
            if (initialization is StructInitializerSyntax initializer)
            {
                Errors.AddRange((initializerRules ??= new StructInitializerRules(structs))
                    .Errors(structure, initializer, subject, "after the declaration"));
            }
        }
    }
}
