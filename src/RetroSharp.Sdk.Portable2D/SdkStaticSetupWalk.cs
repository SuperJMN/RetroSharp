namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The hardware actions a target gives <see cref="SdkStaticSetupWalk"/>. The walk checks each declared value
/// against the target's facts and composes the declared world; the target writes what it is handed.
/// </summary>
public interface ISdkStaticSetupTarget
{
    Target2DCapabilities Capabilities { get; }

    /// <summary>The target's name in diagnostics.</summary>
    string TargetName { get; }

    /// <summary>The background tilemap that static tile writes and a declared world's stream row address.</summary>
    Size2D Tilemap { get; }

    /// <summary>
    /// Whether the target takes every palette write, the palette declarations then the setup's palette calls in order,
    /// before any other resource or step, because its sprites and scenes place around the entries the program writes.
    /// Otherwise each palette write comes in its place among the others.
    /// </summary>
    bool PalettesFirst { get; }

    void ApplyMusicAsset(SdkPluginMusicAssetResourceDeclaration music);

    void ApplySoundEffectAsset(SoundEffectAssetDeclaration soundEffect);

    void ApplyWorldAsset(WorldAssetDeclaration world);

    /// <summary>Runs once every typed resource is applied, before the legacy steps.</summary>
    void CompleteTypedResources();

    void ApplyLogicalPalette(int slot, IReadOnlyList<int> tones, PaletteKind kind);

    /// <summary>A raw palette write, in the target's own index and value ranges, which the target checks.</summary>
    void SetRawPaletteColor(SdkStaticSetupStep.PluginRawPalette step);

    /// <summary>
    /// The table of the scene static tilemap_set and tilemap_fill draw on (#2368), which numbers their tiles by its
    /// tilesets; null without a scene with a tileset, where they place the target's tiles.
    /// </summary>
    SceneTileTable? SetupTiles { get; }

    void SetTile(int x, int y, int tile);
    void SetGlyph(int x, int y, int tile) => SetTile(x, y, tile);

    /// <summary>
    /// Places the glyphs of the fonts the setup's prints use among the background tiles, after the sprite assets'
    /// (#3232) or before every scene's own (<see cref="SdkStaticSetupPlan.SceneGlyphs"/>, #3234), and returns where they are.
    /// </summary>
    SdkGlyphTiles LoadFonts(IReadOnlyList<SdkLoadedFont> fonts);

    /// <summary>
    /// Gives the loaded glyphs the colors of the background palette their cells show, once the setup's steps have set it
    /// (<see cref="SdkGlyphTiles.Paint"/>, #3253).
    /// </summary>
    void PaintGlyphs();

    void UseWorldMap(WorldMap2D map, WorldTileGrid tiles, int streamY);

    void RepeatWorldVertically();

    void LoadWorld(SdkStaticSetupStep.WorldLoad step);

    void LoadWorldStrip(SdkStaticSetupStep.WorldStrip step);
}

/// <summary>
/// The one walk of a <see cref="SdkStaticSetupPlan"/>: the typed resources in declaration order, then the legacy
/// steps in code order, each checked and handed to the target; the palette writes first for a target that takes them
/// before its scenes (<see cref="ISdkStaticSetupTarget.PalettesFirst"/>).
/// </summary>
internal sealed class SdkStaticSetupWalk : ISdkStaticSetupStepVisitor
{
    private readonly ISdkStaticSetupTarget target;
    private readonly SdkWorldColumns world;
    private SdkGlyphTiles glyphs = SdkGlyphTiles.None;

    // Whether the palette writes are already handed to the target, which the main pass then skips.
    private bool palettesApplied;

    private SdkStaticSetupWalk(ISdkStaticSetupTarget target)
    {
        this.target = target;
        world = new SdkWorldColumns(target.TargetName);
    }

    internal static void Apply(
        SdkStaticSetupPlan plan,
        ISdkStaticSetupTarget target)
    {
        var walk = new SdkStaticSetupWalk(target);
        if (target.PalettesFirst)
        {
            walk.ApplyPalettes(plan);
        }

        foreach (var declaration in plan.TypedResources)
        {
            walk.ApplyTypedResource(declaration);
        }

        target.CompleteTypedResources();
        walk.glyphs = target.LoadFonts(plan.Fonts);

        foreach (var step in plan.LegacySteps)
        {
            step.Accept(walk);
        }

        target.PaintGlyphs();
    }

    private void ApplyTypedResource(SdkTypedResourceDeclaration declaration)
    {
        switch (declaration)
        {
            case ISdkObjectPatternResourceDeclaration:
                // The library's tenant of the target's object patterns compiles the sprites and their clips.
                break;
            case SdkPluginMusicAssetResourceDeclaration music:
                target.ApplyMusicAsset(music);
                break;
            case SoundEffectAssetDeclaration soundEffect:
                target.ApplySoundEffectAsset(soundEffect);
                break;
            case WorldAssetDeclaration world:
                target.ApplyWorldAsset(world);
                break;
            case SdkPluginPaletteResourceDeclaration palette when !palettesApplied:
                ApplyPluginPalette(palette.Descriptor, palette.Span);
                break;
            case SdkPluginPaletteResourceDeclaration:
                break;
            case SdkPluginFontAssetResourceDeclaration or SdkPluginIconAssetResourceDeclaration:
                // A font or an icon loads nothing by itself: only the glyphs prints show load.
                break;
            default:
                throw new InternalCompilerError(
                    $"{target.TargetName} target does not support typed resource '{declaration.Handle.ResourceId}'.");
        }
    }

    public void Visit(SdkStaticSetupStep.DeferredDiagnostic step) => throw step.Error;

    public void Visit(SdkStaticSetupStep.PluginRawPalette step)
    {
        if (!palettesApplied)
        {
            SetRawPaletteColor(step);
        }
    }

    public void Visit(SdkStaticSetupStep.LogicalPalette step)
    {
        if (!palettesApplied)
        {
            ApplyLogicalPalette(step);
        }
    }

    // The palette declarations in declaration order, then the setup's palette calls in code order.
    private void ApplyPalettes(SdkStaticSetupPlan plan)
    {
        foreach (var palette in plan.TypedResources.OfType<SdkPluginPaletteResourceDeclaration>())
        {
            ApplyPluginPalette(palette.Descriptor, palette.Span);
        }

        var palettes = new PaletteSteps(this);
        foreach (var step in plan.LegacySteps)
        {
            step.Accept(palettes);
        }

        palettesApplied = true;
    }

    private void SetRawPaletteColor(SdkStaticSetupStep.PluginRawPalette step) => target.SetRawPaletteColor(step);

    private void ApplyLogicalPalette(SdkStaticSetupStep.LogicalPalette step)
    {
        var slot = Checked(step.Slot, 0, 255, $"{step.InvocationName} argument 1", step.Span);
        SdkPaletteValidator.Validate(target.Capabilities, step.Kind, slot, step.Colors.Length, step.Span);
        var tones = step.Colors
            .Select((tone, index) => Checked(tone, 0, 3, $"{step.InvocationName} argument {index + 2}", step.Span))
            .ToArray();
        target.ApplyLogicalPalette(slot, tones, step.Kind);
    }

    public void Visit(SdkStaticSetupStep.SetTile step) => SetTile(step.InvocationName, step.X, step.Y, step.Tile, step.Span);

    public void Visit(SdkStaticSetupStep.FillTiles step) =>
        FillTiles(step.InvocationName, step.X, step.Y, step.Width, step.Height, step.Tile, step.Span);

    public void Visit(SdkStaticSetupStep.PrintText step)
    {
        foreach (var (column, row, tile) in glyphs.Cells(step, target.Capabilities.ScreenTiles))
        {
            target.SetGlyph(column, row, tile);
        }
    }

    public void Visit(SdkStaticSetupStep.WorldColumn step) => world.Add(step);

    public void Visit(SdkStaticSetupStep.WorldFlags step) => world.Add(step);

    public void Visit(SdkStaticSetupStep.WorldMap step)
    {
        var (map, tiles, streamY) = world.Map(step, target.Tilemap);
        target.UseWorldMap(map, tiles, streamY);
    }

    public void Visit(SdkStaticSetupStep.WorldRepeatVertically step) => target.RepeatWorldVertically();

    // The program's camera description holds the declaration (SdkCameraStreamingFeatures.RepeatsHorizontally).
    public void Visit(SdkStaticSetupStep.WorldRepeatHorizontally step)
    {
    }

    public void Visit(SdkStaticSetupStep.WorldLoad step) => target.LoadWorld(step);

    public void Visit(SdkStaticSetupStep.WorldStrip step) => target.LoadWorldStrip(step);

    // The palette calls alone, for the pass before the others; a deferred error waits for the main pass, in code order.
    private sealed class PaletteSteps(SdkStaticSetupWalk walk) : ISdkStaticSetupStepVisitor
    {
        public void Visit(SdkStaticSetupStep.PluginRawPalette step) => walk.SetRawPaletteColor(step);

        public void Visit(SdkStaticSetupStep.LogicalPalette step) => walk.ApplyLogicalPalette(step);

        public void Visit(SdkStaticSetupStep.DeferredDiagnostic step) { }

        public void Visit(SdkStaticSetupStep.SetTile step) { }

        public void Visit(SdkStaticSetupStep.FillTiles step) { }

        public void Visit(SdkStaticSetupStep.PrintText step) { }

        public void Visit(SdkStaticSetupStep.WorldColumn step) { }

        public void Visit(SdkStaticSetupStep.WorldFlags step) { }

        public void Visit(SdkStaticSetupStep.WorldMap step) { }

        public void Visit(SdkStaticSetupStep.WorldRepeatVertically step) { }

        public void Visit(SdkStaticSetupStep.WorldRepeatHorizontally step) { }

        public void Visit(SdkStaticSetupStep.WorldLoad step) { }

        public void Visit(SdkStaticSetupStep.WorldStrip step) { }
    }

    private void ApplyPluginPalette(SdkPluginPaletteDescriptor descriptor, SourceSpan at)
    {
        var kind = descriptor.Kind;
        var slot = Checked(descriptor.Slot, 0, 255, $"{descriptor.DisplayName} palette slot", at);
        SdkPaletteValidator.Validate(target.Capabilities, kind, slot, descriptor.Tones.Count, at);
        var tones = descriptor.Tones
            .Select((tone, index) => Checked(tone, 0, 3, $"{descriptor.DisplayName} palette tone {index}", at))
            .ToArray();
        target.ApplyLogicalPalette(slot, tones, kind);
    }

    // x and y count the tiles of the setup scene's tileset: a tile of 16x16 or 32x32 pixels fills the 2x2 or 4x4 cells
    // of the grid that starts at its x and y (#2373).
    private void SetTile(string invocationName, int x, int y, int tile, SourceSpan at)
    {
        var (tilemap, scale) = (target.Tilemap, SceneTileTable.ScaleOf(target.SetupTiles));
        x = Checked(x, 0, SceneTileTable.GridCells(tilemap.Width, scale) - 1, $"{invocationName} argument 1", at);
        y = Checked(y, 0, SceneTileTable.GridCells(tilemap.Height, scale) - 1, $"{invocationName} argument 2", at);
        tile = Checked(tile, 0, 255, $"{invocationName} argument 3", at);
        PlaceCells(x, y, tile);
    }

    private void FillTiles(string invocationName, int x, int y, int width, int height, int tile, SourceSpan at)
    {
        var (tilemap, scale) = (target.Tilemap, SceneTileTable.ScaleOf(target.SetupTiles));
        var columns = SceneTileTable.GridCells(tilemap.Width, scale);
        var rows = SceneTileTable.GridCells(tilemap.Height, scale);
        x = Checked(x, 0, columns - 1, $"{invocationName} argument 1", at);
        y = Checked(y, 0, rows - 1, $"{invocationName} argument 2", at);
        width = Checked(width, 1, columns, $"{invocationName} argument 3", at);
        height = Checked(height, 1, rows, $"{invocationName} argument 4", at);
        tile = Checked(tile, 0, 255, $"{invocationName} argument 5", at);
        Checked(x + width, 1, columns, $"{invocationName} arguments 1 and 3", at);
        Checked(y + height, 1, rows, $"{invocationName} arguments 2 and 4", at);
        for (var row = y; row < y + height; row++)
        {
            for (var column = x; column < x + width; column++)
            {
                PlaceCells(column, row, tile);
            }
        }
    }

    // The cells of a tile that lie on the tilemap: those of a last partial grid row or column past it are dropped.
    private void PlaceCells(int x, int y, int tile)
    {
        var tilemap = target.Tilemap;
        foreach (var cell in SceneTileTable.CellsOf(target.SetupTiles, x, y, tile))
        {
            if (cell.Column < tilemap.Width && cell.Row < tilemap.Height)
            {
                target.SetTile(cell.Column, cell.Row, cell.Tile);
            }
        }
    }

    private int Checked(int value, int min, int max, string context, SourceSpan at) =>
        SdkArgumentRange.Checked(value, min, max, context, at, target.TargetName);
}
