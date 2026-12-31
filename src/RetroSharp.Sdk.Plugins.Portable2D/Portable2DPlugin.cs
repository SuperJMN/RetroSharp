namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Globalization;
using System.Reflection;
using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>External owner for Portable2D input polling and query semantics.</summary>
public static partial class Portable2DPlugin
{
    public const string PluginId = "RetroSharp.Portable2D";
    public const string CameraAabbTilesOperationId = "RetroSharp.Portable2D.CameraAabbTiles";
    public const string CameraAabbTilesCapabilityId = CameraAabbTilesOperationId;
    public const string CameraAabbHitTopOperationId = "RetroSharp.Portable2D.CameraAabbHitTop";
    public const string CameraAabbHitTopCapabilityId = CameraAabbHitTopOperationId;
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
    public const string CameraVerticalScrollMaxCapabilityId = CameraVerticalScrollMaxOperationId;
    // Camera.Follow's own vertical limit, a word: the query's byte limit binds only a game's own call (#2270).
    public const string CameraFollowVerticalLimitOperationId = "RetroSharp.Portable2D.CameraFollowVerticalLimit";
    public const string CameraFollowVerticalLimitCapabilityId = CameraFollowVerticalLimitOperationId;
    public const string CameraInitOperationId = "RetroSharp.Portable2D.CameraInit";
    public const string CameraSetPositionOperationId = "RetroSharp.Portable2D.CameraSetPosition";
    public const string CameraApplyOperationId = "RetroSharp.Portable2D.CameraApply";
    public const string CameraXOperationId = "RetroSharp.Portable2D.CameraX";
    public const string CameraYOperationId = "RetroSharp.Portable2D.CameraY";
    public const string SpriteAssetResourceId = "RetroSharp.Portable2D.SpriteAsset";
    public const string WorldAssetResourceId = "world_load";
    public const string MusicAssetResourceId = "music_asset";
    public const string FontAssetResourceId = "RetroSharp.Portable2D.FontAsset";
    public const string TextPrintResourceId = "RetroSharp.Portable2D.TextPrint";
    public const string TextBeginResourceId = "RetroSharp.Portable2D.TextBegin";
    public const string HudPrintResourceId = "RetroSharp.Portable2D.HudPrint";
    public const string TextCellsResourceId = "RetroSharp.Portable2D.TextCells";
    public const string TextNumberResourceId = "RetroSharp.Portable2D.TextNumber";
    public const string TextDigitResourceId = "RetroSharp.Portable2D.TextDigit";
    public const string IconAssetResourceId = "RetroSharp.Portable2D.IconAsset";
    public const string TextIconResourceId = "RetroSharp.Portable2D.TextIcon";
    public const string BackgroundPaletteResourceId = "palette_background";
    public const string SpritePaletteResourceId = "palette_sprite";
    public const string MusicPlayOperationId = "RetroSharp.Portable2D.MusicPlay";
    public const string MusicPlayCapabilityId = MusicPlayOperationId;
    public const string SpriteWidthOperationId = "RetroSharp.Portable2D.SpriteWidth";
    public const string SpriteDrawOperationId = "RetroSharp.Portable2D.SpriteDraw";
    public const string SpriteDrawWorldOperationId = "RetroSharp.Portable2D.SpriteDrawWorld";
    public const string SpriteDrawTransformedOperationId = "RetroSharp.Portable2D.SpriteDrawTransformed";
    public const string AnimationClipResourceId = "RetroSharp.Portable2D.AnimationClip";
    public const string AnimationFrameOperationId = "RetroSharp.Portable2D.AnimationFrame";
    public const string AnimationFrameCapabilityId = AnimationFrameOperationId;
    public const string AnimationAdvanceOperationId = "RetroSharp.Portable2D.AnimationAdvance";
    public const string AnimationAdvanceCapabilityId = AnimationAdvanceOperationId;
    public const string AnimationPoseOperationId = "RetroSharp.Portable2D.AnimationPose";
    public const string AnimationPoseCapabilityId = AnimationPoseOperationId;

    // The SDK's ActorSlots<T, N> (actor-slots.rcs), a pool whose slots, its field T slots[N], the compiler's storage
    // report counts one by one, and ActorSpawns<N, S, R> (actor-spawns.rcs), the spawn state of a pool type Tiled fills,
    // which it shows whole, and the scenes' memory, a byte for each remembered cell and a bit for each remembered spawn,
    // which the memory's generated document, a file of the library, declares (Portable2DMemory): each by its namespace
    // and name as the library's source writes them (StorageGroups).
    public const string ActorSlotsType = "RetroSharp.Portable2D.ActorSlots";
    public const string ActorSpawnsType = "RetroSharp.Portable2D.ActorSpawns";
    public const string SceneMemoryType = "RetroSharp.Portable2D." + Portable2DMemory.StateType;

    // The facts Portable2D's analyzers declare of a program (SdkPluginProgramAnalysis.DeclareFact), which its compile-time
    // assembly reads back: the HUD's rows, at the Hud.Print that names the last (once at most), each sprite draw
    // with an effect (1 when it may need palette colors, 0 for blink alone), and each reached Scene.Cover that covers a band of rows,
    // the rows it names or 0 when they are computed at run time, at its rows argument (#4047), and each reached
    // Scene.Cover whose hud is not the constant false, at its hud argument (#4281).
    public const string HudRowsFactId = "RetroSharp.Portable2D.HudRows";
    public const string SpriteEffectDrawFactId = "RetroSharp.Portable2D.SpriteEffectDraw";
    public const string CoverRowsFactId = "RetroSharp.Portable2D.CoverRows";
    public const string CoveredTextPrintFactId = "RetroSharp.Portable2D.CoveredTextPrint";
    public const string CoverHudFactId = "RetroSharp.Portable2D.CoverHud";
    public const string SpawnPoolFactId = "RetroSharp.Portable2D.SpawnPool";
    public const string SpawnPoolSceneActorFactId = "RetroSharp.Portable2D.SpawnPoolSceneActor";

    // A clip the program plays over another, both the fact's symbols, by the number of the first frame the two make.
    public const string AnimationOverFactId = "RetroSharp.Portable2D.AnimationOver";
    public const string SpriteLookFactId = "RetroSharp.Portable2D.SpriteLook";
    public const string SpriteWornFactId = "RetroSharp.Portable2D.SpriteWorn";

    public const string SfxStopOperationId = "RetroSharp.Portable2D.SfxStop";
    public const string SfxPlayOperationId = "RetroSharp.Portable2D.SfxPlay";
    public const string SfxPlayCapabilityId = SfxPlayOperationId;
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
    public const string TilemapSetResourceId = "tilemap_set";
    public const string TilemapFillResourceId = "tilemap_fill";
    public const string RawPaletteResourceId = "palette_set";
    public const string SfxAssetResourceId = "sfx_asset";
    public const string WorldColumnResourceId = "world_column";
    public const string WorldFlagsResourceId = "world_flags";
    public const string WorldMapResourceId = "world_map";
    public const string WorldRepeatVerticallyResourceId = "world_repeat_y";
    public const string WorldRepeatHorizontallyResourceId = "world_repeat_x";
    public const string WorldStripResourceId = "world_strip";

    private static SdkPluginTargetLoweringDescriptor[] Lowerings(params Func<string, SdkPluginTargetLoweringDescriptor>[] hooks) =>
        [.. hooks.SelectMany(hook => new[] { "gb", "nes", "sms", "gg", "md" }.Select(hook))
            .Where(hook => hook.TargetId != "md" || hook.OperationId is
                CameraInitOperationId or CameraSetPositionOperationId or CameraApplyOperationId or
                WorldAabbTilesOperationId or WorldAabbHitTopOperationId or WorldTileKindScanOperationId or WorldCollectOperationId or
                WorldSetTileOperationId or WorldTileChangeOperationId or WorldRunOperationId or ChangeCountOperationId or ChangeRowOperationId or ChangeCellOperationId or ChangeFlagsOperationId or
                WorldBeginActivateOperationId or WorldAdvanceActivationOperationId or WorldIsActiveOperationId or WorldIsActivatingOperationId or
                ScenePageOperationId or WorldHoldOperationId or WorldShowOperationId or WorldPlaceOperationId or WorldDisplayFramesOperationId or
                CameraXOperationId or CameraYOperationId or CameraFollowVerticalLimitOperationId or
                CameraVerticalScrollMaxOperationId or CameraAabbTilesOperationId or CameraAabbHitTopOperationId or
                ScreenLevelOperationId or SpriteEffectPaletteOperationId or SpriteEffectAskedOperationId or SpriteEffectShowLevelOperationId or
                SpriteDrawOperationId or SpriteDrawWorldOperationId or SpriteDrawTransformedOperationId or SpriteWidthOperationId or
                AudioInitOperationId or AudioUpdateOperationId or MusicPlayOperationId or MusicStopOperationId or
                SfxPlayOperationId or SfxStopOperationId or AnimationFrameOperationId or AnimationAdvanceOperationId or AnimationPoseOperationId)];

    private static readonly Lazy<SdkPluginDescriptor> Descriptor = new(Describe);

    /// <summary>The plugin's descriptor, which nothing changes: the same one on every call.</summary>
    public static SdkPluginDescriptor Create() => Descriptor.Value;

    private static SdkPluginDescriptor Describe() => new(
        Id: PluginId,
        Version: typeof(Portable2DPlugin).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "RetroSharpProductVersion").Value!,
        RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
        SourcePackage: new SdkPluginSourcePackageDescriptor(
            ImportPath: PluginId,
            Source:
                """
                [intrinsic("RetroSharp.Portable2D.CameraVerticalScrollMax")]
                pure extern u8 portable2d_camera_vertical_scroll_max();

                [intrinsic("RetroSharp.Portable2D.CameraFollowVerticalLimit")]
                pure extern i16 portable2d_camera_follow_vertical_limit();

                // Sprite effects (Sprite.Draw, DrawWorld and DrawTransformed take an Effect last, None by default). The
                // game chooses the effect on every frame it draws and this sets the rhythm, from the frame clock that
                // Video.WaitVBlank advances in a program that reads it: a draw without an effect is the draw
                // it always was. Blink draws the sprite on 4 frames and skips it on the next 4. Flash and Glow do the same,
                // and the build warns, unless the target shows them in colors of their own (portable2d_sprite_effect_palette:
                // a sprite palette the program's draws leave unused on the Game Boy and the NES, sprite palette entries no
                // other sprite shows on the Master System and the Game Gear): there the sprite stays shown, and the draw,
                // which passes its effect on, shows it in the effect's colors. __rs_sprite_palette_effects is 0 in a
                // program that never asks for Flash or Glow, so the condition folds to the blink there, as it does where
                // a target that decides portable2d_sprite_effect_palette before lowering finds no colors. FadeOut and
                // FadeIn are screen effects: a constant one in a draw fails the build, and one a value brings at run
                // time draws as None.
                // Draw and DrawTransformed test Effect.None first: a constant true left side settles the condition at
                // compile time, so a draw without an effect compiles to the bare draw on every target.
                bool __rs_sprite_shows(Effect effect)
                {
                    return effect == Effect.None ? true : effect == Effect.FadeOut ? true : effect == Effect.FadeIn ? true
                        : __rs_sprite_palette_effects == 0 ? (__rs_clock_Read() & 4) == 0
                        : portable2d_sprite_effect_palette() && (effect == Effect.Flash || effect == Effect.Glow) ? true
                        : (__rs_clock_Read() & 4) == 0;
                }

                // Game.Run's services (game.rcs), extension points whose bodies are their defaults: the managed-game analyzer
                // implements those a program needs in a generated document (Portable2DManagedGameAnalyzer).
                [extension] bool __rs_game_IsActivating() { return false; }
                [extension] bool __rs_game_Load() { return false; }
                [extension] void __rs_game_Init() { Video.Init(); }
                [extension] void __rs_game_AudioInit() { }
                [extension] void __rs_game_AudioTick() { }
                [extension] void __rs_game_Wait() { Video.WaitVBlank(); }
                [extension] void __rs_game_Poll() { Input.Poll(); }
                [extension] void __rs_game_Apply() { }
                [extension] void __rs_game_Effect() { }
                // The loop's mark after its frame boundary and before any draw: the draws that follow are for the scene or
                // for the page that covers it, as the game last left it (Portable2DCover).
                [extension] void __rs_game_Page() { }
                // The loop calls Loading on each frame it loads a requested scene and Loaded first on each frame it draws, so
                // what the program does once an activation completes runs then, which a target may do outside
                // __rs_game_Load(), as NES does in its NMI; Pending, after it, keeps Draw out when that work requested a
                // scene (Portable2DSceneLoaded).
                [extension] void __rs_game_Loading() { }
                [extension] void __rs_game_Loaded<G>(ref G game) { }
                [extension] bool __rs_game_Pending() { return false; }
                // The frame boundary of Game.Run's loop: a program that follows a target specializes it for its game type, to step
                // the camera toward the target first (follow.rcs, Portable2DCameraFollow).
                [extension] void __rs_game_Frame<G>(ref G game) { __rs_game_Wait(); __rs_game_Apply(); }

                // Tiled spawns of an ActorSlots pool (actor-spawns.rcs). Their work is extension points whose defaults do
                // nothing: the game analyzer specializes them for each pool type the program fills from Tiled, with a branch
                // per scene and layer of its calls (Portable2DSpawns). SpawnLayer's window has the viewport's constant
                // width, and both windows the playfield's constant height, which the points write in place, so the
                // language folds them.
                [extension] void __rs_spawns_Layer<T, const N>(ref ActorSlots<T, N> pool, SceneAsset scene, string layer, i16 cameraX, i16 cameraY) where T : IActor { }
                [extension] void __rs_spawns_Window<T, const N>(ref ActorSlots<T, N> pool, SceneAsset scene, string layer, i16 windowX, i16 windowY, i16 width) where T : IActor { }
                [extension] void __rs_spawns_Defeat<T, const N>(ref ActorSlots<T, N> pool, u8 slot) where T : IActor { }

                // Runs the layer's spawns for the camera window, Viewport.Width pixels wide from cameraX and Viewport.Height
                // tall from cameraY: call it once per frame with Camera.X() and Camera.Y().
                void SpawnLayer<T, const N>(this ActorSlots<T, N> pool, SceneAsset scene, string layer, i16 cameraX, i16 cameraY) where T : IActor
                {
                    __rs_spawns_Layer(ref pool, scene, layer, cameraX, cameraY);
                }

                // The same, for a window width pixels wide from cameraX + left.
                void SpawnWindow<T, const N>(this ActorSlots<T, N> pool, SceneAsset scene, string layer, i16 cameraX, i16 cameraY, i16 left, i16 width) where T : IActor
                {
                    __rs_spawns_Window(ref pool, scene, layer, cameraX + left, cameraY, width);
                }

                // The actor in slot was defeated: its spawn never comes in again.
                void Defeat<T, const N>(this ActorSlots<T, N> pool, u8 slot) where T : IActor
                {
                    __rs_spawns_Defeat(ref pool, slot);
                }

                // What Camera.Follow keeps on screen: a box, whose centre the camera keeps in its dead zone.
                interface ICameraTarget
                {
                    // World X of the target's left edge, in pixels.
                    pure i16 X();
                    // World Y of the target's top edge, in pixels.
                    pure i16 Y();
                    // The target's width in pixels: none, a point at X(), unless the target says.
                    pure i16 Width() => 0;
                    // The target's height in pixels: none, a point at Y(), unless the target says.
                    pure i16 Height() => 0;
                }

                // The place a trigger's string property names, resolved when the game compiles: the world
                // whose map holds the named object, and the object's top-left corner in that world's pixels.
                // Declared by the plugin, which also declares SceneAsset, so a library without it names no type it lacks.
                struct TriggerTarget
                {
                    SceneAsset scene;
                    i16 x;
                    i16 y;
                }

                // A place of a sprite's art, in pixels from the corner that Sprite.Draw places (Sprite.Point).
                struct SpritePoint
                {
                    i16 x;
                    i16 y;
                }

                // A frame of a sprite: what Animation.Frame, Animation.Over, Animation.Pose and Sprite.Variant return and a
                // draw shows. A game keeps it, passes it, compares it with == and chooses between two. A number names a frame
                // of the file, counted from 0, as in frame = hurt ? 2 : Animation.Frame(Walk, tick), but a frame is no number:
                // only a cast, such as (u8)frame, gives one, and what it gives for a frame of Animation.Over or Sprite.Variant
                // is the build's own. It takes a byte, or two in a program with a sprite of more than 256 frames.
                [opaque] enum SpriteFrame { __rs_none = __rs_no_frame }

                // The frame of two animations played together, from the document that the game analyzer adds.
                [extension] SpriteFrame __rs_animation_Over(AnimationClip over, i16 overTick, AnimationClip under, i16 tick) { return 0; }

                // The frame with a variant of a part, from the document that the game analyzer adds.
                [extension] SpriteFrame __rs_sprite_Variant(SpriteAsset sprite, string name, SpriteFrame frame) { return frame; }

                // Reads the points the game asks for from the tables of the document that the game analyzer adds.
                [extension] void __rs_sprite_Point(ref SpritePoint point, SpriteAsset sprite, string name, SpriteFrame frame, bool flipX, bool flipY) { }

                [intrinsic("RetroSharp.Portable2D.SpriteWidth")]
                pure extern u8 portable2d_sprite_width(i16 spriteId);
                [intrinsic("RetroSharp.Portable2D.SpriteDraw")]
                extern void portable2d_sprite_draw(i16 spriteId, i16 x, i16 y, SpriteFrame frame, bool flipX, i16 paletteSlot, Effect effect);
                [intrinsic("RetroSharp.Portable2D.SpriteDrawWorld")]
                extern void portable2d_sprite_draw_world(i16 spriteId, i16 x, i16 y, SpriteFrame frame, bool flipX, i16 paletteSlot, Effect effect);
                [intrinsic("RetroSharp.Portable2D.SpriteDrawTransformed")]
                extern void portable2d_sprite_draw_transformed(i16 spriteId, i16 x, i16 y, SpriteFrame frame, bool flipX, bool flipY, i16 paletteSlot, Effect effect);
                // Logical sprites drawn from Aseprite or PNG art. Each target splits a frame into its hardware pieces, colors and
                // palettes. Drawing is immediate: every frame boundary shows the sprites drawn since the previous one,
                // so a sprite stays visible only while the game draws it on every frame.
                static class Sprite
                {
                    // Declares a sprite at compile time: SpriteAsset Hero = Sprite.Asset("hero.aseprite"). An Aseprite
                    // file gives its frames, whose canvas is the logical box unless a slice named box marks a smaller
                    // one, and the tags Animation.Clip names. A PNG gives one still picture. maxPaletteSlots, 2 by default,
                    // caps the palette slots the sprite may use, up to the target's limit per sprite. A target variant
                    // beside the file, such as hero.gb.png or hero.nes.aseprite, replaces it on that target.
                    static [resource("RetroSharp.Portable2D.SpriteAsset")] void Asset(string path, i16 maxPaletteSlots = 2) { }
                    // The sprite's logical width in pixels, a compile-time constant.
                    static u8 Width(i16 spriteId) { return portable2d_sprite_width(spriteId); }
                    // The place of a point the sprite's Aseprite file names, in the frame a draw shows and with its flips:
                    // SpritePoint hand = Sprite.Point(Hero, "hand", frame, facingLeft), and what is drawn at x + hand.x,
                    // y + hand.y follows the hand. A layer hand of the file's top-level group points marks it with one
                    // pixel in each frame. The name is a constant; only the points a game reads take ROM.
                    static SpritePoint Point(SpriteAsset sprite, string name, SpriteFrame frame, bool flipX = false, bool flipY = false)
                    {
                        SpritePoint point;
                        __rs_sprite_Point(ref point, sprite, name, frame, flipX, flipY);
                        return point;
                    }
                    // The frame with another variant of a part of the character, such as what it holds:
                    // if (hasLongSword) { frame = Sprite.Variant(Hero, "sword/long", frame); } A variant is a group
                    // inside a top-level group of the Aseprite file, sword/long, and the one the file shows is what the
                    // character wears without this call. Each part keeps its own, and of two calls for one part the last
                    // wins. The game keeps what is worn in its own data. The name is a constant, and the build stores the
                    // frames that look different with each variant the program names.
                    static SpriteFrame Variant(SpriteAsset sprite, string name, SpriteFrame frame)
                    {
                        return __rs_sprite_Variant(sprite, name, frame);
                    }
                    // Draws one frame of the sprite at screen position x, y for the next frame boundary. flipX mirrors it
                    // horizontally; paletteSlot selects a logical sprite palette; effect, last and None by default, is one
                    // of the sprite effects (docs/Portable2DSprites.md, "Sprite effects"). A 16-bit coordinate (i16, u16),
                    // an i8 variable, field or element, a constant from -32768 to 32767 or an (i8) cast is signed, and
                    // pieces past a screen edge are hidden rather than wrapped to the other side; a u8 coordinate is
                    // 0..255. x, y, frame and flipX may be any expression: one that is not a constant or a stored value is
                    // stored once, before the call, in a local of the type let gives it, which is u8 for a byte
                    // expression: with an i8 y, write (i8)(y - 8) to keep its sign.
                    static void Draw(i16 spriteId, i16 x, i16 y, SpriteFrame frame, bool flipX = false, i16 paletteSlot = 0, Effect effect = Effect.None)
                    {
                        if (effect == Effect.None || __rs_sprite_shows(effect)) { portable2d_sprite_draw(spriteId, x, y, frame, flipX, paletteSlot, effect); }
                    }
                    // Draws one frame at world coordinates: subtracts the camera position, and draws nothing when the
                    // sprite lies past the viewport's sides or bottom or more than 32 pixels above its top, so a game may
                    // call it for every sprite of the world. Otherwise like Draw, with the same effect parameter.
                    static void DrawWorld(i16 spriteId, i16 worldX, i16 worldY, SpriteFrame frame, bool flipX = false, i16 paletteSlot = 0, Effect effect = Effect.None)
                    {
                        i16 screenX = worldX - portable2d_camera_x();
                        i16 screenY = worldY - portable2d_camera_y();
                        if (__rs_sprite_shows(effect) && screenX < Viewport.Width && screenX + portable2d_sprite_width(spriteId) > 0 && screenY >= -32 && screenY < Viewport.Height)
                        {
                            portable2d_sprite_draw_world(spriteId, screenX, screenY, frame, flipX, paletteSlot, effect);
                        }
                    }
                    // Draws one frame like Sprite.Draw, mirrored horizontally (flipX), vertically (flipY) or both, around
                    // the sprite's logical box.
                    static void DrawTransformed(i16 spriteId, i16 x, i16 y, SpriteFrame frame, bool flipX, bool flipY, i16 paletteSlot = 0, Effect effect = Effect.None)
                    {
                        if (effect == Effect.None || __rs_sprite_shows(effect)) { portable2d_sprite_draw_transformed(spriteId, x, y, frame, flipX, flipY, paletteSlot, effect); }
                    }
                }

                """),
        // Reads the draws' effects for the constant screen and sprite effect errors and the Flash and Glow warning, and
        // the game: its Tiled triggers, written in a document, and what managed and manual games cannot do, implementing the
        // services of Game.Run's loop a program needs.
        ProgramAnalyzers: [Portable2DSpriteEffects.Descriptor, Portable2DInput.Descriptor, Portable2DHud.Descriptor, Portable2DManagedGameAnalyzer.Descriptor, Portable2DSceneQueries.Descriptor],
        StorageGroups:
        [
            new SdkPluginStorageGroupDescriptor(ActorSlotsType, "ActorSlots pool", SlotsField: "slots"),
            new SdkPluginStorageGroupDescriptor(ActorSpawnsType, "Tiled spawn state"),
            new SdkPluginStorageGroupDescriptor(SceneMemoryType, "scene memory"),
        ],
        ResourceDeclarations:
        [
            new(RawPaletteResourceId),
            new(AnimationClipResourceId, "Animation.Clip", "AnimationClip", AnimationClipForms),
            new(SpriteAssetResourceId, "Sprite.Asset", "SpriteAsset", SpriteForms, BlockLocal: true),
            new(WorldAssetResourceId, "Scene.Load", "SceneAsset", AssetPathForms, Statement: true),
            new(MusicAssetResourceId, "Music.Asset", "MusicAsset", AssetPathForms),
            new(SfxAssetResourceId, "Sfx.Asset", "SfxAsset", AssetPathForms),
            new(FontAssetResourceId, "Font.Asset", "FontAsset", FontAssetForms),
            new(BackgroundPaletteResourceId, "Palette.Background", "BackgroundPalette", PaletteForms, Statement: true),
            new(SpritePaletteResourceId, "Palette.Sprite", "SpritePalette", PaletteForms, Statement: true),
            new(TilemapSetResourceId, RuntimeOperands: [0, 1, 2]),
            new(TilemapFillResourceId),
            new(WorldColumnResourceId),
            new(WorldFlagsResourceId),
            new(WorldMapResourceId),
            new(WorldRepeatVerticallyResourceId),
            new(WorldRepeatHorizontallyResourceId, ConsumedResources: [new("scene", WorldAssetResourceId)]),
            new(WorldStripResourceId),
            new(TextPrintResourceId, ConsumedResources: [new("font", FontAssetResourceId)]),
            new(HudPrintResourceId, ConsumedResources: [new("font", FontAssetResourceId)]),
            new(TextBeginResourceId, ConsumedResources: [new("font", FontAssetResourceId)], RuntimeOperands: [1, 2]),
            new(TextCellsResourceId),
            new(TextNumberResourceId),
            new(TextDigitResourceId, RuntimeOperands: [0, 1]),
            new(IconAssetResourceId, "Icon.Asset", "IconAsset", AssetPathForms),
            new(TextIconResourceId, ConsumedResources: [new("icon", IconAssetResourceId)]),
        ],
        Operations:
        [
            new SdkPluginOperationDescriptor(SfxPlayOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,
                [new(0, SdkPluginOperandRole.AssetRef, SfxAssetResourceId)], [SfxPlayCapabilityId]),
            new SdkPluginOperationDescriptor(MusicPlayOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,
                [new(0, SdkPluginOperandRole.AssetRef, MusicAssetResourceId)], [MusicPlayCapabilityId]),
            new SdkPluginOperationDescriptor(SfxStopOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,
                [], [AudioStopCapabilityId]),
            new SdkPluginOperationDescriptor(AudioInitOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement, [], []),
            new SdkPluginOperationDescriptor(AudioUpdateOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement, [], []),
            new SdkPluginOperationDescriptor(MusicStopOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement, [], []),
            new SdkPluginOperationDescriptor(
                OperationId: CameraVerticalScrollMaxOperationId,
                ReturnKind: SdkPluginReturnKind.U8,
                RuntimeArity: 0,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [],
                RequiredCapabilities: [CameraVerticalScrollMaxCapabilityId]),
            new SdkPluginOperationDescriptor(
                OperationId: CameraFollowVerticalLimitOperationId,
                ReturnKind: SdkPluginReturnKind.I16,
                RuntimeArity: 0,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [],
                RequiredCapabilities: [CameraFollowVerticalLimitCapabilityId]),
            new SdkPluginOperationDescriptor(
                OperationId: CameraInitOperationId,
                ReturnKind: SdkPluginReturnKind.Void,
                RuntimeArity: 0,
                CallKind: SdkPluginOperationCallKind.Statement,
                CompileTimeOperands:
                [
                    new(0, SdkPluginOperandRole.FoldedConstant),
                    new(1, SdkPluginOperandRole.FoldedConstant),
                    new(2, SdkPluginOperandRole.FoldedConstant),
                ],
                RequiredCapabilities: [])
            {
                DisplayName = "Camera.Init",
            },
            new SdkPluginOperationDescriptor(
                OperationId: CameraSetPositionOperationId,
                ReturnKind: SdkPluginReturnKind.Void,
                RuntimeArity: 2,
                CallKind: SdkPluginOperationCallKind.Statement,
                CompileTimeOperands:
                [
                    new(2, SdkPluginOperandRole.FoldedConstant),
                    new(3, SdkPluginOperandRole.FoldedConstant),
                ],
                RequiredCapabilities: [])
            {
                DisplayName = "Camera.SetPosition",
            },
            new SdkPluginOperationDescriptor(
                OperationId: CameraApplyOperationId,
                ReturnKind: SdkPluginReturnKind.Void,
                RuntimeArity: 0,
                CallKind: SdkPluginOperationCallKind.Statement,
                CompileTimeOperands: [],
                RequiredCapabilities: [])
            {
                DisplayName = "Camera.Apply",
            },
            new SdkPluginOperationDescriptor(
                OperationId: CameraXOperationId,
                ReturnKind: SdkPluginReturnKind.I16,
                RuntimeArity: 0,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [],
                RequiredCapabilities: []),
            new SdkPluginOperationDescriptor(
                OperationId: CameraYOperationId,
                ReturnKind: SdkPluginReturnKind.I16,
                RuntimeArity: 0,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [],
                RequiredCapabilities: []),
            new SdkPluginOperationDescriptor(
                OperationId: CameraAabbTilesOperationId,
                ReturnKind: SdkPluginReturnKind.U8,
                RuntimeArity: 4,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [new(4, SdkPluginOperandRole.FoldedConstant)],
                RequiredCapabilities: [CameraAabbTilesCapabilityId]),
            new SdkPluginOperationDescriptor(
                OperationId: CameraAabbHitTopOperationId,
                ReturnKind: SdkPluginReturnKind.I16,
                RuntimeArity: 4,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [new(4, SdkPluginOperandRole.EnumFlags)],
                RequiredCapabilities: [CameraAabbHitTopCapabilityId]),
            new SdkPluginOperationDescriptor(WorldRunOperationId, SdkPluginReturnKind.U8, 4,
                SdkPluginOperationCallKind.Value, [], [WorldAabbTilesOperationId]),
            new SdkPluginOperationDescriptor(
                OperationId: WorldAabbTilesOperationId,
                ReturnKind: SdkPluginReturnKind.U8,
                RuntimeArity: 4,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [new(4, SdkPluginOperandRole.EnumFlags)],
                RequiredCapabilities: [WorldAabbTilesOperationId]),
            new SdkPluginOperationDescriptor(
                OperationId: WorldAabbHitTopOperationId,
                ReturnKind: SdkPluginReturnKind.I16,
                RuntimeArity: 4,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [new(4, SdkPluginOperandRole.EnumFlags)],
                RequiredCapabilities: [WorldAabbHitTopOperationId]),
            new SdkPluginOperationDescriptor(
                OperationId: WorldTileKindScanOperationId,
                ReturnKind: SdkPluginReturnKind.I16,
                RuntimeArity: 4,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [],
                RequiredCapabilities: []),
            new SdkPluginOperationDescriptor(
                OperationId: WorldTileFlagsAtOperationId,
                ReturnKind: SdkPluginReturnKind.U8,
                RuntimeArity: 2,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [],
                RequiredCapabilities: []),
            new SdkPluginOperationDescriptor(
                OperationId: WorldCollectOperationId,
                ReturnKind: SdkPluginReturnKind.U8,
                RuntimeArity: 2,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands:
                [
                    new(2, SdkPluginOperandRole.FoldedConstant),
                    new(3, SdkPluginOperandRole.FoldedConstant),
                    new(4, SdkPluginOperandRole.FoldedConstant),
                ],
                RequiredCapabilities: [])
            {
                DisplayName = "Scene.Collect",
            },
            new SdkPluginOperationDescriptor(
                OperationId: WorldSetTileOperationId,
                ReturnKind: SdkPluginReturnKind.U8,
                RuntimeArity: 3,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [],
                RequiredCapabilities: [])
            {
                DisplayName = "Scene.SetTile",
            },
            new SdkPluginOperationDescriptor(
                OperationId: WorldTileChangeOperationId,
                ReturnKind: SdkPluginReturnKind.U8,
                RuntimeArity: 2,
                CallKind: SdkPluginOperationCallKind.Value,
                CompileTimeOperands: [],
                RequiredCapabilities: []),
            new SdkPluginOperationDescriptor(ChangeCountOperationId, SdkPluginReturnKind.U8, 0, SdkPluginOperationCallKind.Value, [], []),
            new SdkPluginOperationDescriptor(ChangeCellOperationId, SdkPluginReturnKind.I16, 1, SdkPluginOperationCallKind.Value, [], []),
            new SdkPluginOperationDescriptor(ChangeFlagsOperationId, SdkPluginReturnKind.U8, 1, SdkPluginOperationCallKind.Value, [], []),
            new SdkPluginOperationDescriptor(ChangeRowOperationId, SdkPluginReturnKind.U8, 1, SdkPluginOperationCallKind.Value, [], []),
            new SdkPluginOperationDescriptor(SpriteWidthOperationId, SdkPluginReturnKind.U8, 0, SdkPluginOperationCallKind.Value,
                [new(0, SdkPluginOperandRole.AssetRef, SpriteAssetResourceId)], [],
                new SdkPluginOperationEffect(new SdkPluginRequirementEffect(SdkPluginRequirementEffectKind.CompileTimeOnly, [new("spriteId", SpriteAssetResourceId)]))),
            new SdkPluginOperationDescriptor(SpriteDrawOperationId, SdkPluginReturnKind.Void, 5, SdkPluginOperationCallKind.Statement,
                [new(0, SdkPluginOperandRole.AssetRef, SpriteAssetResourceId), new(5, SdkPluginOperandRole.ConstPaletteSlot)], [],
                new SdkPluginOperationEffect(new SdkPluginRequirementEffect(SdkPluginRequirementEffectKind.FrameLocal, [new("spriteId", SpriteAssetResourceId)]))),
            new SdkPluginOperationDescriptor(SpriteDrawWorldOperationId, SdkPluginReturnKind.Void, 5, SdkPluginOperationCallKind.Statement,
                [new(0, SdkPluginOperandRole.AssetRef, SpriteAssetResourceId), new(5, SdkPluginOperandRole.ConstPaletteSlot)], [],
                new SdkPluginOperationEffect(new SdkPluginRequirementEffect(SdkPluginRequirementEffectKind.FrameLocal, [new("spriteId", SpriteAssetResourceId)]))),
            new SdkPluginOperationDescriptor(SpriteDrawTransformedOperationId, SdkPluginReturnKind.Void, 6, SdkPluginOperationCallKind.Statement,
                [new(0, SdkPluginOperandRole.AssetRef, SpriteAssetResourceId), new(6, SdkPluginOperandRole.ConstPaletteSlot)], [],
                new SdkPluginOperationEffect(new SdkPluginRequirementEffect(SdkPluginRequirementEffectKind.FrameLocal, [new("spriteId", SpriteAssetResourceId)]))),
            new SdkPluginOperationDescriptor(AnimationFrameOperationId, SdkPluginReturnKind.Unsigned, 1, SdkPluginOperationCallKind.Value,
                [new(0, SdkPluginOperandRole.AssetRef, AnimationClipResourceId)], [AnimationFrameCapabilityId],
                new SdkPluginOperationEffect(new SdkPluginRequirementEffect(SdkPluginRequirementEffectKind.ImmutableAffinity, [new("name", AnimationClipResourceId)]))),
            new SdkPluginOperationDescriptor(AnimationAdvanceOperationId, SdkPluginReturnKind.U8, 1, SdkPluginOperationCallKind.Value,
                [new(0, SdkPluginOperandRole.AssetRef, AnimationClipResourceId)], [AnimationAdvanceCapabilityId],
                new SdkPluginOperationEffect(new SdkPluginRequirementEffect(SdkPluginRequirementEffectKind.ImmutableAffinity, [new("name", AnimationClipResourceId)]))),
            new SdkPluginOperationDescriptor(AnimationPoseOperationId, SdkPluginReturnKind.Unsigned, 1, SdkPluginOperationCallKind.Value,
                [new(0, SdkPluginOperandRole.AssetRef, AnimationClipResourceId)], [AnimationPoseCapabilityId],
                new SdkPluginOperationEffect(new SdkPluginRequirementEffect(SdkPluginRequirementEffectKind.ImmutableAffinity, [new("name", AnimationClipResourceId)]))),
            new SdkPluginOperationDescriptor(WorldBeginActivateOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,
                [new(0, SdkPluginOperandRole.AssetRef, WorldAssetResourceId)], []),
            new SdkPluginOperationDescriptor(WorldAdvanceActivationOperationId, SdkPluginReturnKind.Bool, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(WorldIsActiveOperationId, SdkPluginReturnKind.Bool, 0, SdkPluginOperationCallKind.Value,
                [new(0, SdkPluginOperandRole.AssetRef, WorldAssetResourceId)], []),
            new SdkPluginOperationDescriptor(WorldIsActivatingOperationId, SdkPluginReturnKind.Bool, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(SceneColorOperationId, SdkPluginReturnKind.U8, 1, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(ScreenLevelOperationId, SdkPluginReturnKind.Void, 1, SdkPluginOperationCallKind.Statement,
                [], []),
            new SdkPluginOperationDescriptor(WorldPreparedOperationId, SdkPluginReturnKind.Bool, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(WorldCommitOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,
                [], []),
            new SdkPluginOperationDescriptor(WorldShowOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,
                [], []),
            new SdkPluginOperationDescriptor(WorldPlaceOperationId, SdkPluginReturnKind.Bool, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(WorldHoldOperationId, SdkPluginReturnKind.Bool, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(WorldDisplayFramesOperationId, SdkPluginReturnKind.Bool, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(ScenePageOperationId, SdkPluginReturnKind.Void, 2, SdkPluginOperationCallKind.Statement,
                [], []),
            new SdkPluginOperationDescriptor(SpriteEffectPaletteOperationId, SdkPluginReturnKind.Bool, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(SpriteEffectAskedOperationId, SdkPluginReturnKind.U8, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(SpriteEffectShowLevelOperationId, SdkPluginReturnKind.Void, 1, SdkPluginOperationCallKind.Statement,
                [], []),
            new SdkPluginOperationDescriptor(SpriteEffectEntryOperationId, SdkPluginReturnKind.U8, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(SpriteEffectBaseEntryOperationId, SdkPluginReturnKind.U8, 0, SdkPluginOperationCallKind.Value,
                [], []),
            new SdkPluginOperationDescriptor(SpriteEffectEntriesOperationId, SdkPluginReturnKind.I16, 0, SdkPluginOperationCallKind.Value,
                [], []),
        ],
        Capabilities:
        [
            new(SfxPlayCapabilityId),
            new(MusicPlayCapabilityId),
            new(AudioStopCapabilityId),
            new(CameraAabbTilesCapabilityId),
            new(CameraAabbHitTopCapabilityId),
            new(WorldAabbTilesOperationId),
            new(WorldAabbHitTopOperationId),
            new(CameraVerticalScrollMaxCapabilityId),
            new(CameraFollowVerticalLimitCapabilityId),
            new(AnimationFrameCapabilityId),
            new(AnimationAdvanceCapabilityId),
            new(AnimationPoseCapabilityId),
        ],
        Validators:
        [
            new(SfxPlayOperationId, ValidateSfxPlay),
            new(MusicPlayOperationId, ValidateMusicPlay),
            new(SfxStopOperationId, ValidateSfxStop),
            new(AudioInitOperationId, ValidateNoOperands),
            new(AudioUpdateOperationId, ValidateNoOperands),
            new(MusicStopOperationId, ValidateNoOperands),
            new(CameraAabbTilesOperationId, ValidateCameraAabbTiles),
            new(CameraAabbHitTopOperationId, ValidateCameraAabbHitTop),
            new(WorldRunOperationId, ValidateWorldTileKindScan),
            new(WorldAabbTilesOperationId, ValidateWorldAabb),
            new(WorldAabbHitTopOperationId, ValidateWorldAabb),
            new(WorldTileKindScanOperationId, ValidateWorldTileKindScan),
            new(WorldTileFlagsAtOperationId, ValidateWorldTileFlagsAt),
            new(WorldCollectOperationId, ValidateWorldCollect),
            new(WorldSetTileOperationId, ValidateWorldSetTile),
            new(WorldTileChangeOperationId, ValidateWorldTileChange),
            new(ChangeCountOperationId, ValidateNoOperands),
            new(ChangeCellOperationId, ValidateChangeIndex),
            new(ChangeFlagsOperationId, ValidateChangeIndex),
            new(ChangeRowOperationId, ValidateChangeIndex),
            new(CameraVerticalScrollMaxOperationId, ValidateCameraVerticalScrollMax),
            new(CameraFollowVerticalLimitOperationId, ValidateCameraVerticalScrollMax),
            new(CameraInitOperationId, ValidateCameraInit),
            new(CameraSetPositionOperationId, ValidateCameraSetPosition),
            new(CameraApplyOperationId, ValidateNoOperands),
            new(CameraXOperationId, ValidateNoOperands),
            new(CameraYOperationId, ValidateNoOperands),
            new(SpriteWidthOperationId, ValidateSpriteWidth),
            new(SpriteDrawOperationId, ValidateSpriteDraw),
            new(SpriteDrawWorldOperationId, ValidateSpriteDraw),
            new(SpriteDrawTransformedOperationId, ValidateSpriteDraw),
            new(AnimationFrameOperationId, ValidateAnimationFrame),
            new(AnimationAdvanceOperationId, ValidateAnimationFrame),
            new(AnimationPoseOperationId, ValidateAnimationFrame),
            new(WorldBeginActivateOperationId, ValidateWorldAssetOperand),
            new(WorldAdvanceActivationOperationId, ValidateNoOperands),
            new(WorldIsActiveOperationId, ValidateWorldAssetOperand),
            new(WorldIsActivatingOperationId, ValidateNoOperands),
            new(SceneColorOperationId, ValidateByteOperand),
            new(ScreenLevelOperationId, ValidateByteOperand),
            new(WorldPreparedOperationId, ValidateNoOperands),
            new(WorldCommitOperationId, ValidateNoOperands),
            new(WorldShowOperationId, ValidateNoOperands),
            new(WorldPlaceOperationId, ValidateNoOperands),
            new(WorldHoldOperationId, ValidateNoOperands),
            new(WorldDisplayFramesOperationId, ValidateNoOperands),
            new(ScenePageOperationId, ValidateScenePage),
            new(SpriteEffectPaletteOperationId, ValidateNoOperands),
            new(SpriteEffectAskedOperationId, ValidateNoOperands),
            new(SpriteEffectShowLevelOperationId, ValidateByteOperand),
            new(SpriteEffectEntryOperationId, ValidateNoOperands),
            new(SpriteEffectBaseEntryOperationId, ValidateNoOperands),
            new(SpriteEffectEntriesOperationId, ValidateNoOperands),
        ],
        TargetLoweringHooks: Lowerings(
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SfxPlayOperationId, [SfxPlayCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, MusicPlayOperationId, [MusicPlayCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SfxStopOperationId, [AudioStopCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, AudioInitOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, AudioUpdateOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, MusicStopOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraAabbTilesOperationId, [CameraAabbTilesCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraAabbHitTopOperationId, [CameraAabbHitTopCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldRunOperationId, [WorldAabbTilesOperationId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldAabbTilesOperationId, [WorldAabbTilesOperationId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldAabbHitTopOperationId, [WorldAabbHitTopOperationId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldTileKindScanOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldTileFlagsAtOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldCollectOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldSetTileOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldTileChangeOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, ChangeCountOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, ChangeCellOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, ChangeFlagsOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, ChangeRowOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraVerticalScrollMaxOperationId, [CameraVerticalScrollMaxCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraFollowVerticalLimitOperationId, [CameraFollowVerticalLimitCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraInitOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraSetPositionOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraApplyOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraXOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, CameraYOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteWidthOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, AnimationFrameOperationId, [AnimationFrameCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, AnimationAdvanceOperationId, [AnimationAdvanceCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, AnimationPoseOperationId, [AnimationPoseCapabilityId]),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteDrawOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteDrawWorldOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteDrawTransformedOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldBeginActivateOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldAdvanceActivationOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldIsActiveOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldIsActivatingOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SceneColorOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, ScreenLevelOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldPreparedOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldCommitOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldShowOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldPlaceOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldHoldOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, WorldDisplayFramesOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, ScenePageOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteEffectPaletteOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteEffectAskedOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteEffectShowLevelOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteEffectEntryOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteEffectBaseEntryOperationId, []),
            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SpriteEffectEntriesOperationId, [])),
        Compatibility: SdkPluginCompatibilityDescriptor.Unspecified);

    private static void ValidateSfxStop(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 0 || context.CompileTimeOperands.Count != 0)
        {
            throw new SdkPluginContractException("Sfx.Stop does not accept operands.");
        }
    }

    private static void ValidateSfxPlay(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 0 || context.CompileTimeOperands is not
            [{ Slot: 0, Role: SdkPluginOperandRole.AssetRef, Identifier: not null }])
        {
            throw new SdkPluginContractException("Sfx.Play requires exactly one SfxAsset reference.");
        }
    }

    private static void ValidateMusicPlay(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 0 || context.CompileTimeOperands.Count != 1 ||
            context.CompileTimeOperands[0] is not { Slot: 0, Role: SdkPluginOperandRole.AssetRef, Identifier: not null })
        {
            throw new SdkPluginContractException("Music.Play requires exactly one MusicAsset reference.");
        }
    }

    private static void ValidateCameraAabbTiles(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 4 || context.CompileTimeOperands is not [{ Slot: 4 }])
            throw new SdkPluginContractException("Camera.AabbTiles requires four runtime operands and folded flags.");
    }

    private static void ValidateCameraAabbHitTop(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 4 || context.CompileTimeOperands is not [{ Slot: 4 }])
            throw new SdkPluginContractException("Camera.AabbHitTop requires four runtime operands and folded flags.");
    }

    private static void ValidateWorldAabb(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }, { Slot: 1 }, { Slot: 2 }, { Slot: 3 }]
            || context.CompileTimeOperands is not [{ Slot: 4, Role: SdkPluginOperandRole.EnumFlags, Constant: not null }])
            throw new SdkPluginContractException("Scene AABB queries require four ordered runtime operands and folded flags.");
    }

    private static void ValidateWorldTileKindScan(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }, { Slot: 1 }, { Slot: 2 }, { Slot: 3 }]
            || context.CompileTimeOperands.Count != 0)
            throw new SdkPluginContractException("Scene tile-kind scan requires four runtime operands.");
    }

    private static void ValidateWorldTileFlagsAt(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }, { Slot: 1 }]
            || context.CompileTimeOperands.Count != 0)
            throw new SdkPluginContractException("Scene.TileFlagsAt requires two runtime operands.");
    }

    private static void ValidateWorldCollect(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }, { Slot: 1 }]
            || context.CompileTimeOperands is not
            [
                { Slot: 2, Role: SdkPluginOperandRole.FoldedConstant },
                { Slot: 3, Role: SdkPluginOperandRole.FoldedConstant },
                { Slot: 4, Role: SdkPluginOperandRole.FoldedConstant },
            ])
        {
            throw new SdkPluginContractException("Scene.Collect requires two runtime coordinates and three compile-time constants.");
        }
    }

    private static void ValidateWorldSetTile(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }, { Slot: 1 }, { Slot: 2 }]
            || context.CompileTimeOperands.Count != 0)
        {
            throw new SdkPluginContractException("Scene.SetTile requires three runtime operands.");
        }
    }

    private static void ValidateChangeIndex(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }] || context.CompileTimeOperands.Count != 0)
            throw new SdkPluginContractException("Reading a change requires a single index.");
    }

    private static void ValidateWorldTileChange(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }, { Slot: 1 }]
            || context.CompileTimeOperands.Count != 0)
        {
            throw new SdkPluginContractException("Scene tile-change read requires two runtime operands.");
        }
    }

    private static void ValidateScenePage(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }, { Slot: 1 }]
            || context.CompileTimeOperands.Count != 0)
        {
            throw new SdkPluginContractException("The page behind Scene.Cover requires its state and its first row, two runtime operands.");
        }
    }

    private static void ValidateByteOperand(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }]
            || context.CompileTimeOperands.Count != 0)
        {
            throw new SdkPluginContractException("Expected one runtime byte operand.");
        }
    }

    private static void ValidateCameraVerticalScrollMax(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 0 || context.CompileTimeOperands.Count != 0)
            throw new SdkPluginContractException("Camera.VerticalScrollMax requires no operands.");
    }

    private static void ValidateCameraInit(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 0
            || context.CompileTimeOperands is not
            [
                { Slot: 0, Role: SdkPluginOperandRole.FoldedConstant },
                { Slot: 1, Role: SdkPluginOperandRole.FoldedConstant },
                { Slot: 2, Role: SdkPluginOperandRole.FoldedConstant },
            ])
        {
            throw new SdkPluginContractException("Camera.Init requires three compile-time constant arguments.");
        }
    }

    private static void ValidateCameraSetPosition(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands is not [{ Slot: 0 }, { Slot: 1 }]
            || context.CompileTimeOperands is not
            [
                { Slot: 2, Role: SdkPluginOperandRole.FoldedConstant },
                { Slot: 3, Role: SdkPluginOperandRole.FoldedConstant },
            ])
        {
            throw new SdkPluginContractException("Camera.SetPosition requires two runtime coordinates and two compile-time axis flags.");
        }
    }

    private static void ValidateAnimationFrame(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 1 || context.CompileTimeOperands.Count != 1)
        {
            throw new SdkPluginContractException("Animation.Frame, Animation.Advance and Animation.Pose have an invalid runtime or compile-time operand shape.");
        }
    }

    private static void ValidateWorldAssetOperand(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 0 || context.CompileTimeOperands is not
            [{ Slot: 0, Role: SdkPluginOperandRole.AssetRef, Identifier: not null }])
        {
            throw new SdkPluginContractException($"Operation '{context.Operation.OperationId}' requires exactly one SceneAsset reference.");
        }
    }

    private static void ValidateNoOperands(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 0 || context.CompileTimeOperands.Count != 0)
        {
            throw new SdkPluginContractException($"Operation '{context.Operation.OperationId}' does not accept operands.");
        }
    }

    private static readonly IReadOnlyList<SdkPluginResourceFormDescriptor> SpriteForms =
    [
        new([new("path", SdkPluginResourceOperandRole.AssetPath)]),
        new([new("path", SdkPluginResourceOperandRole.AssetPath), new("maxPaletteSlots", SdkPluginResourceOperandRole.PaletteLimit, DefaultValue: 2, Minimum: 1)]),
    ];

    private static readonly IReadOnlyList<SdkPluginResourceFormDescriptor> AnimationClipForms =
    [
        new([new("sprite", SdkPluginResourceOperandRole.Resource), new("tag", SdkPluginResourceOperandRole.Text)]),
    ];

    private static readonly IReadOnlyList<SdkPluginResourceFormDescriptor> AssetPathForms =
    [
        new([new("path", SdkPluginResourceOperandRole.AssetPath)]),
    ];

    private static readonly IReadOnlyList<SdkPluginResourceFormDescriptor> FontAssetForms =
    [
        new([new("path", SdkPluginResourceOperandRole.AssetPath), new("characters", SdkPluginResourceOperandRole.Text)]),
    ];

    private static readonly IReadOnlyList<SdkPluginResourceFormDescriptor> PaletteForms =
    [
        new(
        [
            new("slot", SdkPluginResourceOperandRole.CompileTimeConstant),
            new("c0", SdkPluginResourceOperandRole.CompileTimeConstant),
            new("c1", SdkPluginResourceOperandRole.CompileTimeConstant),
            new("c2", SdkPluginResourceOperandRole.CompileTimeConstant),
            new("c3", SdkPluginResourceOperandRole.CompileTimeConstant),
        ]),
    ];

    private static void ValidateSpriteWidth(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count != 0 || context.CompileTimeOperands.Count != 1)
        {
            throw new SdkPluginContractException("Sprite.Width requires one compile-time SpriteAsset argument.");
        }
    }

    private static void ValidateSpriteDraw(SdkPluginValidationContext context)
    {
        if (context.RuntimeOperands.Count is not 5 and not 6 || context.CompileTimeOperands.Count is not 1 and not 2)
        {
            throw new SdkPluginContractException("Sprite.Draw has an invalid runtime or compile-time operand shape.");
        }
    }
}
