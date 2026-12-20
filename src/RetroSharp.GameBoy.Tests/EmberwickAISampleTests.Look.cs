namespace RetroSharp.GameBoy.Tests;

using System.Buffers.Binary;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Runner;
using RetroSharp.AI.Runner.Tests;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The <c>look</c> tool (#4460): an MCP client of the service's console endpoint asks for a picture of the screen, and
/// gets the host's view of it (#4459) as MCP image content with a caption of what the host knows about it.
/// </summary>
public sealed partial class EmberwickAISampleTests
{
    // The Tree scene of #4457: the hero below a tree, facing it.
    [Fact]
    public async Task Look_gives_the_hosts_view_of_the_screen_and_a_caption_of_where_the_hero_stands_and_what_he_faces()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-look-");
        try
        {
            var session = Session.Start();
            var (served, service) = Serve(session, work, session.BusTransport);
            await using var console = served;
            await using var server = service;
            using var client = await McpHttpClient.OpenAsync(await server.StartAsync(), "handheld", ServiceToken, role: "CompanionActions");
            session.Place(216, 192, "Up");
            session.Step(180);
            var player = (await client.ReadResourceAsync("game://state"))["resources"]!["player"]!;

            var look = await LookAsync(client, []);
            var view = (await AIScreen.LookAsync(new AIGameSession(session.Manifest, session.BusTransport))).View!;

            Assert.Equal(view.Zoom(2).ToPng(), look.Png);
            var hero = look.Caption["hero"]!;
            Assert.Equal(
                (player["body"]!["x"]!.GetValue<int>(), player["body"]!["y"]!.GetValue<int>(), player["facing"]!.GetValue<string>()),
                (hero["x"]!.GetValue<int>(), hero["y"]!.GetValue<int>(), hero["facing"]!.GetValue<string>()));
            Assert.Equal((216, 192, "Up"), (hero["x"]!.GetValue<int>(), hero["y"]!.GetValue<int>(), hero["facing"]!.GetValue<string>()));
            var (heroX, heroY) = view.Zoom(2).Locate(216, 192);
            Assert.Equal((heroX, heroY), (hero["inPicture"]!["x"]!.GetValue<int>(), hero["inPicture"]!["y"]!.GetValue<int>()));
            // What lies in front of him is the map cell above the centre of his body, (224, 200): the tree's cell at (224, 176),
            // 16 pixels a side, boxed in the picture's pixels.
            var (aheadX, aheadY) = view.Zoom(2).Locate(224, 176);
            Assert.Equal(("tree", (aheadX, aheadY, 32, 32)), Ahead(look.Caption));
            // The tree's box, in the picture's pixels, ends where the hero's 16x16 sprite begins, right above him, and spans it.
            var trees = look.Caption["terrain"]!.AsArray().Single(entry => entry!["class"]!.GetValue<string>() == "tree")!["inPicture"]!.AsArray();
            Assert.Contains(trees, box =>
                box!["y"]!.GetValue<int>() + box["height"]!.GetValue<int>() == heroY
                && box["x"]!.GetValue<int>() <= heroX
                && heroX + 32 <= box["x"]!.GetValue<int>() + box["width"]!.GetValue<int>());
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // The three forms at their sizes, and a point off the player's screen refused, one of the room past the screen's edge;
    // Lyra once she stands in another room is seen there, in her room drawn from its map (#4464).
    [Fact]
    public async Task Look_shows_the_screen_a_window_around_a_point_or_a_closeup_and_refuses_a_point_off_the_screen()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-look-");
        try
        {
            var session = Session.Start();
            var (served, service) = Serve(session, work, session.BusTransport);
            await using var console = served;
            await using var server = service;
            using var client = await McpHttpClient.OpenAsync(await server.StartAsync(), "handheld", ServiceToken, role: "CompanionActions");
            session.Place(216, 192, "Up");
            session.Step(180);

            var screen = await LookAsync(client, []);
            var around = await LookAsync(client, new JsonObject { ["view"] = "around" });
            var position = await LookAsync(client, new JsonObject { ["view"] = "around", ["x"] = 200, ["y"] = 220 });
            var closeup = await LookAsync(client, new JsonObject { ["view"] = "closeup", ["of"] = "companion" });
            var offScreen = await LookAsync(client, new JsonObject { ["view"] = "around", ["x"] = 216 + 400, ["y"] = 192 });
            await client.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "Hall", ["targetX"] = 120, ["targetY"] = 64 });
            var elsewhere = await LookAsync(client, new JsonObject { ["view"] = "closeup", ["of"] = "companion" });
            // The Grass scene: no class names the cell in front of him, and the caption gives where that cell lies alone.
            session.Place(514, 100, "Right");
            session.Step(180);
            var grass = await LookAsync(client, []);

            Assert.Equal((320, 288), Size(screen.Png!));
            Assert.Equal((256, 256), Size(around.Png!));
            Assert.Equal((256, 256), Size(closeup.Png!));
            Assert.Equal((64, 64, 4), Area(around.Caption));
            Assert.Equal((32, 32, 8), Area(closeup.Caption));
            // A window is centred on its point: the centre of the hero's 16x16 body, (224, 200), or the position given.
            Assert.Equal((192, 168), Corner(around.Caption));
            Assert.Equal((168, 188), Corner(position.Caption));
            // The tree's cell in front of the hero, (224, 176) to (240, 192), lies across the corner of that window, which
            // spans (168, 188) to (232, 252): its box is the 8 by 4 pixels of it the window shows, at 4x.
            Assert.Equal(("tree", (224, 0, 32, 16)), Ahead(position.Caption));
            Assert.NotNull(closeup.Caption["companion"]!["inPicture"]);
            Assert.True(offScreen.IsError, offScreen.Caption.ToJsonString());
            Assert.Contains("is not on the player's screen", offScreen.Caption["error"]!.GetValue<string>());
            Assert.False(elsewhere.IsError, elsewhere.Caption.ToJsonString());
            Assert.Equal(("screen", "map", "Hall"), (screen.Caption["source"]!.GetValue<string>(), elsewhere.Caption["source"]!.GetValue<string>(), elsewhere.Caption["room"]!.GetValue<string>()));
            Assert.Equal((256, 256), Size(elsewhere.Png!));
            Assert.Equal((104, 48, 32, 32, 8), (Corner(elsewhere.Caption).X, Corner(elsewhere.Caption).Y, Area(elsewhere.Caption).Width, Area(elsewhere.Caption).Height, Area(elsewhere.Caption).Scale));
            Assert.Equal((128, 128), (elsewhere.Caption["companion"]!["inPicture"]!["x"]!.GetValue<int>(), elsewhere.Caption["companion"]!["inPicture"]!["y"]!.GetValue<int>()));
            Assert.Equal((514, 100), (grass.Caption["hero"]!["x"]!.GetValue<int>(), grass.Caption["hero"]!["y"]!.GetValue<int>()));
            // The cell right of the centre of his body, (522, 108), is the one at (528, 96).
            Assert.Equal((string.Empty, ((528 - Corner(grass.Caption).X) * 2, (96 - Corner(grass.Caption).Y) * 2, 32, 32)), Ahead(grass.Caption));
        }
        finally
        {
            work.Delete(recursive: true);
        }

        static (int Width, int Height) Size(byte[] png) =>
            (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

        static (int X, int Y) Corner(JsonObject caption) => (caption["area"]!["x"]!.GetValue<int>(), caption["area"]!["y"]!.GetValue<int>());

        static (int Width, int Height, int Scale) Area(JsonObject caption) =>
            (caption["area"]!["width"]!.GetValue<int>(), caption["area"]!["height"]!.GetValue<int>(), caption["scale"]!.GetValue<int>());
    }

    // The hall, where a bat flies and a turret shoots (#4463): the caption names each live foe as the game does, the case
    // of the exposed `foes` its slot holds, at the place game://state gives it, mapped into the picture; a slot with no
    // live foe is not listed, nor is the boss, who is in no slot of this room. A close-up keeps the names and places the
    // foes it shows.
    [Fact]
    public async Task Look_names_the_live_actors_the_game_exposes_at_their_places_in_the_picture()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-look-");
        try
        {
            var session = Session.Start();
            var (served, service) = Serve(session, work, session.BusTransport);
            await using var console = served;
            await using var server = service;
            using var client = await McpHttpClient.OpenAsync(await server.StartAsync(), "handheld", ServiceToken, role: "CompanionActions");
            // Through the doors, as #4457 says: up into the cave mouth, then left out of the entry into WestHall.
            session.Place(320, 56, "Up");
            session.Hold("up", 60, allowTransition: true);
            session.Place(32, 112, "Left");
            session.Hold("left", 60, allowTransition: true);
            session.Place(48, 80, "Right");
            session.Step(180, keepUnhurt: true);
            var resources = (await client.ReadResourceAsync("game://state"))["resources"]!;
            Assert.Equal("WestHall", resources["telemetry"]!["room"]!.GetValue<string>());

            var look = await LookAsync(client, []);
            var closeup = await LookAsync(client, new JsonObject { ["view"] = "closeup" });

            var view = (await AIScreen.LookAsync(new AIGameSession(session.Manifest, session.BusTransport))).View!.Zoom(2);
            var slots = resources["foes"]!["slots"]!.AsArray();
            var live = slots
                .Select((foe, slot) => (Slot: slot, Case: foe!["case"]!.GetValue<string>(), Value: foe["value"]!))
                .Where(foe => foe.Value["live"]!.GetValue<bool>())
                .Select(foe =>
                {
                    var (x, y) = (foe.Value["body"]!["x"]!.GetValue<int>(), foe.Value["body"]!["y"]!.GetValue<int>());
                    var (column, row) = view.Locate(x, y);
                    var shown = column >= 0 && row >= 0 && column < view.Width && row < view.Height;
                    return $"{foe.Case} foes[{foe.Slot}] ({x}, {y}) " + (shown ? $"at ({column}, {row})" : "off the picture");
                })
                .ToList();
            var actors = look.Caption["actors"]!.AsArray().Select(Described).ToList();
            Assert.Equal(live, actors);
            Assert.Contains(actors, actor => actor.StartsWith("Turret ", StringComparison.Ordinal) && actor.Contains(" at (", StringComparison.Ordinal));
            Assert.Contains(actors, actor => actor.StartsWith("Bat ", StringComparison.Ordinal) && actor.Contains(" at (", StringComparison.Ordinal));
            // The place the caption gives is where the console draws the foe: the sprite table holds a sprite whose
            // top-left corner is that pixel of the screen, half the picture's at 2x. The table is the last frame's, drawn
            // before the game's step that the state shows: the turret stands still, and the bat flew one pixel since.
            var table = (await session.BusTransport.ReadBusAsync([new AIBusRange(0xFE00, 160)])).Ranges.Single();
            var sprites = Enumerable.Range(0, 40).Select(entry => (X: table[(entry * 4) + 1] - 8, Y: table[entry * 4] - 16)).ToList();
            Assert.All(
                look.Caption["actors"]!.AsArray().Where(actor => actor!["inPicture"] is not null),
                actor =>
                {
                    var (x, y) = (actor!["inPicture"]!["x"]!.GetValue<int>() / 2, actor["inPicture"]!["y"]!.GetValue<int>() / 2);
                    var flown = actor["name"]!.GetValue<string>() == "Bat" ? 1 : 0;
                    Assert.Contains(sprites, sprite => Math.Abs(sprite.X - x) <= flown && Math.Abs(sprite.Y - y) <= flown);
                });
            Assert.True(live.Count < slots.Count, "Every slot of the hall's foes is live: the scene no longer shows that an empty slot is left out.");
            Assert.False(resources["boss"]!["slots"]![0]!["live"]!.GetValue<bool>());
            // The close-up shows 32 by 32 of the room's pixels around the hero: the same foes, each placed in it or not.
            var near = closeup.Caption["actors"]!.AsArray();
            Assert.Equal(actors.Select(actor => actor[..actor.IndexOf(") ", StringComparison.Ordinal)]), near.Select(actor => Described(actor)[..Described(actor).IndexOf(") ", StringComparison.Ordinal)]));
            var (left, top) = (closeup.Caption["area"]!["x"]!.GetValue<int>(), closeup.Caption["area"]!["y"]!.GetValue<int>());
            Assert.All(near, actor =>
            {
                var (x, y) = (actor!["x"]!.GetValue<int>() - left, actor["y"]!.GetValue<int>() - top);
                Assert.Equal(
                    x is >= 0 and < 32 && y is >= 0 and < 32 ? (x * 8, y * 8) : ((int, int)?)null,
                    actor["inPicture"] is { } at ? (at["x"]!.GetValue<int>(), at["y"]!.GetValue<int>()) : null);
            });
        }
        finally
        {
            work.Delete(recursive: true);
        }

        static string Described(JsonNode? actor) =>
            $"{actor!["name"]!.GetValue<string>()} {actor["resource"]!.GetValue<string>()}[{actor["slot"]!.GetValue<int>()}] ({actor["x"]!.GetValue<int>()}, {actor["y"]!.GetValue<int>()}) "
            + (actor["inPicture"] is { } at ? $"at ({at["x"]!.GetValue<int>()}, {at["y"]!.GetValue<int>()})" : "off the picture");
    }

    // A console that gives no video memory (#4464): the picture is the hero's room drawn from its map, which the caption
    // says, around him.
    [Fact]
    public async Task Look_on_a_console_with_no_video_memory_gives_the_scene_drawn_from_its_map_and_says_so()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-look-");
        try
        {
            var session = Session.Start();
            var (served, service) = Serve(session, work);
            await using var console = served;
            await using var server = service;
            using var client = await McpHttpClient.OpenAsync(await server.StartAsync(), "handheld", ServiceToken, role: "CompanionActions");
            session.Place(216, 192, "Up");
            session.Step(180);

            var look = await LookAsync(client, []);

            Assert.False(look.IsError, look.Caption.ToJsonString());
            Assert.Equal(("map", "World"), (look.Caption["source"]!.GetValue<string>(), look.Caption["room"]!.GetValue<string>()));
            Assert.False(look.Caption.ContainsKey("missing"), look.Caption.ToJsonString());
            // The player's screen, 160 by 144 at 2x, centred on the centre of the hero's body, (224, 200).
            Assert.Equal((320, 288), (BinaryPrimitives.ReadInt32BigEndian(look.Png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(look.Png.AsSpan(20))));
            Assert.Equal((144, 128), (look.Caption["area"]!["x"]!.GetValue<int>(), look.Caption["area"]!["y"]!.GetValue<int>()));
            Assert.Equal((216, 192), (look.Caption["hero"]!["x"]!.GetValue<int>(), look.Caption["hero"]!["y"]!.GetValue<int>()));
            // The tree's cell at (224, 176), in the drawn picture whose corner is (144, 128).
            Assert.Equal(("tree", (160, 96, 32, 32)), Ahead(look.Caption));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // #4461: at the Tree scene the player types "What is this in front of me?" to Lyra. The runner's scripted model calls
    // look, and its next request holds the picture the service's endpoint sent, the host's view of the screen, and its
    // caption; its reply shows in the box, and the host's frame-stamped trace reads the question, the look and the reply in
    // that order.
    [Fact]
    public async Task A_question_about_the_screen_gets_a_look_whose_picture_and_caption_reach_the_model_and_its_reply_the_box()
    {
        const string Question = "WHAT IS THIS IN FRONT OF ME?";
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-look-");
        try
        {
            var session = Session.Start();
            var traced = new StringWriter();
            using var trace = new AIHostTrace(traced);
            var (served, service) = Serve(session, work, session.BusTransport, trace);
            await using var console = served;
            await using var server = service;
            using var http = new HttpClient();
            await using var client = new McpHttpConsoleClient(http, new Uri(await server.StartAsync(), "consoles/handheld/mcp?role=CompanionActions"), ServiceToken);
            byte[]? screen = null;
            var model = new StubLlmDriver(async (request, _) =>
            {
                var last = request.Messages[^1];
                if (last.Role == LlmMessageRole.Tool)
                {
                    screen = (await AIScreen.LookAsync(new AIGameSession(session.Manifest, session.BusTransport))).View!.Zoom(2).ToPng();
                    return new LlmResponse(null, [new LlmToolCall("reply", "dialogue_reply", new JsonObject { ["text"] = "A tree." })], "tool_use");
                }

                return JsonNode.Parse(last.Text!)!["dialogue"]?["said"]?.GetValue<string>() == Question
                    ? new LlmResponse(null, [new LlmToolCall("look", "look", [])], "tool_use")
                    : new LlmResponse(null, [], "end_turn");
            });
            var runner = await AutonomousGameRunner.OpenAsync(client, model) ?? throw new InvalidOperationException($"The service serves no game at {client.Server}.");
            var runtime = (await console.GameAsync())!.Runtime;
            // The heartbeat keeps the game connected while the player acts, as the host's loop does between the runner's
            // waits. Lyra stands in the hero's room, where Select talks to her.
            session.KeepHeartbeatAlive();
            session.Place(216, 192, "Up");
            await client.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "World", ["targetX"] = 192, ["targetY"] = 192 });
            session.Step(180);

            // A talk opens the menu, whose only option, ESCRIBIR..., opens the keyboard: the player types and sends.
            session.Press("select", settle: 8);
            Assert.Equal("Talk", (await runtime.Session.ReadDialogueStateAsync()).ReqKind);
            await runtime.Session.ReplyDialogueAsync(text: string.Empty);
            session.Step(12);
            session.Press("a", settle: 12);
            TypeOnKeyboard(session, (0, 0), Question);
            session.Press("start", settle: 12);
            var turn = await runner.RunTurnAsync();
            for (var turns = 0; turn.Wait["dialogue"]?["said"]?.GetValue<string>() != Question; turns++)
            {
                Assert.True(turns < 8, $"The question did not wake the runner: {turn.Wait["dialogue"]?.ToJsonString()}");
                turn = await runner.RunTurnAsync();
            }

            Assert.Equal((true, false), (turn.DialogueReplied, turn.UsedFallbackDialogue));
            Assert.Equal(["look", "dialogue_reply"], turn.ToolExecutions.Select(execution => execution.ToolName));
            var look = Assert.Single(model.Requests[^1].Messages[^1].ToolResults!);
            Assert.Equal(screen, Assert.Single(look.Pictures).Data);
            var hero = look.Result["hero"]!;
            Assert.Equal((216, 192, "Up"), (hero["x"]!.GetValue<int>(), hero["y"]!.GetValue<int>(), hero["facing"]!.GetValue<string>()));
            Assert.Equal("tree", Ahead(look.Result).Classes);
            session.Step(12);
            AssertScreenText(session, [(1, AIDialogueTop, "A tree.           ")], blank: (0, AIDialogueTop));
            session.AssertSafe();

            // The trace from the talk on: Lyra's teleport, its commands, came before. No wait of the host saw the dialogue
            // open until the question's, which reads the talk's view (#4462), traced as the talk's, before the model's look.
            var lines = traced.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonNode.Parse(line)!.AsObject())
                .SkipWhile(line => line["event"]!.GetValue<string>() != "request")
                .ToList();
            Assert.Equal(
                ["request:Talk", "reply", "request:Said", "look:around", "look:screen", "reply"],
                lines.Select(line => string.Join(':', new[] { line["event"], line["kind"], line["view"] }.OfType<JsonNode>().Select(node => node.GetValue<string>()))));
            Assert.Equal(
                new bool?[] { true, null },
                lines.Where(line => line["event"]!.GetValue<string>() == "look").Select(line => line["talk"]?.GetValue<bool>()));
            Assert.Equal(Question, lines[2]["said"]!.GetValue<string>());
            Assert.Equal(lines.Select(line => line["tick"]!.GetValue<int>()).Order(), lines.Select(line => line["tick"]!.GetValue<int>()));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // One call of `look`: its caption (the error's payload when it fails), the PNG of its image block, if any, and whether
    // it failed.
    private static async Task<(JsonObject Caption, byte[]? Png, bool IsError)> LookAsync(McpHttpClient client, JsonObject arguments)
    {
        var result = (await client.RequestAsync("tools/call", new JsonObject { ["name"] = "look", ["arguments"] = arguments }))["result"]!;
        var image = result["content"]!.AsArray().SingleOrDefault(block => block!["type"]!.GetValue<string>() == "image");
        Assert.True(image is null || image["mimeType"]!.GetValue<string>() == "image/png", result.ToJsonString());
        return (
            result["structuredContent"]!.AsObject(),
            image is null ? null : Convert.FromBase64String(image["data"]!.GetValue<string>()),
            result["isError"]!.GetValue<bool>());
    }

    // A caption's `ahead`: its classes, joined by commas (empty when it has none), and its box in the picture, if any.
    private static (string Classes, (int X, int Y, int Width, int Height)? InPicture) Ahead(JsonObject caption)
    {
        var ahead = caption["ahead"]!.AsObject();
        var box = ahead["inPicture"];
        return (
            string.Join(',', ahead["classes"]?.AsArray().Select(name => name!.GetValue<string>()) ?? []),
            box is null ? null : (box["x"]!.GetValue<int>(), box["y"]!.GetValue<int>(), box["width"]!.GetValue<int>(), box["height"]!.GetValue<int>()));
    }
}
