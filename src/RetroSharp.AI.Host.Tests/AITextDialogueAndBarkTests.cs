namespace RetroSharp.AI.Host.Tests;

using Xunit;

public sealed class AITextDialogueAndBarkTests
{
    [Fact]
    public void TextFormatter_normalizes_accents_punctuation_adapts_casing_and_rejects_unrepresentable_chars_without_space()
    {
        const string upperFont = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> ";
        const string lowerFont = "abcdefghijklmnopqrstuvwxyz0123456789 .!?";
        const string mixedFont = "AaBbCcEeNnHhOoLl 0123456789!";
        const string noSpaceFont = "ABCDEF";

        Assert.Equal("HOLA CANON! QUE TAL? 'SI'", AITextFormatter.Normalize("¡Hola cañón! ¿Qué tal? “Sí”", upperFont));
        Assert.Equal("HOLA! QUE TAL?", AITextFormatter.NormalizeLine("¡Hola!  ¿Qué\ntal?", upperFont));
        Assert.Equal("hola canon!  si ", AITextFormatter.Normalize("¡Hola cañón! “Sí”", lowerFont));
        Assert.Equal("Hola!", AITextFormatter.Normalize("Hola!", mixedFont));

        var wrapped = AITextFormatter.WrapLines("SUPERLONGWORDHERE hi there", lineWidth: 10, upperFont);
        Assert.Equal(["SUPERLONGW", "ORDHERE HI", "THERE"], wrapped);
        Assert.Equal("A\nB", AITextFormatter.Normalize("a\r\nb", upperFont));

        // Charset without space must reject unrepresentable characters instead of guessing an arbitrary glyph,
        // while inverted punctuation (¡/¿) is dropped cleanly without needing a space fallback.
        Assert.Equal("CAFE", AITextFormatter.Normalize("¡¿Café", noSpaceFont));
        Assert.Throws<ArgumentException>(() => AITextFormatter.Normalize("Café!", noSpaceFont));
        Assert.Throws<ArgumentException>(() => AITextFormatter.Normalize("Hi", string.Empty));
    }

    [Fact]
    public void A_reply_of_more_pages_than_the_limit_is_refused_instead_of_cut()
    {
        const string font = "ABCDEFGHIJKLMNOPQRSTUVWXYZ ";
        var error = Assert.Throws<ArgumentException>(() => AITextFormatter.Paginate("ONE TWO THREE", rows: 1, cols: 5, font, maxPages: 2));
        Assert.Contains("3 pages", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, AITextFormatter.Paginate("ONE TWO THREE", rows: 1, cols: 5, font, maxPages: 3).Pages.Count);
    }

    [Fact]
    public void An_option_longer_than_the_limit_or_past_its_count_is_refused_instead_of_cut()
    {
        const string font = "ABCDEFGHIJKLMNOPQRSTUVWXYZ ";
        var wide = Assert.Throws<ArgumentException>(() => AITextFormatter.PackOptions(["Llevame a la cueva"], maxOptions: 3, optionChars: 17, font));
        Assert.Contains("'LLEVAME A LA CUEVA' is 18 characters", wide.Message, StringComparison.Ordinal);
        Assert.Contains("at most 17 characters", wide.Message, StringComparison.Ordinal);
        var many = Assert.Throws<ArgumentException>(() => AITextFormatter.PackOptions(["A", "B", "C", "D"], maxOptions: 3, optionChars: 17, font));
        Assert.Contains("4 options", many.Message, StringComparison.Ordinal);
        Assert.Contains("at most 3", many.Message, StringComparison.Ordinal);
        Assert.Equal(["LLEVAME A LA CUEV", "A", "B"], AITextFormatter.PackOptions(["Llevame a la cuev", "a", "b"], maxOptions: 3, optionChars: 17, font));
    }

    [Fact]
    public async Task Dialogue_reply_uses_manifest_enum_codes_services_view_swaps_and_clears_stale_preload()
    {
        // Use non-default enum codes (ViewSwap=9, Page=4, Menu=7, viewSwapMenuArg=99) to prove zero hardcoded enum numbers!
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(
            includeUi: true,
            viewSwapCode: 9,
            pageViewCode: 4,
            menuViewCode: 7,
            viewSwapMenuArg: 99));
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();

        // Preload proactive dialogue first (SPSC: host advances proactiveSeq, never writes ackProactiveSeq or proactiveResult)
        var preloadOk = await session.PreloadDialogueAsync("Watch out ahead!", dialogueOptions: ["Go", "Wait"]);
        Assert.False(preloadOk.RejectedBusy);
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.DlgProactiveSeqAddress));
        Assert.Equal((byte)0, ram.ReadByte(TestFixtures.DlgAckProactiveSeqAddress));
        Assert.Equal((byte)0, ram.ReadByte(TestFixtures.DlgProactiveResultAddress));
        Assert.True(session.HasPendingDialoguePreload);

        // Preload while dialogue modal is active (ShowingPage=2) is rejected atomically under gate with zero RAM writes
        ram.WriteByte(TestFixtures.DlgStateAddress, 2);
        ram.ClearWrites();
        var preloadBusy = await session.PreloadDialogueAsync("Should not overwrite!");
        Assert.True(preloadBusy.RejectedBusy);
        Assert.Empty(ram.Writes);
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.DlgProactiveSeqAddress));

        // Player opens Talk (reqSeq=1, reqKind=Talk(1))
        ram.WriteByte(TestFixtures.DlgStateAddress, 1); // WaitingAI
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 1);
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 1); // Talk
        ram.ClearWrites();

        var reply = await session.ReplyDialogueAsync(
            text: string.Empty,
            explicitPages: ["Page one line one", "Page two text here"],
            dialogueOptions: ["Follow me", "Stay here"]);

        Assert.Equal(2, reply.PageCount);
        Assert.Equal(2, reply.OptionCount);
        Assert.False(session.HasPendingDialoguePreload);

        // respSeq must be written LAST after row buffers and metadata; viewKind uses manifest's Page code (4)
        Assert.Equal(TestFixtures.DlgRespSeqAddress, ram.Writes[^1].Address);
        Assert.Equal([1], ram.Writes[^1].Data);
        Assert.Equal((byte)4, ram.ReadByte(TestFixtures.DlgViewKindAddress));
        Assert.Equal((byte)0, ram.ReadByte(TestFixtures.DlgPageIndexAddress));
        Assert.Equal((byte)2, ram.ReadByte(TestFixtures.DlgPageCountAddress));
        Assert.Equal((byte)2, ram.ReadByte(TestFixtures.DlgOptionCountAddress));
        Assert.Equal("PAGE ONE LINE ONE ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));

        // ROM requests ViewSwap (code 9 from manifest) to Page 1 (reqArg=1, reqSeq=2)
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 9);
        ram.WriteByte(TestFixtures.DlgReqArgAddress, 1);
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 2);
        ram.ClearWrites();

        Assert.True((await session.ServiceDialogueRequestAsync()).Served);
        Assert.Equal(TestFixtures.DlgRespSeqAddress, ram.Writes[^1].Address);
        Assert.Equal((byte)2, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal((byte)4, ram.ReadByte(TestFixtures.DlgViewKindAddress));
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.DlgPageIndexAddress));
        Assert.Equal("PAGE TWO TEXT HERE", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));

        // ROM requests ViewSwap to Menu (reqArg=viewSwapMenuArg=99, reqSeq=3)
        ram.WriteByte(TestFixtures.DlgReqArgAddress, 99);
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 3);

        Assert.True((await session.ServiceDialogueRequestAsync()).Served);
        Assert.Equal((byte)3, ram.ReadByte(TestFixtures.DlgRespSeqAddress));
        Assert.Equal((byte)7, ram.ReadByte(TestFixtures.DlgViewKindAddress));
        Assert.Equal("FOLLOW ME         ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        Assert.Equal("STAY HERE         ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow1Address, 18));

        // Calling ServiceDialogueRequestAsync again with no new reqSeq is a no-op
        Assert.False((await session.ServiceDialogueRequestAsync()).Served);

        // ReadDialogueStateAsync batches all dialogue header fields in one RAM read and resolves manifest names
        ram.WriteByte(TestFixtures.DlgProactiveResultAddress, 3); // Superseded
        ram.ResetReadCount();
        var dlgSnapshot = await session.ReadDialogueStateAsync();
        Assert.Equal(1, ram.ReadCallCount);
        Assert.Equal("WaitingAI", dlgSnapshot.State);
        Assert.Equal("ViewSwap", dlgSnapshot.ReqKind);
        Assert.Equal("Menu", dlgSnapshot.ViewKind);
        Assert.Equal("Superseded", dlgSnapshot.ProactiveResult);
        Assert.Equal((byte)3, dlgSnapshot.RespSeq);
    }

    [Fact]
    public async Task A_reply_with_no_text_opens_on_its_menu_and_a_Said_request_carries_the_players_words()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: true, pageViewCode: 4, menuViewCode: 7));
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();

        // A talk answered with phrases only: the menu is the first view.
        ram.WriteByte(TestFixtures.DlgStateAddress, 1); // WaitingAI
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 1);
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 1); // Talk
        await session.ReplyDialogueAsync(text: string.Empty, dialogueOptions: ["Tell me a joke", "Wait here"]);
        Assert.Equal((byte)7, ram.ReadByte(TestFixtures.DlgViewKindAddress));
        Assert.Equal((byte)2, ram.ReadByte(TestFixtures.DlgOptionCountAddress));
        Assert.Equal("TELL ME A JOKE    ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
        Assert.Equal("WAIT HERE         ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow1Address, 18));

        // The ROM says 21 characters across its two said rows: the host reads exactly those, and only for a Said request.
        var typed = "WHAT IS IN THE CAVE? XYZ"u8.ToArray();
        await ram.WriteRamAsync(TestFixtures.DlgSaid0Address, typed[..18]);
        await ram.WriteRamAsync(TestFixtures.DlgSaid1Address, typed[18..]);
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 2);
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 2); // Said
        ram.WriteByte(TestFixtures.DlgReqArgAddress, 20);
        var said = await session.ReadDialogueStateAsync();
        Assert.Equal(("Said", "WHAT IS IN THE CAVE?"), (said.ReqKind, said.Said));

        // Once answered, or for another request, the said rows are no request: the player may be typing the next text.
        ram.WriteByte(TestFixtures.DlgRespSeqAddress, 2);
        Assert.Null((await session.ReadDialogueStateAsync()).Said);
        ram.WriteByte(TestFixtures.DlgReqSeqAddress, 3);
        ram.WriteByte(TestFixtures.DlgReqKindAddress, 1); // Talk
        Assert.Null((await session.ReadDialogueStateAsync()).Said);

        // A proactive dialogue with no text opens on its menu too.
        ram.WriteByte(TestFixtures.DlgStateAddress, 0); // Closed
        await session.PreloadDialogueAsync(string.Empty, dialogueOptions: ["Hi Lyra"]);
        Assert.Equal((byte)7, ram.ReadByte(TestFixtures.DlgViewKindAddress));
        Assert.Equal("HI LYRA           ", TestFixtures.ReadAscii(ram, TestFixtures.DlgRow0Address, 18));
    }

    [Fact]
    public async Task A_bark_shows_whole_on_its_row_and_one_sent_while_it_shows_is_refused_busy()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: true));
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        // The game ran before this host connected: its last bark, 7, is shown and over.
        ram.WriteByte(TestFixtures.BarkSeqAddress, 7);
        ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, 7);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();
        ram.ClearWrites();

        var first = await session.ShowBarkAsync("Watch  out, slimes!");
        Assert.Equal(new AIBarkResult("WATCH OUT, SLIMES!", AIBarkStatus.Shown), first);

        // SPSC: barkSeq is committed last, and the host never writes the ROM's appliedBarkSeq or barkFrames.
        Assert.Equal(TestFixtures.BarkSeqAddress, ram.Writes[^1].Address);
        Assert.DoesNotContain(
            ram.Writes,
            w => w.Address is TestFixtures.BarkFramesAddress or TestFixtures.BarkAppliedSeqAddress);
        Assert.Equal((byte)120, ram.ReadByte(TestFixtures.BarkDurationAddress));
        Assert.Equal((byte)8, ram.ReadByte(TestFixtures.BarkSeqAddress));
        Assert.Equal("WATCH OUT, SLIMES!", TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 18));

        // Back to back: the ROM has not taken the first bark yet, so the second is refused and the first stays whole.
        ram.ClearWrites();
        Assert.Equal(new AIBarkResult("BOSS AHEAD!", AIBarkStatus.RejectedBusy), await session.ShowBarkAsync("Boss ahead!"));
        Assert.Empty(ram.Writes);

        // The ROM shows it: still refused while frames are left.
        ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, 8);
        ram.WriteByte(TestFixtures.BarkFramesAddress, 60);
        Assert.Equal(AIBarkStatus.RejectedBusy, (await session.ShowBarkAsync("Boss ahead!")).Status);
        Assert.Equal("WATCH OUT, SLIMES!", TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 18));

        // Once the first bark has had its frames, the next one shows.
        ram.WriteByte(TestFixtures.BarkFramesAddress, 0);
        Assert.Equal(AIBarkStatus.Shown, (await session.ShowBarkAsync("Boss ahead!")).Status);
        Assert.Equal((byte)9, ram.ReadByte(TestFixtures.BarkSeqAddress));
        Assert.Equal("BOSS AHEAD!       ", TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 18));
    }

    [Fact]
    public async Task A_bark_sent_while_the_game_is_busy_is_held_and_one_more_is_refused_busy()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: true));
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();

        // The game becomes busy after ConnectAsync (no intervening poll): ShowBarkAsync reads the live mailbox busy bit.
        ram.WriteByte(TestFixtures.BusyAddress, 1);

        // The bark is committed, and the answer says it waits for the game to be free.
        Assert.Equal(new AIBarkResult("OFF WE GO, THEN!", AIBarkStatus.Held), await session.ShowBarkAsync("Off we go, then!"));
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.BarkSeqAddress));
        Assert.Equal("OFF WE GO, THEN!  ", TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 18));

        // A set busy bit does not pass the bark-row busy check: the ROM has not taken the held bark, so another one is
        // refused, and the held one stays whole.
        Assert.Equal(AIBarkStatus.RejectedBusy, (await session.ShowBarkAsync("Boots planted!")).Status);
        Assert.Equal("OFF WE GO, THEN!  ", TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 18));
    }

    // #4738: what the game logs while the companion's bark has not shown or still shows would bring a bark the row refuses:
    // the wait holds it until the row frees, and wakes then with it; the player's talk is never held.
    [Fact]
    public async Task A_wait_holds_the_games_events_while_the_bark_row_is_taken_but_not_the_players_talk()
    {
        await using var game = await FakeGame.StartAsync(ui: true);
        var cursor = game.Runtime.CreateEventCursor();

        await game.Runtime.Session.ShowBarkAsync("Slimes!");
        var barked = game.Clock.UtcNow;
        TestFixtures.EmitRomEvent(game.Ram, eventId: 4); // ChestOpened
        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(25), onlyDialogue: false);
        var held = game.Clock.UtcNow - barked;

        await game.Runtime.Session.ShowBarkAsync("Treasure!");
        var talked = game.Clock.UtcNow;
        TestFixtures.EmitRomEvent(game.Ram, eventId: 2);
        game.Ram.WriteByte(TestFixtures.DlgStateAddress, 1); // WaitingAI
        game.Ram.WriteByte(TestFixtures.DlgReqSeqAddress, 1);
        game.Ram.WriteByte(TestFixtures.DlgReqKindAddress, 1); // Talk
        var talk = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(25), onlyDialogue: false);

        Assert.Equal(("event", "ChestOpened"), (woke.Reason, Assert.Single(woke.Events).Event.Name));
        Assert.InRange(held, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.2)); // the bark's 120 frames
        Assert.Equal(("dialogue", TimeSpan.Zero), (talk.Reason, game.Clock.UtcNow - talked));
    }

    // An observation made while the bark shows waits for the row as an event does, and wakes once it frees.
    [Fact]
    public async Task A_wait_holds_an_observation_while_the_bark_row_is_taken()
    {
        await using var game = await FakeGame.StartAsync(perception: true, ui: true);
        var cursor = game.Runtime.CreateEventCursor();

        // The hero has stood still 5.5 s, half a second before it is noticed, when the companion barks for 2 s.
        await game.ServeAsync(steps: 330);
        await game.Runtime.Session.ShowBarkAsync("Statue?");
        var barked = game.Clock.UtcNow;
        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(25), onlyDialogue: false);

        Assert.Equal(("observation", "player_idle"), (woke.Reason, Assert.Single(woke.SyntheticEvents).Name));
        Assert.InRange(game.Clock.UtcNow - barked, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.2));
    }

    // The wait's deadline bounds the hold: a bark held while the game is not in play takes the row for as long as that
    // lasts, and the wait still ends when its client asked, with what it held.
    [Fact]
    public async Task The_deadline_ends_a_wait_that_the_bark_row_holds()
    {
        await using var game = await FakeGame.StartAsync(ui: true);
        var cursor = game.Runtime.CreateEventCursor();
        game.Busy = true;
        game.RunFrame();
        Assert.Equal(AIBarkStatus.Held, (await game.Runtime.Session.ShowBarkAsync("Off we go!")).Status);
        var barked = game.Clock.UtcNow;

        TestFixtures.EmitRomEvent(game.Ram, eventId: 4); // ChestOpened
        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(3), onlyDialogue: false);

        Assert.Equal(("event", TimeSpan.FromSeconds(3)), (woke.Reason, game.Clock.UtcNow - barked));
    }

    [Fact]
    public async Task A_bark_longer_than_its_row_scrolls_up_to_maxChars_and_longer_is_refused()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: true));
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();
        ram.ClearWrites();

        // Between cols + 1 (19) and maxChars (60): accepted and written across the full 60-byte barkText buffer.
        const string scrolling = "Watch out for the slime hiding nearby";
        Assert.Equal(37, scrolling.Length);
        var shown = await session.ShowBarkAsync(scrolling);
        Assert.Equal(new AIBarkResult("WATCH OUT FOR THE SLIME HIDING NEARBY", AIBarkStatus.Shown), shown);
        Assert.Equal(TestFixtures.BarkSeqAddress, ram.Writes[^1].Address);
        Assert.Equal("WATCH OUT FOR THE SLIME HIDING NEARBY".PadRight(60), TestFixtures.ReadAscii(ram, TestFixtures.BarkTextAddress, 60));

        // Longer than maxChars (61): refused naming its length and the 60-char limit, with zero RAM writes.
        ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, 1);
        ram.WriteByte(TestFixtures.BarkFramesAddress, 0);
        ram.ClearWrites();
        var tooLong = new string('A', 61);
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => session.ShowBarkAsync(tooLong));
        Assert.Contains($"'{tooLong}' is 61 characters", ex.Message, StringComparison.Ordinal);
        Assert.Contains("at most 60", ex.Message, StringComparison.Ordinal);
        Assert.Empty(ram.Writes);
    }

    [Fact]
    public async Task A_new_game_or_a_reloaded_state_blanks_the_bark_row()
    {
        var ram = TestFixtures.CreateInitializedRam(tick: 100);
        await using var runtime = new AIHostRuntime(
            TestFixtures.LoadEmberManifest(includeDialogue: false),
            ram,
            new EpisodicMemoryStore(),
            Path.GetTempPath(),
            clock: new FakeAIHostClock());
        await runtime.ConnectAsync();
        await runtime.Session.ShowBarkAsync("Wand on B");
        ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, 1);
        ram.WriteByte(TestFixtures.BarkFramesAddress, 100);

        // An event that does not start a new game leaves the bark showing.
        TestFixtures.EmitRomEvent(ram, eventId: 2);
        await runtime.PollAndRecordAsync();
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.BarkSeqAddress));

        // AI.EmitNewGame's event: the host commits a bark of 0 frames, for which the ROM's AIBark.Update blanks the row.
        TestFixtures.EmitRomEvent(ram, eventId: 3);
        Assert.Contains((await runtime.PollAndRecordAsync()).Events, ev => ev.StartsNewGame);
        Assert.Equal((byte)2, ram.ReadByte(TestFixtures.BarkSeqAddress));
        Assert.Equal((byte)0, ram.ReadByte(TestFixtures.BarkDurationAddress));

        // A reloaded state (the tick goes back) blanks it too.
        ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, 2);
        ram.WriteByte(TestFixtures.BarkDurationAddress, 120);
        ram.WriteUInt16(TestFixtures.TickAddress, 50);
        Assert.True((await runtime.PollAndRecordAsync()).Resynced);
        Assert.Equal((byte)3, ram.ReadByte(TestFixtures.BarkSeqAddress));
        Assert.Equal((byte)0, ram.ReadByte(TestFixtures.BarkDurationAddress));
    }

    [Fact]
    public async Task Host_and_tool_catalog_use_manifest_cols_for_wide_targets()
    {
        const int cols = 30;
        const int optionChars = 60;
        const ushort dlgBase = 0xC200;
        const ushort barkBase = 0xC400;

        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(
            target: "nes",
            cols: cols,
            rows: 6,
            optionChars: optionChars,
            dlgMailboxAddress: dlgBase,
            barkMailboxAddress: barkBase));
        var dlg = manifest.Ui!.Dialogue!.Fields;
        var barkText = manifest.Ui.Bark!.Fields.BarkText;

        var catalog = new AIToolCatalog(manifest);
        var replyTool = catalog.Tools.Single(t => t.Name == "dialogue_reply");
        var barkTool = catalog.Tools.Single(t => t.Name == "hud_bark");
        Assert.Contains("6x30", replyTool.Description, StringComparison.Ordinal);
        Assert.Contains("60 chars max", replyTool.InputSchema["properties"]!["options"]!["description"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("at most 60 characters", barkTool.Description, StringComparison.Ordinal);
        Assert.Contains("up to 30 characters", barkTool.Description, StringComparison.Ordinal);
        Assert.Contains("at most 60 characters", barkTool.InputSchema["properties"]!["text"]!["description"]!.GetValue<string>(), StringComparison.Ordinal);

        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();

        // Bark up to 30 chars (static) and between 31 and 60 chars (scrolling) succeed; 61 chars is refused naming the 60-char limit.
        const string wideBark = "WATCH THE SLIMES IN THIS CAVE!";
        Assert.Equal(30, wideBark.Length);
        var shown = await session.ShowBarkAsync(wideBark);
        Assert.Equal(AIBarkStatus.Shown, shown.Status);
        Assert.Equal(wideBark.PadRight(60), TestFixtures.ReadAscii(ram, barkText, 60));

        ram.WriteByte(manifest.Ui.Bark.Fields.AppliedBarkSeq, 1);
        ram.WriteByte(manifest.Ui.Bark.Fields.BarkFrames, 0);
        const string scrollingBark = "WATCH OUT, SLIMES ARE HIDING UNDERNEATH THAT BIG BUSH BY YOU";
        Assert.Equal(60, scrollingBark.Length);
        var scrolled = await session.ShowBarkAsync(scrollingBark);
        Assert.Equal(AIBarkStatus.Shown, scrolled.Status);
        Assert.Equal(scrollingBark, TestFixtures.ReadAscii(ram, barkText, 60));

        ram.WriteByte(manifest.Ui.Bark.Fields.AppliedBarkSeq, 2);
        ram.WriteByte(manifest.Ui.Bark.Fields.BarkFrames, 0);
        var barkTooLong = await Assert.ThrowsAsync<ArgumentException>(() => session.ShowBarkAsync(new string('W', 61)));
        Assert.Contains("at most 60 characters", barkTooLong.Message, StringComparison.Ordinal);

        // Dialogue wraps at 30 columns and packs a 55-char option across row0 and row3.
        ram.WriteByte(dlg.State, 1); // WaitingAI
        ram.WriteByte(dlg.ReqSeq, 1);
        ram.WriteByte(dlg.ReqKind, 1); // Talk
        const string longOption = "WHERE IS THE HIDDEN WAND IN THE NORTHEASTERN MEADOW NOW";
        Assert.InRange(longOption.Length, 37, optionChars);
        await session.ReplyDialogueAsync(
            "THE CAVE LIES EAST PAST THE OLD MILL",
            dialogueOptions: [longOption]);
        Assert.Equal("THE CAVE LIES EAST PAST THE   ", TestFixtures.ReadAscii(ram, dlg.Rows[0], cols));
        Assert.Equal("OLD MILL                      ", TestFixtures.ReadAscii(ram, dlg.Rows[1], cols));

        // Menu ViewSwap writes option across row0 (30) and row3 (remaining 25).
        ram.WriteByte(dlg.ReqKind, 3); // ViewSwap
        ram.WriteByte(dlg.ReqArg, 255); // Menu
        ram.WriteByte(dlg.ReqSeq, 2);
        Assert.True((await session.ServiceDialogueRequestAsync()).Served);
        Assert.Equal(longOption[..cols], TestFixtures.ReadAscii(ram, dlg.Rows[0], cols));
        Assert.Equal(longOption[cols..].PadRight(cols), TestFixtures.ReadAscii(ram, dlg.Rows[3], cols));

        // Said spanning > 36 chars decodes cleanly across 30-byte said0 + said1.
        var typed = "HELLO LYRA, CAN YOU LEAD ME TO THE HIDDEN WAND CHEST?"u8.ToArray();
        await ram.WriteRamAsync(dlg.Said[0], typed[..cols]);
        await ram.WriteRamAsync(dlg.Said[1], typed[cols..]);
        ram.WriteByte(dlg.ReqSeq, 3);
        ram.WriteByte(dlg.ReqKind, 2); // Said
        ram.WriteByte(dlg.ReqArg, (byte)typed.Length);
        var state = await session.ReadDialogueStateAsync();
        Assert.Equal("HELLO LYRA, CAN YOU LEAD ME TO THE HIDDEN WAND CHEST?", state.Said);
    }
}
