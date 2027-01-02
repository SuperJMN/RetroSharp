namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;
using VBlank = RetroSharp.GameBoy.Lowering.GameBoyLoweringMemory.VBlankScroll;

/// <summary>
/// The one list of what the background shows down the screen (<see cref="GameBoyMachineExtension.RasterEntries"/>), in a
/// program that shows more than its scroll: the scene, in its bands (<see cref="GameBoyLayers"/>), and the page that
/// covers it whole or from a row down (<see cref="Portable2DGameBoyScenePage"/>). Every frame wait writes it before its
/// vertical blank, and so does what turns the LCD on.
/// </summary>
internal sealed class Portable2DGameBoyPicture(Portable2DGameBoyScenePage page, Portable2DGameBoyCamera camera, int entries)
{
    internal const string ComposeLabel = "picture_compose";

    /// <summary>
    /// The entries of its longest list: the scene, a split more for each place where another band moves it, and the page's
    /// band under it. 0 where the scroll shadow is all the background shows.
    /// </summary>
    internal static int EntriesOf(Portable2DGameBoyBackgroundSetup background, SdkFrameBoundaryPlan boundary) =>
        !boundary.PublishesPage && background.Bands is null ? 0
        : 1 + (background.Bands?.Splits ?? 0) + (boundary.PublishesPage && background.TilemapSets.ShowsPageBand ? 1 : 0);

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

    // picture_compose: the scene, and then the page over it, whose whole takes the scene's place. The bands move on under it.
    // Changes every register.
    internal void EmitRoutine(GameBoyLoweringContext context)
    {
        var builder = context.Builder;
        var hardware = context.Hardware;
        builder.Label(ComposeLabel);
        if (page.IsPublished)
        {
            page.EmitChoiceToA(builder);
        }

        builder.Emit(0x1E, hardware.FirstMapLcdc); // LD E,n: of every entry, but for the page's map
        if (page.IsPublished)
        {
            page.EmitWhereCoversHud(builder, () => builder.Emit(0xCB, 0xAB)); // RES 5,E: no window
        }

        if (camera.HasBands)
        {
            camera.EmitBandEntries(page is { IsPublished: true, ShowsBand: true } ? page : null);
        }
        else
        {
            hardware.EmitStartRaster();
            builder.LoadA(VBlank.X);
            builder.LoadBFromA();
            builder.LoadA(VBlank.Y);
            builder.LoadCFromA();
            hardware.EmitWriteRaster();
        }

        if (!page.IsPublished)
        {
            builder.Return();
            return;
        }

        page.EmitReturnUnlessShown(builder);
        var covers = builder.CreateLabel("picture_page");
        if (page.ShowsBand)
        {
            var whole = builder.CreateLabel("picture_page_whole");
            builder.CompareImmediate(Portable2DGameBoyScenePage.Whole);
            builder.JumpRelative(0x28, whole); // JR Z
            page.EmitLineToA(builder);
            hardware.EmitSplitRaster();
            builder.JumpRelative(0x18, covers); // JR
            builder.Label(whole);
        }

        hardware.EmitStartRaster();
        builder.Label(covers);
        builder.LoadBc(page.ScrollY); // SCX 0
        builder.Emit(0xCB, 0xDB); // SET 3,E: the second tile map
        hardware.EmitWriteRaster();
        builder.Return();
    }
}
