using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The function of the lowered program a call runs, from the declaration the bind chose for it (#2853), as rustc's
/// <c>Instance::resolve</c> takes the item the type checker chose to its instance after monomorphization: the declaration
/// (<see cref="NameBinding.FunctionOf(Syntax, string)"/>), an interface member resolved for the receiver's concrete type
/// by the bind's member lookup on that type (<see cref="NameBinding.MethodsNamed"/>), counting what implements it there or, on a union, to the projection made
/// for it, then the lowered function that stands for that declaration with the receiver type it needs and, for a template, the
/// type arguments the bind gives the call, as rustc's instance is its item and its substitution. A declaration has several
/// such functions only as copies of an interface's body (one per type that takes it), receiver specializations of a
/// generic struct's method (one per closed receiver type), and specializations of a template (one per type arguments);
/// each declares its receiver type, and a template's records the type arguments it was closed with, which tell them apart.
/// </summary>
internal sealed class LoweredCallees
{
    private readonly NameBinding binding;
    private readonly LoweredTypes types;
    private readonly UnionInterfaceProjectionLowerer.Projections projections;
    private readonly Dictionary<(Syntax Declaration, string? ReceiverType), List<(IReadOnlyList<ResolvedType> TypeArguments, FunctionSyntax Function)>> instances = [];

    public LoweredCallees(NameBinding binding, LoweredTypes types, UnionInterfaceProjectionLowerer.Projections projections)
    {
        this.binding = binding;
        this.types = types;
        this.projections = projections;
        foreach (var function in projections.Program.Functions)
        {
            if (function.Parameters.FirstOrDefault() is not { } receiver || !(receiver.IsReceiver || receiver.IsImplicitReceiver)
                || binding.BoundNodeOf(function) is not { } declaration)
            {
                continue;
            }

            var typeArguments = TemplateArguments(declaration, binding.InstanceOf(function)?.TypeArgumentsUnder(declaration))
                                ?? throw new InternalCompilerError($"The specialization '{function.Name}' records no type arguments of its template.");
            var key = InstanceKey(declaration, receiver.Type);
            var same = instances.TryGetValue(key, out var found) ? found : instances[key] = [];
            if (same.Any(instance => instance.TypeArguments.SequenceEqual(typeArguments)))
            {
                throw new InternalCompilerError($"Two functions of the lowered program stand for '{function.Name}' of '{receiver.Type}'.");
            }

            same.Add((typeArguments, function));
        }
    }

    // A receiver function declares the type of its 'this' parameter, closed by its type arguments. The value
    // passed to it can need a conversion. Only a method of a type or an interface body needs the concrete
    // receiver type to tell its instances apart.
    private static (Syntax, string?) InstanceKey(Syntax declaration, string receiverType) =>
        (declaration, declaration is FunctionSyntax { Parameters: [{ IsReceiver: true, IsImplicitReceiver: false }, ..] } ? null : receiverType);

    // The type arguments that tell a template's specializations for one receiver apart: those it was closed with, or those
    // a call gives it, null where they are missing; none for any other declaration, whose receiver type tells its
    // functions apart.
    private static IReadOnlyList<ResolvedType>? TemplateArguments(Syntax declaration, IReadOnlyList<ResolvedType>? typeArguments) =>
        BoundTypes.IsTemplate(declaration) ? typeArguments : [];

    // An unavailable call needs a name of its own: a different method with the same name can survive
    // selection. Keep the source name and origin for the target that emits the call, even after inlining.
    public Dictionary<string, (string Name, bool IsAuthored)> MissingVariants { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The declaration the bind chose for a call, read under <paramref name="under"/> (a helper specialization's
    /// substitution), else under the instance its closed generic body was closed with, else as bound; for a case call the
    /// union projection generated, the member it projects. Null where it names none.
    /// </summary>
    public (Syntax? Declaration, FunctionCall? Missing) Resolve(Syntax call, NameBinding? under)
    {
        if (call.AndRebuiltFrom().Select(node => projections.CaseCalls.GetValueOrDefault(node)).FirstOrDefault(member => member is not null) is { } projected)
        {
            return (projected, null);
        }

        if (binding.BoundNodeOf(call) is not { } bound)
        {
            return default;
        }

        var instance = under ?? binding.InstanceOf(call) ?? binding;
        var declaration = instance.FunctionOf(bound, binding.Target);
        if (declaration is not null || instance.MissingVariant(bound) is not { } candidates)
        {
            return (declaration, null);
        }

        var name = bound is QualifiedCallSyntax qualified && instance.StaticMethodOf(qualified) is { } method
            ? method.Lowered : BoundTypes.Called(bound)!.Value.Name;
        var key = $"<missing:{MissingVariants.Count}>";
        MissingVariants.Add(key, (name, candidates.Any(candidate => candidate.Span.IsAuthored)));
        return (null, new FunctionCall(key, []).From(call).Rebuilt(call));
    }

    /// <summary>
    /// The function a call of the declaration runs on a receiver of the type, which the lowered program names; null where
    /// the type has none, such as a union's member that returns by ref, which has no projection. A template's is the
    /// specialization for the type arguments the specializer closed the call with: the bind's under the instance the
    /// call's body was closed with, which a helper specialization's substitution does not change, since an interface is
    /// no type argument.
    /// </summary>
    public FunctionSyntax? FunctionOf(Syntax call, Syntax declaration, string receiverType)
    {
        if (declaration is InterfaceMethodSyntax member)
        {
            var type = types.Of(receiverType);
            if (type.Symbol?.Declarations.Any(each => each.Node is UnionSyntax) == true)
            {
                return projections.Members.GetValueOrDefault((member, receiverType));
            }

            if (type.Symbol is not { } symbol
                || binding.MethodsNamed(symbol, member.Name, Implementing) is not [var method]
                || method.Declarations.Select(each => each.Node).Where(Implementing).ToList() is not [var implementation])
            {
                return null;
            }

            declaration = implementation;
        }

        // A member whose body the type takes runs the copy of that body for the type.
        if (declaration is InterfaceMethodSyntax { Body: { } body })
        {
            declaration = body;
        }

        var typeArguments = TemplateArguments(declaration, binding.BoundNodeOf(call) is { } bound
                                ? (binding.InstanceOf(call) ?? binding).TypeArgumentsOf(bound, declaration)
                                : null)
                            ?? throw new InternalCompilerError($"A call of '{((FunctionSyntax)declaration).Name}' gives its template no type arguments.");
        return instances.GetValueOrDefault(InstanceKey(declaration, receiverType))?.FirstOrDefault(instance => instance.TypeArguments.SequenceEqual(typeArguments)).Function;
    }

    /// <summary>
    /// Whether the member lookup on a type counts a declaration when it resolves an interface member for that type, as
    /// Roslyn's <c>FindImplementationForInterfaceMember</c> counts one: a method or receiver function the build keeps, or a
    /// body the type takes; not a function with type parameters of its own, such as a receiver template over a type parameter,
    /// which the lookup through a value counts too.
    /// </summary>
    internal static bool Implementing(NameBinding binding, Syntax declaration) =>
        declaration is not FunctionSyntax function || (function.IsKeptFor(binding.Target) && !BoundTypes.IsTemplate(function));

    private bool Implementing(Syntax declaration) => Implementing(binding, declaration);
}
