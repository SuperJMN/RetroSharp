namespace RetroSharp.AI.Mcp;

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using RetroSharp.AI.Host;

/// <summary>
/// <c>retrosharp-ai-mcp deploy [--adb &lt;folder&gt; | --copy-to &lt;folder&gt;] &lt;rom&gt;</c>:
/// loads the AI game bundle written beside the built ROM (<see cref="AIGameBundle.BesideRom"/>), registers it with the
/// AI service as the game named after the ROM (<c>PUT /games/&lt;name&gt;</c>), and optionally sends the ROM to a folder
/// or to a folder of the Android device adb reaches. It stops at the first step that fails, saying which and why. The
/// service's URL and its user's token come from the environment, never from the command line, so the token shows in no
/// process list.
/// </summary>
public static class DeployCommand
{
    /// <summary>The variable that holds the service's URL, such as <c>http://192.168.1.10:8080</c>.</summary>
    public const string ServiceVariable = "RETROSHARP_AI_SERVICE";

    /// <summary>The variable that holds the user's token, as the runner and the companion clients read it.</summary>
    public const string TokenVariable = "RETROSHARP_AI_MCP_TOKEN";

    /// <summary>A finished external process: its exit code and what it wrote (stderr, or stdout when stderr is empty).</summary>
    public sealed record ProcessResult(int ExitCode, string Output);

    /// <summary>Why a step stopped, as the developer reads it.</summary>
    private sealed class StepFailed(string step, string reason) : Exception($"deploy stopped at the {step}: {reason}");

    public static Task<int> RunAsync(
        McpDeployOptions options,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, string?> environment,
        CancellationToken cancellationToken = default) =>
        RunAsync(options, stdout, stderr, environment, runProcess: null, isWindows: null, cancellationToken);

    public static async Task<int> RunAsync(
        McpDeployOptions options,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, string?> environment,
        Func<string, string[], CancellationToken, Task<ProcessResult>>? runProcess,
        bool? isWindows = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(environment);

        try
        {
            await RegisterAsync(options.RomPath, stdout, environment, cancellationToken).ConfigureAwait(false);
            if (options.DeviceFolder is not null)
            {
                await SendAsync(
                    options.RomPath,
                    options.DeviceFolder,
                    options.Adb,
                    stdout,
                    environment,
                    runProcess ?? StartProcessAsync,
                    isWindows ?? OperatingSystem.IsWindows(),
                    cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }
        catch (StepFailed failed)
        {
            await stderr.WriteLineAsync(failed.Message).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task RegisterAsync(
        string rom,
        TextWriter stdout,
        Func<string, string?> environment,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(rom))
        {
            throw new StepFailed("registration", $"ROM '{rom}' does not exist.");
        }

        AIGameBundle bundle;
        try
        {
            bundle = AIGameBundle.BesideRom(rom);
        }
        catch (AIHostException ex)
        {
            throw new StepFailed("registration", ex.Message);
        }

        var service = Variable(environment, ServiceVariable, "the service's URL, such as http://192.168.1.10:8080");
        var token = Variable(environment, TokenVariable, "your user's token, the content of its tokenFile in the service's configuration");
        if (!Uri.TryCreate(service.EndsWith('/') ? service : service + "/", UriKind.Absolute, out var root) || root.Scheme is not ("http" or "https"))
        {
            throw new StepFailed("registration", $"{ServiceVariable} is '{service}', which is not an http URL such as http://192.168.1.10:8080.");
        }

        var name = Path.GetFileName(rom);
        using var archive = new MemoryStream();
        ZipFile.CreateFromDirectory(bundle.Root, archive);
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(root, "games/" + Uri.EscapeDataString(name)))
        {
            Content = new ByteArrayContent(archive.ToArray()) { Headers = { ContentType = new MediaTypeHeaderValue("application/zip") } },
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var http = new HttpClient();
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new StepFailed("registration", "cancelled.");
        }
        catch (HttpRequestException ex)
        {
            throw new StepFailed("registration", $"the service at {root} cannot be reached: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            throw new StepFailed("registration", $"the service at {root} did not answer within {http.Timeout.TotalSeconds:0} s.");
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    await stdout.WriteLineAsync($"Registered {name} with the service at {root}.").ConfigureAwait(false);
                    return;
                case HttpStatusCode.Unauthorized:
                    throw new StepFailed("registration", $"the service at {root} answered 401 Unauthorized: {TokenVariable} holds no user's token of it.");
                case HttpStatusCode.BadRequest when await RefusalAsync(response, cancellationToken).ConfigureAwait(false) is { } reason:
                    throw new StepFailed("registration", $"the service refused the game: {reason}");
                default:
                    throw new StepFailed("registration", $"the service at {root} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            }
        }
    }

    // The service's reason for refusing a game: the "error" of its answer, which is JSON.
    private static async Task<string?> RefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var answer = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return answer.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new StepFailed("registration", "cancelled.");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Variable(Func<string, string?> environment, string name, string what) =>
        environment(name)?.Trim() is { Length: > 0 } value
            ? value
            : throw new StepFailed("registration", $"{name} is not set: set it to {what}.");

    private static async Task SendAsync(
        string rom,
        string folder,
        bool adb,
        TextWriter stdout,
        Func<string, string?> environment,
        Func<string, string[], CancellationToken, Task<ProcessResult>> runProcess,
        bool isWindows,
        CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(rom);
        if (adb)
        {
            var destination = folder.TrimEnd('/') + "/" + name;
            var executable = FindOnPath("adb", environment, isWindows)
                ?? throw new StepFailed("device", "adb is not on PATH: install Android's platform-tools and put adb on PATH.");
            ProcessResult pushed;
            try
            {
                pushed = await runProcess(executable, ["push", rom, destination], cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new StepFailed("device", "cancelled.");
            }

            if (pushed.ExitCode != 0)
            {
                throw new StepFailed("device", $"adb push {name} {destination} failed: {pushed.Output}");
            }

            await stdout.WriteLineAsync($"Sent {name} to {destination} on the Android device.").ConfigureAwait(false);
            return;
        }

        if (!Directory.Exists(folder))
        {
            throw new StepFailed("device", $"the folder '{folder}' does not exist.");
        }

        var copy = Path.Combine(folder, name);
        if (Path.GetFullPath(copy) == Path.GetFullPath(rom))
        {
            await stdout.WriteLineAsync($"{name} is already in {folder}.").ConfigureAwait(false);
            return;
        }

        try
        {
            File.Copy(rom, copy, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StepFailed("device", $"'{copy}' cannot be written: {ex.Message}");
        }

        await stdout.WriteLineAsync($"Sent {name} to {copy}.").ConfigureAwait(false);
    }

    private static string? FindOnPath(string executable, Func<string, string?> environment, bool isWindows)
    {
        var names = isWindows
            ? (environment("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(ext => executable + ext).ToArray()
            : [executable];
        return (environment("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(directory => names.Select(name => Path.Combine(directory, name)))
            .FirstOrDefault(File.Exists);
    }

    private static async Task<ProcessResult> StartProcessAsync(string file, string[] arguments, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(info)!;
            process.StandardInput.Close();
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                throw;
            }

            var error = (await errorTask.ConfigureAwait(false)).Trim();
            var output = (await outputTask.ConfigureAwait(false)).Trim();
            return new ProcessResult(process.ExitCode, error.Length > 0 ? error : output);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new ProcessResult(127, "");
        }
    }
}
