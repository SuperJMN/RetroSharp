namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

/// <summary>The strip and font patterns used by the H32 display.</summary>
public sealed class MegaDriveStaticSetup : ISdkStaticSetupTarget
{
    public Target2DCapabilities Capabilities => MegaDriveRomCompiler.Capabilities;
    public string TargetName => MegaDriveRomCompiler.Intrinsics.TargetName;
    public Size2D Tilemap => Capabilities.BackgroundBufferTiles;
    public bool PalettesFirst => false;
    public SceneTileTable? SetupTiles => null;
    public SdkStaticSetupStep.WorldStrip? Strip { get; private set; }
    public SdkGlyphTiles Glyphs { get; private set; } = SdkGlyphTiles.None;

    public void LoadWorldStrip(SdkStaticSetupStep.WorldStrip step) => Strip = step;

    public SdkGlyphTiles LoadFonts(IReadOnlyList<SdkLoadedFont> fonts) =>
        Glyphs = new(fonts, 2, TargetName, Vdp.PatternCount);

    public void CompleteTypedResources() { }
    public void PaintGlyphs() { } // Packed with all other patterns after palette assignment.

    private static Exception Unsupported(string feature) => new InternalCompilerError(
        $"Unsupported {feature} reached Mega Drive static setup after capability checking.");
    public void ApplyMusicAsset(SdkPluginMusicAssetResourceDeclaration music) => throw Unsupported("music");
    public void ApplySoundEffectAsset(SoundEffectAssetDeclaration soundEffect) => throw Unsupported("sound effect");
    public void ApplyWorldAsset(WorldAssetDeclaration world) => throw Unsupported("scene");
    public void ApplyLogicalPalette(int slot, IReadOnlyList<int> tones, PaletteKind kind) => throw Unsupported("palette");
    public void SetRawPaletteColor(SdkStaticSetupStep.PluginRawPalette step) => throw Unsupported("palette");
    public void SetTile(int x, int y, int tile) => throw Unsupported("tile");
    public void UseWorldMap(WorldMap2D map, WorldTileGrid tiles, int streamY) => throw Unsupported("map");
    public void RepeatWorldVertically() => throw Unsupported("map");
    public void LoadWorld(SdkStaticSetupStep.WorldLoad step) => throw Unsupported("scene");
}
