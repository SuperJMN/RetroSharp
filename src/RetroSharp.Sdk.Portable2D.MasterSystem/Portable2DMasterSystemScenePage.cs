namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The page that covers the scene (<see cref="SdkScenePageOperation"/>, #3705) on the Master System and the Game Gear (#3746). The VDP has one
/// name table, so the page takes it: the frame wait that finds the state asking for the other screen turns the display
/// off in its vertical blank and writes the name table for it, blank for the page, or the scene as it was, and the
/// display comes back on in the vertical blank that frame wait goes on to, with the scroll, the prints and the sprites
/// of the screen it now shows. Under a camera that streams an axis (<see cref="Streamed"/>) the page is the whole
/// name table; over a scene no camera streams (#3942) it is the name table's first rows (<see cref="Rows"/>), those
/// above the HUD's, which keep the HUD. Either way the scene comes back through the one routine that writes its cells
/// again as the scene holds them now (<see cref="Portable2DMasterSystemCamera.EmitWriteSceneIfZero"/>, #3971): its own cells,
/// those the program collected and changed, and those it printed. While the page shows, the scroll registers hold
/// the screen's corner, the camera's shadow stays as it was, and what writes the scene's name table is held: the
/// camera takes no step, from the call that sends the writes to the page, and is not placed, and a restart writes
/// nothing. The camera's position, cursors and edge lists, the collected and changed cells and the
/// queue of redraws, drained before the page takes the name table, are those the scene comes back with.
/// <para>
/// A page that takes the HUD's rows too (the state's bit 2, #4282, #4290): under
/// a camera that streams, the HUD is sprites over the name table's rows at its screen rows, and hides while they are
/// the page's (<see cref="CoversHud"/>); over a scene no camera streams it is the name table's last rows, which the
/// page clears and prints on while the HUD's kept cells wait, and which are written again from those cells, whole,
/// when the page leaves them (<see cref="CoversHudRows"/>).
/// </para>
/// <para>
/// A page over a band of rows (the operation's second operand, #3704, #4012), a dialogue box above the HUD, in a program
/// that has one (<see cref="ShowsBand"/>): the VDP takes its vertical scroll once a frame, so the box cannot be a map
/// of its own shown from a line, and its cells are the scene's own under the camera. The frame wait that finds the
/// band asked for starts a job of the camera's (<see cref="Portable2DMasterSystemRam.SceneRowsBlock"/>, #3975): the name
/// table's rows the screen shows from the band's first row to the playfield's last (<see cref="PlayfieldRows"/>),
/// written one in each vertical blank, blank; the page's prints wait for the last and then land at their screen
/// cells' places under the scroll (<see cref="PlaceLabel"/>); and the frame wait that finds the scene asked for starts
/// the same job with the scene's cells. The display stays on and the scroll is the scene's throughout, and what holds
/// the scene's name table under the whole page holds it under the box.
/// </para>
/// </summary>
internal sealed class Portable2DMasterSystemScenePage
{
    /// <summary>
    /// The routine that places a print of the page under the scroll, in a program whose page shows over a band of rows.
    /// </summary>
    internal const string PlaceLabel = "page_place";

    private const string PublishLabel = "page_publish";

    // What the name table shows (Ram.Shown): the page, whole or over its band, a band's rows being written, or a page
    // still to blank for its next use.
    private const byte ShowsPage = 1;
    private const byte WritesBand = 2;
    private const byte ShowsStalePage = 3;

    // The state's bit of a page that covers the HUD's rows, which Ram.Hud holds while the name table's rows at the HUD's
    // are a page's.
    private const byte HudCovers = 4;

    private readonly IZ80FamilyCodeBuilder builder;
    private readonly IMasterSystemHardwarePrimitives hardware;
    private readonly MasterSystemProfile profile;
    private readonly Portable2DMasterSystemRam ram;
    private readonly SdkCameraStreamingFeatures features;
    private readonly bool band;
    private readonly bool coversHud;
    private readonly bool isCalled;

    internal Portable2DMasterSystemScenePage(MasterSystemVideoSetup setup, Portable2DMasterSystemRam ram, Portable2DMasterSystemBackgroundSetup background)
    {
        builder = setup.Builder;
        hardware = setup.Hardware;
        profile = hardware.Profile;
        this.ram = ram;
        features = background.StaticSetup.Camera;
        band = background.TilemapSets.ShowsPageBand;
        coversHud = background.StaticSetup.CoversHud;
        isCalled = background.TilemapSets.ShowsPage;
        IsUsed = SdkFrameBoundaryProgram.PublishesPageOf(setup.WaitsForFrames, isCalled);
        PlayfieldRows = background.PlayfieldRows;
        if (setup.SetsScroll && background.TilemapSets.PageBandCall is { } bandCall)
        {
            throw new CompilerDiagnosticException(Diagnostics.At(
                bandCall, DiagnosticCodes.TargetConstructUnsupported, SdkRuntimeTilemapSets.VBlankScrollUnderBox(profile.DisplayName)));
        }
    }

    private Portable2DMasterSystemRam.ScenePageBlock Ram => ram.ScenePage.Required();

    // The band of rows a page over a band of rows has the camera write.
    private Portable2DMasterSystemRam.SceneRowsBlock BandRows => ram.SceneRows.Required();

    private byte NameTableWriteHigh => (byte)(hardware.VramWriteCommand(hardware.NameTableVramAddress) >> 8);

    private int NameTablePages => hardware.NameTableRows * hardware.NameTableRowBytes >> 8;

    // Whether the camera streams an axis of the scene, so that the page is the whole name table.
    private bool Streamed => features.StreamsColumns || features.StreamsRows;

    /// <summary>Whether the program shows its page over a band of rows, under a camera that streams its scene.</summary>
    internal bool ShowsBand => IsUsed && band;

    /// <summary>Whether the program sets the page its background shows and waits for frames, which publish it.</summary>
    internal bool IsUsed { get; }

    // The name table's rows the page takes, from the first: those above the HUD's over a scene no camera streams.
    private int Rows => Streamed ? hardware.NameTableRows : PlayfieldRows;

    /// <summary>
    /// Whether the page may cover the rows of the HUD too (the state's bit 2, #4282): it then records in
    /// <see cref="Portable2DMasterSystemRam.ScenePageBlock.Hud"/> whether the name table's rows at the HUD's are a page's, and a band's rows reach the
    /// screen's last (<see cref="Portable2DMasterSystemRam.SceneRowsBlock.HudBlank"/>).
    /// </summary>
    internal bool CoversHud => IsUsed && coversHud;

    /// <summary>
    /// Whether the rows such a page may cover are the HUD's own in the name table, its last, over a scene no camera
    /// streams (#4290), where a camera that streams draws the HUD with sprites. While <see cref="Portable2DMasterSystemRam.ScenePageBlock.Hud"/> is set the
    /// feed holds the HUD's kept cells; whatever clears it has written the
    /// HUD's rows again from them (<see cref="Portable2DMasterSystemCamera.HudWriteLabel"/>, or a band's job, whose stage finds
    /// them there).
    /// </summary>
    internal bool CoversHudRows => CoversHud && !Streamed;

    /// <summary>The rows of such a HUD, from the playfield's last to the screen's last.</summary>
    internal int HudRows => CoversHudRows ? profile.Capabilities.ScreenTiles.Height - PlayfieldRows : 0;

    /// <summary>The playfield's rows, the screen's above the HUD's, those a band that leaves the HUD writes to.</summary>
    internal int PlayfieldRows { get; }

    /// <summary>The page's state, for a program that calls the operation, after the camera's blocks.</summary>
    internal void ReserveRam(IZ80FamilyRamAllocator allocator)
    {
        if (isCalled)
        {
            ram.ReserveScenePage(allocator, IsUsed, ShowsBand, CoversHud);
        }
    }

    /// <summary>
    /// What a tool that places the console's frame in the scene needs of the page (<see cref="ScreenPublication.PageBandName"/>,
    /// #4465): <c>shown</c>, not zero while the name table holds a page's rows in place of the scene's, and, in a program
    /// whose page shows over a band of rows, <c>row</c>, the first screen row of the page's, 0 for a page over the whole
    /// screen.
    /// </summary>
    internal SdkPluginLinkedStorage Published(SdkPluginMemoryRegion region)
    {
        var fields = new List<SdkPluginLinkedField> { new("shown", SdkPluginLinkedStorage.Scalar("u8", region, Ram.Shown)) };
        if (ShowsBand)
        {
            fields.Add(new("row", SdkPluginLinkedStorage.Scalar("u8", region, Ram.Band)));
        }

        return SdkPluginLinkedStorage.Struct(ScreenPublication.PageBandName, fields);
    }

    /// <summary>
    /// The operation: the state the call gives holds from now on, and the next frame wait shows what it asks for. Where
    /// its first bit goes clear, the prints still pending were the page's and go; where it goes set over a page that
    /// still shows, that page is a new use's and the next frame wait blanks it. In a program with a band the call's
    /// row, the first the page shows from, holds with the state. Clobbers every register.
    /// </summary>
    internal void EmitSet(FunctionCall call, IZ80FamilyExpressionEmitter expressions, Portable2DMasterSystemTilemapWrites? prints)
    {
        expressions.EmitSourceExpressionToA(call.Parameters.First());
        var drop = builder.CreateLabel("page_set_drop");
        var done = builder.CreateLabel("page_set_done");
        builder.LoadBFromA();
        if (ShowsBand)
        {
            expressions.PushTemporaryBc();
            expressions.EmitSourceExpressionToA(call.Parameters.ElementAt(1));
            builder.StoreA(Ram.Row);
            expressions.PopTemporaryBc();
        }

        builder.LoadA(Ram.State);
        builder.LoadCFromA();
        builder.LoadAFromB();
        builder.StoreA(Ram.State);
        builder.Emit(0xA9); // XOR C
        builder.Emit(0x1F); // RRA
        builder.JumpRelative(0x30, done); // JR NC: the writes stay where they went
        builder.LoadAFromB();
        builder.Emit(0x1F); // RRA
        builder.JumpRelative(0x30, drop); // JR NC: they leave the page
        prints?.EmitKeepScenePrints();
        builder.LoadA(Ram.Shown);
        builder.OrAFromA();
        builder.JumpRelative(0x28, done); // JR Z: the page does not show yet, and comes blank
        builder.LoadAImmediate(ShowsStalePage);
        builder.StoreA(Ram.Shown);
        builder.JumpRelative(0x18, done); // JR
        builder.Label(drop);
        prints?.EmitDropPagePrints();
        builder.Label(done);
    }

    /// <summary>The frame wait's first work: the screen the state asks for, when the name table shows another.</summary>
    internal void EmitPublishCall()
    {
        if (IsUsed)
        {
            builder.JumpAbsolute(0xCD, PublishLabel); // CALL
        }
    }

    /// <summary>
    /// With interrupts off at the start of the frame wait's vertical blank, after its scroll: the display on again,
    /// when the publication left it off for this frame's picture.
    /// </summary>
    internal void EmitShowHeld()
    {
        if (!IsUsed)
        {
            return;
        }

        var shown = builder.CreateLabel("page_display_on");
        builder.LoadA(Ram.Held);
        builder.OrAFromA();
        builder.JumpRelative(0x28, shown); // JR Z
        builder.XorA();
        builder.StoreA(Ram.Held);
        hardware.EmitDisplayOnWithInterruptsOff();
        builder.Label(shown);
    }

    /// <summary>
    /// With interrupts off, in the frame wait's or a show's vertical blank: when the whole page shows, the scroll
    /// registers take the screen's corner, the Game Gear's window, and control goes to <paramref name="done"/>; else,
    /// as under a page over a band of rows, whose cells are the scene's under the camera, it falls through to the
    /// write of the scroll the program keeps. In a program whose scroll changes down the screen,
    /// <paramref name="showUnsplit"/> shows the page at one value.
    /// </summary>
    internal void EmitPageScroll(string done, Action<byte>? showUnsplit)
    {
        if (!IsUsed)
        {
            return;
        }

        var scene = builder.CreateLabel("page_scroll_scene");
        builder.LoadA(Ram.Shown);
        builder.OrAFromA();
        builder.JumpRelative(0x28, scene); // JR Z
        if (ShowsBand)
        {
            builder.LoadA(Ram.Band);
            builder.OrAFromA();
            builder.JumpRelative(0x20, scene); // JR NZ
        }

        var left = checked((byte)profile.WindowX);
        if (showUnsplit is not null)
        {
            showUnsplit(left);
        }
        else
        {
            hardware.EmitRegisterWriteWithInterruptsOff(8, left);
        }

        hardware.EmitRegisterWriteWithInterruptsOff(9, hardware.WindowScrollY);
        builder.JumpAbsolute(done);
        builder.Label(scene);
    }

    /// <summary>
    /// Returns from the routine being emitted while the page shows, or takes the writes before it shows (under
    /// Game.Run, from the cover to the loop's next mark): what writes the scene's name table is held, and the kept
    /// cells are the page's, not those a camera's edge would forget the scene's prints in (#3971).
    /// </summary>
    internal void EmitReturnWhileCovered()
    {
        if (IsUsed)
        {
            builder.LoadA(Ram.Shown);
            builder.OrAFromA();
            builder.Emit(0xC0); // RET NZ
            builder.LoadA(Ram.State);
            builder.Emit(0x1F); // RRA
            builder.Emit(0xD8); // RET C
        }
    }

    /// <summary>
    /// A = 0, as a scene activation's first transfer turns the display off to replace the name table: the page is
    /// gone with it. The state asks for no page then, since the request uncovered and, under Game.Run, the loop's mark
    /// has passed between the request and the load; and the publication's hold of the display is not set, since the
    /// frame wait that set it has cleared it. A band needs nothing here: the stage writes none of its rows while the
    /// activation is pending, the camera's reset at the activation's commit drops those it had left, and the frame
    /// waits that follow find the scene asked for over rows the name table still counts as a box's, and write them
    /// again from the new scene, before the game's first update in it. The activation leaves the rows of a HUD in the
    /// name table as they are (#4121): where they were a page's (<see cref="CoversHudRows"/>) they are written again
    /// here, with interrupts off as the transfer has them. A = 0 after it too.
    /// </summary>
    internal void EmitClose()
    {
        if (!IsUsed)
        {
            return;
        }

        builder.StoreA(Ram.Shown);
        if (CoversHudRows)
        {
            var none = builder.CreateLabel("page_close_hud");
            builder.LoadA(Ram.Hud);
            builder.OrAFromA();
            builder.JumpRelative(0x28, none); // JR Z
            builder.JumpAbsolute(0xCD, Portable2DMasterSystemCamera.HudWriteLabel); // CALL
            builder.Emit(0xF3); // DI
            builder.XorA();
            EmitStoreHud();
            builder.Label(none);
        }
        else
        {
            EmitStoreHud();
        }
    }

    // A = whether the name table's rows at the HUD's are a page's, HudCovers or 0, in a program whose page may
    // cover them: stored where the HUD's sprites, or the feed of its kept cells, read it. Keeps A and the flags.
    private void EmitStoreHud()
    {
        if (CoversHud)
        {
            builder.StoreA(Ram.Hud);
        }
    }

    /// <summary>
    /// In the stage of a band of the scene's rows, which waits while the page shows
    /// (<see cref="EmitReturnWhileCovered"/>): jumps to <paramref name="writes"/> when the band is the page's own, the
    /// rows of a box being written.
    /// </summary>
    internal void EmitJumpIfWritingBand(string writes)
    {
        if (ShowsBand)
        {
            builder.LoadA(Ram.Shown);
            builder.CompareImmediate(WritesBand);
            builder.JumpAbsolute(0xCA, writes); // JP Z
        }
    }

    /// <summary>
    /// In the camera's restart, where the page shows: jumps to <paramref name="restart"/> under a page over a band of
    /// rows, whose name table is the scene's and is written again as with no page; the band is gone with it, so the
    /// frame waits that follow open the box again, and <paramref name="printAgain"/> marks its prints to land again.
    /// The HUD's rows are the scene's again too, so a HUD hidden under a band over them shows (<see cref="CoversHud"/>),
    /// unless the state still asks for such a band, whose job, started by the next frame wait's publication before the
    /// HUD draws, hides it again.
    /// </summary>
    internal void EmitJumpIfBandAtRestart(string restart, Action printAgain)
    {
        if (!ShowsBand)
        {
            return;
        }

        var whole = builder.CreateLabel("page_restart_whole");
        builder.LoadA(Ram.Band);
        builder.OrAFromA();
        builder.JumpRelative(0x28, whole); // JR Z
        builder.XorA();
        builder.StoreA(Ram.Band);
        builder.StoreA(Ram.Shown);
        EmitStoreHud();
        printAgain();
        builder.JumpAbsolute(restart);
        builder.Label(whole);
    }

    /// <summary>
    /// page_publish, outside the vertical blank: nothing while the name table shows what the state asks for, the HUD's
    /// rows included where the page may cover them, or while a
    /// scene activation is pending, whose commit replaces it. Else, from the next vertical blank on with the display
    /// off: for the page, the edges the camera's last step left and the queued redraws are written, so nothing of
    /// the scene is left to land on the page, and the page's rows are cleared; for the scene, they are cleared of the
    /// page and the scene's cells are written again. The display stays off, held for the vertical blank
    /// the frame wait goes on to: the frame interrupt the long work held back comes as this returns, before that wait
    /// clears the flag it sets, so the wait ends at a vertical blank's start.
    /// </summary>
    internal void EmitRoutine(Portable2DMasterSystemCamera camera, Portable2DMasterSystemTileChanges? tileChanges)
    {
        if (!IsUsed)
        {
            return;
        }

        var scene = builder.CreateLabel("page_publish_scene");
        var whole = builder.CreateLabel("page_publish_whole");
        builder.Label(PublishLabel);
        builder.LoadA(Ram.State);
        builder.Emit(0x1F); // RRA
        builder.AndImmediate(ShowsPage);
        builder.LoadBFromA(); // B = what the state asks for
        if (ShowsBand)
        {
            EmitPublishBand(whole, tileChanges);
            builder.Label(whole);
        }

        var hudRows = builder.CreateLabel("page_publish_hud_rows");
        builder.LoadA(Ram.Shown);
        builder.Emit(0xB8); // CP B
        if (CoversHud)
        {
            // The whole page that shows, asked for with the HUD's rows where it leaves them, or without them where it
            // has them: under a HUD of sprites the name table's rows are the page's already, and the HUD hides or
            // shows; a HUD in the name table gives its rows, or gets them back, with the display off, and the page
            // keeps its others.
            var publish = builder.CreateLabel("page_publish_other");
            builder.JumpRelative(0x20, publish); // JR NZ
            builder.OrAFromA();
            builder.Emit(0xC8); // RET Z: the scene
            builder.LoadA(Ram.State);
            builder.AndImmediate(HudCovers);
            builder.LoadHl(Ram.Hud);
            builder.Emit(0xBE); // CP (HL)
            builder.Emit(0xC8); // RET Z
            if (CoversHudRows)
            {
                EmitReturnIfActivating();
                EmitDisplayOff();
                builder.JumpRelative(0x18, hudRows); // JR
            }
            else
            {
                builder.StoreA(Ram.Hud);
                builder.Emit(0xC9); // RET
            }

            builder.Label(publish);
        }
        else
        {
            builder.Emit(0xC8); // RET Z
        }

        EmitReturnIfActivating();
        builder.PushBc();
        EmitDisplayOff();
        builder.PopBc();
        builder.LoadAFromB();
        builder.OrAFromA();
        builder.JumpRelative(0x28, scene); // JR Z
        if (Streamed)
        {
            camera.EmitStage();
            camera.EmitCommit();
        }

        tileChanges?.EmitDrainWhole();
        builder.LoadAImmediate(ShowsPage);
        builder.Label(scene);
        builder.StoreA(Ram.Shown);
        if (CoversHudRows)
        {
            // The page clears the playfield's rows and, with the state's bit 2, the HUD's, which else it leaves as
            // the HUD's kept cells hold them: a page a new use blanks may have had them. The scene's write goes on
            // to the screen's last row, the HUD's rows from those cells.
            var back = builder.CreateLabel("page_publish_back");
            var gives = builder.CreateLabel("page_publish_gives");
            var held = builder.CreateLabel("page_publish_held");
            builder.OrAFromA();
            builder.JumpRelative(0x28, back); // JR Z: the scene
            hardware.EmitClearNameTable(Rows);
            builder.Label(hudRows);
            builder.LoadA(Ram.State);
            builder.AndImmediate(HudCovers);
            EmitStoreHud();
            builder.JumpRelative(0x28, gives); // JR Z
            hardware.EmitClearNameTable(HudRows, firstRow: PlayfieldRows);
            builder.JumpRelative(0x18, held); // JR
            builder.Label(gives);
            builder.JumpAbsolute(0xCD, Portable2DMasterSystemCamera.HudWriteLabel); // CALL
            builder.JumpRelative(0x18, held); // JR
            builder.Label(back);
            EmitStoreHud();
            hardware.EmitClearNameTable(Rows);
            builder.XorA();
            camera.EmitWriteSceneIfZero();
            builder.Label(held);
        }
        else
        {
            if (CoversHud)
            {
                // The page covers the HUD's rows when it shows with the state's bit 2; the scene never does.
                var hud = builder.CreateLabel("page_publish_hud");
                builder.OrAFromA();
                builder.JumpRelative(0x28, hud); // JR Z: the scene, with A 0
                builder.LoadA(Ram.State);
                builder.AndImmediate(HudCovers);
                builder.Label(hud);
                EmitStoreHud();
            }

            hardware.EmitClearNameTable(Rows);
            builder.LoadA(Ram.Shown);
            builder.OrAFromA();
            camera.EmitWriteSceneIfZero();
        }

        builder.LoadAImmediate(1);
        builder.StoreA(Ram.Held);
        builder.Emit(0xFB); // EI
        builder.Emit(0xC9); // RET
        if (ShowsBand)
        {
            EmitPlaceRoutine(camera);
        }
    }

    // Returns from the routine being emitted while a scene activation is pending, whose commit replaces the name table.
    private void EmitReturnIfActivating()
    {
        if (ram.WorldActivation?.PendingWorld is { } pending)
        {
            builder.LoadA(pending);
            builder.OrAFromA();
            builder.Emit(0xC0); // RET NZ
        }
    }

    // From the next vertical blank on, the display off. Clobbers A.
    private void EmitDisplayOff()
    {
        builder.XorA();
        builder.StoreA(hardware.FramePendingAddress);
        hardware.EmitAwaitFrameInterrupt();
        hardware.EmitDisplayOffWithInterruptsOff();
    }

    // page_publish in a program with a band, B = whether the state asks for the page: goes on to `whole`, the whole
    // page's publication, when the whole page is the one asked for or the one the name table holds, there with B as
    // that publication reads it; else it is the band's, and returns. C = the row asked for, 0 for the scene.
    //
    // A band asked for over the whole page gets the scene back first, the whole page's way, and opens at the next
    // frame wait. The whole page asked for over a band drops the band and is published as over the scene: the name
    // table is cleared for it. Otherwise: a job still writing rows is left to; one that has written its last leaves
    // the name table with the band it built, or the scene; and when that is not what is asked for (another row, the
    // scene, or a page a new use must blank) a job starts at the earlier of the old and requested first rows, or
    // the only one present. It writes through the playfield's last row, blank from the row asked for and the scene's
    // above it. One job so opens a box, closes it, blanks it for a new use, and moves its first row either way. While a
    // scene activation is pending the band's stage writes no row, so a job this starts then writes nothing until the
    // new scene is there (EmitClose).
    private void EmitPublishBand(string whole, Portable2DMasterSystemTileChanges? tileChanges)
    {
        var asked = builder.CreateLabel("page_band_asked");
        var rowsOf = builder.CreateLabel("page_band_rows");
        var compare = builder.CreateLabel("page_band_compare");
        var built = builder.CreateLabel("page_band_built");
        var start = builder.CreateLabel("page_band_start");
        var fromAsked = builder.CreateLabel("page_band_from_asked");
        var fromBand = builder.CreateLabel("page_band_from_band");
        var from = builder.CreateLabel("page_band_from");
        var blank = builder.CreateLabel("page_band_blank");
        builder.Emit(0x0E, 0x00); // LD C,0
        builder.OrAFromA();
        builder.JumpRelative(0x28, asked); // JR Z: the scene
        builder.LoadA(Ram.Row);
        builder.LoadCFromA();
        builder.Label(asked);
        builder.LoadA(Ram.Band);
        builder.OrAFromA();
        builder.JumpRelative(0x20, rowsOf); // JR NZ: the name table holds a band
        builder.LoadAFromC();
        builder.OrAFromA();
        builder.JumpAbsolute(0xCA, whole); // JP Z: the scene and the whole page
        builder.LoadA(Ram.Shown);
        builder.OrAFromA();
        builder.JumpRelative(0x28, rowsOf); // JR Z: a band over the scene
        builder.Emit(0x06, 0x00); // LD B,0: over the whole page, the scene first
        builder.JumpAbsolute(whole);
        builder.Label(rowsOf);
        builder.LoadAFromC();
        builder.OrAFromA();
        builder.JumpRelative(0x20, compare); // JR NZ: a band is asked for
        builder.Emit(0xB0); // OR B
        builder.JumpRelative(0x28, compare); // JR Z: the scene is
        builder.XorA(); // the whole page over a band: the band goes
        builder.StoreA(Ram.Band);
        builder.StoreA(Ram.Shown);
        builder.StoreA(BandRows.Count);
        builder.JumpAbsolute(whole);
        builder.Label(compare);
        builder.LoadA(Ram.Shown);
        builder.CompareImmediate(WritesBand);
        builder.JumpRelative(0x20, built); // JR NZ
        builder.LoadA(BandRows.Count);
        builder.OrAFromA();
        builder.Emit(0xC0); // RET NZ: rows left to write
        // The job wrote its last row in the last vertical blank: the band it built, from its first blank row, or none.
        builder.LoadA(BandRows.Blank);
        builder.IncrementA();
        builder.StoreA(Ram.Band);
        builder.StoreA(Ram.Shown);
        var scenes = builder.CreateLabel("page_band_scenes");
        builder.JumpRelative(0x28, scenes); // JR Z: the scene's rows, all, with A 0
        builder.DecrementA();
        builder.StoreA(Ram.Band);
        builder.LoadAImmediate(ShowsPage);
        builder.StoreA(Ram.Shown);
        if (CoversHud)
        {
            builder.LoadA(BandRows.HudBlank); // the band covers the HUD's rows when it wrote them blank
        }

        builder.Label(scenes);
        EmitStoreHud();
        builder.Label(built);
        builder.LoadA(Ram.Shown);
        builder.CompareImmediate(ShowsStalePage);
        builder.JumpRelative(0x28, start); // JR Z: a new use's
        builder.LoadA(Ram.Band);
        builder.Emit(0xB9); // CP C
        if (CoversHud)
        {
            // The same rows over the HUD's or not are another band.
            builder.JumpRelative(0x20, start); // JR NZ
            EmitAskedHud();
            builder.LoadHl(Ram.Hud);
            builder.Emit(0xBE); // CP (HL)
        }

        builder.Emit(0xC8); // RET Z: the name table holds what is asked for
        builder.Label(start);
        if (tileChanges is { UsesQueue: true })
        {
            // Only a box needs protection from queued scene writes. On uncover the game can queue one every step.
            var ready = builder.CreateLabel("page_band_ready");
            builder.LoadAFromC();
            builder.OrAFromA();
            builder.JumpRelative(0x28, ready); // JR Z: restoring the scene
            builder.LoadA(tileChanges.QueueCount);
            builder.OrAFromA();
            builder.Emit(0xC0); // RET NZ
            builder.Label(ready);
        }

        builder.LoadA(Ram.Band);
        builder.OrAFromA();
        builder.JumpRelative(0x28, fromAsked); // JR Z
        builder.LoadEFromA();
        builder.LoadAFromC();
        builder.OrAFromA();
        builder.JumpRelative(0x28, fromBand); // JR Z
        builder.Emit(0xBB); // CP E
        builder.JumpRelative(0x38, from); // JR C: the row asked for is the smaller
        builder.Label(fromBand);
        builder.LoadAFromE();
        builder.JumpRelative(0x18, from); // JR
        builder.Label(fromAsked);
        builder.LoadAFromC();
        builder.Label(from);
        builder.StoreA(BandRows.Row);
        builder.StoreA(Ram.Band); // every row the job may have blanked is in the band a later job starts from
        builder.LoadEFromA();
        if (CoversHud)
        {
            // A band over the HUD's rows writes them blank; one that leaves them writes them with the scene's cells
            // when the name table's are a page's. Either way it writes to the screen's last row, and the HUD hides
            // from its start while the name table's rows under it are, or are about to be, a page's.
            var past = builder.CreateLabel("page_band_past");
            var count = builder.CreateLabel("page_band_count");
            EmitAskedHud();
            builder.StoreA(BandRows.HudBlank);
            builder.LoadHl(Ram.Hud);
            builder.Emit(0xB6); // OR (HL)
            builder.StoreA(Ram.Hud);
            builder.JumpRelative(0x20, past); // JR NZ
            builder.LoadAImmediate(checked((byte)PlayfieldRows));
            builder.JumpRelative(0x18, count); // JR
            builder.Label(past);
            builder.LoadAImmediate(checked((byte)profile.Capabilities.ScreenTiles.Height));
            builder.Label(count);
        }
        else
        {
            builder.LoadAImmediate(checked((byte)PlayfieldRows));
        }

        builder.Emit(0x93); // SUB E
        builder.StoreA(BandRows.Count);
        builder.LoadAFromC();
        builder.OrAFromA();
        builder.JumpRelative(0x20, blank); // JR NZ
        builder.LoadAImmediate(Portable2DMasterSystemRam.SceneRowsBlock.NoBlank);
        builder.Label(blank);
        builder.StoreA(BandRows.Blank);
        builder.LoadAImmediate(WritesBand);
        builder.StoreA(Ram.Shown);
        builder.Emit(0xC9); // RET
    }

    // A = whether the band asked for, C its row (0 for the scene), covers the HUD's rows: the state's bit 2,
    // HudCovers, for a band, 0 for the scene.
    private void EmitAskedHud()
    {
        var scene = builder.CreateLabel("page_band_hud_scene");
        builder.LoadAFromC();
        builder.OrAFromA();
        builder.JumpRelative(0x28, scene); // JR Z: the scene, with A 0
        builder.LoadA(Ram.State);
        builder.AndImmediate(HudCovers);
        builder.Label(scene);
    }

    // page_place: HL = the place of a screen cell in the name table shown from its first cell, a VDP write command,
    // as a print of the page keeps it. Under the whole page that is its place. Under a band, HL = the place of the
    // name-table cell the screen shows there under the camera's scroll, the cell whose corner the screen cell's falls
    // in: the camera's left column more in its five bits of column, and, under a camera that streams rows, its top
    // row more, around the name table's rows. Carry set for a cell above the band's first row, which is the scene's
    // and takes no print of the page. Keeps BC.
    private void EmitPlaceRoutine(Portable2DMasterSystemCamera camera)
    {
        var inside = builder.CreateLabel($"{PlaceLabel}_inside");
        builder.Label(PlaceLabel);
        builder.LoadA(Ram.Band);
        builder.OrAFromA();
        builder.Emit(0xC8); // RET Z: the whole page, with carry clear
        builder.LoadEFromA();
        builder.LoadAFromH();
        builder.SubtractAImmediate(NameTableWriteHigh);
        builder.Emit(0x87, 0x87); // ADD A,A; ADD A,A
        builder.LoadDFromA();
        builder.LoadAFromL();
        builder.Emit(0x07, 0x07); // RLCA; RLCA
        builder.AndImmediate(0x03);
        builder.Emit(0xB2); // OR D: the cell's screen row
        builder.Emit(0xBB); // CP E
        builder.Emit(0xD8); // RET C: above the band
        if (features.StreamsColumns)
        {
            camera.EmitLeftNameTableColumnToA();
            builder.Emit(0x87); // ADD A,A: two bytes a cell
            builder.Emit(0x85); // ADD A,L
            builder.Emit(0xAD); // XOR L
            builder.AndImmediate((byte)((hardware.NameTableColumns - 1) * 2));
            builder.Emit(0xAD); // XOR L: the column's bits of the sum, the others L's
            builder.LoadLFromA();
        }

        if (features.StreamsRows)
        {
            // DE = the top row's bytes, 64 a row.
            camera.EmitTopNameTableRowToA();
            builder.Emit(0x0F, 0x0F); // RRCA; RRCA
            builder.LoadEFromA();
            builder.AndImmediate(0x3F);
            builder.LoadDFromA();
            builder.LoadAFromE();
            builder.AndImmediate(0xC0);
            builder.LoadEFromA();
            builder.AddHlDe();
            builder.LoadAFromH();
            builder.CompareImmediate((byte)(NameTableWriteHigh + NameTablePages));
            builder.JumpRelative(0x38, inside); // JR C
            builder.SubtractAImmediate((byte)NameTablePages);
            builder.LoadHFromA();
            builder.Label(inside);
        }

        builder.OrAFromA(); // carry clear
        builder.Emit(0xC9); // RET
    }
}
