namespace RetroSharp.Language.Frontend;

/// <summary>
/// The bind's type of each type a program the specializer closed names, by the name the program declares it with: a
/// specialization the specializer coined is the closed type it recorded when it coined it
/// (<see cref="GenericSpecializationLowerer"/>), any other name the type the bind declares by that name, with no symbol for
/// a built-in type.
/// </summary>
internal sealed class LoweredTypes(NameBinding binding, IReadOnlyDictionary<string, ResolvedType> specializations)
{
    private readonly Dictionary<ResolvedType, string> results = [];

    public ResolvedType Of(string name) =>
        specializations.GetValueOrDefault(name)
        ?? new ResolvedType(name, binding.TypeNames.GetValueOrDefault(name) is TypeSymbol { Named: { } named } ? named : null);

    // A missing function has no lowered signature. Keep the name the specializer gave its result
    // by type identity, so aliases and different spellings of the same type share it.
    public void RecordResult(ResolvedType type, string name) => results[type] = name;

    public string? ResultOf(ResolvedType? type) => type is { Arguments.Count: > 0 } ? results.GetValueOrDefault(type) : type?.Name;
}
