namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;
using VBlank = RetroSharp.GameBoy.Lowering.GameBoyLoweringMemory.VBlankScroll;

/// <summary>
/// The one list of what the background shows down the screen (<see cref="GameBoyMachineExtension.RasterEntries"/>), in a
/// program that shows more than its scroll: the scene, and the page that covers it whole or from a row down
/// (<see cref="Portable2DGameBoyScenePage"/>). Every frame wait writes it before its vertical blank, and so does what
/// turns the LCD on.
/// </summary>
internal sealed class Portable2DGameBoyPicture(Portable2DGameBoyScenePage page, int entries)
{
    private const string ComposeLabel = "picture_compose";

    /// <summary>The entries of its longest list: the scene, and the page's band under it. 0 where the scroll shadow is all the background shows.</summary>
    internal static int EntriesOf(Portable2DGameBoyBackgroundSetup background, SdkFrameBoundaryPlan boundary) =>
        !boundary.PublishesPage ? 0 : background.TilemapSets.ShowsPageBand ? 2 : 1;

    internal bool IsUsed => entries != 0;

    /// <summary>The list for the next publication. Changes every register.</summary>
    internal void EmitCompose(GameBoyLoweringContext context)
    {
        if (IsUsed)
        {
            context.Builder.Call(ComposeLabel);
        }
    }

    /// <summary>With the LCD off: turns it on with the picture as it stands. Changes every register.</summary>
    internal void EmitShow(GameBoyLoweringContext context)
    {
        EmitCompose(context);
        context.Hardware.EmitPublishRaster();
    }

    // picture_compose. Changes every register.
    internal void EmitRoutine(GameBoyLoweringContext context)
    {
        var builder = context.Builder;
        var hardware = context.Hardware;
        var whole = builder.CreateLabel("picture_page_whole");
        var covers = builder.CreateLabel("picture_page");
        builder.Label(ComposeLabel);
        page.EmitChoiceToA(builder);
        builder.Emit(0x1E, hardware.FirstMapLcdc); // LD E,n: of every entry, but for the page's map
        page.EmitWhereCoversHud(builder, () => builder.Emit(0xCB, 0xAB)); // RES 5,E: no window
        builder.CompareImmediate(Portable2DGameBoyScenePage.Whole);
        builder.JumpRelative(0x28, whole); // JR Z

        hardware.EmitStartRaster();
        builder.LoadA(VBlank.X);
        builder.LoadBFromA();
        builder.LoadA(VBlank.Y);
        builder.LoadCFromA();
        hardware.EmitWriteRaster();
        if (page.ShowsBand)
        {
            page.EmitReturnUnlessBand(builder);
            page.EmitLineToA(builder);
            hardware.EmitSplitRaster();
            builder.JumpRelative(0x18, covers); // JR
        }
        else
        {
            builder.Return();
        }

        builder.Label(whole);
        hardware.EmitStartRaster();
        builder.Label(covers);
        builder.LoadBc(page.ScrollY); // SCX 0
        builder.Emit(0xCB, 0xDB); // SET 3,E: the second tile map
        hardware.EmitWriteRaster();
        builder.Return();
    }
}
