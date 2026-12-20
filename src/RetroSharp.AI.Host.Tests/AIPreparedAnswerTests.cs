namespace RetroSharp.AI.Host.Tests;

using System.Text.Json.Nodes;
using Xunit;

// #4345: a reply prepares the answer to each phrase it offers; the host shows it when the player picks that phrase.
public sealed class AIPreparedAnswerTests
{
    private const byte Talk = 1;
    private const byte Said = 2;
    private const byte Typed = 255;

    [Fact]
    public async Task Only_a_picked_phrase_with_a_prepared_answer_is_answered_by_the_host()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        await game.CallAsync("dialogue_reply", Reply("Hm.", ["Go", "Wait"], new JsonObject { ["text"] = "Going!" }));

        // A phrase with no prepared answer stays a request for the client.
        game.Say("WAIT", option: 1);
        Assert.Equal(("dialogue", "WAIT"), await game.WakeAsync());

        // So does a typed text, even one that reads as a phrase with an answer.
        await game.CallAsync("dialogue_reply", Reply("Hm.", ["Go"], new JsonObject { ["text"] = "Going!" }));
        game.Say("GO", option: Typed);
        Assert.Equal(("dialogue", "GO"), await game.WakeAsync());

        // The picked phrase with an answer: the host shows it and tells the client what the player said and saw.
        await game.CallAsync("dialogue_reply", Reply("Hm.", ["Go"], new JsonObject { ["text"] = "Going!" }));
        game.Say("GO", option: 0);
        var wake = await game.WaitAsync();
        Assert.Equal(("said", false), (wake.Reason, wake.DialoguePending));
        Assert.Equal(game.ReqSeq, game.Ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal("GOING!", TestFixtures.ReadAscii(game.Ram, TestFixtures.DlgRow0Address, 18).Trim());
        var heard = Assert.Single(wake.SyntheticEvents);
        Assert.Equal((AISyntheticEventKind.Answered, "player_said"), (heard.Kind, heard.Name));
        Assert.Equal("The player said \"GO\" and sees the answer you prepared for it: \"GOING!\".", heard.Reason);

        // The answer has no answers of its own: the next pick is the client's.
        game.Say("GO", option: 0);
        Assert.Equal(("dialogue", "GO"), await game.WakeAsync());
    }

    [Fact]
    public async Task A_preloaded_talk_shows_the_answer_of_the_phrase_picked_among_its_own()
    {
        await using var game = await DialogueGame.StartAsync();
        var talk = Reply("Look!", ["Where?", "Nice"], new JsonObject { ["text"] = "Up there." });
        ((JsonArray)talk["answers"]!).Add(new JsonObject { ["text"] = "Thanks!" });
        Assert.Equal("preloaded", (await game.CallAsync("dialogue_preload", talk))["status"]!.GetValue<string>());

        // The game opens the talk on its own; the player picks the second phrase.
        game.Say("NICE", option: 1);
        var wake = await game.WaitAsync();

        Assert.Equal("said", wake.Reason);
        Assert.Equal("THANKS!", TestFixtures.ReadAscii(game.Ram, TestFixtures.DlgRow0Address, 18).Trim());
        Assert.Contains("\"THANKS!\"", Assert.Single(wake.SyntheticEvents).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_prepared_answer_sends_the_move_it_carries()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        var move = new JsonObject { ["tool"] = game.MoveTool, ["arguments"] = MoveArguments() };
        await game.CallAsync("dialogue_reply", Reply(string.Empty, ["Follow me"], new JsonObject { ["text"] = "Lead on!", ["move"] = move }));

        game.Say("FOLLOW ME", option: 0);
        var wake = await game.WaitAsync();

        Assert.Equal("said", wake.Reason);
        Assert.Equal((byte)1, game.Ram.ReadByte(TestFixtures.CmdActionIdAddress));
        Assert.Equal((byte)1, game.Ram.ReadByte(TestFixtures.CmdSeqAddress));
        Assert.Contains("Its move CompanionActions.MoveTo was sent", Assert.Single(wake.SyntheticEvents).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reloaded_state_drops_the_prepared_answers()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        await game.CallAsync("dialogue_reply", Reply("Hm.", ["Go"], new JsonObject { ["text"] = "Going!" }));

        game.Ram.WriteUInt16(TestFixtures.TickAddress, 5);
        Assert.Equal("resync", (await game.WakeAsync()).Reason);
        game.Say("GO", option: 0);

        Assert.Equal(("dialogue", "GO"), await game.WakeAsync());
    }

    [Fact]
    public async Task Answers_the_game_cannot_show_or_run_are_refused_when_offered_and_nothing_is_written()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        game.Ram.ClearWrites();

        var tooMany = Reply("Hm.", ["Go"], new JsonObject { ["text"] = "A" });
        ((JsonArray)tooMany["answers"]!).Add(new JsonObject { ["text"] = "B" });
        var unknownTool = Reply("Hm.", ["Go"], new JsonObject { ["text"] = "A", ["move"] = new JsonObject { ["tool"] = "dialogue_reply", ["arguments"] = MoveArguments() } });
        var badArguments = Reply("Hm.", ["Go"], new JsonObject { ["text"] = "A", ["move"] = new JsonObject { ["tool"] = game.MoveTool, ["arguments"] = new JsonObject { ["tx"] = 999 } } });
        var empty = Reply("Hm.", ["Go"], new JsonObject());

        foreach (var arguments in new[] { tooMany, unknownTool, badArguments, empty })
        {
            Assert.True((await game.TryCallAsync("dialogue_reply", arguments)).IsError, arguments.ToJsonString());
        }

        Assert.Empty(game.Ram.Writes);

        // A reply, or an answer, of phrases alone opens on them.
        var phrasesOnly = await game.TryCallAsync("dialogue_reply", Reply(string.Empty, ["Go"], new JsonObject { ["options"] = new JsonArray("Now", "Later") }));
        Assert.False(phrasesOnly.IsError, phrasesOnly.Payload.ToJsonString());
    }

    // Arguments the fixture's MoveTo takes.
    private static JsonObject MoveArguments() => new() { ["tx"] = 7, ["delta"] = -1, ["sprint"] = true, ["dir"] = "West" };

    private static JsonObject Reply(string text, string[] options, JsonObject firstAnswer)
    {
        var reply = new JsonObject
        {
            ["options"] = new JsonArray(options.Select(option => (JsonNode?)option).ToArray()),
            ["answers"] = new JsonArray(firstAnswer),
        };
        if (text.Length > 0)
        {
            reply["text"] = text;
        }

        return reply;
    }
}
