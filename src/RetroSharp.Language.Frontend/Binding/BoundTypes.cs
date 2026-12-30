using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The types of the names of a program as written, read through the symbols the bind gave them, for the pipeline's one
/// type rule (<see cref="ExpressionTypes"/>): a name has the type its symbol's declaration gives it, wherever it is
/// written, with the program's type aliases resolved (#2711), and a member of a value is a field of the declaration of
/// its type's symbol. Each type is a <see cref="ResolvedType"/>, a symbol and its arguments, built once from a type as
/// written in the terms of the code it is written in (<see cref="Written"/>) and read by its structure since (#2955):
/// a member of a value of a generic type has its declared type with the value's arguments in place of its declaration's
/// parameters, as clang substitutes a template's. Under a substitution (<see cref="Under"/>) each type parameter it
/// maps stands for its type wherever the code names it, and each interface-typed parameter it maps holds a value of its
/// type. A case needs no scope of its own, since each designation is a symbol of its own. Not safe for concurrent use:
/// <see cref="NameBinding.TypeOf(ExpressionSyntax)"/> serializes it.
/// </summary>
internal sealed partial class BoundTypes : NameTypes
{
    private readonly BoundTypes? root;
    private readonly bool preLayout;
    private readonly IReadOnlyDictionary<NameSymbol, ResolvedType> substitution;
    private readonly NameBinding binding;
    private readonly ExpressionTypes types;
    private readonly Func<string, string> resolve;
    private readonly Dictionary<NameSymbol, Declared> declared = [];
    private readonly Dictionary<NameSymbol, NameSymbol?> resolved;
    private readonly ProgramSyntax program;
    private readonly Dictionary<Syntax, NameSymbol?> members = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Syntax, int?> enumValues;
    private IReadOnlyList<KeyValuePair<Syntax, NameSymbol>>? allMembers;
    private IReadOnlyDictionary<string, string>? writtenNames;
    private ILookup<TypeIdentity, (string Name, FunctionSyntax Function)>? receiverFunctions;

    public BoundTypes(ProgramSyntax program, NameBinding binding)
    {
        this.program = program;
        this.binding = binding;
        substitution = new Dictionary<NameSymbol, ResolvedType>();
        resolved = [];
        enumValues = new(ReferenceEqualityComparer.Instance);
        resolve = TypeAliasResolver.Resolution(program, binding, WideStorageOf);
        types = new ExpressionTypes(program, resolve, EnumMemberTypeOf);
    }

    // The types under a substitution: what does not depend on it, the aliases, the enums' values, the program's tables
    // and the rule itself, is the bind's own, shared.
    private BoundTypes(BoundTypes root, NameBinding binding, IReadOnlyDictionary<NameSymbol, ResolvedType> substitution)
    {
        this.root = root;
        this.binding = binding;
        this.substitution = substitution;
        program = root.program;
        resolve = root.resolve;
        types = root.types;
        resolved = root.resolved;
        enumValues = root.enumValues;
    }

    // Pre-layout view of the same bind, with its own declared/enumValues/measuring caches, untyped enum members, and no
    // layout leaves (sizeof, offsetof, countof, const-array elements), used only to choose each enum's storage (#4063).
    private BoundTypes(BoundTypes owner)
    {
        preLayout = true;
        program = owner.program;
        binding = owner.binding;
        substitution = owner.substitution;
        resolved = owner.resolved;
        enumValues = new(ReferenceEqualityComparer.Instance);
        resolve = TypeAliasResolver.Resolution(program, binding, wideEnum: null);
        types = new ExpressionTypes(program, resolve, ExpressionTypes.ByteEnums(program.Enums));
    }

    /// <summary>The types of the program under a substitution (<see cref="NameBinding.Under"/>), always relative to the bind's own.</summary>
    public BoundTypes Under(NameBinding under, IReadOnlyDictionary<NameSymbol, ResolvedType> substitution) => new(Root, under, substitution);

    private BoundTypes Root => root ?? this;

    // The name each function composition renamed was written with, from the binder's entries, which the program's
    // declarations hold only once aggregates are lowered.
    private IReadOnlyDictionary<string, string> WrittenNames => Root.writtenNames ??= StaticMethodSpellings.WrittenNames(binding.Entries.Symbols);

    // The member a node reaches through a value, looked up once (NameBinding.MemberOf): the walk binds every other name.
    public NameSymbol? MemberOf(Syntax node)
    {
        if (!members.TryGetValue(node, out var member))
        {
            members[node] = null;
            members[node] = member = binding.DirectSymbolOf(node) is null ? LookUp(node) : null;
        }

        return member;
    }

    // Every node of the program that reaches a member through a value.
    public IReadOnlyList<KeyValuePair<Syntax, NameSymbol>> Members()
    {
        if (allMembers is null)
        {
            var nodes = new List<Syntax>();
            new Nodes(nodes).Visit(program);
            allMembers = nodes.Select(node => (Node: node, Member: MemberOf(node)))
                .Where(found => found.Member is not null)
                .Select(found => KeyValuePair.Create(found.Node, found.Member!))
                .ToList();
        }

        return allMembers;
    }

    // A member access names the field of its target's type; a call the one symbol of the declarations every target chose.
    private NameSymbol? LookUp(Syntax node) =>
        node is MemberAccessSyntax access
            ? TypeOf(access.Target) is { } type ? FieldOf(type.Symbol, access.Member) : null
            : OneSymbol(ChoiceOf(node));

    // The name a call names its method by, and whether it is written through a value (x.M(), x[i].M()), which names a
    // receiver function by its member name; a direct call names it by its declaration's name.
    internal static (string Name, bool ReceiverSyntax)? Called(Syntax call) => call switch
    {
        QualifiedCallSyntax qualified => (qualified.Method, true),
        FunctionCall function => (function.Name, function.HasExplicitReceiver),
        _ => null,
    };

    // The members a member access on the target names (NameBinding.MembersOf): a type's or an enum's static ones when
    // it names that type, else those a value of its type reaches, in lookup order, each name once.
    public IReadOnlyList<VisibleName> MembersOf(ExpressionSyntax target)
    {
        var named = binding.SymbolOf(target) is TypeSymbol { Named: { } type } ? type : binding.SymbolOf(target);
        IEnumerable<(string Name, NameSymbol? Symbol)> members = named switch
        {
            AggregateSymbol owner => owner.Statics.Select(member => (member.Key, (NameSymbol?)member.Value))
                .Concat(owner.StaticMethods.SelectMany(member => member.Value.Symbols.Select(symbol => (member.Key, (NameSymbol?)symbol)))),
            TypeSymbol enumeration => Declarations(enumeration).OfType<EnumSyntax>().SelectMany(declaration => declaration.Members)
                .Select(member => (member.Name, binding.SymbolOf(member))),
            _ => TypeOf(target) is { } valueType
                ? Tiers(TypeIdentity.Of(valueType)).SelectMany(tier => tier).Select(member => (member.Name, binding.SymbolOf(member.Node)))
                : [],
        };
        return members.Where(member => member.Symbol is not null).DistinctBy(member => member.Name)
            .Select(member => new VisibleName(member.Name, member.Symbol!)).ToList();
    }

    // The field of that name the declaration of a struct type declares.
    private NameSymbol? FieldOf(NameSymbol? type, string name) =>
        One(Fields(type).Where(member => member.Name == name).Select(member => member.Node));

    // The members a call through a value of the type names by that name, among the declarations counts keeps ([target]
    // variants of one function are one symbol): those of the first tier that names it (FirstTier), each symbol once.
    public IReadOnlyList<NameSymbol> MethodsNamed(NameSymbol type, string name, Func<Syntax, bool> counts) =>
        FirstTier(MemberTiers(TypeIdentity.Of(type), (name, true)), counts).Select(binding.SymbolOf).OfType<NameSymbol>().Distinct().ToList();

    // Whether a call names a member: through a value, by its member name; directly, a receiver function by its
    // declaration's name, which composition resolved the call to, and any other member by the name the call's callee was
    // written with (an interface method that a renamed function's call reaches through a constrained value).
    private bool Names((string Name, Syntax Node) member, (string Name, bool ReceiverSyntax) called) =>
        called.ReceiverSyntax ? member.Name == called.Name
        : member.Node is FunctionSyntax function && function.Parameters.FirstOrDefault() is { IsReceiver: true } ? function.Name == called.Name
        : member.Name == (WrittenNames.GetValueOrDefault(called.Name) ?? called.Name);

    // The members a value of the type reaches, in the tiers lookup reads them, each by its member name: the fields its
    // struct declarations declare; its type's instance methods; the receiver functions of the type, found by its
    // identity, so a type without a symbol, such as a built-in type, has those too (Conformance.ReceiverFunctions, which
    // the binder's aggregate members read too), with the receiver functions over a type parameter of their own whose
    // constraints it meets, as C# puts generic and other extension methods in one set; the methods of the interface a
    // value of an interface type has, of the interfaces a union conforms to or of those a type parameter is constrained
    // by, with those they compose, one per name, and after them, for a type parameter's value, those receiver functions
    // over a type parameter, as C# finds a constraint's member before an extension method.
    private IEnumerable<IEnumerable<(string Name, Syntax Node)>> Tiers(TypeIdentity type)
    {
        var declarations = Declarations(type.Symbol).ToList();
        // A value of an interface type is one of an implicit type parameter constrained by it (Open, ConformancesOf).
        var parameter = type.Symbol is TypeSymbol { Parameter: not null } || IsInterface(type.Symbol);
        yield return Fields(type.Symbol);
        yield return declarations.OfType<AggregateSyntax>().SelectMany(source => source.InstanceMethods).Select(method => (method.Name, (Syntax)method));
        // A receiver function's this type is read in its own terms, whatever the substitution: one table for the program.
        Root.receiverFunctions ??= Conformance.ReceiverFunctions(
            program.Functions.Except(ReceiverTemplates.Select(template => template.Function)),
            written => TypeIdentity.Of(Written(written)),
            WrittenNames);
        var receiverFunctions = Root.receiverFunctions[type].Select(written => (written.Name, (Syntax)written.Function));
        yield return parameter ? receiverFunctions : receiverFunctions.Concat(ReceiverTemplatesOf(type));
        // Members of one name that several of those interfaces declare are one member, which its declaration stands for.
        yield return Conformance.Members(Conformance.Interfaces(Interfaces(type.Symbol), Composed))
            .Select(member => (member.Name, (Syntax)member.Declaration));
        if (parameter)
        {
            yield return ReceiverTemplatesOf(type);
        }

        // A struct takes the bodies of the interfaces it conforms to, through those they compose (Conformance),
        // for the members it does not write, which the tiers before find first: the tier gives the declaration of each.
        yield return Conformance.Bodies(
                Conformance.Interfaces(declarations.Any(declaration => declaration is StructSyntax or AggregateSyntax) ? Conformances(type.Symbol)! : [], Composed),
                _ => false)
            .Select(body => (body.Name, (Syntax)body.Member.Declaration));
    }

    // The fields the struct declarations of a type declare: the lookup's first tier.
    private static IEnumerable<(string Name, Syntax Node)> Fields(NameSymbol? type) =>
        Declarations(type).SelectMany(declaration => declaration switch
        {
            StructSyntax structure => structure.Fields,
            AggregateSyntax source => source.Fields,
            _ => [],
        }).Select(field => (field.Name, (Syntax)field));

    // The interfaces a type as written names, through aliases.
    private IEnumerable<InterfaceSyntax> Named(TypeSyntax written) => Declarations(SymbolOf(written)).OfType<InterfaceSyntax>();

    // The constraints of a type parameter, or the interface a type is and those a union conforms to, as written.
    private IEnumerable<InterfaceSyntax> Interfaces(NameSymbol? type) =>
        type is TypeSymbol { Parameter: { } parameter }
            ? parameter.WrittenConstraints.SelectMany(Named)
            : Declarations(type).OfType<InterfaceSyntax>().Concat(Declarations(type).Any(declaration => declaration is UnionSyntax) ? Conformances(type)! : []);

    // The interfaces a type's struct or union declarations name as written; null where it has none of those.
    private IEnumerable<InterfaceSyntax>? Conformances(NameSymbol? type)
    {
        var written = Declarations(type).Select(declaration => declaration switch
        {
            StructSyntax structure => structure.WrittenConformances,
            AggregateSyntax source => source.WrittenConformances,
            UnionSyntax union => union.WrittenConformances,
            _ => null,
        }).OfType<IReadOnlyList<TypeSyntax>>().ToList();
        return written.Count == 0 ? null : written.SelectMany(each => each).SelectMany(Named).ToList();
    }

    // The declarations of a type. A type parameter's symbol is declared by its generic, which declares nothing of the
    // parameter's values: those reach its constraints' members (Interfaces).
    private static IEnumerable<Syntax> Declarations(NameSymbol? type) =>
        type is TypeSymbol { Parameter: not null } ? [] : type?.Declarations.Select(declaration => declaration.Node) ?? [];

    // The one symbol the declarations share: [target] variants of one function are one; two symbols are no one member.
    private NameSymbol? One(IEnumerable<Syntax> declarations) =>
        declarations.Select(binding.SymbolOf).OfType<NameSymbol>().Distinct().ToList() is [var one] ? one : null;

    // The nodes of a program, each once, in the order the walk meets them.
    private sealed class Nodes(List<Syntax> found) : SyntaxWalker
    {
        protected override void Enter(ISyntax syntax)
        {
            if (syntax is Syntax node)
            {
                found.Add(node);
            }
        }
    }

    public ResolvedType? TypeOf(ExpressionSyntax expression) =>
        types.Of(expression, this) is { Type: not null } result ? ResolvedOf(result) : null;

    // A type written in the code being typed, in its terms: as written, under the substitution.
    public ResolvedType TypeOf(TypeSyntax type) => Written(type).Substitute(substitution);

    public override ResolvedType? Bound(TypeSyntax? written) => written is null ? null : TypeOf(written);

    public ResolvedType? TypeOfName(Syntax name) => TypeOf(name) is { Type: not null } result ? ResolvedOf(result) : null;

    // The type of a field through a value of the target type, as Member reads it.
    public ResolvedType? TypeOfField(ResolvedType target, string name) =>
        FieldOf(target.Symbol, name) is { } field && Through((StructFieldSyntax)field.Declarations[0].Node, target) is { Value: { Type: not null } value }
            ? ResolvedOf(value)
            : null;

    // The type of a member access's target when it declares no field of the member's name: a struct's,
    // generic or not, since a field's name does not depend on the type arguments, or a scalar's or an enum's, which have
    // none. Null when it declares one or the rule cannot tell: no type, or a type parameter, a union, an interface, a
    // type the language does not declare.
    public FieldlessType? TypeLackingField(MemberAccessSyntax access)
    {
        if (types.Of(access.Target, this) is not { Type: { } name, Bound: var type })
        {
            return null;
        }

        if (type?.Symbol is not { } symbol)
        {
            return LetTypeInference.IsScalarType(name) ? new FieldlessType(type, name, [], [], HasFields: false) : null;
        }

        // A type parameter's fields are its argument's, which each instantiation judges (NameBinding.MemberErrorsIn).
        if (symbol is TypeSymbol { Parameter: not null })
        {
            return null;
        }

        var nodes = symbol.Declarations.Select(declaration => declaration.Node).ToList();
        if (nodes.Count > 0 && nodes.All(node => node is EnumSyntax))
        {
            return new FieldlessType(type, name, nodes, nodes.Cast<EnumSyntax>().Select(enumeration => enumeration.Name).ToList(), HasFields: false);
        }

        return nodes.Count > 0 && nodes.All(node => node is StructSyntax or AggregateSyntax)
               && Fields(symbol).All(field => field.Name != access.Member)
            ? new FieldlessType(type, name, nodes, nodes.Select(node => node is AggregateSyntax source ? source.Name : ((StructSyntax)node).Name).ToList(), HasFields: true)
            : null;
    }

    // A call to a function that returns its own type parameters is typed by its type arguments (GenericResult); any
    // other name by its symbol.
    public override ExpressionTypes.TypeResult? TypeOf(Syntax name) =>
        (name is FunctionCall or QualifiedCallSyntax ? GenericResult(name) : null) ?? Of(name)?.Value;

    public override ExpressionTypes.TypeResult? StorageTypeOf(Syntax name) => Of(name)?.Storage;

    // A named constant: a const type parameter's value under a substitution, or a constant the bind names by a
    // declaration, a type's constant written through its type included. A member of a value is never one.
    public override ConstantValue? ConstantOf(Syntax name) =>
        binding.SymbolOf(name) is { } symbol ? ParameterValue(name) ?? Of(symbol).Constant : null;

    // Whether the bind names a constant declaration or enum member, even when its value could not be computed.
    public override bool IsConstant(Syntax name) =>
        binding.SymbolOf(name) is EnumMemberSymbol or { Declarations: [{ Node: ConstDeclarationSyntax }, ..] };

    // An enum member the bind names has its value by the language's numbering of its enum's members
    // (ValueOf), of the type that stores its enum (EnumStorageOf), or untyped while choosing enum storage.
    public override ConstantValue? EnumMemberOf(MemberAccessSyntax member) =>
        binding.SymbolOf(member) is EnumMemberSymbol symbol && ValueOf(symbol) is { } value
            ? preLayout ? ConstantValue.Untyped(value) : new ConstantValue(value, EnumStorageOf(symbol.Enum).Type ?? "u8")
            : null;

    // The leaves the bind reads from declarations (BoundTypes.Constants); none while choosing enum storage.
    public override ConstantValue? ElementOf(IndexExpressionSyntax element, int index) => preLayout ? null : ElementAt(element, index);

    public override int? SizeOf(SizeOfSyntax size) => preLayout ? null : BytesOf(size.WrittenType);

    public override IReadOnlyDictionary<string, int>? FieldOffsetsOf(OffsetOfSyntax offset) => preLayout ? null : OffsetsOf(offset.WrittenType);

    public override int? CountOf(CountOfSyntax countOf) => preLayout ? null : LengthOf(countOf.Base);

    public int? ValueOf(EnumMemberSymbol member) => ValueOf(member.Enum, member.Enum.Members.IndexOf((EnumMemberSyntax)member.Declarations[0].Node));

    // A member's value by the language's numbering, once, when first read: the one its author wrote, or the one after the
    // member before it (ConstantFolder.UnwrittenEnumValue). Each member is valued alone, so one that reads another member
    // of its enum through other declarations has a value; one met again while it is being valued, as in
    // 'enum E { A = B, B = A }', has none, and so has the member that reads it.
    private int? ValueOf(EnumSyntax enumeration, int position)
    {
        var member = enumeration.Members[position];
        if (!Root.enumValues.TryGetValue(member, out var value))
        {
            value = Measured(member, (int?)null, () => member.Value.HasValue
                ? ConstantEvaluator.ValueOf(member.Value.Value, Root)?.Integer
                : ConstantFolder.UnwrittenEnumValue(position, position == 0 ? null : ValueOf(enumeration, position - 1)));
            Root.enumValues[member] = value;
        }

        return value;
    }

    // A call names the declarations every target chose for it, functions or interface members, which declare its type
    // with a body or without; none where a target chose none.
    public override IReadOnlyList<IMethodSignature> FunctionsOf(Syntax call) =>
        Agreed(ChoiceOf(call))?.OfType<IMethodSignature>().ToList() ?? [];

    public override NameTypes CreateCase(IEnumerable<SwitchCasePatternSyntax> patterns) => this;

    // A name the bind names, or else a member of a value, which no symbol names.
    private Declared? Of(Syntax name) => binding.SymbolOf(name) is { } symbol ? Of(symbol)
        : name is MemberAccessSyntax member ? Member(member)
        : null;

    // A symbol is typed once; one met again while it is being typed, as in 'const A = B; const B = A;', has no type.
    private Declared Of(NameSymbol symbol)
    {
        if (!declared.TryGetValue(symbol, out var known))
        {
            declared[symbol] = Declared.None;
            declared[symbol] = known = Declare(symbol);
        }

        return known;
    }

    // An interface-typed parameter the substitution maps holds a value of its type.
    private Declared Declare(NameSymbol symbol) => symbol switch
    {
        { Kind: NameSymbolKind.Parameter } when substitution.TryGetValue(symbol, out var given) => Typed(given),
        DesignationSymbol { Type: { } type } designation => Typed(type, designation.Written),
        DesignationSymbol => Declared.None,
        EnumMemberSymbol member => Typed(DeclaredBy(member.Enum)),
        _ when binding.TargetValues.TryGetValue(symbol, out var definition) => Constant(definition),
        _ => OfDeclaration(symbol.Declarations.FirstOrDefault()?.Node),
    };

    private Declared OfDeclaration(Syntax? declaration) => declaration switch
    {
        ParameterSyntax { ArrayLength.HasValue: true } array => Elements(array, array.Type, array.WrittenType),
        ParameterSyntax parameter => Typed(parameter.Type, parameter.WrittenType),
        RangeForSyntax loop => Typed(loop.Type, loop.WrittenType),
        StructFieldSyntax { ArrayLength.HasValue: true } array => Elements(array, array.Type, array.WrittenType),
        StructFieldSyntax field => Typed(field.Type, field.WrittenType),
        DeclarationSyntax { ArrayLength.HasValue: true } array => Elements(array, array.Type, array.WrittenType),
        DeclarationSyntax { Type: DeclarationSyntax.InferredTypeName, Initialization.HasValue: true } let =>
            types.Of(let.Initialization.Value, this) is { Error: null, Type: not null } value ? Typed(ResolvedOf(value)) : Declared.None,
        DeclarationSyntax { Type: not DeclarationSyntax.InferredTypeName } variable => Typed(variable.Type, variable.WrittenType),
        ConstDeclarationSyntax constant => Constant(constant),
        _ => Declared.None,
    };

    // A member of a value is the field of that name that the declaration of the value's type declares: a struct's or a
    // type's, through a value of a generic type with the type its arguments give (Through). A value of a type parameter
    // has no fields: its argument's are known under an instantiation's substitution.
    private Declared Member(MemberAccessSyntax member)
    {
        var target = types.Of(member.Target, this);
        if (target.Error is not null)
        {
            return new Declared(target, null, null);
        }

        var type = ResolvedOf(target);
        // A field the type does not declare has no type, and an array field is no value, so the type rule reads no field by
        // name in their place; an array field is named with the type it is a field of, whose arguments its length reads.
        return FieldOf(type.Symbol, member.Member) is { } field && field.Declarations[0].Node is StructFieldSyntax declaration && Through(declaration, type) is { } found
            ? found with
            {
                Value = found.Value ?? ExpressionTypes.TypeResult.Failure($"array field '{member.Member}' read as a value"),
                Array = declaration.ArrayLength.HasValue ? new NamedArray(declaration, type) : null,
            }
            : new Declared(ExpressionTypes.TypeResult.Failure($"member '{member.Member}' without a known field type"), null, null);
    }

    // A field has, through a value of a struct type, its type as its declaration writes it with the value's type
    // arguments in place of the declaration's own parameters: through a closed type, the type its arguments give; through
    // the declaration's own type, as a method of its type reads its receiver, each parameter is itself. A field written
    // over the parameters has no type through a value that does not give them all.
    private Declared? Through(StructFieldSyntax field, ResolvedType through)
    {
        if (field.WrittenType is not { } written
            || Declarations(through.Symbol).FirstOrDefault(declaration => declaration is StructSyntax or AggregateSyntax) is not { } owner
            || !Mentions(Written(written), OwnParameters(owner).Select(parameter => parameter.Symbol).ToHashSet()))
        {
            return OfDeclaration(field);
        }

        if (OwnArguments(owner, through) is not { } arguments)
        {
            return null;
        }

        var type = ExpressionTypes.TypeResult.Of(Written(written).Substitute(arguments));
        return new Declared(field.ArrayLength.HasValue ? null : type, type, null);
    }

    // The declaration's own type parameters, each standing for the type's argument in its place; null when the type does
    // not give them all.
    private Dictionary<NameSymbol, ResolvedType>? OwnArguments(Syntax declaration, ResolvedType type)
    {
        var parameters = OwnParameters(declaration);
        return parameters.Count == type.Arguments.Count
            ? parameters.Zip(type.Arguments).ToDictionary(pair => pair.First.Symbol, pair => pair.Second)
            : null;
    }

    private static Declared Typed(ResolvedType type)
    {
        var value = ExpressionTypes.TypeResult.Of(type);
        return new Declared(value, value, null);
    }

    // A type a declaration writes, in the terms of the code being typed; one the pipeline gave it with no type as written
    // is by its name alone.
    private Declared Typed(string type, TypeSyntax? written) => Typed(Of(type, written));

    private ResolvedType Of(string type, TypeSyntax? written) => written is null ? new ResolvedType(resolve(type), null) : TypeOf(written);

    // An array's name is no value of its element type, while its elements are: it names its declaration.
    private Declared Elements(Syntax declaration, string type, TypeSyntax? written) =>
        new(null, ExpressionTypes.TypeResult.Of(Of(type, written)), null) { Array = new NamedArray(declaration, null) };

    private Declared Constant(ConstDeclarationSyntax constant)
    {
        var (type, value) = types.Declared(constant, this);
        var stored = type.Type is { } name ? ExpressionTypes.TypeResult.Success(name) with { Bound = type.Bound } : null;
        return new Declared(type, stored, value);
    }

    // The type the rule gives, as the bind resolves it: the one the rule took from a type as written or a declaration,
    // else one by its name alone, such as a built-in type an operation gives.
    private static ResolvedType ResolvedOf(ExpressionTypes.TypeResult result) => result.Bound ?? new ResolvedType(result.Type!, null);

    /// <summary>
    /// The type a struct, union, enum or interface declaration declares, each of its own type parameters itself,
    /// as the code inside it names its receiver.
    /// </summary>
    public ResolvedType DeclaredBy(Syntax declaration)
    {
        var name = declaration switch
        {
            AggregateSyntax source => source.Name,
            StructSyntax structure => structure.Name,
            UnionSyntax union => union.Name,
            EnumSyntax enumeration => enumeration.Name,
            InterfaceSyntax contract => contract.Name,
            _ => throw new InternalCompilerError($"A '{declaration.GetType().Name}' declares no type."),
        };
        return Named(name, SymbolOf(declaration), OwnParameters(declaration).Select(Itself).ToList());
    }

    // The receiver of a method of a type or of a body of an interface, in the terms of the code being typed, which a bare
    // call passes as its receiver too: the type the substitution gives a body's receiver, the implicit type parameter of
    // its member (TypeParametersOf), else its declaration's own type under the substitution.
    private ResolvedType ReceiverOf(ReceiverSymbol receiver) =>
        substitution.TryGetValue(receiver, out var given) ? given : DeclaredBy(receiver.Owner).Substitute(substitution);

    // A type by the name it is written with, the symbol it names and its arguments, named as the rule names a type.
    private ResolvedType Named(string head, NameSymbol? symbol, IReadOnlyList<ResolvedType> arguments) =>
        arguments.Count == 0 ? new ResolvedType(resolve(head), symbol) { Head = head } : ResolvedType.Generic(head, symbol, arguments);

    // A type as written, in the terms of the code it is written in: the only read of a type as written, which the bind
    // reads by its structure since. An alias is its target, kept by the alias's name for messages; a constant argument
    // is its value (Argument).
    private ResolvedType Written(TypeSyntax written)
    {
        if (written.Arguments.Count == 0 && binding.SymbolOf(written) is { } named && AliasTarget.WrittenAs(named, binding.SymbolOf) is { } target)
        {
            return Written(target) with { Alias = written.Name };
        }

        return Named(written.Qualifier is { } qualifier ? $"{qualifier.Text}.{written.Name}" : written.Name, SymbolOf(written), written.Arguments.Select(Argument).ToList());
    }

    // A type argument: a type, or a constant by its value, a literal or a constant the program or the target declares,
    // so 'MaxEnemies' declared as 4 is 4 and a target constant is its value on the build's target; a constant with no
    // value, such as a target's the bind was given no definition of, keeps its symbol.
    private ResolvedType Argument(TypeArgumentSyntax argument) => argument switch
    {
        { Type: { } type } when binding.SymbolOf(type) is { Kind: NameSymbolKind.Constant } constant
                                && Of(constant).Constant?.Integer is { } value => Value(value, type.Text),
        { Type: { } type } => Written(type),
        _ => IntegerLiteral.TryParse(argument.Literal, out var value) ? Value(value, argument.Literal!) : new ResolvedType(argument.Literal!, null),
    };

    private static ResolvedType Value(long value, string written) => new(value.ToString(CultureInfo.InvariantCulture), null) { Head = written, IsValue = true };

    // The type a node names: the symbol of a type as written or of a type's declaration, an alias followed to its target.
    private NameSymbol? SymbolOf(Syntax? origin) => origin is not null && binding.SymbolOf(origin) is { } symbol ? Resolved(symbol) : null;

    // An alias names its target (AliasTarget), followed once per symbol.
    private NameSymbol? Resolved(NameSymbol symbol)
    {
        if (!resolved.TryGetValue(symbol, out var target))
        {
            resolved[symbol] = target = AliasTarget.Of(symbol, binding.SymbolOf);
        }

        return target;
    }

    /// <summary>
    /// What a symbol's declaration gives: the type its name has as a value, the type it is declared with (an array's
    /// element type), for a constant, its value, and, for an array, which is no value, the array it names.
    /// </summary>
    private sealed record Declared(ExpressionTypes.TypeResult? Value, ExpressionTypes.TypeResult? Storage, ConstantValue? Constant)
    {
        public static readonly Declared None = new(null, null, null);

        public NamedArray? Array { get; init; }
    }

    /// <summary>An array a name names: its declaration, and for a field through a value the value's type, whose arguments a generic owner's length reads.</summary>
    private sealed record NamedArray(Syntax Declaration, ResolvedType? Through);
}

/// <summary>
/// The type of a value that declares no field of a name: as the bind resolves it, when the rule took it from a type as
/// written or a declaration, and else by its name, its declarations and their names, and whether it declares fields at
/// all (a struct) or none (a scalar or an enum). The names are the program's, which composition may have
/// renamed.
/// </summary>
internal sealed record FieldlessType(ResolvedType? Type, string Name, IReadOnlyList<Syntax> Nodes, IReadOnlyList<string> Declarations, bool HasFields);
