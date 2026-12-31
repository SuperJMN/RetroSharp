namespace RetroSharp.AI.Host.Tests;

using Xunit;

// #4361: a talk no client takes leaves THINKING for the host's fallback reply after a bounded wait.
public sealed class AIUntakenDialogueTests
{
    private const byte Closed = 0;
    private const byte Talk = 1;
    private const byte Said = 2;

    // The wait the design gives a request no client takes.
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task A_talk_no_client_takes_gets_the_fallback_reply_once_the_bound_passes()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        await game.Runtime.ServiceStepAsync();

        game.Advance(Bound - TimeSpan.FromMilliseconds(100));
        await game.Runtime.ServiceStepAsync();
        Assert.NotEqual(game.ReqSeq, game.RespSeq);

        game.Advance(TimeSpan.FromMilliseconds(100));
        await game.Runtime.ServiceStepAsync();
        Assert.Equal(game.ReqSeq, game.RespSeq);
        Assert.Equal("LET'S TALK LATER.", game.Row0);
    }

    [Fact]
    public async Task A_said_no_client_takes_gets_the_fallback_reply_the_host_is_given_and_a_late_client_finds_no_request()
    {
        await using var game = await DialogueGame.StartAsync(new AIHostRuntimeOptions { FallbackDialogueText = "Lyra is away." });
        game.Request(Said, arg: 2);
        await game.Runtime.ServiceStepAsync();

        // The client comes back past the bound: its wait's own step answers the request, which is no longer the client's.
        game.Advance(Bound);
        var woke = await game.WaitAsync();

        Assert.Equal(("timeout", false), (woke.Reason, woke.DialoguePending));
        Assert.Equal(game.ReqSeq, game.RespSeq);
        Assert.Equal("LYRA IS AWAY.", game.Row0);
    }

    [Fact]
    public async Task A_request_a_client_took_is_left_to_it_however_long_it_takes()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        Assert.True((await game.WaitAsync()).DialoguePending);

        game.Advance(TimeSpan.FromMinutes(1));
        await game.Runtime.ServiceStepAsync();

        Assert.NotEqual(game.ReqSeq, game.RespSeq);
    }

    [Fact]
    public async Task The_bound_runs_from_the_request_no_client_took_not_from_the_last_one()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        await game.WaitAsync();
        game.Advance(TimeSpan.FromMinutes(1));

        // The client answers, the player talks again and no client takes the new request.
        await game.Runtime.Session.ReplyDialogueAsync("Hi!");
        game.Request(Talk);
        await game.Runtime.ServiceStepAsync();
        game.Advance(TimeSpan.FromSeconds(1));
        await game.Runtime.ServiceStepAsync();
        Assert.NotEqual(game.ReqSeq, game.RespSeq);

        game.Advance(Bound);
        await game.Runtime.ServiceStepAsync();
        Assert.Equal(game.ReqSeq, game.RespSeq);
        Assert.Equal("LET'S TALK LATER.", game.Row0);
    }

    [Fact]
    public async Task A_state_reloaded_on_the_same_request_starts_its_bound_afresh()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        await game.Runtime.ServiceStepAsync();
        game.Advance(Bound - TimeSpan.FromSeconds(2));
        await game.Runtime.ServiceStepAsync();

        // The player loads a state saved on THINKING for a request of the same reqSeq: the tick goes back.
        game.Ram.WriteUInt16(TestFixtures.TickAddress, 50);
        Assert.True((await game.Runtime.PollAndRecordAsync()).Resynced);
        await game.Runtime.ServiceStepAsync();
        game.Advance(TimeSpan.FromSeconds(2));
        await game.Runtime.ServiceStepAsync();
        Assert.NotEqual(game.ReqSeq, game.RespSeq);

        game.Advance(Bound);
        await game.Runtime.ServiceStepAsync();
        Assert.Equal(game.ReqSeq, game.RespSeq);
    }

    [Fact]
    public async Task A_talk_the_player_cancelled_gets_no_reply_into_the_closed_box()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        await game.Runtime.ServiceStepAsync();

        // B on THINKING: the ROM closes the box and leaves the request unanswered.
        game.Ram.WriteByte(TestFixtures.DlgStateAddress, Closed);
        game.Advance(Bound);
        await game.Runtime.ServiceStepAsync();

        Assert.NotEqual(game.ReqSeq, game.RespSeq);
    }

    // #4419: the untaken bound runs on game time: a stopped emulator (tick frozen) does not fall back however much wall
    // time passes, and once the game runs again a client can still answer the request.
    [Fact]
    public async Task A_talk_in_a_stopped_game_gets_no_fallback_and_a_client_can_answer_once_it_runs_again()
    {
        await using var game = await DialogueGame.StartAsync();
        game.Request(Talk);
        await game.Runtime.ServiceStepAsync();

        // Wall clock outlasts UntakenDialogueTimeout while the ROM's tick stays still.
        for (var i = 0; i < 30; i++)
        {
            game.Clock.Advance(TimeSpan.FromMilliseconds(500));
            await game.Runtime.ServiceStepAsync();
        }

        Assert.NotEqual(game.ReqSeq, game.RespSeq);

        // The game resumes: a client wakes on the still-pending request and answers it.
        TestFixtures.AdvanceTick(game.Ram);
        var woke = await game.WaitAsync();
        Assert.Equal(("dialogue", true), (woke.Reason, woke.DialoguePending));
        await game.Runtime.Session.ReplyDialogueAsync("Still here!");
        Assert.Equal(game.ReqSeq, game.RespSeq);
        Assert.Equal("STILL HERE!", game.Row0);
    }

    [Fact]
    public async Task Opening_the_host_with_a_fallback_text_gives_its_runtime_that_text()
    {
        var directory = TestTemp.NewDirectory("untaken-dialogue");
        try
        {
            TestFixtures.WriteFullGame(Directory.CreateDirectory(Path.Combine(directory.FullName, "ember.gb")).FullName);
            await using var retroArch = new LoopbackRetroArchServer();
            retroArch.WriteHeader(0x0000);
            var given = new AIHostCliOptionsBuilder { CatalogPath = directory.FullName, Port = retroArch.Port, FallbackDialogueText = "Lyra is away." }.Build();

            await using var host = AIHostBootstrap.Open(given, new AIHostRuntimeOptions { LogPrefix = "test" });
            var game = await host.Console.GameAsync();

            Assert.Equal(("Lyra is away.", "test"), (game!.Runtime.Options.FallbackDialogueText, game.Runtime.Options.LogPrefix));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
