namespace RetroSharp.AI.Host.Tests;

using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// An actor command the game rejects as busy is held in the host, which sends it again on its service step once the
/// game is free; a disconnect or a resync drops it.
/// </summary>
public sealed class AIPendingActionTests
{
    private const byte FollowId = 2;
    private const byte SetTacticId = 3;

    private static readonly Dictionary<string, object?> Tactic = new() { ["aggression"] = 7, ["bias"] = -1 };

    // #4402: the host sends a held command again only when the game's busy state frees, not on every step it stays busy:
    // a game that frees for a frame and is busy again as the resend arrives holds it again, with no new trace line, until
    // it frees once more. The trace shows it sent, held once, and the game's answer when it takes it.
    [Fact]
    public async Task A_held_action_the_game_holds_again_is_traced_held_once()
    {
        var written = new StringWriter();
        using var trace = new AIHostTrace(written);
        await using var game = await FakeGame.StartAsync(trace: trace);
        game.Busy = true;
        Assert.Equal(AICommandStatus.Held, (await game.FollowAsync()).Status);

        game.Busy = false;
        game.RunFrame();
        game.Busy = true;
        await game.Runtime.ServiceStepAsync(); // the resend's answer is busy again
        await game.ServeAsync(10);
        Assert.Equal(2, Sends(game));

        game.Busy = false;
        await game.ServeAsync(4);

        Assert.Equal(3, Sends(game));
        Assert.Equal([FollowId], game.Applied);
        Assert.Equal(["sent", "held", "applied"], CommandLines(written));
    }

    [Fact]
    public async Task A_transport_failure_drops_the_pending_action()
    {
        await using var game = await FakeGame.StartAsync();
        game.Busy = true;
        Assert.Equal(AICommandStatus.Held, (await game.FollowAsync()).Status);

        game.Transport.Offline = true;
        await Assert.ThrowsAsync<AITransportException>(() => game.Runtime.ServiceStepAsync());
        game.Transport.Offline = false;
        game.Busy = false;
        await game.ServeAsync(4);

        Assert.Empty(game.Applied);
    }

    [Fact]
    public async Task A_transport_failure_while_sending_drops_the_pending_actions()
    {
        await using var game = await FakeGame.StartAsync();
        game.Busy = true;
        Assert.Equal(AICommandStatus.Held, (await game.FollowAsync()).Status);

        game.Transport.Offline = true;
        await Assert.ThrowsAsync<AITransportException>(() => game.Runtime.Session.ExecuteActionAsync("BossTactician", "SetTactic", Tactic));
        game.Transport.Offline = false;
        game.Busy = false;
        await game.ServeAsync(4);

        Assert.Empty(game.Applied);
    }

    [Fact]
    public async Task A_heartbeat_that_fails_drops_the_pending_action()
    {
        await using var game = await FakeGame.StartAsync();
        game.Busy = true;
        Assert.Equal(AICommandStatus.Held, (await game.FollowAsync()).Status);

        game.Transport.Offline = true;
        await Assert.ThrowsAsync<AITransportException>(() => game.Runtime.Session.SendHeartbeatAsync());
        game.Transport.Offline = false;
        game.Busy = false;
        await game.ServeAsync(4);

        Assert.Empty(game.Applied);
    }

    [Fact]
    public async Task A_resync_found_while_resending_wakes_game_wait_event()
    {
        await using var game = await FakeGame.StartAsync();
        var cursor = game.Runtime.CreateEventCursor();
        game.Busy = true;
        Assert.Equal(AICommandStatus.Held, (await game.FollowAsync()).Status);

        game.Busy = false;
        game.RunFrame(); // the game is free, so the next step resends
        game.LoadSaveStateOnNextFrame = true; // the resend's wait for its answer runs the frame that loads it
        await game.Runtime.ServiceStepAsync();
        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: false);

        Assert.Equal("resync", woke.Reason);
        Assert.Equal("state_reloaded", Assert.Single(woke.SyntheticEvents).Name);
    }

    [Fact]
    public async Task A_resync_drops_the_pending_action()
    {
        await using var game = await FakeGame.StartAsync();
        game.Busy = true;
        Assert.Equal(AICommandStatus.Held, (await game.FollowAsync()).Status);

        game.Ram.WriteUInt16(TestFixtures.TickAddress, 1); // a save state loaded: the tick moves backwards
        game.Busy = false;
        await game.ServeAsync(4);

        Assert.Empty(game.Applied);
    }

    [Fact]
    public async Task A_timed_out_action_the_game_rejects_as_busy_is_sent_again_once_the_game_is_free()
    {
        await using var game = await FakeGame.StartAsync();
        game.Busy = true;
        game.Stalled = true;
        Assert.Equal(AICommandStatus.Timeout, (await game.FollowAsync()).Status);

        game.Stalled = false;
        game.RunFrame();
        await game.ServeAsync(2);
        Assert.Empty(game.Applied);

        game.Busy = false;
        await game.ServeAsync(4);

        Assert.Equal([FollowId], game.Applied);
    }

    [Fact]
    public async Task A_timed_out_action_answered_busy_before_another_actors_command_is_sent_again_after_it()
    {
        await using var game = await FakeGame.StartAsync();
        game.Busy = true;
        game.Stalled = true;
        Assert.Equal(AICommandStatus.Timeout, (await game.FollowAsync()).Status);

        game.Stalled = false;
        game.RunFrame();
        game.Busy = false;
        var tactic = await game.Runtime.Session.ExecuteActionAsync("BossTactician", "SetTactic", Tactic);
        Assert.Equal(AICommandStatus.Applied, tactic.Status);
        await game.ServeAsync(4);

        Assert.Equal([SetTacticId, FollowId], game.Applied);
    }

    [Fact]
    public async Task A_timed_out_action_the_game_applies_is_not_sent_again()
    {
        await using var game = await FakeGame.StartAsync();
        game.Stalled = true;
        Assert.Equal(AICommandStatus.Timeout, (await game.FollowAsync()).Status);

        game.Stalled = false;
        game.RunFrame();
        await game.ServeAsync(4);

        Assert.Equal([FollowId], game.Applied);
    }

    // The statuses of the trace's command lines, in order.
    private static IEnumerable<string?> CommandLines(StringWriter written) =>
        written.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonNode.Parse(line)!.AsObject())
            .Where(line => (string?)line["event"] == "command")
            .Select(line => (string?)line["status"]);

    // The commands the host committed: each writes cmdSeq last.
    private static int Sends(FakeGame game) => game.Ram.Writes.Count(write => write.Address == TestFixtures.CmdSeqAddress);
}
