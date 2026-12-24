namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using static RetroSharp.Sdk.LocalStorageTypes;

// During migration only accept a complete body. Building the instruction list neither
// allocates target storage nor writes code, so a rejected body has no partial emission.
internal sealed class FunctionLowering(
    ProgramFunctions functions,
    SharedBodyPlan shared,
    OperandTypes operands,
    LocalStorageAccess storage,
    LocalScopes scopes,
    Action<ExpressionSyntax, string> validateNarrowing)
{
    private readonly List<Instruction> code = [];
    private readonly Stack<Dictionary<string, ScalarValue>> arguments = [];

    public IReadOnlyList<Instruction>? Lower(BlockSyntax body)
    {
        foreach (var statement in body.Statements)
        {
            if (statement is not ExpressionStatementSyntax expression || !Execute(expression.Expression))
            {
                return null;
            }
        }

        return code;
    }

    private bool Execute(ExpressionSyntax expression)
    {
        if (expression is FunctionCall call && Body(call) is { } body)
        {
            return Invoke(call, body) && (body.Returned(call) is not { } store || Execute(store.Expression));
        }

        if (expression is not AssignmentSyntax assignment ||
            !storage.TryDirectStorageExpression(assignment.Left.Reading(), out var address, out var type))
        {
            return false;
        }

        if (LocalStorageAccess.AssignedRoot(assignment.Left) is { } root)
        {
            scopes.RequireMutable(root, assignment.Left.Span);
        }

        if (!IsWordBackedType(type))
        {
            validateNarrowing(assignment.Right, type);
        }

        var source = assignment.LongForm() ?? assignment.Right;
        if (Value(source, type) is not { } value)
        {
            return false;
        }

        code.Add(new Instruction.Write(new(address, type), value));
        return true;
    }

    private SharedBody? Body(FunctionCall call) =>
        functions.TryGetValue(call.Name, out var function) && !function.IsExtern ? shared.Of(function, call) : null;

    // Evaluate arguments in source order. Defaults see the values already evaluated in
    // this invocation. Commit the slots only after nested calls can no longer overwrite them.
    private bool Invoke(FunctionCall call, SharedBody body)
    {
        var frame = new Dictionary<string, ScalarValue>(StringComparer.Ordinal);
        var stores = new List<Instruction.Write>();
        foreach (var (slot, type, expression, isDefault) in body.OrderedArguments(call))
        {
            if (!IsWordBackedType(type))
            {
                validateNarrowing(expression, type);
            }

            if (isDefault)
            {
                arguments.Push(frame);
            }
            var value = Value(expression, type);
            if (isDefault)
            {
                arguments.Pop();
            }
            if (value is null)
            {
                return false;
            }

            frame.Add(slot, value);
            stores.Add(new Instruction.Write(Location(slot), value));
        }

        code.AddRange(stores);
        code.Add(new Instruction.Invoke(body));
        return true;
    }

    private ScalarLocation Location(string name)
    {
        var (address, type) = storage.ResolveLValue(new IdentifierLValue(name));
        return new(address, type);
    }

    private ScalarValue Read(ScalarLocation location)
    {
        var result = new ScalarValue(location.Type);
        code.Add(new Instruction.Read(location, result));
        return result;
    }

    private ScalarValue? Value(ExpressionSyntax expression, string type)
    {
        if (expression is not CastSyntax && operands.TryConstant(expression, out var number))
        {
            return new ScalarValue(type, number);
        }

        switch (expression)
        {
            case CastSyntax cast when cast.Type is "u8" or "i8" or "u16" or "i16":
                return Convert(Value(cast.Expression, cast.Type), type);
            case CastSyntax:
                return null;
            case IdentifierSyntax id:
                foreach (var frame in arguments)
                {
                    if (frame.TryGetValue(id.Identifier, out var argument))
                    {
                        return Convert(argument, type);
                    }
                }
                break;
            case FunctionCall call when Body(call) is { Result: { } result } body:
                return Invoke(call, body) ? Convert(Read(Location(result.Name)), type) : null;
            case BinaryExpressionSyntax binary when binary.Operator.Symbol is "+" or "-" or "&" or "|" or "^":
                if (Value(binary.Left, type) is { } left && Value(binary.Right, type) is { } right)
                {
                    var value = new ScalarValue(type);
                    code.Add(new Instruction.Binary(binary.Operator.Symbol, left, right, value));
                    return value;
                }
                return null;
        }

        return storage.TryDirectStorageExpression(expression, out var address, out var sourceType)
            ? Convert(Read(new(address, sourceType)), type)
            : null;
    }

    private ScalarValue? Convert(ScalarValue? source, string type)
    {
        if (source is null || source.Type == type)
        {
            return source;
        }

        var result = new ScalarValue(type);
        code.Add(new Instruction.Convert(source, result));
        return result;
    }
}
