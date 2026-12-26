namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

internal interface IFunctionProgram
{
    ProgramFunctions Functions { get; }
    SharedBodyPlan SharedBodyPlan { get; }
    TargetIntrinsicCatalog TargetIntrinsics { get; }
    IReadOnlyDictionary<string, CompilerGeneratedRomTable> GeneratedRomTables { get; }
}

internal interface ICallEffects
{
    IReadOnlyList<int>? ResourceOperands(FunctionSyntax function);
    Instruction.CallSummary SharedEffects(SharedBody body);
    Instruction.CallSummary TableEffects(string label);
    Instruction.CallSummary PrimitiveEffects(TargetIntrinsicOperation? operation);
}

// Lower one bound function in evaluation order before assigning any target storage.
internal sealed partial class FunctionLowering(IFunctionProgram program, LocalStorageAccess storage, ICallEffects calls,
    Action<SourceSpan, string>? requireScalar = null)
{
    private ProgramFunctions functions => program.Functions;
    private ILocalLayout declarations => storage.Layout;
    private string? TableLabel(string name) => program.GeneratedRomTables.GetValueOrDefault(name)?.Label;

    private OperandKind[] ClassifyOperands(FunctionSyntax function)
    {
        var kinds = new OperandKind[function.Parameters.Count];
        var descriptor = TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics);
        foreach (var operand in descriptor.CompileTimeOperands)
        {
            kinds[operand.Slot] = operand.Role == TargetIntrinsicOperandRole.Storage
                ? OperandKind.Storage : OperandKind.Constant;
        }
        return kinds;
    }

    private readonly List<Instruction> code = [];
    private readonly Stack<Dictionary<string, ScalarValue>> arguments = [];
    private readonly Stack<Dictionary<string, ScalarLocation>> locals = [];
    private OperandTypes? types;
    private OperandTypes Operands => types ??= new OperandTypes(
        e => Argument(e)?.Type ?? Local(e)?.Type ?? storage.LeafType(e), declarations.RequireByteBackedCast, declarations.Enums.Values);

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
        return LocalNamed(StorageKey(expression));
    }

    private string StorageKey(ExpressionSyntax expression) =>
        Element(expression) is { } element && !Operands.TryConstant(element.Index, out _)
            ? element.First : LocalDeclarations.StorageName(expression);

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

    // Indexed has already handled a dynamic selection. This name is fixed.
    private ScalarLocation Storage(ExpressionSyntax expression)
    {
        var name = LocalDeclarations.StorageName(expression);
        return LocalNamed(name) ?? storage.ResolveStorage(name);
    }

    public IReadOnlyList<Instruction> Lower(BlockSyntax body, IReadOnlyDictionary<string, ushort>? bytes = null)
    {
        if (bytes is not null)
        {
            locals.Push(bytes.ToDictionary(pair => pair.Key, pair => new ScalarLocation(pair.Value, "u8")));
        }
        Block(body, nested: false);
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

    private void Execute(ExpressionSyntax expression)
    {
        if (expression is BoundArgumentsExpressionSyntax bound)
        {
            OpenBindings(bound.Bindings);
            Execute(bound.Expression);
            CloseBindings();
            return;
        }
        if (expression is FunctionCall call)
        {
            if (!functions.TryGetValue(call.Name, out var function))
            {
                TargetCall(call, null);
                return;
            }
            if (calls.ResourceOperands(function) is { } runtime)
            {
                if (runtime.Count != 0)
                {
                    Primitive(call, function, null, runtime);
                    return;
                }
                // Resource operations can also borrow runtime values.
                var access = functions.Effects.AccessOf(call);
                code.Add(new Instruction.Primitive(call, null, [], References(access.Reads.Concat(access.Writes))));
                return;
            }
            if (function.IsExtern)
            {
                Primitive(call, function, function.Type == "void" ? null : new ScalarValue(function.Type));
                return;
            }
            if (program.SharedBodyPlan.Of(function, call) is { } body)
            {
                Invoke(call, body);
                if (body.Returned(call) is { } store)
                {
                    Execute(store.Expression);
                }
                return;
            }
            if (function.Type != "void")
            {
                Value(call, function.Type);
                return;
            }
            code.Add(new Instruction.Enter(call, function, true));
            var enclosingExit = exit;
            exit = new BlockLabel("inline_return");
            Block(LanguageFrontend.ExpandStatementHelper(function, call, functions, storage.Spell), nested: false);
            Place(exit);
            exit = enclosingExit;
            code.Add(new Instruction.Leave());
            return;
        }

        if (expression is AssignmentSyntax assignment)
        {
            Assign(assignment);
            return;
        }
        throw new InternalCompilerError($"Unexpected bound statement expression {expression.GetType().Name}.");
    }

    // Both statement and value contexts evaluate the target once. The result
    // is the value converted for the store, never a second read of the target.
    private ScalarValue Assign(AssignmentSyntax assignment)
    {
        var left = assignment.Left.Reading();
        var element = Indexed(left);
        var target = element?.First ?? Storage(left);

        // Capture the index before the right side. A compound assignment reads
        // through that index once and writes through it even if a call changed it.
        var type = target.Type;
        ValidateNarrowing(assignment.Right, type);
        var value = assignment.LongForm() is { } binary
            ? Binary(binary, type, element is null ? null : ReadElement(element))
            : Value(assignment.Right, type);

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
        var first = LocalNamed(element.First) ?? storage.ResolveStorage(element.First);
        var layout = element.Aggregate is { } name
            ? first.ArrayLayout ?? storage.StructArrayLayoutFor(name)
            : null;
        return new Instruction.Element(first, layout, Value(element.Index, "u8"));
    }

    private ScalarValue ReadElement(Instruction.Element source)
    {
        var result = new ScalarValue(source.First.Type);
        code.Add(new Instruction.LoadElement(source, result));
        return result;
    }

    // Target selection may have removed every variant. Keep the site until
    // emission, where the target knows the enclosing authored call and can
    // report a missing variant only if this call is reached.
    private void TargetCall(FunctionCall call, ScalarValue? value) =>
        code.Add(new Instruction.Primitive(call, value, [], []));

    private void Primitive(FunctionCall call, FunctionSyntax function, ScalarValue? result, IReadOnlyList<int>? runtime = null)
    {
        // The target identifies resources and other compile-time slots. Only runtime
        // values consume registers or storage, in the order written at the call site.
        var inputs = new List<Instruction.Operand>();
        var roots = new List<string>();
        var supplied = call.Parameters.ToArray();
        var kinds = runtime is null ? ClassifyOperands(function) : function.Parameters.Select((_, slot) =>
            runtime.Contains(slot) ? OperandKind.Value : OperandKind.Constant).ToArray();
        var ordered = new ExpressionSyntax[function.Parameters.Count];
        var names = function.Parameters.Select(parameter => parameter.Name).ToArray();
        foreach (var (slot, _, expression) in ArgumentBinding.Slots(names, supplied))
        {
            ordered[slot] = expression;
            var parameter = function.Parameters[slot];
            var kind = kinds[slot];
            if (kind == OperandKind.Storage)
            {
                var target = expression is RefArgumentSyntax byRef ? byRef.Target : expression;
                // Validate the operand as before, but borrow its declaration even for a dynamic index.
                var key = StorageKey(target);
                roots.Add(StoragePath.Root(target) ?? key);
            }
            else if (parameter.IsRef)
            {
                throw new InternalCompilerError($"Missing storage operand for {function.Name}.{parameter.Name}.");
            }
            else if (kind == OperandKind.Value && (runtime is not null || !parameter.IsCompileTime))
            {
                inputs.Add(new Instruction.Operand(slot, Value(expression, parameter.Type)));
            }
        }
        if (ordered.Any(argument => argument is null))
        {
            // Planning reads the substituted expressions. At runtime a default
            // reads each preceding parameter's value without repeating its effects.
            var bound = LanguageFrontend.BindHelperArguments(function, call);
            var frame = inputs.ToDictionary(input => names[input.Slot], input => input.Value);
            arguments.Push(frame);
            for (var slot = 0; slot < ordered.Length; ++slot)
            {
                var parameter = function.Parameters[slot];
                if (ordered[slot] is null)
                {
                    ordered[slot] = bound[parameter.Name];
                    if (kinds[slot] == OperandKind.Value && (runtime is not null || !parameter.IsCompileTime))
                    {
                        var value = Value(parameter.DefaultValue.Value, parameter.Type);
                        inputs.Add(new Instruction.Operand(slot, value));
                        frame.Add(parameter.Name, value);
                    }
                }
                if (!frame.ContainsKey(parameter.Name) && Operands.TryConstant(ordered[slot], out var constant))
                {
                    frame.Add(parameter.Name, new ScalarValue(parameter.Type, constant));
                }
            }
            arguments.Pop();
        }
        var site = supplied.SequenceEqual(ordered) ? call : call.WithParameters(ordered).From(call);
        var contract = runtime is null && roots.Count == 0
            ? calls.PrimitiveEffects(TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics).BuiltInOperation)
            : Instruction.CallSummary.Unknown;
        code.Add(new Instruction.Primitive(site, result, inputs, References(roots), contract));
    }

    // Evaluate arguments in source order. Defaults see the values already evaluated in
    // this invocation. Commit the slots only after nested calls can no longer overwrite them.
    private void Invoke(FunctionCall call, SharedBody body)
    {
        requireScalar?.Invoke(call.Span, body.Function.Type);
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
            frame.Add(slot, value);
            stores.Add(new Instruction.Write(storage.ResolveStorage(slot), value));
        }

        code.AddRange(stores);
        var references = References(body.StorageRoots.Concat(functions.FreelyNamedRootsOf(call.Name)));
        // FunctionEffects walks defaults and transitive callees. Closed
        // value-only bodies can touch their own slots, never an independent
        // local of this caller. The target still checks placement and calls.
        var fact = functions.Effects.Of(body.Function);
        var contract = references.Count == 0 && body.Storage.Count == 0 && fact.Written.Count == 0 &&
            fact.Forwarded.Count == 0 && !fact.Access.WritesAnything && !fact.Access.ReadsTarget &&
            fact.Access.Reads.Count == 0 && fact.Access.Referenced.Count == 0
                ? calls.SharedEffects(body) : Instruction.CallSummary.Unknown;
        code.Add(new Instruction.Invoke(call, body, references, contract));
    }

    private IReadOnlyList<ScalarLocation> References(IEnumerable<string> roots)
    {
        var references = new HashSet<ScalarLocation>();
        foreach (var root in roots)
        {
            foreach (var scope in locals)
            {
                foreach (var (name, location) in scope)
                {
                    if (name == root || location.DeclarationRoot == root)
                    {
                        references.Add(location);
                    }
                }
            }
        }
        return [.. references];
    }

    private ScalarValue Read(ScalarLocation location)
    {
        var result = new ScalarValue(location.Type);
        code.Add(new Instruction.Read(location, result));
        return result;
    }

    private void OpenBindings(IReadOnlyList<StatementSyntax> bindings)
    {
        code.Add(new Instruction.OpenScope());
        locals.Push(new(StringComparer.Ordinal));
        foreach (var binding in bindings)
        {
            Statement(binding);
        }
    }

    private void CloseBindings()
    {
        locals.Pop();
        code.Add(new Instruction.Leave());
    }

    private ScalarValue CapturedValue(ExpressionSyntax capture, string type)
    {
        ScalarValue? result = null;
        WithBindings(capture, value => result = Value(value, type));
        return result!;
    }

    private void WithBindings(ExpressionSyntax capture, Action<ExpressionSyntax> consume)
    {
        var (bindings, expression, mutable) = capture switch
        {
            BoundArgumentsExpressionSyntax bound => (bound.Bindings, bound.Expression,
                functions.Effects.AccessOf(bound).LocalWrites.Overlaps(bound.Bindings)),
            TransientCaptureExpressionSyntax transient => (transient.Captures, transient.Expression, false),
            _ => throw new InternalCompilerError("Expected a captured expression."),
        };
        // A prologue can have stores, calls and mutable locals of its own.
        // Keep its scope open through the expression that reads them.
        if (mutable || !bindings.All(binding => binding is DeclarationSyntax
            { Initialization.HasValue: true, ArrayLength.HasNoValue: true, IsRefLocal: false } local &&
            IsByteBackedLocalType(local.Type, declarations.Enums)))
        {
            OpenBindings(bindings);
            consume(expression);
            CloseBindings();
            return;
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
                frame.Add(local.Name, Value(initializer, local.Type));
            }
            consume(expression);
        }
        finally
        {
            arguments.Pop();
        }
    }

    private ScalarValue Value(ExpressionSyntax expression, string type)
    {
        requireScalar?.Invoke(expression.Span, type);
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
            case BoundArgumentsExpressionSyntax or TransientCaptureExpressionSyntax:
                return CapturedValue(expression, type);
            case CastSyntax cast:
                declarations.RequireByteBackedCast(cast);
                return Convert(Value(cast.Expression, cast.Type), type);
            case IdentifierSyntax id when Argument(id) is { } argument:
                return Convert(argument, type);
            case FunctionCall call when TableLabel(call.Name) is { } table:
                var lookup = functions[call.Name];
                var index = Value(call.Parameters.Single(), "u8");
                var element = new ScalarValue(lookup.Type);
                code.Add(new Instruction.TableRead(table, index, element, calls.TableEffects(table)));
                return Convert(element, type);
            case FunctionCall call when functions.TryGetValue(call.Name, out var function):
                if (function.IsExtern)
                {
                    var value = new ScalarValue(function.Type);
                    Primitive(call, function, value);
                    return Convert(value, type);
                }
                if (program.SharedBodyPlan.Of(function, call) is { Result: { } result } body)
                {
                    Invoke(call, body);
                    return Convert(Read(storage.ResolveStorage(result.Name)), type);
                }
                code.Add(new Instruction.Enter(call, function, false));
                var expanded = Value(LanguageFrontend.ExpandValueHelper(function, call, functions, storage.Spell), function.Type);
                code.Add(new Instruction.Leave());
                return Convert(expanded, type);
            case FunctionCall call:
                var targetValue = new ScalarValue(type);
                TargetCall(call, targetValue);
                return targetValue;
            case BinaryExpressionSyntax binary:
                return Binary(binary, type);
        }

        if (Indexed(expression) is { } elementLocation)
        {
            return Convert(ReadElement(elementLocation), type);
        }
        return Convert(Read(Storage(expression)), type);
    }

    private ScalarValue Binary(BinaryExpressionSyntax binary, string type, ScalarValue? loaded = null)
    {
        if (binary.Operator.Symbol is "*" or "/" or "%" or "<<" or ">>")
        {
            return Arithmetic(binary, type, loaded);
        }
        var left = loaded ?? Value(binary.Left, type);
        var right = Value(binary.Right, type);
        var value = new ScalarValue(type);
        code.Add(new Instruction.Binary(binary.Operator.Symbol, left, right, value));
        return value;
    }

    private ScalarValue Arithmetic(BinaryExpressionSyntax binary, string type, ScalarValue? loaded)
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
        // Saturate a constant shift count before fitting it into the operand
        // width. Truncation would turn a shift by 65536 into a shift by zero.
        var right = op is "<<" or ">>" && Operands.TryConstant(binary.Right, out var count)
            ? new ScalarValue(width, Math.Min(count, word ? 16 : 8))
            : Value(binary.Right, width);
        var result = new ScalarValue(width);
        code.Add(new Instruction.Arithmetic(op, left, right, result));
        return Convert(result, type);
    }

    private ScalarValue Convert(ScalarValue source, string type)
    {
        if (source.Type == type)
        {
            return source;
        }

        var result = new ScalarValue(type);
        code.Add(new Instruction.Convert(source, result));
        return result;
    }
}
