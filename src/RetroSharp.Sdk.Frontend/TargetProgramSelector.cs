namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public static class TargetProgramSelector
{
    public static ProgramSyntax Select(ProgramSyntax program, TargetIntrinsicCatalog catalog)
    {
        return program.With(
            functions: program.Functions.Where(function => function.IsKeptFor(catalog.TargetId)).ToList());
    }
}
