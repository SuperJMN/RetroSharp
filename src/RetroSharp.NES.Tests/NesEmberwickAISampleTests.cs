namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// End-to-end NES validation for <c>samples/emberwick-ai</c> (#4531): verifies offline 1989 hardware fallback
/// (<c>AI.IsConnected() == false</c>) and connected <c>RetroSharp.AI</c> gameplay with both <c>AIDialogue</c>
/// (6-row cover over the 2-row MMC3 split HUD) and <c>AIBark</c> (non-blocking commentary on split HUD row 1)
/// running cleanly in cartridge PRG-RAM with zero resets and zero unsafe video writes.
/// </summary>
public sealed class NesEmberwickAISampleTests
{
    private const int HudRow0 = 27;
    private const int HudRow1 = 28;
    private const int OfflineBoxTop = HudRow0 - 2; // rows 25..26 above HUD (rows 27..28 covered too)
    private const int AIDialogueTop = 30 - 6; // rows 24..29 (covers playfield rows 24..26 + 2-row HUD + overscan)

    private static int[] ScreenRow(NesTestCpu cpu, int row)
    {
        cpu.RunUntilScanline(240);
        var (x, y) = cpu.ShownScroll(row * 8);
        return
        [
            .. from cell in Enumerable.Range(0, 32)
               let ringColumn = ((x / 8) + cell) % 64
               let ringRow = y / 8
               let table = (ringRow / 30 * 2) + (ringColumn / 32)
               select (int)cpu.PpuVram((ushort)(0x2000 + (table * 0x400) + (ringRow % 30 * 32) + (ringColumn % 32))),
        ];
    }

    private static string SnapshotBackground(NesTestCpu cpu, int rows)
    {
        cpu.RunUntilScanline(240);
        var chars = new char[rows * 8 * 256];
        var index = 0;
        for (var y = 0; y < rows * 8; y++)
        {
            for (var x = 0; x < 256; x++)
            {
                chars[index++] = (char)('A' + (cpu.BackgroundColor(x, y) & 0x3F));
            }
        }

        return new string(chars);
    }

    [Fact]
    public void Offline_mode_keeps_villager_stationary_and_shows_classic_fallback_dialogue_over_the_split_HUD()
    {
        var (build, bundle) = EmberwickAIHeadlessGame.Build(NesUnderTest.Instance);
        var run = NesUnderTest.Instance.Run(build);
        var cpu = NesUnderTest.Cpu(run);
        var machine = run.Headless();
        var player = machine.Player(bundle.Manifest);

        // Boot until the overworld is live and rendered.
        machine.Step(40);
        for (var waited = 0; waited < 240 && (run.ByteAt(bundle.Manifest.Protocol.MailboxAddress) != bundle.Manifest.Protocol.Magic || !run.DisplayOn); waited++)
        {
            machine.Step(1);
        }

        Assert.True(
            run.ByteAt(bundle.Manifest.Protocol.MailboxAddress) == bundle.Manifest.Protocol.Magic && run.DisplayOn,
            $"Overworld did not finish boot activation and initialize mailbox magic 0x{bundle.Manifest.Protocol.Magic:X2} within {machine.Frames} frames.");
        Assert.Equal(0, run.ByteAt(bundle.Manifest.Protocol.Fields.Connected));

        // Offline villager stays stationary at (256, 272) in World and blocks movement.
        var villager = bundle.Manifest.Resources.Single(resource => resource.Name == "villager");
        var villagerXAddr = villager.Storage.Fields.Single(f => f.Name == "x").Storage.Address!.Value;
        var villagerYAddr = villager.Storage.Fields.Single(f => f.Name == "y").Storage.Address!.Value;
        Assert.Equal((256, 272), (run.ByteAt(villagerXAddr) | (run.ByteAt(villagerXAddr + 1) << 8), run.ByteAt(villagerYAddr) | (run.ByteAt(villagerYAddr + 1) << 8)));

        void Step(int count) => machine.Step(count);

        void Hold(string button, int count)
        {
            run.Held.Add(button);
            Step(count);
            run.Held.Remove(button);
        }

        void WalkTo(int targetX, int targetY)
        {
            for (var step = 0; player.Hero != (targetX, targetY); step++)
            {
                Assert.True(step < 400, $"Walking to ({targetX}, {targetY}), hero stopped at {player.Hero}.");
                var (hx, hy) = player.Hero;
                Hold(hy != targetY ? (hy > targetY ? "up" : "down") : (hx > targetX ? "left" : "right"), 1);
            }
        }

        WalkTo(272, 272);
        var beforePush = player.Hero;
        Hold("left", 16);
        Assert.Equal(beforePush, player.Hero);

        var bgBefore = SnapshotBackground(cpu, HudRow0);
        var hud0Before = ScreenRow(cpu, HudRow0);
        Assert.Equal((0, 54 * 8), cpu.ShownScroll(HudRow0 * 8));
        Assert.True(hud0Before.Any(tile => tile != 0), "Split HUD row 0 did not show status before offline dialogue.");

        // Press A facing left toward villager: opens classic 2-row fallback box covering HUD rows too.
        Hold("a", 3);
        Step(70);
        Assert.True(ScreenRow(cpu, OfflineBoxTop).Skip(2).Take(11).Any(tile => tile != 0), "Offline dialogue line 1 ('A WAND LIES') did not render.");
        Assert.True(ScreenRow(cpu, OfflineBoxTop + 1).Skip(2).Take(5).Any(tile => tile != 0), "Offline dialogue line 2 ('EAST.') did not render.");
        Assert.True(ScreenRow(cpu, HudRow0).All(tile => tile == 0), "Offline fallback box did not cover split HUD row 0.");
        Assert.True(ScreenRow(cpu, HudRow1).All(tile => tile == 0), "Offline fallback box did not cover split HUD row 1.");

        // Press A again to close: restores scrolling scene and split HUD.
        Hold("a", 3);
        Step(70);
        Assert.Equal(bgBefore, SnapshotBackground(cpu, HudRow0));
        Assert.Equal(hud0Before, ScreenRow(cpu, HudRow0));
        Assert.Equal(0, run.ByteAt(bundle.Manifest.Protocol.Fields.Connected));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public async Task Connected_NES_manifest_exposes_dialogue_and_bark_and_both_run_cleanly_over_the_scrolling_world()
    {
        await using var game = await EmberwickAIHeadlessGame.StartAsync(NesUnderTest.Instance);
        var cpu = NesUnderTest.Cpu(game.Run);
        var manifest = game.Runtime.Manifest;

        // Manifest exposes PRG-RAM protocol and full-width (30-col) AIDialogue and AIBark UI contracts, plus prompt & all 7 scenes.
        Assert.Equal("nes", manifest.Target);
        Assert.Equal("PRG-RAM", manifest.Protocol.Region);
        Assert.NotNull(manifest.Ui?.Dialogue);
        Assert.Equal((30, 6, 60, "PRG-RAM"), (manifest.Ui!.Dialogue!.Cols, manifest.Ui.Dialogue.Rows, manifest.Ui.Dialogue.OptionChars, manifest.Ui.Dialogue.Region));
        Assert.NotNull(manifest.Ui.Bark);
        Assert.Equal((30, 60, 1, "PRG-RAM"), (manifest.Ui.Bark!.Cols, manifest.Ui.Bark.MaxChars, manifest.Ui.Bark.HudRow, manifest.Ui.Bark.Region));
        Assert.Equal(["World", "Entry", "WestHall", "Vault", "Hall", "Chasm", "Lair", "House", "Cellar", "Beach"], game.Runtime.GetWorldSummary().Scenes.Select(s => s.Name));
        Assert.Single(game.Runtime.LoadPrompts(), prompt => prompt.Role == "CompanionActions");

        // Wait for the boot HUD feed (96 split-HUD cells at 8/frame) to finish blanking row 1 before checking bark.
        await game.StepAsync(20);

        // AIBark renders non-blocking full-width (> 18 chars) commentary onto split HUD row 1 while hero continues walking freely.
        Assert.True(ScreenRow(cpu, HudRow1).All(tile => tile == 0), "Split HUD row 1 should start blank before bark.");
        Assert.Equal((0, 55 * 8), cpu.ShownScroll(HudRow1 * 8));
        var bark = await game.CallToolAsync("hud_bark", new JsonObject { ["text"] = "WATCH THE SLIMES IN THE CAVE!" });
        Assert.Equal("shown", bark["status"]!.GetValue<string>());
        await game.StepAsync(12);
        var heroBeforeWalk = game.Player.Hero;
        await game.HoldAsync("right", 8);
        Assert.True(game.Player.Hero.X > heroBeforeWalk.X, "Hero should walk freely while AIBark is showing.");
        var barkRow = ScreenRow(cpu, HudRow1);
        Assert.True(barkRow.Skip(1).Take(18).Any(tile => tile != 0), "AIBark text did not render on split HUD row 1.");
        Assert.True(barkRow.Skip(19).Take(11).Any(tile => tile != 0), "AIBark text did not use the full 30-column NES width past column 18.");

        // After default bark duration expires, split HUD row 1 clears back to blank across all 30 columns.
        await game.StepAsync(220);
        Assert.True(ScreenRow(cpu, HudRow1).All(tile => tile == 0), "AIBark did not clear split HUD row 1 after expiring.");

        // Long AIBark (> 30 cols, <= 60): shows start while hero walks, scrolls across split HUD row 1, refuses busy mid-scroll, then clears.
        const string longBark = "Watch out for the slime hiding behind that big bush!";
        var scrolledBark = await game.CallToolAsync("hud_bark", new JsonObject { ["text"] = longBark });
        Assert.Equal("shown", scrolledBark["status"]!.GetValue<string>());
        await game.StepAsync(12);
        var heroBeforeScrollWalk = game.Player.Hero;
        await game.HoldAsync("left", 8);
        Assert.True(game.Player.Hero.X < heroBeforeScrollWalk.X, "Hero should walk freely while long AIBark scrolls.");
        var scrollStartRow = ScreenRow(cpu, HudRow1);
        Assert.True(scrollStartRow.Skip(1).Take(30).Any(tile => tile != 0), "Long AIBark did not render its start on split HUD row 1.");

        // Advance until the row shifts (past the 240-frame start hold, 8 frames a character of the 30-column first window) and
        // verify overlapping bark is refused as busy.
        var scrollMidRow = scrollStartRow;
        for (var waited = 0; waited < 300 && scrollMidRow.SequenceEqual(scrollStartRow); waited += 10)
        {
            await game.StepAsync(10);
            scrollMidRow = ScreenRow(cpu, HudRow1);
        }

        Assert.True(scrollMidRow.Skip(1).Take(30).Any(tile => tile != 0), "Long AIBark vanished before finishing its scroll.");
        Assert.NotEqual(scrollStartRow, scrollMidRow);
        var busyBark = await game.CallToolAsync("hud_bark", new JsonObject { ["text"] = "Too soon!" });
        Assert.Equal("rejected_busy", busyBark["status"]!.GetValue<string>());

        // Wait past remaining scroll steps and the 60-tick end hold -> split HUD row 1 clears back to blank across all 30 columns.
        for (var waited = 0; waited < 700 && !ScreenRow(cpu, HudRow1).All(tile => tile == 0); waited += 10)
        {
            await game.StepAsync(10);
        }

        Assert.True(ScreenRow(cpu, HudRow1).All(tile => tile == 0), "Long AIBark did not clear split HUD row 1 after scrolling.");

        // Teleport Lyra near the hero and have her follow.
        await game.CallToolAsync("companion_teleport", new JsonObject { ["room"] = "World", ["targetX"] = 320, ["targetY"] = 288 });
        game.Player.PlaceHero(288, 288, "Right");
        await game.CallToolAsync("companion_follow", new JsonObject());
        await game.StepAsync(30);
        var hud0Before = ScreenRow(cpu, HudRow0);
        Assert.True(hud0Before.Any(tile => tile != 0), "Split HUD row 0 should show status before AIDialogue.");

        // Press Select to open AIDialogue (6-row cover over the 2-row split HUD), deliver a 2-page reply at 30x6 with a wide phrase (> 36 chars).
        var cursor = game.Runtime.CreateEventCursor();
        await game.HoldAsync("select", 3);
        await game.StepAsync(60);
        var talkEvent = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(5), onlyDialogue: true);
        Assert.Equal(("dialogue", "Talk"), (talkEvent.Reason, talkEvent.Dialogue!.ReqKind));

        const string widePhrase = "Tell me where the hidden wand lies across Emberwick";
        var reply = await game.CallToolAsync("dialogue_reply", new JsonObject
        {
            ["text"] = "Line one of page one for Lyra across the full thirty column NES dialogue box. Adding plenty of extra words so that the six wide rows fill cleanly and wrap smoothly onto page two of the reply here.",
            ["options"] = new JsonArray(widePhrase, "Let us go"),
        });
        Assert.Equal("replied", reply["status"]!.GetValue<string>());
        Assert.Equal(2, reply["pageCount"]!.GetValue<int>());
        await game.StepAsync(50);

        // Page 1 shows text across the full 30-column 6-row box (including columns past 18 and rows that cover the HUD).
        var page1Row0 = ScreenRow(cpu, AIDialogueTop);
        var page1HudRow0 = ScreenRow(cpu, HudRow0);
        Assert.True(page1Row0.Skip(1).Take(18).Any(tile => tile != 0), "AIDialogue page 1 top row did not render.");
        Assert.True(page1Row0.Skip(19).Take(12).Any(tile => tile != 0), "AIDialogue page 1 top row did not use NES columns past 18.");
        Assert.True(page1HudRow0.Skip(1).Take(18).Any(tile => tile != 0), "AIDialogue page 1 did not render into covered HUD row 0.");
        Assert.True(page1HudRow0.Skip(19).Take(12).Any(tile => tile != 0), "AIDialogue page 1 covered HUD row 0 did not use NES columns past 18.");

        // Press A -> ViewSwap to page 2.
        await game.HoldAsync("a", 3);
        await game.StepAsync(50);
        Assert.NotEqual(page1Row0, ScreenRow(cpu, AIDialogueTop));

        // Press A -> ViewSwap to choice menu, then A -> select phrase 0 (51 chars, > 36, <= 60).
        await game.HoldAsync("a", 3);
        await game.StepAsync(50);
        var saidCursor = game.Runtime.CreateEventCursor();
        await game.HoldAsync("a", 3);
        await game.StepAsync(50);
        var saidEvent = await game.Runtime.WaitForEventsAsync(saidCursor, TimeSpan.FromSeconds(5), onlyDialogue: true);
        Assert.Equal(("dialogue", "Said"), (saidEvent.Reason, saidEvent.Dialogue!.ReqKind));
        Assert.Equal(widePhrase, saidEvent.Dialogue.Said);

        var followUp = await game.CallToolAsync("dialogue_reply", new JsonObject { ["text"] = "Onward across Emberwick!" });
        Assert.Equal("replied", followUp["status"]!.GetValue<string>());
        await game.StepAsync(40);

        // Press B -> closes AIDialogue cleanly and restores split HUD row 0 and blank HUD row 1.
        await game.HoldAsync("b", 3);
        await game.StepAsync(70);
        Assert.Equal(hud0Before, ScreenRow(cpu, HudRow0));
        Assert.True(ScreenRow(cpu, HudRow1).All(tile => tile == 0), "Split HUD row 1 was not clean after closing AIDialogue.");
        Assert.Equal(0, game.Run.Resets);
        game.Run.AssertVideoSafe();
    }
}
