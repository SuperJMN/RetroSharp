using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static class StaticInterfaceValidator
{
    internal static StaticInterfaceCatalog CatalogOrThrow(ProgramSyntax normalizedProgram, NameBinding binding)
    {
        var catalog = StaticInterfaceCatalog.Build(normalizedProgram, binding);
        Diagnostics.ThrowIfAny(catalog.Errors
            .Concat(RuntimeInterfaceUses(normalizedProgram, catalog.InterfaceNames))
            .ToList());

        return catalog;
    }

    internal static Diagnostic Violation(SourceSpan at, string message) =>
        Diagnostics.At(at, DiagnosticCodes.StaticInterfaceViolation, message);

    internal static IEnumerable<Diagnostic> RuntimeInterfaceUses(
        ProgramSyntax program,
        IReadOnlySet<string> interfaceNames)
    {
        var spellings = StaticMethodSpellings.Build(program);
        foreach (var interfaceSyntax in program.Interfaces)
        {
            foreach (var method in interfaceSyntax.Methods)
            {
                if (ContainsInterfaceType(method.Type, interfaceNames))
                {
                    yield return Violation(method.Span, $"Interface type '{spellings.TypeName(method.Type)}' may not be returned by requirement '{spellings.TypeName(interfaceSyntax.Name)}.{method.Name}'; static interfaces have no runtime value.");
                }

                foreach (var parameter in method.Parameters.Where(parameter => ContainsInterfaceType(parameter.Type, interfaceNames)))
                {
                    yield return Violation(parameter.Span, $"Interface type '{spellings.TypeName(parameter.Type)}' may not be used by requirement '{spellings.TypeName(interfaceSyntax.Name)}.{method.Name}' parameter '{spellings.Variable(parameter.Name)}'; only helper parameters are specialized.");
                }
            }
        }

        foreach (var structure in program.Structs)
        {
            foreach (var field in structure.Fields.Where(field => ContainsInterfaceType(field.Type, interfaceNames)))
            {
                yield return Violation(field.Span, $"Interface type '{spellings.TypeName(field.Type)}' may only appear as a helper parameter; field '{spellings.TypeName(structure.Name)}.{field.Name}' would require runtime interface storage. Declare a named closed union whose cases implement the interface instead.");
            }
        }

        foreach (var declaration in program.TopLevelDeclarations.Where(declaration => ContainsInterfaceType(declaration.Type, interfaceNames)))
        {
            yield return Violation(declaration.Span, $"Interface type '{spellings.TypeName(declaration.Type)}' may only appear as a helper parameter; {(program.IsStaticField(declaration.Name) ? $"static field '{spellings.SpellVariable(declaration.Name)}'" : $"global '{declaration.Name}'")} would require runtime interface storage. Declare a named closed union whose cases implement the interface instead.");
        }

        foreach (var constant in program.Constants.Where(constant => constant.TypeAnnotation.Match(
                     type => ContainsInterfaceType(type, interfaceNames),
                     () => false)))
        {
            yield return Violation(constant.Span, $"Interface type '{spellings.TypeName(constant.TypeAnnotation.Value)}' may only appear as a helper parameter; constant '{constant.Name}' cannot have an interface value.");
        }

        foreach (var constant in program.Constants)
        {
            foreach (var error in ValidateExpressionTypeUses(constant.Value, constant.Name, interfaceNames, spellings))
            {
                yield return error;
            }
        }

        foreach (var enumSyntax in program.Enums)
        {
            foreach (var member in enumSyntax.Members.Where(member => member.Value.HasValue))
            {
                foreach (var error in ValidateExpressionTypeUses(
                             member.Value.Value,
                             $"{spellings.TypeName(enumSyntax.Name)}.{member.Name}", interfaceNames, spellings))
                {
                    yield return error;
                }
            }
        }

        foreach (var declaration in program.TopLevelDeclarations)
        {
            foreach (var error in declaration.ArrayLength.Match(
                         expression => ValidateExpressionTypeUses(expression, declaration.Name, interfaceNames, spellings),
                         Enumerable.Empty<Diagnostic>))
            {
                yield return error;
            }

            foreach (var error in declaration.Initialization.Match(
                         expression => ValidateExpressionTypeUses(expression, declaration.Name, interfaceNames, spellings),
                         Enumerable.Empty<Diagnostic>))
            {
                yield return error;
            }
        }

        foreach (var function in program.Functions)
        {
            if (ContainsInterfaceType(function.Type, interfaceNames))
            {
                yield return Violation(function.Span, $"Interface type '{spellings.TypeName(function.Type)}' may not be returned by helper '{spellings.Spell(function.Name)}'; static interfaces have no runtime value.");
            }

            foreach (var parameter in function.Parameters.Where(parameter => ContainsInterfaceType(parameter.Type, interfaceNames)))
            {
                if (!interfaceNames.Contains(parameter.Type) || parameter.ArrayLength.HasValue)
                {
                    yield return Violation(parameter.Span, $"Type '{spellings.TypeName(parameter.Type)}' would require runtime interface storage in helper '{spellings.Spell(function.Name)}' parameter '{spellings.Variable(parameter.Name)}'; static interfaces may only be direct helper parameters.");
                }
                else if (parameter.IsReceiver)
                {
                    yield return Violation(parameter.Span, $"Interface type '{spellings.TypeName(parameter.Type)}' may not be a receiver for helper '{spellings.Spell(function.Name)}'; give the interface a member with a body instead.");
                }
                else if (function.IsExtern)
                {
                    yield return Violation(parameter.Span, $"Interface type '{spellings.TypeName(parameter.Type)}' may not cross extern helper '{spellings.Spell(function.Name)}' parameter '{spellings.Variable(parameter.Name)}'; static interfaces have no runtime ABI.");
                }
                else if (parameter.DefaultValue.HasValue)
                {
                    yield return Violation(parameter.Span, $"Interface helper parameter '{spellings.Spell(function.Name)}.{spellings.Variable(parameter.Name)}' cannot have a default value because specialization requires a concrete call argument.");
                }
            }

            foreach (var parameter in function.Parameters.Where(parameter => parameter.DefaultValue.HasValue))
            {
                foreach (var error in ValidateExpressionTypeUses(
                             parameter.DefaultValue.Value,
                             $"{spellings.Spell(function.Name)}.{spellings.Variable(parameter.Name)}", interfaceNames, spellings))
                {
                    yield return error;
                }
            }

            foreach (var attribute in function.Attributes)
            {
                foreach (var argument in attribute.Arguments)
                {
                    foreach (var error in ValidateExpressionTypeUses(
                                 argument,
                                 $"{spellings.Spell(function.Name)} attribute '{attribute.Name}'", interfaceNames, spellings))
                    {
                        yield return error;
                    }
                }
            }

            foreach (var error in ValidateBlockTypeUses(function.Block, spellings.Spell(function.Name), interfaceNames, spellings))
            {
                yield return error;
            }
        }
    }

    private static IEnumerable<Diagnostic> ValidateBlockTypeUses(
        BlockSyntax block,
        string functionName,
        IReadOnlySet<string> interfaceNames,
        StaticMethodSpellings spellings)
    {
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    foreach (var error in ValidateBlockTypeUses(nestedBlock, functionName, interfaceNames, spellings))
                    {
                        yield return error;
                    }

                    break;
                case DeclarationSyntax declaration when ContainsInterfaceType(declaration.Type, interfaceNames):
                    yield return Violation(declaration.Span, $"Interface type '{spellings.TypeName(declaration.Type)}' may only appear as a helper parameter; local '{functionName}.{spellings.Variable(declaration.Name)}' would require runtime interface storage. Declare a named closed union whose cases implement the interface instead.");
                    break;
                case DeclarationSyntax declaration:
                    foreach (var error in declaration.ArrayLength.Match(
                                 expression => ValidateExpressionTypeUses(expression, functionName, interfaceNames, spellings),
                                 Enumerable.Empty<Diagnostic>))
                    {
                        yield return error;
                    }

                    foreach (var error in declaration.Initialization.Match(
                                 expression => ValidateExpressionTypeUses(expression, functionName, interfaceNames, spellings),
                                 Enumerable.Empty<Diagnostic>))
                    {
                        yield return error;
                    }

                    break;
                case ConstDeclarationSyntax constant:
                    if (constant.TypeAnnotation.Match(
                            type => ContainsInterfaceType(type, interfaceNames),
                            () => false))
                    {
                        yield return Violation(constant.Span, $"Interface type '{spellings.TypeName(constant.TypeAnnotation.Value)}' may only appear as a helper parameter; local constant '{functionName}.{constant.Name}' cannot have an interface value.");
                    }

                    foreach (var error in ValidateExpressionTypeUses(constant.Value, functionName, interfaceNames, spellings))
                    {
                        yield return error;
                    }

                    break;
                case ExpressionStatementSyntax expressionStatement:
                    foreach (var error in ValidateExpressionTypeUses(expressionStatement.Expression, functionName, interfaceNames, spellings))
                    {
                        yield return error;
                    }

                    break;
                case IfElseSyntax conditional:
                    foreach (var error in ValidateExpressionTypeUses(conditional.Condition, functionName, interfaceNames, spellings)
                                 .Concat(ValidateBlockTypeUses(conditional.ThenBlock, functionName, interfaceNames, spellings))
                                 .Concat(conditional.ElseBlock.Match(
                                     elseBlock => ValidateBlockTypeUses(elseBlock, functionName, interfaceNames, spellings),
                                     Enumerable.Empty<Diagnostic>)))
                    {
                        yield return error;
                    }

                    break;
                case WhileSyntax loop:
                    foreach (var error in ValidateExpressionTypeUses(loop.Condition, functionName, interfaceNames, spellings)
                                 .Concat(ValidateBlockTypeUses(loop.Body, functionName, interfaceNames, spellings)))
                    {
                        yield return error;
                    }

                    break;
                case DoWhileSyntax loop:
                    foreach (var error in ValidateBlockTypeUses(loop.Body, functionName, interfaceNames, spellings)
                                 .Concat(ValidateExpressionTypeUses(loop.Condition, functionName, interfaceNames, spellings)))
                    {
                        yield return error;
                    }

                    break;
                case RangeForSyntax loop:
                    if (ContainsInterfaceType(loop.Type, interfaceNames))
                    {
                        yield return Violation(loop.Span, $"Interface type '{spellings.TypeName(loop.Type)}' may only appear as a helper parameter; range variable '{functionName}.{spellings.Variable(loop.Identifier)}' would require runtime interface storage.");
                    }

                    foreach (var error in ValidateExpressionTypeUses(loop.Start, functionName, interfaceNames, spellings)
                                 .Concat(ValidateExpressionTypeUses(loop.End, functionName, interfaceNames, spellings))
                                 .Concat(ValidateBlockTypeUses(loop.Body, functionName, interfaceNames, spellings)))
                    {
                        yield return error;
                    }

                    break;
                case ForSyntax loop:
                    foreach (var error in loop.Initializer.Match(
                                 initializer => ValidateBlockTypeUses(new BlockSyntax([initializer]), functionName, interfaceNames, spellings),
                                 Enumerable.Empty<Diagnostic>)
                                 .Concat(loop.Condition.Match(
                                     condition => ValidateExpressionTypeUses(condition, functionName, interfaceNames, spellings),
                                     Enumerable.Empty<Diagnostic>))
                                 .Concat(loop.Increment.Match(
                                     increment => ValidateExpressionTypeUses(increment, functionName, interfaceNames, spellings),
                                     Enumerable.Empty<Diagnostic>))
                                 .Concat(ValidateBlockTypeUses(loop.Body, functionName, interfaceNames, spellings)))
                    {
                        yield return error;
                    }

                    break;
                case SwitchSyntax switchSyntax:
                    foreach (var error in ValidateExpressionTypeUses(switchSyntax.Subject, functionName, interfaceNames, spellings)
                                 .Concat(switchSyntax.Cases.SelectMany(switchCase =>
                                     switchCase.Patterns.SelectMany(pattern =>
                                             ValidateExpressionTypeUses(pattern.Start, functionName, interfaceNames, spellings)
                                                 .Concat(pattern.End.Match(
                                                     end => ValidateExpressionTypeUses(end, functionName, interfaceNames, spellings),
                                                     Enumerable.Empty<Diagnostic>)))
                                         .Concat(ValidateBlockTypeUses(switchCase.Block, functionName, interfaceNames, spellings))))
                                 .Concat(switchSyntax.DefaultBlock.Match(
                                     defaultBlock => ValidateBlockTypeUses(defaultBlock, functionName, interfaceNames, spellings),
                                     Enumerable.Empty<Diagnostic>)))
                    {
                        yield return error;
                    }

                    break;
                case ReturnSyntax returnSyntax when returnSyntax.Expression.HasValue:
                    foreach (var error in ValidateExpressionTypeUses(returnSyntax.Expression.Value, functionName, interfaceNames, spellings))
                    {
                        yield return error;
                    }

                    break;
            }
        }
    }

    private static IEnumerable<Diagnostic> ValidateExpressionTypeUses(
        ExpressionSyntax expression,
        string functionName,
        IReadOnlySet<string> interfaceNames,
        StaticMethodSpellings spellings)
    {
        switch (expression)
        {
            case CastSyntax cast when ContainsInterfaceType(cast.Type, interfaceNames):
                yield return Violation(cast.Span, $"Interface type '{spellings.TypeName(cast.Type)}' may not be used in a cast inside helper '{functionName}'; static interfaces have no runtime value.");
                break;
            case SizeOfSyntax size when ContainsInterfaceType(size.Type, interfaceNames):
                yield return Violation(size.Span, $"Interface type '{spellings.TypeName(size.Type)}' has no runtime size inside helper '{functionName}'.");
                break;
            case OffsetOfSyntax offset when ContainsInterfaceType(offset.Type, interfaceNames):
                yield return Violation(offset.Span, $"Interface type '{spellings.TypeName(offset.Type)}' has no runtime layout inside helper '{functionName}'.");
                break;
        }

        foreach (var child in ExpressionChildren(expression))
        {
            foreach (var error in ValidateExpressionTypeUses(child, functionName, interfaceNames, spellings))
            {
                yield return error;
            }
        }
    }

    private static IEnumerable<ExpressionSyntax> ExpressionChildren(ExpressionSyntax expression) => expression switch
    {
        AssignmentSyntax assignment => [LValueExpression(assignment.Left), assignment.Right],
        PostfixMutationSyntax mutation => [LValueExpression(mutation.Target)],
        FunctionCall call => call.Parameters,
        QualifiedCallSyntax call => call.Parameters,
        NamedArgumentSyntax named => [named.Expression],
        RefArgumentSyntax reference => [reference.Target],
        BinaryExpressionSyntax binary => [binary.Left, binary.Right],
        UnaryExpressionSyntax unary => [unary.Operand],
        ConditionalExpressionSyntax conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
        CastSyntax cast => [cast.Expression],
        MemberAccessSyntax member => [member.Target],
        IndexExpressionSyntax index => [index.Index],
        ArrayInitializerSyntax array => array.Elements,
        StructInitializerSyntax structure => structure.Fields.Select(field => field.Expression),
        SwitchExpressionSyntax switchExpression => new ExpressionSyntax[] { switchExpression.Subject }
            .Concat(switchExpression.Arms.SelectMany(arm => arm.Patterns.SelectMany(pattern =>
                    new ExpressionSyntax[] { pattern.Start }.Concat(pattern.End.Match(
                        end => [end],
                        Array.Empty<ExpressionSyntax>)))
                .Concat([arm.Value])))
            .Concat(switchExpression.DefaultValue.Match(value => [value], Array.Empty<ExpressionSyntax>)),
        TransientCaptureExpressionSyntax capture => capture.Captures
            .SelectMany(declaration => declaration.Initialization.Match(
                value => new[] { value },
                Array.Empty<ExpressionSyntax>))
            .Append(capture.Expression),
        _ => [],
    };

    private static ExpressionSyntax LValueExpression(LValue value) => value switch
    {
        MemberAccessLValue member => member.MemberAccess,
        IndexLValue index => index.Index,
        PointerDerefLValue pointer => pointer.Expression,
        CallLValue call => call.Call,
        IdentifierLValue identifier => new IdentifierSyntax(identifier.Identifier),
        _ => throw new InternalCompilerError($"Unknown lvalue '{value.GetType().Name}'."),
    };

    private static bool ContainsInterfaceType(string type, IReadOnlySet<string> interfaceNames)
    {
        if (interfaceNames.Contains(type))
        {
            return true;
        }

        return type.StartsWith("ptr<", StringComparison.Ordinal)
               && type.EndsWith(">", StringComparison.Ordinal)
               && ContainsInterfaceType(type[4..^1], interfaceNames);
    }
}

internal sealed class StaticInterfaceCatalog
{
    private static void AddViolation(List<Diagnostic> errors, SourceSpan at, string message) =>
        errors.Add(StaticInterfaceValidator.Violation(at, message));

    private readonly IReadOnlyDictionary<string, InterfaceSyntax> interfaces;
    private readonly IReadOnlyDictionary<string, StructSyntax> aggregates;
    private readonly IReadOnlyDictionary<string, UnionSyntax> unions;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<StaticInterfaceRequirement>> requirements;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<UnionStaticInterfaceRequirement>> unionRequirements;

    private StaticInterfaceCatalog(
        IReadOnlyDictionary<string, InterfaceSyntax> interfaces,
        IReadOnlyDictionary<string, StructSyntax> aggregates,
        IReadOnlyDictionary<string, UnionSyntax> unions,
        IReadOnlyDictionary<string, IReadOnlyList<StaticInterfaceRequirement>> requirements,
        IReadOnlyDictionary<string, IReadOnlyList<UnionStaticInterfaceRequirement>> unionRequirements,
        IReadOnlyList<PureImplementation> pureImplementations,
        IReadOnlyList<Diagnostic> errors)
    {
        this.interfaces = interfaces;
        PureImplementations = pureImplementations;
        this.aggregates = aggregates;
        this.unions = unions;
        this.requirements = requirements;
        this.unionRequirements = unionRequirements;
        Errors = errors;
        InterfaceNames = interfaces.Keys.ToHashSet(StringComparer.Ordinal);
    }

    public IReadOnlyList<Diagnostic> Errors { get; }

    // The implementations of pure requirements, each to be pure by what it writes once every call it makes names one
    // function (#3415): a receiver method's name is not yet unique here.
    public IReadOnlyList<PureImplementation> PureImplementations { get; }

    public IReadOnlySet<string> InterfaceNames { get; }

    public IReadOnlyList<StaticInterfaceRequirement> RequirementsFor(string interfaceName) =>
        requirements.GetValueOrDefault(interfaceName, []);

    public IReadOnlyList<UnionStaticInterfaceRequirement> RequirementsForUnion(string unionName) =>
        unionRequirements.GetValueOrDefault(unionName, []);

    public bool IsConcreteAggregate(string type) => aggregates.ContainsKey(type) || unions.ContainsKey(type);

    public bool Implements(string aggregateType, string interfaceName) =>
        Conformance.Unmet(
            aggregates.TryGetValue(aggregateType, out var aggregate) ? aggregate.Conformances
            : unions.TryGetValue(aggregateType, out var union) ? union.Conformances
            : null,
            [interfaceName],
            Composed,
            StringComparer.Ordinal) is [];

    // Whether a value constrained by an interface meets a constraint: as a type argument conforming to it would.
    public bool ConstraintIncludes(string interfaceName, string requiredInterface) =>
        Conformance.Unmet([interfaceName], [requiredInterface], Composed, StringComparer.Ordinal) is [];

    private IEnumerable<string> Composed(string interfaceName) => ComposedBy(interfaces, interfaceName);

    private static IEnumerable<string> ComposedBy(IReadOnlyDictionary<string, InterfaceSyntax> interfaces, string interfaceName) =>
        interfaces.TryGetValue(interfaceName, out var declaration) ? declaration.ComposedInterfaces : [];

    public static StaticInterfaceCatalog Build(ProgramSyntax program, NameBinding binding)
    {
        var errors = new List<Diagnostic>();
        var spellings = StaticMethodSpellings.Build(program);
        var interfaceIndex = BuildInterfaceIndex(program.Interfaces);
        var aggregateIndex = BuildAggregateIndex(program.Structs);
        var unionIndex = BuildUnionIndex(program.Unions);

        ValidateReferences(program.Interfaces, program.Structs, interfaceIndex, aggregateIndex, spellings, errors);
        ValidateUnionReferences(program.Unions, interfaceIndex, aggregateIndex, unionIndex, spellings, errors);
        var requirements = FlattenRequirements(program.Interfaces, interfaceIndex, spellings, binding, errors);
        var unionRequirements = MergeUnionRequirements(program.Unions, interfaceIndex, requirements, spellings, binding, errors);
        var pure = new List<PureImplementation>();
        ValidateConformances(program, interfaceIndex, aggregateIndex, requirements, pure, spellings, binding, errors);
        ValidateUnionConformances(program, interfaceIndex, aggregateIndex, unionRequirements, pure, spellings, binding, errors);
        return new StaticInterfaceCatalog(
            interfaceIndex,
            aggregateIndex,
            unionIndex,
            requirements,
            unionRequirements,
            pure,
            errors);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<UnionStaticInterfaceRequirement>> MergeUnionRequirements(
        IEnumerable<UnionSyntax> unions,
        IReadOnlyDictionary<string, InterfaceSyntax> interfaceIndex,
        IReadOnlyDictionary<string, IReadOnlyList<StaticInterfaceRequirement>> requirements,
        StaticMethodSpellings spellings,
        NameBinding binding,
        List<Diagnostic> errors)
    {
        var result = new Dictionary<string, IReadOnlyList<UnionStaticInterfaceRequirement>>(StringComparer.Ordinal);
        foreach (var union in unions.Where(union => union.Conformances.Count > 0))
        {
            var merged = new List<UnionStaticInterfaceRequirement>();
            foreach (var conformance in union.Conformances.Where(interfaceIndex.ContainsKey))
            {
                foreach (var addition in requirements.GetValueOrDefault(conformance, []))
                {
                    var existingIndex = merged.FindIndex(item => item.Requirement.Name == addition.Name);
                    if (existingIndex < 0)
                    {
                        merged.Add(new UnionStaticInterfaceRequirement(addition, [conformance]));
                        continue;
                    }

                    var existing = merged[existingIndex];
                    if (!RequirementsCompatible(existing.Requirement, addition, spellings, binding, out var difference))
                    {
                        foreach (var caseType in union.CaseTypes)
                        {
                            AddViolation(errors, union.Span, 
                                $"Union '{spellings.TypeName(union.Name)}' case '{spellings.TypeName(caseType)}' has incompatible projected requirements for member '{addition.Name}': {difference}.");
                        }

                        continue;
                    }

                    merged[existingIndex] = existing with
                    {
                        Requirement = existing.Requirement with
                        {
                            IsPure = existing.Requirement.IsPure || addition.IsPure,
                        },
                        Conformances = existing.Conformances.Append(conformance).Distinct(StringComparer.Ordinal).ToList(),
                    };
                }
            }

            result[union.Name] = merged;
        }

        return result;
    }

    private static IReadOnlyDictionary<string, UnionSyntax> BuildUnionIndex(
        IEnumerable<UnionSyntax> declarations)
        => declarations.ToDictionary(declaration => declaration.Name, StringComparer.Ordinal);

    private static void ValidateUnionReferences(
        IEnumerable<UnionSyntax> unions,
        IReadOnlyDictionary<string, InterfaceSyntax> interfaceIndex,
        IReadOnlyDictionary<string, StructSyntax> aggregateIndex,
        IReadOnlyDictionary<string, UnionSyntax> unionIndex,
        StaticMethodSpellings spellings,
        List<Diagnostic> errors)
    {
        foreach (var union in unions.Where(item => item.Conformances.Count > 0))
        {
            ValidateReferenceList("Union", union.Name, union.Span, union.Conformances, interfaceIndex, aggregateIndex, spellings, errors);
            foreach (var conformance in union.Conformances.Where(unionIndex.ContainsKey))
            {
                AddViolation(errors, union.Span, $"Union '{spellings.TypeName(union.Name)}' cannot project union '{spellings.TypeName(conformance)}'; list static interfaces only.");
            }
        }
    }

    private static IReadOnlyDictionary<string, InterfaceSyntax> BuildInterfaceIndex(
        IEnumerable<InterfaceSyntax> declarations)
        => declarations.ToDictionary(declaration => declaration.Name, StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, StructSyntax> BuildAggregateIndex(
        IEnumerable<StructSyntax> declarations)
        => declarations.ToDictionary(declaration => declaration.Name, StringComparer.Ordinal);

    private static void ValidateReferences(
        IEnumerable<InterfaceSyntax> interfaceDeclarations,
        IEnumerable<StructSyntax> aggregateDeclarations,
        IReadOnlyDictionary<string, InterfaceSyntax> interfaceIndex,
        IReadOnlyDictionary<string, StructSyntax> aggregateIndex,
        StaticMethodSpellings spellings,
        List<Diagnostic> errors)
    {
        foreach (var declaration in interfaceDeclarations)
        {
            ValidateReferenceList(
                "Interface",
                declaration.Name,
                declaration.Span,
                declaration.ComposedInterfaces,
                interfaceIndex,
                aggregateIndex,
                spellings,
                errors);
        }

        foreach (var declaration in aggregateDeclarations.Where(declaration => declaration.Conformances.Count > 0))
        {
            if (declaration.DeclarationKind == AggregateDeclarationKind.StaticClass)
            {
                AddViolation(errors, declaration.Span, $"Static class '{spellings.TypeName(declaration.Name)}' cannot implement static interfaces because it has no instance receiver.");
            }

            ValidateReferenceList(
                "Type",
                declaration.Name,
                declaration.Span,
                declaration.Conformances,
                interfaceIndex,
                aggregateIndex,
                spellings,
                errors);
        }
    }

    private static void ValidateReferenceList(
        string ownerKind,
        string ownerName,
        SourceSpan ownerSpan,
        IEnumerable<string> references,
        IReadOnlyDictionary<string, InterfaceSyntax> interfaceIndex,
        IReadOnlyDictionary<string, StructSyntax> aggregateIndex,
        StaticMethodSpellings spellings,
        List<Diagnostic> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in references)
        {
            if (!seen.Add(reference))
            {
                AddViolation(errors, ownerSpan, $"{ownerKind} '{spellings.TypeName(ownerName)}' lists interface '{spellings.TypeName(reference)}' more than once.");
            }
            else if (aggregateIndex.TryGetValue(reference, out var concrete))
            {
                var concreteKind = concrete.DeclarationKind == AggregateDeclarationKind.Class ? "class" : "struct";
                AddViolation(errors, ownerSpan, $"{ownerKind} '{spellings.TypeName(ownerName)}' cannot inherit concrete {concreteKind} '{spellings.TypeName(reference)}': inheritance requires inherited storage and runtime type metadata; list static interfaces only.");
            }
            else if (!interfaceIndex.ContainsKey(reference))
            {
                AddViolation(errors, ownerSpan, $"{ownerKind} '{spellings.TypeName(ownerName)}' lists unknown interface '{spellings.TypeName(reference)}'.");
            }
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<StaticInterfaceRequirement>> FlattenRequirements(
        IEnumerable<InterfaceSyntax> declarations,
        IReadOnlyDictionary<string, InterfaceSyntax> interfaceIndex,
        StaticMethodSpellings spellings,
        NameBinding binding,
        List<Diagnostic> errors)
    {
        var result = new Dictionary<string, IReadOnlyList<StaticInterfaceRequirement>>(StringComparer.Ordinal);
        var visiting = new List<string>();

        IReadOnlyList<StaticInterfaceRequirement> Flatten(string name)
        {
            if (result.TryGetValue(name, out var cached))
            {
                return cached;
            }

            var cycleIndex = visiting.IndexOf(name);
            if (cycleIndex >= 0)
            {
                var cycle = visiting.Skip(cycleIndex).Append(name);
                AddViolation(errors, interfaceIndex[name].Span, $"Static interface composition cycle: {string.Join(" -> ", cycle.Select(spellings.TypeName))}.");
                return [];
            }

            if (!interfaceIndex.TryGetValue(name, out var declaration))
            {
                return [];
            }

            visiting.Add(name);
            var flattened = new List<StaticInterfaceRequirement>();
            foreach (var parent in declaration.ComposedInterfaces.Where(interfaceIndex.ContainsKey))
            {
                MergeRequirements($"Interface '{spellings.TypeName(name)}'", declaration.Span, flattened, Flatten(parent), spellings, binding, errors);
            }

            MergeRequirements(
                $"Interface '{spellings.TypeName(name)}'",
                declaration.Span,
                flattened,
                declaration.Methods.Select(method =>
                {
                    var bound = binding.BoundNodeOf(method) as InterfaceMethodSyntax;
                    var parameterTypes = method.Parameters
                        .Select((parameter, index) => StaticInterfaceRequirement.ParameterType(parameter, bound?.Parameters.ElementAtOrDefault(index), binding))
                        .ToList();
                    return new StaticInterfaceRequirement(
                        declaration.Name,
                        method.Type,
                        method.Name,
                        method.Parameters,
                        method.IsPure,
                        method.ReturnsRef,
                        parameterTypes);
                }),
                spellings,
                binding,
                errors);
            visiting.RemoveAt(visiting.Count - 1);
            result[name] = flattened;
            return flattened;
        }

        foreach (var declaration in declarations)
        {
            Flatten(declaration.Name);
        }

        return result;
    }

    private static void ValidateConformances(
        ProgramSyntax program,
        IReadOnlyDictionary<string, InterfaceSyntax> interfaceIndex,
        IReadOnlyDictionary<string, StructSyntax> aggregateIndex,
        IReadOnlyDictionary<string, IReadOnlyList<StaticInterfaceRequirement>> requirements,
        List<PureImplementation> pure,
        StaticMethodSpellings spellings,
        NameBinding binding,
        List<Diagnostic> errors)
    {
        foreach (var aggregate in program.Structs.Where(aggregate => aggregate.Conformances.Count > 0))
        {
            var required = new List<StaticInterfaceRequirement>();
            foreach (var conformance in aggregate.Conformances.Where(interfaceIndex.ContainsKey))
            {
                MergeRequirements($"Type '{spellings.TypeName(aggregate.Name)}'", aggregate.Span, required, requirements.GetValueOrDefault(conformance, []), spellings, binding, errors);
            }

            foreach (var requirement in required)
            {
                var candidates = ReceiverMethodIdentity.Answering(
                    program.Functions.Where(function => ReceiverMethodIdentity.Of(function, spellings.FunctionWrittenNames) == new ReceiverMethodIdentity(aggregate.Name, requirement.Name)),
                    function => function);
                if (candidates.Count == 0)
                {
                    AddViolation(errors, aggregate.Span, $"Type '{spellings.TypeName(aggregate.Name)}' does not implement required member '{requirement.Display(spellings)}'.");
                    continue;
                }

                var exact = candidates.Where(candidate => SignatureMatches(candidate, requirement, binding)).ToList();
                if (exact.Count == 0)
                {
                    AddViolation(errors, candidates[0].Span, SignatureMismatch(spellings.TypeName(aggregate.Name), candidates[0], requirement, spellings, binding));
                }
                else if (exact.Count > 1)
                {
                    AddViolation(errors, exact[1].Span, $"Receiver method '{spellings.TypeName(aggregate.Name)}.{requirement.Name}' is declared more than once.");
                }
                else if (requirement.IsPure)
                {
                    pure.Add(new PureImplementation(exact[0], exact[0].Span, $"Type '{spellings.TypeName(aggregate.Name)}' member '{requirement.Name}' must be pure to satisfy '{requirement.Qualified(spellings)}'."));
                }
            }
        }
    }

    private static void ValidateUnionConformances(
        ProgramSyntax program,
        IReadOnlyDictionary<string, InterfaceSyntax> interfaceIndex,
        IReadOnlyDictionary<string, StructSyntax> aggregateIndex,
        IReadOnlyDictionary<string, IReadOnlyList<UnionStaticInterfaceRequirement>> unionRequirements,
        List<PureImplementation> pure,
        StaticMethodSpellings spellings,
        NameBinding binding,
        List<Diagnostic> errors)
    {
        foreach (var union in program.Unions.Where(union => union.Conformances.Count > 0))
        {
            var required = unionRequirements.GetValueOrDefault(union.Name, []);

            foreach (var caseType in union.CaseTypes)
            {
                if (!aggregateIndex.TryGetValue(caseType, out var aggregate))
                {
                    foreach (var item in required)
                    {
                        AddViolation(errors, union.Span, $"Union '{spellings.TypeName(union.Name)}' case '{spellings.TypeName(caseType)}' cannot satisfy projected member '{item.Requirement.Display(spellings)}' because it is not a concrete aggregate implementing '{string.Join("', '", item.Conformances.Select(spellings.TypeName))}'.");
                    }

                    continue;
                }

                foreach (var item in required)
                {
                    var missingConformance = Conformance.Unmet(
                        aggregate.Conformances,
                        item.Conformances,
                        contract => ComposedBy(interfaceIndex, contract),
                        StringComparer.Ordinal)!.FirstOrDefault();
                    if (missingConformance is not null)
                    {
                        AddViolation(errors, union.Span, $"Union '{spellings.TypeName(union.Name)}' case '{spellings.TypeName(caseType)}' does not implement projected interface member '{item.Requirement.Display(spellings)}'; declare explicit conformance to '{spellings.TypeName(missingConformance)}'.");
                        continue;
                    }

                    var candidates = ReceiverMethodIdentity.Answering(
                        program.Functions.Where(function => ReceiverMethodIdentity.Of(function, spellings.FunctionWrittenNames) == new ReceiverMethodIdentity(caseType, item.Requirement.Name)),
                        function => function);
                    var exact = candidates.Where(candidate => SignatureMatches(candidate, item.Requirement, binding)).ToList();
                    if (exact.Count == 0)
                    {
                        AddViolation(errors, union.Span, $"Union '{spellings.TypeName(union.Name)}' case '{spellings.TypeName(caseType)}' has no compatible implementation of projected member '{item.Requirement.Display(spellings)}'.");
                    }
                    else if (exact.Count > 1)
                    {
                        AddViolation(errors, union.Span, $"Union '{spellings.TypeName(union.Name)}' case '{spellings.TypeName(caseType)}' has ambiguous implementations of projected member '{item.Requirement.Display(spellings)}'.");
                    }
                    else if (item.Requirement.IsPure)
                    {
                        pure.Add(new PureImplementation(exact[0], union.Span, $"Union '{spellings.TypeName(union.Name)}' case '{spellings.TypeName(caseType)}' implementation of '{item.Requirement.Name}' must be pure to project '{string.Join("', '", item.Conformances.Select(spellings.TypeName))}'."));
                    }
                }
            }
        }
    }

    private static void MergeRequirements(
        string owner,
        SourceSpan ownerSpan,
        List<StaticInterfaceRequirement> target,
        IEnumerable<StaticInterfaceRequirement> additions,
        StaticMethodSpellings spellings,
        NameBinding binding,
        List<Diagnostic> errors)
    {
        foreach (var addition in additions)
        {
            var existingIndex = target.FindIndex(requirement => requirement.Name == addition.Name);
            if (existingIndex < 0)
            {
                target.Add(addition);
                continue;
            }

            var existing = target[existingIndex];
            if (!RequirementsCompatible(existing, addition, spellings, binding, out var difference))
            {
                AddViolation(errors, ownerSpan, $"{owner} inherits incompatible requirements for '{addition.Name}': {difference}.");
                continue;
            }

            target[existingIndex] = existing with { IsPure = existing.IsPure || addition.IsPure };
        }
    }

    private static bool RequirementsCompatible(
        StaticInterfaceRequirement left,
        StaticInterfaceRequirement right,
        StaticMethodSpellings spellings,
        NameBinding binding,
        out string difference)
    {
        if (left.Type != right.Type || left.ReturnsRef != right.ReturnsRef)
        {
            difference = $"'{left.Qualified(spellings)}' returns '{Returned(left, spellings)}' but '{right.Qualified(spellings)}' returns '{Returned(right, spellings)}'";
            return false;
        }

        if (left.Parameters.Count != right.Parameters.Count)
        {
            difference = $"'{left.Qualified(spellings)}' has {left.Parameters.Count} parameters but '{right.Qualified(spellings)}' has {right.Parameters.Count}";
            return false;
        }

        for (var index = 0; index < left.Parameters.Count; index++)
        {
            var leftParameter = left.Parameters[index];
            var rightParameter = right.Parameters[index];
            if (left.ParameterTypeAt(index) != right.ParameterTypeAt(index)
                || leftParameter.IsRef != rightParameter.IsRef
                || !ArrayLengthsMatch(leftParameter, rightParameter, binding))
            {
                difference = $"parameter {index + 1} is '{StaticInterfaceRequirement.Written(leftParameter, left.ParameterTypeAt(index), spellings)}' in '{left.Qualified(spellings)}' " +
                             $"but '{StaticInterfaceRequirement.Written(rightParameter, right.ParameterTypeAt(index), spellings)}' in '{right.Qualified(spellings)}'";
                return false;
            }

        }

        difference = string.Empty;
        return true;
    }

    // A requirement's result as its author writes it, with its 'ref' (#3039).
    private static string Returned(StaticInterfaceRequirement requirement, StaticMethodSpellings spellings) =>
        $"{(requirement.ReturnsRef ? "ref " : string.Empty)}{spellings.TypeName(requirement.Type)}";

    private static bool SignatureMatches(FunctionSyntax implementation, StaticInterfaceRequirement requirement, NameBinding binding)
    {
        var parameters = implementation.Parameters.Skip(1).ToList();
        return implementation.Type == requirement.Type
               && implementation.ReturnsRef == requirement.ReturnsRef
               && parameters.Count == requirement.Parameters.Count
               && parameters.Select((actual, index) => (Actual: actual, Index: index)).All(pair =>
                   ImplementationParameterType(implementation, pair.Actual, pair.Index, binding) == requirement.ParameterTypeAt(pair.Index)
                   && pair.Actual.IsRef == requirement.Parameters[pair.Index].IsRef
                   && ArrayLengthsMatch(pair.Actual, requirement.Parameters[pair.Index], binding));
    }

    private static bool ArrayLengthsMatch(ParameterSyntax left, ParameterSyntax right, NameBinding binding)
    {
        if (left.ArrayLength.HasValue != right.ArrayLength.HasValue)
        {
            return false;
        }

        if (!left.ArrayLength.HasValue)
        {
            return true;
        }

        var leftLen = binding.LengthOf(left);
        var rightLen = binding.LengthOf(right);
        return leftLen is not null && leftLen == rightLen;
    }

    private static string SignatureMismatch(
        string aggregateName,
        FunctionSyntax implementation,
        StaticInterfaceRequirement requirement,
        StaticMethodSpellings spellings,
        NameBinding binding)
    {
        if (implementation.Type != requirement.Type || implementation.ReturnsRef != requirement.ReturnsRef)
        {
            return $"Type '{aggregateName}' member '{requirement.Name}' must return '{Returned(requirement, spellings)}' to satisfy '{requirement.Qualified(spellings)}', found '{(implementation.ReturnsRef ? "ref " : string.Empty)}{spellings.TypeName(implementation.Type)}'.";
        }

        var parameters = implementation.Parameters.Skip(1).ToList();
        if (parameters.Count != requirement.Parameters.Count)
        {
            return $"Type '{aggregateName}' member '{requirement.Name}' must have {requirement.Parameters.Count} parameters to satisfy '{requirement.Qualified(spellings)}', found {parameters.Count}.";
        }

        for (var index = 0; index < parameters.Count; index++)
        {
            var actual = parameters[index];
            var expected = requirement.Parameters[index];
            var actualType = ImplementationParameterType(implementation, actual, index, binding);
            var expectedType = requirement.ParameterTypeAt(index);
            if (actualType != expectedType || actual.IsRef != expected.IsRef || !ArrayLengthsMatch(actual, expected, binding))
            {
                return $"Type '{aggregateName}' member '{requirement.Name}' parameter {index + 1} must be '{StaticInterfaceRequirement.Written(expected, expectedType, spellings)}' " +
                       $"to satisfy '{requirement.Qualified(spellings)}', found '{StaticInterfaceRequirement.Written(actual, actualType, spellings)}'.";
            }
        }

        return $"Type '{aggregateName}' member '{requirement.Name}' does not satisfy '{requirement.Qualified(spellings)}'.";
    }

    private static string ImplementationParameterType(FunctionSyntax implementation, ParameterSyntax actual, int index, NameBinding binding)
    {
        if (binding.BoundNodeOf(implementation) is not FunctionSyntax bound)
        {
            return actual.Type;
        }

        var offset = bound.Parameters.FirstOrDefault() is { IsReceiver: true } ? 1 : 0;
        var under = binding.InstanceOf(implementation) ?? binding;
        return StaticInterfaceRequirement.ParameterType(actual, bound.Parameters.ElementAtOrDefault(index + offset), under);
    }
}

/// <summary>
/// An implementation of a pure requirement, which conforms when it writes nothing its caller can see, pure or not
/// (#3415). The lowered program holds it as the functions rebuilt from it; each that writes is reported with the
/// message, at the place.
/// </summary>
internal sealed record PureImplementation(FunctionSyntax Implementation, SourceSpan At, string Message)
{
    public static IEnumerable<Diagnostic> Unmet(ProgramSyntax lowered, IReadOnlyList<PureImplementation> implementations, FunctionEffects effects) =>
        implementations
            .Where(implementation => lowered.Functions.Any(function =>
                function.AndRebuiltFrom().Contains(implementation.Implementation) && !effects.IsPure(function)))
            .Select(implementation => StaticInterfaceValidator.Violation(implementation.At, implementation.Message));
}

internal sealed record StaticInterfaceRequirement(
    string DeclaredBy,
    string Type,
    string Name,
    IList<ParameterSyntax> Parameters,
    bool IsPure,
    bool ReturnsRef = false,
    IReadOnlyList<string>? ParameterTypes = null)
{
    /// <summary>The semantic type of parameter <paramref name="index"/>, preserving scalar-lowered resource types.</summary>
    public string ParameterTypeAt(int index) => ParameterTypes is not null ? ParameterTypes[index] : Parameters[index].Type;

    /// <summary>The requirement as its author names it, its interface as written: <c>IShape.Area</c>.</summary>
    public string Qualified(StaticMethodSpellings spellings) => $"{spellings.TypeName(DeclaredBy)}.{Name}";

    /// <summary>The requirement's signature as its author writes it: <c>pure u8 IShape.Area()</c>.</summary>
    public string Display(StaticMethodSpellings spellings)
    {
        var parameters = string.Join(", ", Parameters.Select((parameter, index) => $"{Written(parameter, ParameterTypeAt(index), spellings)} {spellings.Variable(parameter.Name)}"));
        return $"{(IsPure ? "pure " : string.Empty)}{(ReturnsRef ? "ref " : string.Empty)}{spellings.TypeName(Type)} {Qualified(spellings)}({parameters})";
    }

    /// <summary>A parameter's type as its author writes it, with its <c>ref</c> and array length.</summary>
    public static string Written(ParameterSyntax parameter, string type, StaticMethodSpellings spellings) =>
        $"{(parameter.IsRef ? "ref " : string.Empty)}{spellings.TypeName(type)}{(parameter.ArrayLength.HasValue ? $"[{ExpressionSourceText.Write(parameter.ArrayLength.Value)}]" : string.Empty)}";

    // A parameter whose type was lowered to a scalar before conformance runs (WholeProgram.ScalarFields, such as an
    // asset selector lowered to u8) keeps its authored type from the bind for conformance and diagnostics.
    public static string ParameterType(ParameterSyntax parameter, ParameterSyntax? bound, NameBinding binding)
    {
        if (binding.ScalarFields.Count != 0 && bound?.WrittenType is { } written)
        {
            var resolved = binding.TypeOf(written).Name;
            if (binding.ScalarFields.TryGetValue(resolved, out var lowered) && parameter.Type == lowered)
            {
                return resolved;
            }
        }

        return parameter.Type;
    }
}

internal sealed record UnionStaticInterfaceRequirement(
    StaticInterfaceRequirement Requirement,
    IReadOnlyList<string> Conformances);
