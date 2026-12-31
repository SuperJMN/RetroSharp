using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Keeps every <c>bool</c> exactly 0 or 1. The targets rely on it: <c>!flag</c> flips one bit and
/// <c>a &amp; b</c> on two flags is one AND. Only a value <see cref="BoolValues.IsBool"/> proves to
/// be a bool reaches <c>bool</c> storage, a <c>bool</c> constant, parameter or result, or a
/// <c>(bool)</c> cast; anything else, including a value whose type cannot be read here, is
/// rejected. A constant stored in a <c>u8</c>, <c>i8</c>, <c>u16</c> or <c>i16</c> carries that
/// type's suffix, if any, and fits its range. A <c>bool</c> is never incremented, added to, negated or complemented.
/// A value of one enum is never stored, passed or returned where another enum is declared, unless cast: both are
/// numbers, and the same member name can hold another value in each. An opaque enum takes a value of any of them, and a
/// value of it is stored in no other type unless cast.
/// An integer value whose type holds values its destination does not converts there without a cast only when what
/// a reader sees at the store, in the same function, proves it fits (<see cref="ProvenRange"/>, #3025).
/// A <c>string</c> is a compile-time constant with no storage (#2978): nothing holds one at run time (a local, a global,
/// a field, a <c>ref</c> or a result), a function takes one as a parameter, which it does not write and which each call
/// gives (<see cref="CompileTimeParameters"/>), it converts to and from nothing else, and it takes only <c>==</c> and <c>!=</c> with another
/// string. A choice of strings is decided on the folded program (<see cref="ParameterSubstitution.RequireStringsDecided"/>).
/// </summary>
internal static class BoolConversionValidator
{
    private const string BoolType = "bool";

    private const string StringType = ExpressionTypes.StringType;

    private const string CompileTimeOnly = "Strings are compile-time only for now: ";

    private static readonly HashSet<string> IntegerTypes = ["u8", "i8", "u16", "i16"];

    public static IReadOnlyList<Diagnostic> Validate(ProgramSyntax program, NameBinding binding)
    {
        var (boolErrors, integerErrors) = Check(program, binding);
        return [.. boolErrors.Concat(integerErrors).Distinct()];
    }

    /// <summary>
    /// Checks the program the SDK generated or rewrote, which authored validation never saw. The
    /// targets trust bool storage, so generated code that breaks the rule is a compiler defect. The program is folded,
    /// so it holds no constant names for the bind to value and every wide enum is already replaced by its storage type.
    /// </summary>
    public static void AssertGenerated(ProgramSyntax program)
    {
        var errors = Check(program, binding: null).Bools;
        if (errors.Count != 0)
        {
            throw new InternalCompilerError(
                "Internal compiler error: generated code stores a value that is not known to be a bool in bool storage."
                + Environment.NewLine
                + string.Join(Environment.NewLine, errors.Select(error => error.Message).Distinct(StringComparer.Ordinal)));
        }
    }

    private static (List<Diagnostic> Bools, List<Diagnostic> Integers) Check(ProgramSyntax program, NameBinding? binding)
    {
        var boolErrors = new List<Diagnostic>();
        var integerErrors = new List<Diagnostic>();
        new Checker(program, binding, boolErrors, integerErrors).CheckProgram();
        return (boolErrors, integerErrors);
    }

    private enum ValueKind
    {
        Unknown,
        Bool,
        Integer,
    }

    private sealed class Checker
    {
        private readonly ProgramSyntax program;
        private readonly List<Diagnostic> errors;
        private readonly List<Diagnostic> integerErrors;
        private readonly Dictionary<ExpressionSyntax, (int Index, bool FromStore)> literalSlots = new(ReferenceEqualityComparer.Instance);
        private readonly ExpressionTypes types;
        private readonly ArgumentApplicability applicability;
        private readonly IReadOnlyDictionary<string, EnumSyntax> enums;
        private readonly IReadOnlyDictionary<string, FunctionSyntax> functions;
        private readonly TypeScope globals;
        private readonly StaticMethodSpellings spellings;
        private readonly ProvenRange proven;
        private FunctionSyntax? currentFunction;
        private HashSet<string> aliases = new(StringComparer.Ordinal);

        public Checker(ProgramSyntax program, NameBinding? binding, List<Diagnostic> errors, List<Diagnostic> integerErrors)
        {
            this.program = program;
            this.errors = errors;
            this.integerErrors = integerErrors;
            spellings = StaticMethodSpellings.Build(program);
            types = new ExpressionTypes(program, binding);
            // No storage holds an interface (StaticInterfaceLowerer refuses it), so no interface is ever the declared type.
            applicability = ArgumentApplicability.Of(program);
            globals = types.ProgramScope(binding?.Names ?? ConstantNames.None);
            proven = new ProvenRange(types, program.Enums, globals, ProgramEffects.Of(program, binding));
            enums = program.Enums.DistinctBy(syntax => syntax.Name, StringComparer.Ordinal).ToDictionary(syntax => syntax.Name, StringComparer.Ordinal);
            functions = ProgramFunctions.Of(program);
        }

        public void CheckProgram()
        {
            // Every global is declared before any is checked (ProgramScope), so a constant or declaration that reads a later
            // one sees its type and value.
            foreach (var constant in program.Constants)
            {
                CheckConstantValue(constant, globals);
            }

            foreach (var member in program.Enums.SelectMany(enumSyntax => enumSyntax.Members))
            {
                member.Value.Execute(value => CheckExpression(value, globals));
            }

            foreach (var structure in program.Structs)
            {
                foreach (var field in structure.Fields)
                {
                    field.ArrayLength.Execute(value => CheckExpression(value, globals));
                    if (field.Type == StringType)
                    {
                        StringError(field.Span, $"field '{spellings.TypeName(structure.Name)}.{field.Name}' would hold one at run time. Name it with `const string {field.Name} = \"...\";` instead.");
                    }
                }
            }

            foreach (var declaration in program.TopLevelDeclarations)
            {
                CheckDeclaration(declaration, globals);
            }

            foreach (var function in program.Functions)
            {
                CheckStringSignature(function);
                var scope = globals.CreateChild();
                foreach (var parameter in function.Parameters)
                {
                    parameter.ArrayLength.Execute(value => CheckExpression(value, scope));
                    parameter.DefaultValue.Execute(value =>
                    {
                        CheckExpression(value, scope);
                        CheckStore(parameter.Type, value, Destination.Parameter(parameter.Name, spellings.Spell(function.Name)), scope);
                    });
                    scope.Declare(parameter.Name, parameter.Type);
                }

                currentFunction = function;
                aliases = ProvenRange.Aliases(function);
                proven.Walk(function.Block, scope, aliases, CheckStatement);
                currentFunction = null;
            }
        }

        private void StringError(SourceSpan span, string message) =>
            integerErrors.Add(Diagnostics.At(span, DiagnosticCodes.StringUse, CompileTimeOnly + message));

        // A string parameter takes its value where each call is expanded (CompileTimeParameters), or where a target
        // intrinsic reads it as a compile-time operand, which an extern's is; a result or a ref would be storage.
        private void CheckStringSignature(FunctionSyntax function)
        {
            var name = spellings.Spell(function.Name);
            foreach (var parameter in function.Parameters.Where(parameter => parameter.Type == StringType && (parameter.IsRef || parameter.ArrayLength.HasValue)))
            {
                StringError(parameter.Span, parameter.ArrayLength.HasValue
                    ? $"array parameter '{spellings.Variable(parameter.Name)}' of '{name}' would hold strings at run time. Pass a fixed byte array such as `u8 {spellings.Variable(parameter.Name)}[N]` instead."
                    : $"parameter '{spellings.Variable(parameter.Name)}' of '{name}' would refer to one at run time. Take it as `string {spellings.Variable(parameter.Name)}`.");
            }

            if (function.Type == StringType)
            {
                StringError(function.Span, $"'{name}' would return one at run time. Take the string as a `string` parameter, or name it with `const string`.");
            }
        }

        // A value of a string where another type receives it, or of another type where a string does: neither converts.
        private bool ReportStringStore(string destinationType, ExpressionSyntax value, Destination destination, TypeScope scope)
        {
            var valueType = types.Of(value, scope).Type;
            if ((valueType == StringType) == (destinationType == StringType) || valueType is null)
            {
                return false;
            }

            var written = ExpressionSourceText.Write(value, currentFunction, spellings);
            integerErrors.Add(Diagnostics.At(value.Span, DiagnosticCodes.StringUse, valueType == StringType
                ? $"Cannot store '{written}', a string, in {destination.Place(spellings.TypeName(destinationType))}: a string converts to no other type."
                : $"Cannot store '{written}', a value of type '{spellings.TypeName(valueType)}', in {destination.Place(StringType)}: only a string is a string. Write one, such as \"name\"."));
            return true;
        }

        // A string takes only == and != with another string; a choice of strings made at run time is refused once the
        // program is folded (ParameterSubstitution.RequireStringsDecided), where every constant condition has its value.
        private void CheckStringOperation(ExpressionSyntax expression, TypeScope scope)
        {
            bool IsString(ExpressionSyntax operand) => types.Of(operand, scope).Type == StringType;
            string Written() => ExpressionSourceText.Write(expression, currentFunction, spellings);
            switch (expression)
            {
                case BinaryExpressionSyntax binary when IsString(binary.Left) || IsString(binary.Right):
                    if (binary.Operator.Symbol is not ("==" or "!=") || !IsString(binary.Left) || !IsString(binary.Right))
                    {
                        integerErrors.Add(Diagnostics.At(binary.Span, DiagnosticCodes.StringUse,
                            $"'{Written()}' applies '{binary.Operator.Symbol}' to a string and {(IsString(binary.Left) && IsString(binary.Right) ? "another" : "a value that is not one")}: a string takes only == and != with another string."));
                    }

                    break;
                case UnaryExpressionSyntax unary when IsString(unary.Operand):
                    integerErrors.Add(Diagnostics.At(unary.Span, DiagnosticCodes.StringUse, $"'{Written()}' applies '{unary.OperatorSymbol}' to a string: a string takes only == and != with another string."));
                    break;
                case CastSyntax cast when cast.Type == StringType || IsString(cast.Expression):
                    integerErrors.Add(Diagnostics.At(cast.Span, DiagnosticCodes.StringUse, $"'{Written()}' casts {(cast.Type == StringType ? "to" : "from")} a string: a string converts to and from no other type."));
                    break;
            }
        }

        // A constant without a type takes its value's, so only an annotated one stores its value in another type.
        private void CheckConstantValue(ConstDeclarationSyntax constant, TypeScope scope)
        {
            CheckExpression(constant.Value, scope);
            constant.TypeAnnotation.Execute(type => CheckStore(type, constant.Value, Destination.Named("constant", constant.Name), scope));
        }

        private void CheckStatement(StatementSyntax statement, TypeScope scope)
        {
            switch (statement)
            {
                case ConstDeclarationSyntax constant:
                    CheckConstantValue(constant, scope);
                    break;
                case DeclarationSyntax declaration:
                    CheckDeclaration(declaration, scope);
                    break;
                case ExpressionStatementSyntax expression:
                    CheckExpression(expression.Expression, scope);
                    break;
                case IfElseSyntax conditional:
                    CheckExpression(conditional.Condition, scope);
                    break;
                case WhileSyntax loop:
                    CheckExpression(loop.Condition, scope);
                    break;
                case DoWhileSyntax loop:
                    CheckExpression(loop.Condition, scope);
                    break;
                case ForSyntax loop:
                    loop.Condition.Execute(value => CheckExpression(value, scope));
                    loop.Increment.Execute(value => CheckExpression(value, scope));
                    break;
                case RangeForSyntax loop when loop.Type == BoolType:
                    CheckExpression(loop.Start, scope);
                    CheckExpression(loop.End, scope);
                    errors.Add(Diagnostics.At(loop.Span, DiagnosticCodes.BoolConversion, $"Cannot count with bool '{spellings.Variable(loop.Identifier)}' in a range for: a bool is always 0 or 1, and a range for steps a number. Count with a u8 and compare it, or loop over false and true explicitly."));
                    break;
                case RangeForSyntax loop when types.IsOpaque(loop.Type):
                    integerErrors.Add(Diagnostics.At(loop.Span, DiagnosticCodes.EnumConversion, $"Cannot count with '{spellings.Variable(loop.Identifier)}' in a range for: its type '{spellings.TypeName(loop.Type)}' is an opaque enum, which is no number. Count with an integer such as a u8 and store it in a '{spellings.TypeName(loop.Type)}'."));
                    break;
                case SwitchSyntax switchSyntax:
                    CheckExpression(switchSyntax.Subject, scope);
                    foreach (var pattern in switchSyntax.Cases.SelectMany(item => item.Patterns))
                    {
                        CheckExpression(pattern.Start, scope);
                        pattern.End.Execute(value => CheckExpression(value, scope));
                    }

                    break;
                case ReturnSyntax returnSyntax:
                    returnSyntax.Expression.Execute(value =>
                    {
                        CheckExpression(value, scope);
                        var result = Destination.Result(spellings.Spell(currentFunction!.Name));
                        if (ReportAggregateStore(currentFunction.Type, value, result, scope))
                        {
                            return;
                        }

                        if (currentFunction is { Type: BoolType } function && !IsBoolValue(value, scope))
                        {
                            errors.Add(Diagnostics.At(value.Span, DiagnosticCodes.BoolConversion, $"Cannot return {Describe(value, scope)} from bool helper '{spellings.Spell(function.Name)}': a bool is always 0 or 1. Return a comparison such as `value != 0`, or true or false."));
                        }

                        if (!ReportEnumStore(currentFunction.Type, value, result, scope))
                        {
                            ReportIntegerStore(currentFunction.Type, value, result, scope);
                        }
                    });
                    break;
            }
        }

        private void CheckDeclaration(DeclarationSyntax declaration, TypeScope scope)
        {
            declaration.ArrayLength.Execute(value => CheckExpression(value, scope));
            var staticField = program.IsStaticField(declaration.Name) ? spellings.SpellVariable(declaration.Name) : null;
            var destination = declaration.CompilerStorage is { } origin
                ? Destination.CompilerSlot(origin.Reason)
                : staticField is not null
                    ? Destination.Named("static field", staticField)
                    : Destination.Variable(spellings.Variable(declaration.Name));
            if (declaration.Type == StringType)
            {
                var name = staticField ?? spellings.Variable(declaration.Name);
                var place = staticField is not null ? "field" : currentFunction is null ? "global" : "local";
                StringError(declaration.Span, declaration.ArrayLength.HasValue
                    ? $"{(declaration.IsConstArray ? "const array" : place)} '{name}' would hold them at run time, and an array of strings has no form yet. Name each string with `const string` and choose among them with ==."
                    : place == "local"
                        ? $"local '{name}' would hold one at run time. Use the string, or the parameter it comes from, where it is needed, or name it with `const string {name} = \"...\";`."
                        : $"{place} '{name}' would hold one at run time. Declare it `const string` instead.");
                return;
            }

            declaration.Initialization.Execute(initializer =>
            {
                CheckExpression(initializer, scope);

                // A ref local is another name for its target, not a store: FixedAggregateRefValidator judges the target, but
                // an enum's type here, since what stores the enum has taken its place by then.
                if (declaration.IsRefLocal)
                {
                    if (initializer is RefArgumentSyntax reference
                        && types.Of(reference.Target, scope) is { Error: null, DeclaredType: { } target }
                        && target != declaration.Type && (EnumOf(target) ?? EnumOf(declaration.Type)) is not null)
                    {
                        integerErrors.Add(Diagnostics.At(initializer.Span, DiagnosticCodes.FixedAggregateRefViolation,
                            FixedAggregateRefValidator.AliasOfOtherType(declaration, target, spellings)));
                    }

                    return;
                }

                if (declaration.ArrayLength.HasValue && initializer is ArrayInitializerSyntax array)
                {
                    foreach (var element in array.Elements)
                    {
                        CheckStore(declaration.Type, element, Destination.Element(staticField ?? spellings.Variable(declaration.Name)), scope);
                    }
                }
                else
                {
                    CheckStore(declaration.Type, initializer, destination, scope, typeFollowsValue: declaration.IsImmutable);
                }
            });

            // A let of values of one enum is that enum, as `let a = A.Y;` is. One whose parts carry several enums, as
            // `let a = c ? A.X : B.P;` does, holds its first part's, and every other enum in it is an error there, unless
            // one is opaque, which the others convert to. (A const array, also immutable, holds elements, which carry no
            // enum here.)
            var letEnum = declaration is { IsImmutable: true, Initialization.HasValue: true }
                ? EnumParts(declaration.Initialization.Value, scope).Select(part => part.Type).OrderBy(type => !types.IsOpaque(type)).FirstOrDefault()
                : null;
            if (letEnum is not null
                && !ReportEnumStore(letEnum, declaration.Initialization.Value, destination, scope, isLet: true)
                && types.IsOpaque(letEnum))
            {
                // The numbers chosen beside a value of an opaque enum are stored in that enum.
                ReportIntegerStore(letEnum, declaration.Initialization.Value, destination, scope);
            }
        }

        // A value stored where a declared type receives it: storage, a parameter or a result.
        // A let takes the type its value gives (`~200` is a u8 whatever its value), so its range is not a store to check;
        // a suffixed literal is checked against its own suffix wherever it stands.
        private void CheckStore(string destinationType, ExpressionSyntax value, Destination destination, TypeScope scope, bool typeFollowsValue = false)
        {
            // A value whose type does not convert to the declared one is that error alone (a let takes its value's type).
            if (ReportStringStore(destinationType, value, destination, scope)
                || !typeFollowsValue && ReportAggregateStore(destinationType, value, destination, scope))
            {
                return;
            }

            // An initializer builds the type it names, or else the declared one; its fields are stores into that type.
            if (value is StructInitializerSyntax structure)
            {
                if (types.FieldsOf(structure.Type ?? destinationType) is { } fields)
                {
                    foreach (var field in structure.Fields)
                    {
                        if (fields.TryGetValue(field.Name, out var fieldType))
                        {
                            CheckStore(fieldType, field.Expression, destination.Field(field.Name), scope);
                        }
                    }
                }

                return;
            }

            if (destinationType == BoolType && !IsBoolValue(value, scope))
            {
                errors.Add(Diagnostics.At(value.Span, DiagnosticCodes.BoolConversion, $"Cannot store {Describe(value, scope)} in {destination.Place(BoolType)}: a bool is always 0 or 1. Use a comparison such as `value != 0`, or true or false."));
            }

            // A value of another enum does not convert whatever its number, so that is its one error.
            var otherEnum = ReportEnumStore(destinationType, value, destination, scope);
            if (!typeFollowsValue)
            {
                if (!otherEnum)
                {
                    ReportIntegerStore(destinationType, value, destination, scope);
                }
            }
            else if (TryGetIntegerLiteralSuffixType(value, out var suffixType, out _))
            {
                // The let takes the suffix's type, so only the literal's own range is left to check.
                Report(RangeErrors(suffixType, value, destination, scope, bitPattern: false, suffixOnly: true));
            }
        }

        // The place a value is stored in, described once for every message. Template places the declared type
        // ({0}); Subject names the place without it, so a field of it reads "field 'X' of <Subject>"; Path is the
        // dotted path when the place is a variable or a chain of fields; CanWiden says whether a wider type is an option.
        private sealed record Destination(string Template, string Subject, string? Path, bool CanWiden)
        {
            public static Destination Variable(string path) => new($"{{0}} '{path}'", $"'{path}'", path, true);

            public static Destination Element(string array) => new($"an element of '{array}' ({{0}})", $"an element of '{array}'", null, true);

            public static Destination Named(string kind, string name) => new($"{{0}} {kind} '{name}'", $"{kind} '{name}'", null, true);

            public static Destination Parameter(string name, string function) =>
                new($"{{0}} parameter '{name}' of '{function}'", $"parameter '{name}' of '{function}'", null, false);

            public static Destination Result(string function) => new($"the {{0}} result of '{function}'", $"the result of '{function}'", null, false);

            public static Destination Cast => new("a cast to {0}", "a cast", null, false);

            // A slot the compiler made names the statement and field it holds, not its own generated name.
            public static Destination CompilerSlot(string reason) => new($"{{0}} ({reason})", $"the slot ({reason})", null, true);

            public Destination Field(string name) => Path is { } path
                ? Variable($"{path}.{name}")
                : new($"{{0}} field '{name}' of {Subject}", $"field '{name}' of {Subject}", null, CanWiden);

            public string Place(string type) => Template.Replace("{0}", type);
        }

        // A constant stored in a u8, i8, u16 or i16 must fit its range; a suffixed literal is decided by SuffixedLiteralError.
        // Any other integer value must be proved to fit (ReportUnprovenFit).
        private void ReportIntegerStore(string declaredType, ExpressionSyntax value, Destination destination, TypeScope scope)
        {
            // An enum holds what the integer that stores it holds, whatever its members are, and is named as one.
            var destinationType = types.DeclaredValue(declaredType).Type!;
            if (EnumOf(declaredType) is { } destinationEnum)
            {
                destinationType = IntegerTypes.Contains(destinationType) ? destinationType : "u8";
                destination = destination with { Template = destination.Place(EnumPlace(destinationEnum)), CanWiden = false };
            }

            if (value is BinaryExpressionSyntax { Compound: not null } operation)
            {
                ReportCompoundStore(destinationType, operation, destination, scope);
                return;
            }

            Report(RangeErrors(destinationType, value, destination, scope, bitPattern: false, suffixOnly: false));
            ReportUnprovenFit(destinationType, value, destination, scope);
        }

        // `x op= v`, whose long form `x op v` the parser writes for some operators, converts nothing when `x op v` has
        // x's type, as `x + 1` or `flags & ~Mask` on a u8; otherwise it stores v into x's type, as C# judges it. One
        // that mixes i16 and u16 is that operation's error alone, as `x = x op v` is (Resolver.CheckMixedWords).
        private void ReportCompoundStore(string declaredType, BinaryExpressionSyntax operation, Destination destination, TypeScope scope)
        {
            var destinationType = types.DeclaredValue(declaredType).Type!;
            if (types.Of(operation, scope) is { Kind: not ExpressionTypes.TypeFailure.MixedWordValues } result && result.Type != destinationType)
            {
                ReportIntegerStore(destinationType, operation.Right, destination, scope);
            }
        }

        // A value whose integer type holds values the destination's does not, which a constant does not give, converts
        // only when the function proves it fits (ProvenRange). A ?: or a switch that is not constant stores each branch
        // and arm on its own, so the error is at the one that may not fit.
        private void ReportUnprovenFit(string destinationType, ExpressionSyntax value, Destination destination, TypeScope scope)
        {
            if (!IntegerRange.TryGet(destinationType, out var low, out var high) || ProvenRange.IsConstant(value, scope))
            {
                return;
            }

            switch (value)
            {
                case ConditionalExpressionSyntax conditional:
                    ReportUnprovenFit(destinationType, conditional.WhenTrue, destination, scope);
                    ReportUnprovenFit(destinationType, conditional.WhenFalse, destination, scope);
                    return;
                case SwitchExpressionSyntax switchExpression:
                    foreach (var arm in switchExpression.Arms)
                    {
                        ReportUnprovenFit(destinationType, arm.Value, destination, scope.CreateCase(arm.Patterns));
                    }

                    switchExpression.DefaultValue.Execute(fallback => ReportUnprovenFit(destinationType, fallback, destination, scope));
                    return;
            }

            if (types.Of(value, scope) is not { Error: null, Type: { } type }
                || !IntegerRange.TryGet(type, out var min, out var max)
                || IntegerRange.Holds(destinationType, min, max)
                || proven.Of(value, scope) is { } range && range.Min >= low && range.Max <= high)
            {
                return;
            }

            var written = ExpressionSourceText.Write(value, currentFunction, spellings);
            var cast = value is IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax or FunctionCall or ConstantSyntax
                ? $"({destinationType}){written}"
                : $"({destinationType})({written})";
            var function = currentFunction is not null && spellings.AuthoredName(currentFunction) is { } name ? $"in function '{name}' " : string.Empty;
            var widen = destination.CanWiden ? ", check its range in an enclosing if, or store it in a wider type" : ", or check its range in an enclosing if";
            integerErrors.Add(Diagnostics.At(value.Span, DiagnosticCodes.ValueMayNotFit,
                $"Cannot store '{written}', a value of type {type} ({min}..{max}), in {destination.Place(destinationType)} ({low}..{high}): nothing {function}proves it fits. Write {cast} to keep the bits {destinationType} holds{widen}."));
        }

        // A value whose type the rule that judges an argument (ArgumentApplicability) does not let in where a scalar, an
        // enum, a struct is declared: a struct or union where a number, an enum or a bool is, or any
        // other type than its own where a struct is, as `b = a;` of two structs or `b = 5;`. An initializer is a
        // value of the type it names. A union destination is the union lowering's, which selects the case a value
        // converts to by the same rule (CasesTaking) and reports one that is none first. Whether it reported.
        private bool ReportAggregateStore(string destinationType, ExpressionSyntax value, Destination destination, TypeScope scope)
        {
            var scalar = LetTypeInference.IsScalarOrEnumType(destinationType, enums.Keys);
            var valueType = types.Of(value, scope);
            if (!scalar && types.FieldsOf(destinationType) is null
                || valueType is not { Error: null, DeclaredType: { } type }
                || applicability.Match(valueType with { Type = type }, destinationType) != ArgumentMatch.None)
            {
                return false;
            }

            var written = ExpressionSourceText.Write(value, currentFunction, spellings);
            var place = EnumOf(destinationType) is { } destinationEnum ? EnumPlace(destinationEnum) : spellings.TypeName(destinationType);
            // A union has no fields of its own: a field is a case's, which a type pattern selects.
            var reason = types.IsOpaque(type)
                ? $"an opaque enum converts to no other type. Store it in a '{spellings.TypeName(type)}'{(scalar && destinationType != BoolType ? $", or cast it, as in ({spellings.TypeName(destinationType)}){(value is IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax or FunctionCall ? written : $"({written})")}, to use its number" : string.Empty)}."
                : !scalar
                ? $"only a value of type '{place}' stores there. Build one, such as {place} {{ ... }}, instead."
                : program.Unions.Any(union => union.Name == type)
                    ? "it converts to no number or enum. Select one of its cases with a type pattern and store a field of that case instead."
                    : "it converts to no number or enum. Store one of its fields instead.";
            integerErrors.Add(Diagnostics.At(value.Span, DiagnosticCodes.StructCopyMismatch, $"Cannot store '{written}', a value of type '{spellings.TypeName(type)}', in {destination.Place(place)}: {reason}"));
            return true;
        }

        // A value of one enum where another is declared, unless cast: the member name it reads as can hold another
        // value there. Each part of the value that carries an enum is checked; a number converts to an enum and back,
        // so literals and arithmetic stay accepted. Generated code is not held to it: AssertGenerated leaves it out.
        // Returns whether it reported.
        private bool ReportEnumStore(string destinationType, ExpressionSyntax value, Destination destination, TypeScope scope, bool isLet = false)
        {
            if (EnumOf(destinationType) is not { } destinationEnum || types.IsOpaque(destinationEnum))
            {
                return false;
            }

            var expected = enums[destinationEnum];
            var target = EnumName(destinationEnum);
            var place = currentFunction is not null && spellings.AuthoredName(currentFunction) is { } function ? $" in function '{function}'" : string.Empty;
            var others = EnumParts(value, scope).Where(part => part.Type != destinationEnum).ToList();
            foreach (var (part, type) in others)
            {
                var written = ExpressionSourceText.Write(part, currentFunction, spellings);
                // A member the expected enum declares too is that member; a cast would keep the number, not the name.
                var advice = part is MemberAccessSyntax { Target: IdentifierSyntax owner } member
                             && owner.Identifier == type
                             && expected.Members.Any(item => item.Name == member.Member)
                    ? $"Write {target}.{member.Member}."
                    : $"Write a member of {target}{(expected.Members.FirstOrDefault() is { } first ? $", such as {target}.{first.Name}," : string.Empty)} or, to keep its number, {(isLet ? "cast this part" : "cast it")}: ({target})({written}).";
                integerErrors.Add(Diagnostics.At(part.Span, DiagnosticCodes.EnumConversion, $"Cannot store '{written}'{place}, a value of enum {EnumName(type)}, in {destination.Place($"enum {target}")}: one enum does not convert to another, and their members can hold different values. {advice}"));
            }

            return others.Count != 0;
        }

        // The parts of a value that carry an enum: the value, or each branch of a conditional or a switch and each
        // operand of '|', '&' and '^', which keep their operands' enum. A cast or any other operation gives a number.
        private IEnumerable<(ExpressionSyntax Part, string Type)> EnumParts(ExpressionSyntax value, TypeScope scope) => value switch
        {
            ConditionalExpressionSyntax conditional => EnumParts(conditional.WhenTrue, scope).Concat(EnumParts(conditional.WhenFalse, scope)),
            SwitchExpressionSyntax switchExpression => switchExpression.Arms.SelectMany(arm => EnumParts(arm.Value, scope.CreateCase(arm.Patterns)))
                .Concat(switchExpression.DefaultValue.HasValue ? EnumParts(switchExpression.DefaultValue.Value, scope) : []),
            BinaryExpressionSyntax { Operator.Symbol: "|" or "&" or "^" } binary => EnumParts(binary.Left, scope).Concat(EnumParts(binary.Right, scope)),
            _ => types.Of(value, scope).EnumOf(enums.ContainsKey) is { } type ? [(value, type)] : [],
        };

        // The enum a type names; null for any other type. Type aliases are resolved by now.
        private string? EnumOf(string? type) => type is not null && enums.ContainsKey(type) ? type : null;

        // An enum as its author writes it. A name another type shares, such as a game's Effect beside the SDK's,
        // is written with its namespace: RetroSharp.Portable2D.Effect.
        private string EnumName(string type) => spellings.TypeName(type);

        // An enum as the declared type of a place; an opaque one is a type of its own, whose members are not its values.
        private string EnumPlace(string type) => types.IsOpaque(type) ? EnumName(type) : $"enum {EnumName(type)}";

        private void Report(IEnumerable<(ExpressionSyntax At, bool IsLiteral, string Message)> found)
        {
            foreach (var (at, isLiteral, message) in found)
            {
                if (isLiteral)
                {
                    ReportLiteral(at, message, fromStore: true);
                }
                else
                {
                    integerErrors.Add(RangeDiagnostic(at, message));
                }
            }
        }

        private static Diagnostic RangeDiagnostic(ExpressionSyntax at, string message) =>
            Diagnostics.At(at.Span, DiagnosticCodes.ConstantOutOfRange, message);

        // One message per suffixed literal, whichever of the walk and the store reaches it first: the store's names
        // its destination and replaces the walk's.
        private void ReportLiteral(ExpressionSyntax literal, string message, bool fromStore)
        {
            if (!literalSlots.TryGetValue(literal, out var slot))
            {
                literalSlots[literal] = (integerErrors.Count, fromStore);
                integerErrors.Add(RangeDiagnostic(literal, message));
            }
            else if (fromStore && !slot.FromStore)
            {
                integerErrors[slot.Index] = RangeDiagnostic(literal, message);
                literalSlots[literal] = (slot.Index, true);
            }
        }

        // The constant value the compiler knows for a store is checked as a whole; a conditional that is not constant
        // stores each of its branches. A cast takes a bit pattern, so it accepts any value of the type's width.
        // With suffixOnly, only the suffixed literals of the branches are checked: the whole was checked as a constant.
        private IEnumerable<(ExpressionSyntax At, bool IsLiteral, string Message)> RangeErrors(string destinationType, ExpressionSyntax value, Destination destination, TypeScope scope, bool bitPattern, bool suffixOnly)
        {
            if (!IntegerRange.TryGet(destinationType, out var min, out var max))
            {
                return [];
            }

            // A suffixed literal is decided once by SuffixedLiteralError, never by the range check. At a store,
            // so is the literal a cast takes.
            var literal = !bitPattern && value is CastSyntax cast ? cast.Expression : value;
            if (TryGetIntegerLiteralSuffixType(literal, out _, out _))
            {
                if (!bitPattern && SuffixedLiteralError(literal, destinationType, destination, ownRangeOnly: !ReferenceEquals(literal, value)) is { } mismatch)
                {
                    return [(literal, true, mismatch)];
                }

                if (ReferenceEquals(literal, value))
                {
                    return [];
                }
            }

            // A value that left its type is stored as a variable of that type is, whatever range it then has.
            if (!suffixOnly && ConstantEvaluator.KnownInteger(value, scope) is { } constantValue)
            {
                var errors = RangeError(destinationType, value, constantValue, min, max, destination, bitPattern) is { } error
                    ? [(value, false, error)]
                    : new List<(ExpressionSyntax At, bool IsLiteral, string Message)>();
                // A constant selection is checked as a whole, and each of its values for the suffix it carries.
                return errors.Concat(Selected(suffixOnly: true));
            }

            return Selected(suffixOnly);

            // The errors of the values a ?: or a switch selects; none for any other value.
            IEnumerable<(ExpressionSyntax At, bool IsLiteral, string Message)> Selected(bool suffixOnly)
            {
                return value switch
                {
                    ConditionalExpressionSyntax conditional => Errors(conditional.WhenTrue, scope).Concat(Errors(conditional.WhenFalse, scope)),
                    SwitchExpressionSyntax switchExpression => switchExpression.Arms.SelectMany(arm => Errors(arm.Value, scope.CreateCase(arm.Patterns)))
                        .Concat(switchExpression.DefaultValue.HasValue ? Errors(switchExpression.DefaultValue.Value, scope) : []),
                    _ => [],
                };

                IEnumerable<(ExpressionSyntax At, bool IsLiteral, string Message)> Errors(ExpressionSyntax selected, TypeScope within) =>
                    RangeErrors(destinationType, selected, destination, within, bitPattern, suffixOnly);
            }
        }

        private string? RangeError(string type, ExpressionSyntax source, int value, int min, int max, Destination destination, bool bitPattern)
        {
            var bits = max <= byte.MaxValue ? 8 : 16;
            var bitMin = -(1 << (bits - 1));
            var bitMax = (1 << bits) - 1;
            var (allowedMin, allowedMax) = bitPattern ? (bitMin, bitMax) : (min, max);
            if (value >= allowedMin && value <= allowedMax)
            {
                return null;
            }

            // The destination is the first name the message quotes, which is where the error is placed.
            var written = ExpressionSourceText.Write(source, null, spellings);
            var subject = source is ConstantSyntax or UnaryExpressionSyntax { Operand: ConstantSyntax }
                ? $"Constant {written}"
                : $"Constant {written} ({value})";
            var advice = !bitPattern && value >= bitMin && value <= bitMax
                ? $"Write ({type}){(source is ConstantSyntax or IdentifierSyntax or UnaryExpressionSyntax { Operand: ConstantSyntax } ? BareLiteral(written) : $"({written})")} to store its bit pattern"
                : $"Use a value in that range";
            var wider = destination.CanWiden && bits == 8 ? ", or store it in a wider type" : string.Empty;
            return $"{subject} does not fit {destination.Place(type)} (allowed {allowedMin}..{allowedMax}). {advice}{wider}.";
        }

        private static string BareLiteral(string text) =>
            IntegerLiteral.TryGetSuffixType(text, out var suffix) ? text[..^suffix.Length] : text;

        // The one diagnostic of a suffixed integer literal, with the sign that directly precedes it. Without a
        // destination it is the literal's own range: a suffixed literal holds what its suffix type holds, wherever it
        // stands. At a store of an integer type the own-range error names the destination, and a literal that fits
        // its own type gets the suffix mismatch. The store and the walk both report a literal through ReportLiteral,
        // which keeps one message per literal, the store's.
        private static string? SuffixedLiteralError(ExpressionSyntax expression, string? destinationType = null, Destination? destination = null, bool ownRangeOnly = false)
        {
            if (!TryGetIntegerLiteralSuffixType(expression, out var type, out var text)
                || !ConstantFolder.TryReadLiteral(expression, out var value)
                || !IntegerRange.TryGet(type, out var min, out var max))
            {
                return null;
            }

            var bits = max <= byte.MaxValue ? 8 : 16;
            var bare = text.Length > 1 && text[0] is ('+' or '-') && text[1] is ('+' or '-') ? value.ToString() : BareLiteral(text);
            var written = ExpressionSourceText.Write(expression);
            if (value < min || value > max)
            {
                var advice = value >= -(1 << (bits - 1)) && value < (1 << bits)
                    ? $"Write ({type}){bare} for its bit pattern"
                    : "Write a value in that range, or the suffix of a type that holds it";
                // At a store the destination is the first name quoted, which is where the error is placed.
                return destinationType is null || destination is null
                    ? $"Integer literal {written} does not fit {type} (allowed {min}..{max}). {advice}."
                    : $"Cannot store {written} in {destination.Place(destinationType)}: integer literal {written} does not fit {type} (allowed {min}..{max}). {advice}.";
            }

            if (ownRangeOnly
                || destination is null
                || destinationType is null
                || string.Equals(type, destinationType, StringComparison.Ordinal)
                || !IntegerRange.TryGet(destinationType, out var destinationMin, out var destinationMax))
            {
                return null;
            }

            var destinationBits = destinationMax <= byte.MaxValue ? 8 : 16;
            var head = $"Integer literal {written} has suffix '{type}' but is stored in {destination.Place(destinationType)}.";
            if (value >= destinationMin && value <= destinationMax)
            {
                return $"{head} Write {bare} or {bare}{destinationType}.";
            }

            return value >= -(1 << (destinationBits - 1)) && value < (1 << destinationBits)
                ? $"{head} It does not fit {destinationType} (allowed {destinationMin}..{destinationMax}). Write ({destinationType}){bare} for its bit pattern."
                : $"{head} It does not fit {destinationType} (allowed {destinationMin}..{destinationMax}). Write a value in that range{(destination.CanWiden && destinationBits == 8 ? ", or store it in a wider type" : string.Empty)}.";
        }

        // The suffix of an integer literal, with the literal as written, sign included.
        private static bool TryGetIntegerLiteralSuffixType(ExpressionSyntax expression, out string suffixType, out string text)
        {
            switch (expression)
            {
                case ConstantSyntax constant:
                    text = Convert.ToString(constant.Value) ?? string.Empty;
                    return IntegerLiteral.TryGetSuffixType(text, out suffixType);
                case UnaryExpressionSyntax { OperatorSymbol: ("-" or "+") and var sign, Operand: var operand }
                    when TryGetIntegerLiteralSuffixType(operand, out suffixType, out var inner):
                    text = sign + inner;
                    return true;
                default:
                    suffixType = string.Empty;
                    text = string.Empty;
                    return false;
            }
        }

        private bool IsBoolValue(ExpressionSyntax value, TypeScope scope) =>
            BoolValues.IsBool(value, leaf => types.Of(leaf, scope).Type, arm => IsBoolValue(arm.Value, scope.CreateCase(arm.Patterns)));

        // What the value is, for a diagnostic: an integer, or a value not known to be a bool.
        private string Describe(ExpressionSyntax value, TypeScope scope) =>
            Kind(value, scope) == ValueKind.Integer
                ? "an integer"
                : BoolValues.ReadsFixedUnionPayload(value)
                    ? "a fixed-union case field (its bytes are shared with the other cases, so compare it, as in `field != false`)"
                    : "a value that is not known to be a bool";

        private void CheckExpression(ExpressionSyntax expression, TypeScope scope)
        {
            CheckStringOperation(expression, scope);
            switch (expression)
            {
                // A suffixed literal is checked once, as written with its signs; its bare operand is never walked.
                case ConstantSyntax or UnaryExpressionSyntax when TryGetIntegerLiteralSuffixType(expression, out _, out _):
                    if (SuffixedLiteralError(expression) is { } literalError)
                    {
                        ReportLiteral(expression, literalError, fromStore: false);
                    }

                    break;
                case FunctionCall call:
                    CheckArguments(call, scope);
                    break;
                // A dot call left here is no receiver method's (static interface lowering binds those): a later
                // lowerer binds it, so only its arguments are checked.
                case QualifiedCallSyntax call:
                    foreach (var argument in call.Parameters)
                    {
                        CheckExpression(argument, scope);
                    }

                    break;
                case NamedArgumentSyntax named:
                    CheckExpression(named.Expression, scope);
                    break;
                case RefArgumentSyntax reference:
                    CheckExpression(reference.Target, scope);
                    break;
                case AssignmentSyntax assignment:
                    CheckAssignment(assignment, scope);
                    break;
                case PostfixMutationSyntax postfix:
                    CheckLValue(postfix.Target, scope);
                    if (LValueType(postfix.Target, scope) == BoolType)
                    {
                        errors.Add(Diagnostics.At(postfix.Span, DiagnosticCodes.BoolConversion, $"Cannot apply '{postfix.OperatorSymbol}' to bool '{LValueName(postfix.Target)}': a bool is always 0 or 1. Assign true or false instead."));
                    }

                    break;
                case BinaryExpressionSyntax binary:
                    CheckExpression(binary.Left, scope);
                    CheckExpression(binary.Right, scope);
                    break;
                case UnaryExpressionSyntax unary:
                    CheckExpression(unary.Operand, scope);
                    if (unary.OperatorSymbol is "-" or "~" && Kind(unary.Operand, scope) == ValueKind.Bool)
                    {
                        var operand = unary.Operand is IdentifierSyntax identifier ? $" '{identifier.Identifier}'" : string.Empty;
                        errors.Add(Diagnostics.At(unary.Span, DiagnosticCodes.BoolConversion, $"Cannot apply '{unary.OperatorSymbol}' to bool{operand}: a bool is always 0 or 1. Use `!` to invert it, or convert it to a number first, as in `(u8)flag`."));
                    }

                    break;
                case CastSyntax cast:
                    CheckExpression(cast.Expression, scope);
                    Report(RangeErrors(types.DeclaredValue(cast.Type).Type!, cast.Expression, Destination.Cast, scope, bitPattern: true, suffixOnly: false));

                    if (cast.Type == BoolType && !IsBoolValue(cast.Expression, scope))
                    {
                        var operand = cast.Expression is IdentifierSyntax identifier ? $"'{identifier.Identifier}' " : string.Empty;
                        errors.Add(Diagnostics.At(cast.Span, DiagnosticCodes.BoolConversion, $"Cannot cast {operand}to bool: a bool is always 0 or 1, and only a bool value converts to bool. Use a comparison such as `value != 0` instead of the cast."));
                    }

                    break;
                case MemberAccessSyntax member:
                    CheckExpression(member.Target, scope);
                    break;
                case IndexExpressionSyntax index:
                    CheckExpression(index.Index, scope);
                    break;
                case ConditionalExpressionSyntax conditional:
                    CheckExpression(conditional.Condition, scope);
                    CheckExpression(conditional.WhenTrue, scope);
                    CheckExpression(conditional.WhenFalse, scope);
                    break;
                case ArrayInitializerSyntax array:
                    foreach (var item in array.Elements)
                    {
                        CheckExpression(item, scope);
                    }

                    break;
                case StructInitializerSyntax initializer:
                    foreach (var field in initializer.Fields)
                    {
                        CheckExpression(field.Expression, scope);
                    }

                    break;
                case SwitchExpressionSyntax switchExpression:
                    CheckExpression(switchExpression.Subject, scope);
                    var kinds = new HashSet<ValueKind>();
                    foreach (var arm in switchExpression.Arms)
                    {
                        foreach (var pattern in arm.Patterns)
                        {
                            CheckExpression(pattern.Start, scope);
                            pattern.End.Execute(value => CheckExpression(value, scope));
                        }

                        var armScope = scope.CreateCase(arm.Patterns);
                        CheckExpression(arm.Value, armScope);
                        kinds.Add(Kind(arm.Value, armScope));
                    }

                    switchExpression.DefaultValue.Execute(value =>
                    {
                        CheckExpression(value, scope);
                        kinds.Add(Kind(value, scope));
                    });
                    if (kinds.Contains(ValueKind.Bool) && kinds.Contains(ValueKind.Integer))
                    {
                        errors.Add(Diagnostics.At(switchExpression.Span, DiagnosticCodes.InvalidSwitchExpression,
                            "Switch arms mix bool and integer values. Use a comparison such as `value != 0` for a bool result or return numbers from every arm."));
                    }

                    break;
                case TransientCaptureExpressionSyntax capture:
                    CheckBindings(capture.Captures, capture.Expression, scope);
                    break;
                case BoundArgumentsExpressionSyntax bound:
                    CheckBindings(bound.Bindings, bound.Expression, scope);
                    break;
            }
        }

        // As in a block, each declaration introduces its type for later bindings and the final value.
        private void CheckBindings(IReadOnlyList<StatementSyntax> bindings, ExpressionSyntax value, TypeScope scope)
        {
            var inner = scope.CreateChild();
            proven.Walk(new BlockSyntax([.. bindings]), inner, aliases, CheckStatement);
            CheckExpression(value, inner);
        }

        private void CheckArguments(FunctionCall call, TypeScope scope)
        {
            var arguments = call.Parameters.ToList();
            foreach (var argument in arguments)
            {
                CheckExpression(argument, scope);
            }

            if (!functions.TryGetValue(call.Name, out var function))
            {
                return;
            }

            // A call written on a receiver, as in `lamps[i].Set(x)`, is named by its receiver as the author wrote it and
            // its method. A call whose receiver is implicit inside a struct method, or that takes its receiver as an
            // argument, as in `SetOn(actor, x)`, is named by its method alone.
            var method = MethodOf(spellings.Spell(function.Name));
            var callName = call.HasExplicitReceiver && arguments.Count > 0
                ? ExpressionSourceText.IsHiddenReceiver(arguments[0], currentFunction)
                    ? method
                    : $"{ExpressionSourceText.Write(arguments[0], currentFunction, spellings)}.{method}"
                : function.Parameters.FirstOrDefault() is { IsReceiver: true }
                    ? method
                    : null;
            CheckArgumentValues(function, arguments, callName, scope);
        }

        // An argument the function takes as a bool must be a bool, and a constant must fit the type its
        // parameter declares.
        private void CheckArgumentValues(FunctionSyntax function, IReadOnlyList<ExpressionSyntax> arguments, string? callName, TypeScope scope)
        {
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                var value = argument is NamedArgumentSyntax named ? named.Expression : argument;

                // `ref` takes only a fixed aggregate of the exact parameter type, so no bool shares storage with an integer.
                if (value is RefArgumentSyntax)
                {
                    continue;
                }

                var parameter = argument is NamedArgumentSyntax namedArgument
                    ? function.Parameters.FirstOrDefault(item => item.Name == namedArgument.Name)
                    : index < function.Parameters.Count ? function.Parameters[index] : null;
                if (parameter is null || parameter.ArrayLength.HasValue)
                {
                    continue;
                }

                var destination = Destination.Parameter(parameter.Name, callName ?? spellings.Spell(function.Name));
                if (ReportStringStore(parameter.Type, value, destination, scope))
                {
                    continue;
                }

                ReportIntegerStore(parameter.Type, value, destination, scope);
                ReportEnumStore(parameter.Type, value, destination, scope);

                if (parameter.Type != BoolType || IsBoolValue(value, scope))
                {
                    continue;
                }

                // A receiver call is quoted first, so the diagnostic sits on the call.
                errors.Add(Diagnostics.At(value.Span, DiagnosticCodes.BoolConversion, callName is null
                    ? $"Cannot store {Describe(value, scope)} in bool parameter '{spellings.Variable(parameter.Name)}': a bool is always 0 or 1. Use a comparison such as `value != 0`, or true or false."
                    : $"Cannot pass {Describe(value, scope)} to '{callName}' as bool parameter '{spellings.Variable(parameter.Name)}': a bool is always 0 or 1. Use a comparison such as `value != 0`, or true or false."));
            }
        }

        // The method of a spelling such as 'Geometry.Move'.
        private static string MethodOf(string spelling) => spelling[(spelling.LastIndexOf('.') + 1)..];

        private void CheckAssignment(AssignmentSyntax assignment, TypeScope scope)
        {
            CheckLValue(assignment.Left, scope);
            CheckExpression(assignment.Right, scope);
            var targetType = LValueType(assignment.Left, scope);
            var name = LValueName(assignment.Left);
            var destination = Destination.Variable(ExpressionSourceText.Write(assignment.Left, currentFunction, spellings));
            if (targetType == StringType)
            {
                StringError(assignment.Span, $"'{name}' is a constant and cannot be written. Name the other string with `const string`, or pass it where it is needed.");
                return;
            }

            if (targetType is not null && targetType != BoolType)
            {
                if (assignment.OperatorSymbol == "=")
                {
                    CheckStore(targetType, assignment.Right, destination, scope);
                }
                else
                {
                    // `x += v` and the other compounds the parser keeps are judged as the ones it writes as `x = x op v`.
                    ReportCompoundStore(targetType, assignment.LongForm()!, destination, scope);
                }

                if (assignment.OperatorSymbol is "&=" or "|=" or "^=")
                {
                    // `b |= a` stores `b | a`, whose parts keep their enums.
                    ReportEnumStore(targetType, assignment.Right, destination, scope);
                }

                return;
            }

            if (targetType != BoolType)
            {
                return;
            }

            switch (assignment.OperatorSymbol)
            {
                case "=":
                case "&=":
                case "|=":
                case "^=":
                    CheckStore(BoolType, assignment.Right, destination, scope);
                    break;
                default:
                    errors.Add(Diagnostics.At(assignment.Span, DiagnosticCodes.BoolConversion, $"Cannot apply '{assignment.OperatorSymbol}' to bool '{name}': a bool is always 0 or 1. Assign true, false or a comparison instead."));
                    break;
            }
        }

        private void CheckLValue(LValue value, TypeScope scope)
        {
            switch (value)
            {
                case IndexLValue index:
                    CheckExpression(index.Index, scope);
                    break;
                case MemberAccessLValue member:
                    CheckExpression(member.MemberAccess, scope);
                    break;
            }
        }

        private static string LValueName(LValue value) => value switch
        {
            IdentifierLValue identifier => identifier.Identifier,
            IndexLValue index => index.BaseIdentifier,
            MemberAccessLValue member => member.MemberAccess.Member,
            _ => "value",
        };

        private string? LValueType(LValue value, TypeScope scope) => types.OfLValue(value, scope).DeclaredType;

        // A value the rule types as a bool, or as a number: an integer, an enum, or arithmetic whose word type it
        // could not choose.
        private ValueKind Kind(ExpressionSyntax expression, TypeScope scope)
        {
            var result = types.Of(expression, scope);
            return result.Type == BoolType ? ValueKind.Bool
                : result.Kind is ExpressionTypes.TypeFailure.MixedWordValues or ExpressionTypes.TypeFailure.ConstantOutOfRange
                  || (result.Type is { } type && (IntegerTypes.Contains(type) || enums.ContainsKey(type))) ? ValueKind.Integer
                : ValueKind.Unknown;
        }
    }
}
