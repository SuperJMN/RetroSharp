namespace RetroSharp.GameBoy.Tests;

using RetroSharp.AI.Host;
using Xunit;

public sealed partial class EmberwickAISampleTests
{
    // AIBark.Cols on the Game Boy; the marquee's frames a character and its end hold; and the frames a long bark's first
    // window holds still: as long as its 18 characters take to scroll past at the marquee's step (#4607).
    private const int BarkCols = 18;
    private const int MarqueeStepFrames = 8;
    private const int MarqueeEndFrames = 60;
    private const int BarkFirstWindowFrames = BarkCols * MarqueeStepFrames;

    // #4607: a long bark's first window holds still long enough to read it, and a dialogue over the bark pauses it. The
    // timeline, stamped with the frames of the game: the bark shows its first window, which holds past the 60 frames it once
    // had; the hero opens a talk over it and keeps the box open longer than the bark's whole duration; once the box closes,
    // the first window shows again and holds the rest of its frames, the frames before and after the box adding up to the
    // hold, and then the bark scrolls on.
    [Fact]
    public async Task A_long_barks_first_window_holds_to_be_read_and_a_dialogue_over_it_pauses_it()
    {
        const string LongBark = "Lyra: a slime hides behind that bush!";
        var session = Session.Start();
        await using var host = session.CreateHostSession();
        await host.ConnectAsync();
        session.Step(4);
        var barkFrames = session.Manifest.Ui!.Bark!.Fields.BarkFrames;
        var whole = BarkFirstWindowFrames + (LongBark.Length - BarkCols) * MarqueeStepFrames + MarqueeEndFrames;
        session.WalkTo(280, 272);
        session.Hold("left", 2);
        var frame = 0;
        bool Shows(int offset) =>
            ScreenTextMismatch(session, [(1, BarkHudRow, LongBark.Substring(offset, BarkCols))], blank: (0, BarkHudRow)) is null;
        void Step()
        {
            session.Step(1);
            frame++;
        }

        Assert.Equal(AIBarkStatus.Shown, (await host.ShowBarkAsync(LongBark)).Status);
        for (; !Shows(0); Step())
        {
            Assert.True(frame < 8, "The long bark's first window did not show.");
        }

        var shownAt = frame;
        for (var still = 0; still < 90; still++)
        {
            Step();
            Assert.True(Shows(0), $"The first window moved on frame {frame}, {frame - shownAt} frames after it showed.");
        }

        session.Press("a", settle: 1);
        frame += 3;
        Assert.NotEqual("Closed", (await host.ReadDialogueStateAsync()).State);
        Assert.True(session.ShowsCoverAtRow(BarkHudRow), "The dialogue does not cover the bark's row.");
        var openedAt = frame;
        while (frame - openedAt < whole + 60)
        {
            Step();
            Assert.NotEqual(0, session.Wram(barkFrames));
        }

        session.Press("b", settle: 1);
        frame += 3;
        Assert.Equal("Closed", (await host.ReadDialogueStateAsync()).State);
        var closedAt = frame;
        for (; !Shows(0); Step())
        {
            Assert.True(frame - closedAt < 20, "The bark did not show again once the dialogue closed.");
        }

        var resumedAt = frame;
        for (; Shows(0); Step())
        {
            Assert.True(frame - resumedAt < BarkFirstWindowFrames, "The first window never scrolled on.");
        }

        Assert.True(Shows(1), $"The bark did not scroll on by one character on frame {frame}.");
        Assert.InRange((openedAt - shownAt) + (frame - resumedAt), BarkFirstWindowFrames - 4, BarkFirstWindowFrames + 4);
        session.AssertSafe();
    }
}
