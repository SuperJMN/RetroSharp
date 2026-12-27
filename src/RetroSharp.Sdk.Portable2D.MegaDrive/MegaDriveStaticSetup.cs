namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Patterns for the H32 display and streams for the PSG.</summary>
public sealed class MegaDriveStaticSetup(Func<string, string> pathOf) : ISdkStaticSetupTarget
{
    public Target2DCapabilities Capabilities => MegaDriveRomCompiler.Capabilities;
    public string TargetName => MegaDriveRomCompiler.Intrinsics.TargetName;
    public Size2D Tilemap => Capabilities.BackgroundBufferTiles;
    public bool PalettesFirst => false;
    public SceneTileTable? SetupTiles => null;
    public SdkStaticSetupStep.WorldStrip? Strip { get; private set; }
    public SdkGlyphTiles Glyphs { get; private set; } = SdkGlyphTiles.None;

    internal PsgAssets Audio { get; } = new();

    public void LoadWorldStrip(SdkStaticSetupStep.WorldStrip step) => Strip = step;

    public SdkGlyphTiles LoadFonts(IReadOnlyList<SdkLoadedFont> fonts) =>
        Glyphs = new(fonts, 2, TargetName, Vdp.PatternCount);

    public void CompleteTypedResources() { }
    public void PaintGlyphs() { } // Packed with all other patterns after palette assignment.

    private static Exception Unsupported(string feature) => new InternalCompilerError(
        $"Unsupported {feature} reached Mega Drive static setup after capability checking.");
    public void ApplyMusicAsset(SdkPluginMusicAssetResourceDeclaration music) => Audio.AddMusic(music, TargetName, pathOf);
    public void ApplySoundEffectAsset(SoundEffectAssetDeclaration soundEffect) => Audio.AddSoundEffect(soundEffect, TargetName, pathOf);
    internal WorldAssetDeclaration? Scene { get; private set; }
    internal SdkStaticSetupStep.WorldLoad? Load { get; private set; }

    public void ApplyWorldAsset(WorldAssetDeclaration world)
    {
        if (Scene != null)
            throw Diagnostics.Error(world.Span, DiagnosticCodes.SdkOperationTarget, "Mega Drive supports one Tiled room. Load a single scene.");
        Scene = world;
    }

    public void ApplyLogicalPalette(int slot, IReadOnlyList<int> tones, PaletteKind kind) => throw Unsupported("palette");
    public void SetRawPaletteColor(SdkStaticSetupStep.PluginRawPalette step) => throw Unsupported("palette");
    public void SetTile(int x, int y, int tile) => throw Unsupported("tile");
    public void UseWorldMap(WorldMap2D map, WorldTileGrid tiles, int streamY) => throw Unsupported("map");
    public void RepeatWorldVertically() => throw Unsupported("map");
    public void LoadWorld(SdkStaticSetupStep.WorldLoad step)
    {
        ApplyWorldAsset(step.Scene);
        Load = step;
    }
}
