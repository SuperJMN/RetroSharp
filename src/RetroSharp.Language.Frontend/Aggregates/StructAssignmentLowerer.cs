using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Expands an assignment statement that copies a whole struct or class value, such as <c>holder.points[i] = p;</c>,
/// <c>points[1] = p;</c>, <c>holder.pt = p;</c> or <c>q = p;</c>, into one store per field in declaration
/// order: the program a developer would otherwise write by hand, field by field. The source is a local, parameter,
/// field or array element of the same type, which the store rule has judged (BoolConversionValidator).
/// </summary>
/// <remarks>
/// An index is read again at each field store, as in the hand-written form, when no store of the copy can change
/// it: constants, variables and arithmetic over them, and fields or elements outside the copied struct. Any other
/// index, such as a call or a field of the element being written, is evaluated once, before the stores, into a
/// compiler-owned local of the type <c>let</c> gives it, as a developer would store it by hand; when the source
/// needs such a local, so does every non-constant target index, so the target is still selected first. Such a local,
/// and one that holds an initializer's field value, is read before the stores, which the fold alone can tell is a
/// constant, as a call's value may be: it then reads the local as that constant, which takes no storage. A struct
/// with a nested struct or array field is reported at the assignment instead. Fixed unions are copied by
/// <see cref="FixedUnionLowerer"/>, which runs first; sources other than storage are left as they are.
/// A copy of <see cref="WarnedCopyBytes"/> bytes or more is named in a warning, since each byte costs a load and a
/// store wherever the copy is written. Messages quote the copy as the author wrote it, without the receiver a class
/// method takes implicitly, and name the function the author declared it in.
/// </remarks>
internal sealed class StructAssignmentLowerer : SyntaxRewriter
{
    internal const string CapturePrefix = "$__rs_struct_copy_index_";
    internal const string ValueCapturePrefix = "$__rs_struct_init_value_";

    /// <summary>The smallest copy worth a warning: 4 to 6 bytes of code per byte copied on the 8-bit targets.</summary>
    internal const int WarnedCopyBytes = 16;

    private readonly IReadOnlyDictionary<string, StructSyntax> structures;
    private readonly IReadOnlySet<string> enumTypes;
    private readonly NameBinding binding;
    private readonly StructInitializerRules initializerRules;
    private readonly StorageOverlap overlap;
    private readonly ExpressionTypes expressionTypes;
    private readonly ICollection<Diagnostic> warnings;
    private Scope scope;
    private int captureOrdinal;
    private readonly StaticMethodSpellings spellings;
    private string? function;
    private FunctionSyntax? rewrittenFunction;

    private StructAssignmentLowerer(ProgramSyntax program, NameBinding binding, ICollection<Diagnostic> warnings)
    {
        this.warnings = warnings;
        this.binding = binding;
        structures = program.Structs
            .GroupBy(structure => structure.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        enumTypes = program.Enums.Select(enumeration => enumeration.Name).ToHashSet(StringComparer.Ordinal);
        initializerRules = new StructInitializerRules(structures);
        overlap = new StorageOverlap(binding, IsParameter, IsLocal);
        expressionTypes = new ExpressionTypes(program, binding);
        scope = new Scope(null, expressionTypes.ProgramScope(binding.Names));
        spellings = StaticMethodSpellings.Build(program);
    }

    /// <summary>
    /// Lowers the program's whole struct copies and initializer assignments. <paramref name="captures"/> numbers the
    /// locals it declares and is left past the last, so a later run over the same program, which meets only the copies
    /// an expansion added, names its own after them.
    /// </summary>
    public static ProgramSyntax LowerOrThrow(ProgramSyntax program, NameBinding binding, ICollection<Diagnostic> warnings, ref int captures)
    {
        if (!program.Structs.Any(structure => structure.DeclarationKind is AggregateDeclarationKind.Struct or AggregateDeclarationKind.Class))
        {
            return program;
        }

        var lowerer = new StructAssignmentLowerer(program, binding, warnings) { captureOrdinal = captures };
        var lowered = (ProgramSyntax)lowerer.Rewrite(program);
        captures = lowerer.captureOrdinal;
        return lowered;
    }

    protected override ConstDeclarationSyntax RewriteConstDeclaration(ConstDeclarationSyntax node)
    {
        var rewritten = base.RewriteConstDeclaration(node);
        scope.Declare(node.Name, new Variable(node.Type, IsArray: false, IsParameter: false), types => expressionTypes.DeclareConstant(types, node));
        return rewritten;
    }

    protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
    {
        var rewritten = base.RewriteDeclaration(node);
        scope.Declare(node.Name, new Variable(node.Type, node.ArrayLength.HasValue, IsParameter: false, node.CompilerStorage?.Construct));
        return rewritten;
    }

    protected override FunctionSyntax RewriteFunction(FunctionSyntax node) =>
        InChildScope(() =>
        {
            foreach (var parameter in node.Parameters)
            {
                scope.Declare(parameter.Name, new Variable(parameter.Type, IsArray: parameter.ArrayLength.HasValue, IsParameter: true));
            }

            // A function is named as its author spells it; one the compiler made is not one the author can find,
            // so its name stays out.
            function = spellings.AuthoredName(node);
            rewrittenFunction = node;
            return base.RewriteFunction(node);
        });

    protected override RangeForSyntax RewriteRangeFor(RangeForSyntax node) =>
        InChildScope(() =>
        {
            scope.Declare(node.Identifier, new Variable(node.Type, IsArray: false, IsParameter: false));
            return base.RewriteRangeFor(node);
        });

    protected override ForSyntax RewriteFor(ForSyntax node) => InChildScope(() => base.RewriteFor(node));

    protected override BlockSyntax RewriteBlock(BlockSyntax node) =>
        InChildScope(() => Statements(node.Statements) is { } statements ? node.WithStatements(statements) : node);

    // The bindings an expression holds are statements as a block's are: a copy among them is expanded alike.
    protected override BoundArgumentsExpressionSyntax RewriteBoundArgumentsExpression(BoundArgumentsExpressionSyntax node) =>
        InChildScope(() =>
        {
            var bindings = Statements(node.Bindings);
            var expression = (ExpressionSyntax)Rewrite(node.Expression);
            return bindings is null && ReferenceEquals(expression, node.Expression)
                ? node
                : new BoundArgumentsExpressionSyntax(bindings ?? node.Bindings, expression);
        });

    private List<StatementSyntax>? Statements(IReadOnlyList<StatementSyntax> written)
    {
        var statements = new List<StatementSyntax>();
        var changed = false;
        foreach (var statement in written)
        {
            if (statement is ExpressionStatementSyntax { Expression: AssignmentSyntax assignment }
                && TryExpand(assignment) is { } expanded)
            {
                statements.AddRange(expanded);
                changed = true;
                continue;
            }

            var rewritten = (StatementSyntax)Rewrite(statement);
            changed |= !ReferenceEquals(rewritten, statement);
            statements.Add(rewritten);
        }

        return changed ? statements : null;
    }

    private T InChildScope<T>(Func<T> rewrite)
    {
        var parent = scope;
        scope = parent.CreateChild();
        try
        {
            return rewrite();
        }
        finally
        {
            scope = parent;
        }
    }

    private IReadOnlyList<StatementSyntax>? TryExpand(AssignmentSyntax assignment)
    {
        if (assignment.Right is StructInitializerSyntax { Type: not null } initializer)
        {
            return ExpandInitializer(assignment, initializer);
        }

        var target = StorageExpression(assignment.Left);
        if (assignment.OperatorSymbol != "="
            || target is null
            || !TryStorageType(target, out var targetType, out var targetIsArray)
            || targetIsArray
            || !structures.TryGetValue(targetType, out var structure)
            || structure.DeclarationKind is not (AggregateDeclarationKind.Struct or AggregateDeclarationKind.Class))
        {
            return null;
        }

        // A whole array copied is the bind's error (ValuePositions).
        var source = assignment.Right;
        if (source is not (IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax)
            || !TryStorageType(source, out _, out var sourceIsArray)
            || sourceIsArray)
        {
            return null;
        }

        var text = Quote(assignment);
        if (structure.Fields.FirstOrDefault(field => field.ArrayLength.HasValue || !IsScalar(field.Type)) is { } nested)
        {
            var kind = nested.ArrayLength.HasValue ? "an array" : $"a nested '{spellings.TypeName(nested.Type)}'";
            throw Diagnostics.Error(
                assignment.Span,
                DiagnosticCodes.StructCopyNestedField,
                $"'{text}' copies a whole '{spellings.TypeName(targetType)}', whose field '{nested.Name}' is {kind}; copying a value with a nested struct or array field is not supported yet. Assign its fields one by one.");
        }

        var fields = structure.Fields.Where(field => !IsUnionCaseView(field)).ToArray();
        var bytes = StructElementLayout.FieldBytesOf(fields, field => ConstantFolder.ScalarSize(field.Type, binding))
                    ?? throw new InternalCompilerError($"A field of '{targetType}' copied as a scalar or an enum has no measure.");
        if (bytes >= WarnedCopyBytes)
        {
            warnings.Add(Diagnostics.Warning(
                assignment.Span,
                DiagnosticCodes.CostlyConstruct,
                $"'{text}'{InFunction} copies {bytes} bytes of '{spellings.TypeName(targetType)}', one load and store per byte; assign only the fields that change."));
        }

        // A store of the copy writes somewhere under the target's path, with any element of each array it indexes.
        var written = StoragePath.Of(target)!;
        var statements = new List<StatementSyntax>();
        var capturedTarget = Capture(target, written, text, statements, captureEvery: NeedsCapture(source, written));
        var capturedSource = Capture(source, written, text, statements, captureEvery: false);
        foreach (var field in fields)
        {
            statements.Add(new ExpressionStatementSyntax(new AssignmentSyntax(
                new MemberAccessLValue(MemberAccessSyntax.Along(capturedTarget, field)),
                MemberAccessSyntax.Along(capturedSource, field))));
        }

        return statements;
    }

    // `target = T { a: 1, b: 2 };` as the program written by hand: a store per field in declaration order, the
    // value the initializer gives or zero, so the target ends up as a declaration of the same initializer would
    // leave a new variable. A field of an aggregate type that the initializer omits is cleared by the zero form.
    private IReadOnlyList<StatementSyntax> ExpandInitializer(AssignmentSyntax assignment, StructInitializerSyntax initializer)
    {
        var text = Quote(assignment);
        var written = spellings.TypeName(initializer.Type!);
        if (StorageExpression(assignment.Left) is not { } target)
        {
            throw Diagnostics.Error(
                assignment.Span,
                DiagnosticCodes.StructInitializerTarget,
                $"'{text}'{InFunction} assigns a struct initializer to something that is no variable, field or array element; assign it to one, such as 'point = {written} {{ ... }};'.");
        }

        // A whole array assigned an initializer is the bind's error (ValuePositions).
        var name = Quote(target);
        if (!TryStorageType(target, out var targetType, out _))
        {
            throw Diagnostics.Error(assignment.Span, DiagnosticCodes.StructInitializerTarget, $"'{text}'{InFunction} assigns to '{name}', which is not declared; declare it, such as '{written} {name};', before assigning.");
        }

        // The store rule has judged the initializer's type against the target's (BoolConversionValidator); a target of a
        // type the language does not declare, such as an SDK handle, gets no verdict there and has no fields to set.
        if (!structures.TryGetValue(targetType, out var structure))
        {
            throw Diagnostics.Error(
                assignment.Span,
                DiagnosticCodes.StructInitializerTarget,
                $"'{text}'{InFunction} assigns an initializer to '{name}', a '{spellings.TypeName(targetType)}', which is no struct or class, so it has no initializer; assign it a value of its own type.");
        }

        Diagnostics.ThrowIfAny(initializerRules.Errors(structure, initializer, $"The initializer in '{text}'{InFunction}", "in statements of their own").ToList());

        var fields = structure.Fields.Where(field => !IsUnionCaseView(field)).ToArray();
        if (initializer.Fields.FirstOrDefault(listed => structure.Fields.All(field => field.Name != listed.Name)) is { } nested)
        {
            throw Diagnostics.Error(
                nested.Expression.Span,
                DiagnosticCodes.InvalidStructInitializer,
                $"The initializer in '{text}'{InFunction} sets '{nested.Name}', a field inside a nested struct; set a field of '{spellings.TypeName(targetType)}' itself, or assign the nested one afterwards.");
        }

        var clearsAggregate = fields.Any(field =>
            (!IsScalar(field.Type) || field.ArrayLength.HasValue) && initializer.Fields.All(listed => listed.Name != field.Name));
        var statements = new List<StatementSyntax>();
        var targetPath = StoragePath.Of(target)!;
        var capturedTarget = Capture(target, targetPath, text, statements, captureEvery: clearsAggregate, "struct initializer");

        // A value that could read what the first store changes is held first, in the order written.
        var values = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var listed in initializer.Fields)
        {
            var field = structure.Fields.First(candidate => candidate.Name == listed.Name);
            if (overlap.IsStable(listed.Expression, targetPath))
            {
                values[listed.Name] = listed.Expression;
                continue;
            }

            var capture = $"{ValueCapturePrefix}{captureOrdinal++}";
            statements.Add(ValueCapture(field.Type, capture, listed.Expression, Quote(listed.Expression), listed.Expression.Span, listed.Name, text, "target"));
            scope.Declare(capture, new Variable(field.Type, IsArray: false, IsParameter: false));
            values[listed.Name] = new IdentifierSyntax(capture);
        }

        foreach (var field in fields)
        {
            var storage = MemberAccessSyntax.Along(capturedTarget, field);
            if (values.TryGetValue(field.Name, out var value))
            {
                statements.Add(new ExpressionStatementSyntax(new AssignmentSyntax(new MemberAccessLValue(storage), value)));
            }
            else if (IsScalar(field.Type) && !field.ArrayLength.HasValue)
            {
                // The zero form cannot name a field a lowered union declares by a dotted name, such as 'u.__rs_union_tag'.
                statements.Add(new ExpressionStatementSyntax(new AssignmentSyntax(new MemberAccessLValue(storage), ZeroOf(field.Type))));
            }
            else
            {
                statements.Add(new ExpressionStatementSyntax(new FunctionCall(StorageZeroLowerer.FormName, [storage])));
            }
        }

        // A union field the initializer lists is spread over its case views, which overlap the payload bytes the
        // loop above has just cleared, so the views are stored after them.
        foreach (var view in initializer.Fields.Select(listed => structure.Fields.First(field => field.Name == listed.Name)).Where(IsUnionCaseView))
        {
            statements.Add(new ExpressionStatementSyntax(new AssignmentSyntax(
                new MemberAccessLValue(MemberAccessSyntax.Along(capturedTarget, view)),
                values[view.Name])));
        }

        return statements;
    }

    private ExpressionSyntax ZeroOf(string type) => StorageZeroLowerer.ScalarZero(type, enumTypes.Contains(type));

    // A local the compiler owns is written as the construct it holds, which its declaration carries.
    private string Quote(ExpressionSyntax construct) => ExpressionSourceText.Write(construct, rewrittenFunction, spellings, Written);

    private string? Written(string name) => scope.TryGet(name, out var variable) ? variable.Written : null;

    // The compiler-owned local that holds an initializer's value before the target changes; the build report lists it,
    // unless the value folds to a constant, which the fold reads in its place.
    internal static DeclarationSyntax ValueCapture(string type, string name, ExpressionSyntax value, string quoted, SourceSpan span, string field, string statement, string changes) =>
        new(type, name, Maybe.From(value))
        {
            CompilerStorage = new(quoted, $"value of field '{field}' in '{statement}', read before the {changes} changes", span) { ReadBeforeStores = true },
        };

    private static ExpressionSyntax? StorageExpression(LValue value) => value switch
    {
        IdentifierLValue identifier => new IdentifierSyntax(identifier.Identifier),
        IndexLValue index => index.Read(),
        MemberAccessLValue member => member.MemberAccess,
        _ => null,
    };

    // The declared type of a local, parameter, field or array element, and whether it is a whole array.
    private bool TryStorageType(ExpressionSyntax storage, out string type, out bool isArray)
    {
        isArray = false;
        switch (storage)
        {
            case IdentifierSyntax identifier when scope.TryGet(identifier.Identifier, out var variable):
                type = variable.Type;
                isArray = variable.IsArray;
                return true;
            case IndexExpressionSyntax index:
                return TryStorageType(index.Base, out type, out var indexed) && indexed;
            case MemberAccessSyntax member
                when TryStorageType(member.Target, out var ownerType, out var ownerIsArray)
                     && !ownerIsArray
                     && structures.TryGetValue(ownerType, out var owner)
                     && owner.Fields.FirstOrDefault(field => field.Name == member.Member) is { } field:
                type = field.Type;
                isArray = field.ArrayLength.HasValue;
                return true;
            default:
                type = string.Empty;
                return false;
        }
    }

    // The storage with each index that must run once replaced by a local holding it. With captureEvery,
    // every index that is not a constant is captured, so it is read before the source's own.
    private ExpressionSyntax Capture(
        ExpressionSyntax storage,
        IReadOnlyList<string> written,
        string copy,
        List<StatementSyntax> prelude,
        bool captureEvery,
        string what = "struct copy") =>
        storage switch
        {
            IndexExpressionSyntax index when (captureEvery ? !overlap.IsConstant(index.Index) : !overlap.IsStable(index.Index, written)) =>
                CaptureIndex(index, copy, prelude, what),
            MemberAccessSyntax member =>
                member.With(Capture(member.Target, written, copy, prelude, captureEvery, what)),
            _ => storage,
        };

    private static (string? Type, string? Error) Inferred(ExpressionTypes.TypeResult result) => (result.Type, result.Error);

    // The element read through a local that holds its index, evaluated once.
    private IndexExpressionSyntax CaptureIndex(IndexExpressionSyntax element, string copy, List<StatementSyntax> prelude, string what)
    {
        var index = element.Index;
        // A field or element takes its declared type, which let cannot read through an array field such as
        // `h.points[3].x`; any other index takes the type let gives it.
        var (type, error) = TryStorageType(index, out var storageType, out var isArray) && !isArray && IsScalar(storageType)
            ? (storageType, null)
            : Inferred(expressionTypes.Of(index, scope.Types));
        if (type is null)
        {
            throw Diagnostics.Error(
                index.Span,
                DiagnosticCodes.IndexTypeNotInferable,
                $"'{Quote(index)}' is evaluated once for the {what} '{copy}', in a local of its own, "
                + $"but its type cannot be inferred from {error}; store it in a local first or add an explicit cast.");
        }

        var name = $"{CapturePrefix}{captureOrdinal++}";
        var captured = element.WithIndex(new IdentifierSyntax(name));
        prelude.Add(new DeclarationSyntax(type, name, Maybe.From(index))
        {
            CompilerStorage = new(Quote(index), $"index of the {what} '{copy}', evaluated once", index.Span, Element: captured) { ReadBeforeStores = true },
        });
        scope.Declare(name, new Variable(type, IsArray: false, IsParameter: false));
        return captured;
    }

    private bool NeedsCapture(ExpressionSyntax storage, IReadOnlyList<string> written) => storage switch
    {
        IndexExpressionSyntax index => !overlap.IsStable(index.Index, written),
        MemberAccessSyntax member => NeedsCapture(member.Target, written),
        _ => false,
    };

    private string InFunction => function is null ? "" : $" in function '{function}'";

    private bool IsLocal(string name) => scope.IsLocal(name);

    private bool IsParameter(string name) => scope.TryGet(name, out var variable) && variable.IsParameter;

    private bool IsScalar(string type) => LetTypeInference.IsScalarOrEnumType(type, enumTypes);

    // A case field of a union's layout shares the payload bytes, which other fields already copy.
    private static bool IsUnionCaseView(StructFieldSyntax field) => field.Union is { IsCaseField: true };

    private sealed record Variable(string Type, bool IsArray, bool IsParameter, string? Written = null);

    // The root scope's types are the program's (ExpressionTypes.ProgramScope), which already holds every global, so only
    // a function's names are declared in them, a constant as a constant.
    private sealed class Scope(Scope? parent, TypeScope? globals = null)
    {
        private readonly Dictionary<string, Variable> variables = new(StringComparer.Ordinal);

        public TypeScope Types { get; } = parent?.Types.CreateChild() ?? globals!;

        public Scope CreateChild() => new(this);

        public void Declare(string name, Variable variable, Action<TypeScope>? declare = null)
        {
            variables[name] = variable;
            if (parent is null)
            {
                return;
            }

            if (declare is null)
            {
                Types.Declare(name, variable.Type);
            }
            else
            {
                declare(Types);
            }
        }

        // Declared inside a function and not one of its parameters; the root scope holds the globals.
        public bool IsLocal(string name) =>
            variables.TryGetValue(name, out var variable) ? parent is not null && !variable.IsParameter : parent is not null && parent.IsLocal(name);

        public bool TryGet(string name, out Variable variable) =>
            variables.TryGetValue(name, out variable!) || parent is not null && parent.TryGet(name, out variable!);
    }
}
