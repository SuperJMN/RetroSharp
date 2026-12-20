using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Gives each type the bodies of the interface members it does not write (#3023), as Rust monomorphizes a trait's
/// default methods: each body a struct or class takes from the interfaces it conforms to and those they compose
/// (<see cref="Conformance"/>) becomes a receiver method of the type, a copy of the body whose receiver is of the type.
/// A generic template's copy takes the template's type parameters, which its closing fills. It runs once the program's
/// functions are the target's, so a member written for another target only is not the type's own; it returns the
/// interfaces without bodies, so every later pass sees only ordinary receiver methods. Types are read as later passes
/// read them, through their aliases.
/// </summary>
internal static class InterfaceBodies
{
    public static ProgramSyntax Expand(ProgramSyntax program, NameBinding binding)
    {
        // Only a body can be inlined.
        Diagnostics.ThrowIfAny(program.Interfaces.SelectMany(contract => contract.Methods)
            .Where(member => member.IsInline && member.Body is null)
            .Select(member => StaticInterfaceValidator.Violation(
                member.Span,
                $"Requirement '{member.Name}' has no body to inline; give it a body or drop 'inline'."))
            .ToList());
        if (!program.Interfaces.Any(contract => contract.Methods.Any(member => member.Body is not null)))
        {
            return program;
        }

        // It finds types by name, which a name declared twice would make ambiguous.
        DuplicateTypeNameValidator.ValidateOrThrow(program);
        var resolve = TypeAliasResolver.Resolution(program, binding);
        var interfaces = program.Interfaces.ToDictionary(contract => contract.Name, StringComparer.Ordinal);
        var spellings = StaticMethodSpellings.Build(program);

        // The members each type writes itself, by the name its author wrote, the type named as a generic template is.
        var own = program.Functions
            .Select(function => ReceiverMethodIdentity.Of(function, spellings.FunctionWrittenNames))
            .OfType<ReceiverMethodIdentity>()
            .Select(identity => (Type: TemplateName(resolve(identity.ReceiverType)), identity.SourceName))
            .ToHashSet();

        // The lowered program's references to interfaces are the names the bind wrote at them, read through aliases.
        IEnumerable<InterfaceSyntax> Named(IEnumerable<string> references) =>
            references.Select(reference => interfaces.GetValueOrDefault(resolve(reference))).OfType<InterfaceSyntax>();
        var copies = new List<FunctionSyntax>();
        var errors = new List<Diagnostic>();
        foreach (var structure in program.Structs.Where(structure => structure.Conformances.Count > 0))
        {
            var taken = Conformance.Bodies(
                Conformance.Interfaces(Named(structure.Conformances), contract => Named(contract.ComposedInterfaces)),
                member => own.Contains((structure.Name, member)));
            foreach (var member in taken)
            {
                if (member.IsChoice)
                {
                    var named = member.Contracts.OrderBy(program.Interfaces.IndexOf)
                        .Select(contract => $"'{spellings.TypeName(contract.Name)}'").ToList();
                    errors.Add(StaticInterfaceValidator.Violation(
                        structure.Span,
                        $"Type '{spellings.TypeName(structure.Name)}' takes bodies for member '{member.Name}' from interfaces {string.Join(", ", named.SkipLast(1))} and {named[^1]}; write '{member.Name}' on '{spellings.TypeName(structure.Name)}' to say which it runs."));
                    continue;
                }

                copies.Add(Copy(member.Member.Declaration.Body!, structure));
            }
        }

        Diagnostics.ThrowIfAny(errors);

        return program.With(
            interfaces: program.Interfaces.Select(WithoutBodies).ToList(),
            functions: [.. program.Functions, .. copies]);
    }

    // The body as a method of the type: its receiver is of the type, and a generic template's copy has the template's
    // type parameters as inherited ones, as a class's lowered method has them, so generic lowering closes the copy with
    // each closed type even when only a call through an interface parameter or a union, which it does not see, reaches
    // it. The copies share the body's block: each node of it that names the receiver, and so means another thing in
    // each type, is rebuilt when the calls on the receiver are resolved to the type's methods (StaticInterfaceLowerer),
    // so no later pass keys a fact of one type on it.
    private static FunctionSyntax Copy(FunctionSyntax copy, StructSyntax structure)
    {
        var typeParameters = structure.TypeParameters.Where(parameter => parameter.IsDeclared).ToList();
        var receiverType = typeParameters.Count == 0
            ? structure.Name
            : $"{structure.Name}<{string.Join(",", typeParameters.Select(parameter => parameter.Name))}>";
        var receiver = copy.Parameters[0];
        return new FunctionSyntax(
            copy.Type,
            copy.Name,
            [new ParameterSyntax(receiverType, receiver.Name, Maybe<ExpressionSyntax>.None, isImplicitReceiver: true).From(receiver), .. copy.Parameters.Skip(1)],
            copy.Block,
            copy.IsExpressionBodied,
            copy.IsInline,
            copy.IsPure,
            copy.IsExtern,
            copy.Attributes,
            copy.IsCompilerGenerated,
            typeParameters.Select(parameter => parameter with { IsInherited = true }).ToList(),
            copy.ReturnsRef).From(copy).Rebuilt(copy);
    }

    private static InterfaceSyntax WithoutBodies(InterfaceSyntax contract) =>
        contract.Methods.Any(member => member.Body is not null)
            ? new InterfaceSyntax(
                contract.Name,
                contract.ComposedInterfaces,
                contract.Methods.Select(member => member.Body is null
                    ? member
                    : new InterfaceMethodSyntax(member.Type, member.Name, member.Parameters, member.IsPure, returnsRef: member.ReturnsRef).From(member).Rebuilt(member)).ToList()).From(contract)
            : contract;

    private static string TemplateName(string type) => ClosedTypeReference.Parse(type).Name;
}
