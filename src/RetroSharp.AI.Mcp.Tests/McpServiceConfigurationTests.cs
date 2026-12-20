namespace RetroSharp.AI.Mcp.Tests;

using System.Net;
using RetroSharp.AI.Host;
using RetroSharp.AI.Mcp;
using Xunit;

// The configuration file of 'retrosharp-ai-mcp serve' (#4394): its users, each with the token of its calls, and its
// consoles, each playing one user's games (#4429).
public sealed class McpServiceConfigurationTests
{
    private const string Users =
        """
        "users": [
            { "name": "owner", "tokenFile": "owner.token" },
            { "name": "guest", "tokenFile": "guest.token" }
          ],
        """;

    private const string Consoles =
        """
        "consoles": [
            { "name": "handheld", "user": "owner", "address": "192.168.1.40" },
            { "name": "pc", "user": "guest", "address": "127.0.0.1", "port": 55356, "framePort": 55400 }
          ]
        """;

    private static string Service(string users = Users, string consoles = Consoles, string listen = "0.0.0.0:8080") =>
        $$"""
        {
          // Where the service listens.
          "listen": "{{listen}}",
          "data": "state",
          {{users}}
          {{consoles}}
        }
        """;

    [Fact]
    public void The_file_gives_the_listen_address_each_users_token_and_games_and_each_consoles_user_and_memory_directory()
    {
        using var directory = new TempDirectory();
        File.WriteAllText(directory.File("owner.token"), "  s3cret-of-owner\n");
        File.WriteAllText(directory.File("guest.token"), "s3cret-of-guest");
        var path = directory.File("service.json");
        File.WriteAllText(path, Service());

        var configuration = McpServiceConfiguration.Load(path);

        Assert.Equal(new IPEndPoint(IPAddress.Any, 8080), configuration.Listen);
        Assert.Equal(directory.File("state"), configuration.DataDirectory);
        Assert.Equal([new McpServiceAccount("owner", "s3cret-of-owner"), new McpServiceAccount("guest", "s3cret-of-guest")], configuration.Users);
        Assert.Equal(Path.Combine(directory.File("state"), "guest", "games"), configuration.GamesDirectoryOf(configuration.Users[1]));
        Assert.Equal(
            [new McpServiceConsole("handheld", "owner", "192.168.1.40", 55355), new McpServiceConsole("pc", "guest", "127.0.0.1", 55356, 55400)],
            configuration.Consoles);
        var pc = configuration.ConnectionOf(configuration.Consoles[1]);
        Assert.Equal(("127.0.0.1", 55356, 55400), (pc.Host, pc.Port, pc.FramePort));
        Assert.Null(configuration.ConnectionOf(configuration.Consoles[0]).FramePort);
        Assert.Equal(Path.Combine(directory.File("state"), "guest", "memory", "pc"), pc.MemoryDirectory);
        Assert.Equal(Path.Combine(directory.File("state"), "owner", "memory", "handheld"), configuration.ConnectionOf(configuration.Consoles[0]).MemoryDirectory);
    }

    // #4396: the Kubernetes manifests run the service on deploy/ai/kubernetes/service.json, with each user's token file
    // projected beside it from the Secret retrosharp-ai-users, whose key owner.token the file names.
    [Fact]
    public void The_configuration_the_Kubernetes_manifests_ship_is_one_the_service_accepts_with_the_token_file_beside_it()
    {
        using var directory = new TempDirectory();
        var path = directory.File("service.json");
        File.Copy(TestRepository.File("deploy/ai/kubernetes/service.json"), path);
        File.WriteAllText(directory.File("owner.token"), "s3cret-of-owner");

        var configuration = McpServiceConfiguration.Load(path);

        Assert.Equal([new McpServiceAccount("owner", "s3cret-of-owner")], configuration.Users);
    }

    [Fact]
    public async Task Serve_does_not_start_when_a_users_token_file_is_empty_or_missing()
    {
        using var directory = new TempDirectory();
        File.WriteAllText(directory.File("owner.token"), "s3cret-of-owner");
        var path = directory.File("service.json");
        File.WriteAllText(path, Service());

        var missing = Assert.Throws<AIConfigurationException>(() => McpServiceConfiguration.Load(path));
        Assert.Contains($"the token file '{directory.File("guest.token")}' of user 'guest' does not exist", missing.Message, StringComparison.Ordinal);
        Assert.Equal(1, await Program.Main(["serve", path]));

        File.WriteAllText(directory.File("guest.token"), "\n");
        var empty = Assert.Throws<AIConfigurationException>(() => McpServiceConfiguration.Load(path));
        Assert.Contains("of user 'guest' is empty", empty.Message, StringComparison.Ordinal);
        Assert.Equal(1, await Program.Main(["serve", path]));
        Assert.Equal(1, await Program.Main(["serve", directory.File("nowhere.json")]));
    }

    [Theory]
    [InlineData("\"listen\": \"0.0.0.0:8080\"", "\"listen\": \"localhost\"", "'listen'")]
    [InlineData("\"listen\": \"0.0.0.0:8080\"", "\"listen\": \"0.0.0.0\"", "'listen'")]
    [InlineData("\"data\": \"state\",", "", "'data'")]
    [InlineData("\"data\": \"state\",", "\"data\": \"state\", \"catalog\": \"games\",", "catalog")]
    [InlineData(Users, "\"users\": [],", "'users'")]
    [InlineData("\"name\": \"guest\"", "\"name\": \"owner\"", "two users are named 'owner'")]
    [InlineData("\"name\": \"guest\"", "\"name\": \"a guest\"", "a user's 'name'")]
    [InlineData(", \"tokenFile\": \"guest.token\"", "", "user 'guest' needs a 'tokenFile'")]
    [InlineData("\"guest.token\"", "\"owner.token\"", "users 'owner' and 'guest' have the same token")]
    [InlineData("\"user\": \"guest\"", "\"user\": \"stranger\"", "console 'pc' needs as 'user' one of the users")]
    [InlineData("\"user\": \"guest\", ", "", "console 'pc' needs as 'user'")]
    [InlineData("\"name\": \"pc\"", "\"name\": \"handheld\"", "two consoles are named 'handheld'")]
    [InlineData("\"name\": \"pc\"", "\"name\": \"my pc/..\"", "a console's 'name'")]
    [InlineData("\"address\": \"127.0.0.1\", ", "", "'address'")]
    [InlineData("\"address\": \"192.168.1.40\"", "\"address\": \"handheld.local\"", "console 'handheld' needs as 'address' the IP address")]
    [InlineData("\"port\": 55356", "\"port\": 70000", "70000")]
    [InlineData("\"framePort\": 55400", "\"framePort\": 0", "console 'pc' has the frame port 0; expected 1 to 65535")]
    [InlineData("\"framePort\": 55400", "\"framePort\": 8080", "console 'pc' has the frame port 8080, which the service or another console listens on")]
    [InlineData("\"address\": \"192.168.1.40\"", "\"address\": \"192.168.1.40\", \"framePort\": 55400", "console 'pc' has the frame port 55400, which the service or another console listens on")]
    [InlineData(Consoles, "\"consoles\": []", "'consoles'")]
    public void A_file_that_does_not_describe_a_service_is_refused_saying_what_is_wrong(string valid, string given, string says)
    {
        using var directory = new TempDirectory();
        File.WriteAllText(directory.File("owner.token"), "s3cret-of-owner");
        File.WriteAllText(directory.File("guest.token"), "s3cret-of-guest");
        var path = directory.File("service.json");
        var text = Service();
        Assert.Contains(valid, text, StringComparison.Ordinal);
        File.WriteAllText(path, text.Replace(valid, given, StringComparison.Ordinal));

        var refused = Assert.Throws<AIConfigurationException>(() => McpServiceConfiguration.Load(path));

        Assert.Contains(says, refused.Message, StringComparison.Ordinal);
        Assert.Contains(path, refused.Message, StringComparison.Ordinal);
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("retrosharp-ai-service-");

        public string File(string name) => Path.Combine(directory.FullName, name);

        public void Dispose() => directory.Delete(recursive: true);
    }
}
