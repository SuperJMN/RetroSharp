namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>Bind the source timers to each scene's durations and its imported pattern numbers.</summary>
internal static class Portable2DBackgroundAnimation
{
    internal static void Add(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DScenes scenes,
        IReadOnlySet<SdkPluginSymbol> reached)
    {
        if (!sdk.Find("__rs_animation_Step").Any(reached.Contains)) return;
        var uploads = sdk.Find("portable2d_upload_tiles").Count != 0;
        var guard = new Portable2DWorldGuard(Portable2DScenes.Activates(reached), scenes.Worlds.Count);
        var body = new StringBuilder();
        var slots = 0;
        for (var index = 0; index < scenes.Worlds.Count; index++)
        {
            var scene = scenes.Worlds[index];
            var map = scenes.Map(scene);
            if (map.Animations.Count == 0) continue;
            slots = Math.Max(slots, map.Animations.Count);
            body.AppendLine(guard.Guarded(scene, Steps(analysis, scene, map, index, uploads)));
        }
        if (slots == 0) return;

        // A camera may prepare a column as soon as the next scene appears, even before its first tick.
        var restart = uploads
            ? "portable2d_hold_tiles(true);"
            : "__rs_animation.due = false; for (u8 slot = 0; slot < __rs_animation_slots; slot++) { __rs_animation.frame[slot] = 0; }";
        var covered = !uploads && sdk.Find("Scene.Cover").Any(reached.Contains) ? " || Scene.IsCovered()" : "";
        analysis.DeclareConstant("", "__rs_animation_slots", slots, scenes.Worlds[0].Span!);
        analysis.AddSource("background_animation_steps", $$"""
            void __rs_animation_Enable(bool enabled)
            {
                __rs_animation.paused = !enabled;
                {{(uploads ? "portable2d_hold_tiles(!enabled);" : "")}}
            }
            void __rs_animation_Restart()
            {
                __rs_animation.started = false;
                __rs_animation.paused = false;
                {{restart}}
            }
            void __rs_animation_Step()
            {
                if (__rs_animation.paused || !portable2d_world_display_frames(){{covered}}) { return; }
                {{body}}
            }
            """);
    }

    private static string Steps(SdkPluginProgramAnalysis analysis, SdkPluginSymbol scene, Portable2DTiledMap map, int index, bool uploads)
    {
        var tiles = $"__rs_patterns_{index}";
        if (uploads) analysis.DeclareImportedRomTable(tiles, scene);
        var columns = new Portable2DRomColumns(analysis.DeclareRomTable);
        var body = new StringBuilder();
        var start = 0;
        for (var slot = 0; slot < map.Animations.Count; slot++)
        {
            var frames = map.Animations[slot];
            var duration = columns.Word($"__rs_duration_{index}_{slot}_", [.. frames], false, "frame", declare: true);
            var request = uploads
                ? $"portable2d_upload_tiles(\"{tiles}\", (u16){start * 8} + (u16)frame * 8);"
                : "__rs_animation.due = true;";
            body.AppendLine($$"""
                if (__rs_animation.Tick({{slot}}, {{frames.Count - 1}}, {{frames[0]}}))
                {
                    u8 frame = __rs_animation.frame[{{slot}}];
                    {{duration.Statements}}
                    __rs_animation.remaining[{{slot}}] = {{duration.Expression}};
                    {{request}}
                }
                """);
            start += frames.Count;
        }
        body.AppendLine("__rs_animation.started = true;");
        return body.ToString();
    }
}
