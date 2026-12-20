using System.Globalization;
using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

internal static partial class ConstantFolder
{
    /// <summary>
    /// An expression and what bottom-up folding already knows of its constant value: <see cref="IsConstant"/> is true
    /// for any constant expression, with <see cref="Value"/> populated lazily for simple leaves and integer casts of
    /// leaves so non-constant operations never parse literals.
    /// </summary>
    internal readonly record struct FoldedNode(ExpressionSyntax Node, bool IsConstant, ConstantValue? Value = null)
    {
        public ConstantValue? Resolve(ConstantNames names) =>
            IsConstant ? Value ?? ConstantEvaluator.ValueOf(Node, names) : null;
    }

    /// <summary>
    /// <paramref name="expression"/> folded with the given named <paramref name="values"/>, which follow the runtime rules,
    /// as a helper's arguments do: a <c>?:</c> they decide is the arm it selects. With <paramref name="origins"/>, each
    /// call the fold rebuilds is mapped as a copy of a body maps it (<see cref="ParameterSubstitution.RecordOrigin"/>).
    /// With <paramref name="names"/>, the bind's of a program not yet folded (#4048), a leaf the values do not name, such
    /// as a named constant, an enum member or a <c>sizeof</c>, is the bind's value.
    /// </summary>
    public static ExpressionSyntax FoldConstants(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, int>? values = null,
        IDictionary<FunctionCall, FunctionCall>? origins = null,
        ConstantNames? names = null)
    {
        // It holds no program and no layout, so a leaf neither its values nor the bind value stays for the program's fold
        // (FoldLeaves.Partial).
        var leaves = new FoldLeaves(names ?? ConstantNames.None, null, partial: true);
        if (values is not null)
        {
            foreach (var (name, value) in values)
            {
                leaves.Hold(name, ConstantValue.Untyped(value));
            }
        }

        var folded = FoldExpression(
            "",
            expression,
            leaves,
            new FoldCalls(null, origins),
            out var hasConstantConditional);
        return hasConstantConditional
            ? (ExpressionSyntax)new ConstantArmSelection(origins).Rewrite(folded.Node)
            : folded.Node;
    }

    /// <summary>Folds a leaf expression (<c>ConstantSyntax</c>, <c>IdentifierSyntax</c>, <c>MemberAccessSyntax</c>, <c>sizeof</c>, <c>offsetof</c>, <c>countof</c>) in one step.</summary>
    internal static FoldedNode FoldLeafStep(ExpressionSyntax leaf, ConstantNames names, bool fold = true)
    {
        switch (leaf)
        {
            case ConstantSyntax:
                return new(leaf, IsConstant: true);

            case IdentifierSyntax identifier:
                if (identifier.Identifier is "true" or "false")
                {
                    return new(leaf, IsConstant: true);
                }

                if (!ReferenceEquals(names, ConstantNames.None) && names.ConstantOf(identifier) is { } named)
                {
                    return new(fold ? named.Written(identifier) : leaf, IsConstant: true, named);
                }

                return new(leaf, IsConstant: false);

            case MemberAccessSyntax memberAccess when !ReferenceEquals(names, ConstantNames.None):
                if (names.EnumMemberOf(memberAccess) is { } enumValue)
                {
                    return new(fold ? enumValue.Written(memberAccess) : leaf, IsConstant: true, enumValue);
                }

                if (names.ConstantOf(memberAccess) is { } memberConstant)
                {
                    return new(leaf, IsConstant: true, memberConstant);
                }

                return new(leaf, IsConstant: false);

            case SizeOfSyntax or OffsetOfSyntax or CountOfSyntax when !ReferenceEquals(names, ConstantNames.None):
            {
                var value = ConstantEvaluator.ValueOf(leaf, names);
                return value is not null
                    ? new(fold && value.Wraps == ConstantWrap.None ? value.Written(leaf) : leaf, IsConstant: true, value)
                    : new(leaf, IsConstant: false);
            }

            default:
                return new(leaf, IsConstant: false);
        }
    }

    /// <summary>Folds a binary operation from its already-folded operands in one step.</summary>
    internal static FoldedNode FoldBinaryStep(
        BinaryExpressionSyntax binary,
        FoldedNode left,
        FoldedNode right,
        ConstantNames names,
        bool fold = true)
    {
        if (!left.IsConstant || !right.IsConstant)
        {
            return new(binary, IsConstant: false);
        }

        var leftVal = left.Resolve(names);
        var rightVal = leftVal is not null ? right.Resolve(names) : null;
        var value = leftVal is not null && rightVal is not null
            ? ConstantEvaluator.TryBinary(binary, leftVal, rightVal, names)
            : null;
        if (value is null)
        {
            return new(binary, IsConstant: false);
        }

        return new(fold && value.Wraps == ConstantWrap.None ? value.Written(binary) : binary, IsConstant: true, value);
    }

    /// <summary>Folds a unary operation from its already-folded operand in one step.</summary>
    internal static FoldedNode FoldUnaryStep(
        UnaryExpressionSyntax unary,
        FoldedNode operand,
        ConstantNames names,
        bool fold = true)
    {
        ConstantValue? value = null;
        if (unary is { OperatorSymbol: "-" or "+", Operand: ConstantSyntax })
        {
            value = ConstantEvaluator.TryLiteral(unary);
        }
        else if (operand.IsConstant)
        {
            var operandVal = operand.Resolve(names);
            if (operandVal is not null)
            {
                value = ConstantEvaluator.TryUnary(unary, operandVal, names);
            }
        }

        if (value is null)
        {
            return new(unary, IsConstant: false);
        }

        return new(fold && value.Wraps == ConstantWrap.None ? value.Written(unary) : unary, IsConstant: true, value);
    }

    /// <summary>Tracks the constant value of a cast from its already-folded operand in one step without rewriting the cast.</summary>
    internal static FoldedNode FoldCastStep(CastSyntax cast, FoldedNode inner, ConstantNames names)
    {
        if (!inner.IsConstant || !ConstantEvaluator.IsIntegerType(cast.Type))
        {
            return new(cast, IsConstant: false);
        }

        if (inner.Value is null)
        {
            return new(cast, IsConstant: true);
        }

        var value = ConstantEvaluator.TryCast(cast, inner.Value, names);
        return new(cast, value is not null, value);
    }

    /// <summary>Folds a const-array element read from its already-folded index in one step.</summary>
    internal static FoldedNode FoldElementStep(
        IndexExpressionSyntax element,
        FoldedNode index,
        ConstantNames names,
        bool fold = true)
    {
        if (!index.IsConstant || ReferenceEquals(names, ConstantNames.None))
        {
            return new(element, IsConstant: false);
        }

        var indexVal = index.Resolve(names);
        var value = ConstantEvaluator.TryElement(element, indexVal, names);
        if (value is null)
        {
            return new(element, IsConstant: false);
        }

        var folded = fold && value.WrittenType is not null && SourceConstants.TryRead(element.Index, out _)
            ? value.Written(element)
            : element;
        return new(folded, IsConstant: true, value);
    }

    /// <summary>
    /// Folds a conditional expression from its already-folded children in one step. When <paramref name="selectArm"/>
    /// is true and <paramref name="fold"/> is true, selects the taken arm when it stands in for the selection, using
    /// the same rule as <see cref="ConstantArmSelection"/>.
    /// </summary>
    internal static FoldedNode FoldConditionalStep(
        ConditionalExpressionSyntax conditional,
        FoldedNode condition,
        FoldedNode whenTrue,
        FoldedNode whenFalse,
        ConstantNames names,
        out bool hasConstantConditional,
        bool fold = true,
        bool selectArm = false)
    {
        hasConstantConditional = false;
        var condVal = condition.Resolve(names);
        if (condVal is not { Wraps: ConstantWrap.None, Number: { } condNum })
        {
            return new(conditional, IsConstant: false);
        }

        var trueVal = whenTrue.Resolve(names);
        var falseVal = whenFalse.Resolve(names);
        if (trueVal?.Number is not null && falseVal?.Number is not null)
        {
            var value = ConstantEvaluator.TryConditional(conditional, condVal, trueVal, falseVal);
            if (fold && value is { Wraps: ConstantWrap.None })
            {
                return new(value.Written(conditional), IsConstant: true, value);
            }

            hasConstantConditional = true;
            return new(conditional, value is not null, value);
        }

        hasConstantConditional = true;
        if (fold && selectArm)
        {
            var (selected, converts) = condNum != 0
                ? (whenTrue, conditional.WhenTrueConverts)
                : (whenFalse, conditional.WhenFalseConverts);
            if (ArmStandsIn(selected.Resolve(names), converts))
            {
                return selected;
            }
        }

        var withLiteralCondition = !fold || TryReadLiteral(conditional.Condition, out _)
            ? conditional
            : conditional.With(new ConstantSyntax(Invariant(condNum)) { FoldedFrom = conditional.Condition }, conditional.WhenTrue, conditional.WhenFalse);
        var stringVal = trueVal is { Type: ConstantValue.StringType } && falseVal is { Type: ConstantValue.StringType }
            ? ConstantEvaluator.TryConditional(withLiteralCondition, condVal, trueVal, falseVal)
            : null;
        return new(withLiteralCondition, stringVal is not null, stringVal);
    }

    // Whether the selected arm, in place of the ?:, computes as the selection does: unless its value converts to the
    // selection's type, which the typed program records (LetTypeInference), or is a constant that left its type,
    // which is computed at the width of its use. The target selects those and types the selection as the rule does.
    private static bool ArmStandsIn(ConstantValue? selected, bool converts) =>
        !converts && selected is not { Wraps: not ConstantWrap.None };

    /// <summary>
    /// The folded program with each <c>?:</c> whose condition the fold wrote as a literal replaced by the arm it selects, and
    /// what that makes constant folded. It runs once the validator has reported the errors of both arms, as C# reports
    /// them before it drops the arm that never runs.
    /// </summary>
    public static ProgramSyntax SelectConstantArms(ProgramSyntax program) => (ProgramSyntax)new ConstantArmSelection().Rewrite(program);

    private static ExpressionSyntax SelectConstantArms(ExpressionSyntax expression) => (ExpressionSyntax)new ConstantArmSelection().Rewrite(expression);

    /// <summary>
    /// The program with every constant expression written as its value. Each named constant, enum member, const array's
    /// element, <c>sizeof</c> and <c>offsetof</c> is the value <paramref name="bound"/> gives it, the bind's names
    /// (<see cref="NameBinding.Names"/>), by its node: the fold keeps no table of the program's constants and lays out no
    /// type (#4049, #4050).
    /// </summary>
    public static ProgramSyntax Fold(ProgramSyntax program, NameBinding binding)
    {
        var wideEnums = binding.WideEnums();
        program = TypeAliasResolver.Resolve(program, binding);
        var constants = new FoldLeaves(binding.Names, StaticMethodSpellings.Build(program), partial: false);
        RejectUnstoredStructs(program.Structs.ToDictionary(s => s.Name, StringComparer.Ordinal), binding);
        CheckDeclarations(program.Constants, program.Enums, wideEnums, constants);

        var structs = program.Structs
            .Select(s => new StructSyntax(
                s.Name,
                s.Fields.Select(f => f.With(
                    f.Type,
                    f.ArrayLength.Map(expression => FieldLength(expression, constants, $"{s.Name}.{f.Name} array length")))).ToList(),
                s.Conformances,
                s.DeclarationKind,
                s.TypeParameters,
                s.ExplicitSize).From(s))
            .ToList();
        // A default reads the names its function's body sees, which the bind resolves, a parameter hiding a constant of its
        // name; the call fold binds the folded defaults.
        var signatures = program.Functions.Select(function => new FunctionSyntax(
            function.Type,
            function.Name,
            function.Parameters
                .Select(parameter => new ParameterSyntax(
                    parameter.Type,
                    parameter.Name,
                    parameter.DefaultValue.Map(expression => FoldExpression("", expression, constants.InFunction())),
                    parameter.IsReceiver,
                    parameter.IsRef,
                    parameter.IsImplicitReceiver)
                {
                    ArrayLength = parameter.ArrayLength.Map(expression => ParameterLength(expression, constants, $"{constants.Spellings!.Spell(function.Name)}.{constants.Spell(parameter.Name)} array length")),
                    Attributes = parameter.Attributes,
                    ResultOf = parameter.ResultOf,
                    IsCompileTime = parameter.IsCompileTime,
                }.From(parameter))
                .ToList(),
            function.Block,
            function.IsExpressionBodied,
            function.IsInline,
            function.IsPure,
            function.IsExtern,
            function.Attributes,
            function.IsCompilerGenerated,
            returnsRef: function.ReturnsRef).From(function).Rebuilt(function)).ToList();
        var calls = new FoldCalls(new CallFolding(
            signatures.ToDictionary(function => function.Name, StringComparer.Ordinal),
            program.Enums.Select(enumeration => enumeration.Name).ToHashSet(StringComparer.Ordinal),
            binding.EnumStorageOf,
            constants), null);
        var functions = signatures.Select(function => function.WithBlock(FoldBlock(
                constants.Spellings!.Spell(function.Name),
                function.Block,
                constants.InFunction(),
                calls))).ToList();
        var topLevelDeclarations = program.TopLevelDeclarations
            .Select(declaration => declaration.With(
                arrayLength: declaration.ArrayLength.Map(expression => FoldLength("", expression, constants.InFunction())),
                // A static field starts at a constant, so its initializer folds without calls, as a const initializer does.
                initialization: declaration.Initialization.Map(expression => FoldStore(declaration.Type, FoldExpression("", expression, constants.InFunction()), constants))))
            .ToList();

        return program.With(
            structs: structs,
            topLevelDeclarations: topLevelDeclarations,
            functions: functions);
    }

    // Each constant and enum of the program is checked as it is declared, in the order their names read each other
    // (FoldInOrder), so the one whose value is wrong is reported rather than one that names it. Their values are the
    // bind's, read where they are named (FoldLeaves.Bound).
    private static void CheckDeclarations(
        IEnumerable<ConstDeclarationSyntax> constants,
        IEnumerable<EnumSyntax> enums,
        IReadOnlyDictionary<string, string> wideEnums,
        FoldLeaves leaves)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        FoldInOrder(
            constants.Select(constant => Ordered.Of(constant, () =>
            {
                var name = leaves.Spell(constant.Name);
                Store(constant.Value, constant.TypeAnnotation.GetValueOrDefault(), leaves, name).OrThrow();
                if (!declared.Add(constant.Name))
                {
                    throw Diagnostics.Error(constant.Span, DiagnosticCodes.DuplicateConstant, $"Constant '{name}' is already declared.");
                }
            })),
            enums.Select(enumSyntax => Ordered.Of(enumSyntax, () => CheckEnum(enumSyntax, wideEnums, leaves))));
    }

    // An enum's members each have a value and one name, and one after a member at int.MaxValue has none. An enum is sized
    // before sizeof, offsetof, countof and const array elements fold, since they depend on the sizes it gets, so an enum
    // whose members need them is stored in a byte; once every member is known, a value outside a byte would be cut to its
    // low byte.
    private static void CheckEnum(EnumSyntax enumSyntax, IReadOnlyDictionary<string, string> wideEnums, FoldLeaves leaves)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var values = new List<(EnumMemberSyntax Member, int Value)>();
        foreach (var (member, folded) in EnumMemberValues(enumSyntax, member => ConstantInt(member.Value.Value, leaves, $"{enumSyntax.Name}.{member.Name}")))
        {
            values.Add((member, folded.OrThrow()));
            if (!names.Add(member.Name))
            {
                throw Diagnostics.Error(member.Span, DiagnosticCodes.DuplicateConstant, $"Enum member '{enumSyntax.Name}.{member.Name}' is already declared.");
            }
        }

        if (values.Count < enumSyntax.Members.Count)
        {
            var (previous, unnumbered) = (enumSyntax.Members[values.Count - 1], enumSyntax.Members[values.Count]);
            throw Diagnostics.Error(
                unnumbered.Span,
                DiagnosticCodes.EnumValueRange,
                $"Enum '{enumSyntax.Name}' numbers '{enumSyntax.Name}.{unnumbered.Name}' after '{enumSyntax.Name}.{previous.Name}', whose value " +
                $"{int.MaxValue} is the largest a constant holds, so no integer type holds '{enumSyntax.Name}.{unnumbered.Name}': an enum is " +
                "stored in u8 when its values fit 0..255, otherwise in u16 when they fit 0..65535 or in i16 when they fit -32768..32767. " +
                "Give its members values in one of these ranges.");
        }

        if (!wideEnums.ContainsKey(enumSyntax.Name) && values.FirstOrDefault(entry => !IntegerRange.Holds("u8", entry.Value, entry.Value)) is { Member: { } wide, Value: var value })
        {
            throw Diagnostics.Error(
                wide.Span,
                DiagnosticCodes.EnumValueRange,
                $"Enum '{enumSyntax.Name}' gives '{enumSyntax.Name}.{wide.Name}' the value {value}, which fits no byte, but " +
                $"'{enumSyntax.Name}' is stored in a byte: the compiler chooses an enum's storage before sizeof, offsetof, " +
                "countof and const array elements are known, and one of its members uses them. Give its members values " +
                "that fold from literals and constants alone, so it is stored in u16 or i16, or keep them within 0..255.");
        }
    }

    // The two refusals of a struct of the finalized program that no layout gives: one that contains itself by value, and
    // one with a field no value of whose type is stored, such as a string. An explicit layout, a union's, holds scalars
    // its lowering checked. A field may name an aggregate declared later, such as a generic specialization appended after
    // the class that holds it, so the walk follows the field to its declaration. The back ends lay out what it leaves
    // (StructElementLayout).
    private static void RejectUnstoredStructs(IReadOnlyDictionary<string, StructSyntax> declared, NameBinding binding)
    {
        var stored = new HashSet<string>(StringComparer.Ordinal);
        var resolving = new HashSet<string>(StringComparer.Ordinal);

        void Check(StructSyntax structSyntax)
        {
            if (structSyntax.ExplicitSize.HasValue || stored.Contains(structSyntax.Name))
            {
                return;
            }

            if (!resolving.Add(structSyntax.Name))
            {
                throw Diagnostics.Error(structSyntax.Span, DiagnosticCodes.RecursiveStructure, $"Type '{structSyntax.Name}' contains itself by value.");
            }

            foreach (var field in structSyntax.Fields)
            {
                if (declared.TryGetValue(field.Type, out var fieldStruct))
                {
                    Check(fieldStruct);
                }
                else if (ScalarSize(field.Type, binding) is null)
                {
                    throw new CompilerDiagnosticException(ConstantEvaluator.Unstored(field.Type, structSyntax.Name, field));
                }
            }

            resolving.Remove(structSyntax.Name);
            stored.Add(structSyntax.Name);
        }

        foreach (var structSyntax in declared.Values)
        {
            Check(structSyntax);
        }
    }

    // A struct field's length is the exact value of its constant expression, read as a local array's length is, so one
    // that is no constant and one whose arithmetic is wrong keep their own diagnostics.
    private static ExpressionSyntax FieldLength(ExpressionSyntax length, FoldLeaves constants, string context) =>
        new ConstantSyntax(Invariant(ConstantInt(length, constants, context).OrThrow())) { FoldedFrom = length };

    private static ExpressionSyntax ParameterLength(ExpressionSyntax length, FoldLeaves constants, string context)
    {
        var value = ConstantInt(length, constants, context).OrThrow();
        if (value <= 0)
        {
            throw Diagnostics.Error(length.Span, DiagnosticCodes.ConstantOperandOutOfRules,
                $"Array parameter length for '{context}' must be a positive constant (at least 1); write a fixed length or a const type parameter, as in 'u8 buffer[N]'.");
        }

        return new ConstantSyntax(Invariant(value)) { FoldedFrom = length };
    }

    // The constants and the enums of the program share one scope, so each may name any other, whichever kind it is: each
    // is added after the pending ones it reads. Of those that read each other, the first in this order (constants, then
    // enums, each as declared) is added first.
    private static void FoldInOrder(IEnumerable<Ordered> constants, IEnumerable<Ordered> enums)
    {
        var remaining = constants.Concat(enums).ToList();
        var pending = remaining.CountBy(item => item.Name, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            var next = Math.Max(0, remaining.FindIndex(item => !item.References.Any(name => pending.GetValueOrDefault(name) > 0)));
            var item = remaining[next];
            item.Add();
            remaining.RemoveAt(next);
            pending[item.Name]--;
        }
    }

    // A value of the program scope, a constant or an enum's members: the names it reads, and how it is taken.
    private sealed record Ordered(string Name, IReadOnlyList<string> References, Action Add)
    {
        public static Ordered Of(ConstDeclarationSyntax constant, Action add) =>
            new(constant.Name, ConstantReferences(constant.Value).ToList(), add);

        // A member reads the members of its own enum before it, which the enum numbers in order, so only other names
        // order the enum.
        public static Ordered Of(EnumSyntax enumSyntax, Action add) =>
            new(
                enumSyntax.Name,
                enumSyntax.Members
                    .Where(member => member.Value.HasValue)
                    .SelectMany(member => ConstantReferences(member.Value.Value))
                    .Where(name => name != enumSyntax.Name)
                    .ToList(),
                add);
    }

    /// <summary>
    /// The element of a const array at <paramref name="index"/>, up to its declared <paramref name="length"/> (or its
    /// initializer's): the expression its author wrote there, or none after them, where the element is
    /// <see cref="ConstArrayPadding"/>. False outside the array.
    /// </summary>
    internal static bool InConstArray(DeclarationSyntax constArray, int index, int? length) =>
        index >= 0 && index < (length ?? ConstArrayElements(constArray).Count);

    /// <inheritdoc cref="InConstArray"/>
    internal static ExpressionSyntax? ConstArrayElement(DeclarationSyntax constArray, int index, int? length) =>
        InConstArray(constArray, index, length) && ConstArrayElements(constArray) is var elements && index < elements.Count ? elements[index] : null;

    /// <summary>The value of an element of a const array after the ones its author wrote.</summary>
    internal static readonly ConstantValue ConstArrayPadding = ConstantValue.Untyped(0);

    // The elements a const array's initializer writes.
    private static IReadOnlyList<ExpressionSyntax> ConstArrayElements(DeclarationSyntax constArray) =>
        constArray.Initialization is { HasValue: true, Value: ArrayInitializerSyntax initializer } ? initializer.Elements : [];

    /// <summary>
    /// The value of each member of an enum, in order, up to the first that has none: the one its author wrote, which
    /// <paramref name="written"/> evaluates (a failure, the last yielded), or the one after the member before it, starting
    /// at 0, which a member after one at <see cref="int.MaxValue"/> lacks (not yielded).
    /// </summary>
    internal static IEnumerable<(EnumMemberSyntax Member, Result<int, TError> Value)> EnumMemberValues<TError>(
        EnumSyntax enumSyntax,
        Func<EnumMemberSyntax, Result<int, TError>> written)
    {
        int? previous = null;
        for (var position = 0; position < enumSyntax.Members.Count; position++)
        {
            var member = enumSyntax.Members[position];
            var value = member.Value.HasValue ? written(member)
                : UnwrittenEnumValue(position, previous) is { } next ? Result.Success<int, TError>(next)
                : (Result<int, TError>?)null;
            if (value is not { } result)
            {
                yield break;
            }

            yield return (member, result);
            if (result.IsFailure)
            {
                yield break;
            }

            previous = result.Value;
        }
    }

    /// <summary>
    /// The value of the member at <paramref name="position"/> of an enum when its author writes none: the one after
    /// <paramref name="previous"/>, the value of the member before it, starting at 0; none after a member at
    /// <see cref="int.MaxValue"/> or after one with none.
    /// </summary>
    internal static int? UnwrittenEnumValue(int position, int? previous) =>
        position == 0 ? 0 : previous is { } value && value != int.MaxValue ? value + 1 : null;

    // "Not a constant" is a result a tolerant reader inspects; a reader that needs the constant raises the rejection as the program's error.
    private static T OrThrow<T>(this Result<T, Diagnostic> result) =>
        result.IsSuccess ? result.Value : throw new CompilerDiagnosticException(result.Error);

    private static void OrThrow(this UnitResult<Diagnostic> result)
    {
        if (result.IsFailure)
        {
            throw new CompilerDiagnosticException(result.Error);
        }
    }

    // The names a constant initializer reads, in the forms the evaluator resolves: a name, an enum member by its enum, and
    // a const array's element by its array, with the names its index reads.
    public static IEnumerable<string> ConstantReferences(ExpressionSyntax expression) => expression switch
    {
        IdentifierSyntax identifier => [identifier.Identifier],
        MemberAccessSyntax { Target: IdentifierSyntax owner } => [owner.Identifier],
        BinaryExpressionSyntax binary => ConstantReferences(binary.Left).Concat(ConstantReferences(binary.Right)),
        ConditionalExpressionSyntax conditional => ConstantReferences(conditional.Condition)
            .Concat(ConstantReferences(conditional.WhenTrue))
            .Concat(ConstantReferences(conditional.WhenFalse)),
        UnaryExpressionSyntax unary => ConstantReferences(unary.Operand),
        CastSyntax cast => ConstantReferences(cast.Expression),
        IndexExpressionSyntax index => ConstantReferences(index.Index).Concat(ConstantReferences(index.Base)),
        _ => [],
    };

    // The value a constant of the given type holds, over the fold's leaves, read by the one evaluator.
    private static Result<ConstantValue, Diagnostic> Store(
        ExpressionSyntax expression,
        string? type,
        FoldLeaves constants,
        string name) =>
        ConstantEvaluator.Store(expression, type, constants.Names, name);

    // The value of a constant expression over the fold's leaves, read by the one evaluator.
    private static Result<ConstantValue, Diagnostic> Evaluate(
        ExpressionSyntax expression,
        FoldLeaves constants,
        string name) =>
        ConstantEvaluator.Evaluate(expression, constants.Names, name);

    private static Result<int, Diagnostic> ConstantInt(
        ExpressionSyntax expression,
        FoldLeaves constants,
        string name) =>
        ConstantEvaluator.Integer(expression, constants.Names, name);

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The value of an integer literal as written, with its sign, even when its suffix type cannot hold it.</summary>
    public static bool TryReadLiteral(ExpressionSyntax expression, out int value)
    {
        value = 0;
        switch (expression)
        {
            case ConstantSyntax constant:
                return IntegerLiteral.TryParse(Convert.ToString(constant.Value, CultureInfo.InvariantCulture), out value);
            case UnaryExpressionSyntax { OperatorSymbol: "-" or "+" } unary when TryReadLiteral(unary.Operand, out var inner):
                value = unary.OperatorSymbol == "-" ? -inner : inner;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// A pass that writes constants in place of what it rewrites after the fold, and folds each operation they make
    /// constant from the literals around it, as the fold would have with those constants written in place. An operation
    /// whose value leaves its type stays unfolded, for the target, and one the evaluator rejects for the validator, which
    /// runs again after the last such pass (LanguageFrontend.FinalizeGeneratedProgram).
    /// </summary>
    internal abstract class ConstantSubstitution : SyntaxRewriter
    {
        protected override ExpressionSyntax RewriteBinaryExpressionValue(BinaryExpressionSyntax node) => Refolded(node, RewriteBinaryExpression(node));

        protected override ExpressionSyntax RewriteUnaryExpressionValue(UnaryExpressionSyntax node) => Refolded(node, RewriteUnaryExpression(node));

        private static ExpressionSyntax Refolded(ExpressionSyntax node, ExpressionSyntax rewritten) =>
            ReferenceEquals(rewritten, node) ? node : FoldConstantExpression(rewritten, ConstantNames.None);
    }

    // Selects the arm of each ?: whose condition the fold wrote as a literal. A helper's constant arguments reach an
    // operation this way and follow the runtime rules: there, one that overflows stays unfolded, for the target.
    private sealed class ConstantArmSelection(IDictionary<FunctionCall, FunctionCall>? origins = null) : ConstantSubstitution
    {
        // The integer type of each arm that stood in for its selection, which the selection around it has not.
        private readonly Dictionary<ExpressionSyntax, string> standInTypes = new(ReferenceEqualityComparer.Instance);

        protected override ISyntax Place(ISyntax rewritten, ISyntax original)
        {
            var placed = base.Place(rewritten, original);
            ParameterSubstitution.RecordOrigin(origins, original, placed);
            return placed;
        }

        protected override ExpressionSyntax RewriteConditionalExpressionValue(ConditionalExpressionSyntax node)
        {
            var conditional = RewriteConditionalExpression(node);
            if (!TryReadLiteral(conditional.Condition, out var condition))
            {
                return conditional;
            }

            var (selected, converts, type) = condition != 0
                ? (conditional.WhenTrue, conditional.WhenTrueConverts, conditional.WhenTrueType)
                : (conditional.WhenFalse, conditional.WhenFalseConverts, conditional.WhenFalseType);
            if (!StandsIn(selected, converts))
            {
                // Once the other arm holds no code the selection says which arm it selects, the one answer every target
                // emits by: an arm left as written is emitted, and read by every walk, as before.
                var excluded = condition != 0
                    ? OnlyTyped(conditional.WhenFalse, conditional.WhenFalseType)
                    : OnlyTyped(conditional.WhenTrue, conditional.WhenTrueType);
                var kept = condition != 0
                    ? Kept(conditional, conditional.WhenTrue, excluded)
                    : Kept(conditional, excluded, conditional.WhenFalse);
                return kept.Selects is null && ConstantEvaluator.ValueOf(excluded, ConstantNames.None) is not null
                    ? kept.Selecting(condition != 0).From(conditional)
                    : kept;
            }

            if (type is not null)
            {
                standInTypes[selected] = type;
            }

            return selected;
        }

        private static ConditionalExpressionSyntax Kept(ConditionalExpressionSyntax conditional, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse) =>
            ReferenceEquals(whenTrue, conditional.WhenTrue) && ReferenceEquals(whenFalse, conditional.WhenFalse)
                ? conditional
                : conditional.With(conditional.Condition, whenTrue, whenFalse).From(conditional);

        // A selection kept for its type never computes the arm its constant condition excludes, whose only part in it is
        // that arm's type: the arm becomes a zero of its integer type, as the type rule gave it (LetTypeInference), which
        // a diagnostic quotes as the arm written, so no pass after this one reads, expands or emits the arm's code. A
        // selection kept there, such as the rest of a switch's chain, becomes that of each of its arms. A constant
        // stays, and so does an arm with no such type, such as the word only constants give or the i16 of an i8 and a
        // u8, which no value written in its place would have: its selection is then emitted whole, as before.
        private ExpressionSyntax OnlyTyped(ExpressionSyntax excluded, string? type)
        {
            if (ConstantEvaluator.ValueOf(excluded, ConstantNames.None) is not null)
            {
                return excluded;
            }

            if ((type ?? standInTypes.GetValueOrDefault(excluded)) is { } integer)
            {
                return new CastSyntax(integer, new ConstantSyntax(Invariant(0))) { FoldedFrom = excluded }.From(excluded);
            }

            return excluded is ConditionalExpressionSyntax nested
                ? Kept(nested, OnlyTyped(nested.WhenTrue, nested.WhenTrueType), OnlyTyped(nested.WhenFalse, nested.WhenFalseType))
                : excluded;
        }

        private static bool StandsIn(ExpressionSyntax selected, bool converts) =>
            ArmStandsIn(ConstantEvaluator.ValueOf(selected, ConstantNames.None), converts);
    }

    /// <summary>The bytes each scalar type takes, as <c>sizeof</c> gives them; a <c>ptr&lt;T&gt;</c> takes <see cref="PointerSize"/>.</summary>
    internal static readonly IReadOnlyDictionary<string, int> ScalarSizes = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["i8"] = 1,
        ["u8"] = 1,
        ["bool"] = 1,
        ["i16"] = 2,
        ["u16"] = 2,
    };

    internal const int PointerSize = 2;

    /// <summary>The bytes of a pointer, a scalar, or an enum whose storage <paramref name="binding"/> decides; null for any other type.</summary>
    internal static int? ScalarSize(string type, NameBinding binding) =>
        type.StartsWith("ptr<", StringComparison.Ordinal) && type.EndsWith(">", StringComparison.Ordinal) ? PointerSize
        : ScalarSizes.TryGetValue(type, out var size) ? size
        : binding.EnumStorageOf(type) is { } storage ? ScalarSizes[storage]
        : null;


    private static BlockSyntax FoldBlock(
        string function,
        BlockSyntax block,
        FoldLeaves constants)
    {
        return FoldBlock(function, block, constants, default);
    }

    private static BlockSyntax FoldBlock(
        string function,
        BlockSyntax block,
        FoldLeaves constants,
        FoldCalls calls)
    {
        var statements = new List<StatementSyntax>();
        var heldNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in block.Statements)
        {
            // A held local that became a constant has no stack slot for the union lowering's release, which follows it
            // in the same block, to give back.
            if (statement is TransientReleaseSyntax release && heldNames.Contains(release.Capture))
            {
                continue;
            }

            // A local constant is the bind's, read where it is named: its declaration is checked as a global's is.
            if (statement is ConstDeclarationSyntax localConstant)
            {
                Store(localConstant.Value, localConstant.TypeAnnotation.GetValueOrDefault(), constants, constants.Spell(localConstant.Name)).OrThrow();
                continue;
            }

            var folded = FoldStatement(function, statement, constants, calls);
            if (HeldConstant(folded, constants) is { } held)
            {
                constants.Hold(held.Name, held.Value);
                heldNames.Add(held.Name);
                continue;
            }

            RegisterDeclaration(folded, constants);
            statements.Add(folded);
        }

        return block.WithStatements(statements).From(block);
    }

    // A local the struct or union lowering holds a value in, read before the stores of its statement, which nothing writes
    // after its initializer (CompilerStorageOrigin.ReadBeforeStores): when that value folds to a constant its type holds,
    // the local is that constant, as a local const is, and needs no storage (#3031). It has no symbol, so the fold holds
    // it by its name (FoldLeaves.Hold).
    private static (string Name, ConstantValue Value)? HeldConstant(
        StatementSyntax statement,
        FoldLeaves constants)
    {
        if (statement is not DeclarationSyntax { CompilerStorage.ReadBeforeStores: true, Initialization: { HasValue: true } held } declaration
            || ConstantEvaluator.TryStore(held.Value, declaration.Type, constants.Names) is not { } stored)
        {
            return null;
        }

        return (declaration.Name, stored);
    }

    // An array's length is checked as the constant expression it must be.
    private static void RegisterDeclaration(
        StatementSyntax statement,
        FoldLeaves constants)
    {
        if (statement is DeclarationSyntax { ArrayLength.HasValue: true } declaration)
        {
            ConstantInt(declaration.ArrayLength.Value, constants, $"{constants.Spell(declaration.Name)} array length").OrThrow();
        }
    }

    private static StatementSyntax FoldStatement(
        string function,
        StatementSyntax statement,
        FoldLeaves constants,
        FoldCalls calls) =>
        FoldStatementCore(function, statement, constants, calls).From(statement);

    private static StatementSyntax FoldStatementCore(
        string function,
        StatementSyntax statement,
        FoldLeaves constants,
        FoldCalls calls)
    {
        return statement switch
        {
            BlockSyntax nestedBlock => FoldBlock(function, nestedBlock, constants, calls),
            DeclarationSyntax declaration => declaration.With(
                // An array length is a constant expression, which a call is not, even one the fold gives a value.
                arrayLength: declaration.ArrayLength.Map(expression => FoldLength(function, expression, constants)),
                initialization: declaration.Initialization.Map(expression => FoldStore(declaration.Type, FoldExpression(function, expression, constants, calls), constants))),
            ExpressionStatementSyntax expressionStatement => new ExpressionStatementSyntax(FoldExpression(function, expressionStatement.Expression, constants, calls)),
            IfElseSyntax ifElse => new IfElseSyntax(
                FoldExpression(function, ifElse.Condition, constants, calls),
                FoldBlock(function, ifElse.ThenBlock, constants, calls),
                ifElse.ElseBlock.Map(block => FoldBlock(function, block, constants, calls))),
            WhileSyntax whileSyntax => new WhileSyntax(FoldExpression(function, whileSyntax.Condition, constants, calls), FoldBlock(function, whileSyntax.Body, constants, calls)),
            DoWhileSyntax doWhileSyntax => new DoWhileSyntax(
                FoldBlock(function, doWhileSyntax.Body, constants, calls),
                FoldExpression(function, doWhileSyntax.Condition, constants, calls)),
            RangeForSyntax rangeForSyntax => FoldFor(function, RangeForLowerer.Lower(rangeForSyntax), constants, calls),
            ForSyntax forSyntax => FoldFor(function, forSyntax, constants, calls),
            SwitchSyntax switchSyntax => FoldSwitch(function, switchSyntax, constants, calls),
            ReturnSyntax returnSyntax => new ReturnSyntax(returnSyntax.Expression.Map(expression => FoldExpression(function, expression, constants, calls))),
            _ => statement,
        };
    }

    private static IfElseSyntax FoldSwitch(
        string function,
        SwitchSyntax switchSyntax,
        FoldLeaves constants,
        FoldCalls calls)
    {
        var foldedSwitch = new SwitchSyntax(
            FoldExpression(function, switchSyntax.Subject, constants, calls),
            switchSyntax.Cases
                .Select(switchCase => new SwitchCaseSyntax(
                    switchCase.Patterns
                        .Select(pattern => FoldSwitchCasePattern(function, pattern, constants))
                        .ToList(),
                    FoldBlock(function, switchCase.Block, constants, calls)).From(switchCase))
                .ToList(),
            switchSyntax.DefaultBlock.Map(block => FoldBlock(function, block, constants, calls))).From(switchSyntax);

        return SwitchLowerer.Lower(foldedSwitch);
    }

    private static SwitchCasePatternSyntax FoldSwitchCasePattern(
        string function,
        SwitchCasePatternSyntax pattern,
        FoldLeaves constants)
    {
        if (pattern.TypePattern.HasValue)
        {
            return pattern;
        }

        var start = FoldExpression(function, pattern.Start, constants);
        return pattern.End.Match(
            end => new SwitchCasePatternSyntax(start, FoldExpression(function, end, constants)),
            () => new SwitchCasePatternSyntax(start));
    }

    private static ForSyntax FoldFor(
        string function,
        ForSyntax forSyntax,
        FoldLeaves constants,
        FoldCalls calls)
    {
        var initializer = forSyntax.Initializer.Map(init =>
        {
            var folded = FoldStatement(function, init, constants, calls);
            RegisterDeclaration(folded, constants);
            return folded;
        });

        return new ForSyntax(
            initializer,
            forSyntax.Condition.Map(condition => FoldExpression(function, condition, constants, calls)),
            forSyntax.Increment.Map(increment => FoldExpression(function, increment, constants, calls)),
            FoldBlock(function, forSyntax.Body, constants, calls));
    }

    private static BoundArgumentsExpressionSyntax FoldBoundArguments(
        string function,
        BoundArgumentsExpressionSyntax bound,
        FoldLeaves constants,
        FoldCalls calls,
        out bool hasConstantConditional)
    {
        var bindings = new List<StatementSyntax>(bound.Bindings.Count);
        foreach (var statement in bound.Bindings)
        {
            var folded = FoldStatement(function, statement, constants, calls);
            RegisterDeclaration(folded, constants);
            bindings.Add(folded);
        }

        return new BoundArgumentsExpressionSyntax(
            bindings,
            FoldExpression(function, bound.Expression, constants, calls, out hasConstantConditional).Node);
    }

    private static ExpressionSyntax FoldExpression(
        string function,
        ExpressionSyntax expression,
        FoldLeaves constants) =>
        FoldExpression(function, expression, constants, default, out _).Node;

    private static ExpressionSyntax FoldExpression(
        string function,
        ExpressionSyntax expression,
        FoldLeaves constants,
        FoldCalls calls) =>
        FoldExpression(function, expression, constants, calls, out _).Node;

    private static FoldedNode FoldExpression(
        string function,
        ExpressionSyntax expression,
        FoldLeaves constants,
        FoldCalls calls,
        out bool hasConstantConditional)
    {
        var folded = FoldExpressionCore(function, expression, constants, calls, out hasConstantConditional);
        return ReferenceEquals(folded.Node, expression) ? folded : folded with { Node = folded.Node.From(expression) };
    }

    private static FoldedNode FoldExpressionCore(
        string function,
        ExpressionSyntax expression,
        FoldLeaves constants,
        FoldCalls calls,
        out bool hasConstantConditional)
    {
        hasConstantConditional = false;
        switch (expression)
        {
            case ConstantSyntax or IdentifierSyntax:
                return FoldLeafStep(expression, constants.Names);

            case MemberAccessSyntax memberAccess:
            {
                var target = FoldExpression(function, memberAccess.Target, constants, calls, out hasConstantConditional).Node;
                var rebuiltMember = ReferenceEquals(target, memberAccess.Target) ? memberAccess : memberAccess.With(target);
                return FoldLeafStep(rebuiltMember, constants.Names);
            }

            case SizeOfSyntax or OffsetOfSyntax or CountOfSyntax when constants.Partial:
                return FoldLeafStep(expression, constants.Names);

            case SizeOfSyntax sizeOf:
            {
                var value = Evaluate(sizeOf, constants, sizeOf.Type).OrThrow();
                return new(value.Written(sizeOf), IsConstant: true, value);
            }

            case OffsetOfSyntax offsetOf:
            {
                var value = Evaluate(offsetOf, constants, offsetOf.Type).OrThrow();
                return new(value.Written(offsetOf), IsConstant: true, value);
            }

            case CountOfSyntax countOf:
            {
                var value = Evaluate(countOf, constants, ExpressionSourceText.Write(countOf.Base, null, constants.Spellings)).OrThrow();
                return new(value.Written(countOf), IsConstant: true, value);
            }

            case AssignmentSyntax assignment:
                return new(
                    new AssignmentSyntax(
                        FoldLValue(function, assignment.Left, constants, calls),
                        assignment.OperatorSymbol,
                        FoldExpression(function, assignment.Right, constants, calls, out hasConstantConditional).Node),
                    IsConstant: false);

            case PostfixMutationSyntax postfix:
                return FoldExpression(function, postfix.ToAssignment(), constants, calls, out hasConstantConditional);

            case TransientCaptureExpressionSyntax capture:
                return new(
                    new TransientCaptureExpressionSyntax(
                        capture.Captures.Select(declaration => (DeclarationSyntax)FoldStatement(function, declaration, constants, calls)).ToList(),
                        FoldExpression(function, capture.Expression, constants, calls, out hasConstantConditional).Node),
                    IsConstant: false);

            case BoundArgumentsExpressionSyntax bound:
                return new(FoldBoundArguments(function, bound, constants, calls, out hasConstantConditional), IsConstant: false);

            case BinaryExpressionSyntax binary:
            {
                var left = FoldExpression(function, binary.Left, constants, calls, out var leftCond);
                var right = FoldExpression(function, binary.Right, constants, calls, out var rightCond);
                hasConstantConditional = leftCond || rightCond;
                var rebuilt = ReferenceEquals(left.Node, binary.Left) && ReferenceEquals(right.Node, binary.Right)
                    ? binary
                    : binary.With(left.Node, right.Node).From(binary);
                return FoldBinaryStep(rebuilt, left, right, constants.Names);
            }

            case ConditionalExpressionSyntax conditional:
            {
                var condition = FoldExpression(function, conditional.Condition, constants, calls, out var condFlag);
                var whenTrue = FoldExpression(function, conditional.WhenTrue, constants, calls, out var trueFlag);
                var whenFalse = FoldExpression(function, conditional.WhenFalse, constants, calls, out var falseFlag);
                var rebuilt = ReferenceEquals(condition.Node, conditional.Condition)
                              && ReferenceEquals(whenTrue.Node, conditional.WhenTrue)
                              && ReferenceEquals(whenFalse.Node, conditional.WhenFalse)
                    ? conditional
                    : conditional.With(condition.Node, whenTrue.Node, whenFalse.Node);
                var folded = FoldConditionalStep(rebuilt, condition, whenTrue, whenFalse, constants.Names, out var ownCond);
                hasConstantConditional = condFlag || trueFlag || falseFlag || ownCond;
                return folded;
            }

            case SwitchExpressionSyntax switchExpression
                when switchExpression.Arms.SelectMany(arm => arm.Patterns).Any(pattern => pattern.TypePattern.HasValue):
                return new(switchExpression, IsConstant: false);

            case SwitchExpressionSyntax switchExpression:
                return FoldExpression(
                    function,
                    SwitchExpressionLowerer.Lower(switchExpression.With(
                        FoldExpression(function, switchExpression.Subject, constants, calls),
                        switchExpression.Arms
                            .Select(arm => arm.With(
                                arm.Patterns.Select(pattern => FoldSwitchCasePattern(function, pattern, constants)).ToList(),
                                FoldExpression(function, arm.Value, constants, calls)))
                            .ToList(),
                        switchExpression.DefaultValue.Map(item => FoldExpression(function, item, constants, calls)))),
                    constants,
                    calls,
                    out hasConstantConditional);

            case ArrayInitializerSyntax arrayInitializer:
                return new(new ArrayInitializerSyntax(arrayInitializer.Elements.Select(element => FoldExpression(function, element, constants, calls))), IsConstant: false);

            case StructInitializerSyntax structInitializer:
                return new(new StructInitializerSyntax(structInitializer.Fields.Select(field => field.With(FoldExpression(function, field.Expression, constants, calls))), structInitializer.Type), IsConstant: false);

            case UnaryExpressionSyntax unary:
            {
                var operand = FoldExpression(function, unary.Operand, constants, calls, out hasConstantConditional);
                var rebuilt = ReferenceEquals(operand.Node, unary.Operand)
                    ? unary
                    : new UnaryExpressionSyntax(unary.OperatorSymbol, operand.Node).From(unary);
                return FoldUnaryStep(rebuilt, operand, constants.Names);
            }

            case CastSyntax cast:
            {
                var inner = FoldExpression(function, cast.Expression, constants, calls, out hasConstantConditional);
                var rebuilt = ReferenceEquals(inner.Node, cast.Expression)
                    ? cast
                    : new CastSyntax(cast.Type, inner.Node)
                    {
                        FoldedFrom = cast.FoldedFrom,
                        IsImplicit = cast.IsImplicit,
                    };
                return FoldCastStep(rebuilt, inner, constants.Names);
            }

            // The lowerings before it rewrite every qualified call the bind names a function for, and the bind reports one
            // that names none (NameBinding.NamesNoMember).
            case QualifiedCallSyntax qualifiedCall:
                throw new InternalCompilerError(
                    $"A qualified call of '{qualifiedCall.Qualifier}.{qualifiedCall.Method}' reached constant folding, which no lowering rewrote and the bind reported none of.");

            case FunctionCall call:
            {
                List<ExpressionSyntax>? changedParameters = null;
                var parameterList = call.Parameters as IReadOnlyList<ExpressionSyntax> ?? call.Parameters.ToList();
                for (var i = 0; i < parameterList.Count; i++)
                {
                    var original = parameterList[i];
                    var foldedParam = FoldExpression(function, original, constants, calls, out var paramCond).Node;
                    hasConstantConditional |= paramCond;
                    if (changedParameters is null && !ReferenceEquals(foldedParam, original))
                    {
                        changedParameters = new List<ExpressionSyntax>(parameterList.Count);
                        for (var j = 0; j < i; j++)
                        {
                            changedParameters.Add(parameterList[j]);
                        }
                    }

                    changedParameters?.Add(foldedParam);
                }

                var rebuilt = changedParameters is null
                    ? call
                    : new FunctionCall(call.Name, changedParameters, hasExplicitReceiver: call.HasExplicitReceiver).From(call).Rebuilt(call);
                var result = FoldCall(rebuilt, call, calls);
                if (!ReferenceEquals(result, rebuilt))
                {
                    var callValue = ConstantEvaluator.ValueOf(result, constants.Names);
                    return new(result, callValue is not null, callValue);
                }

                return new(result, IsConstant: false);
            }

            case NamedArgumentSyntax namedArgument:
            {
                var foldedArg = FoldExpression(function, namedArgument.Expression, constants, calls, out hasConstantConditional).Node;
                return new(
                    ReferenceEquals(foldedArg, namedArgument.Expression)
                        ? namedArgument
                        : new NamedArgumentSyntax(namedArgument.Name, foldedArg),
                    IsConstant: false);
            }

            case RefArgumentSyntax refArgument:
            {
                var foldedTarget = FoldExpression(function, refArgument.Target, constants, calls, out hasConstantConditional).Node;
                return new(
                    ReferenceEquals(foldedTarget, refArgument.Target)
                        ? refArgument
                        : new RefArgumentSyntax(foldedTarget),
                    IsConstant: false);
            }

            case IndexExpressionSyntax indexExpression:
            {
                var foldedIndex = FoldExpression(function, indexExpression.Index, constants, calls, out hasConstantConditional);
                var rebuilt = ReferenceEquals(foldedIndex.Node, indexExpression.Index)
                    ? indexExpression
                    : indexExpression.WithIndex(foldedIndex.Node);
                return FoldElementStep(rebuilt, foldedIndex, constants.Names);
            }

            default:
                return new(expression, IsConstant: false);
        }
    }

    private static ExpressionSyntax FoldConstantExpression(
        ExpressionSyntax expression,
        ConstantNames names)
    {
        // An operation over a typed constant whose value leaves its type stays for the target, which computes it at the
        // width of its use, as it computes the same operation over a variable of that type.
        var value = ConstantEvaluator.ValueOf(expression, names);
        return value is { Wraps: ConstantWrap.None } ? value.Written(expression) : expression;
    }

    // An array length has no type, so it is the exact value of its constant expression, as the layout reads it.
    private static ExpressionSyntax FoldLength(
        string function,
        ExpressionSyntax length,
        FoldLeaves constants)
    {
        var folded = FoldExpression(function, length, constants, default, out _);
        return folded.Resolve(constants.Names) is { Integer: { } integer }
            ? new ConstantSyntax(Invariant(integer)) { FoldedFrom = length }
            : folded.Node;
    }

    // The value a store into a declared integer type gives an initializer the fold left as an operation over typed
    // constants, as a store of it over variables gives; the folded initializer when it has none.
    private static ExpressionSyntax FoldStore(
        string? type,
        ExpressionSyntax folded,
        FoldLeaves constants)
    {
        if (folded is ArrayInitializerSyntax elements)
        {
            return new ArrayInitializerSyntax(elements.Elements.Select(element => FoldStore(type, element, constants)));
        }

        if (type is null || !ConstantEvaluator.IsIntegerType(type)
            || folded is not (BinaryExpressionSyntax or UnaryExpressionSyntax or ConditionalExpressionSyntax)
            || ConstantEvaluator.ValueOf(folded, constants.Names) is not { Wraps: not ConstantWrap.None })
        {
            return folded;
        }

        var stored = ConstantEvaluator.TryStore(folded, type, constants.Names);
        return stored is not null ? stored.Written(folded) : folded;
    }

    private static LValue FoldLValue(
        string function,
        LValue lValue,
        FoldLeaves constants,
        FoldCalls calls)
    {
        return lValue switch
        {
            IndexLValue index => index.WithIndex(FoldExpression(function, index.Index, constants, calls)),
            PointerDerefLValue pointer => new PointerDerefLValue(FoldExpression(function, pointer.Expression, constants, calls)),
            MemberAccessLValue memberAccess => FoldMemberAccessLValue(function, memberAccess, constants, calls),
            IdentifierLValue identifier when constants.Names.ConstantOf(identifier) is not null =>
                throw ConstantWrite(identifier.Span, constants.Spell(identifier.Identifier), function),
            _ => lValue,
        };
    }

    // Here a named constant is still a name, so the write is refused in the words the author used, at the write, naming the
    // function as its author spells it.
    private static LValue FoldMemberAccessLValue(
        string function,
        MemberAccessLValue memberAccess,
        FoldLeaves constants,
        FoldCalls calls) =>
        FoldExpression(function, memberAccess.MemberAccess, constants, calls) is MemberAccessSyntax folded
            ? new MemberAccessLValue(folded)
            : throw ConstantWrite(memberAccess.MemberAccess.Span, ExpressionSourceText.Write(memberAccess.MemberAccess), function);

    private static CompilerDiagnosticException ConstantWrite(SourceSpan span, string constant, string function) =>
        Diagnostics.Error(
            span,
            DiagnosticCodes.ConstantWrite,
            $"Cannot write to constant '{constant}' in function '{function}': it is a value fixed at compile time, not storage. " +
            "To change it at run time, declare an ordinary variable instead.");

    // The leaves of a constant expression as the fold knows them: a value it holds by name, which has no symbol; else the
    // bind's, by the node (FoldLeaves.Bound).
    private sealed class FoldNames(FoldLeaves leaves) : ConstantNames
    {
        public override ConstantValue? ConstantOf(Syntax name) =>
            name is IdentifierSyntax identifier && leaves.Held(identifier.Identifier) is { } value ? value : leaves.Bound.ConstantOf(name);

        public override ConstantValue? EnumMemberOf(MemberAccessSyntax member) => leaves.Bound.EnumMemberOf(member);

        public override ConstantValue? ElementOf(IndexExpressionSyntax element, int index) => leaves.Bound.ElementOf(element, index);

        public override int? SizeOf(SizeOfSyntax size) => leaves.Bound.SizeOf(size);

        public override IReadOnlyDictionary<string, int>? FieldOffsetsOf(OffsetOfSyntax offset) => leaves.Bound.FieldOffsetsOf(offset);

        public override int? CountOf(CountOfSyntax countOf) => leaves.Bound.CountOf(countOf);

        public override StaticMethodSpellings? Spellings => leaves.Spellings;
    }

    /// <summary>
    /// What the fold reads the leaves of a constant expression from: the bind's names (<see cref="Bound"/>), by the node,
    /// which hide a constant where a local or a parameter is named as the bind does; and, by name, the values of what has
    /// no symbol: a local a lowering holds a value in (<see cref="HeldConstant"/>), under a name the lowering coins once in
    /// its function, and the values <see cref="FoldConstants"/> is given.
    /// </summary>
    private sealed class FoldLeaves
    {
        private Dictionary<string, ConstantValue>? held;

        public FoldLeaves(ConstantNames bound, StaticMethodSpellings? spellings, bool partial)
        {
            Bound = bound;
            Spellings = spellings;
            Partial = partial;
            Names = new FoldNames(this);
        }

        /// <summary>The bind's names: those of the program the fold folds, or none once it is folded.</summary>
        public ConstantNames Bound { get; }

        /// <summary>The leaves as the one evaluator reads them.</summary>
        public ConstantNames Names { get; }

        /// <summary>The program's spellings, which name a constant in a diagnostic as its author does.</summary>
        public StaticMethodSpellings? Spellings { get; }

        /// <summary>
        /// Whether the leaves are no program's (<see cref="FoldConstants"/>): a <c>sizeof</c>, an <c>offsetof</c> or a
        /// <c>countof</c> the bind does not value stays as written for the program's fold, which refuses the one that has
        /// no value, as a name with no value stays (#4004).
        /// </summary>
        public bool Partial { get; }

        /// <summary>The leaves a function's body is folded with: the program's, with no value held by name yet.</summary>
        public FoldLeaves InFunction() => new(Bound, Spellings, Partial);

        public void Hold(string name, ConstantValue value) => (held ??= new Dictionary<string, ConstantValue>(StringComparer.Ordinal))[name] = value;

        public ConstantValue? Held(string name) => held?.GetValueOrDefault(name);

        /// <summary>A constant's name as its author spells it, as <c>Limits.Few</c> for <c>Limits::Few</c>.</summary>
        public string Spell(string name) => Spellings?.SpellVariable(name) ?? name;
    }

    /// <summary>
    /// Replaces zero-argument calls to functions named in <paramref name="values"/> with typed <c>i16</c> literals,
    /// folds enclosing constant expressions, and propagates any resulting constant value wrappers through the single
    /// <see cref="CallFolding"/> pass, leaving untouched functions reference-identical.
    /// </summary>
    public static ProgramSyntax SubstituteConstantCalls(ProgramSyntax program, IReadOnlyDictionary<string, int> values)
    {
        if (values.Count == 0)
        {
            return program;
        }

        var leaves = new FoldLeaves(ConstantNames.None, spellings: null, partial: true);
        var armSelection = new ConstantArmSelection();
        var rewriter = new ConstantCallRewriter(values);
        List<FunctionSyntax>? updated = null;
        HashSet<string>? rewrittenValueFunctions = null;

        for (var i = 0; i < program.Functions.Count; i++)
        {
            var original = program.Functions[i];
            if (original.IsExtern || !ContainsMatchingCall(original, values, zeroArgOnly: true))
            {
                continue;
            }

            var replaced = RewriteAndFoldFunction(original, rewriter, leaves, default, armSelection);
            updated ??= [.. program.Functions];
            updated[i] = replaced;
            if (InlineValueStatementContract.SingleReturnExpression(replaced) is not null)
            {
                (rewrittenValueFunctions ??= new HashSet<string>(StringComparer.Ordinal)).Add(replaced.Name);
            }
        }

        if (updated is null)
        {
            return program;
        }

        if (rewrittenValueFunctions is not null)
        {
            // Fold callers of rewritten value wrappers through the one canonical CallFolding rule (#2879),
            // touching only functions that transitively call a rewritten value function.
            var enumNames = program.Enums.Select(enumeration => enumeration.Name).ToHashSet(StringComparer.Ordinal);
            var seen = new HashSet<string>(rewrittenValueFunctions, StringComparer.Ordinal);
            var frontier = rewrittenValueFunctions;
            while (frontier.Count > 0)
            {
                var calls = new FoldCalls(
                    new CallFolding(
                        updated.ToDictionary(function => function.Name, StringComparer.Ordinal),
                        enumNames,
                        name => enumNames.Contains(name) ? "u8" : null,
                        leaves),
                    null);
                HashSet<string>? next = null;
                for (var i = 0; i < updated.Count; i++)
                {
                    var original = updated[i];
                    if (original.IsExtern || !ContainsMatchingCall(original, frontier, zeroArgOnly: false))
                    {
                        continue;
                    }

                    var replaced = RewriteAndFoldFunction(original, rewriter: null, leaves, calls, armSelection);
                    updated[i] = replaced;
                    if (InlineValueStatementContract.SingleReturnExpression(replaced) is not null
                        && seen.Add(replaced.Name))
                    {
                        (next ??= new HashSet<string>(StringComparer.Ordinal)).Add(replaced.Name);
                    }
                }

                if (next is null)
                {
                    break;
                }

                frontier = next;
            }
        }

        return program.With(functions: updated);
    }

    private static bool ContainsMatchingCall(FunctionSyntax function, IReadOnlyDictionary<string, int> targets, bool zeroArgOnly)
    {
        var finder = new CallNameFinder(name => targets.ContainsKey(name), zeroArgOnly);
        return ContainsMatchingCall(function, finder);
    }

    private static bool ContainsMatchingCall(FunctionSyntax function, IReadOnlySet<string> targets, bool zeroArgOnly)
    {
        var finder = new CallNameFinder(targets.Contains, zeroArgOnly);
        return ContainsMatchingCall(function, finder);
    }

    private static bool ContainsMatchingCall(FunctionSyntax function, CallNameFinder finder)
    {
        finder.Visit(function.Block);
        if (finder.Found)
        {
            return true;
        }

        foreach (var parameter in function.Parameters)
        {
            if (parameter.DefaultValue.HasValue)
            {
                finder.Visit(parameter.DefaultValue.Value);
                if (finder.Found)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static FunctionSyntax RewriteAndFoldFunction(
        FunctionSyntax original,
        ConstantCallRewriter? rewriter,
        FoldLeaves leaves,
        FoldCalls calls,
        ConstantArmSelection armSelection)
    {
        var block = rewriter is null ? original.Block : (BlockSyntax)rewriter.Rewrite(original.Block);
        var foldedBlock = (BlockSyntax)armSelection.Rewrite(FoldBlock(original.Name, block, leaves.InFunction(), calls));
        if (!original.Parameters.Any(parameter => parameter.DefaultValue.HasValue))
        {
            return original.WithBlock(foldedBlock);
        }

        var functionLeaves = leaves.InFunction();
        var parameters = original.Parameters.Select(parameter =>
            parameter.DefaultValue.HasValue
                ? new ParameterSyntax(
                    parameter.Type,
                    parameter.Name,
                    parameter.DefaultValue.Map(expression =>
                    {
                        var rewritten = rewriter is null ? expression : (ExpressionSyntax)rewriter.Rewrite(expression);
                        return (ExpressionSyntax)armSelection.Rewrite(FoldExpression(original.Name, rewritten, functionLeaves, calls));
                    }),
                    parameter.IsReceiver,
                    parameter.IsRef,
                    parameter.IsImplicitReceiver)
                {
                    ArrayLength = parameter.ArrayLength,
                    Attributes = parameter.Attributes,
                    ResultOf = parameter.ResultOf,
                    IsCompileTime = parameter.IsCompileTime,
                }.From(parameter)
                : parameter).ToList();
        return new FunctionSyntax(
            original.Type,
            original.Name,
            parameters,
            foldedBlock,
            original.IsExpressionBodied,
            original.IsInline,
            original.IsPure,
            original.IsExtern,
            original.Attributes,
            original.IsCompilerGenerated,
            returnsRef: original.ReturnsRef).From(original).Rebuilt(original);
    }

    private sealed class CallNameFinder(Func<string, bool> matches, bool zeroArgOnly) : SyntaxWalker
    {
        public bool Found { get; private set; }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            if (matches(node.Name) && (!zeroArgOnly || !node.Parameters.Any()))
            {
                Found = true;
                return;
            }

            base.VisitFunctionCall(node);
        }
    }

    private sealed class ConstantCallRewriter(IReadOnlyDictionary<string, int> values) : SyntaxRewriter
    {
        protected override ExpressionSyntax RewriteFunctionCallExpression(FunctionCall node)
        {
            if (values.TryGetValue(node.Name, out var value) && !node.Parameters.Any())
            {
                return new ConstantValue(value, "i16").Written(node).From(node);
            }

            return base.RewriteFunctionCallExpression(node);
        }
    }
}
