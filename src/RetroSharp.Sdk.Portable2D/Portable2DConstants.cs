namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

// The target facts Portable2D publishes to source as compile-time constants (TargetConstants): the playfield's size, the
// screen less the HUD's rows, so games can express viewport-relative values such as camera dead-zone edges without
// target-specific numbers, the levels of a screen fade, which the SDK's screen effect steps through, and whether the
// target and the program's draws show sprite effects in a free sprite palette. The program's analyses may declare
// another value for some (SdkConstantRounds), such as the playfield's height under a HUD.
internal static class Portable2DConstants
{
    private const string HudSprites = "__rs_hud_sprites";

    private const string SpriteEffects = "__rs_sprite_palette_effects";

    // The pixels of a background row.
    private const int CellPixels = 8;

    /// <summary>Portable2D's constants.</summary>
    internal static TargetConstants All { get; } = new(
    [
        new("TileLayout", "SpriteColumnsFirst", capabilities => capabilities.SpriteColumnsFirst ? 1 : 0),
        new("TileLayout", "HasBuiltinTiles", capabilities => capabilities.HasBuiltinTiles ? 1 : 0),
        new("Viewport", "Width", capabilities => capabilities.ScreenPixels.Width),

        // The screen's height, which a HUD's analyzer declares the playfield's: the screen's less the HUD's rows (#3237).
        // Its rows are the HUD's first screen row (PlayfieldRows).
        new("Viewport", "Height", capabilities => capabilities.ScreenTiles.Height * CellPixels, "Viewport.Height"),

        // The screen's last rows a television may crop (Target2DCapabilities.CroppedBottomRows), which the HUD's analyzer
        // leaves below the HUD (#3477).
        new("", "__rs_cropped_rows", capabilities => capabilities.CroppedBottomRows),

        // The pixels of the cells a centred start is a multiple of (Target2DCapabilities.CentredStartCells): 8, or 16
        // where the background's palettes cover 16-pixel cells, by which the follow rounds the start it holds the camera
        // at over a scene smaller than the playfield (follow.rcs, Start), as the target's camera starts there (#3666).
        new("", "__rs_centre_cell", capabilities => capabilities.CentredStartCells * CellPixels),

        // The first pixel the screen shows while the camera scrolls: 8 where a scrolling camera blanks the leftmost
        // column, 0 elsewhere.
        new("Viewport", "Left", capabilities => capabilities.ScrollingLeftInset),

        // The level of black for Screen.Play's fades (Target2DCapabilities.ScreenFadeLevels); SDK source reads it.
        new("", "__rs_screen_levels", capabilities => capabilities.ScreenFadeLevels),

        // The bytes of the machine's palette (Target2DCapabilities.PaletteBytes), the game's colors the screen effect
        // keeps; SDK source reads it.
        new("", "__rs_screen_colors", capabilities => capabilities.PaletteBytes),

        // The buttons the target's pad has (Target2DCapabilities.PadButtons), bit n for the Button n, which the input
        // analyzer reads to warn at a read of a button the pad lacks.
        new("", "__rs_pad_buttons", capabilities => capabilities.PadButtons),

        // 1 where the program's Flash and Glow may show in colors of their own, which the sprite effects' analyzer
        // declares where a draw can ask for one, else 0: SDK source steps the effects and reads them in a draw's
        // visibility, and the targets look for the colors (SdkStaticSetupPlan.SpriteEffectDraws).
        new("", SpriteEffects, _ => 0, "whether Flash and Glow sprites show in a palette of their own (1 for yes)"),

        // 1 where the program plays a screen effect, which the sprite effects' analyzer declares where Screen.Play is
        // called, else 0: SDK source keeps the game's colors for the effect only then (__rs_screen.Load).
        new("", "__rs_screen_effects", _ => 0, "whether the program plays a screen effect with Screen.Play (1 for yes)"),

        // Static array bound for the largest scene. Unused arrays disappear in programs without animations.
        new("", "__rs_animation_slots", _ => 1, "the number of animated tiles in the largest scene"),

        // The number of no frame, a member of SpriteFrame that keeps the language's storage of it wide enough: a byte's
        // last, or a word's where the frames' analyzer finds a sprite with more than a byte numbers (#442).
        new("", "__rs_no_frame", _ => byte.MaxValue, "the number that no frame of a sprite has"),

        // 1 where the HUD is drawn with sprites (SdkHud.Sprites), else 0, which hud.rcs reads as Hud.UsesSprites (#3375).
        // The camera that decides it is known once the program is lowered, so the frontend's preparation settles it
        // (TargetFrontendPreparation.Prepare), not the analyses.
        new("", HudSprites, _ => 0) { Analyzed = false },

        // The HUD's rows, which the HUD's analyzer declares (#3236) and hud.rcs reads as Hud.Rows (#4281): 0 without a HUD.
        new("", "__rs_hud_rows", _ => 0, "Hud.Rows"),
    ]);

    /// <summary>
    /// The playfield's rows under <paramref name="values"/>, those of <c>Viewport.Height</c>: the screen row the HUD
    /// starts at, as SDK source reads it too (hud.rcs).
    /// </summary>
    internal static int PlayfieldRows(IReadOnlyDictionary<string, int> values) => values[All.Named("Viewport", "Height")!.Lowered] / CellPixels;

    internal static bool ScreenEffects(IReadOnlyDictionary<string, int> values) => values[All.Named("", "__rs_screen_effects")!.Lowered] != 0;

    internal static int NoFrame(IReadOnlyDictionary<string, int> values) => values[All.Named("", "__rs_no_frame")!.Lowered];

    /// <summary>The values of <paramref name="capabilities"/>' target with the HUD drawn with sprites or not.</summary>
    internal static IReadOnlyDictionary<string, int> Values(Target2DCapabilities capabilities, bool hudSprites) =>
        new Dictionary<string, int>(All.Values(capabilities), StringComparer.Ordinal)
        {
            [All.Named("", HudSprites)!.Lowered] = hudSprites ? 1 : 0,
        };

    /// <summary>
    /// Whether the program bound as <paramref name="binding"/> reads whether the HUD is drawn with sprites, such as through
    /// <c>Hud.UsesSprites</c> (<see cref="TargetConstants.Reads"/>).
    /// </summary>
    internal static bool ReadsHudSprites(NameBinding binding) => TargetConstants.Reads(binding, All.Named("", HudSprites)!);
}
