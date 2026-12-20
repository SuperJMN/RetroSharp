using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The shared semantic boundary may only hand downstream consumers a program that no longer
/// carries language abstractions requiring runtime representation.
/// </summary>
internal static class LanguageFrontendPostconditions
{
    internal static void AssertErasedLanguageAbstractions(ProgramSyntax program, ConstantNames? names)
    {
        var violations = new List<string>();
        if (program.Interfaces.Count != 0)
        {
            violations.Add("interface declarations remain");
        }

        if (program.Unions.Count != 0)
        {
            violations.Add("nominal union declarations remain");
        }

        if (program.Structs.Any(structure => structure.TypeParameters.Count != 0))
        {
            violations.Add("generic struct templates remain");
        }

        if (program.Functions.Any(function => function.TypeParameters.Count != 0))
        {
            violations.Add("generic function templates remain");
        }

        if (program.Structs.Any(structure => structure.Conformances.Count != 0))
        {
            violations.Add("static interface conformances remain");
        }

        if (program.Functions.Any(function => function.ReturnsRef))
        {
            violations.Add("ref methods remain");
        }

        violations.AddRange(InlineValueStatementLowerer.ResidualCallViolations(program, names));
        if (violations.Count != 0)
        {
            throw new InternalCompilerError(
                "Language frontend postcondition failed: " + string.Join("; ", violations) + ".");
        }
    }
}
