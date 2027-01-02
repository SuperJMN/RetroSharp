namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

/// <summary>The SDK's runtime routines written in RetroSharp, which every target compiles (<see cref="RuntimeRoutine"/>).</summary>
internal static class RuntimeSource
{
    /// <summary>The program an embedded source file holds, as its author wrote it.</summary>
    public static ProgramSyntax Parse(string file)
    {
        using var source = new StreamReader(typeof(RuntimeSource).Assembly.GetManifestResourceStream(file)!);
        var parsed = new RetroSharpParser().Parse(source.ReadToEnd());
        return parsed.IsSuccess ? parsed.Value : throw parsed.Error;
    }

    /// <summary>A parsed program ready for the targets, with the constants its file leaves to the caller.</summary>
    public static ProgramSyntax Lower(ProgramSyntax parsed, params (string Name, int Value)[] constants)
    {
        var program = parsed.With(constants:
            [.. constants.Select(constant => new ConstDeclarationSyntax(constant.Name, new ConstantSyntax(constant.Value))), .. parsed.Constants]);
        var binding = LanguageFrontend.Bind(program);
        var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding);
        return LanguageFrontend.Default.FinalizeGeneratedProgram(prepared.Program, binding).Program;
    }
}
