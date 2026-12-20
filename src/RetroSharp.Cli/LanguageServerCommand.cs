using System.Text.Json;
using RetroSharp.LanguageServer;

namespace RetroSharp.Cli;

/// <summary>
/// <c>retrosharp lsp</c>: serves the Language Server Protocol over standard input and output. <c>retrosharp lsp
/// plugin-sources [--bundled] &lt;plugin path&gt;...</c>, which the server runs in a child process, prints the source package
/// of each plugin a build with those plugins loads, and the bundled Portable2D's with <c>--bundled</c>, as JSON.
/// </summary>
internal static class LanguageServerCommand
{
    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args is ["plugin-sources", .. var plugins])
        {
            return PluginSources(plugins, stdout, stderr);
        }

        // Editors may add --clientProcessId=<n> or --clientProcessId <n> (LSP "Implementation Considerations"); it is ignored.
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--stdio" || args[i].StartsWith("--clientProcessId=", StringComparison.Ordinal))
                continue;

            try
            {
                if (args[i] == "--clientProcessId")
                {
                    CommandLineParser.NextValue(args, ref i);
                    continue;
                }
            }
            catch (ArgumentException e)
            {
                stderr.WriteLine($"{e.Message} {CommandLineParser.HelpPointer}");
                return 1;
            }

            stderr.WriteLine($"Unknown lsp option '{args[i]}'. The server speaks LSP over stdin/stdout. {CommandLineParser.HelpPointer}");
            return 1;
        }

        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        // Standard output carries the protocol; anything else written to it would corrupt a message.
        Console.SetOut(stderr);
        var server = new RetroSharpLanguageServer(input, output, CliWorkspaceHost.ForCurrentProcess(), version: ProductVersion.Current);
        return server.RunAsync().GetAwaiter().GetResult();
    }

    /// <summary>The plugins loaded as a build loads them, and their source packages printed in the registry's order.</summary>
    private static int PluginSources(string[] args, TextWriter stdout, TextWriter stderr)
    {
        // The plugins run in this process: what they write to the console goes to standard error, so that standard output
        // carries only the list.
        Console.SetOut(stderr);
        try
        {
            var registry = SdkRegistryResolver.ResolvePlugins(args.Where(arg => arg != "--bundled").ToArray(), includeHostPortable2D: args.Contains("--bundled"));
            stdout.WriteLine(JsonSerializer.Serialize(registry.Plugins.Select(plugin => new PluginSource(plugin.SourcePackage.ImportPath, plugin.SourcePackage.Source))));
            return 0;
        }
        catch (Exception exception)
        {
            stderr.WriteLine(exception.Message);
            return 1;
        }
    }
}

/// <summary>A plugin's source package, as <c>retrosharp lsp plugin-sources</c> prints it.</summary>
internal sealed record PluginSource(string ImportPath, string Source);
