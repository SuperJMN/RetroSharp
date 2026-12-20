namespace RetroSharp.AI.Mcp.Tests;

using System.Net;
using System.Net.Sockets;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.AI.Mcp;
using Xunit;

/// <summary>
/// <c>retrosharp-ai-mcp deploy</c> registers the game bundle beside a built ROM with the service and optionally sends the
/// ROM to a device, stopping at the first step that fails with the step and its reason (#4469). The sample's whole loop,
/// up to a console that gets the game's tools, is <c>EmberwickAISampleTests</c>'s.
/// </summary>
public sealed class DeployCommandTests : IDisposable
{
    private const string Token = "s3cret-token";

    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-ai-deploy-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public void Cli_parser_validates_the_deploy_verb_and_its_options()
    {
        var bare = McpCliParser.Parse(["deploy", "bin/game.gb"]);
        Assert.True(bare.IsSuccess);
        Assert.Equal(new McpDeployOptions("bin/game.gb"), bare.Options!.Deploy);

        var copy = McpCliParser.Parse(["deploy", "--copy-to", "handheld", "bin/game.gb"]);
        Assert.True(copy.IsSuccess);
        Assert.Equal(new McpDeployOptions("bin/game.gb", "handheld", Adb: false), copy.Options!.Deploy);

        var adb = McpCliParser.Parse(["deploy", "--adb", "/sdcard/ROMs", "bin/game.gb"]);
        Assert.True(adb.IsSuccess);
        Assert.Equal(new McpDeployOptions("bin/game.gb", "/sdcard/ROMs", Adb: true), adb.Options!.Deploy);

        Assert.True(McpCliParser.Parse(["deploy", "--help"]).Options!.ShowHelp);
        Assert.True(McpCliParser.Parse(["deploy", "-h"]).Options!.ShowHelp);

        Assert.False(McpCliParser.Parse(["deploy"]).IsSuccess);
        Assert.False(McpCliParser.Parse(["deploy", "--adb"]).IsSuccess);
        Assert.False(McpCliParser.Parse(["deploy", "--copy-to"]).IsSuccess);
        Assert.False(McpCliParser.Parse(["deploy", "--adb", "/a", "--copy-to", "/b", "game.gb"]).IsSuccess);
        Assert.False(McpCliParser.Parse(["deploy", "--copy-to", "/a", "--copy-to", "/b", "game.gb"]).IsSuccess);
        Assert.False(McpCliParser.Parse(["deploy", "--unknown", "game.gb"]).IsSuccess);
        Assert.False(McpCliParser.Parse(["deploy", "a.gb", "b.gb"]).IsSuccess);
    }

    [Fact]
    public async Task A_cancelled_deploy_stops_with_exit_one_at_its_current_step()
    {
        var (service, games) = await StartServiceAsync();
        await using var _ = service.Server;
        var rom = WriteRomWithBundle("out", "game.gb");
        var device = Directory.CreateDirectory(Path.Combine(workspace.FullName, "handheld")).FullName;

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var (regExit, _, regStderr) = await DeployAsync(
            Variables(service.Address, Token),
            new McpDeployOptions(rom, device),
            cancellationToken: cancelled.Token);
        Assert.Equal(1, regExit);
        Assert.Contains("deploy stopped at the registration: cancelled.", regStderr, StringComparison.Ordinal);
        Assert.Empty(games.Catalog.Bundles);
        Assert.Empty(Directory.EnumerateFileSystemEntries(device));

        // Cancellation during --adb stops at the device step with exit 1.
        var bin = Directory.CreateDirectory(Path.Combine(workspace.FullName, "cancel-bin")).FullName;
        File.WriteAllText(Path.Combine(bin, "adb"), "");
        var env = Variables(service.Address, Token);
        env["PATH"] = bin;
        using var deviceCancel = new CancellationTokenSource();
        var (adbExit, _, adbStderr) = await DeployAsync(
            env,
            new McpDeployOptions(rom, "/sdcard/ROMs", Adb: true),
            (_, _, token) =>
            {
                deviceCancel.Cancel();
                return Task.FromCanceled<DeployCommand.ProcessResult>(token);
            },
            isWindows: false,
            cancellationToken: deviceCancel.Token);
        Assert.Equal(1, adbExit);
        Assert.Contains("deploy stopped at the device: cancelled.", adbStderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_token_stops_deploy_at_the_registration_before_the_device()
    {
        var (service, games) = await StartServiceAsync();
        await using var _ = service.Server;
        var rom = WriteRomWithBundle("out", "game.gb");
        var device = Directory.CreateDirectory(Path.Combine(workspace.FullName, "handheld")).FullName;

        var (exit, _, stderr) = await DeployAsync(Variables(service.Address, "not-the-token"), new McpDeployOptions(rom, device));

        Assert.Equal(1, exit);
        Assert.Contains("deploy stopped at the registration: ", stderr, StringComparison.Ordinal);
        Assert.Contains("401 Unauthorized", stderr, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(device));
        Assert.Empty(games.Catalog.Bundles);
    }

    // The service's reason reaches the developer: another of the user's games, the same build under another ROM name,
    // already has the game's buildId.
    [Fact]
    public async Task A_bundle_the_service_refuses_stops_deploy_at_the_registration_with_the_services_reason()
    {
        var (service, games) = await StartServiceAsync();
        await using var _ = service.Server;
        var variables = Variables(service.Address, Token);
        var (first, _, firstStderr) = await DeployAsync(variables, new McpDeployOptions(WriteRomWithBundle("a", "game.gb")));
        Assert.True(first == 0, firstStderr);

        var (exit, _, stderr) = await DeployAsync(variables, new McpDeployOptions(WriteRomWithBundle("b", "again.gb")));

        Assert.Equal(1, exit);
        Assert.Contains("deploy stopped at the registration: the service refused the game: ", stderr, StringComparison.Ordinal);
        Assert.Contains("buildId", stderr, StringComparison.Ordinal);
        Assert.Equal("game.gb", Assert.Single(games.Catalog.Bundles).Name);
    }

    [Fact]
    public async Task A_service_that_is_not_there_stops_deploy_at_the_registration_saying_it_cannot_be_reached()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        listener.Stop();

        var (exit, _, stderr) = await DeployAsync(Variables(address, Token), new McpDeployOptions(WriteRomWithBundle("out", "game.gb")));

        Assert.Equal(1, exit);
        Assert.Contains($"deploy stopped at the registration: the service at {address} cannot be reached", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_services_address_deploy_stops_at_the_registration_naming_the_variable()
    {
        var (exit, _, stderr) = await DeployAsync(
            new Dictionary<string, string> { [DeployCommand.TokenVariable] = Token },
            new McpDeployOptions(WriteRomWithBundle("out", "game.gb")));

        Assert.Equal(1, exit);
        Assert.Contains($"deploy stopped at the registration: {DeployCommand.ServiceVariable} is not set", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_token_deploy_stops_at_the_registration_naming_the_variable()
    {
        var (exit, _, stderr) = await DeployAsync(
            new Dictionary<string, string> { [DeployCommand.ServiceVariable] = "http://127.0.0.1:8080" },
            new McpDeployOptions(WriteRomWithBundle("out", "game.gb")));

        Assert.Equal(1, exit);
        Assert.Contains($"deploy stopped at the registration: {DeployCommand.TokenVariable} is not set", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_rom_stops_deploy_at_the_registration()
    {
        var missing = Path.Combine(workspace.FullName, "missing.gb");

        var (exit, _, stderr) = await DeployAsync(new Dictionary<string, string>(), new McpDeployOptions(missing));

        Assert.Equal(1, exit);
        Assert.Contains($"deploy stopped at the registration: ROM '{missing}' does not exist.", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rom_without_an_ai_bundle_stops_deploy_at_the_registration()
    {
        var rom = Path.Combine(workspace.FullName, "plain.gb");
        File.WriteAllBytes(rom, [0x00]);

        var (exit, _, stderr) = await DeployAsync(new Dictionary<string, string>(), new McpDeployOptions(rom));

        Assert.Equal(1, exit);
        Assert.Contains("deploy stopped at the registration: ", stderr, StringComparison.Ordinal);
        Assert.Contains($"holds no {AIGameBundle.ManifestFileName}", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_folder_that_is_not_there_stops_deploy_at_the_device_after_the_registration()
    {
        var (service, games) = await StartServiceAsync();
        await using var _ = service.Server;
        var device = Path.Combine(workspace.FullName, "no-handheld");

        var (exit, _, stderr) = await DeployAsync(Variables(service.Address, Token), new McpDeployOptions(WriteRomWithBundle("out", "game.gb"), device));

        Assert.Equal(1, exit);
        Assert.Contains($"deploy stopped at the device: the folder '{device}' does not exist", stderr, StringComparison.Ordinal);
        Assert.Single(games.Catalog.Bundles);
    }

    [Fact]
    public async Task Adb_pushes_the_rom_to_the_android_folder_and_reports_missing_or_failing_adb()
    {
        var (service, _) = await StartServiceAsync();
        await using var _ = service.Server;
        var rom = WriteRomWithBundle("out", "game.gb");

        // Missing adb on PATH stops at the device step.
        var missingEnv = Variables(service.Address, Token);
        missingEnv["PATH"] = "";
        var (missingExit, _, missingStderr) = await DeployAsync(missingEnv, new McpDeployOptions(rom, "/sdcard/ROMs", Adb: true));
        Assert.Equal(1, missingExit);
        Assert.Contains("deploy stopped at the device: adb is not on PATH", missingStderr, StringComparison.Ordinal);

        // Create a fake adb binary on PATH and verify both failure and success paths.
        var bin = Directory.CreateDirectory(Path.Combine(workspace.FullName, "bin")).FullName;
        var adbPath = Path.Combine(bin, "adb");
        File.WriteAllText(adbPath, "");
        var env = Variables(service.Address, Token);
        env["PATH"] = bin;

        var (failExit, _, failStderr) = await DeployAsync(
            env,
            new McpDeployOptions(rom, "/sdcard/ROMs/", Adb: true),
            (_, _, _) => Task.FromResult(new DeployCommand.ProcessResult(1, "no devices/emulators found")),
            isWindows: false);
        Assert.Equal(1, failExit);
        Assert.Contains("deploy stopped at the device: adb push game.gb /sdcard/ROMs/game.gb failed: no devices/emulators found", failStderr, StringComparison.Ordinal);

        string? invokedExecutable = null;
        string[]? invokedArgs = null;
        var (okExit, okStdout, okStderr) = await DeployAsync(
            env,
            new McpDeployOptions(rom, "/sdcard/ROMs/", Adb: true),
            (exe, args, _) =>
            {
                invokedExecutable = exe;
                invokedArgs = args;
                return Task.FromResult(new DeployCommand.ProcessResult(0, ""));
            },
            isWindows: false);
        Assert.True(okExit == 0, okStderr);
        Assert.Equal(adbPath, invokedExecutable);
        Assert.Equal<string[]>(["push", rom, "/sdcard/ROMs/game.gb"], invokedArgs);
        Assert.Contains("Sent game.gb to /sdcard/ROMs/game.gb on the Android device.", okStdout, StringComparison.Ordinal);
    }

    private string WriteRomWithBundle(string folder, string fileName, byte[]? romBytes = null)
    {
        var directory = Directory.CreateDirectory(Path.Combine(workspace.FullName, folder)).FullName;
        var rom = Path.Combine(directory, fileName);
        File.WriteAllBytes(rom, romBytes ?? [0x00, 0x01, 0x02]);
        var bundleDirectory = Directory.CreateDirectory(Path.Combine(rom + AIGameBundle.CatalogSuffix, fileName)).FullName;
        TestFixtures.WriteFullGame(bundleDirectory);
        return rom;
    }

    private async Task<((McpHttpServer Server, Uri Address) Service, McpGameRegistry Games)> StartServiceAsync()
    {
        var games = McpGameRegistry.Open(Path.Combine(workspace.FullName, "data", "owner", "games"), TextWriter.Null);
        var server = new McpHttpServer(
            new IPEndPoint(IPAddress.Loopback, 0),
            [new McpServiceUser("owner", Token, games, new Dictionary<string, AIConsole>())]);
        return ((server, await server.StartAsync()), games);
    }

    private static Dictionary<string, string> Variables(Uri service, string token) => new()
    {
        [DeployCommand.ServiceVariable] = service.ToString(),
        [DeployCommand.TokenVariable] = token,
    };

    private static async Task<(int Exit, string Stdout, string Stderr)> DeployAsync(
        IReadOnlyDictionary<string, string> variables,
        McpDeployOptions options,
        Func<string, string[], CancellationToken, Task<DeployCommand.ProcessResult>>? runProcess = null,
        bool? isWindows = null,
        CancellationToken cancellationToken = default)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await DeployCommand.RunAsync(
            options,
            stdout,
            stderr,
            name => variables.GetValueOrDefault(name),
            runProcess,
            isWindows,
            cancellationToken);
        return (exit, stdout.ToString(), stderr.ToString());
    }
}
