namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Patterns for the H32 display and streams for the PSG.</summary>
public sealed class MegaDriveStaticSetup(Func<string, string> pathOf) : ISdkStaticSetupTarget
{
    public Target2DCapabilities Capabilities => MegaDriveRomCompiler.Capabilities;
    public string TargetName => MegaDriveRomCompiler.Intrinsics.TargetName;
    public Size2D Tilemap => new(32, 32);
    public bool PalettesFirst => false;
    public SceneTileTable? SetupTiles => null;
    public SdkStaticSetupStep.WorldStrip? Strip { get; private set; }
    public SdkGlyphTiles Glyphs { get; private set; } = SdkGlyphTiles.None;

    internal PsgAssets Audio { get; } = new(fmPlatform: MegaDriveRomCompiler.Intrinsics.TargetId);

    public void LoadWorldStrip(SdkStaticSetupStep.WorldStrip step) => Strip = step;

    public SdkGlyphTiles LoadFonts(IReadOnlyList<SdkLoadedFont> fonts) =>
        Glyphs = new(fonts, 2, TargetName, Vdp.PatternCount);

    public void CompleteTypedResources() { }
    public void PaintGlyphs() { } // Packed with all other patterns after palette assignment.

    private static Exception Unsupported(string feature) => new InternalCompilerError(
        $"Unsupported {feature} reached Mega Drive static setup after capability checking.");
    public void ApplyMusicAsset(SdkPluginMusicAssetResourceDeclaration music) => Audio.AddMusic(music, TargetName, pathOf);
    public void ApplySoundEffectAsset(SoundEffectAssetDeclaration soundEffect) => Audio.AddSoundEffect(soundEffect, TargetName, pathOf);
    internal List<WorldAssetDeclaration> Scenes { get; } = [];
    internal SdkStaticSetupStep.WorldLoad? Load { get; private set; }

    public void ApplyWorldAsset(WorldAssetDeclaration world) => Scenes.Add(world);

    internal Dictionary<(PaletteKind Kind, int Slot), IReadOnlyList<int>> Palettes { get; } = [];
    public void ApplyLogicalPalette(int slot, IReadOnlyList<int> tones, PaletteKind kind) => Palettes[(kind, slot)] = tones;
    public void SetRawPaletteColor(SdkStaticSetupStep.PluginRawPalette step) =>
        throw Diagnostics.Error(step.Span, DiagnosticCodes.SdkTargetUnsupported,
            "Mega Drive does not yet support Palette.Set. Use Palette.Background or Palette.Sprite.");
    // The first publication shares the print queue with every later one.
    internal List<(int Column, int Row)> TextCells { get; } = [];
    public void SetGlyph(int x, int y, int tile)
    {
        TextCells.Add((x, y));
        GlyphsOnBoard[y * Tilemap.Width + x] = tile;
    }
    internal Dictionary<int, int> GlyphsOnBoard { get; } = [];
    internal Dictionary<int, int> Cells { get; } = [];
    public void SetTile(int x, int y, int tile)
    {
        int position = y * Tilemap.Width + x;
        GlyphsOnBoard.Remove(position);
        Cells[position] = tile;
    }
    public void UseWorldMap(WorldMap2D map, WorldTileGrid tiles, int streamY) => throw Unsupported("map");
    public void RepeatWorldVertically() => throw Unsupported("map");
    public void LoadWorld(SdkStaticSetupStep.WorldLoad step)
    {
        ApplyWorldAsset(step.Scene);
        Load = step;
    }
}
