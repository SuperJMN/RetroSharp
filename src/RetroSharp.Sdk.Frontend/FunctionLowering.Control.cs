namespace RetroSharp.Sdk;

using CSharpFunctionalExtensions;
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

    private bool Block(BlockSyntax block, bool nested = true, ForSyntax? loop = null)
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
            if (!Statement(statement))
            {
                return false;
            }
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
        return true;
    }

    private bool Declare(DeclarationSyntax declaration)
    {
        if (declaration.IsRefLocal || declaration.IsConstArray)
        {
            return false;
        }

        var type = declaration.Type;
        var locations = new Dictionary<string, ScalarLocation>(StringComparer.Ordinal);
        if (!Fields(declaration.Name, type, declaration.ArrayLength))
        {
            return false;
        }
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
            return !array || !declaration.Initialization.HasValue ||
                declaration.Initialization.Value is ArrayInitializerSyntax elements &&
                InitializeArray(declaration, elements, locations);
        }
        if (declaration.Initialization.HasValue)
        {
            var initializer = declaration.Initialization.Value;
            ValidateNarrowing(initializer, type);
            if (Value(initializer, type) is not { } value)
            {
                return false;
            }
            code.Add(new Instruction.Write(location, value));
        }
        else if (declaration.CompilerStorage?.AssignedBeforeRead != true)
        {
            code.Add(new Instruction.Write(location, new ScalarValue(type, 0)));
        }
        locals.Peek().Add(declaration.Name, location);
        return true;

        bool Fields(string name, string fieldType, Maybe<ExpressionSyntax> length)
        {
            if (length.HasValue)
            {
                var count = declarations.ArrayLength(length.Value, name);
                for (var index = 0; index < count; ++index)
                {
                    if (!Fields(LocalDeclarations.IndexedElementName(name, index), fieldType, Maybe<ExpressionSyntax>.None))
                    {
                        return false;
                    }
                }
                return true;
            }
            if (LocalStorageTypes.IsByteBackedLocalType(fieldType, enums))
            {
                locations.Add(name, new ScalarLocation(null, fieldType));
                return true;
            }
            return declarations.Structs.TryGetValue(fieldType, out var aggregate) &&
                aggregate.Fields.All(field => Fields(name + "." + string.Join('.', field.Path), field.Type, field.ArrayLength));
        }
    }

    private bool InitializeArray(DeclarationSyntax declaration, ArrayInitializerSyntax initializer,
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
                    if (values.TryGetValue(field, out var value) && !Initialize(locations[element + "." + field], value))
                    {
                        return false;
                    }
                }
            }
            else if (!Initialize(locations[element], expression))
            {
                return false;
            }
        }
        return true;

        bool Initialize(ScalarLocation field, ExpressionSyntax expression)
        {
            ValidateNarrowing(expression, field.Type);
            if (Value(expression, field.Type) is not { } value)
            {
                return false;
            }
            code.Add(new Instruction.Write(field, value));
            return true;
        }
    }

    private bool Statement(StatementSyntax statement)
    {
        if (!CompiledCodeWalker.EntersBranch(statement))
        {
            return LowerStatement(statement);
        }
        code.Add(new Instruction.EnterBranch());
        var accepted = LowerStatement(statement);
        code.Add(new Instruction.Leave());
        return accepted;
    }

    private bool LowerStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case DeclarationSyntax declaration:
                return Declare(declaration);
            case TransientReleaseSyntax:
                // A captured index has a normal typed location here. Liveness
                // ends it on each path at its last use, including early exits.
                return true;
            case ExpressionStatementSyntax expression:
                return Execute(expression.Expression);
            case BlockSyntax block:
                return Block(block);
            case ReturnSyntax { Expression.HasNoValue: true }:
                code.Add(new Instruction.Jump(exit));
                return true;
            case BreakSyntax:
                code.Add(new Instruction.Jump(loops.Peek().End));
                return true;
            case ContinueSyntax:
                code.Add(new Instruction.Jump(loops.Peek().Step));
                return true;
            case IfElseSyntax branch:
                if (LanguageFrontend.ConstantCondition(branch.Condition) is { } taken)
                {
                    return taken ? Block(branch.ThenBlock) : !branch.ElseBlock.HasValue || Block(branch.ElseBlock.Value);
                }
                var other = new BlockLabel("if_false");
                if (!Condition(branch.Condition, false, other) || !Block(branch.ThenBlock))
                {
                    return false;
                }

                if (branch.ElseBlock.HasValue)
                {
                    var end = new BlockLabel("if_end");
                    if (!CompiledCodeWalker.Ends(branch.ThenBlock))
                    {
                        code.Add(new Instruction.Jump(end));
                    }
                    Place(other);
                    if (!Block(branch.ElseBlock.Value))
                    {
                        return false;
                    }
                    Place(end);
                }
                else
                {
                    Place(other);
                }
                return true;
            case WhileSyntax loop:
                return LanguageFrontend.ConstantCondition(loop.Condition) == false ||
                    Loop(loop.Body, loop.Condition, null, false);
            case DoWhileSyntax loop:
                return Loop(loop.Body, loop.Condition, null, true);
            case ForSyntax loop:
                code.Add(new Instruction.OpenScope());
                locals.Push(new(StringComparer.Ordinal));
                var accepted = (!loop.Initializer.HasValue || Statement(loop.Initializer.Value))
                    && Loop(loop.Body, loop.Condition.HasValue ? loop.Condition.Value : null,
                        loop.Increment.HasValue ? loop.Increment.Value : null, false, loop);
                locals.Pop();
                code.Add(new Instruction.Leave());
                return accepted;
            default:
                return false;
        }
    }

    private bool Loop(BlockSyntax body, ExpressionSyntax? test, ExpressionSyntax? increment, bool testAtEnd, ForSyntax? forLoop = null)
    {
        var head = new BlockLabel("loop_start");
        var end = new BlockLabel("loop_end");
        var step = testAtEnd || increment is not null ? new BlockLabel("loop_step") : head;
        Place(head);
        if (!testAtEnd && test is not null && !Condition(test, false, end))
        {
            return false;
        }

        loops.Push((step, end));
        if (!Block(body, loop: forLoop))
        {
            return false;
        }
        loops.Pop();

        if (step != head)
        {
            Place(step);
        }
        if (increment is not null && !Execute(increment))
        {
            return false;
        }
        if (testAtEnd)
        {
            if (!Condition(test!, true, head))
            {
                return false;
            }
        }
        else
        {
            code.Add(new Instruction.Jump(head));
        }
        Place(end);
        return true;
    }

    private ScalarValue? Select(ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse, string type)
    {
        if (LanguageFrontend.ConstantCondition(condition) is { } known)
        {
            return Value(known ? whenTrue : whenFalse, type);
        }
        var other = new BlockLabel("select_false");
        var end = new BlockLabel("select_end");
        var result = new ScalarValue(type);
        if (!Condition(condition, false, other) || Value(whenTrue, type) is not { } yes)
        {
            return null;
        }
        code.Add(new Instruction.Supply(yes, result));
        code.Add(new Instruction.Jump(end));
        Place(other);
        if (Value(whenFalse, type) is not { } no)
        {
            return null;
        }
        code.Add(new Instruction.Supply(no, result));
        Place(end);
        code.Add(new Instruction.Join(result));
        return result;
    }

    private bool Condition(ExpressionSyntax expression, bool when, BlockLabel target)
    {
        switch (Operands.WithFixedAnswer(expression))
        {
            case FunctionCall call when tableLabel(call.Name) is null &&
                functions.TryGetValue(call.Name, out var function) &&
                function is { IsExtern: false, Type: "bool", Block.Statements: [ReturnSyntax { Expression.HasValue: true }] }
                && shared.Of(function, call) is null:
                code.Add(new Instruction.Enter(call, function, false));
                var returned = LanguageFrontend.ExpandValueHelper(function, call, functions, spell);
                var accepted = Condition(returned, when, target);
                code.Add(new Instruction.Leave());
                return accepted;
            case UnaryExpressionSyntax { OperatorSymbol: "!" } negation:
                return Condition(negation.Operand, !when, target);
            case BinaryExpressionSyntax binary when binary.Operator.Symbol is "&&" or "||":
                var shortCircuit = binary.Operator.Symbol == "||";
                if (LanguageFrontend.ConstantCondition(binary.Left) is { } known)
                {
                    if (known != shortCircuit)
                    {
                        return Condition(binary.Right, when, target);
                    }
                    if (known == when)
                    {
                        code.Add(new Instruction.Jump(target));
                    }
                    return true;
                }
                var skip = shortCircuit == when ? target : new BlockLabel(shortCircuit ? "or_true" : "and_false");
                if (!Condition(binary.Left, shortCircuit, skip) || !Condition(binary.Right, when, target))
                {
                    return false;
                }
                if (skip != target)
                {
                    Place(skip);
                }
                return true;
            case BinaryExpressionSyntax comparison when LanguageFrontend.IsComparisonOperator(comparison.Operator.Symbol):
                return Comparison(comparison, when, target);
        }

        var type = Operands.TypeOf(expression) is "i16" or "u16" ? "u16" : "u8";
        if (Value(expression, type) is not { } value)
        {
            return false;
        }
        code.Add(new Instruction.Branch(value, Relation.Equal, new ScalarValue(type, 0), !when, target));
        return true;
    }

    private bool Comparison(BinaryExpressionSyntax comparison, bool when, BlockLabel target)
    {
        var word = Operands.IsWordComparison(comparison);
        var mixed = Operands.SignedWordOperand(comparison);
        var signed = Operands.IsSignedComparison(comparison);
        ScalarValue? Side(ExpressionSyntax operand, bool left)
        {
            var sign = mixed is null ? signed : mixed == left;
            return word
                ? Value(Operands.ByteComparand(comparison, operand), sign ? "i16" : "u16")
                : Value(operand, sign ? "i8" : "u8");
        }

        if (Side(comparison.Left, true) is not { } a || Side(comparison.Right, false) is not { } b)
        {
            return false;
        }

        // Both effects have run in source order. Only the computed values can change sides.
        var op = comparison.Operator.Symbol;
        if (op is ">" or "<=")
        {
            (a, b) = (b, a);
        }
        var relation = op is "==" or "!=" ? Relation.Equal : Relation.Less;
        code.Add(new Instruction.Branch(a, relation, b, op is "!=" or ">=" or "<=" ? !when : when, target));
        return true;
    }
}
