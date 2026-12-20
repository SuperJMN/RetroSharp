namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.TestSupport;
using Xunit;

public sealed class NesEmberwickAIHouseTests : EmberwickAIHouseTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // On NES, Cellar (width 20) is centred at column 6, leaving backdrop margins at columns 0..5 (x in [0, 48)) and
    // 26..31 (x in [208, 256)). Opening AIDialogue (Scene.Cover(rows, hud: true)), printing across both margins, and
    // closing via Scene.Uncover() must leave zero leftover glyphs in either margin (#4541).
    [Fact]
    public async Task Closing_a_dialogue_box_in_the_cellar_leaves_no_text_in_the_margins()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(Target);
        var cpu = NesUnderTest.Cpu(game.Run);

        await game.WalkToAsync(BelowTheDoor.X, BelowTheDoor.Y);
        await game.WalkIntoDoorAsync("up", "House");
        await WalkDownToTheCellarAsync(game);
        Assert.Equal(AboveTheStairs, game.Player.Hero);

        // Place Lyra directly above the hero within talking distance (>= 16 px away and well above the dialogue rows)
        // so facing up and pressing A talks to her.
        await game.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "Cellar", ["targetX"] = AboveTheStairs.X, ["targetY"] = AboveTheStairs.Y - 24 });
        await game.HoldAsync("up", 2);
        await game.StepAsync(8);

        cpu.RunUntilScanline(240);
        var before = game.Frame();

        await game.HoldAsync("a", 2);
        for (var waited = 0; waited < 90; waited++)
        {
            var dlg = await game.Runtime.Session.ReadDialogueStateAsync();
            if (dlg.State == "WaitingAI")
            {
                break;
            }

            await game.StepAsync(1);
        }

        Assert.Equal("WaitingAI", (await game.Runtime.Session.ReadDialogueStateAsync()).State);
        await game.Runtime.Session.ReplyDialogueAsync(
            "YO DIRIA QUE ESTE SOTANO HUELE A MOHO Y PIEDRA HUMEDA POR TODOS LADOS.");
        for (var waited = 0; waited < 90; waited++)
        {
            var dlg = await game.Runtime.Session.ReadDialogueStateAsync();
            if (dlg.State == "ShowingPage")
            {
                break;
            }

            await game.StepAsync(1);
        }

        await game.StepAsync(90);
        Assert.Equal("ShowingPage", (await game.Runtime.Session.ReadDialogueStateAsync()).State);
        cpu.RunUntilScanline(240);
        var during = game.Frame();

        // Dialogue band above the 2-row split HUD (rows 27..28) covers rows 23..26 (y in [184, 216)).
        const int BoxStartY = 23 * 8;
        const int BoxEndY = 27 * 8;
        static bool RegionDiffers(AIFrame a, AIFrame b, int x0, int x1, int y0, int y1)
        {
            for (var y = y0; y < y1; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    if (a.Pixels[(y * a.Width) + x] != b.Pixels[(y * b.Width) + x]) return true;
                }
            }

            return false;
        }

        Assert.True(
            RegionDiffers(before, during, 16, 48, BoxStartY, BoxEndY),
            "Dialogue text did not reach the left margin while open.");
        Assert.True(
            RegionDiffers(before, during, 208, 240, BoxStartY, BoxEndY),
            "Dialogue text did not reach the right margin while open.");

        // Wait past AIDialogue.QuietFrames (30) and close the dialogue box with A.
        await game.StepAsync(40);
        await game.HoldAsync("a", 2);
        for (var waited = 0; waited < 90; waited++)
        {
            var dlg = await game.Runtime.Session.ReadDialogueStateAsync();
            if (dlg.State == "Closed")
            {
                break;
            }

            await game.StepAsync(1);
        }

        Assert.Equal("Closed", (await game.Runtime.Session.ReadDialogueStateAsync()).State);
        await game.StepAsync(50);

        cpu.RunUntilScanline(240);
        var after = game.Frame();
        for (var y = BoxStartY; y < BoxEndY; y++)
        {
            for (var x = 0; x < 48; x++)
            {
                Assert.Equal(before.Pixels[(y * before.Width) + x], after.Pixels[(y * after.Width) + x]);
            }

            for (var x = 208; x < 256; x++)
            {
                Assert.Equal(before.Pixels[(y * before.Width) + x], after.Pixels[(y * after.Width) + x]);
            }
        }

        Assert.Equal(0, game.Run.Resets);
        game.Run.AssertVideoSafe();
    }
}
