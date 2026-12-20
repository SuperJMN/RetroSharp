namespace RetroSharp.AI.Host.Tests;

using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// A ROM that stops running under the host: one that reboots, whose mailbox header is missing until the game writes it
/// again, and one that freezes, whose tick stops (a crashed emulator, a debugger's pause).
/// </summary>
public sealed class AIStoppedGameTests
{
    [Fact]
    public async Task A_reboot_in_the_middle_of_a_wait_wakes_it_with_a_resync()
    {
        await using var game = await FakeGame.StartAsync();
        var cursor = game.Runtime.CreateEventCursor();
        game.RebootAfter(frames: 3, headerMissingFrames: 10);

        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(5), onlyDialogue: false);

        Assert.Equal("resync", woke.Reason);
        Assert.Equal("state_reloaded", Assert.Single(woke.SyntheticEvents).Name);
        Assert.True(woke.Running);

        // After a reboot resync, the next service step immediately writes a fresh heartbeat so the ROM reconnects.
        var heartbeatAfterReboot = game.Ram.ReadByte(TestFixtures.HostHeartbeatAddress);
        await game.Runtime.ServiceStepAsync();
        Assert.NotEqual(heartbeatAfterReboot, game.Ram.ReadByte(TestFixtures.HostHeartbeatAddress));
    }

    [Fact]
    public async Task A_header_still_missing_at_the_deadline_ends_the_wait_with_its_error()
    {
        await using var game = await FakeGame.StartAsync();
        var cursor = game.Runtime.CreateEventCursor();
        game.RebootAfter(frames: 3, headerMissingFrames: 1000);

        var error = await Assert.ThrowsAsync<AIProtocolException>(
            () => game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(1), onlyDialogue: false));

        Assert.Equal(AIProtocolMismatchKind.MagicMismatch, error.MismatchKind);
    }

    [Fact]
    public async Task A_frozen_tick_reports_the_game_not_running_until_it_moves_again()
    {
        await using var game = await FakeGame.StartAsync();
        var cursor = game.Runtime.CreateEventCursor();
        var running = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(2), onlyDialogue: false);

        game.Stalled = true;
        var frozen = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(2), onlyDialogue: false);
        game.Stalled = false;
        var resumed = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(0.1), onlyDialogue: false);

        Assert.Equal(("timeout", true), (running.Reason, running.Running));
        Assert.Equal(("timeout", false), (frozen.Reason, frozen.Running));
        Assert.Equal(("timeout", true), (resumed.Reason, resumed.Running));
    }

    // The memory is the host's, and a look writes nothing: a client still keeps notes and looks while the game is frozen.
    [Fact]
    public async Task A_frozen_game_refuses_commands_until_its_tick_moves_again()
    {
        await using var game = await FakeGame.StartAsync(perception: true);
        game.Stalled = true;
        game.Clock.Advance(TimeSpan.FromSeconds(2));
        await game.Runtime.ServiceStepAsync();

        var refused = await game.CallAsync(game.FollowTool, []);
        var noted = await game.CallAsync("memory_add", new JsonObject { ["note"] = "The world stood still", ["game"] = 1 });
        var opinion = await game.CallAsync("memory_opinion", new JsonObject { ["opinion"] = "He froze, and so did I", ["game"] = 1 });
        var looked = await game.CallAsync("look", []);
        Assert.False(looked.IsError, looked.Payload.ToJsonString());
        game.Stalled = false;
        await game.ServeAsync(1);
        var taken = await game.CallAsync(game.FollowTool, []);

        Assert.Equal((true, nameof(AIGameNotRunningException)), (refused.IsError, refused.Payload["kind"]?.GetValue<string>()));
        Assert.False(noted.IsError);
        Assert.False(opinion.IsError, opinion.Payload.ToJsonString());
        Assert.Equal((false, "applied"), (taken.IsError, taken.Payload["status"]?.GetValue<string>()));
    }

    // #4364: a wait a client gives up takes nothing with it. The wait found an event and reads the state its result
    // carries when the client cancels it: the event is still the next wait's.
    [Fact]
    public async Task A_wait_cancelled_as_it_wakes_leaves_its_event_to_the_next_wait()
    {
        await using var game = await FakeGame.StartAsync();
        var cursor = game.Runtime.CreateEventCursor();
        TestFixtures.EmitRomEvent(game.Ram, eventId: 4);
        using var givingUp = new CancellationTokenSource();
        game.Transport.OnRead = (address, length) =>
        {
            // The hero's position is part of the state, which no poll of the mailbox reads.
            if (address <= TestFixtures.HeroXAddress && TestFixtures.HeroXAddress < address + length)
            {
                givingUp.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(1), onlyDialogue: false, cancellationToken: givingUp.Token));
        game.Transport.OnRead = null;
        var next = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(1), onlyDialogue: false);

        Assert.Equal(("event", 4), (next.Reason, Assert.Single(next.Events).Event.EventId));
    }

    // A crashed ROM shows the same frame for ever: the hero stands still in it, but the player is not idle.
    [Fact]
    public async Task A_frozen_game_makes_no_observation()
    {
        await using var game = await FakeGame.StartAsync(perception: true);
        var cursor = game.Runtime.CreateEventCursor();
        game.Stalled = true;

        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

        Assert.Equal("timeout", woke.Reason);
        Assert.Empty(woke.SyntheticEvents);
    }

    // #4419: with the game clock, a stopped game advances zero game time immediately — before FrozenTickTimeout even
    // elapses — so it needs no heartbeat and cannot turn idle during the pause.
    [Fact]
    public async Task A_stopped_game_sends_no_heartbeat_and_does_not_turn_idle_before_frozen_timeout()
    {
        await using var game = await FakeGame.StartAsync(perception: true);
        var cursor = game.Runtime.CreateEventCursor();
        await game.Runtime.ServiceStepAsync();

        // Stand for 5.5s of game time (0.5s shy of IdleTime = 6s).
        for (var i = 0; i < 330; i++)
        {
            game.RunFrame();
        }

        game.Clock.Advance(TimeSpan.FromMilliseconds(5500));
        await game.Runtime.ServiceStepAsync();
        var heartbeatBeforeStop = game.Ram.ReadByte(TestFixtures.HostHeartbeatAddress);

        // Stop the game for 0.8s (< FrozenTickTimeout = 1s), then 5s more: wall time passes IdleTime and HeartbeatInterval,
        // yet zero frames ran.
        game.Stalled = true;
        game.Clock.Advance(TimeSpan.FromMilliseconds(800));
        await game.Runtime.ServiceStepAsync();
        var beforeFrozenTimeout = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: false);

        for (var i = 0; i < 10; i++)
        {
            game.Clock.Advance(TimeSpan.FromMilliseconds(500));
            await game.Runtime.ServiceStepAsync();
        }

        Assert.Empty(beforeFrozenTimeout.SyntheticEvents);
        Assert.Equal(heartbeatBeforeStop, game.Ram.ReadByte(TestFixtures.HostHeartbeatAddress));

        // Resume past IdleTime (6s): player_idle fires; then stop again and verify its game-time Age stays frozen while wall time passes.
        game.Stalled = false;
        game.RunFrames(60);
        await game.Runtime.ServiceStepAsync();
        var idle = Assert.Single((await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: false)).SyntheticEvents);
        Assert.Equal("player_idle", idle.Name);
        var ageBeforeStop = game.Runtime.Age(idle);

        game.Stalled = true;
        game.Clock.Advance(TimeSpan.FromSeconds(5));
        await game.Runtime.ServiceStepAsync();
        Assert.Equal(ageBeforeStop, game.Runtime.Age(idle));
    }
}
