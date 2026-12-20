namespace RetroSharp.Language.Frontend;

/// <summary>
/// The fact of what a program's code reads and writes (<see cref="FunctionEffects"/>) over what the frontend knows of
/// the program: its scalar types, the built-in ones and its enums, and the constants its bind tells while it is not
/// folded.
/// </summary>
internal static class ProgramEffects
{
    /// <summary>The fact of a program whose calls each name one function: a name two functions share names none.</summary>
    public static FunctionEffects Of(ProgramSyntax program, NameBinding? binding = null) => Of(
        program.Functions
            .GroupBy(function => function.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal),
        program.Enums.Select(enumeration => enumeration.Name),
        binding);

    public static FunctionEffects Of(
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        IEnumerable<string> enumTypes,
        NameBinding? binding = null,
        CallResolution? calls = null)
    {
        var enums = enumTypes.ToHashSet(StringComparer.Ordinal);
        return new FunctionEffects(
            functions,
            type => LetTypeInference.IsScalarOrEnumType(type, enums),
            binding is null ? null : value => binding.ConstantOf(value) is not null,
            calls);
    }
}
