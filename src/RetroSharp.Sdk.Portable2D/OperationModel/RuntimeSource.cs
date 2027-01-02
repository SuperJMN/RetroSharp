namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

/// <summary>The SDK's runtime routines written in RetroSharp, which every target compiles (<see cref="RuntimeRoutine"/>).</summary>
internal static class RuntimeSource
{
    /// <summary>The program of an embedded source file, with the constants the file leaves to its caller.</summary>
    public static ProgramSyntax Read(string file, params (string Name, int Value)[] constants)
    {
        using var source = new StreamReader(typeof(RuntimeSource).Assembly.GetManifestResourceStream(file)!);
        var declarations = string.Concat(constants.Select(constant => $"const {constant.Name} = {constant.Value};\n"));
        var parsed = new RetroSharpParser().Parse(declarations + source.ReadToEnd());
        if (parsed.IsFailure) throw parsed.Error;
        var binding = LanguageFrontend.Bind(parsed.Value);
        var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding);
        return LanguageFrontend.Default.FinalizeGeneratedProgram(prepared.Program, binding).Program;
    }
}
