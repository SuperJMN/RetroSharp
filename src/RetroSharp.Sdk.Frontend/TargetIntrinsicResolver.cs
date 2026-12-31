namespace RetroSharp.Sdk;

using System.Diagnostics.CodeAnalysis;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <param name="IsWord">Whether the extern's parameter takes 16 bits.</param>
public sealed record TargetIntrinsicRuntimeOperand(int Slot, ExpressionSyntax Expression, bool IsWord);

public sealed record TargetIntrinsicCompileTimeValue(
    int Slot,
    TargetIntrinsicOperandRole Role,
    string? Identifier,
    int? Constant)
{
    /// <summary>The argument's span: where the author wrote it, also through the helpers that hand it on.</summary>
    public SourceSpan Span { get; init; }

    /// <summary>The storage a <see cref="TargetIntrinsicOperandRole.Storage"/> operand names, without the <c>ref</c> an argument passes it by.</summary>
    public ExpressionSyntax? Storage { get; init; }
}

public sealed record ResolvedTargetIntrinsicCall(
    TargetIntrinsicDescriptor Descriptor,
    IReadOnlyList<TargetIntrinsicRuntimeOperand> RuntimeOperands,
    IReadOnlyList<TargetIntrinsicCompileTimeValue> CompileTimeOperands,
    SdkInvocation Invocation)
{
    public SourceSpan Location => Invocation.Call.Span;
    public SdkOperand Argument(int slot) => Invocation.Argument(slot);
}

/// <summary>The written call of an SDK operation and the target that reads it.</summary>
public readonly record struct SdkInvocation(FunctionCall Call, TargetIntrinsicCatalog Target, TargetIntrinsicDescriptor? Descriptor = null)
{
    // A plugin can name an operation in a library body with no originating source call.
    public string Name => !Call.Span.IsAuthored && Descriptor?.PluginOperation?.DisplayName is { Length: > 0 } name
        ? name
        : Target.SpellFunction(Call.ExpansionName ?? Call.Name);

    public SdkOperand Argument(int slot) => new(this, slot);

    internal int? Position(int slot) =>
        Call.ExpansionName is null ? slot + 1 : Call.Parameters.ElementAtOrDefault(slot)?.ArgumentPosition;
}

/// <summary>The diagnostic context of one argument, kept with it as a reader enters a cast or index.</summary>
public readonly record struct SdkOperand(SdkInvocation Invocation, int Slot)
{
    public ExpressionSyntax Expression => Invocation.Call.Parameters.ElementAtOrDefault(Slot) is { } argument
        ? CastSyntax.AsWritten(argument)
        : Invocation.Call;

    public SourceSpan Span => Expression.Span;

    public string Description => Describe(Invocation.Name);

    private string Describe(string name) => Invocation.Position(Slot) is { } position
        ? $"{name} argument {position}"
        : $"A value supplied by '{Invocation.Name}'";

    public int Checked(int value, int min, int max, SourceSpan span) =>
        SdkArgumentRange.Checked(value, min, max, this, span, Invocation.Target.TargetName);

    public int ConstRange(ExpressionSyntax expression, int min, int max) =>
        Checked(SdkCallReader.IntegerValue(expression) ?? throw SdkCallReader.NotConstant(expression, Description, "integer"), min, max, expression.Span);

    internal CompilerDiagnosticException AssetRequired(SdkResourceDeclarationRegistry resources, string? resourceId, SourceSpan at,
        string? local = null, string code = DiagnosticCodes.ResourceSymbolUse)
    {
        var asset = resourceId is not null && resources.TryResolveFactoryByResourceId(resourceId, Invocation.Call.Span, at, out var factory)
            ? factory.DeclarationType
            : "asset";
        var reason = local is null ? "needs a compile-time asset" : $"cannot use runtime local '{local}'";
        return Diagnostics.Error(at, code, $"{Description} {reason}. Pass the name of a declared {asset}.");
    }

    public override string ToString() => Describe($"'{Invocation.Name}'");
}

/// <summary>Reading the remaining room uses the hardware queue even when no write routine is needed.</summary>
public readonly record struct CellWriteUsage(bool IsUsed, bool WritesCells)
{
    public static CellWriteUsage FromIntrinsics(
        BlockSyntax main,
        ProgramFunctions functions,
        SharedBodyPlan sharedBodies,
        SdkResourceDeclarationRegistry resources,
        TargetIntrinsicCatalog intrinsics)
    {
        var writes = TargetIntrinsicResolver.EmitsStatement(main, functions, sharedBodies, resources, intrinsics, TargetIntrinsicOperation.QueueCellWrite);
        return new(writes || TargetIntrinsicResolver.Calls(functions, intrinsics, TargetIntrinsicOperation.ReadCellWriteRoom), writes);
    }
}

public static class TargetIntrinsicResolver
{
    /// <summary>Only a call the target emits needs an implementation. The bind rejects undeclared functions.</summary>
    public static Exception UnsupportedCall(this TargetIntrinsicCatalog target, FunctionCall call) =>
        call.MissingVariant is { } missing
            ? Diagnostics.Error(call.Span, DiagnosticCodes.TargetVariantMissing,
                $"'{missing.Name}' has no variant for target '{target.TargetId}', called in function '{missing.Caller}'. " +
                (missing.IsAuthored
                    ? $"Add a [target(\"{target.TargetId}\")] variant of it or remove '{target.TargetId}' from the project's targets."
                    : $"Call it only where the target has it or remove '{target.TargetId}' from the project's targets."))
            : new InternalCompilerError(
                $"Internal compiler error: target '{target.TargetId}' met a call of '{call.Name}', which the program does not declare and the target does not lower.");

    public static TargetIntrinsicDescriptor Resolve(FunctionSyntax function, TargetIntrinsicCatalog catalog) =>
        TryResolve(function, catalog, out var descriptor, out var rejection)
            ? descriptor
            : throw new CompilerDiagnosticException(rejection);

    /// <summary>
    /// The intrinsic <paramref name="function"/> declares, or false with the diagnostic that
    /// rejects the declaration; nothing is thrown for a declaration the rules reject.
    /// </summary>
    public static bool TryResolve(
        FunctionSyntax function,
        TargetIntrinsicCatalog catalog,
        [NotNullWhen(true)] out TargetIntrinsicDescriptor? descriptor,
        [NotNullWhen(false)] out Diagnostic? rejection)
    {
        descriptor = null;
        // A specialization of an extern with type parameters is named by the extern its author declared.
        var name = catalog.SpellFunction(function.Name);
        var intrinsic = TargetAttributeReader.StringArgument(function, "intrinsic");
        if (intrinsic is null)
        {
            rejection = Diagnostics.At(function.Span, DiagnosticCodes.ExternIntrinsicDeclaration, $"Extern function '{name}' must declare an intrinsic attribute.");
            return false;
        }

        var target = function.VariantTarget();
        if (target is not null && !string.Equals(target, catalog.TargetId, StringComparison.Ordinal))
        {
            rejection = Diagnostics.At(function.Span, DiagnosticCodes.ExternIntrinsicDeclaration, $"Extern intrinsic '{name}' targets '{target}', not {catalog.TargetName}.");
            return false;
        }

        if (!catalog.TryResolve(intrinsic, name, function.Span, out descriptor, out rejection))
        {
            return false;
        }

        var returnTypes = SourceReturnTypes(descriptor.ReturnKind);
        if (!returnTypes.Contains(function.Type, StringComparer.Ordinal))
        {
            rejection = Diagnostics.At(
                function.Span, DiagnosticCodes.ExternIntrinsicDeclaration,
                $"Extern intrinsic '{name}' declares return type '{function.Type}', but intrinsic '{descriptor.IntrinsicId}' returns '{string.Join("' or '", returnTypes)}'.");
            descriptor = null;
            return false;
        }

        foreach (var parameter in function.Parameters)
        {
            if (parameter.ArrayLength.HasValue)
            {
                rejection = Diagnostics.At(
                    parameter.Span,
                    DiagnosticCodes.ExternIntrinsicDeclaration,
                    $"Extern intrinsic '{name}' declares array parameter '{parameter.Name}'; extern intrinsics do not take array parameters.");
                descriptor = null;
                return false;
            }
        }

        var checkedParameters = Math.Min(function.Parameters.Count, descriptor.Arity);
        for (var slot = 0; slot < checkedParameters; slot++)
        {
            var parameter = function.Parameters[slot];
            if (descriptor.TakesDataNameAt(slot) && !string.Equals(parameter.Type, "string", StringComparison.Ordinal))
            {
                rejection = Diagnostics.At(
                    parameter.Span,
                    DiagnosticCodes.ExternIntrinsicDeclaration,
                    $"Extern intrinsic '{name}' declares parameter '{parameter.Name}' of type '{parameter.Type}', but intrinsic '{descriptor.IntrinsicId}' takes 'string' there.");
                descriptor = null;
                return false;
            }

            if (catalog.TrySpellAggregateType(parameter.Type, out var typeName) && !descriptor.TakesStorageAt(slot))
            {
                rejection = Diagnostics.At(
                    parameter.Span,
                    DiagnosticCodes.ExternIntrinsicDeclaration,
                    $"Extern intrinsic '{name}' declares parameter '{parameter.Name}' of type '{typeName}', but intrinsic '{descriptor.IntrinsicId}' takes a number there.");
                descriptor = null;
                return false;
            }
        }

        rejection = null;
        return true;
    }

    /// <summary>
    /// Validates every extern declaration in <paramref name="functions"/> whose intrinsic <paramref name="catalog"/>
    /// provides, before later passes capture or lower calls to it. An extern whose intrinsic the target does not
    /// provide stays unjudged until a call reaches it, so an unused library extern for another target's hardware
    /// work compiles.
    /// </summary>
    public static void ValidateDeclarations(IEnumerable<FunctionSyntax> functions, TargetIntrinsicCatalog catalog)
    {
        var errors = new List<Diagnostic>();
        foreach (var function in functions)
        {
            if (function.IsExtern
                && TargetAttributeReader.StringArgument(function, "intrinsic") is { } intrinsic
                && catalog.TryResolve(intrinsic, out _)
                && !TryResolve(function, catalog, out _, out var rejection))
            {
                errors.Add(rejection);
            }
        }

        Diagnostics.ThrowIfAny(errors);
    }

    // runtimeLocals holds each runtime local in scope, by its name in the lowered program, to its name as written.
    public static ResolvedTargetIntrinsicCall ResolveCall(
        FunctionSyntax function,
        FunctionCall call,
        TargetIntrinsicCatalog catalog,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyDictionary<string, string>? runtimeLocals = null)
    {
        // An extern reads each operand at its own parameter's type, so it reads an argument as its author wrote it, without
        // the implicit conversion to a parameter's type that an expanded helper's argument brings (#3418).
        var descriptor = Resolve(function, catalog);
        var invocation = new SdkInvocation(call, catalog, descriptor);
        var args = call.Parameters.Select(CastSyntax.AsWritten).ToList();
        if (args.Count != descriptor.Arity)
        {
            throw Diagnostics.Error(call.Span, DiagnosticCodes.ExternIntrinsicCall, $"{invocation.Name} expects {descriptor.Arity} arguments, got {args.Count}.");
        }

        var compileSlots = descriptor.CompileTimeOperands.ToDictionary(operand => operand.Slot);
        var runtimeOperands = new List<TargetIntrinsicRuntimeOperand>(descriptor.RuntimeArity);
        var compileTimeValues = new List<TargetIntrinsicCompileTimeValue>(descriptor.CompileTimeOperands.Count);
        for (var slot = 0; slot < args.Count; slot++)
        {
            if (compileSlots.TryGetValue(slot, out var compileTimeOperand))
            {
                compileTimeValues.Add(ReadCompileTimeOperand(
                    invocation.Argument(slot),
                    args[slot],
                    compileTimeOperand,
                    runtimeLocals ?? new Dictionary<string, string>(),
                    resourceDeclarations) with { Span = args[slot].Span });
            }
            else if (LanguageFrontend.ConstantValue(args[slot]) is string)
            {
                // Only a compile-time operand reads a string, which an extern takes as a parameter.
                throw Diagnostics.Error(args[slot].Span, DiagnosticCodes.StringUse,
                    $"{invocation.Argument(slot)} is read at run time. Strings exist only at compile time. Pass a number instead.");
            }
            else
            {
                runtimeOperands.Add(new TargetIntrinsicRuntimeOperand(slot, args[slot], LocalStorageTypes.IsWordBackedType(function.Parameters[slot].Type)));
            }
        }

        if (runtimeOperands.Count != descriptor.RuntimeArity)
        {
            throw Diagnostics.Error(
                call.Span, DiagnosticCodes.ExternIntrinsicCall,
                $"'{invocation.Name}' expects {descriptor.RuntimeArity} runtime operands, got {runtimeOperands.Count}.");
        }

        if (descriptor.IsPluginOperation)
        {
            var context = new SdkPluginValidationContext(
                catalog.TargetId,
                descriptor.PluginOperation,
                runtimeOperands.Select(operand => new SdkPluginRuntimeOperand(operand.Slot)).ToArray(),
                compileTimeValues.Select(value => SdkPluginAdapter.ToPluginOperand(value.Slot, value.Role, value.Identifier, value.Constant)).ToArray());
            foreach (var validator in descriptor.PluginValidators)
            {
                SdkPluginHooks.At(call.Span, descriptor.PluginId, () => validator.Validate(context));
            }

            if (compileTimeValues.FirstOrDefault(value => value.Role == TargetIntrinsicOperandRole.FoldedConstant && value.Constant is null) is { } unfolded)
            {
                throw SdkCallReader.NotConstant(args[unfolded.Slot], invocation.Argument(unfolded.Slot).Description, "integer");
            }
        }

        return new ResolvedTargetIntrinsicCall(descriptor, runtimeOperands, compileTimeValues, invocation);
    }

    private static TargetIntrinsicCompileTimeValue ReadCompileTimeOperand(
        SdkOperand context,
        ExpressionSyntax expression,
        TargetIntrinsicCompileTimeOperand operand,
        IReadOnlyDictionary<string, string> runtimeLocals,
        SdkResourceDeclarationRegistry resourceDeclarations)
    {
        switch (operand.Role)
        {
            case TargetIntrinsicOperandRole.FoldedConstant:
                return new TargetIntrinsicCompileTimeValue(operand.Slot, operand.Role, null,
                    SdkCallReader.IntegerValue(expression));
            case TargetIntrinsicOperandRole.AssetRef:
                if (expression is not IdentifierSyntax { Identifier: var identifier })
                {
                    throw context.AssetRequired(resourceDeclarations, operand.ExpectedResourceId, expression.Span, code: DiagnosticCodes.SdkArgumentForm);
                }

                if (runtimeLocals.TryGetValue(identifier, out var local))
                {
                    throw context.AssetRequired(resourceDeclarations, operand.ExpectedResourceId, expression.Span, local);
                }

                if (operand.ExpectedResourceId is not null)
                {
                    resourceDeclarations.ResolveHandle(identifier, operand.ExpectedResourceId, expression.Span);
                }

                return new TargetIntrinsicCompileTimeValue(operand.Slot, operand.Role, identifier, null);
            case TargetIntrinsicOperandRole.Storage:
                // Where the storage lies is the target's to say, once it has placed it (LocalDeclarations.StorageRuns).
                return new TargetIntrinsicCompileTimeValue(operand.Slot, operand.Role, null, null)
                {
                    Storage = expression is RefArgumentSyntax byRef ? byRef.Target : expression,
                };
            case TargetIntrinsicOperandRole.DataName:
                if (LanguageFrontend.ConstantValue(expression) is string dataName && !string.IsNullOrEmpty(dataName))
                {
                    return new TargetIntrinsicCompileTimeValue(operand.Slot, operand.Role, dataName, null);
                }

                throw SdkCallReader.NotConstant(expression, context.Description, "string");
            case TargetIntrinsicOperandRole.ConstPaletteSlot:
            case TargetIntrinsicOperandRole.EnumFlags:
                return new TargetIntrinsicCompileTimeValue(
                    operand.Slot,
                    operand.Role,
                    null,
                    SdkCallReader.ConstValue(expression, context.Description));
            default:
                throw new InternalCompilerError($"Unsupported compile-time operand role '{operand.Role}'.");
        }
    }

    private static string[] SourceReturnTypes(TargetIntrinsicReturnKind returnKind)
    {
        return returnKind switch
        {
            TargetIntrinsicReturnKind.Void => ["void"],
            TargetIntrinsicReturnKind.Bool => ["bool"],
            TargetIntrinsicReturnKind.U8 => ["u8"],
            TargetIntrinsicReturnKind.I16 => ["i16"],
            TargetIntrinsicReturnKind.Unsigned => ["u8", "u16"],
            _ => throw new InternalCompilerError($"Unsupported target intrinsic return kind '{returnKind}'."),
        };
    }

    /// <summary>
    /// Whether the code the program compiles (<see cref="CompiledCodeWalker"/>) calls any extern that resolves in
    /// <paramref name="intrinsics"/> to a descriptor matching <paramref name="match"/>.
    /// </summary>
    public static bool CallsAny(
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        TargetIntrinsicCatalog intrinsics,
        Func<TargetIntrinsicDescriptor, bool> match) =>
        CalledIntrinsics(functions, intrinsics).Any(match);

    /// <summary>Every intrinsic reached from the entry point, including calls inside arguments of other externs.</summary>
    public static IEnumerable<TargetIntrinsicDescriptor> CalledIntrinsics(
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        TargetIntrinsicCatalog intrinsics)
    {
        var walk = new CompiledCodeWalker(pruneConstantArms: true);
        walk.VisitReached(functions.Values);
        foreach (var call in walk.Calls)
        {
            if (functions.TryGetValue(call.Name, out var function) && function.IsExtern &&
                TryResolve(function, intrinsics, out var intrinsic, out _))
            {
                yield return intrinsic;
            }
        }
    }

    /// <summary>
    /// Whether emission reaches a statement intrinsic. A helper called with a constant can lose the
    /// entire statement. A shared body instead reads its parameters from slots, so visit its own code.
    /// </summary>
    public static bool EmitsStatement(
        BlockSyntax main,
        ProgramFunctions functions,
        SharedBodyPlan sharedBodies,
        SdkResourceDeclarationRegistry resources,
        TargetIntrinsicCatalog intrinsics,
        TargetIntrinsicOperation operation)
    {
        var walk = new StatementCalls(functions, sharedBodies, resources, intrinsics, operation);
        walk.Visit(main);
        return walk.Found;
    }

    private sealed class StatementCalls(
        ProgramFunctions functions,
        SharedBodyPlan sharedBodies,
        SdkResourceDeclarationRegistry resources,
        TargetIntrinsicCatalog intrinsics,
        TargetIntrinsicOperation operation) : CompiledCodeWalker(pruneConstantArms: true)
    {
        private readonly HashSet<SharedBody> visited = [];

        public bool Found { get; private set; }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            // Statement intrinsics have no value. Resource declarations bind data and have no body to emit.
            if (Found || !functions.TryGetValue(node.Name, out var function) || function.Type != "void"
                || SdkResourceDeclarationResolver.TryResolve(function, out _, resources))
            {
                return;
            }

            if (function.IsExtern)
            {
                Found = TryResolve(function, intrinsics, out var intrinsic, out _) && intrinsic.BuiltInOperation == operation;
            }
            else if (sharedBodies.Of(function, node) is { } body)
            {
                if (visited.Add(body))
                {
                    Visit(body.Expand());
                }
            }
            else
            {
                Visit(LanguageFrontend.ExpandStatementHelper(function, node, functions));
            }
        }
    }

    /// <summary>
    /// Whether the compiled program writes palette bytes (<c>vblank_palette_write</c>),
    /// so its target keeps the shadow of the palette that shows from the next frame boundary (#4825).
    /// </summary>
    public static bool UsesPalette(IReadOnlyDictionary<string, FunctionSyntax> functions, TargetIntrinsicCatalog intrinsics) =>
        CallsAny(functions, intrinsics, intrinsic => intrinsic.BuiltInOperation is TargetIntrinsicOperation.WritePalette);

    /// <summary>
    /// Resolves the calls of the externs that resolve in <paramref name="intrinsics"/> to an intrinsic
    /// <paramref name="valueOf"/> gives a value, one the target decided before it lowers the program, to that value, and
    /// folds the constant expressions and branches around them, so the code those branches hold no longer compiles;
    /// returns <paramref name="program"/> unchanged when it calls none.
    /// </summary>
    public static ProgramSyntax SubstituteValues(ProgramSyntax program, TargetIntrinsicCatalog intrinsics, Func<TargetIntrinsicDescriptor, int?> valueOf)
    {
        Dictionary<string, int>? values = null;
        foreach (var function in program.Functions)
        {
            if (function.IsExtern
                && TryResolve(function, intrinsics, out var intrinsic, out _)
                && valueOf(intrinsic) is { } value)
            {
                (values ??= new Dictionary<string, int>(StringComparer.Ordinal))[function.Name] = value;
            }
        }

        return values is null ? program : LanguageFrontend.SubstituteConstantCalls(program, values);
    }

    /// <summary>Whether the compiled program calls an extern resolving to built-in intrinsic <paramref name="operation"/>.</summary>
    public static bool Calls(
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        TargetIntrinsicCatalog intrinsics,
        TargetIntrinsicOperation operation) =>
        CallsAny(functions, intrinsics, intrinsic => intrinsic.BuiltInOperation == operation);
}
