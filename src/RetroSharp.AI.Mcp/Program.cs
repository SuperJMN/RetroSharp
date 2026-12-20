namespace RetroSharp.AI.Mcp;

using System.Net.Sockets;
using System.Runtime.InteropServices;
using RetroSharp.AI.Host;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var parsed = McpCliParser.Parse(args);
        if (!parsed.IsSuccess)
        {
            await Console.Error.WriteLineAsync($"Error: {parsed.Error}").ConfigureAwait(false);
            await Console.Error.WriteLineAsync(McpCliParser.UsageText).ConfigureAwait(false);
            return 2;
        }

        var options = parsed.Options!;
        if (options.ShowHelp)
        {
            await Console.Out.WriteLineAsync(McpCliParser.UsageText).ConfigureAwait(false);
            return 0;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        // What stops a service: it ends as Ctrl+C ends it.
        using var terminated = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            cts.Cancel();
        });

        try
        {
            if (options.ServeConfigurationPath is { } configurationPath)
            {
                await ServeAsync(McpServiceConfiguration.Load(configurationPath), cts.Token).ConfigureAwait(false);
                return 0;
            }

            if (options.Deploy is { } deploy)
            {
                return await DeployCommand.RunAsync(deploy, Console.Out, Console.Error, Environment.GetEnvironmentVariable, cts.Token).ConfigureAwait(false);
            }

            await using var host = AIHostBootstrap.Open(options.Connection, new AIHostRuntimeOptions { LogPrefix = "retrosharp-ai-mcp" }, Console.Error);
            var console = host.Console;

            // Validate --role eagerly before accepting stdio or background traffic.
            var handler = new McpSessionHandler(console, options.Connection.Role);
            var backgroundTask = console.RunBackgroundLoopAsync(cts.Token);
            try
            {
                using var stdin = Console.OpenStandardInput();
                using var stdout = Console.OpenStandardOutput();
                await McpStdioServer.RunAsync(stdin, stdout, handler, cts.Token).ConfigureAwait(false);
            }
            finally
            {
                await cts.CancelAsync().ConfigureAwait(false);
                await backgroundTask.ConfigureAwait(false);
            }

            return 0;
        }
        catch (AIHostException ex)
        {
            await Console.Error.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        catch (SocketException ex)
        {
            await Console.Error.WriteLineAsync($"Network error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        catch (IOException ex)
        {
            await Console.Error.WriteLineAsync($"I/O error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return 0;
        }
    }

    // Runs the service until it is cancelled: each user's registered games, and each console of the configuration, on its
    // user's catalog, with its own connection, background loop and memory directory, behind one McpHttpServer.
    private static async Task ServeAsync(McpServiceConfiguration configuration, CancellationToken cancellationToken)
    {
        var opened = new Dictionary<string, OpenedAIConsole>(StringComparer.Ordinal);
        try
        {
            var users = new List<McpServiceUser>();
            foreach (var account in configuration.Users)
            {
                var games = McpGameRegistry.Open(configuration.GamesDirectoryOf(account), Console.Error);
                foreach (var console in configuration.Consoles.Where(console => console.User == account.Name))
                {
                    opened[console.Name] = AIHostBootstrap.Open(
                        games.Catalog,
                        configuration.ConnectionOf(console),
                        new AIHostRuntimeOptions { LogPrefix = $"retrosharp-ai-mcp {console.Name}" },
                        Console.Error);
                }

                users.Add(new McpServiceUser(
                    account.Name,
                    account.Token,
                    games,
                    configuration.Consoles.Where(console => console.User == account.Name)
                        .ToDictionary(console => console.Name, console => opened[console.Name].Console)));
            }

            await using var server = new McpHttpServer(configuration.Listen, users);
            var address = await server.StartAsync(cancellationToken).ConfigureAwait(false);
            foreach (var user in users)
            {
                await Console.Error.WriteLineAsync(
                    $"[retrosharp-ai-mcp] User '{user.Name}': {user.Games.Catalog.Bundles.Count} game(s) in {user.Games.Root}, registered at {new Uri(address, "games")}.").ConfigureAwait(false);
            }

            foreach (var console in configuration.Consoles)
            {
                await Console.Error.WriteLineAsync(
                    $"[retrosharp-ai-mcp] Serving console '{console.Name}' of '{console.User}' ({console.Address}:{console.Port}) at {new Uri(address, $"consoles/{console.Name}/mcp")}.").ConfigureAwait(false);
            }

            await Task.WhenAll(opened.Values.Select(console => console.Console.RunBackgroundLoopAsync(cancellationToken))).ConfigureAwait(false);
        }
        finally
        {
            foreach (var console in opened.Values)
            {
                await console.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
