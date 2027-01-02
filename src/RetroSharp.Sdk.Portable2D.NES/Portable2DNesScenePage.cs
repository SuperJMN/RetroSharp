namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The page behind Scene.Cover (the operation <c>RetroSharp.Portable2D.ScenePage</c>, #3705) on the NES (#3747, #3974,
/// #4890). The NES has no spare background, so the page takes the first name table, the rows above the HUD's, shown at
/// scroll (0, 0), where a run-time Text.Print already places its cells; the HUD's split shows its own rows as before.
/// The frame wait that finds the state asking for the other screen (<see cref="EmitPublish"/>) turns rendering off at
/// the top of a vertical blank and writes the name tables for it: blank for the page, or, for the scene, its cells again
/// as it holds them now through <see cref="Portable2DNesCamera.SceneWriteLabel"/>: its own through the reader its kind
/// has (<see cref="NesBackgroundReaderKind"/>), its collected and changed cells and their palettes, and the cells it
/// printed. The target turns rendering on again in the vertical blank that frame wait goes on to, with the scroll, the
/// prints and the sprites of the screen it now shows, so no frame mixes the two.
/// <para>
/// While the page shows or takes the prints, what writes the scene's name tables or moves what the scene comes back
/// with is held: the camera takes no position and its scroll is not captured, and the frame wait prepares no animation
/// frame and no column. The camera's position and target, the collected and changed cells and the animation's timers
/// are those the scene comes back with; a lead's window starts again from the screen, and the fill refills it in the
/// frames after.
/// </para>
/// <para>
/// The scene's prints outside the HUD wait in a copy while the page's take their cells (<see cref="SavesScenePrints"/>),
/// where the kept cells' RAM has room for it; a print the camera's column or a redraw wrote over is forgotten
/// (<see cref="EmitForgetColumnPrints"/>, <see cref="EmitForgetCellPrint"/>).
/// </para>
/// <para>
/// A page or a box that covers the HUD's rows too (the state's bit 2, Scene.Cover(hud: true), #4283, #4293) takes the
/// screen's rows down to the last; <see cref="Portable2DNesRam.TextCellsBlock.HudPage"/> says what they hold, and the publication that
/// writes them sets it. Under a split, the split's interrupt is not armed while <see cref="Portable2DNesRam.TextCellsBlock.HudPage"/>
/// is nonzero. The HUD's kept cells wait meanwhile, and come back with the scene (<see cref="EmitWriteHudRowsSubroutine"/>),
/// or when a page turns to leave them.
/// </para>
/// <para>
/// Its state lies in its own blocks (<see cref="Portable2DNesRam.ScenePageBlock"/>, and in a program with a box
/// <see cref="Portable2DNesRam.ScenePageBandBlock"/>, #4892); every reader in the library reads it through this page, and
/// the target's scroll split and scroll write read <see cref="Shown"/> through
/// <see cref="NesMachineExtension.FirstNameTableShownFlag"/>.
/// </para>
/// </summary>
internal sealed class Portable2DNesScenePage
{
    private const string TextDropPageLabel = "nes_text_drop_page";
    private const string TextSaveLabel = "nes_text_save";
    private const string TextRestoreLabel = "nes_text_restore";
    private const string TextForgetLabel = "nes_text_forget";
    private const string TextForgetColumnLabel = "nes_text_forget_column";
    private const string TextPageRowsLabel = "nes_text_page_rows";
    internal const string WriteHudLabel = "nes_page_write_hud";

    // What the first name table holds (Shown): the page, whole, or a page still to blank for its next use; and in a
    // program with a box, its rows being blanked, its rows being given back to the scene, or a box whose rows are to be
    // written again before its prints land, for a new use or another row. Bit 0 is set only where the page's prints
    // land, so the feed's test of it holds them meanwhile.
    private const byte PageShown = 1;
    private const byte PageStale = 3;
    internal const byte PageOpening = 2;
    private const byte PageClosing = 4;
    private const byte BoxStale = 6;

    /// <summary>The bits of <see cref="State"/> while the page takes what is written to the screen and covers its rows down to the last (#4283).</summary>
    internal const byte WholeScreenState = 1 | 4;

    private readonly NesCellWriteSetup setup;
    private readonly Portable2DNesRam ram;
    private readonly Portable2DNesCamera camera;
    private readonly Portable2DNesTileChanges tileChanges;
    private NesLoweringContext? loweringContext;
    private byte[]? columnPrintRows;

    internal Portable2DNesScenePage(NesCellWriteSetup setup, Portable2DNesRam ram, Portable2DNesCamera camera, Portable2DNesTileChanges tileChanges)
    {
        this.setup = setup ?? throw new ArgumentNullException(nameof(setup));
        this.ram = ram ?? throw new ArgumentNullException(nameof(ram));
        this.camera = camera ?? throw new ArgumentNullException(nameof(camera));
        this.tileChanges = tileChanges ?? throw new ArgumentNullException(nameof(tileChanges));
    }

    /// <summary>The state the last call gave: bit 0, the run-time prints land on the page; bit 1, the display shows it; bit 2, it covers the HUD's rows too.</summary>
    internal byte State => ram.ScenePage.Required().State.ZeroPage();

    /// <summary>What the first name table holds: 0 the scene, else the page or a box (the constants above).</summary>
    internal byte Shown => ram.ScenePage.Required().Shown.ZeroPage();

    // In a program with a box, the first screen row the last call gave, and the first screen row of the box the name
    // tables hold or are being written for (0: none).
    private ushort Row => ram.ScenePageBand.Required().Row;

    internal ushort Band => ram.ScenePageBand.Required().Band;

    /// <summary>Whether the program sets the page its background shows and waits for frames, which publish it.</summary>
    internal bool ShowsPage => camera.Frame.Boundary.PublishesPage;

    /// <summary>
    /// Whether the program shows its page over a band of rows too, a dialogue box (Scene.Cover(rows), #4013), whose cells
    /// are the scene's own under the camera (<see cref="EmitPublishBox"/>): the one answer the camera's band of the
    /// scene's rows reads too.
    /// </summary>
    internal bool ShowsBand => ShowsPage && camera.Background.TilemapSets.ShowsPageBand;

    /// <summary>
    /// Whether the page may cover the HUD's rows too (#4283): the kept cells copy the HUD's for it
    /// (<see cref="SdkKeptCells.PageHudFirst"/>), and <see cref="Portable2DNesRam.TextCellsBlock.HudPage"/> says what the rows hold.
    /// </summary>
    internal bool PagesHud => camera.TextCells?.CoversHud ?? false;

    /// <summary>
    /// Whether the scene's prints outside the HUD wait in a copy while the page's take their cells, and come back with
    /// the scene (#3974): the program covers, keeps cells outside the HUD, and has room for the copy
    /// (<see cref="Portable2DNesRam.TextCellsBlock.SavedCount"/>).
    /// </summary>
    internal bool SavesScenePrints => ShowsPage && camera.TextCells?.SavedCount is > 0;

    private Portable2DNesRam.TextCellsBlock Cells => camera.TextCells.Required();

    private SdkKeptCells Kept => camera.Background.KeptCells;

    private NesCameraSetupContext CameraSetup => camera.Setup;

    // The kept cells outside the HUD, the first ones: the page's prints.
    private int PageTextCells => Kept.HudFirst;

    // Whether the program keeps cells for its run-time prints.
    private bool PrintsAtRunTime => Kept.Cells.Count != 0;

    private NesLoweringContext Context =>
        loweringContext ?? throw new InternalCompilerError("Portable2D NES page lowering context has not been attached.");

    private INesCodeBuilder builder => Context.Builder;

    private INesHardwarePrimitives hardware => Context.Hardware;

    private NesBackgroundReaderKind Reader => camera.BackgroundReader;

    internal void AttachLoweringContext(NesLoweringContext context) =>
        loweringContext = context ?? throw new ArgumentNullException(nameof(context));

    /// <summary>
    /// What a tool that places the console's frame in the scene needs of the page (<see cref="ScreenPublication.PageBandName"/>,
    /// #4537): <c>shown</c>, not zero while the name tables hold a page or box (or are opening or closing one), and, in a
    /// program whose page shows over a band of rows, <c>row</c>, the box's first screen row (0 for a page over the whole
    /// screen).
    /// </summary>
    internal SdkPluginLinkedStorage Published(SdkPluginMemoryRegion region)
    {
        var fields = new List<SdkPluginLinkedField> { new("shown", SdkPluginLinkedStorage.Scalar("u8", region, Shown)) };
        if (ShowsBand)
        {
            fields.Add(new("row", SdkPluginLinkedStorage.Scalar("u8", region, Band)));
        }

        return SdkPluginLinkedStorage.Struct(ScreenPublication.PageBandName, fields);
    }

    /// <summary>
    /// ScenePage(state, row): the state, and in a program with a box its row, kept first (<see cref="Row"/>). It holds
    /// from now on, and the next frame wait shows what it asks for. Where its first bit goes clear, the prints still
    /// pending were the page's and go; where it goes set over a page that still shows, that page is a new use's and the
    /// next frame wait blanks it, a box's included; over a box's rows still being written, its prints wait for them as
    /// they are. Clobbers A and X.
    /// </summary>
    internal void EmitCall(FunctionCall call)
    {
        Context.Expressions.EmitExpressionToA(call.Parameters.First());
        if (ShowsBand)
        {
            // The page's first screen row, kept beside the state for the frame wait that shows it (#4013); in any other
            // program it is the constant 0.
            builder.PushA();
            Context.Expressions.EmitExpressionToA(call.Parameters.ElementAt(1));
            builder.StoreAAbsolute(Row);
            builder.PullA();
        }

        var drop = builder.CreateLabel("nes_page_set_drop");
        var done = builder.CreateLabel("nes_page_set_done");
        builder.TransferAToX();
        builder.XorZeroPage(State);
        builder.StoreXZeroPage(State);
        builder.ShiftRightA();
        builder.JumpIf(0x90, done); // BCC: the writes stay where they went
        builder.TransferXToA();
        builder.ShiftRightA();
        builder.BranchRelative(0x90, drop); // BCC: they leave the page
        if (SavesScenePrints)
        {
            builder.CallSubroutine(TextSaveLabel);
        }

        builder.LoadAZeroPage(Shown);
        builder.BranchRelative(0xF0, done); // BEQ: the page does not show yet, and comes blank
        if (ShowsBand)
        {
            var whole = builder.CreateLabel("nes_page_set_whole");
            var mark = builder.CreateLabel("nes_page_set_mark");
            builder.LoadXAbsolute(Band);
            builder.BranchRelative(0xF0, whole); // BEQ: the whole page
            builder.CompareImmediate(PageShown);
            builder.BranchRelative(0xD0, done); // BNE: a box's rows are being written, and its prints wait for them
            builder.LoadAImmediate(BoxStale);
            builder.BranchRelative(0xD0, mark); // BNE: always
            builder.Label(whole);
            builder.LoadAImmediate(PageStale);
            builder.Label(mark);
        }
        else
        {
            builder.LoadAImmediate(PageStale);
        }

        builder.StoreAZeroPage(Shown);
        builder.BranchRelative(0xD0, done); // BNE: always
        builder.Label(drop);
        if (SavesScenePrints)
        {
            builder.CallSubroutine(TextRestoreLabel);
        }
        else if (PrintsAtRunTime && PageTextCells != 0)
        {
            builder.CallSubroutine(TextDropPageLabel);
        }

        builder.Label(done);
    }

    /// <summary>
    /// The frame wait's first work, outside the vertical blank: the page's publication (<see cref="EmitPublish"/>), then,
    /// unless the page shows or takes the prints, the preparation of the scene's next frame, the tile transfer
    /// and the camera's column lead fill, or, while a box's band of the
    /// scene's rows still writes columns, that band.
    /// </summary>
    internal void EmitFrameWaitStart()
    {
        EmitPublish();
        var pageShown = builder.CreateLabel("nes_frame_wait_page_shown");
        string? sceneRows = null;
        if (ShowsBand)
        {
            sceneRows = builder.CreateLabel("nes_frame_wait_scene_rows");
            builder.LoadAAbsolute(camera.Rows.Count);
            builder.JumpIf(0xD0, sceneRows); // BNE
        }

        EmitJumpWhileShown(pageShown);
        if (camera.HasTileAnimation) builder.CallSubroutine(Portable2DNesFrames.PrepareFrameLabel);
        camera.EmitColumnLeadFillOrSceneRows(sceneRows);
        builder.Label(pageShown);
    }

    /// <summary>
    /// The screen the state asks for, when the first name table holds the other, unless a scene activation is pending,
    /// whose upload replaces every name table. From the next vertical blank on, with rendering off: for the page, any
    /// active band of scene rows, the lead's pending columns and the queued redraws are dropped, which the scene's columns
    /// bring back from their edge lists, so nothing of the scene is left to land on the page, the page's rows are filled
    /// with the blank tile and the fonts' palette, and the shown scroll is the first name table's corner; for the scene,
    /// the committed window is emptied at the camera's column and the lead's fill writes it until it holds the screen, or
    /// asks for no more columns, and the camera's scroll is captured again. Rendering stays off, held by the target for
    /// the vertical blank the frame wait goes on to.
    /// </summary>
    private void EmitPublish()
    {
        if (!ShowsPage)
        {
            return;
        }

        var scene = builder.CreateLabel("nes_page_publish_scene");
        var held = builder.CreateLabel("nes_page_publish_held");
        var done = builder.CreateLabel("nes_page_publish_done");
        if (ShowsBand)
        {
            // A = what the whole page's publication is to show: 1 the page, 0 the scene.
            var whole = builder.CreateLabel("nes_page_publish_whole");
            EmitPublishBox(whole, done);
            builder.Label(whole);
            builder.CompareZeroPage(Shown);
            EmitJumpIfNameTableHolds(done);
            builder.PushA();
            hardware.EmitRenderingOffInVBlank();
            builder.PullA();
            builder.JumpIf(0xF0, scene); // BEQ
        }
        else
        {
            builder.LoadAZeroPage(State);
            builder.ShiftRightA();
            builder.AndImmediate(PageShown);
            builder.CompareZeroPage(Shown);
            EmitJumpIfNameTableHolds(done);
            camera.EmitJumpWhileActivating(done);
            hardware.EmitRenderingOffInVBlank();
            builder.LoadAZeroPage(State);
            builder.AndImmediate(2);
            builder.JumpIf(0xF0, scene); // BEQ
        }

        // The page. A released column is never committed, so the window's fold leaves its descriptor alone.
        camera.EmitDropSceneRows();
        camera.EmitDropPendingSceneWrites();
        tileChanges.AttachLoweringContext(Context);
        tileChanges.EmitRelease();

        EmitBlank();
        builder.LoadAImmediate(PageShown);
        builder.StoreAZeroPage(Shown);
        if (camera.DefersCameraScroll)
        {
            builder.LoadAImmediate(CameraSetup.PpuControlBase);
            builder.StoreAAbsolute(NesLoweringMemory.VBlankScroll.Control);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(NesLoweringMemory.VBlankScroll.X);
            builder.StoreAAbsolute(NesLoweringMemory.VBlankScroll.Y);
            camera.EmitStageNoBands();
        }
        else
        {
            hardware.EmitCornerScroll();
        }

        builder.JumpAbsolute(held);

        // The scene. The one entry writes every kind of scene again, collected and changed cells, their palettes, and
        // the scene's prints included (#3996). The scene write leaves NMI off; restore it before the frame wait.
        builder.Label(scene);
        builder.CallSubroutine(Portable2DNesCamera.SceneWriteLabel);
        if (camera.DefersCameraScroll)
        {
            builder.LoadAAbsolute(hardware.PpuStatusAddress);
            builder.LoadAImmediate(CameraSetup.PpuControlBase);
            builder.StoreAAbsolute(hardware.PpuControlAddress);
        }
        else
        {
            hardware.EmitCornerScroll();
        }

        if (camera.RewritesAnimatedTiles)
        {
            // The cells written again show the frame their source holds: the animation commit writes the runs the
            // screen shows at the frame the others show, in the vertical blank that turns rendering on.
            builder.LoadAAbsolute(NesLoweringMemory.TransferScratch.PendingCommit);
            builder.OrImmediate(Portable2DNesFrames.RefreshRequest);
            builder.StoreAAbsolute(NesLoweringMemory.TransferScratch.PendingCommit);
        }

        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(Shown);
        camera.EmitCaptureCameraScroll();
        builder.Label(held);
        hardware.EmitHoldRenderingOff();
        builder.Label(done);
    }

    // After a compare of A, the screen the state asks for (1 the page, 0 the scene), with Shown: jumps to done when the
    // first name table holds it, a page that covers the HUD's rows as the state asks included (#4283), and keeps A
    // otherwise. Clobbers X.
    private void EmitJumpIfNameTableHolds(string done)
    {
        if (!PagesHud)
        {
            builder.JumpIf(0xF0, done); // BEQ: the name table holds it
            return;
        }

        var publish = builder.CreateLabel("nes_page_publish_differs");
        builder.BranchRelative(0xD0, publish); // BNE
        builder.TransferAToX();
        builder.JumpIf(0xF0, done); // BEQ: the scene, which holds the HUD's rows
        builder.LoadAZeroPage(State);
        builder.AndImmediate(WholeScreenState & ~1);
        builder.CompareAbsolute(Cells.HudPage);
        builder.JumpIf(0xF0, done); // BEQ: the page, over the HUD's rows as asked or not
        builder.TransferXToA();
        builder.Label(publish);
    }

    /// <summary>
    /// The publication's first work in a program with a dialogue box (Scene.Cover(rows), #4013), whose cells are the
    /// scene's own under the camera: the camera's band of the scene's rows blanks the box's rows a column a vertical
    /// blank, and gives the scene's back the same way. Nothing while a scene activation is pending. The whole page asked
    /// for drops any box at once — even while its band is still writing columns (#4167) — and goes on to
    /// <paramref name="whole"/> with A = 1, whose publication drops the band's remaining rows and blanks the first name
    /// table, and whose uncover writes the scene again whole. Otherwise, with no box in the name tables, the scene asked
    /// for, or a box asked for over a whole page that shows, which first gets the scene back, goes on to
    /// <paramref name="whole"/> with A = 0; a box asked for over the scene starts the band blank. With a box: a band still
    /// writing columns is left to; one that has ended leaves the box, or the scene, which is decided again; then the box's
    /// row asked for holds it, or, over a box marked for a new use, starts the band blank again; anything else marks the
    /// box to be written again, so its prints wait, and starts the band with the scene's rows, after which the next frame
    /// wait opens the box asked for. A write queued before a band starts lands before the band's columns: each vertical
    /// blank drains the tilemap queue before it writes the band's column, and the queue of collected and changed cells
    /// drains whole in the first one, whose column is staged with those cells patched in, so the box's blank columns
    /// write over any of them.
    /// </summary>
    private void EmitPublishBox(string whole, string done)
    {
        var top = builder.CreateLabel("nes_page_box_top");
        var notWhole = builder.CreateLabel("nes_page_box_not_whole");
        var box = builder.CreateLabel("nes_page_box");
        var asksScene = builder.CreateLabel("nes_page_box_asks_scene");
        var asksPage = builder.CreateLabel("nes_page_box_asks_page");
        var band = builder.CreateLabel("nes_page_box_band");
        var opened = builder.CreateLabel("nes_page_box_opened");
        var built = builder.CreateLabel("nes_page_box_built");
        var rewrite = builder.CreateLabel("nes_page_box_rewrite");
        var open = builder.CreateLabel("nes_page_box_open");
        var start = builder.CreateLabel("nes_page_box_start");
        var even = builder.CreateLabel("nes_page_box_even");
        builder.Label(top);
        camera.EmitJumpWhileActivating(done);

        // The whole page drops any box at once, even mid-band, so no frame shows the scene with the page's sprites.
        builder.LoadAZeroPage(State);
        builder.AndImmediate(2);
        builder.JumpIf(0xF0, notWhole); // BEQ: the scene
        builder.LoadAAbsolute(Row);
        builder.JumpIf(0xD0, notWhole); // BNE: a box
        builder.LoadAAbsolute(Band);
        builder.BranchRelative(0xF0, asksPage); // BEQ: no box
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Band);
        builder.StoreAZeroPage(Shown);
        builder.Label(asksPage);
        builder.LoadAImmediate(1);
        builder.JumpAbsolute(whole);

        // Not the whole page: either the scene or a box is asked for.
        builder.Label(notWhole);
        builder.LoadAAbsolute(Band);
        builder.JumpIf(0xD0, box); // BNE

        // No box: the scene, or a box over the scene or over the whole page.
        builder.LoadAZeroPage(State);
        builder.AndImmediate(2);
        builder.JumpIf(0xF0, asksScene); // BEQ: A = 0, the scene
        builder.LoadAZeroPage(Shown);
        builder.JumpIf(0xF0, open); // BEQ: a box over the scene
        builder.LoadAImmediate(0); // over the whole page: the scene first
        builder.Label(asksScene);
        builder.JumpAbsolute(whole);

        // A box: its band first.
        builder.Label(box);
        builder.LoadAZeroPage(Shown);
        builder.CompareImmediate(PageOpening);
        builder.JumpIf(0xF0, band); // BEQ
        builder.CompareImmediate(PageClosing);
        builder.JumpIf(0xD0, built); // BNE
        builder.Label(band);
        builder.LoadAAbsolute(camera.Rows.Count);
        builder.JumpIf(0xD0, done); // BNE: columns left to write
        builder.LoadAZeroPage(Shown);
        builder.CompareImmediate(PageOpening);
        builder.JumpIf(0xF0, opened); // BEQ
        builder.LoadAImmediate(0); // the scene's rows are back
        builder.StoreAAbsolute(Band);
        builder.StoreAZeroPage(Shown);
        if (PagesHud)
        {
            builder.StoreAAbsolute(Cells.HudPage); // and the HUD's
        }

        builder.JumpAbsolute(top);
        builder.Label(opened);
        builder.LoadAImmediate(PageShown);
        builder.StoreAZeroPage(Shown);

        // A box is built: what is asked of it (the scene or a box).
        builder.Label(built);
        builder.LoadAZeroPage(State);
        builder.AndImmediate(2);
        builder.JumpIf(0xF0, rewrite); // BEQ: the scene
        builder.LoadAAbsolute(Row);
        builder.CompareAbsolute(Band);
        builder.JumpIf(0xD0, rewrite); // BNE: another row
        if (PagesHud)
        {
            builder.LoadAZeroPage(State);
            builder.AndImmediate(WholeScreenState & ~1);
            builder.CompareAbsolute(Cells.HudPage);
            builder.JumpIf(0xD0, rewrite); // BNE: the same rows, over the HUD's or not as the box is not
        }

        builder.LoadAZeroPage(Shown);
        builder.CompareImmediate(PageShown);
        builder.JumpIf(0xF0, done); // BEQ: the box holds what is asked
        builder.JumpAbsolute(open); // a new use of the box: blank again

        // The scene's rows back, from the box's first.
        builder.Label(rewrite);
        builder.LoadAImmediate(BoxStale);
        builder.StoreAZeroPage(Shown);
        builder.LoadAAbsolute(Band);
        builder.LoadXImmediate(PageClosing);
        builder.JumpAbsolute(start);

        // The box's rows blank, from the row asked for, and the HUD's where the state asks.
        builder.Label(open);
        if (PagesHud)
        {
            builder.LoadAZeroPage(State);
            builder.AndImmediate(WholeScreenState & ~1);
            builder.StoreAAbsolute(Cells.HudPage);
        }

        builder.LoadAAbsolute(Row);
        builder.StoreAAbsolute(Band);
        builder.LoadXImmediate(PageOpening);

        // A = the box's first screen row, X = what the name tables hold meanwhile: the band from the pair of ring rows
        // that holds that row, the attribute bytes' grid of colours, to the playfield's end (plus the row under it when
        // the camera moves vertically and may stand off the tile grid). Where the last row's pair is not whole, its
        // colour bits stay: its cells show the blank tile, all of the backdrop's colour, whatever their palette, and no
        // print lands under the playfield.
        var streamsRows = camera.Streaming.StreamsRows;
        var endRow = streamsRows ? Kept.HudTop + 1 : Kept.HudTop;
        var hudEndRow = streamsRows ? Kept.Screen.Height + 1 : Kept.Screen.Height;
        builder.Label(start);
        builder.StoreXZeroPage(Shown);
        builder.StoreAAbsolute(camera.Rows.Row);
        if (PagesHud)
        {
            // To the screen's last row (plus the row under it when the camera moves vertically) while the box's band
            // holds the HUD's rows too: opening such a box, or closing it (#4283, #4293).
            var below = builder.CreateLabel("nes_page_box_end");
            builder.LoadAImmediate(endRow);
            builder.LoadYAbsolute(Cells.HudPage);
            builder.BranchRelative(0xF0, below); // BEQ: the box leaves the HUD's rows
            builder.LoadAImmediate(hudEndRow);
            builder.Label(below);
        }
        else
        {
            builder.LoadAImmediate(endRow);
        }

        builder.SetCarry();
        builder.SubtractAbsolute(camera.Rows.Row);
        builder.StoreAAbsolute(camera.Rows.Count);
        if (camera.CameraConfig is not null)
        {
            camera.EmitRingRowOfScreenRow(camera.Rows.Row);
        }
        else
        {
            builder.LoadAAbsolute(camera.Rows.Row);
        }

        builder.ShiftRightA();
        builder.BranchRelative(0x90, even); // BCC
        builder.IncrementAbsolute(camera.Rows.Count); // the pair's upper row too
        builder.Label(even);
        builder.ShiftLeftA();
        builder.StoreAAbsolute(camera.Rows.Row);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(camera.Rows.Column);
        builder.JumpAbsolute(done);
    }

    /// <summary>
    /// Jumps to <paramref name="held"/> while the page shows or takes the prints: what writes the scene's name tables
    /// is held, from the call that sends the writes to the page, so the kept cells a column would forget a print in
    /// (<see cref="EmitForgetColumnPrints"/>) are always the scene's.
    /// </summary>
    internal void EmitJumpWhileShown(string held)
    {
        if (ShowsPage)
        {
            builder.LoadAZeroPage(State);
            builder.OrZeroPage(Shown);
            builder.JumpIf(0xD0, held); // BNE
        }
    }

    /// <summary>
    /// As Scene.BeginActivate starts an activation, whose upload replaces every name table: the page is gone with
    /// them. The state asks for no page once the request has uncovered and, under Game.Run, the loop's mark has
    /// passed, before the activation ends; the publication does nothing meanwhile. A box goes with them too, and its
    /// band with the camera's. Clobbers A.
    /// </summary>
    internal void EmitClose()
    {
        if (ShowsPage)
        {
            builder.LoadAImmediate(0);
            builder.StoreAZeroPage(Shown);
            if (ShowsBand)
            {
                builder.StoreAAbsolute(Band);
            }
        }

        if (PagesHud)
        {
            // The activation leaves the HUD's rows as they are (#4097): where they hold a page, the HUD's cells come
            // back through the feed, all of them changed, once the new scene shows (#4294 makes them whole at once).
            var done = builder.CreateLabel("nes_page_close_hud_done");
            builder.LoadAAbsolute(Cells.HudPage);
            builder.JumpIf(0xF0, done); // BEQ
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Cells.HudPage);
            NesRamFill.EmitFill(builder, (ushort)(Cells.Flags + Kept.HudFirst), Kept.HudCells, Portable2DNesRam.TextCellsBlock.ChangedFlag, "nes_page_close_hud_cell");
            builder.StoreAAbsolute(Cells.Changed);
            builder.Label(done);
        }
    }

    /// <summary>
    /// In a camera's restart, which writes every name table again as the scene holds them, in a program with a box: a box
    /// the name tables held goes, its band with the camera's, and where the page takes the prints its cells that hold a
    /// print are changed again, so the frame waits that follow open the box again and its text lands in it. Clobbers A
    /// and X.
    /// </summary>
    internal void EmitDropBoxAtRestart()
    {
        if (!ShowsBand)
        {
            return;
        }

        var done = builder.CreateLabel("nes_page_restart_box_done");
        builder.LoadAAbsolute(Band);
        builder.JumpIf(0xF0, done); // BEQ: no box
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Band);
        builder.StoreAZeroPage(Shown);
        builder.LoadAZeroPage(State);
        builder.ShiftRightA();
        builder.JumpIf(0x90, done); // BCC: the prints are the scene's
        if (PageTextCells != 0)
        {
            NesRamFill.ForEachChunk(PageTextCells, (offset, length) =>
            {
                var cell = builder.CreateLabel("nes_page_restart_box_cell");
                var next = builder.CreateLabel("nes_page_restart_box_next");
                builder.LoadXImmediate(length & 0xFF);
                builder.Label(cell);
                builder.DecrementX();
                builder.LoadAAbsoluteX((ushort)(Cells.Tiles + offset));
                builder.BranchRelative(0xF0, next); // BEQ: blank
                builder.LoadAAbsoluteX((ushort)(Cells.Flags + offset));
                builder.OrImmediate(Portable2DNesRam.TextCellsBlock.ChangedFlag);
                builder.StoreAAbsoluteX((ushort)(Cells.Flags + offset));
                builder.StoreAAbsolute(Cells.Changed);
                builder.Label(next);
                builder.TransferXToA();
                builder.BranchRelative(0xD0, cell); // BNE
            });
        }

        builder.Label(done);
    }

    // The page's rows of the first name table, the blank tile, and their attribute bytes, palette 0, the fonts' under
    // a split: whole bytes, since the rows they color past the page's are the HUD's screen rows, which the split shows
    // from other rows. A page that covers the HUD's rows too (#4283) takes the name table's rows to the screen's last,
    // and their attribute bytes; one that does not, over a name table whose HUD rows held a page, writes the HUD's cells
    // back there (EmitWriteHudRowsSubroutine). PPUCTRL counts addresses by one, as the frame's scroll write leaves it.
    private void EmitBlank()
    {
        var rows = Kept.HudTop;
        builder.LoadAAbsolute(hardware.PpuStatusAddress);
        builder.LoadAImmediate(CameraSetup.PpuControlBase);
        builder.StoreAAbsolute(hardware.PpuControlAddress);
        EmitCountToX(rows, Kept.Screen.Height, "nes_page_blank_leaves_hud");
        hardware.EmitPpuSetAddress(0x2000); // A = 0, the blank tile
        hardware.EmitPpuWriteRepeated(32);
        hardware.EmitPpuSetAddress(0x23C0);
        EmitCountToX((rows + 3) / 4 * 8, 64, "nes_page_blank_attributes_leave_hud");
        builder.LoadAImmediate(0);
        hardware.EmitPpuWriteRepeated(1);
        if (PagesHud)
        {
            var held = builder.CreateLabel("nes_page_blank_hud_held");
            builder.LoadAZeroPage(State);
            builder.AndImmediate(WholeScreenState & ~1);
            builder.BranchRelative(0xD0, held); // BNE: the page holds the HUD's rows
            builder.LoadAAbsolute(Cells.HudPage);
            builder.BranchRelative(0xF0, held); // BEQ: they hold the HUD's cells
            builder.CallSubroutine(WriteHudLabel);
            builder.Label(held);
            builder.LoadAZeroPage(State);
            builder.AndImmediate(WholeScreenState & ~1);
            builder.StoreAAbsolute(Cells.HudPage);
        }

        // X = the count of the page's rows or bytes, or, where the page covers the HUD's rows as the state asks, the
        // count down to the screen's last.
        void EmitCountToX(int page, int wholeScreen, string leavesHud)
        {
            builder.LoadXImmediate(page);
            if (PagesHud)
            {
                var leaves = builder.CreateLabel(leavesHud);
                builder.LoadAZeroPage(State);
                builder.AndImmediate(WholeScreenState & ~1);
                builder.BranchRelative(0xF0, leaves); // BEQ
                builder.LoadXImmediate(wholeScreen);
                builder.Label(leaves);
            }
        }
    }

    /// <summary>
    /// With rendering off and PPUCTRL counting by one, writes the HUD's kept cells to its rows: the first name table's
    /// last rows without a split (#4283), or the split's own rows (in one or two runs when they cross from the upper
    /// name table into the lower, #4293). Their attribute bytes stay palette 0. Clobbers A and X.
    /// </summary>
    internal void EmitWriteHudRowsSubroutine()
    {
        builder.Label(WriteHudLabel);
        builder.LoadAAbsolute(hardware.PpuStatusAddress);
        foreach (var (address, offset, count) in setup.SplitRuns)
        {
            hardware.EmitPpuSetAddress((ushort)address);
            NesRamFill.ForEachChunk(count, (chunkOffset, chunkLength) =>
            {
                var cell = builder.CreateLabel("nes_page_hud_cell");
                builder.LoadXImmediate(0);
                builder.Label(cell);
                builder.LoadAAbsoluteX((ushort)(Cells.Tiles + Kept.HudFirst + offset + chunkOffset));
                builder.StoreAAbsolute(hardware.PpuDataAddress);
                builder.IncrementX();
                NesRamFill.EmitCompareChunkLength(builder, chunkLength);
                builder.BranchRelative(0xD0, cell); // BNE
            });
        }

        builder.Return();
    }

    // The screen rows that keep cells above the HUD among those a column the camera streams writes, in a program
    // that keeps the scene's prints: a print in a row above or below the scene's band is under no column.
    private byte[] ColumnPrintRows => columnPrintRows ??= ComputeColumnPrintRows();

    private byte[] ComputeColumnPrintRows()
    {
        if (!SavesScenePrints || Reader == NesBackgroundReaderKind.Image || camera.CameraConfig is not { } config)
        {
            return [];
        }

        var band = config.StreamY + (CameraSetup.UsePackedColumns ? config.PackedColumnRows : config.RawColumnRows);
        return
        [
            .. Enumerable.Range(config.StreamY, Math.Max(0, Math.Min(band, Kept.HudTop) - config.StreamY))
                .Where(row => Kept.Rows[row].Count != 0)
                .Select(row => (byte)row),
        ];
    }

    /// <summary>
    /// A = a ring column the camera is about to write: the scene's prints in it are under the column, so its kept cells
    /// above the HUD hold none. Nothing while the page shows, whose uncover writes the columns the prints lie over.
    /// </summary>
    internal void EmitForgetColumnPrints(Action loadRingColumn)
    {
        if (ColumnPrintRows.Length != 0)
        {
            loadRingColumn();
            builder.CallSubroutine(TextForgetColumnLabel);
        }
    }

    /// <summary>
    /// A = a ring column and X = a name-table row whose cell a changed or collected cell's redraw is about to write:
    /// its kept cell holds no print. Keeps A.
    /// </summary>
    internal void EmitForgetCellPrint(Action loadRow)
    {
        if (SavesScenePrints)
        {
            loadRow();
            builder.CallSubroutine(TextForgetLabel);
        }
    }

    /// <summary>
    /// The page's routines of the kept cells, in the fixed region beside the text cells' routines, which call them: the
    /// drop of the page's prints, and the copy and the forgetting of the scene's. <paramref name="cellLabel"/> is the
    /// routine that finds a screen cell's kept cell, and <paramref name="emitClearSlot"/> clears the flags of the one it
    /// found.
    /// </summary>
    internal void EmitPrintRoutines(string cellLabel, Action emitClearSlot)
    {
        EmitTextDropPage();
        EmitScenePrintRoutines(cellLabel, emitClearSlot);
    }

    // The routines of the scene's prints (SavesScenePrints), in the fixed region beside the feed.
    private void EmitScenePrintRoutines(string cellLabel, Action emitClearSlot)
    {
        if (!SavesScenePrints)
        {
            return;
        }

        // Copies PageTextCells entries between Tiles/Flags and SavedTiles/SavedFlags (Save clears Flags). Clobbers A and X.
        void EmitCopyTextCells(string label, ushort srcTiles, ushort dstTiles, ushort srcFlags, ushort dstFlags, bool clearSourceFlags)
        {
            builder.Label(label);
            NesRamFill.ForEachChunk(PageTextCells, (offset, length) =>
            {
                var loop = builder.CreateLabel($"{label}_loop");
                builder.LoadXImmediate(length & 0xFF);
                builder.Label(loop);
                builder.DecrementX();
                builder.LoadAAbsoluteX((ushort)(srcTiles + offset));
                builder.StoreAAbsoluteX((ushort)(dstTiles + offset));
                builder.LoadAAbsoluteX((ushort)(srcFlags + offset));
                builder.StoreAAbsoluteX((ushort)(dstFlags + offset));
                if (clearSourceFlags)
                {
                    builder.LoadAImmediate(0);
                    builder.StoreAAbsoluteX((ushort)(srcFlags + offset));
                }

                builder.TransferXToA();
                builder.BranchRelative(0xD0, loop); // BNE
            });
            builder.Return();
        }

        EmitCopyTextCells(TextSaveLabel, Cells.Tiles, Cells.SavedTiles, Cells.Flags, Cells.SavedFlags, clearSourceFlags: true);
        EmitCopyTextCells(TextRestoreLabel, Cells.SavedTiles, Cells.Tiles, Cells.SavedFlags, Cells.Flags, clearSourceFlags: false);

        // A = a ring column, X = a name-table row: the kept cell there, if any, holds no print and none pending.
        // The first name table's rows are the screen's; under a split the HUD's rows show from other cells.
        // Keeps A and Y.
        if (camera.ChangesTiles)
        {
            var forgotten = builder.CreateLabel("nes_text_forget_done");
            builder.Label(TextForgetLabel);
            builder.PushA();
            if (setup.HasScrollSplit)
            {
                builder.CompareXImmediate(Kept.HudTop);
                builder.BranchRelative(0xB0, forgotten); // BCS
            }

            builder.CallSubroutine(cellLabel);
            builder.BranchRelative(0xB0, forgotten); // BCS: not kept
            emitClearSlot();
            builder.Label(forgotten);
            builder.PullA();
            builder.Return();
        }

        if (ColumnPrintRows is { Length: not 0 } rows)
        {
            // A = a ring column: the same for its kept cell in each of those rows.
            var row = builder.CreateLabel("nes_text_forget_column_row");
            var next = builder.CreateLabel("nes_text_forget_column_next");
            var done = builder.CreateLabel("nes_text_forget_column_done");
            builder.Label(TextForgetColumnLabel);
            builder.LoadXZeroPage(Shown);
            builder.BranchRelative(0xD0, done); // BNE: the name table is the page's
            builder.LoadYImmediate(rows.Length - 1);
            builder.PushA();
            builder.Label(row);
            builder.LdaAbsoluteY(TextPageRowsLabel);
            builder.TransferAToX();
            builder.PullA();
            builder.PushA();
            builder.CallSubroutine(cellLabel);
            builder.BranchRelative(0xB0, next); // BCS: not kept
            emitClearSlot();
            builder.Label(next);
            builder.DecrementY();
            builder.BranchRelative(0x10, row); // BPL
            builder.PullA();
            builder.Label(done);
            builder.Return();
            builder.Label(TextPageRowsLabel);
            builder.Emit(rows);
        }
    }

    // The call that sends the writes back to the scene drops the cells still changed outside the HUD, which were the
    // page's, in a program whose scene's prints do not come back. Clobbers A and X.
    private void EmitTextDropPage()
    {
        if (!ShowsPage || PageTextCells == 0 || SavesScenePrints)
        {
            return;
        }

        builder.Label(TextDropPageLabel);
        NesRamFill.EmitFill(builder, Cells.Flags, PageTextCells, 0, "nes_text_drop_page_loop");
        builder.Return();
    }
}
