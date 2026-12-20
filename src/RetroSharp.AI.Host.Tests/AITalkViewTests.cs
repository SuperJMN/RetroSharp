namespace RetroSharp.AI.Host.Tests;

using System.Text.Json.Nodes;
using Xunit;

// #4462: the wake of a pending Talk or Said carries the talk's view, the look around the hero that the first poll to see
// the dialogue open reads, kept until a poll sees it closed or a state is reloaded. Nothing rebuilds this game's screen, so
// the view is its caption: the hero's x tells which read it is.
public sealed class AITalkViewTests
{
    private const byte Closed = 0;
    private const byte Talk = 1;
    private const byte Typed = 255;

    [Fact]
    public async Task A_talks_wakes_carry_the_view_read_as_it_opened_until_it_closes_or_a_state_is_reloaded()
    {
        await using var game = await DialogueGame.StartAsync(manifest: TestFixtures.LoadEmberManifest(includePerception: true));
        MoveHero(game, 40);
        game.Request(Talk);
        var talk = await game.WaitAsync();

        // The hero's x changes while the box is open: the wait after the reply, which no request wakes, has no view, and
        // the player's Said keeps the view of the talk's opening.
        MoveHero(game, 48);
        await game.CallAsync("dialogue_reply", new JsonObject { ["text"] = "Hm." });
        var replied = await game.WaitAsync();
        game.Say("LOOK", Typed);
        var said = await game.WaitAsync();

        // Closed, then another talk: it reads its own view.
        game.Ram.WriteByte(TestFixtures.DlgStateAddress, Closed);
        await game.WaitAsync();
        MoveHero(game, 56);
        game.Request(Talk);
        var next = await game.WaitAsync();

        // A state reloaded with the box still open: its talk reads its own view, though no poll saw the box closed.
        MoveHero(game, 64);
        game.Ram.WriteUInt16(TestFixtures.TickAddress, 5);
        await game.WaitAsync();
        game.Request(Talk);
        var reloaded = await game.WaitAsync();

        Assert.Equal(("dialogue", "timeout", "dialogue"), (talk.Reason, replied.Reason, said.Reason));
        Assert.Null(replied.View);
        Assert.Equal((40, 40, 56, 64), (talk.View?.Hero.X, said.View?.Hero.X, next.View?.Hero.X, reloaded.View?.Hero.X));
        Assert.Null(talk.View!.Picture);
    }

    // On a console whose screen the host rebuilds (all of the camera's 160 by 144 pixels from (0, 0) here): a read of the
    // talk's view that fails fails its wait, as any read of the console does, and the next wait reads it again; a look the
    // hero's place refuses, him off that screen, leaves the talk's wake without a view.
    [Fact]
    public async Task A_talks_view_whose_read_failed_is_read_again_and_one_the_heros_place_refuses_leaves_the_wake_without_it()
    {
        await using var game = await DialogueGame.StartAsync(
            manifest: TestFixtures.LoadEmberManifest(includePerception: true, includeScreen: true));
        MoveHero(game, 40);
        game.Ram.FailingBusReads = 1;
        game.Request(Talk);
        await Assert.ThrowsAsync<TimeoutException>(game.WaitAsync);
        MoveHero(game, 48);
        var talk = await game.WaitAsync();

        game.Ram.WriteByte(TestFixtures.DlgStateAddress, Closed);
        await game.WaitAsync();
        MoveHero(game, 400);
        game.Request(Talk);
        var off = await game.WaitAsync();

        Assert.Equal((48, true), (talk.View?.Hero.X, talk.View?.Picture is not null));
        Assert.Equal(("dialogue", true, null), (off.Reason, off.DialoguePending, off.View));
    }

    private static void MoveHero(DialogueGame game, int x) => game.Ram.WriteUInt16(TestFixtures.HeroXAddress, (ushort)x);
}
