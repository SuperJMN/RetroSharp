namespace RetroSharp.Cli;

using System.Reflection;
using RetroSharp.Core;

internal static class ProductVersion
{
    internal static string Current => Of(typeof(CliRunner).Assembly);

    internal static string Of(Assembly assembly) => assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+', 2)[0]
        ?? throw new InternalCompilerError($"The bundled assembly '{assembly.GetName().Name}' has no product version.");
}
