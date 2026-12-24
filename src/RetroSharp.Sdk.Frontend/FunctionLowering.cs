namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using static RetroSharp.Sdk.LocalStorageTypes;

// During migration only accept a complete body. Building the instruction list neither
// allocates target storage nor writes code, so a rejected body has no partial emission.
internal sealed partial class FunctionLowering(
    ProgramFunctions functions,
    SharedBodyPlan shared,
    Func<ExpressionSyntax, string?> leafType,
    LocalDeclarations declarations,
    IReadOnlyDictionary<string, EnumSyntax> enums,
    LocalStorageAccess storage,
    Func<string, string> spell,
    Func<string, string?> tableLabel,
    Func<FunctionSyntax, bool> isDeclaration,
    Func<FunctionSyntax, IReadOnlyList<OperandKind>> operandKinds)
{
    private readonly List<Instruction> code = [];
    private readonly Stack<Dictionary<string, ScalarValue>> arguments = [];
    private readonly Stack<Dictionary<string, ScalarLocation>> locals = [];
    private OperandTypes? types;
    private OperandTypes Operands => types ??= new OperandTypes(
        e => Local(e)?.Type ?? leafType(e), declarations.RequireByteBackedCast, enums.Values);

    private ScalarLocation? Local(ExpressionSyntax expression)
    {
        if (expression is not (IdentifierSyntax or MemberAccessSyntax)
            || expression is MemberAccessSyntax member && LocalStorageAccess.TryFlattenIndexedMember(member, out _, out _))
        {
            return null;
        }
        var name = LocalDeclarations.StorageName(expression);
        foreach (var frame in locals)
        {
            if (frame.TryGetValue(name, out var location))
            {
                return location;
            }
        }
        return null;
    }

    private ScalarLocation? Storage(ExpressionSyntax expression)
    {
        if (Local(expression) is { } location)
        {
            return location;
        }
        return storage.TryDirectStorageExpression(expression, out var address, out var type)
            ? new ScalarLocation(address, type)
            : null;
    }

    public IReadOnlyList<Instruction>? Lower(BlockSyntax body)
    {
        if (!Block(body, nested: false))
        {
            return null;
        }

        Place(exit);
        return new FunctionOptimization().Run(code);
    }

    private void ValidateNarrowing(ExpressionSyntax expression, string type)
    {
        if (!IsWordBackedType(type))
        {
            code.Add(new Instruction.ValidateNarrowing(expression, type));
        }
    }

    private bool Execute(ExpressionSyntax expression)
    {
        if (expression is FunctionCall call && functions.TryGetValue(call.Name, out var function))
        {
            if (isDeclaration(function))
            {
                // Resource operations can also borrow runtime values.
                var access = functions.Effects.AccessOf(call);
                code.Add(new Instruction.Primitive(call, null, [], References(access.Reads.Concat(access.Writes))));
                return true;
            }
            if (function.IsExtern)
            {
                return function.Type == "void" && Primitive(call, function, null);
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
            if (!Block(LanguageFrontend.ExpandStatementHelper(function, call, functions, spell), nested: false))
            {
                return false;
            }
            Place(exit);
            exit = enclosingExit;
            code.Add(new Instruction.Leave());
            return true;
        }

        if (expression is not AssignmentSyntax assignment ||
            Storage(assignment.Left.Reading()) is not { } target)
        {
            return false;
        }

        var type = target.Type;
        ValidateNarrowing(assignment.Right, type);

        var source = assignment.LongForm() ?? assignment.Right;
        if (Value(source, type) is not { } value)
        {
            return false;
        }

        code.Add(new Instruction.Write(target, value, assignment.Left));
        return true;
    }

    private bool Primitive(FunctionCall call, FunctionSyntax function, ScalarValue? result)
    {
        // The target identifies resources and other compile-time slots. Only runtime
        // values consume registers or storage, in the order written at the call site.
        var inputs = new List<Instruction.Operand>();
        var paths = new List<string>();
        var supplied = call.Parameters.ToArray();
        if (supplied.Length != function.Parameters.Count)
        {
            return false;
        }
        var kinds = operandKinds(function);
        var ordered = new ExpressionSyntax[supplied.Length];
        var names = function.Parameters.Select(parameter => parameter.Name).ToArray();
        foreach (var (slot, _, expression) in ArgumentBinding.Slots(names, supplied))
        {
            ordered[slot] = expression;
            var parameter = function.Parameters[slot];
            var kind = kinds[slot];
            if (kind == OperandKind.Storage)
            {
                paths.Add(LocalDeclarations.StorageName(expression is RefArgumentSyntax byRef ? byRef.Target : expression));
            }
            else if (parameter.IsRef)
            {
                return false;
            }
            else if (!parameter.IsCompileTime && kind == OperandKind.Value)
            {
                if (!IsByteBackedLocalType(parameter.Type, enums) || Value(expression, parameter.Type) is not { } value)
                {
                    return false;
                }
                inputs.Add(new Instruction.Operand(slot, value));
            }
        }
        if (ordered.Any(argument => argument is null))
        {
            return false;
        }
        var site = supplied.SequenceEqual(ordered) ? call : call.WithParameters(ordered).From(call);
        code.Add(new Instruction.Primitive(site, result, inputs, References(paths)));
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
            ValidateNarrowing(expression, type);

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
        var references = References(body.Storage.Concat(functions.FreelyNamedRootsOf(call.Name)));
        code.Add(new Instruction.Invoke(body, references));
        return true;
    }

    private IReadOnlyList<ScalarLocation> References(IEnumerable<string> paths)
    {
        var references = new HashSet<ScalarLocation>();
        foreach (var path in paths)
        {
            foreach (var scope in locals)
            {
                foreach (var (name, location) in scope)
                {
                    if (name == path || name.StartsWith(path + ".", StringComparison.Ordinal))
                    {
                        references.Add(location);
                    }
                }
            }
        }
        return [.. references];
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
                ValidateNarrowing(initializer, local.Type);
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
        if (expression is not CastSyntax && Operands.TryConstant(expression, out var number))
        {
            return new ScalarValue(type, number);
        }

        switch (expression)
        {
            case ConditionalExpressionSyntax { Selects: { } takeTrue } selection:
                return Value(takeTrue ? selection.WhenTrue : selection.WhenFalse, type);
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
                    var value = new ScalarValue(function.Type);
                    return function.Type != "void" && Primitive(call, function, value) ? Convert(value, type) : null;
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

        return Storage(expression) is { } location
            ? Convert(Read(location), type)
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
