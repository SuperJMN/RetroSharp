namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family;

/// <summary>
/// Portable2D's Master System / Game Gear runtime <c>Tilemap.Set</c>, <c>Text.Print</c>, and <c>Hud.Print</c> lowering
/// over the target's hardware cell-write queue (<see cref="Z80FamilyCellWriteQueue"/>). It reserves its text cells while
/// the program is prepared, and builds its emitters once the target's lowering services exist.
/// </summary>
internal sealed class Portable2DMasterSystemTilemapWrites
{
    // The Master System's 32 x 24 cells, which the kept cells and the scene's saved ones share at most, as the fixed
    // block they had before the library reserved them did.
    private const int ScreenCells = 32 * 24;

    private readonly MasterSystemCellWriteSetup setup;
    private readonly Portable2DMasterSystemBackgroundSetup background;
    private readonly Portable2DMasterSystemRam ram;
    private readonly Portable2DMasterSystemScenePage page;
    private readonly Action<string>? emitJumpIfRowStays;
    private Z80FamilyTilemapSetEmitter? sets;
    private Z80FamilyTextCells? textCells;

    internal Portable2DMasterSystemTilemapWrites(
        MasterSystemCellWriteSetup setup,
        Portable2DMasterSystemBackgroundSetup background,
        Portable2DMasterSystemRam ram,
        Portable2DMasterSystemScenePage page,
        Action<string>? emitJumpIfRowStays)
    {
        this.setup = setup;
        this.emitJumpIfRowStays = emitJumpIfRowStays;
        this.background = background;
        this.ram = ram;
        this.page = page;
        var kept = background.KeptCells.Cells.Count;
        ram.ReserveTextCells(setup.Ram, kept + (SavesScenePrints ? background.KeptCells.HudFirst : 0));
        if (SavesScenePrints && ram.TextCells is not null)
        {
            ram.ReserveScenePrints(setup.Ram);
        }
    }

    // The scene's prints outside the HUD wait apart from the page's while it shows, after the kept cells, when both fit
    // in the screen's cells.
    private bool ScenePrintsFit => background.KeptCells.Cells.Count + background.KeptCells.HudFirst <= ScreenCells;

    private bool SavesScenePrints => page.IsUsed && ScenePrintsFit;

    internal void AttachLoweringContext(MasterSystemLoweringContext context, SdkFrameBoundaryPlan frame)
    {
        sets = new Z80FamilyTilemapSetEmitter(
            context.Builder,
            context.Intrinsics,
            setup.QueueLayout,
            context.Hardware.EmitCellWriteQueueCellRoutine,
            setup.IsUsed,
            background.TileTables,
            Math.Max(1, background.Video.ActivatedWorlds.Count),
            ram.WorldActivation?.ActiveWorld,
            setup.WritesCells);

        var cells = ram.TextCells;
        // A program that keeps no cell has none to save.
        var saved = ram.ScenePrints is { } scenePrints && cells is not null
            ? new Z80FamilyScenePrints(
                checked((ushort)(cells.Cells + (background.KeptCells.Cells.Count * SdkKeptCells.CellBytes))),
                scenePrints.Printed)
            : null;
        if (page.IsUsed && background.KeptCells.PrintsUncoveredScene && !ScenePrintsFit)
        {
            setup.ReportWarning(Diagnostics.Warning(
                DiagnosticCodes.AssetLimitation,
                ScenePrintsLost(context.Hardware.Profile.DisplayName, background.KeptCells.Cells.Count, background.KeptCells.HudFirst)));
        }

        var textPage = page.IsUsed && ram.ScenePage.Required() is var pageRam
            ? new Z80FamilyTextPage(pageRam.State, Offset: 0)
            {
                Shown = pageRam.Shown,
                Place = page.ShowsBand ? Portable2DMasterSystemScenePage.PlaceLabel : null,
                HudHeld = page.CoversHudRows ? pageRam.Hud : null,
                ScenePrints = saved,
                EmitJumpIfRowStays = emitJumpIfRowStays,
            }
            : null;

        textCells = new Z80FamilyTextCells(
            context.Builder,
            setup.QueueLayout,
            context.Hardware.EmitDiscardCellWriteQueue,
            context.Hardware.EmitQueueCellAtHlCall,
            new Z80FamilyTextCellLayout(
                cells?.Changed,
                cells?.Cursor,
                cells?.Cells,
                ram.WorldActivation?.PendingWorld,
                HudCellZero: null,
                HudSprites: background.Image.ReservedSpriteCount != 0 ? ram.HudSprites.Required().Drawn : null)
            {
                Page = textPage,
            },
            background.KeptCells,
            frame.WaitsForFrames,
            new SdkTextPrinting(background.TilemapSets, background.StaticSetup, background.Glyphs, context.Functions, context.ResourceDeclarations));
    }

    internal bool IsUsed => Sets.IsUsed;

    private Z80FamilyTilemapSetEmitter Sets =>
        sets ?? throw new InternalCompilerError("Portable2D's Master System tilemap writes were emitted before the lowering context was attached.");

    private Z80FamilyTextCells TextCells =>
        textCells ?? throw new InternalCompilerError("Portable2D's Master System text cells were emitted before the lowering context was attached.");

    internal bool HoldsScenePrints => TextCells.HoldsScenePrints;

    /// <summary>
    /// The warning of a program that covers its scene and keeps too many cells for the scene's to wait apart from the
    /// page's while the page shows.
    /// </summary>
    internal static string ScenePrintsLost(string target, int kept, int outsideHud) =>
        $"Portable2D scene: on {target} a Text.Print the scene shows outside the HUD does not come back with Scene.Uncover in this program. "
        + $"Its prints keep {kept} cells of the screen, and the {outsideHud} outside the HUD need as many again while the page shows, "
        + $"of {ScreenCells} in all. Print at constant columns and rows, which keep only the cells they write.";

    internal void EmitTextSinkCall(TextSinkCallSyntax call, Action emit) =>
        TextCells.EmitTextSinkCall(call, emit);

    internal void EmitResourceDeclarationCall(FunctionCall call, Sdk2DCallSite site, MasterSystemLoweringContext context) =>
        TextCells.EmitResourceDeclarationCall(Sets, call, site, context.Expressions);

    internal void EmitBootCellInitialization() => TextCells.EmitHudStart();

    internal void EmitFrameCellFeed() => TextCells.EmitFeedCall();

    internal void EmitBeforeCellQueueWrite() => TextCells.EmitDropCall();

    internal void EmitRoutines(bool cameraWritesEdges)
    {
        Sets.EmitRoutines();
        TextCells.EmitRoutines(cameraWritesEdges, ram.StagedRow?.Start);
    }

    internal void EmitKeepScenePrints() => TextCells.EmitKeepScenePrints();

    internal void EmitDropPagePrints() => TextCells.EmitDropPagePrints();

    internal void EmitDiscard() => TextCells.EmitDiscard();

    internal Action DropCall => TextCells.EmitDropCall;

    internal void EmitPrintPageAgain() => TextCells.EmitPrintPageAgain();

    internal void EmitForgetColumnCall() => TextCells.EmitForgetColumnCall();

    internal void EmitForgetRowCall() => TextCells.EmitForgetRowCall();

    internal void EmitPatchRowPrintsCall() => TextCells.EmitPatchRowPrintsCall();

    internal void EmitStageHudRowCall() => TextCells.EmitStageHudRowCall();
}
