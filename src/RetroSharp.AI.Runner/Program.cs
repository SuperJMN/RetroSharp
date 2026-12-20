namespace RetroSharp.AI.Runner;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var parsed = RunnerCliParser.Parse(args);
        if (!parsed.IsSuccess)
        {
            await Console.Error.WriteLineAsync($"Error: {parsed.Error}").ConfigureAwait(false);
            await Console.Error.WriteLineAsync(RunnerCliParser.UsageText).ConfigureAwait(false);
            return 2;
        }

        var options = parsed.Options!;
        if (options.ShowHelp)
        {
            await Console.Out.WriteLineAsync(RunnerCliParser.UsageText).ConfigureAwait(false);
            return 0;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            using var httpClient = new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            using var driver = LlmDriverFactory.Create(options, httpClient);
            await using var client = options.CreateClient(httpClient, Environment.GetEnvironmentVariable);
            await Console.Out.WriteLineAsync(
                $"[retrosharp-ai-runner] Playing the games the console of {client.Server} runs using {driver.ProviderName}/{driver.Model}.").ConfigureAwait(false);
            await AutonomousGameRunner.PlayAsync(client, driver, options.RunnerOptions(), Console.Out, TimeProvider.System, cts.Token).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is RunnerConfigurationException or McpServerEndedException)
        {
            await Console.Error.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return 0;
        }
    }
}
