namespace RetroSharp.Language.Frontend;

/// <summary>
/// The bind's type of each type a program the specializer closed names, by the name the program declares it with: a
/// specialization the specializer coined is the closed type it recorded when it coined it
/// (<see cref="GenericSpecializationLowerer"/>), any other name the type the bind declares by that name, with no symbol for
/// a built-in type.
/// </summary>
internal sealed class LoweredTypes(NameBinding binding, IReadOnlyDictionary<string, ResolvedType> specializations)
{
    public ResolvedType Of(string name) =>
        specializations.GetValueOrDefault(name)
        ?? new ResolvedType(name, binding.TypeNames.GetValueOrDefault(name) is TypeSymbol { Named: { } named } ? named : null);
}
