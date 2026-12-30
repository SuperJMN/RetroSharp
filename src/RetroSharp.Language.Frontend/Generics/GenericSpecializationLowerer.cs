using System.Globalization;
using System.Text;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Closes generic source declarations into ordinary fixed-layout aggregates and ordinary helpers before any SDK or
/// target-owned lowering observes the program. A function <c>specializations</c> names is an explicit specialization of
/// a generic function, as C++'s: the specialization of the generic for the types the function's signature closes it to
/// takes the function's body, and the function is not emitted itself.
/// </summary>
internal static class GenericSpecializationLowerer
{
    /// <summary>
    /// The program with each generic declaration closed for the type arguments it is used with, and the bind's type of
    /// each type the closed program names: a specialization coined for a generic type as the closed type recorded when it
    /// was coined, any other as the type the bind declares by its name.
    /// </summary>
    public static (ProgramSyntax Program, LoweredTypes Types) LowerOrThrow(ProgramSyntax program, NameBinding binding, IReadOnlyDictionary<string, string>? specializations = null)
    {
        var normalized = TypeAliasResolver.ResolveAliases(program, binding);
        LinkedNodes.Require(normalized, binding);
        var explicitOnes = normalized.Functions.Where(function => specializations?.ContainsKey(function.Name) == true)
            .Select(function => (Generic: specializations![function.Name], Function: function)).ToList();
        var functions = explicitOnes.Select(pair => pair.Function).ToHashSet(ReferenceEqualityComparer.Instance);
        var engine = new Engine(normalized.With(functions: normalized.Functions.Where(function => !functions.Contains(function)).ToList()), binding, explicitOnes);
        return (engine.Lower(), engine.Types);
    }

    private static IReadOnlyList<string> AllTypes(ProgramSyntax program)
    {
        var collector = new TypeReferenceCollector();
        collector.Visit(program);
        return collector.Types;
    }

    private static IReadOnlyList<string> FunctionTypes(FunctionSyntax function)
    {
        var collector = new TypeReferenceCollector();
        collector.Visit(function);
        return collector.Types;
    }

    // Linear O(N) walker over every type reference in a lowered program or function for the post-erasure guard.
    private sealed class TypeReferenceCollector : SyntaxWalker
    {
        public List<string> Types { get; } = [];

        protected override void VisitConstDeclaration(ConstDeclarationSyntax node)
        {
            if (node.TypeAnnotation.HasValue)
            {
                Types.Add(node.TypeAnnotation.Value);
            }

            base.VisitConstDeclaration(node);
        }

        protected override void VisitInterface(InterfaceSyntax node)
        {
            foreach (var method in node.Methods)
            {
                Types.Add(method.Type);
                foreach (var parameter in method.Parameters)
                {
                    Types.Add(parameter.Type);
                }
            }

            base.VisitInterface(node);
        }

        protected override void VisitUnion(UnionSyntax node)
        {
            Types.AddRange(node.CaseTypes);
            base.VisitUnion(node);
        }

        protected override void VisitStruct(StructSyntax node)
        {
            foreach (var field in node.Fields)
            {
                Types.Add(field.Type);
            }

            base.VisitStruct(node);
        }

        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            Types.Add(node.Type);
            base.VisitDeclaration(node);
        }

        protected override void VisitFunction(FunctionSyntax node)
        {
            Types.Add(node.Type);
            foreach (var parameter in node.Parameters)
            {
                Types.Add(parameter.Type);
            }

            base.VisitFunction(node);
        }

        protected override void VisitRangeFor(RangeForSyntax node)
        {
            Types.Add(node.Type);
            base.VisitRangeFor(node);
        }

        protected override void VisitCast(CastSyntax node)
        {
            Types.Add(node.Type);
            base.VisitCast(node);
        }

        protected override void VisitSizeOf(SizeOfSyntax node)
        {
            Types.Add(node.Type);
            base.VisitSizeOf(node);
        }

        protected override void VisitOffsetOf(OffsetOfSyntax node)
        {
            Types.Add(node.Type);
            base.VisitOffsetOf(node);
        }
    }

    private sealed class Engine
    {
        private readonly ProgramSyntax program;
        private readonly IReadOnlyDictionary<string, InterfaceSyntax> interfaces;
        private readonly IReadOnlyDictionary<string, TemplateAggregate> aggregateTemplates;
        private readonly IReadOnlyDictionary<string, StructSyntax> concreteAggregates;
        private readonly IReadOnlyDictionary<string, TemplateUnion> unionTemplates;
        private readonly IReadOnlyDictionary<string, UnionSyntax> concreteUnions;
        // The generic functions, and each by the declaration of the bound program it stands for (NameBinding.BoundNodeOf),
        // which the bind names a call's function by. The copies of one interface body share that body, which the bind never
        // names as a call's function.
        private readonly IReadOnlyList<TemplateFunction> functionTemplates;
        private readonly ILookup<Syntax, TemplateFunction> templatesByDeclaration;
        private readonly Dictionary<AggregateKey, AggregateSpecialization> aggregateSpecializations = [];
        private readonly Dictionary<UnionKey, UnionSpecialization> unionSpecializations = [];
        private readonly Dictionary<FunctionKey, FunctionSpecialization> functionSpecializations = [];
        // The aggregates, unions and helpers being closed, each by its template's ordinal in its own list and its arguments
        // as written in the source.
        private readonly GenericExpansion<int, ClosedTypeReference> closingAggregates = new(type => type.TypeArguments);
        private readonly GenericExpansion<int, ClosedTypeReference> closingUnions = new(type => type.TypeArguments);
        private readonly GenericExpansion<int, ClosedTypeReference> closingFunctions = new(type => type.TypeArguments);
        // The bind's type of each type this pass coins, by the name it coins, recorded as it coins it.
        private readonly Dictionary<string, ResolvedType> coinedTypes = new(StringComparer.Ordinal);
        // What each name this pass coins closes, as the program's declarations record it (DeclarationKind.Specialization).
        private readonly List<DeclarationSymbol> coined = [];
        private readonly HashSet<string> declaredTypes = new(StringComparer.Ordinal);
        private readonly StaticMethodSpellings spellings;
        // The bind, which chooses each call's function and its type arguments, asked under each specialization's
        // substitution (NameBinding.Under).
        private readonly NameBinding binding;

        private readonly DiagnosticSite site = new();

        // The explicit specializations, by the generic each specializes, and the body each gives its specialization.
        private readonly IReadOnlyList<(string Generic, FunctionSyntax Function)> explicitSpecializations;
        private readonly Dictionary<FunctionKey, FunctionSyntax> explicitBodies = [];

        public Engine(ProgramSyntax program, NameBinding binding, IReadOnlyList<(string Generic, FunctionSyntax Function)> explicitSpecializations)
        {
            this.program = program;
            this.binding = binding;
            this.explicitSpecializations = explicitSpecializations;
            Types = new LoweredTypes(binding, coinedTypes);
            interfaces = program.Interfaces.ToDictionary(item => item.Name, StringComparer.Ordinal);
            aggregateTemplates = program.Structs
                .Select((declaration, ordinal) => new TemplateAggregate(declaration, ordinal))
                .Where(item => item.Declaration.TypeParameters.Count != 0)
                .ToDictionary(item => item.Declaration.Name, StringComparer.Ordinal);
            concreteAggregates = program.Structs
                .Where(item => item.TypeParameters.Count == 0)
                .ToDictionary(item => item.Name, StringComparer.Ordinal);
            unionTemplates = program.Unions
                .Select((declaration, ordinal) => new TemplateUnion(declaration, ordinal))
                .Where(item => item.Declaration.TypeParameters.Count != 0)
                .ToDictionary(item => item.Declaration.Name, StringComparer.Ordinal);
            concreteUnions = program.Unions
                .Where(item => item.TypeParameters.Count == 0)
                .ToDictionary(item => item.Name, StringComparer.Ordinal);
            functionTemplates = program.Functions
                .Select((declaration, ordinal) => new TemplateFunction(declaration, ordinal))
                .Where(item => item.Declaration.TypeParameters.Count != 0)
                .ToList();
            templatesByDeclaration = functionTemplates.ToLookup<TemplateFunction, Syntax>(item => binding.BoundNodeOf(item.Declaration)!, ReferenceEqualityComparer.Instance);
            declaredTypes.UnionWith(program.Structs.Select(item => item.Name)
                .Concat(program.Unions.Select(item => item.Name))
                .Concat(program.Interfaces.Select(item => item.Name))
                .Concat(program.Enums.Select(item => item.Name)));

            spellings = StaticMethodSpellings.Build(program);
        }

        public LoweredTypes Types { get; }

        // Whether the language knows a type by its name: a built-in type, a type the program declares, or a
        // specialization this pass made.
        private bool Declares(string type) => ArgumentApplicability.BuiltInTypes.Contains(type) || declaredTypes.Contains(type);

        public ProgramSyntax Lower()
        {
            ValidateDeclarations();
            var empty = new Dictionary<string, ClosedTypeReference>(StringComparer.Ordinal);
            var closedInterfaces = program.Interfaces.Select(contract => new InterfaceSyntax(
                contract.Name,
                contract.ComposedInterfaces.ToList(),
                contract.Methods.Select(method => new InterfaceMethodSyntax(
                    CloseType(method, method.Type, empty, $"result of interface requirement '{contract.Name}.{method.Name}'", true),
                    method.Name,
                    method.Parameters.Select(parameter => new ParameterSyntax(
                        CloseType(parameter, parameter.Type, empty, $"parameter '{contract.Name}.{method.Name}.{spellings.Variable(parameter.Name)}'", true),
                        parameter.Name,
                        parameter.DefaultValue,
                        parameter.IsReceiver,
                        parameter.IsRef, parameter.IsImplicitReceiver)
                    {
                        ArrayLength = parameter.ArrayLength.Map(length => RewriteExpression(length, binding, empty)),
                        Attributes = parameter.Attributes,
                    }.From(parameter)).ToList(),
                    method.IsPure,
                    returnsRef: method.ReturnsRef).From(method).Rebuilt(method)).ToList()).From(contract)).ToList();
            var structures = program.Structs
                .Where(structure => structure.TypeParameters.Count == 0)
                .Select(structure => RewriteConcreteAggregate(structure, empty))
                .ToList();
            var unions = program.Unions
                .Where(union => union.TypeParameters.Count == 0)
                .Select(union => RewriteConcreteUnion(union, empty))
                .ToList();
            var constants = program.Constants.Select(constant => new ConstDeclarationSyntax(
                constant.TypeAnnotation.Map(type => CloseType(constant, type, empty, $"constant '{constant.Name}'", false)),
                constant.Name,
                RewriteExpression(constant.Value, binding, empty)).From(constant)).ToList();
            var enums = program.Enums.Select(enumeration => new EnumSyntax(
                enumeration.Name,
                enumeration.Members.Select(member => new EnumMemberSyntax(
                    member.Name,
                    member.Value.Map(value => RewriteExpression(value, binding, empty))).From(member)).ToList()).From(enumeration)).ToList();
            var declarations = program.TopLevelDeclarations.Select(declaration => RewriteDeclaration(declaration, binding, empty)).ToList();

            // Before any call is specialized, so each specialization an explicit one gives takes its body.
            foreach (var (generic, function) in explicitSpecializations)
            {
                DeclareExplicit(generic, function);
            }

            var concreteFunctions = new Dictionary<int, FunctionSyntax>();
            for (var index = 0; index < program.Functions.Count; index++)
            {
                if (program.Functions[index].TypeParameters.Count == 0)
                {
                    var function = program.Functions[index];
                    concreteFunctions[index] = RewriteFunction(function, Signature(function, function.Name, empty), empty, binding);
                }
            }

            structures.AddRange(aggregateSpecializations
                .OrderBy(pair => pair.Key.Ordinal)
                .ThenBy(pair => pair.Key.TypeVector, StringComparer.Ordinal)
                .Select(pair => pair.Value.Declaration
                                ?? throw new InternalCompilerError($"Generic aggregate specialization '{pair.Value.Name}' was not completed.")));
            unions.AddRange(unionSpecializations
                .OrderBy(pair => pair.Key.Ordinal)
                .ThenBy(pair => pair.Key.TypeVector, StringComparer.Ordinal)
                .Select(pair => pair.Value.Declaration
                                ?? throw new InternalCompilerError($"Generic union specialization '{pair.Value.Name}' was not completed.")));
            var functions = new List<FunctionSyntax>();
            for (var index = 0; index < program.Functions.Count; index++)
            {
                if (concreteFunctions.TryGetValue(index, out var concrete))
                {
                    functions.Add(concrete);
                }

                functions.AddRange(functionSpecializations
                    .Where(pair => pair.Key.Ordinal == index)
                    .OrderBy(pair => pair.Key.TypeVector, StringComparer.Ordinal)
                    .Select(pair => pair.Value.Function
                                    ?? throw new InternalCompilerError($"Generic helper specialization '{pair.Value.Name}' was not completed.")));
            }

            var lowered = program.With(
                typeAliases: [],
                interfaces: closedInterfaces,
                unions: unions,
                structs: structures,
                constants: constants,
                enums: enums,
                topLevelDeclarations: declarations,
                functions: functions,
                declarations: [.. program.Declarations, .. coined]);
            AssertErased(lowered);
            return lowered;
        }

        private void ValidateDeclarations()
        {
            foreach (var structure in program.Structs.Where(structure =>
                         structure.TypeParameters.Count != 0
                         && structure.DeclarationKind == AggregateDeclarationKind.StaticClass))
            {
                using var _ = site.At(structure);
                throw site.Error(DiagnosticCodes.GenericDeclaration, $"Generic declaration '{spellings.TypeName(structure.Name)}' is a static class; only fixed-layout structs may be generic.");
            }

            foreach (var (declaration, owner, parameters) in program.Structs
                         .Select(structure => ((Syntax)structure, $"{structure.DeclarationKind.ToString().ToLowerInvariant()} '{spellings.TypeName(structure.Name)}'", structure.TypeParameters))
                         .Concat(program.Unions.Select(union => ((Syntax)union, $"union '{spellings.TypeName(union.Name)}'", union.TypeParameters)))
                         .Concat(program.Functions.Select(function => ((Syntax)function, $"helper '{spellings.Spell(function.Name)}'", function.TypeParameters))))
            {
                // A type parameter has no node of its own: its errors are placed at the declaration.
                using var _ = site.At(declaration);
                var unknown = parameters.FirstOrDefault(parameter => !parameter.IsDeclared);
                if (unknown is not null)
                {
                    throw site.Error(DiagnosticCodes.GenericDeclaration, $"Unknown type parameter '{unknown.Name}' in constraint clause for generic {owner}.");
                }

                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameter in parameters)
                {
                    if (!names.Add(parameter.Name))
                    {
                        throw site.Error(DiagnosticCodes.GenericDeclaration, $"Generic {owner} declares type parameter '{parameter.Name}' more than once.");
                    }

                    if (parameter.IsConst)
                    {
                        if (parameter.Constraints.Count != 0)
                        {
                            throw site.Error(DiagnosticCodes.GenericDeclaration, $"Constant parameter '{parameter.Name}' of generic {owner} cannot have a 'where' constraint; it stands for a byte constant, not a type.");
                        }

                        continue;
                    }

                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var constraint in parameter.Constraints)
                    {
                        if (!seen.Add(constraint))
                        {
                            throw site.Error(DiagnosticCodes.GenericDeclaration, $"Generic {owner} type parameter '{parameter.Name}' lists constraint '{spellings.TypeName(constraint)}' more than once.");
                        }

                        if (!interfaces.ContainsKey(constraint))
                        {
                            var kind = program.Structs.Any(structure => structure.Name == constraint) ? "non-interface" : "unknown";
                            throw site.Error(DiagnosticCodes.GenericDeclaration, $"Generic {owner} type parameter '{parameter.Name}' has {kind} constraint '{spellings.TypeName(constraint)}'; constraints must name static interfaces.");
                        }
                    }
                }
            }

            foreach (var structure in program.Structs.Where(structure => structure.TypeParameters.Count != 0))
            {
                RejectUnknownTypeParameters(
                    structure.Fields.Select(field => ((Syntax)field, field.Type)),
                    structure.TypeParameters,
                    $"generic {structure.DeclarationKind.ToString().ToLowerInvariant()} '{spellings.TypeName(structure.Name)}'");
            }

            foreach (var union in program.Unions.Where(union => union.TypeParameters.Count != 0))
            {
                if (union.TypeParameters.FirstOrDefault(parameter => parameter.IsConst) is { } constant)
                {
                    using var _ = site.At(union);
                    throw site.Error(DiagnosticCodes.GenericDeclaration, $"Generic union '{spellings.TypeName(union.Name)}' cannot declare constant parameter '{constant.Name}'; union cases are types.");
                }

                RejectUnknownTypeParameters(
                    union.CaseTypes.Select(caseType => ((Syntax)union, caseType)),
                    union.TypeParameters,
                    $"generic union '{spellings.TypeName(union.Name)}'");
            }

            foreach (var function in program.Functions.Where(function => function.TypeParameters.Count != 0))
            {
                RejectUnknownTypeParameters(
                    function.Parameters.Select(parameter => ((Syntax)parameter, parameter.Type)).Append((function, function.Type)),
                    function.TypeParameters,
                    $"generic helper '{spellings.Spell(function.Name)}'");
            }
        }

        private void RejectUnknownTypeParameters(
            IEnumerable<(Syntax Node, string Type)> types,
            IReadOnlyList<TypeParameterSyntax> parameters,
            string owner)
        {
            var declared = parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
            var constants = parameters.Where(parameter => parameter.IsConst).Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
            var closedTypes = types.Select(item => (item.Node, Type: ClosedTypeReference.Parse(item.Type))).ToList();
            foreach (var (node, type) in closedTypes)
            {
                if (ConstantUsedAsType(constants)(type) is { } misused)
                {
                    using var _ = site.At(node);
                    throw site.Error(DiagnosticCodes.GenericTypeUse, $"Constant parameter '{misused}' in {owner} is a value and cannot be used as a type.");
                }
            }

            foreach (var (node, written) in closedTypes)
            foreach (var type in Flatten(written))
            {
                if (type.TypeArguments.Count != 0 || Declares(type.Name) || declared.Contains(type.Name))
                {
                    continue;
                }

                if (type.Name.Length == 1 && char.IsUpper(type.Name[0]))
                {
                    using var _ = site.At(node);
                    throw site.Error(DiagnosticCodes.GenericTypeUse, $"Unknown type parameter '{type.Name}' in {owner}.");
                }
            }
        }

        // A constant parameter may be the argument of another generic, but never a type itself
        // (directly or as a pointer target).
        private static Func<ClosedTypeReference, string?> ConstantUsedAsType(IReadOnlySet<string> constants) => type =>
            type.TypeArguments.Count == 0 && constants.Contains(type.Name)
                ? type.Name
                : type.Name == "ptr"
                    ? type.TypeArguments.Select(ConstantUsedAsType(constants)).FirstOrDefault(name => name is not null)
                    : null;

        private static IEnumerable<ClosedTypeReference> Flatten(ClosedTypeReference type)
        {
            yield return type;
            foreach (var child in type.TypeArguments.SelectMany(Flatten))
            {
                yield return child;
            }
        }

        private UnionSyntax RewriteConcreteUnion(
            UnionSyntax union,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) =>
            new UnionSyntax(
                union.Name,
                union.CaseTypes.Select(caseType =>
                    CloseType(union, caseType, substitutions, $"case of union '{spellings.TypeName(union.Name)}'", true)).ToList(),
                conformances: union.Conformances.ToList()).From(union);

        private StructSyntax RewriteConcreteAggregate(
            StructSyntax structure,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) =>
            new StructSyntax(
                structure.Name,
                structure.Fields.Select(field => field.With(
                    CloseType(field, field.Type, substitutions, $"field '{structure.Name}.{field.Name}'", true),
                    field.ArrayLength.Map(length => RewriteExpression(length, binding, substitutions)))).ToList(),
                structure.Conformances.ToList(),
                structure.DeclarationKind,
                explicitSize: structure.ExplicitSize).From(structure);

        // A function's closed parameters and result, with its body as written: what a call reads of a specialization,
        // known before its body is rewritten, so a call inside that body has it too. It never reaches the lowered program.
        private FunctionSyntax Signature(
            FunctionSyntax source,
            string emittedName,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            var parameters = source.Parameters.Select(parameter => new ParameterSyntax(
                CloseType(parameter, parameter.Type, substitutions, $"parameter '{source.Name}.{spellings.Variable(parameter.Name)}'", true),
                parameter.Name,
                parameter.DefaultValue,
                parameter.IsReceiver,
                parameter.IsRef, parameter.IsImplicitReceiver)
            {
                ArrayLength = parameter.ArrayLength,
                Attributes = parameter.Attributes,
            }.From(parameter)).ToList();
            return new FunctionSyntax(
                CloseType(source, source.Type, substitutions, $"result of helper '{spellings.Spell(source.Name)}'", true),
                emittedName,
                parameters,
                source.Block,
                source.IsExpressionBodied,
                source.IsInline,
                source.IsPure,
                source.IsExtern,
                source.Attributes,
                source.IsCompilerGenerated,
                returnsRef: source.ReturnsRef).From(source);
        }

        private FunctionSyntax RewriteFunction(
            FunctionSyntax source,
            FunctionSyntax signature,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            NameBinding under)
        {
            var parameters = signature.Parameters.Select(parameter => new ParameterSyntax(
                parameter.Type,
                parameter.Name,
                parameter.DefaultValue.Map(value => RewriteExpression(value, under, substitutions)),
                parameter.IsReceiver,
                parameter.IsRef, parameter.IsImplicitReceiver)
            {
                ArrayLength = parameter.ArrayLength.Map(value => RewriteExpression(value, under, substitutions)),
                Attributes = parameter.Attributes,
            }.From(parameter)).ToList();
            return new FunctionSyntax(
                signature.Type,
                signature.Name,
                parameters,
                RewriteBlock(source.Block, under, substitutions),
                source.IsExpressionBodied,
                source.IsInline,
                source.IsPure,
                source.IsExtern,
                source.Attributes.Select(attribute => attribute with
                {
                    Arguments = attribute.Arguments.Select(value => RewriteExpression(value, under, substitutions)).ToList(),
                }).ToList(),
                source.IsCompilerGenerated,
                returnsRef: source.ReturnsRef).From(source).Rebuilt(source);
        }

        private BlockSyntax RewriteBlock(
            BlockSyntax block,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            var statements = new List<StatementSyntax>();
            foreach (var statement in block.Statements)
            {
                statements.Add(RewriteStatement(statement, under, substitutions));
            }

            return block.WithStatements(statements).From(block);
        }

        private StatementSyntax RewriteStatement(
            StatementSyntax statement,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            using var _ = site.At(statement);
            return RewriteStatementCore(statement, under, substitutions).From(statement);
        }

        private StatementSyntax RewriteStatementCore(
            StatementSyntax statement,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) => statement switch
            {
                BlockSyntax nestedBlock => RewriteBlock(nestedBlock, under, substitutions),
                ConstDeclarationSyntax constant => RewriteConstant(constant, under, substitutions),
                DeclarationSyntax declaration => RewriteDeclaration(declaration, under, substitutions),
                ExpressionStatementSyntax expression => new ExpressionStatementSyntax(RewriteExpression(expression.Expression, under, substitutions, discarded: true)),
                IfElseSyntax conditional => new IfElseSyntax(
                    RewriteExpression(conditional.Condition, under, substitutions),
                    RewriteBlock(conditional.ThenBlock, under, substitutions),
                    conditional.ElseBlock.Map(block => RewriteBlock(block, under, substitutions))),
                WhileSyntax loop => new WhileSyntax(
                    RewriteExpression(loop.Condition, under, substitutions),
                    RewriteBlock(loop.Body, under, substitutions)),
                DoWhileSyntax loop => new DoWhileSyntax(
                    RewriteBlock(loop.Body, under, substitutions),
                    RewriteExpression(loop.Condition, under, substitutions)),
                RangeForSyntax loop => RewriteRange(loop, under, substitutions),
                ForSyntax loop => RewriteFor(loop, under, substitutions),
                SwitchSyntax @switch => new SwitchSyntax(
                    RewriteExpression(@switch.Subject, under, substitutions),
                    @switch.Cases.Select(@case => RewriteCase(@case, under, substitutions)).ToList(),
                    @switch.DefaultBlock.Map(block => RewriteBlock(block, under, substitutions))),
                ReturnSyntax returned => new ReturnSyntax(returned.Expression.Map(value => RewriteExpression(value, under, substitutions))),
                BreakSyntax or ContinueSyntax => statement,
                _ => throw new InternalCompilerError($"Generic specialization does not recognize statement '{statement.GetType().Name}'."),
            };

        private ConstDeclarationSyntax RewriteConstant(
            ConstDeclarationSyntax constant,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) =>
            new ConstDeclarationSyntax(
                constant.TypeAnnotation.Map(type => CloseType(constant, type, substitutions, $"constant '{constant.Name}'", false)),
                constant.Name,
                RewriteExpression(constant.Value, under, substitutions)).From(constant);

        private DeclarationSyntax RewriteDeclaration(
            DeclarationSyntax declaration,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) =>
            declaration.With(
                CloseType(declaration, declaration.Type, substitutions, $"declaration '{spellings.Variable(declaration.Name)}'", true),
                arrayLength: declaration.ArrayLength.Map(value => RewriteExpression(value, under, substitutions)),
                initialization: declaration.Initialization.Map(value => RewriteExpression(value, under, substitutions)),
                compilerStorage: CloseStorage(declaration.CompilerStorage, under, substitutions));

        // A local that holds an element's index, which the parser captures in the template's body, holds it in the closed
        // body's element, which answers the instance (NameBinding.InstanceOf).
        private CompilerStorageOrigin? CloseStorage(
            CompilerStorageOrigin? origin,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) => origin?.Element switch
            {
                IndexLValue element => origin with { Element = RewriteLValue(element, under, substitutions) },
                ExpressionSyntax element => origin with { Element = RewriteExpression(element, under, substitutions) },
                _ => origin,
            };

        private RangeForSyntax RewriteRange(
            RangeForSyntax loop,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            return loop.With(
                CloseType(loop.Type, substitutions, $"range variable '{spellings.Variable(loop.Identifier)}'", true),
                start: RewriteExpression(loop.Start, under, substitutions),
                end: RewriteExpression(loop.End, under, substitutions),
                body: RewriteBlock(loop.Body, under, substitutions));
        }

        private ForSyntax RewriteFor(
            ForSyntax loop,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            return new ForSyntax(
                loop.Initializer.Map(value => RewriteStatement(value, under, substitutions)),
                loop.Condition.Map(value => RewriteExpression(value, under, substitutions)),
                loop.Increment.Map(value => RewriteExpression(value, under, substitutions)),
                RewriteBlock(loop.Body, under, substitutions));
        }

        // A case's block and an arm's value are rewritten where each designation of their closed patterns is a local of
        // its case type.
        private SwitchCaseSyntax RewriteCase(
            SwitchCaseSyntax @case,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            var patterns = @case.Patterns.Select(pattern => RewritePattern(pattern, under, substitutions)).ToList();
            return new SwitchCaseSyntax(patterns, RewriteBlock(@case.Block, under, substitutions)).From(@case);
        }

        private SwitchExpressionArmSyntax RewriteArm(
            SwitchExpressionArmSyntax arm,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            var patterns = arm.Patterns.Select(pattern => RewritePattern(pattern, under, substitutions)).ToList();
            return new SwitchExpressionArmSyntax(patterns, RewriteExpression(arm.Value, under, substitutions));
        }

        private SwitchCasePatternSyntax RewritePattern(
            SwitchCasePatternSyntax pattern,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            if (pattern.TypePattern.HasValue)
            {
                // The pattern is written at its Start, which the closed pattern takes over.
                var typePattern = pattern.TypePattern.Value;
                var closedType = CloseType(pattern.Start, typePattern.Type, substitutions, "union type pattern", true);
                if (closedType == typePattern.Type)
                {
                    return pattern;
                }

                var closed = new SwitchCasePatternSyntax(closedType, typePattern.Designation);
                closed.Start.From(pattern.Start);
                return closed;
            }

            var start = RewriteExpression(pattern.Start, under, substitutions);
            return pattern.End.Match(
                end => new SwitchCasePatternSyntax(start, RewriteExpression(end, under, substitutions)),
                () => new SwitchCasePatternSyntax(start));
        }

        private ExpressionSyntax RewriteExpression(
            ExpressionSyntax expression,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            bool discarded = false)
        {
            using var _ = site.At(expression);
            // A call can be the only use of a closed type once target selection drops its function.
            // Close the type its value needs, already substituted by the bind, without the function.
            if (!discarded && expression is FunctionCall or QualifiedCallSyntax
                && binding.BoundNodeOf(expression) is ExpressionSyntax call && under.MissingVariant(call) is not null
                && under.TypeOf(call) is { Arguments.Count: > 0, IsArray: false } result)
            {
                var none = new Dictionary<string, ClosedTypeReference>(StringComparer.Ordinal);
                Types.RecordResult(result, CloseTypeReference(Projected(result), none, "result of a call", true).CanonicalName);
            }

            return RewriteExpressionCore(expression, under, substitutions).From(expression);
        }

        private ExpressionSyntax RewriteExpressionCore(
            ExpressionSyntax expression,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) => expression switch
            {
                AssignmentSyntax assignment => new AssignmentSyntax(
                    RewriteLValue(assignment.Left, under, substitutions),
                    assignment.OperatorSymbol,
                    RewriteExpression(assignment.Right, under, substitutions)),
                PostfixMutationSyntax mutation => new PostfixMutationSyntax(
                    RewriteLValue(mutation.Target, under, substitutions),
                    mutation.OperatorSymbol),
                FunctionCall call => RewriteFunctionCall(call, under, substitutions),
                QualifiedCallSyntax call => RewriteQualifiedCall(call, under, substitutions),
                NamedArgumentSyntax named => new NamedArgumentSyntax(named.Name, RewriteExpression(named.Expression, under, substitutions)),
                RefArgumentSyntax reference => new RefArgumentSyntax(RewriteExpression(reference.Target, under, substitutions)),
                BinaryExpressionSyntax binary => binary.With(
                    RewriteExpression(binary.Left, under, substitutions),
                    RewriteExpression(binary.Right, under, substitutions)),
                UnaryExpressionSyntax unary => new UnaryExpressionSyntax(unary.OperatorSymbol, RewriteExpression(unary.Operand, under, substitutions)),
                ConditionalExpressionSyntax conditional => new ConditionalExpressionSyntax(
                    RewriteExpression(conditional.Condition, under, substitutions),
                    RewriteExpression(conditional.WhenTrue, under, substitutions),
                    RewriteExpression(conditional.WhenFalse, under, substitutions)),
                CastSyntax cast => new CastSyntax(
                    CloseType(cast.Type, substitutions, "cast", true),
                    RewriteExpression(cast.Expression, under, substitutions)),
                MemberAccessSyntax member => member.With(RewriteExpression(member.Target, under, substitutions)),
                IndexExpressionSyntax index => index.WithIndex(RewriteExpression(index.Index, under, substitutions)),
                ArrayInitializerSyntax array => new ArrayInitializerSyntax(array.Elements.Select(value => RewriteExpression(value, under, substitutions))),
                StructInitializerSyntax structure => new StructInitializerSyntax(structure.Fields.Select(field => field.With(
                    RewriteExpression(field.Expression, under, substitutions))),
                    structure.Type is null ? null : CloseType(structure.Type, substitutions, "struct initializer", true)),
                SwitchExpressionSyntax @switch => new SwitchExpressionSyntax(
                    RewriteExpression(@switch.Subject, under, substitutions),
                    @switch.Arms.Select(arm => RewriteArm(arm, under, substitutions)).ToList(),
                    @switch.DefaultValue.Map(value => RewriteExpression(value, under, substitutions))),
                // Under a substitution the type written may be a parameter's, whatever the closed type is named (a
                // program may name a type as a template names its parameter), so its bytes and its fields' offsets
                // travel as their values, the bind's for the closed type, as an array's length does below; with none
                // the node keeps the type its author wrote, which the bind reads it by (#4049). The closed type is asked
                // by its name (LoweredTypes), not by the node under the substitution as the length is: a generic struct's
                // field length is closed with the program's bind, which holds no substitution.
                SizeOfSyntax size when CloseType(size.Type, substitutions, "sizeof", true) is var closed =>
                    substitutions.Count > 0 && binding.BytesOf(Types.Of(closed)) is { } bytes
                        ? ConstantValue.Untyped(bytes).Written(size)
                        : size.WithType(closed),
                OffsetOfSyntax offset when CloseType(offset.Type, substitutions, "offsetof", true) is var closed =>
                    substitutions.Count > 0 && binding.OffsetsOf(Types.Of(closed)) is { } offsets
                        ? ConstantValue.Untyped(offsets.TryGetValue(offset.Field, out var at) ? at : throw new CompilerDiagnosticException(ConstantEvaluator.MissingField(offset, closed))).Written(offset)
                        : offset.WithType(closed),
                IdentifierSyntax identifier when substitutions.TryGetValue(identifier.Identifier, out var argument)
                                                 && IsConstantArgument(argument) =>
                    new ConstantSyntax(argument.Name) { FoldedFrom = identifier },
                // A constant is the bind's, under the substitution, as the fold writes it, as an array's length is below:
                // a closed body shares its names with its template, so no later pass tells one instantiation's from another's.
                IdentifierSyntax identifier when substitutions.Count > 0 && under.Names.ConstantOf(identifier) is { } value => value.Written(identifier),
                // The length of an array is the bind's, under the substitution, as the fold writes it: none reaches a later pass.
                // One it does not value is rebuilt as every linked node of a closed body is, so the body shares none with
                // its template (NameBinding.InstanceOf).
                CountOfSyntax count when under.ValueOf((ExpressionSyntax)binding.BoundNodeOf(count)!) is int length => ConstantValue.Untyped(length).Written(count),
                CountOfSyntax count => new CountOfSyntax(count.Base).Rebuilt(count),
                // Text a sink takes is lowered before (TextSinkLowerer): what is left is the argument of a call that names no
                // function, whose error the stage that binds the closed call reports.
                ConstantSyntax or IdentifierSyntax or InterpolatedStringSyntax => expression,
                _ => throw new InternalCompilerError($"Generic specialization does not recognize expression '{expression.GetType().Name}'."),
            };

        private LValue RewriteLValue(
            LValue value,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) => value switch
            {
                IdentifierLValue => value,
                IndexLValue index => index.WithIndex(RewriteExpression(index.Index, under, substitutions)),
                PointerDerefLValue pointer => new PointerDerefLValue(RewriteExpression(pointer.Expression, under, substitutions)),
                MemberAccessLValue member => new MemberAccessLValue((MemberAccessSyntax)RewriteExpression(member.MemberAccess, under, substitutions)),
                CallLValue call => new CallLValue(RewriteExpression(call.Call, under, substitutions)),
                _ => throw new InternalCompilerError($"Generic specialization does not recognize lvalue '{value.GetType().Name}'."),
            };

        private ExpressionSyntax RewriteFunctionCall(
            FunctionCall call,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            var arguments = call.Parameters.Select(value => RewriteExpression(value, under, substitutions)).ToList();
            return Specialized(call, under, arguments, call.HasExplicitReceiver ? call.Name : null)
                   ?? new FunctionCall(call.Name, arguments, hasExplicitReceiver: call.HasExplicitReceiver).Rebuilt(call);
        }

        // A call through a value passes the value first.
        private ExpressionSyntax RewriteQualifiedCall(
            QualifiedCallSyntax call,
            NameBinding under,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            var arguments = call.Parameters.Select(value => RewriteExpression(value, under, substitutions)).ToList();
            return (ExpressionSyntax?)Specialized(call, under, [call.Receiver, .. arguments], call.Method)
                   ?? call.With(call.Receiver, arguments);
        }

        // The call to the specialization of the generic function the bind names for a call, under the substitution of the
        // code it is written in, with the type arguments the bind gives it; null where the call stays as written. A
        // receiver template whose arguments the call does not take, with no type argument written, is specialized as well:
        // the static interfaces' lowering reports it with the receiver's other members. Any other call that cannot reach
        // a specialization, or that writes type arguments for what is not generic, is the bind's error (NameBinding.ErrorOf);
        // a call it gives none, such as one to a function that is not generic or one passing an interface value, stays.
        // A call through a value keeps the member name it was written with: StaticInterfaceLowerer runs the specialization
        // that stands for the declaration the bind names with the call's receiver type (LoweredCallees), as it runs any
        // receiver method; a direct call names the specialization.
        private FunctionCall? Specialized(Syntax call, NameBinding under, IReadOnlyList<ExpressionSyntax> arguments, string? receiverMember)
        {
            // A call a pass generated has no bound target unless it recorded one (TextSinkLowerer).
            if (call.IsCompilerGenerated && binding.GeneratedCallOf(call) is null)
            {
                return null;
            }

            var bound = binding.BoundNodeOf(call)
                        ?? throw new InternalCompilerError($"A {call.GetType().Name} stands for no node of the bound program.");
            var declaration = under.FunctionOf(bound, binding.Target);
            var written = WrittenTypeArgumentCount(bound) != 0;
            if (declaration is FunctionSyntax { TypeParameters.Count: > 0 } generic)
            {
                var refusal = under.RefusalOf(bound, generic);
                if ((refusal is null || !written && refusal.Kind is RefusalKind.Argument or RefusalKind.Shape && binding.TakesReceiver(generic))
                    && under.TypeArgumentsOf(bound, generic) is { } typeArguments)
                {
                    var specialization = Specialize(generic, typeArguments, written);
                    return new FunctionCall(receiverMember ?? specialization.Name, arguments, hasExplicitReceiver: receiverMember is not null).Rebuilt(call);
                }
            }

            if ((declaration is null or FunctionSyntax { TypeParameters.Count: > 0 } || written) && under.ErrorOf(bound) is { } error)
            {
                throw new CompilerDiagnosticException(error);
            }

            return null;
        }

        private static int WrittenTypeArgumentCount(Syntax call) => call switch
        {
            FunctionCall named => named.WrittenTypeArguments.Count,
            QualifiedCallSyntax qualified => qualified.WrittenTypeArguments.Count + qualified.WrittenOwnerTypeArguments.Count,
            _ => 0,
        };

        // The specialization of a generic declaration of the bound program for the type arguments the bind gives a call
        // to it, each projected to the lowered program (Projected) and closed, as written or inferred.
        private FunctionSpecialization Specialize(FunctionSyntax generic, IReadOnlyList<ResolvedType> typeArguments, bool written)
        {
            var template = templatesByDeclaration[generic].ToList() is [var one]
                ? one
                : throw new InternalCompilerError($"Generic function '{generic.Name}' stands for {templatesByDeclaration[generic].Count()} functions of the lowered program.");
            var parameters = binding.TypeParametersOf(generic);
            if (parameters.Count != template.Declaration.TypeParameters.Count || typeArguments.Count != parameters.Count)
            {
                throw new InternalCompilerError($"Generic function '{generic.Name}' has {parameters.Count} type parameter(s) in the bind, {template.Declaration.TypeParameters.Count} lowered and {typeArguments.Count} type argument(s).");
            }

            var owner = $"helper '{template.Declaration.Name}'";
            var none = new Dictionary<string, ClosedTypeReference>(StringComparer.Ordinal);
            var texts = template.Declaration.TypeParameters.Zip(typeArguments).Select((pair, index) => (pair.First.Name, Closed: CloseArgument(
                    pair.First,
                    Projected(pair.Second),
                    none,
                    written ? $"explicit type argument {index + 1} for {owner}" : $"inferred type argument for {owner}",
                    owner)))
                .ToDictionary(pair => pair.Name, pair => pair.Closed, StringComparer.Ordinal);
            ValidateTypeVector(template.Declaration.TypeParameters, texts, $"helper '{spellings.Spell(template.Declaration.Name)}'");
            return SpecializeFunction(template, texts, parameters.Zip(typeArguments).ToDictionary(pair => pair.First, pair => pair.Second));
        }

        // A type of the bind as the lowered program names it, by its structure: a type the program declares by its
        // declaration's name, which type lowering keeps and DuplicateTypeNameValidator keeps unique; a constant the
        // target declares by its entry's lowered name; a constant argument by its value; a built-in type by its name;
        // each argument so.
        private static ClosedTypeReference Projected(ResolvedType type)
        {
            var name = type.Symbol switch
            {
                StaticValueSymbol constant => constant.Entry.Lowered,
                TopLevelSymbol { Entry: { } entry } => entry.Lowered,
                { } symbol when symbol.Declarations.Select(declaration => DeclaredName(declaration.Node)).FirstOrDefault(found => found is not null) is { } declared => declared,
                _ => type.Arguments.Count == 0 ? type.Name : type.Head,
            };
            return ClosedTypeReference.Named(name, type.Arguments.Select(Projected));
        }

        private static string? DeclaredName(Syntax declaration) => declaration switch
        {
            AggregateSyntax source => source.Name,
            StructSyntax structure => structure.Name,
            UnionSyntax union => union.Name,
            EnumSyntax enumeration => enumeration.Name,
            InterfaceSyntax contract => contract.Name,
            _ => null,
        };

        // A closed type of this pass as the bind's type, the inverse of Projected: a decimal as a constant argument, a name
        // as the type it names (Types: a specialization as the type recorded when it was coined), each argument so.
        private ResolvedType BoundOf(ClosedTypeReference type)
        {
            if (IsConstantArgument(type))
            {
                return new ResolvedType(type.Name, null) { IsValue = true };
            }

            var named = Types.Of(type.Name);
            return type.TypeArguments.Count == 0
                ? named
                : ResolvedType.Generic(type.Name, named.Symbol, type.TypeArguments.Select(BoundOf).ToList());
        }

        // An explicit specialization of the generic function 'generic': the type vector its signature closes one template
        // of that name to, which must keep the template's rules and no other explicit specialization may give, takes its
        // body. Its errors are reported at it.
        private void DeclareExplicit(string generic, FunctionSyntax function)
        {
            using var _ = site.At(function);
            var written = spellings.Spell(generic);
            var actual = function.Parameters.Select(parameter => parameter.Type).Prepend(function.Type).Select(ClosedTypeReference.Parse).ToList();
            var matches = functionTemplates.Where(template => template.Declaration.Name == generic).Select(template =>
            {
                var names = template.Declaration.TypeParameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
                var unified = new Dictionary<string, ClosedTypeReference>(StringComparer.Ordinal);
                var pattern = template.Declaration.Parameters.Select(parameter => parameter.Type).Prepend(template.Declaration.Type).Select(ClosedTypeReference.Parse).ToList();
                var unifies = pattern.Count == actual.Count && pattern.Zip(actual).All(pair => ClosedTypeReference.Unify(pair.First, pair.Second, names, unified)) && unified.Count == names.Count;
                return (template, unified, unifies);
            }).Where(match => match.unifies).ToList();
            if (matches is not [var (template, unified, _)])
            {
                throw site.Error(DiagnosticCodes.GenericDeclaration, $"'{written}' specializes no generic '{written}': its result and parameters are not '{written}' with concrete types in place of the type parameters of exactly one of its declarations.");
            }

            var owner = $"helper '{written}'";
            var none = new Dictionary<string, ClosedTypeReference>(StringComparer.Ordinal);
            var substitutions = template.Declaration.TypeParameters.ToDictionary(
                parameter => parameter.Name,
                parameter => CloseArgument(parameter, unified[parameter.Name], none, $"specialization of {owner}", owner),
                StringComparer.Ordinal);
            ValidateTypeVector(template.Declaration.TypeParameters, substitutions, owner);
            var key = new FunctionKey(template.Ordinal, Vector(template, substitutions));
            if (!explicitBodies.TryAdd(key, function))
            {
                throw site.Error(DiagnosticCodes.GenericDeclaration, $"'{written}' is already specialized for <{key.TypeVector}> at {Place(explicitBodies[key])}: one function gives a specialization its body.");
            }
        }

        private static string Place(Syntax node) =>
            node.Span.Document is { } document ? $"{document.Path}:{document.PositionOf(node.Span.Start).Line}" : "another declaration";

        private string Vector(TemplateFunction template, IReadOnlyDictionary<string, ClosedTypeReference> substitutions) =>
            Vector(SourceArguments(template.Declaration.TypeParameters, substitutions));

        private static string Vector(IReadOnlyList<ClosedTypeReference> arguments) =>
            string.Join("|", arguments.Select(argument => argument.CanonicalName));

        // The arguments of a specialization as written in the source, which the instances being closed are compared by.
        private List<ClosedTypeReference> SourceArguments(
            IReadOnlyList<TypeParameterSyntax> parameters,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions) =>
            parameters.Select(parameter => SourceType(substitutions[parameter.Name])).ToList();

        // A specialization's body is rewritten under its substitution twice over: its types close by the text one, and the
        // bind answers its calls under the symbol one.
        private FunctionSpecialization SpecializeFunction(
            TemplateFunction template,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            IReadOnlyDictionary<NameSymbol, ResolvedType> symbols)
        {
            var source = SourceArguments(template.Declaration.TypeParameters, substitutions);
            var vector = Vector(source);
            var key = new FunctionKey(template.Ordinal, vector);
            if (functionSpecializations.TryGetValue(key, out var existing))
            {
                return existing;
            }

            if (closingFunctions.GrownFrom(template.Ordinal, source) is { } ancestor)
            {
                throw site.Error(DiagnosticCodes.GenericRecursion, $"Recursive generic specialization expands indefinitely for helper '{template.Declaration.Name}' from <{Vector(ancestor)}> to <{vector}>.");
            }

            var isReceiver = template.Declaration.Parameters.FirstOrDefault() is { IsReceiver: true };
            var name = isReceiver
                ? template.Declaration.Name
                : $"__rs_gen_fn_{template.Ordinal}_{Hex(vector)}";
            var specialization = new FunctionSpecialization(name, OpenParameterNames(template.Declaration.TypeParameters, substitutions));
            functionSpecializations[key] = specialization;
            if (!isReceiver)
            {
                coined.Add(DeclarationSymbol.Specialization(name, template.Declaration.Name));
            }

            closingFunctions.Enter(template.Ordinal, source);
            specialization.Signature = Signature(template.Declaration, name, substitutions);
            // An explicit specialization's body is written for the closed types: nothing in it is substituted, and the bind
            // judged it. The template's body is judged under this instantiation, whose const parameters have values.
            if (explicitBodies.TryGetValue(key, out var body))
            {
                specialization.Function = RewriteFunction(template.Declaration.WithBodyOf(body), specialization.Signature, new Dictionary<string, ClosedTypeReference>(), binding);
            }
            else
            {
                var instance = binding.Under(symbols);
                var bound = (FunctionSyntax)binding.BoundNodeOf(template.Declaration)!;
                Diagnostics.ThrowIfAny([.. ArrayIndexRange.Judge(bound, instance), .. ValuePositions.Judge(bound, instance), .. instance.MemberErrorsIn(bound)]);
                specialization.Function = RewriteFunction(template.Declaration, specialization.Signature, substitutions, instance);

                // The closing builds each linked node of the closed body anew, so each answers this instance alone.
                foreach (var node in LinkedNodes.Of(specialization.Function))
                {
                    binding.Closed(node, instance);
                }
            }

            closingFunctions.Leave();
            return specialization;
        }

        // A type specialization coined as name, which closes its template over its arguments: the bind's type it stands for
        // is recorded here, before any closed type that holds it is coined.
        private void Coin(string name, ClosedTypeReference closes)
        {
            coinedTypes[name] = BoundOf(closes);
            coined.Add(DeclarationSymbol.Specialization(name, closes.Name, closes.TypeArguments.Select(argument => argument.CanonicalName)));
        }

        // A closed type as the source writes it: each specialization as the template and arguments it closes.
        private ClosedTypeReference SourceType(ClosedTypeReference type) => Projected(BoundOf(type));

        private string CloseType(
            Syntax node,
            string source,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            string context,
            bool layout)
        {
            using var _ = site.At(node);
            return CloseType(source, substitutions, context, layout);
        }

        private string CloseType(
            string source,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            string context,
            bool layout) => source == DeclarationSyntax.InferredTypeName
                ? source
                : CloseTypeReference(ClosedTypeReference.Parse(source), substitutions, context, layout).CanonicalName;

        private ClosedTypeReference CloseTypeReference(
            ClosedTypeReference source,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            string context,
            bool layout)
        {
            var type = source.Substitute(substitutions);
            if (type.TypeArguments.Count == 0)
            {
                if (IsConstantArgument(type))
                {
                    throw site.Error(DiagnosticCodes.GenericTypeUse, $"Constant '{source}' in {context} is a value and cannot be used as a type.");
                }

                if (aggregateTemplates.ContainsKey(type.Name) || unionTemplates.ContainsKey(type.Name))
                {
                    throw site.Error(DiagnosticCodes.GenericTypeUse, $"Illegal open use of generic fixed-layout type '{type.Name}' in {context}; supply its complete type argument list.");
                }

                if (!Declares(type.Name)
                    && (substitutions.Count != 0 || context.StartsWith("explicit type argument", StringComparison.Ordinal)))
                {
                    if (type.Name.Length == 1 && char.IsUpper(type.Name[0]))
                    {
                        throw site.Error(DiagnosticCodes.GenericTypeUse, $"Unknown type parameter '{type.Name}' in {context}.");
                    }

                    throw site.Error(DiagnosticCodes.GenericTypeUse, $"Specialized concrete form '{type.Name}' in {context} is otherwise unrepresentable.");
                }

                return type;
            }

            // A generic type's arguments close as written, under the substitutions, so that each name
            // is substituted once: an argument may name the program's type that shares the name of a
            // parameter of the template, such as Row<N, 2> in a template with a constant parameter N.
            var (written, scope) = source.TypeArguments.Count != 0
                ? (source, substitutions)
                : (type, new Dictionary<string, ClosedTypeReference>(StringComparer.Ordinal));
            if (type.Name == "ptr")
            {
                if (written.TypeArguments.Count != 1)
                {
                    throw site.Error(DiagnosticCodes.GenericTypeUse, $"Type 'ptr' in {context} requires exactly one type argument.");
                }

                return ClosedTypeReference.Named("ptr", [CloseTypeReference(written.TypeArguments[0], scope, context, false)]);
            }

            if (unionTemplates.TryGetValue(type.Name, out var unionTemplate))
            {
                if (written.TypeArguments.Count != unionTemplate.Declaration.TypeParameters.Count)
                {
                    throw site.Error(DiagnosticCodes.GenericTypeUse, $"Generic union '{type.Name}' in {context} expects {unionTemplate.Declaration.TypeParameters.Count} type argument(s), but received {written.TypeArguments.Count}.");
                }

                var unionArguments = CloseArguments(unionTemplate.Declaration.TypeParameters, written.TypeArguments, scope, context, $"generic union '{spellings.TypeName(type.Name)}'");
                var unionVector = unionTemplate.Declaration.TypeParameters.Zip(unionArguments)
                    .ToDictionary(pair => pair.First.Name, pair => pair.Second, StringComparer.Ordinal);
                ValidateTypeVector(unionTemplate.Declaration.TypeParameters, unionVector, $"generic union '{spellings.TypeName(type.Name)}'");
                return ClosedTypeReference.Named(SpecializeUnion(unionTemplate, unionVector, context, layout).Name);
            }

            if (!aggregateTemplates.TryGetValue(type.Name, out var template))
            {
                if (concreteAggregates.ContainsKey(type.Name) || concreteUnions.ContainsKey(type.Name) || interfaces.ContainsKey(type.Name))
                {
                    throw site.Error(DiagnosticCodes.GenericTypeUse, $"Type '{type.Name}' in {context} is not generic and cannot receive type arguments.");
                }

                throw site.Error(DiagnosticCodes.GenericTypeUse, $"Generic aggregate type '{type.Name}' in {context} is unknown.");
            }

            if (written.TypeArguments.Count != template.Declaration.TypeParameters.Count)
            {
                throw site.Error(DiagnosticCodes.GenericTypeUse, $"Generic aggregate '{type.Name}' in {context} expects {template.Declaration.TypeParameters.Count} type argument(s), but received {written.TypeArguments.Count}.");
            }

            var arguments = CloseArguments(template.Declaration.TypeParameters, written.TypeArguments, scope, context, $"generic aggregate '{spellings.TypeName(type.Name)}'");
            var vector = template.Declaration.TypeParameters.Zip(arguments)
                .ToDictionary(pair => pair.First.Name, pair => pair.Second, StringComparer.Ordinal);
            ValidateTypeVector(template.Declaration.TypeParameters, vector, $"generic aggregate '{spellings.TypeName(type.Name)}'");
            return ClosedTypeReference.Named(SpecializeAggregate(template, vector, context, layout).Name);
        }

        private List<ClosedTypeReference> CloseArguments(
            IReadOnlyList<TypeParameterSyntax> parameters,
            IReadOnlyList<ClosedTypeReference> arguments,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            string context,
            string owner) =>
            parameters.Zip(arguments)
                .Select(pair => CloseArgument(pair.First, pair.Second, substitutions, context, owner))
                .ToList();

        // A constant parameter closes to the canonical decimal spelling of its value, so equal values written differently
        // (4, 0x04) share one specialization; type lowering wrote each constant the bind values as its value. The bind
        // judged each value against its parameter (BoundTypes.Breaks): what reaches here is a value it took, a type, or a
        // name it gave no value.
        private ClosedTypeReference CloseArgument(
            TypeParameterSyntax parameter,
            ClosedTypeReference argument,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            string context,
            string owner)
        {
            var substituted = argument.Substitute(substitutions);
            var isConstant = TryConstantValue(substituted, out var value);
            if (parameter.IsConst)
            {
                if (!isConstant)
                {
                    throw site.Error(DiagnosticCodes.GenericTypeArgument, $"Argument '{substituted}' for constant parameter '{parameter.Name}' in {owner} must be an integer literal or a named integer constant; a type cannot fill a constant parameter.");
                }

                if (!BoundTypes.TakesConstant(value))
                {
                    throw new InternalCompilerError($"Constant argument '{argument}' for '{parameter.Name}' in {owner} is {value}, which the bind refuses (BoundTypes.Breaks).");
                }

                return ClosedTypeReference.Named(value.ToString(CultureInfo.InvariantCulture));
            }

            if (isConstant && !Declares(substituted.Name))
            {
                throw new InternalCompilerError($"Constant argument '{substituted}' fills type parameter '{parameter.Name}' in {owner}, which the bind refuses (BoundTypes.Breaks).");
            }

            return CloseTypeReference(argument, substitutions, context, true);
        }

        private static bool TryConstantValue(ClosedTypeReference argument, out int value)
        {
            value = 0;
            return IsConstantArgument(argument) && IntegerLiteral.TryParse(argument.Name, out value);
        }

        private static bool IsConstantArgument(ClosedTypeReference argument) =>
            argument.TypeArguments.Count == 0 && char.IsDigit(argument.Name[0]);

        private UnionSpecialization SpecializeUnion(
            TemplateUnion template,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            string context,
            bool layout)
        {
            var vector = string.Join("|", template.Declaration.TypeParameters.Select(parameter => substitutions[parameter.Name].CanonicalName));
            var key = new UnionKey(template.Ordinal, vector);
            var source = SourceArguments(template.Declaration.TypeParameters, substitutions);
            if (unionSpecializations.TryGetValue(key, out var existing))
            {
                if (layout && closingUnions.Closing(template.Ordinal, source))
                {
                    throw site.Error(DiagnosticCodes.GenericRecursion, $"Unsupported recursive or infinite union construction '{template.Declaration.Name}<{string.Join(",", substitutions.Values)}>' in {context}.");
                }

                return existing;
            }

            // A union being specialized that holds its own generic over larger arguments expands without end, as an aggregate does.
            if (closingUnions.GrownFrom(template.Ordinal, source) is not null)
            {
                throw site.Error(DiagnosticCodes.GenericRecursion, $"Unsupported recursive or infinite union construction '{template.Declaration.Name}<{string.Join(",", source.Select(argument => argument.CanonicalName))}>' in {context}.");
            }

            var name = $"__rs_gen_union_{template.Ordinal}_{Hex(vector)}";
            declaredTypes.Add(name);

            var specialization = new UnionSpecialization(name, OpenParameterNames(template.Declaration.TypeParameters, substitutions));
            unionSpecializations[key] = specialization;
            Coin(name, ClosedTypeReference.Named(
                template.Declaration.Name,
                template.Declaration.TypeParameters.Select(parameter => substitutions[parameter.Name])));
            closingUnions.Enter(template.Ordinal, source);
            specialization.Declaration = new UnionSyntax(
                name,
                template.Declaration.CaseTypes.Select(caseType =>
                    CloseType(template.Declaration, caseType, substitutions, $"case of union '{template.Declaration.Name}'", true)).ToList(),
                conformances: template.Declaration.Conformances.ToList()).From(template.Declaration);
            closingUnions.Leave();
            return specialization;
        }

        private AggregateSpecialization SpecializeAggregate(
            TemplateAggregate template,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions,
            string context,
            bool layout)
        {
            var vector = string.Join("|", template.Declaration.TypeParameters.Select(parameter => substitutions[parameter.Name].CanonicalName));
            var key = new AggregateKey(template.Ordinal, vector);
            var source = SourceArguments(template.Declaration.TypeParameters, substitutions);
            if (aggregateSpecializations.TryGetValue(key, out var existing))
            {
                if (layout && closingAggregates.Closing(template.Ordinal, source))
                {
                    throw site.Error(DiagnosticCodes.GenericRecursion, $"Unsupported recursive or infinite aggregate construction '{template.Declaration.Name}<{string.Join(",", substitutions.Values)}>' in {context}.");
                }

                return existing;
            }

            // A type being specialized that holds its own generic over larger arguments (Grow<T> holding Grow<Pair<T>>)
            // expands without end, as a helper that calls itself over larger ones does (SpecializeFunction).
            if (closingAggregates.GrownFrom(template.Ordinal, source) is not null)
            {
                throw site.Error(DiagnosticCodes.GenericRecursion, $"Unsupported recursive or infinite aggregate construction '{template.Declaration.Name}<{string.Join(",", source.Select(argument => argument.CanonicalName))}>' in {context}.");
            }

            var name = $"__rs_gen_{template.Declaration.DeclarationKind.ToString().ToLowerInvariant()}_{template.Ordinal}_{Hex(vector)}";
            declaredTypes.Add(name);

            var specialization = new AggregateSpecialization(name, OpenParameterNames(template.Declaration.TypeParameters, substitutions));
            aggregateSpecializations[key] = specialization;
            Coin(name, ClosedTypeReference.Named(
                template.Declaration.Name,
                template.Declaration.TypeParameters.Select(parameter => substitutions[parameter.Name])));
            closingAggregates.Enter(template.Ordinal, source);
            var fields = template.Declaration.Fields.Select(field => field.With(
                CloseType(field, field.Type, substitutions, $"field '{spellings.TypeName(template.Declaration.Name)}.{field.Name}'", true),
                field.ArrayLength.Map(length => RewriteExpression(length, binding, substitutions)))).ToList();
            specialization.Declaration = new StructSyntax(
                name,
                fields,
                template.Declaration.Conformances.ToList(),
                template.Declaration.DeclarationKind).From(template.Declaration);
            closingAggregates.Leave();

            foreach (var method in program.Functions.Select((declaration, ordinal) => new TemplateFunction(declaration, ordinal))
                         .Where(item => item.Declaration.TypeParameters.Count != 0
                                        && item.Declaration.Parameters.FirstOrDefault() is { IsReceiver: true } receiver
                                        && ClosedTypeReference.Parse(receiver.Type).Name == template.Declaration.Name
                                        && item.Declaration.TypeParameters.All(parameter => parameter.IsInherited)))
            {
                _ = SpecializeFunction(method, substitutions, Symbols(method, substitutions));
            }

            return specialization;
        }

        // The symbol substitution of a method a closed type specializes with no call (SpecializeAggregate): each of its type's
        // type parameters, as the bind declares them, for its closed argument as the bind's type. A copy of an interface's
        // body, whose bound node has no type parameters, is answered in the interface's terms.
        private IReadOnlyDictionary<NameSymbol, ResolvedType> Symbols(TemplateFunction method, IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            var parameters = binding.TypeParametersOf(binding.BoundNodeOf(method.Declaration)!);
            return parameters.Count == method.Declaration.TypeParameters.Count
                ? parameters.Zip(method.Declaration.TypeParameters).ToDictionary(pair => pair.First, pair => BoundOf(substitutions[pair.Second.Name]))
                : new Dictionary<NameSymbol, ResolvedType>();
        }

        private void ValidateTypeVector(
            IReadOnlyList<TypeParameterSyntax> parameters,
            IReadOnlyDictionary<string, ClosedTypeReference> vector,
            string owner)
        {
            if (TypeVectorRejection(parameters, vector, owner) is { } rejection)
            {
                throw site.Error(DiagnosticCodes.GenericTypeArgument, rejection);
            }
        }

        // Why a type vector breaks its parameters' rules, or null when it keeps them.
        private string? TypeVectorRejection(
            IReadOnlyList<TypeParameterSyntax> parameters,
            IReadOnlyDictionary<string, ClosedTypeReference> vector,
            string owner)
        {
            foreach (var parameter in parameters.Where(parameter => !parameter.IsConst))
            {
                var argument = vector[parameter.Name];
                var written = spellings.SpellType(SourceType(argument));
                if (Unmet(argument.CanonicalName, parameter.Constraints) is not { } missing)
                {
                    return CallMessages.NotConcrete(written, parameter.Name, owner);
                }

                if (missing.Count != 0)
                {
                    return CallMessages.UnmetConstraints(written, parameter.Name, owner, missing.Select(spellings.TypeName));
                }
            }

            return null;
        }

        // The constraints a type argument, by its canonical name, does not meet (Conformance.Unmet); null when it is no
        // concrete closed struct or union.
        private IReadOnlyList<string>? Unmet(string canonicalType, IEnumerable<string> constraints)
        {
            var declaration = concreteAggregates.GetValueOrDefault(canonicalType)
                              ?? aggregateSpecializations.Values.FirstOrDefault(item => item.Name == canonicalType)?.Declaration;
            IEnumerable<string>? conformances = declaration?.Conformances;
            conformances ??= concreteUnions.GetValueOrDefault(canonicalType)?.Conformances;
            conformances ??= unionSpecializations.Values.FirstOrDefault(item => item.Name == canonicalType)?.Declaration?.Conformances;
            return Conformance.Unmet(
                conformances,
                constraints,
                contract => interfaces.TryGetValue(contract, out var declared) ? declared.ComposedInterfaces : [],
                StringComparer.Ordinal);
        }

        private void AssertErased(ProgramSyntax lowered)
        {
            if (lowered.Structs.Any(structure => structure.TypeParameters.Count != 0)
                || lowered.Unions.Any(union => union.TypeParameters.Count != 0)
                || lowered.Functions.Any(function => function.TypeParameters.Count != 0))
            {
                throw new InternalCompilerError("Generic specialization erasure left template declarations or type parameters.");
            }

            var noParameters = new HashSet<string>(StringComparer.Ordinal);
            var genericTypes = AllTypes(lowered)
                .Select(type => (Type: type, Parameters: (IReadOnlySet<string>)noParameters))
                .Concat(SpecializedTypes())
                .Where(item => item.Type != DeclarationSyntax.InferredTypeName)
                .Where(item => HasResidualGenericType(ClosedTypeReference.Parse(item.Type), item.Parameters))
                .ToList();
            if (genericTypes.Count != 0)
            {
                throw new InternalCompilerError("Generic specialization erasure left generic type references, names, metadata, or ABI surface.");
            }
        }

        // Each type of a specialization, paired with the parameters of its template that it may not
        // name. A parameter's name is local to its template: elsewhere it names the program's type.
        private IEnumerable<(string Type, IReadOnlySet<string> Parameters)> SpecializedTypes() =>
            aggregateSpecializations.Values.SelectMany(item => item.Declaration!.Fields
                    .Select(field => (field.Type, item.OpenParameterNames)))
                .Concat(unionSpecializations.Values.SelectMany(item => item.Declaration!.CaseTypes
                    .Select(caseType => (caseType, item.OpenParameterNames))))
                .Concat(functionSpecializations.Values.SelectMany(item => FunctionTypes(item.Function!)
                    .Select(type => (type, item.OpenParameterNames))));

        // Inside its template a parameter's name always means the parameter, so a specialization names
        // none of them once substituted, except one that a type argument names too: that is the
        // program's type, and a parameter left unsubstituted there would stand for that same type.
        private static IReadOnlySet<string> OpenParameterNames(
            IEnumerable<TypeParameterSyntax> parameters,
            IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
        {
            var arguments = substitutions.Values.SelectMany(Flatten).Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
            return parameters.Select(parameter => parameter.Name)
                .Where(name => !arguments.Contains(name))
                .ToHashSet(StringComparer.Ordinal);
        }

        private static bool HasResidualGenericType(ClosedTypeReference type, IReadOnlySet<string> parameters)
        {
            if (type.Name == "ptr")
            {
                return type.TypeArguments.Any(argument => HasResidualGenericType(argument, parameters));
            }

            return parameters.Contains(type.Name) || type.TypeArguments.Count != 0;
        }

        private static string Hex(string value) => Convert.ToHexString(Encoding.UTF8.GetBytes(value)).ToLowerInvariant();
    }

    private sealed record TemplateAggregate(StructSyntax Declaration, int Ordinal);
    private sealed record TemplateUnion(UnionSyntax Declaration, int Ordinal);
    private sealed record TemplateFunction(FunctionSyntax Declaration, int Ordinal);
    private readonly record struct AggregateKey(int Ordinal, string TypeVector);
    private readonly record struct UnionKey(int Ordinal, string TypeVector);
    private readonly record struct FunctionKey(int Ordinal, string TypeVector);

    // OpenParameterNames are the parameters of the template that no type of the specialization may
    // name (Engine.OpenParameterNames).
    private sealed class AggregateSpecialization(string name, IReadOnlySet<string> openParameterNames)
    {
        public string Name { get; } = name;
        public IReadOnlySet<string> OpenParameterNames { get; } = openParameterNames;
        public StructSyntax? Declaration { get; set; }
    }

    private sealed class UnionSpecialization(string name, IReadOnlySet<string> openParameterNames)
    {
        public string Name { get; } = name;
        public IReadOnlySet<string> OpenParameterNames { get; } = openParameterNames;
        public UnionSyntax? Declaration { get; set; }
    }

    private sealed class FunctionSpecialization(string name, IReadOnlySet<string> openParameterNames)
    {
        public string Name { get; } = name;
        public IReadOnlySet<string> OpenParameterNames { get; } = openParameterNames;
        public FunctionSyntax? Signature { get; set; }
        public FunctionSyntax? Function { get; set; }
    }
}
