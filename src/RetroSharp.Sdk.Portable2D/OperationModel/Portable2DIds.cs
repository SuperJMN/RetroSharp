namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The operation, resource and capability IDs Portable2D compares after resolution. The library does not reference its
/// plugin. Portable2DRegistrationArchitectureTests checks that the two agree and confines comparisons to the catalog
/// files. The targets and storage report consume the resulting plans (#3344).
/// </summary>
public static class Portable2DIds
{
    public const string SpriteDrawOperationId = "RetroSharp.Portable2D.SpriteDraw";
    public const string SpriteDrawWorldOperationId = "RetroSharp.Portable2D.SpriteDrawWorld";
    public const string SpriteDrawTransformedOperationId = "RetroSharp.Portable2D.SpriteDrawTransformed";
    public const string SpriteWidthOperationId = "RetroSharp.Portable2D.SpriteWidth";
    public const string AnimationFrameOperationId = "RetroSharp.Portable2D.AnimationFrame";
    public const string AnimationAdvanceOperationId = "RetroSharp.Portable2D.AnimationAdvance";
    public const string AnimationPoseOperationId = "RetroSharp.Portable2D.AnimationPose";
    public const string CameraAabbTilesOperationId = "RetroSharp.Portable2D.CameraAabbTiles";
    public const string CameraAabbHitTopOperationId = "RetroSharp.Portable2D.CameraAabbHitTop";
    public const string WorldRunOperationId = "RetroSharp.Portable2D.WorldRun";
    public const string WorldAabbTilesOperationId = "RetroSharp.Portable2D.WorldAabbTiles";
    public const string WorldAabbHitTopOperationId = "RetroSharp.Portable2D.WorldAabbHitTop";
    public const string WorldTileKindScanOperationId = "RetroSharp.Portable2D.WorldTileKindScan";
    public const string WorldTileFlagsAtOperationId = "RetroSharp.Portable2D.WorldTileFlagsAt";
    public const string WorldCollectOperationId = "RetroSharp.Portable2D.WorldCollect";
    public const string WorldSetTileOperationId = "RetroSharp.Portable2D.WorldSetTile";
    public const string WorldTileChangeOperationId = "RetroSharp.Portable2D.WorldTileChange";
    public const string ChangeCountOperationId = "RetroSharp.Portable2D.ChangeCount";
    public const string ChangeCellOperationId = "RetroSharp.Portable2D.ChangeCell";
    public const string ChangeFlagsOperationId = "RetroSharp.Portable2D.ChangeFlags";
    public const string ChangeRowOperationId = "RetroSharp.Portable2D.ChangeRow";
    public const string CameraVerticalScrollMaxOperationId = "RetroSharp.Portable2D.CameraVerticalScrollMax";
    public const string CameraFollowVerticalLimitOperationId = "RetroSharp.Portable2D.CameraFollowVerticalLimit";
    public const string CameraInitOperationId = "RetroSharp.Portable2D.CameraInit";
    public const string CameraSetPositionOperationId = "RetroSharp.Portable2D.CameraSetPosition";
    public const string CameraApplyOperationId = "RetroSharp.Portable2D.CameraApply";
    public const string CameraXOperationId = "RetroSharp.Portable2D.CameraX";
    public const string CameraYOperationId = "RetroSharp.Portable2D.CameraY";
    public const string MusicPlayOperationId = "RetroSharp.Portable2D.MusicPlay";
    public const string MusicPlayCapabilityId = MusicPlayOperationId;
    public const string SfxPlayOperationId = "RetroSharp.Portable2D.SfxPlay";
    public const string SfxPlayCapabilityId = SfxPlayOperationId;
    public const string SfxStopOperationId = "RetroSharp.Portable2D.SfxStop";
    public const string AudioStopCapabilityId = "RetroSharp.Portable2D.AudioStop";
    public const string AudioInitOperationId = "RetroSharp.Portable2D.AudioInit";
    public const string AudioUpdateOperationId = "RetroSharp.Portable2D.AudioUpdate";
    public const string MusicStopOperationId = "RetroSharp.Portable2D.MusicStop";
    public const string WorldBeginActivateOperationId = "RetroSharp.Portable2D.WorldBeginActivate";
    public const string WorldAdvanceActivationOperationId = "RetroSharp.Portable2D.WorldAdvanceActivation";
    public const string WorldIsActiveOperationId = "RetroSharp.Portable2D.WorldIsActive";
    public const string WorldIsActivatingOperationId = "RetroSharp.Portable2D.WorldIsActivating";
    public const string SceneColorOperationId = "RetroSharp.Portable2D.SceneColor";
    public const string ScreenLevelOperationId = "RetroSharp.Portable2D.ScreenLevel";
    public const string WorldPreparedOperationId = "RetroSharp.Portable2D.WorldPrepared";
    public const string WorldCommitOperationId = "RetroSharp.Portable2D.WorldCommit";
    public const string WorldShowOperationId = "RetroSharp.Portable2D.WorldShow";
    public const string WorldPlaceOperationId = "RetroSharp.Portable2D.WorldPlace";
    public const string WorldHoldOperationId = "RetroSharp.Portable2D.WorldHold";
    public const string WorldDisplayFramesOperationId = "RetroSharp.Portable2D.WorldDisplayFrames";
    public const string ScenePageOperationId = "RetroSharp.Portable2D.ScenePage";
    public const string SpriteEffectPaletteOperationId = "RetroSharp.Portable2D.SpriteEffectPalette";
    public const string SpriteEffectAskedOperationId = "RetroSharp.Portable2D.SpriteEffectAsked";
    public const string SpriteEffectShowLevelOperationId = "RetroSharp.Portable2D.SpriteEffectShowLevel";
    public const string SpriteEffectEntryOperationId = "RetroSharp.Portable2D.SpriteEffectEntry";
    public const string SpriteEffectBaseEntryOperationId = "RetroSharp.Portable2D.SpriteEffectBaseEntry";
    public const string SpriteEffectEntriesOperationId = "RetroSharp.Portable2D.SpriteEffectEntries";

    // The declaration IDs Portable2DResources binds.
    public const string SpriteAssetResourceId = "RetroSharp.Portable2D.SpriteAsset";
    public const string AnimationClipResourceId = "RetroSharp.Portable2D.AnimationClip";
    public const string MusicAssetResourceId = "music_asset";
    public const string SfxAssetResourceId = "sfx_asset";
    public const string FontAssetResourceId = "RetroSharp.Portable2D.FontAsset";
    public const string IconAssetResourceId = "RetroSharp.Portable2D.IconAsset";
    public const string WorldAssetResourceId = "world_load";
    public const string BackgroundPaletteResourceId = "palette_background";
    public const string SpritePaletteResourceId = "palette_sprite";
    public const string RawPaletteResourceId = "palette_set";

    // The resource that sets one tile, which names the sets the frontend makes of each cell of a fill.
    public const string TilemapSetResourceId = "tilemap_set";
    public const string TilemapFillResourceId = "tilemap_fill";
    public const string WorldColumnResourceId = "world_column";
    public const string WorldFlagsResourceId = "world_flags";
    public const string WorldMapResourceId = "world_map";
    public const string WorldRepeatVerticallyResourceId = "world_repeat_y";
    public const string WorldRepeatHorizontallyResourceId = "world_repeat_x";
    public const string WorldStripResourceId = "world_strip";
    public const string TextPrintResourceId = "RetroSharp.Portable2D.TextPrint";
    public const string HudPrintResourceId = "RetroSharp.Portable2D.HudPrint";
    public const string TextBeginResourceId = "RetroSharp.Portable2D.TextBegin";
    public const string TextCellsResourceId = "RetroSharp.Portable2D.TextCells";
    public const string TextNumberResourceId = "RetroSharp.Portable2D.TextNumber";
    public const string TextDigitResourceId = "RetroSharp.Portable2D.TextDigit";
    public const string TextIconResourceId = "RetroSharp.Portable2D.TextIcon";

    // The SDK's ActorSlots<T, N> pool type (actor-slots.rcs).
    public const string ActorSlotsType = "RetroSharp.Portable2D.ActorSlots";

    // The facts Portable2D's analyzers declare of a program (SdkPluginProgramAnalysis.DeclareFact), which its compile-time
    // assembly reads back: the HUD's rows, at the Hud.Print that names the last (once at most), each sprite draw
    // with an effect (1 when it may need palette colors, 0 for blink alone), and each reached Scene.Cover that covers a band of rows,
    // the rows it names or 0 when they are computed at run time, at its rows argument (#4047).
    public const string HudRowsFactId = "RetroSharp.Portable2D.HudRows";
    public const string SpriteEffectDrawFactId = "RetroSharp.Portable2D.SpriteEffectDraw";
    public const string CoverRowsFactId = "RetroSharp.Portable2D.CoverRows";
    public const string CoveredTextPrintFactId = "RetroSharp.Portable2D.CoveredTextPrint";
    public const string CoverHudFactId = "RetroSharp.Portable2D.CoverHud";
    public const string SpawnPoolFactId = "RetroSharp.Portable2D.SpawnPool";
    public const string SpawnPoolSceneActorFactId = "RetroSharp.Portable2D.SpawnPoolSceneActor";

    // A clip the program plays over another, both the fact's symbols, by the number of the first frame the two make.
    public const string AnimationOverFactId = "RetroSharp.Portable2D.AnimationOver";

    // A frame of a sprite, the fact's symbol, with variants its file does not show, by the number of the frame that is the
    // same but for them. They follow every other frame of the sprite, numbered in the order of the facts. Each SpriteWorn
    // after one is a variant it wears, by its place among the file's (AsepriteFile.Variants).
    public const string SpriteLookFactId = "RetroSharp.Portable2D.SpriteLook";
    public const string SpriteWornFactId = "RetroSharp.Portable2D.SpriteWorn";
}
