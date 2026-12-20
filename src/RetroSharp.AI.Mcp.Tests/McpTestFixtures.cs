namespace RetroSharp.AI.Mcp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.AI.Mcp;

internal static class McpTestFixtures
{
    public static AIManifest LoadManifest(
        bool includeDialogue = true,
        bool includeBark = true,
        bool includeCollidingActor = false,
        bool includeDuplicateSimpleNameActor = false,
        bool includeReservedNameCollisionActor = false)
    {
        var extraActors = new StringBuilder();
        if (includeCollidingActor)
        {
            extraActors.Append("""
              ,
              {
                "name": "Companion",
                "qualifiedName": "Extra.Companion",
                "contextType": "GameContext",
                "tools": [
                  {
                    "actionId": 4,
                    "name": "MoveTo",
                    "argsSize": 1,
                    "parameters": [
                      { "name": "slot", "type": "u8", "wireType": "u8", "offset": 0, "size": 1 }
                    ]
                  }
                ]
              }
              """);
        }

        if (includeDuplicateSimpleNameActor)
        {
            extraActors.Append("""
              ,
              {
                "name": "CompanionActions",
                "qualifiedName": "Other.CompanionActions",
                "contextType": "GameContext",
                "tools": [
                  {
                    "actionId": 5,
                    "name": "Wave",
                    "argsSize": 0,
                    "parameters": []
                  }
                ]
              }
              """);
        }

        if (includeReservedNameCollisionActor)
        {
            extraActors.Append("""
              ,
              {
                "name": "Memory",
                "qualifiedName": "Game.Memory",
                "contextType": "GameContext",
                "tools": [
                  {
                    "actionId": 6,
                    "name": "Add",
                    "argsSize": 0,
                    "parameters": []
                  }
                ]
              },
              {
                "name": "DialogueActions",
                "qualifiedName": "Ember.DialogueActions",
                "contextType": "GameContext",
                "tools": [
                  {
                    "actionId": 7,
                    "name": "Reply",
                    "argsSize": 0,
                    "parameters": []
                  }
                ]
              }
              """);
        }

        return TestFixtures.LoadEmberManifest(includeDialogue, includeBark, extraActors.ToString());
    }

    public static string CreateTempAssetsDir() => TestFixtures.CreateTempEmberAssetsDir();

    public static async Task<List<JsonObject>> RunStdioBatchAsync(
        McpSessionHandler handler,
        params string[] requestLines)
    {
        var inputBytes = Encoding.UTF8.GetBytes(string.Join("\n", requestLines) + "\n");
        using var input = new MemoryStream(inputBytes);
        using var output = new MemoryStream();
        await McpStdioServer.RunAsync(input, output, handler);

        var text = Encoding.UTF8.GetString(output.ToArray());
        var responses = new List<JsonObject>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            responses.Add(JsonNode.Parse(trimmed)!.AsObject());
        }

        return responses;
    }

    public static string Request(int id, string method, JsonObject? parameters = null)
    {
        var obj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };
        if (parameters is not null)
        {
            obj["params"] = parameters;
        }

        return obj.ToJsonString();
    }

    public static string Notification(string method, JsonObject? parameters = null)
    {
        var obj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        };
        if (parameters is not null)
        {
            obj["params"] = parameters;
        }

        return obj.ToJsonString();
    }
}

// A clock whose delays last until they are cancelled: a wait on it stays pending until its request is cancelled.
internal sealed class BlockingDelayClock(TaskCompletionSource enteredDelay, TaskCompletionSource cancelObserved) : IAIHostClock
{
    public DateTimeOffset UtcNow => new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    public async ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        enteredDelay.TrySetResult();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = cancellationToken.Register(() =>
        {
            cancelObserved.TrySetResult();
            tcs.TrySetCanceled(cancellationToken);
        });
        await tcs.Task.ConfigureAwait(false);
    }
}
