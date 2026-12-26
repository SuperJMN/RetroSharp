namespace RetroSharp.Sdk;

using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.Parser;

internal sealed partial class FunctionLowering
{
    private BlockLabel exit = new("return");
    private readonly Stack<(BlockLabel Step, BlockLabel End)> loops = [];

    private void Place(BlockLabel target)
    {
        if (code.LastOrDefault() is Instruction.Jump jump && jump.Target == target)
        {
            code.RemoveAt(code.Count - 1);
        }
        code.Add(new Instruction.Start(target));
    }

    private void Block(BlockSyntax block, bool nested = true, ForSyntax? loop = null)
    {
        locals.Push(new(StringComparer.Ordinal));
        if (nested)
        {
            code.Add(new Instruction.OpenScope(loop));
        }
        ScalarValue[]? retained = null;
        for (var i = 0; i < block.Statements.Count; ++i)
        {
            var statement = block.Statements[i];
            // The evaluated arguments precede the group of child blocks. Target
            // lowering needs that grouping while consuming the lowered children.
            var start = block is TextSinkCallSyntax sink && statement == sink.Begin ? sink : null;
            if (start is not null)
            {
                code.Add(new Instruction.TextSink(start));
            }
            if (LanguageFrontend.IsElementIndexCapture(statement, out var capture) &&
                LanguageFrontend.InPlaceElementIndex(capture, block.Statements.Skip(i + 1).ToList(), functions) is { } path &&
                LocalNamed(path) is { } source && source.Type == capture.Type)
            {
                locals.Peek().Add(capture.Name, source);
                code.Add(new Instruction.Alias(capture.Name, path));
                continue;
            }
            var first = code.Count;
            Statement(statement);
            if (start is not null)
            {
                // Parts may borrow the opening block's runtime arguments, even
                // after other calls and nested groups have reused their registers.
                retained = code.Skip(first).OfType<Instruction.Primitive>()
                    .SelectMany(call => call.Inputs).Distinct().ToArray();
            }
            if (CompiledCodeWalker.Ends(statement))
            {
                break;
            }
        }
        if (retained is not null)
        {
            code.Add(new Instruction.EndText(retained));
        }
        locals.Pop();
        if (nested)
        {
            code.Add(new Instruction.Leave());
        }
    }

    private void Declare(DeclarationSyntax declaration)
    {
        var type = declaration.Type;
        var locations = new Dictionary<string, ScalarLocation>(StringComparer.Ordinal);
        Fields(declaration.Name, type, declaration.ArrayLength);
        var array = declaration.ArrayLength.HasValue;
        var layout = array && declaration.Initialization.HasValue
            ? declaration.With(initialization: Maybe<ExpressionSyntax>.None)
            : declaration;
        code.Add(new Instruction.Declare(layout, locations));
        if (!locations.TryGetValue(declaration.Name, out var location))
        {
            foreach (var field in locations)
            {
                locals.Peek().Add(field.Key, field.Value);
            }
            // Struct declarations retain their source initializer for the
            // normal declaration diagnostic. Valid ones already have separate stores.
            if (array && declaration.Initialization.HasValue)
            {
                InitializeArray(declaration, (ArrayInitializerSyntax)declaration.Initialization.Value, locations);
            }
            return;
        }
        if (declaration.Initialization.HasValue)
        {
            var initializer = declaration.Initialization.Value;
            ValidateNarrowing(initializer, type);
            code.Add(new Instruction.Write(location, Value(initializer, type)));
        }
        else if (declaration.CompilerStorage?.AssignedBeforeRead != true)
        {
            code.Add(new Instruction.Write(location, new ScalarValue(type, 0)));
        }
        locals.Peek().Add(declaration.Name, location);

        void Fields(string name, string fieldType, Maybe<ExpressionSyntax> length, StructArrayLayout? arrayLayout = null, bool independent = true)
        {
            if (length.HasValue)
            {
                var count = declarations.ArrayLength(length.Value, name);
                if (declarations.Structs.TryGetValue(fieldType, out var item))
                {
                    var itemLayout = declarations.ElementLayout(item);
                    arrayLayout = new StructArrayLayout(itemLayout.Stride, itemLayout.Offsets);
                }
                for (var index = 0; index < count; ++index)
                {
                    Fields(LocalDeclarations.IndexedElementName(name, index), fieldType, Maybe<ExpressionSyntax>.None, arrayLayout, false);
                }
                return;
            }
            if (LocalStorageTypes.IsByteBackedLocalType(fieldType, declarations.Enums))
            {
                requireScalar?.Invoke(declaration.Span, fieldType);
                locations.Add(name, new ScalarLocation(null, fieldType, arrayLayout) { Independent = independent, DeclarationRoot = declaration.Name });
                return;
            }
            if (!declarations.Structs.TryGetValue(fieldType, out var aggregate))
            {
                throw declarations.UnstorableType(declaration.ArrayLength.HasValue ? "array" : "local", declaration);
            }
            independent &= !aggregate.ExplicitSize.HasValue;
            foreach (var field in aggregate.Fields)
            {
                Fields(name + "." + string.Join('.', field.Path), field.Type, field.ArrayLength, arrayLayout, independent);
            }
        }
    }

    private void InitializeArray(DeclarationSyntax declaration, ArrayInitializerSyntax initializer,
        IReadOnlyDictionary<string, ScalarLocation> locations)
    {
        var fields = declarations.Structs.TryGetValue(declaration.Type, out var structure)
            ? declarations.ElementLayout(structure).Fields.Select(field => field.Path).ToArray()
            : [];
        for (var i = 0; i < initializer.Elements.Count; ++i)
        {
            var element = LocalDeclarations.IndexedElementName(declaration.Name, i);
            var expression = initializer.Elements[i];
            if (expression is StructInitializerSyntax aggregate)
            {
                var values = aggregate.Fields.ToDictionary(field => field.Name, field => field.Expression);
                foreach (var field in fields)
                {
                    if (values.TryGetValue(field, out var value))
                    {
                        Initialize(locations[element + "." + field], value);
                    }
                }
            }
            else if (structure is not null)
            {
                throw declarations.InvalidStructElement(declaration, i, expression);
            }
            else
            {
                Initialize(locations[element], expression);
            }
        }

        void Initialize(ScalarLocation field, ExpressionSyntax expression)
        {
            ValidateNarrowing(expression, field.Type);
            code.Add(new Instruction.Write(field, Value(expression, field.Type)));
        }
    }

    private void Statement(StatementSyntax statement)
    {
        var branch = CompiledCodeWalker.EntersBranch(statement);
        if (branch)
        {
            code.Add(new Instruction.EnterBranch());
        }
        LowerStatement(statement);
        if (branch)
        {
            code.Add(new Instruction.Leave());
        }
    }

    private void LowerStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case DeclarationSyntax declaration:
                Declare(declaration);
                return;
            case TransientReleaseSyntax:
                // A captured index has a normal typed location here. Liveness
                // ends it on each path at its last use, including early exits.
                return;
            case ExpressionStatementSyntax expression:
                Execute(expression.Expression);
                return;
            case BlockSyntax block:
                Block(block);
                return;
            case ReturnSyntax { Expression.HasNoValue: true }:
                code.Add(new Instruction.Jump(exit));
                return;
            case BreakSyntax:
                code.Add(new Instruction.Jump(loops.Peek().End));
                return;
            case ContinueSyntax:
                code.Add(new Instruction.Jump(loops.Peek().Step));
                return;
            case IfElseSyntax branch:
                if (LanguageFrontend.ConstantCondition(branch.Condition) is { } taken)
                {
                    if (taken)
                    {
                        Block(branch.ThenBlock);
                    }
                    else if (branch.ElseBlock.HasValue)
                    {
                        Block(branch.ElseBlock.Value);
                    }
                    return;
                }
                var other = new BlockLabel("if_false");
                Condition(branch.Condition, false, other);
                Block(branch.ThenBlock);
                if (branch.ElseBlock.HasValue)
                {
                    var end = new BlockLabel("if_end");
                    if (!CompiledCodeWalker.Ends(branch.ThenBlock))
                    {
                        code.Add(new Instruction.Jump(end));
                    }
                    Place(other);
                    Block(branch.ElseBlock.Value);
                    Place(end);
                }
                else
                {
                    Place(other);
                }
                return;
            case WhileSyntax loop:
                if (LanguageFrontend.ConstantCondition(loop.Condition) != false)
                {
                    Loop(loop.Body, loop.Condition, null, false);
                }
                return;
            case DoWhileSyntax loop:
                Loop(loop.Body, loop.Condition, null, true);
                return;
            case ForSyntax loop:
                code.Add(new Instruction.OpenScope());
                locals.Push(new(StringComparer.Ordinal));
                if (loop.Initializer.HasValue)
                {
                    Statement(loop.Initializer.Value);
                }
                Loop(loop.Body, loop.Condition.HasValue ? loop.Condition.Value : null,
                    loop.Increment.HasValue ? loop.Increment.Value : null, false, loop);
                locals.Pop();
                code.Add(new Instruction.Leave());
                return;
            default:
                throw new InternalCompilerError($"Unexpected bound statement {statement.GetType().Name}.");
        }
    }

    private void Loop(BlockSyntax body, ExpressionSyntax? test, ExpressionSyntax? increment, bool testAtEnd, ForSyntax? forLoop = null)
    {
        var head = new BlockLabel("loop_start", opensLoop: true);
        var end = new BlockLabel("loop_end", closesLoop: true);
        // A continue reaches the increment, if any, then the back-edge test.
        // The first test stays outside the loop so its initial values are known.
        var constant = test is null ? true : LanguageFrontend.ConstantCondition(test);
        var step = constant != true || increment is not null ? new BlockLabel("loop_step") : head;
        bool shared = false;
        if (!testAtEnd && constant != true)
        {
            var guard = code.Count;
            Condition(test!, false, end);
            // Do not duplicate a complete decision tree at both ends.
            // A shared test also keeps a single entry for invariant offsets.
            shared = constant is null && code.Skip(guard).OfType<Instruction.Branch>().Skip(1).Any();
            if (shared) code.Insert(guard, new Instruction.Start(head));
        }
        if (!shared) Place(head);

        loops.Push((step, end));
        Block(body, loop: forLoop);
        loops.Pop();

        if (step != head)
        {
            Place(step);
        }
        if (increment is not null)
        {
            Execute(increment);
        }
        if (constant is null && !shared)
        {
            Condition(test!, true, head);
        }
        else if (shared || constant == true)
        {
            code.Add(new Instruction.Jump(head));
        }
        Place(end);
    }

    private ScalarValue Select(ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse, string type)
    {
        if (LanguageFrontend.ConstantCondition(condition) is { } known)
        {
            return Value(known ? whenTrue : whenFalse, type);
        }
        var other = new BlockLabel("select_false");
        var end = new BlockLabel("select_end");
        var result = new ScalarValue(type);
        int start = code.Count;
        Condition(condition, false, other);
        // Keep a single unsigned byte test as data. A short circuit may
        // also reach the false edge, in which case both paths must stay.
        if (!result.Word && whenTrue is ConstantSyntax { Value: "1" } && whenFalse is ConstantSyntax { Value: "0" } &&
            code[^1] is Instruction.Branch { Left: { Word: false, Signed: false }, Right.Signed: false } test &&
            test.Target == other && code.FindIndex(start, op => op is Instruction.Branch b && b.Target == other ||
                op is Instruction.Jump j && j.Target == other) == code.Count - 1)
        {
            code[^1] = new Instruction.Predicate(test.Left, test.Test, test.Right, test.When, result);
            return result;
        }
        code.Add(new Instruction.Supply(Value(whenTrue, type), result));
        code.Add(new Instruction.Jump(end));
        Place(other);
        code.Add(new Instruction.Supply(Value(whenFalse, type), result));
        Place(end);
        code.Add(new Instruction.Join(result));
        return result;
    }

    private void Condition(ExpressionSyntax expression, bool when, BlockLabel target)
    {
        var resolved = Operands.WithFixedAnswer(expression);
        switch (resolved)
        {
            case FunctionCall call when TableLabel(call.Name) is null &&
                functions.TryGetValue(call.Name, out var function) &&
                function is { IsExtern: false, Type: "bool", Block.Statements: [ReturnSyntax { Expression.HasValue: true }] }
                && program.SharedBodyPlan.Of(function, call) is null:
                code.Add(new Instruction.Enter(call, function, false));
                var returned = LanguageFrontend.ExpandValueHelper(function, call, functions, storage.Spell);
                Condition(returned, when, target);
                code.Add(new Instruction.Leave());
                return;
            case BoundArgumentsExpressionSyntax or TransientCaptureExpressionSyntax:
                // A condition consumes control flow directly even when
                // the expression must evaluate a helper's arguments first.
                WithBindings(resolved, value => Condition(value, when, target));
                return;
            case UnaryExpressionSyntax { OperatorSymbol: "!" } negation:
                Condition(negation.Operand, !when, target);
                return;
            case BinaryExpressionSyntax binary when binary.Operator.Symbol is "&&" or "||":
                var shortCircuit = binary.Operator.Symbol == "||";
                if (LanguageFrontend.ConstantCondition(binary.Left) is { } known)
                {
                    if (known != shortCircuit)
                    {
                        Condition(binary.Right, when, target);
                        return;
                    }
                    if (known == when)
                    {
                        code.Add(new Instruction.Jump(target));
                    }
                    return;
                }
                var skip = shortCircuit == when ? target : new BlockLabel(shortCircuit ? "or_true" : "and_false");
                Condition(binary.Left, shortCircuit, skip);
                Condition(binary.Right, when, target);
                if (skip != target)
                {
                    Place(skip);
                }
                return;
            case BinaryExpressionSyntax comparison when LanguageFrontend.IsComparisonOperator(comparison.Operator.Symbol):
                Comparison(comparison, when, target);
                return;
        }

        var type = Operands.TypeOf(expression) is "i16" or "u16" ? "u16" : "u8";
        var value = Value(expression, type);
        code.Add(new Instruction.Branch(value, Relation.Equal, new ScalarValue(type, 0), !when, target));
    }

    private void Comparison(BinaryExpressionSyntax comparison, bool when, BlockLabel target)
    {
        var word = Operands.IsWordComparison(comparison);
        var mixed = Operands.SignedWordOperand(comparison);
        var signed = Operands.IsSignedComparison(comparison);
        ScalarValue Side(ExpressionSyntax operand, bool left)
        {
            var sign = mixed is null ? signed : mixed == left;
            return word
                ? Value(Operands.ByteComparand(comparison, operand), sign ? "i16" : "u16")
                : Value(operand, sign ? "i8" : "u8");
        }

        var a = Side(comparison.Left, true);
        var b = Side(comparison.Right, false);

        // Both effects have run in source order. Only the computed values can change sides.
        var op = comparison.Operator.Symbol;
        if (op is ">" or "<=")
        {
            (a, b) = (b, a);
        }
        var relation = op is "==" or "!=" ? Relation.Equal : Relation.Less;
        code.Add(new Instruction.Branch(a, relation, b, op is "!=" or ">=" or "<=" ? !when : when, target));
    }
}
