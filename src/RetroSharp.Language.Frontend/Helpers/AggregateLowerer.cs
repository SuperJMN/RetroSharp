using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Lowers the aggregates the parser returns as written: each becomes a struct, its constants, const arrays and static
/// fields become top-level declarations (<c>Type::name</c>, named by <see cref="StaticMemberName"/>), its methods become
/// functions (<c>Type::Method</c> for a static one), and each name that <see cref="NameBinder"/> binds to a member of a
/// type, or to a constant the target declares for an owner, is spelled as the lowered program names that member.
/// </summary>
internal static class AggregateLowerer
{
    /// <summary>
    /// Lowers the aggregates of the program the binding bound, and records in the program's
    /// <see cref="ProgramSyntax.Declarations"/> what each name it gives is, and what every type of the program is: a type
    /// is named by its author as the bind's authored types say where composition renamed it, otherwise as it is declared.
    /// A type that already has an entry keeps it. The errors of the binding are thrown together: for the merged whole
    /// program, they include each call and each name of a default value that its author code writes and no scope
    /// declares. The target's constants, such as <c>Viewport::Width</c>, are named for the author's <c>Viewport.Width</c>.
    /// </summary>
    public static ProgramSyntax LowerAggregates(NameBinding binding)
    {
        var program = binding.Program;
        var symbols = binding.Entries.Symbols.ToList();
        var aggregateMembers = binding.Entries.Members;
        Diagnostics.ThrowIfAny(binding.Errors);
        var members = aggregateMembers.Select(member => member.Entry).Distinct().ToList();
        // A local named apart from its author's name is spelled as written, as a static field is.
        symbols.AddRange(binding.RenamedLocals.Values.DistinctBy(local => local.Lowered, StringComparer.Ordinal));
        var names = new BoundNames(binding, null);
        var constants = program.Constants.Select(names.Of).ToList();
        var enums = program.Enums.Select(names.Of).ToList();
        var structs = program.Structs.Select(names.Of).ToList();
        var declarations = program.TopLevelDeclarations.Select(names.Of).ToList();
        var functions = new List<FunctionSyntax>();
        foreach (var source in program.Aggregates)
        {
            var name = source.Name;
            constants.AddRange(source.Constants.Select(constant =>
                new ConstDeclarationSyntax(constant.TypeAnnotation, StaticMemberName.Of(name, constant.Name), names.Of(constant.Value)).From(constant)));
            declarations.AddRange(source.ConstArrays.Select(array => Renamed(names.Of(array), StaticMemberName.Of(name, array.Name), isImmutable: true).From(array)));
            declarations.AddRange(source.StaticFields.Select(field => Renamed(names.Of(field), StaticMemberName.Of(name, field.Name), isImmutable: false).From(field)));

            functions.AddRange(source.InstanceMethods.Select(method =>
            {
                var own = new BoundNames(binding, binding.ReceiverOf(method));
                return WithBody(
                    method,
                    own.TypeOf(method),
                    [
                        Receiver(binding.ReceiverOf(method)).From(method),
                        .. method.Parameters.Select(own.Of),
                    ],
                    own.Of(method.Block));
            }));
            functions.AddRange(source.StaticMethods.Select(method =>
                WithBody(method, names.TypeOf(method), method.Parameters.Select(names.Of).ToList(), names.Of(method.Block), StaticMemberName.Of(name, method.Name))));

            structs.Add(new StructSyntax(
                name,
                source.Fields.Select(names.Of).ToList(),
                source.Conformances,
                source.DeclarationKind,
                source.TypeParameters).From(source));
        }

        functions.AddRange(program.Functions.Select(names.Of));
        symbols.AddRange(members.Except(symbols).ToList());

        return program.With(
            typeAliases: program.TypeAliases.Select(names.Of).ToList(),
            interfaces: program.Interfaces.Select(contract => HasBodies(contract) ? LowerBodies(binding, contract) : names.Of(contract)).ToList(),
            unions: program.Unions.Select(names.Of).ToList(),
            constants: constants,
            enums: enums,
            structs: structs,
            topLevelDeclarations: declarations,
            functions: functions,
            declarations: symbols,
            aggregates: []);
    }

    /// <summary>
    /// Binds the names of <paramref name="program"/>, whose aggregates are still as written, as <see cref="LowerAggregates"/>
    /// binds them, without lowering anything; its errors are the binding's, not thrown.
    /// </summary>
    public static NameBinding Bind(
        ProgramSyntax program,
        WholeProgram? whole,
        IReadOnlyList<DeclarationSymbol>? targetConstants,
        NamespaceCoinage? namespaces = null,
        IReadOnlyList<ConstDeclarationSyntax>? targetValues = null)
    {
        var (symbols, aggregateMembers) = Entries(program);
        return NameBinder.Bind(program, symbols, aggregateMembers, whole, targetConstants ?? [], namespaces, targetValues);
    }

    // The program's declaration entries, among them the author's name and namespace of each type and function the coinage
    // named (NamespaceCoinage.Coin writes them), with one for every other type it declares, and its aggregates' constants,
    // const arrays, static fields and static methods.
    private static (List<DeclarationSymbol> Symbols, List<AggregateMember> Members) Entries(ProgramSyntax program)
    {
        var symbols = program.Declarations.ToList();
        var entered = symbols.Where(symbol => symbol.Kind == DeclarationKind.Type).Select(symbol => symbol.Lowered).ToHashSet(StringComparer.Ordinal);
        symbols.AddRange(program.TypeDeclarations.Select(type => type.Name).Distinct(StringComparer.Ordinal).Where(entered.Add)
            .Select(name => new DeclarationSymbol(DeclarationKind.Type, name, "", name)));
        return (symbols, program.Aggregates.SelectMany(Members).ToList());
    }

    // A constant or const array is 'Type::name', a static field the variable 'Type::field', and a static method the
    // function 'Type::Method', names no source declaration has, for the author's 'Type.name' and 'Type.Method'.
    private static IEnumerable<AggregateMember> Members(AggregateSyntax source) =>
        source.Constants.Select(constant => Member(DeclarationKind.Constant, source, constant, constant.Name))
            .Concat(source.ConstArrays.Select(array => Member(DeclarationKind.Constant, source, array, array.Name)))
            .Concat(source.StaticFields.Select(field => Member(DeclarationKind.StaticField, source, field, field.Name)))
            .Concat(source.StaticMethods.Select(method => Member(DeclarationKind.StaticMethod, source, method, method.Name)));

    private static AggregateMember Member(DeclarationKind kind, AggregateSyntax source, Syntax node, string name) =>
        new(source, new DeclarationSymbol(kind, StaticMemberName.Of(source.Name, name), source.Name, name), node);

    private static bool HasBodies(InterfaceSyntax contract) => contract.Methods.Any(member => member.Body is not null);

    // A member's body lowers as a struct's instance method does: its receiver, of the interface's type, becomes its first
    // parameter, and each member it names implicitly is called through it.
    private static InterfaceSyntax LowerBodies(NameBinding binding, InterfaceSyntax contract) =>
        new InterfaceSyntax(contract.Name, contract.ComposedInterfaces, contract.Methods.Select(member =>
        {
            if (member.Body is not { } body)
            {
                return member;
            }

            var own = new BoundNames(binding, binding.ReceiverOf(body));
            var lowered = WithBody(body, own.TypeOf(body), [Receiver(binding.ReceiverOf(body)).From(body), .. body.Parameters.Select(own.Of)], own.Of(body.Block));
            // The member's parameters are its body's, which the bind may name apart.
            return new InterfaceMethodSyntax(own.TypeOf(member), member.Name, member.Parameters.Select(own.Of).ToList(), member.IsPure, lowered, member.IsInline, member.ReturnsRef).From(member).Rebuilt(member);
        }).ToList()).From(contract);

    // The parameter an instance method takes its receiver by once lowered, first; the bind judges a call with the receiver
    // written first against it.
    internal static ParameterSyntax Receiver(ReceiverSymbol receiver) =>
        new(receiver.Type, receiver.LoweredName, Maybe<ExpressionSyntax>.None, isImplicitReceiver: true);

    private static DeclarationSyntax Renamed(DeclarationSyntax declaration, string name, bool isImmutable) =>
        new(declaration.Type, name, declaration.ArrayLength, declaration.Initialization, isImmutable);

    private static FunctionSyntax WithBody(FunctionSyntax method, string type, IList<ParameterSyntax> parameters, BlockSyntax body, string? name = null)
    {
        return new FunctionSyntax(
            type,
            name ?? method.Name,
            parameters,
            body,
            method.IsExpressionBodied,
            method.IsInline,
            method.IsPure,
            method.IsExtern,
            method.Attributes,
            method.IsCompilerGenerated,
            method.TypeParameters,
            method.ReturnsRef).From(method).Rebuilt(method);
    }

    /// <summary>
    /// Spells each name the binding bound to a member of a type as the lowered program names it: a field as a member
    /// of the receiver of the instance method it rewrites, a constant, const array or static field by its declaration's
    /// name, a static method as its function and a call the bind names on the receiver as a call through it. A local,
    /// parameter or designation the bind named apart from its author's name takes that name where it is declared, wherever
    /// it is named and in each named argument that names it (#2995, #2251).
    /// </summary>
    private sealed class BoundNames(NameBinding binding, ReceiverSymbol? receiver) : TypeReferenceRewriter
    {
        public T Of<T>(T node) where T : ISyntax => (T)Rewrite(node);

        /// <summary>The result type of a function or an interface member, spelled as <see cref="Resolve"/> spells a type.</summary>
        public string TypeOf(IMethodSignature declaration) => Resolve(declaration.Type, declaration.WrittenType);

        // A type as written, each argument the bind gives as a value (BoundTypes.Argument) written as that value, as Roslyn
        // instantiates a generic from the arguments it bound where they are written: a constant by the one the bind finds
        // in its scope, so the passes after this one, which read a type as text, read no name of a constant in it.
        protected override string Resolve(string type, TypeSyntax? written)
        {
            if (written is null)
            {
                return type;
            }

            if (written.Text != type)
            {
                throw new InternalCompilerError($"The type '{type}' reached the lowering of aggregates as other text than it is written with, '{written.Text}'.");
            }

            return Spelled(written, binding.TypeOf(written));
        }

        // The bind builds one argument per argument written, and follows an alias only where none is (BoundTypes.Written).
        private static string Spelled(TypeSyntax written, ResolvedType type)
        {
            if (written.Arguments.Count == 0)
            {
                return written.Text;
            }

            if (type.Arguments.Count != written.Arguments.Count)
            {
                throw new InternalCompilerError($"The type '{written.Text}' has {written.Arguments.Count} argument(s) as written and {type.Arguments.Count} in the bind.");
            }

            var arguments = written.Arguments.Zip(type.Arguments).Select(pair =>
                pair.Second.IsValue ? pair.Second.Name : pair.First.Type is { } argument ? Spelled(argument, pair.Second) : pair.First.Literal);
            return $"{(written.Qualifier is null ? "" : written.Qualifier.Text + ".")}{written.Name}<{string.Join(",", arguments)}>";
        }

        protected override ExpressionSyntax RewriteIdentifierValue(IdentifierSyntax node) =>
            Spelled(node) ?? node;

        protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
        {
            var rewritten = base.RewriteDeclaration(node);
            return Renamed(node) is { } name
                ? rewritten.With(name: name)
                : rewritten;
        }

        protected override ConstDeclarationSyntax RewriteConstDeclaration(ConstDeclarationSyntax node)
        {
            var rewritten = base.RewriteConstDeclaration(node);
            return Renamed(node) is { } name ? new ConstDeclarationSyntax(rewritten.TypeAnnotation, name, rewritten.Value) : rewritten;
        }

        protected override RangeForSyntax RewriteRangeFor(RangeForSyntax node)
        {
            var rewritten = base.RewriteRangeFor(node);
            return Renamed(node) is { } name ? rewritten.With(identifier: name) : rewritten;
        }

        protected override ParameterSyntax RewriteParameter(ParameterSyntax node)
        {
            var rewritten = base.RewriteParameter(node);
            return Renamed(node) is { } name
                ? new ParameterSyntax(rewritten.Type, name, rewritten.DefaultValue, rewritten.IsReceiver, rewritten.IsRef, rewritten.IsImplicitReceiver) { ArrayLength = rewritten.ArrayLength, Attributes = rewritten.Attributes }.From(node)
                : rewritten;
        }

        protected override SwitchCasePatternSyntax RewriteSwitchCasePattern(SwitchCasePatternSyntax node) =>
            node.TypePattern.HasValue && Renamed(node.TypePattern.Value) is { } name
                ? new SwitchCasePatternSyntax(Resolve(node.TypePattern.Value.Type, node.TypePattern.Value.WrittenType), name, node.TypePattern.Value.NameSpan, node.TypePattern.Value.WrittenType)
                : base.RewriteSwitchCasePattern(node);

        // The name the lowered program gives the local, parameter or designation a node declares or names, when the bind
        // named it apart (#2995, #2251).
        private string? Renamed(object node) =>
            (node is Syntax syntax ? binding.SymbolOf(syntax) : binding.DeclaredOf(node)) is { } symbol && binding.RenamedLocals.TryGetValue(symbol, out var local)
                ? local.Lowered
                : null;

        // The call whose arguments are being rewritten, which a named argument names a parameter of.
        private Syntax? call;

        protected override FunctionCall RewriteFunctionCall(FunctionCall node) => Within(node, () => base.RewriteFunctionCall(node));

        protected override QualifiedCallSyntax RewriteQualifiedCall(QualifiedCallSyntax node) => Within(node, () => base.RewriteQualifiedCall(node));

        // A named argument names its parameter as the lowered program names it.
        protected override NamedArgumentSyntax RewriteNamedArgument(NamedArgumentSyntax node)
        {
            var owner = call;
            var rewritten = base.RewriteNamedArgument(node);
            return owner is not null && ParameterNamed(owner, node.Name) is { } lowered
                ? new NamedArgumentSyntax(lowered, rewritten.Expression).From(node)
                : rewritten;
        }

        private T Within<T>(Syntax node, Func<T> rewrite)
        {
            var outer = call;
            call = node;
            try
            {
                return rewrite();
            }
            finally
            {
                call = outer;
            }
        }

        // The lowered name of a call's parameter of that name, which the bind named apart: as the declaration the build
        // keeps for the call declares it, or, where it keeps none, as every declaration the call names does.
        private string? ParameterNamed(Syntax named, string name)
        {
            IReadOnlyList<Syntax> declarations = binding.FunctionOf(named, binding.Target) is { } kept ? [kept] : binding.FunctionOf(named);
            return declarations
                .Select(declaration => declaration switch
                {
                    FunctionSyntax function => function.Parameters,
                    InterfaceMethodSyntax member => member.Parameters,
                    _ => [],
                })
                .Select(parameters => parameters.FirstOrDefault(parameter => parameter.Name == name) is { } parameter ? Renamed(parameter) : null)
                .Distinct()
                .ToList() is [{ } lowered]
                ? lowered
                : null;
        }

        protected override LValue RewriteIdentifierTarget(IdentifierLValue node) => Spelled(node) switch
        {
            IdentifierSyntax variable => new IdentifierLValue(variable.Identifier).From(node).Rebuilt(node),
            MemberAccessSyntax member => new MemberAccessLValue(member).From(node),
            _ => node,
        };

        // A path the bind bound to an enum member names the enum, also through a value named like it (C#'s 'Color
        // Color'), whose name is then no value to respell: 'Shade.Light' with a field 'Shade Shade'.
        protected override ExpressionSyntax RewriteMemberAccessValue(MemberAccessSyntax node) => binding.SymbolOf(node) switch
        {
            StaticValueSymbol member => new IdentifierSyntax(member.Entry.Lowered).From(node).Rebuilt(node),
            EnumMemberSymbol => node,
            _ => base.RewriteMemberAccessValue(node),
        };

        protected override LValue RewriteMemberAccessTarget(MemberAccessLValue node) =>
            binding.SymbolOf(node.MemberAccess) is StaticValueSymbol member
                ? new IdentifierLValue(member.Entry.Lowered).From(node).Rebuilt(node.MemberAccess)
                : base.RewriteMemberAccessTarget(node);

        protected override ExpressionSyntax RewriteQualifiedCallExpression(QualifiedCallSyntax node)
        {
            var call = RewriteQualifiedCall(node);
            return binding.SymbolOf(node) is StaticMethodSymbol method
                ? new FunctionCall(method.Entry.Lowered, call.Parameters).Rebuilt(call)
                : call;
        }

        protected override ExpressionSyntax RewriteFunctionCallExpression(FunctionCall node)
        {
            var call = RewriteFunctionCall(node);
            return binding.IsOnReceiver(node)
                ? new QualifiedCallSyntax(new IdentifierSyntax(receiver!.LoweredName).From(node), node.Name, call.Parameters).Rebuilt(call)
                : call;
        }

        // How the lowered program writes a name bound to a member, as the expression written
        // where the name is; null for any other name.
        private ExpressionSyntax? Spelled(Syntax node) =>
            Renamed(node) is { } local ? new IdentifierSyntax(local).From(node).Rebuilt(node)
            : binding.SymbolOf(node) is { } symbol && NameSymbol.IsRespelled(symbol) ? Respelled(node, symbol)
            : null;

        private ExpressionSyntax Respelled(Syntax node, NameSymbol symbol) => symbol switch
        {
            InstanceMemberSymbol member => new MemberAccessSyntax(new IdentifierSyntax(receiver!.LoweredName).From(node), member.Name).From(node),
            StaticValueSymbol member => new IdentifierSyntax(member.Entry.Lowered).From(node).Rebuilt(node),
            _ => throw new InternalCompilerError($"The lowering of aggregates does not respell a {symbol.Kind} name."),
        };
    }
}

/// <summary>A constant, const array, static field or static method of a type: its entry in the lowered program and its node.</summary>
internal sealed record AggregateMember(AggregateSyntax Owner, DeclarationSymbol Entry, Syntax Node);
