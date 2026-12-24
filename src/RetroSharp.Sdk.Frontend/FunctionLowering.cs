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
    Func<FunctionSyntax, IReadOnlyList<int>?> resourceOperands,
    Func<FunctionSyntax, IReadOnlyList<OperandKind>> operandKinds)
{
    private readonly List<Instruction> code = [];
    private readonly Stack<Dictionary<string, ScalarValue>> arguments = [];
    private readonly Stack<Dictionary<string, ScalarLocation>> locals = [];
    private OperandTypes? types;
    private OperandTypes Operands => types ??= new OperandTypes(
        e => Argument(e)?.Type ?? Local(e)?.Type ?? leafType(e), declarations.RequireByteBackedCast, enums.Values);

    private ScalarValue? Argument(ExpressionSyntax expression)
    {
        if (expression is IdentifierSyntax id)
        {
            foreach (var frame in arguments)
            {
                if (frame.TryGetValue(id.Identifier, out var value))
                {
                    return value;
                }
            }
        }
        return null;
    }

    private ScalarLocation? Local(ExpressionSyntax expression)
    {
        if (expression is not (IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax))
        {
            return null;
        }
        return LocalNamed(Element(expression) is { } element && !Operands.TryConstant(element.Index, out _)
            ? element.First : LocalDeclarations.StorageName(expression));
    }

    private static (string First, ExpressionSyntax Index, string? Aggregate)? Element(ExpressionSyntax expression) =>
        expression switch
        {
            IndexExpressionSyntax index =>
                (LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(index.Base), 0), index.Index, null),
            MemberAccessSyntax member when LocalStorageAccess.TryFlattenIndexedMember(member, out var index, out var field) =>
                (LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(index.Base), 0, field), index.Index, LocalDeclarations.StorageName(index.Base)),
            _ => null,
        };

    private ScalarLocation? LocalNamed(string name)
    {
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
        if (Element(expression) is { } element && !Operands.TryConstant(element.Index, out _))
        {
            return null;
        }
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
        if (expression is BoundArgumentsExpressionSyntax bound)
        {
            return WithBindings(bound.Bindings, () => Execute(bound.Expression));
        }
        if (expression is FunctionCall call && functions.TryGetValue(call.Name, out var function))
        {
            if (resourceOperands(function) is { } runtime)
            {
                if (runtime.Count != 0)
                {
                    return Primitive(call, function, null, runtime);
                }
                // Resource operations can also borrow runtime values.
                var access = functions.Effects.AccessOf(call);
                code.Add(new Instruction.Primitive(call, null, [], References(access.Reads.Concat(access.Writes))));
                return true;
            }
            if (function.IsExtern)
            {
                return function.Type == "void" ? Primitive(call, function, null) : Value(call, function.Type) is not null;
            }
            if (shared.Of(function, call) is { } body)
            {
                return Invoke(call, body) && (body.Returned(call) is not { } store || Execute(store.Expression));
            }
            if (function.Type != "void")
            {
                return Value(call, function.Type) is not null;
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

        return expression is AssignmentSyntax assignment && Assign(assignment) is not null;
    }

    // Both statement and value contexts evaluate the target once. The result
    // is the value converted for the store, never a second read of the target.
    private ScalarValue? Assign(AssignmentSyntax assignment)
    {
        var left = assignment.Left.Reading();
        var element = Indexed(left);
        var target = element?.First ?? Storage(left);
        if (target is null)
        {
            return null;
        }

        // Capture the index before the right side. A compound assignment reads
        // through that index once and writes through it even if a call changed it.
        var type = target.Type;
        ValidateNarrowing(assignment.Right, type);
        var value = assignment.LongForm() is { } binary
            ? Binary(binary, type, element is null ? null : ReadElement(element))
            : Value(assignment.Right, type);
        if (value is null)
        {
            return null;
        }

        code.Add(element is null
            ? new Instruction.Write(target, value, assignment.Left)
            : new Instruction.StoreElement(element, value, assignment.Left));
        return value;
    }

    private Instruction.Element? Indexed(ExpressionSyntax expression)
    {
        if (Element(expression) is not { } element || Operands.TryConstant(element.Index, out _))
        {
            return null;
        }
        var first = LocalNamed(element.First) ?? Location(element.First);
        return Value(element.Index, "u8") is { } index
            ? new Instruction.Element(first, element.Aggregate, index) : null;
    }

    private ScalarValue ReadElement(Instruction.Element source)
    {
        var result = new ScalarValue(source.First.Type);
        code.Add(new Instruction.LoadElement(source, result));
        return result;
    }

    private bool Primitive(FunctionCall call, FunctionSyntax function, ScalarValue? result, IReadOnlyList<int>? runtime = null)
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
        var kinds = runtime is null ? operandKinds(function) : function.Parameters.Select((_, slot) =>
            runtime.Contains(slot) ? OperandKind.Value : OperandKind.Constant).ToArray();
        var ordered = new ExpressionSyntax[supplied.Length];
        var names = function.Parameters.Select(parameter => parameter.Name).ToArray();
        foreach (var (slot, _, expression) in ArgumentBinding.Slots(names, supplied))
        {
            ordered[slot] = expression;
            var parameter = function.Parameters[slot];
            var kind = kinds[slot];
            if (kind == OperandKind.Storage)
            {
                var target = expression is RefArgumentSyntax byRef ? byRef.Target : expression;
                // A runtime index cannot identify fixed storage. Keep the owner live
                // and let the target report the operand error at the original call.
                paths.Add(Element(target) is { } element && !Operands.TryConstant(element.Index, out _)
                    ? element.First : LocalDeclarations.StorageName(target));
            }
            else if (parameter.IsRef)
            {
                return false;
            }
            else if (kind == OperandKind.Value && (runtime is not null || !parameter.IsCompileTime))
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
                    if (name == path || name.StartsWith(path + ".", StringComparison.Ordinal) ||
                        name.StartsWith(path + "[", StringComparison.Ordinal))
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

    private T WithBindings<T>(IReadOnlyList<StatementSyntax> bindings, Func<T> body)
    {
        code.Add(new Instruction.OpenScope());
        locals.Push(new(StringComparer.Ordinal));
        var result = bindings.All(Statement) ? body() : default!;
        locals.Pop();
        code.Add(new Instruction.Leave());
        return result;
    }

    private ScalarValue? Captured(IReadOnlyList<StatementSyntax> bindings, ExpressionSyntax expression, string type, bool mutable = false)
    {
        // A prologue can have stores, calls and mutable locals of its own.
        // Keep its scope open through the expression that reads them.
        if (mutable || !bindings.All(binding => binding is DeclarationSyntax
            { Initialization.HasValue: true, ArrayLength.HasNoValue: true, IsRefLocal: false } local &&
            IsByteBackedLocalType(local.Type, enums)))
        {
            return WithBindings(bindings, () => Value(expression, type));
        }

        // Single definitions can stay in values, like earlier arguments in a default.
        var frame = new Dictionary<string, ScalarValue>(StringComparer.Ordinal);
        arguments.Push(frame);
        try
        {
            foreach (var local in bindings.Cast<DeclarationSyntax>())
            {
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
            case AssignmentSyntax assignment:
                return Convert(Assign(assignment), type);
            case ConditionalExpressionSyntax { Selects: { } takeTrue } selection:
                return Value(takeTrue ? selection.WhenTrue : selection.WhenFalse, type);
            case ConditionalExpressionSyntax selection:
                return Select(selection.Condition, selection.WhenTrue, selection.WhenFalse, type);
            case UnaryExpressionSyntax { OperatorSymbol: "!" }:
            case BinaryExpressionSyntax boolean when boolean.Operator.Symbol is "&&" or "||" ||
                LanguageFrontend.IsComparisonOperator(boolean.Operator.Symbol):
                return Select(expression, new ConstantSyntax("1"), new ConstantSyntax("0"), type);
            case BoundArgumentsExpressionSyntax bound:
                return Captured(bound.Bindings, bound.Expression, type,
                    functions.Effects.AccessOf(bound).LocalWrites.Overlaps(bound.Bindings));
            case TransientCaptureExpressionSyntax transient:
                return Captured(transient.Captures, transient.Expression, type);
            case CastSyntax cast:
                declarations.RequireByteBackedCast(cast);
                return Convert(Value(cast.Expression, cast.Type), type);
            case IdentifierSyntax id when Argument(id) is { } argument:
                return Convert(argument, type);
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
            case BinaryExpressionSyntax binary:
                return Binary(binary, type);
        }

        if (Indexed(expression) is { } elementLocation)
        {
            return Convert(ReadElement(elementLocation), type);
        }
        return Storage(expression) is { } location
            ? Convert(Read(location), type)
            : null;
    }

    private ScalarValue? Binary(BinaryExpressionSyntax binary, string type, ScalarValue? loaded = null)
    {
        if (binary.Operator.Symbol is "*" or "/" or "%" or "<<" or ">>")
        {
            return Arithmetic(binary, type, loaded);
        }
        if (binary.Operator.Symbol is "+" or "-" or "&" or "|" or "^" &&
            (loaded ?? Value(binary.Left, type)) is { } left && Value(binary.Right, type) is { } right)
        {
            var value = new ScalarValue(type);
            code.Add(new Instruction.Binary(binary.Operator.Symbol, left, right, value));
            return value;
        }
        return null;
    }

    private ScalarValue? Arithmetic(BinaryExpressionSyntax binary, string type, ScalarValue? loaded)
    {
        var op = binary.Operator.Symbol;
        var word = Operands.ComputesAtWord(binary, binary.Left, IsWordBackedType(type));
        var signed = op switch
        {
            ">>" => Operands.IsArithmeticShift(binary),
            "/" or "%" => Operands.IsSignedArithmetic(binary.Left) || Operands.IsSignedArithmetic(binary.Right),
            _ => false,
        };
        var width = word ? signed ? "i16" : "u16" : signed ? "i8" : "u8";
        var left = loaded is null ? Value(binary.Left, width) : Convert(loaded, width);
        if (left is null || Value(binary.Right, width) is not { } right)
        {
            return null;
        }
        var result = new ScalarValue(width);
        code.Add(new Instruction.Arithmetic(op, left, right, result));
        return Convert(result, type);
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
