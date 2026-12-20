namespace RetroSharp.Cli;

using System.Reflection;

internal static class ProductVersion
{
    internal static string Current => typeof(CliRunner).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+', 2)[0]
        ?? throw new InvalidOperationException("RetroSharp has no product version.");
}
