namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The page that covers the scene (<see cref="SdkScenePageOperation"/>, #3705) on the Game Boy: the second tile map, the
/// window's (#1225), from the row under the window's rows, where nothing but the prints sent to the page lands, so it is
/// blank. While it shows, the scene's map, its scroll in the shadow and every queue stay as they are and keep taking
/// their writes, unseen. The frame wait chooses which map the background shows in its vertical blank, with the sprites,
/// and the target publishes it (<see cref="IGameBoyHardwarePrimitives.EmitPublishSecondMap"/>), so no frame is without
/// a picture. A page given a first screen row (#3704) shows from that row down, the scene above it: the target splits
/// the background at that row's scanline. A page that covers the HUD's rows too (the state's bit 2, #4281) shows with
/// the window off, so the page's rows reach the screen's last; the window shows wherever the page does not show so.
/// </summary>
internal sealed class Portable2DGameBoyScenePage
{
    // The state's bit that says the display shows the page; bit 0, which RRA tests, says the prints land on it.
    private const byte PageShows = 0x02;

    // The state's bit that says the page covers the HUD's rows too (#4281).
    private const byte PageCoversHud = 0x04;

    private readonly Portable2DGameBoyRam ram;
    private readonly bool band;
    private readonly bool coversHud;

    internal Portable2DGameBoyScenePage(GameBoyCellWriteSetup setup, Portable2DGameBoyRam ram, Portable2DGameBoyBackgroundSetup background, SdkFrameBoundaryPlan boundary)
    {
        this.ram = ram;
        var called = boundary.ShowsPage;
        band = background.TilemapSets.ShowsPageBand;
        coversHud = background.StaticSetup.CoversHud;
        IsPublished = boundary.PublishesPage;
        TopRow = background.StaticSetup.Hud.Rows;
        Erases = IsPublished && Z80FamilyTextCells.KeepsCellsOutsideHud(background.KeptCells);
        if (called)
        {
            ram.ReserveScenePage(setup.Ram, Erases, band);
        }
    }

    /// <summary>The interrupt state and the two maps from which tools reconstruct the split picture.</summary>
    internal SdkPluginLinkedStorage PublishedBand() =>
        SdkPluginLinkedStorage.Struct(ScreenPublication.PageBandName,
        [
            new("shown", Scalar("u8", 0xFF00 | GameBoyPageBand.InterruptEnable, [new(GameBoyPageBand.BandInterrupts, "Shown")])),
            new("line", Scalar("u8", 0xFF00 | GameBoyPageBand.Lyc)),
            new("sceneScrollX", Scalar("u8", GameBoyPageBand.Scroll)),
            new("sceneScrollY", Scalar("u8", GameBoyPageBand.Scroll + 1)),
            new("sceneMap", SdkPluginLinkedStorage.Constant("u16", GameBoyPageBand.FirstMap)),
            new("pageMap", SdkPluginLinkedStorage.Constant("u16", GameBoyPageBand.SecondMap)),
            new("pageScrollX", SdkPluginLinkedStorage.Constant("u8", 0)),
            new("pageScrollY", SdkPluginLinkedStorage.Constant("u8", GameBoyPageBand.PageScrollY(TopRow))),
        ]);

    private static SdkPluginLinkedStorage Scalar(string type, int address, IReadOnlyList<SdkPluginLinkedEnumMember>? members = null) =>
        SdkPluginLinkedStorage.Scalar(type, region: null, address, members);

    /// <summary>Whether the program sets its page and waits for frames, whose publication shows it.</summary>
    internal bool IsPublished { get; }

    /// <summary>The page's first row in the second tile map: the one under the window's rows, which are the map's first.</summary>
    internal int TopRow { get; }

    // Whether the run-time prints that land on the page leave cells to blank before it shows again.
    private bool Erases { get; }

    private Portable2DGameBoyRam.ScenePageBlock Ram => ram.ScenePage.Required();

    /// <summary>The run-time prints' view of the page, in a program whose frame waits publish it.</summary>
    internal Z80FamilyTextPage? TextPage(ushort cellZero, ushort secondTileMap) =>
        IsPublished
            ? new Z80FamilyTextPage(
                Ram.State,
                checked((ushort)(secondTileMap - cellZero + (TopRow * Z80FamilyCellWriteQueueLayout.Columns))))
            {
                Erase = Erases ? Ram.Erase : null,
            }
            : null;

    /// <summary>
    /// The operation: the state the call gives holds from now on. Where its first bit goes clear, the prints still
    /// pending for the page go; where its second does, the page's blanking starts for the frame waits that follow, and so
    /// it does where a page the prints had left, still shown, takes them again: a new use of it, blanked where it shows.
    /// In a program with a band, the line above the call's row holds with the state. Clobbers every register.
    /// </summary>
    internal void EmitSet(FunctionCall call, GameBoyLoweringContext context, Portable2DGameBoyTilemapWrites prints)
    {
        var builder = context.Builder;
        if (band)
        {
            // The line above the page's first row, where STAT's interrupt changes to the page once the frame wait has
            // published it; row 0, the whole page, gives a line LY never reaches.
            context.Expressions.EmitSourceExpressionToA(call.Parameters.Last());
            builder.Emit(0x87, 0x87, 0x87); // ADD A,A three times: the row's first line
            builder.Emit(0x3D); // DEC A
            builder.StoreA(Ram.Line);
        }

        context.Expressions.EmitSourceExpressionToA(call.Parameters.First());
        if (!Erases)
        {
            builder.StoreA(Ram.State);
            return;
        }

        var keeps = builder.CreateLabel("page_keeps_writes");
        var shows = builder.CreateLabel("page_still_shows");
        builder.LoadBFromA();
        builder.LoadA(Ram.State);
        builder.LoadCFromA();
        builder.LoadAFromB();
        builder.StoreA(Ram.State);
        var used = builder.CreateLabel("page_in_use");
        builder.LoadAFromC();
        if (coversHud)
        {
            builder.AndImmediate(PageShows | 1); // whether it covers the HUD aside
        }

        builder.CompareImmediate(PageShows);
        builder.JumpRelative(0x20, used); // JR NZ: not a page shown that the prints had left
        builder.LoadAFromB();
        builder.Emit(0x1F); // RRA: bit 0, the prints land on the page
        builder.JumpRelative(0x30, used); // JR NC: the prints stay away
        prints.EmitErasePage();
        builder.Label(used);
        builder.LoadAFromB();
        builder.Emit(0x2F, 0xA1); // CPL; AND C: the bits that go clear
        builder.Emit(0xF5); // PUSH AF
        builder.Emit(0x1F); // RRA: bit 0, the prints leave the page
        builder.JumpAbsolute(0xD2, keeps); // JP NC
        prints.EmitDropPagePrints();
        builder.Label(keeps);
        builder.Emit(0xF1); // POP AF
        builder.AndImmediate(PageShows);
        builder.JumpRelative(0x28, shows); // JR Z
        prints.EmitErasePage();
        builder.Label(shows);
    }

    /// <summary>
    /// The frame wait's choice, in its vertical blank: the page, once the blanking its last use left has ended, or at once
    /// where it already shows and is blanked in place; else the scene. The target publishes the map chosen.
    /// </summary>
    internal void EmitPublish(GameBoyLoweringContext context)
    {
        var builder = context.Builder;
        var hardware = context.Hardware;
        var scene = builder.CreateLabel("page_publish_scrolled");
        var done = builder.CreateLabel("page_publish_done");
        builder.LoadA(Ram.State);
        builder.AndImmediate(PageShows);
        builder.JumpRelative(0x28, scene); // JR Z
        if (Erases)
        {
            var blank = builder.CreateLabel("page_publish_blank");
            builder.LoadA(checked((ushort)(Ram.Erase + 1)));
            builder.OrAFromA();
            builder.JumpRelative(0x28, blank); // JR Z: no blanking under way
            hardware.EmitSecondMapShownToFlags(blank);
            builder.JumpRelative(0x28, scene); // JR Z: the page, not shown, still holds cells of its last use
            builder.Label(blank);
        }

        hardware.EmitPublishSecondMap(
            () => builder.LoadA(Ram.Line),
            () =>
            {
                builder.LoadA(Ram.State);
                builder.AndImmediate(PageCoversHud);
            },
            done);
        builder.Label(scene);
        hardware.EmitPublishFirstMap();
        builder.Label(done);
    }
}
