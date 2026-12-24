namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using static RetroSharp.Sdk.LocalStorageTypes;

// During migration only accept a complete body. Building the instruction list neither
// allocates target storage nor writes code, so a rejected body has no partial emission.
internal sealed partial class FunctionLowering(
    ProgramFunctions functions,
    SharedBodyPlan shared,
    OperandTypes operands,
    LocalStorageAccess storage,
    LocalScopes scopes,
    Func<string, string> spell,
    Func<string, string?> tableLabel,
    Func<FunctionSyntax, bool> isDeclaration,
    Action<ExpressionSyntax, string> validateNarrowing)
{
    private readonly List<Instruction> code = [];
    private readonly Stack<Dictionary<string, ScalarValue>> arguments = [];

    public IReadOnlyList<Instruction>? Lower(BlockSyntax body)
    {
        if (!Block(body))
        {
            return null;
        }

        Place(exit);
        return code;
    }

    private bool Execute(ExpressionSyntax expression)
    {
        if (expression is FunctionCall call && functions.TryGetValue(call.Name, out var function))
        {
            if (isDeclaration(function))
            {
                code.Add(new Instruction.Primitive(call, null));
                return true;
            }
            if (function.IsExtern)
            {
                if (call.Parameters.Any() || function.Type != "void")
                {
                    return false;
                }
                code.Add(new Instruction.Primitive(call, null));
                return true;
            }
            if (shared.Of(function, call) is { } body)
            {
                return Invoke(call, body) && (body.Returned(call) is not { } store || Execute(store.Expression));
            }
            if (function.Type != "void")
            {
                return false;
            }
            code.Add(new Instruction.Enter(call, function, true));
            var enclosingExit = exit;
            exit = new BlockLabel("inline_return");
            if (!Block(LanguageFrontend.ExpandStatementHelper(function, call, functions, spell)))
            {
                return false;
            }
            Place(exit);
            exit = enclosingExit;
            code.Add(new Instruction.Leave());
            return true;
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

    // Expression captures are single definitions. They use the same value environment as
    // earlier arguments in a default, and stay live across any call before their last use.
    private ScalarValue? Captured(IEnumerable<StatementSyntax> bindings, ExpressionSyntax expression, string type)
    {
        var frame = new Dictionary<string, ScalarValue>(StringComparer.Ordinal);
        arguments.Push(frame);
        try
        {
            foreach (var binding in bindings)
            {
                if (binding is not DeclarationSyntax { Initialization.HasValue: true, ArrayLength.HasNoValue: true } local ||
                    local.IsRefLocal || local.Type is not ("u8" or "i8" or "bool" or "u16" or "i16"))
                {
                    return null;
                }

                var initializer = local.Initialization.Value;
                if (!IsWordBackedType(local.Type))
                {
                    validateNarrowing(initializer, local.Type);
                }
                if (Value(initializer, local.Type) is not { } captured)
                {
                    return null;
                }
                frame.Add(local.Name, captured);
            }
            return Value(expression, type);
        }
        finally
        {
            arguments.Pop();
        }
    }

    private ScalarValue? Value(ExpressionSyntax expression, string type)
    {
        if (expression is not CastSyntax && operands.TryConstant(expression, out var number))
        {
            return new ScalarValue(type, number);
        }

        switch (expression)
        {
            case BoundArgumentsExpressionSyntax bound:
                return Captured(bound.Bindings, bound.Expression, type);
            case TransientCaptureExpressionSyntax transient:
                return Captured(transient.Captures, transient.Expression, type);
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
            case FunctionCall call when tableLabel(call.Name) is { } table:
                if (!functions.TryGetValue(call.Name, out var lookup) || call.Parameters.Count() != 1)
                {
                    return null;
                }
                if (Value(call.Parameters.Single(), "u8") is not { } index)
                {
                    return null;
                }
                var element = new ScalarValue(lookup.Type);
                code.Add(new Instruction.TableRead(table, index, element));
                return Convert(element, type);
            case FunctionCall call when functions.TryGetValue(call.Name, out var function):
                if (function.IsExtern)
                {
                    if (call.Parameters.Any() || function.Type == "void")
                    {
                        return null;
                    }
                    var value = new ScalarValue(function.Type);
                    code.Add(new Instruction.Primitive(call, value));
                    return Convert(value, type);
                }
                if (shared.Of(function, call) is { Result: { } result } body)
                {
                    return Invoke(call, body) ? Convert(Read(Location(result.Name)), type) : null;
                }
                code.Add(new Instruction.Enter(call, function, false));
                var expanded = Value(LanguageFrontend.ExpandValueHelper(function, call, functions, spell), function.Type);
                code.Add(new Instruction.Leave());
                return Convert(expanded, type);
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
