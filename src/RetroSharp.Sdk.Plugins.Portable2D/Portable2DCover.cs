namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// Scene.Cover (#3705), for a program that reaches it: the document that keeps whether the scene is covered and tells
/// the target which page its background shows and takes the run-time prints on, through Portable2D's operation
/// ScenePage. Any other program keeps the defaults of the library's source, whose scene is never covered, and pays
/// nothing. A cover that names its rows (#3704) gives the page's first screen row with the state, so the page shows
/// from that row down, a dialogue box above the HUD. In a program with a HUD, a cover that may take the HUD's rows too
/// (#4281), one whose hud is not the constant false, gives the page's state bit 2 with it, and the document keeps that bit for as long as the
/// page shows; a program with no such cover builds the document it built before.
/// <para>
/// A program that runs its own loop draws after it updates, so its next frame wait shows what it asked for: a cover
/// sets both bits of the page's state and an uncover clears both. Game.Run draws each frame before it updates the
/// game, so the sprites its next frame wait publishes were drawn for what the game had left before the update: a cover
/// sends the prints to the page at once, and the page shows from where the loop next marks its draws
/// (<c>__rs_game_Page</c>), a frame wait later, with the sprites drawn for it; an uncover likewise.
/// </para>
/// </summary>
internal static class Portable2DCover
{
    private const string State = "__rs_Cover";

    // The bits of ScenePage's state: the run-time prints land on the spare page, and the display shows it.
    private const int Writes = 1;
    private const int Shows = 2;

    // The bit of ScenePage's state that says the page covers the HUD's rows too (#4281).
    private const int Hud = 4;

    internal const string NoFrameWaitError =
        "Portable2D scene: a frame wait shows the page that covers the scene, and this program never waits for a frame. "
        + "Run the game with Game.Run, or wait for a frame in its loop.";

    /// <summary>
    /// Adds the cover's document for a program that reaches Scene.Cover; false when it reported that the program
    /// cannot cover: with a loop of its own that never waits for a frame.
    /// </summary>
    public static bool Analyze(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main,
        IReadOnlySet<SdkPluginSymbol> reached, bool managed)
    {
        if (walk.Route(main, sdk.Find("Scene.Cover").Contains) is not { } cover) return true;
        if (!managed && !reached.Any(function => function.IntrinsicId == "vblank_wait"))
        {
            analysis.Report(cover.Located.Span, NoFrameWaitError);
            return false;
        }

        // A band (#3704): a reached cover that names its rows. Only then does the document turn the rows into the page's
        // first screen row, and, under Game.Run, keep that row for the frame wait that shows or hides the page. Rows
        // from 1 to one less than the playfield's give a row of the playfield; no rows, all of them or more give row
        // 0, the whole playfield, so no row a target gets lies outside the screen.
        var bands = walk.Calls(main, sdk.Find("Scene.Cover").Contains)
            .Select(call => Portable2DCalls.Argument(call, call.Target!.Parameters[0]))
            .OfType<SdkPluginArgument>()
            .Where(rows => rows.Constant is not 0)
            .ToArray();
        var band = bands.Length > 0;

        // The rows of each band, which the target's budget of the vertical blank that writes a column of it counts
        // (#4047): each a cover may name, a constant or each branch of a conditional of them but 0, the whole page, and
        // 0 for rows computed at run time. The target leaves out those of the playfield's rows or more, the whole page too.
        foreach (var rows in bands)
        {
            int[] each = rows.Values is { Count: > 0 } values && values.All(value => value is int) ? [.. values.Cast<int>().Where(value => value != 0).Distinct()] : [0];
            foreach (var value in each)
            {
                analysis.DeclareFact(Portable2DPlugin.CoverRowsFactId, value, rows.Span);
            }
        }

        // The Text.Print calls that only ever run while the scene is covered (#4059), which need no copy to survive
        // Scene.Uncover: targets that keep a copy of the scene's prints warn only when a print outside the HUD may run
        // uncovered. The fact's value is 1 for one whose every run is under a cover that takes the HUD's rows (#4284),
        // which at a HUD row writes the page, never the HUD.
        if (sdk.Find("Text.Print").Any(reached.Contains))
        {
            foreach (var (print, hud) in new CoverPrintWalk(sdk, walk).CoveredPrints(main))
            {
                analysis.DeclareFact(Portable2DPlugin.CoveredTextPrintFactId, hud ? 1 : 0, print);
            }
        }

        // The covers that may take the HUD's rows (#4281): each whose hud is not the constant false, at that argument,
        // where a target that cannot cover its HUD refuses a program with a HUD.
        var huds = walk.Calls(main, sdk.Find("Scene.Cover").Contains)
            .Select(call => Portable2DCalls.Argument(call, call.Target!.Parameters[1]))
            .OfType<SdkPluginArgument>()
            .Where(hud => hud.Constant is not (false or 0))
            .ToArray();
        foreach (var hud in huds)
        {
            analysis.DeclareFact(Portable2DPlugin.CoverHudFactId, 1, hud.Span);
        }

        var keeps = band && managed;
        var row = band ? keeps ? $"{State}.row" : "row" : "0";
        var place = band
            ? $"{(keeps ? $"{State}.row = " : "u8 row = ")}(u8)(rows - 1) < (u8)(Viewport.Height / 8 - 1) ? (u8)(Viewport.Height / 8 - rows) : (u8)0; "
            : "";

        // While a scene activation is pending the scene is being replaced, and a cover does nothing.
        var idle = Portable2DScenes.Activates(reached) ? "if (!portable2d_world_is_activating()) " : "";
        // The page's state bit that says it covers the HUD's rows, as the last cover asked: kept, under Game.Run, for the
        // frame wait that shows the page and for an uncover that leaves it shown until then.
        var coversHud = huds.Length > 0;
        // In a program without a HUD, whose rows (Hud.Rows) are 0, hud changes nothing: the bit stays clear.
        var keepHud = coversHud ? $"{State}.hud = hud && __rs_hud_rows != 0 ? (u8){Hud} : (u8)0; " : "";
        string Page(string state) => coversHud ? $"(u8)(({state}) | {State}.hud)" : state;
        var document = $"static class {State} {{ static bool on;{(managed ? " static bool shown;" : "")}{(keeps ? " static u8 row;" : "")}{(coversHud ? " static u8 hud;" : "")} }}\n"
            + $"bool __rs_scene_Covered() {{ return {State}.on; }}\n"
            // A covered scene refuses a collection and a tile change, as a pending activation does (#1694).
            + $"u8 __rs_scene_Take(i16 x, i16 y, i16 width, i16 height, i16 kind) {{ if ({State}.on) {{ return 0; }} return portable2d_world_collect(x, y, width, height, kind); }}\n"
            + $"u8 __rs_scene_Set(i16 x, i16 y, i16 tile) {{ if ({State}.on) {{ return 0; }} return portable2d_world_set_tile(x, y, tile); }}\n";
        document += managed
            ? $"void __rs_scene_Cover(u8 rows, bool hud) {{ {idle}{{ {State}.on = true; {keepHud}{place}portable2d_scene_page({Page($"{State}.shown ? {Writes | Shows} : {Writes}")}, {row}); }} }}\n"
              + $"void __rs_scene_Uncover() {{ if ({State}.on) {{ {State}.on = false; portable2d_scene_page({Page($"{State}.shown ? {Shows} : 0")}, {(keeps ? row : "0")}); }} }}\n"
              + $"void __rs_game_Page() {{ if ({State}.on != {State}.shown) {{ {State}.shown = {State}.on; portable2d_scene_page({State}.on ? {Page($"{Writes | Shows}")} : 0, {(keeps ? row : "0")}); }} }}\n"
            : $"void __rs_scene_Cover(u8 rows, bool hud) {{ {idle}{{ {State}.on = true; {keepHud}{place}portable2d_scene_page({Page($"{Writes | Shows}")}, {row}); }} }}\n"
              + $"void __rs_scene_Uncover() {{ if ({State}.on) {{ {State}.on = false; portable2d_scene_page(0, 0); }} }}\n";
        analysis.AddSource("cover", document);
        return true;
    }

    // Forward flow analysis over Main's live control flow: tracks whether the scene is covered, whether that cover takes
    // the HUD's rows (a Scene.Cover whose hud is the constant true, #4284), and whether a scene activation is pending
    // (while pending, Scene.Cover does nothing), and finds every Text.Print call whose every reachable execution sees
    // Covered == true, and of those each whose every one sees Hud == true too.
    private sealed class CoverPrintWalk : Portable2DFlowWalk<CoverPrintWalk.State>
    {
        private readonly Portable2DCallWalk walk;
        private readonly Portable2DActivationState activation;
        private readonly HashSet<SdkPluginSymbol> covers;
        private readonly HashSet<SdkPluginSymbol> sceneCovers;
        private readonly HashSet<SdkPluginSymbol> uncovers;
        private readonly HashSet<SdkPluginSymbol> coveredGuards;
        private readonly HashSet<SdkPluginSymbol> textPrints;
        private readonly HashSet<SdkPluginSymbol> hudPrints;
        private readonly HashSet<SdkPluginSourceSpan> uncovered = [];
        private readonly HashSet<SdkPluginSourceSpan> leavesHud = [];
        private readonly HashSet<SdkPluginSourceSpan> authoredPrints = [];
        private readonly HashSet<(SdkPluginRun, bool, bool, bool)> stack = [];

        // The call in an author function into a library one that the walk is inside, if any: the build places each
        // print a library function makes at that call (#4284), so the call is covered when every print under it is.
        private SdkPluginSourceSpan? authored;

        // Whether the cover the call being stepped makes takes the HUD's rows: its hud argument is the constant true.
        private bool coverHud;

        internal readonly record struct State(bool Covered, bool Pending, bool Hud = false, Portable2DFlowExit Exit = Portable2DFlowExit.None);

        public CoverPrintWalk(Portable2DViewSymbols sdk, Portable2DCallWalk walk)
        {
            this.walk = walk;
            activation = new Portable2DActivationState(sdk);
            covers = [.. sdk.Find("Scene.Cover"), .. sdk.Find("__rs_scene_Cover")];
            sceneCovers = [.. sdk.Find("Scene.Cover")];
            uncovers = [.. sdk.Find("Scene.Uncover"), .. sdk.Find("__rs_scene_Uncover")];
            coveredGuards = [.. sdk.Find("Scene.IsCovered"), .. sdk.Find("__rs_scene_Covered")];
            textPrints = [.. sdk.Find("Text.Print")];
            hudPrints = [.. sdk.Find("Hud.Print")];
        }

        // A live print the flow walk never reaches counts as covered because its live state set is empty there (it
        // cannot run uncovered); this relies on the flow walk and CallSites following the same call and dispatch edges.
        public IReadOnlyList<(SdkPluginSourceSpan Print, bool Hud)> CoveredPrints(SdkPluginRun main)
        {
            Call(main, new State(Covered: false, Pending: false));
            return [.. walk.CallSites(main, textPrints.Contains, live: true)
                .Select(site => site.Node.Call!.Span)
                .Union(authoredPrints)
                .Where(span => !uncovered.Contains(span))
                .Select(span => (span, !leavesHud.Contains(span)))];
        }

        protected override Portable2DFlowExit ExitOf(State state) => state.Exit;

        protected override State WithExit(State state, Portable2DFlowExit exit) => state with { Exit = exit };

        protected override bool FoldConstants => true;

        protected override HashSet<State> StepCall(SdkPluginFlow flow, HashSet<State> live, SdkPluginRun entry)
        {
            var under = flow.Call!;
            var called = entry.Of(flow).Runs;
            var output = Sequence(flow.Children, live, entry);
            var outer = authored;
            if (entry.Function.Package is null && under.Target is { Package: not null })
                authored = under.Span;
            if ((under.Target is { } target && textPrints.Contains(target)) || called.Any(callee => textPrints.Contains(callee.Function)))
            {
                foreach (var span in authored is { } call ? [under.Span, call] : new[] { under.Span })
                {
                    if (output.Any(state => !state.Covered)) uncovered.Add(span);
                    if (output.Any(state => !state.Hud)) leavesHud.Add(span);
                }

                if (authored is { } at) authoredPrints.Add(at);
            }

            // A Hud.Print writes the HUD whatever covers it: the library call it is placed at, with any Text.Print, may too.
            if (authored is { } placed && under.Target is { } hudPrint && hudPrints.Contains(hudPrint))
                leavesHud.Add(placed);

            coverHud = under.Target is { } cover && sceneCovers.Contains(cover)
                && Portable2DCalls.Argument(under, cover.Parameters[1]) is { Constant: true or 1 };
            if (called.Count != 0)
                output = output.SelectMany(state => called.SelectMany(callee => Call(callee, state))).ToHashSet();

            // Dispatched handlers (OnSceneLoaded, Tiled triggers, Tiled spawns) run only when no activation is pending.
            if (walk.Dispatched(under) is { Count: > 0 } handlers && output.Where(state => !state.Pending).ToArray() is { Length: > 0 } ready)
                output.UnionWith(handlers.SelectMany(handler => ready.SelectMany(state => Call(handler.Entry, state))).ToArray());

            authored = outer;
            return output;
        }

        protected override (HashSet<State> Yes, HashSet<State> No)? Guard(SdkPluginFlow flow, HashSet<State> input, SdkPluginRun entry)
        {
            if (flow.Call!.Target is not { } target) return null;
            if (coveredGuards.Contains(target))
                return (input.Where(state => state.Covered).ToHashSet(), input.Where(state => !state.Covered).ToHashSet());
            return activation.Guard(target, input, state => state.Pending, (state, pending) => state with { Pending = pending });
        }

        private HashSet<State> Call(SdkPluginRun entry, State state)
        {
            var function = entry.Function;
            if (covers.Contains(function)) return [state.Pending ? state : state with { Covered = true, Hud = coverHud }];
            if (uncovers.Contains(function)) return [state with { Covered = false, Hud = false }];
            if (Portable2DActivationState.IsBegin(function)) return [state with { Pending = true }];
            if (activation.IsAdvance(function)) return [state, state with { Pending = false }];
            if (walk.IsService(function)) return [state];
            if (entry.Body is null || function.IntrinsicId is not null) return [state];
            // The language rejects recursion (RS1128): this keeps the walk finite on a program it rejects.
            if (!stack.Add((entry, state.Covered, state.Pending, state.Hud))) return [state, state with { Covered = false, Hud = false }];
            var result = Run(entry.Body, [state], entry);
            stack.Remove((entry, state.Covered, state.Pending, state.Hud));
            return result.Select(each => each with { Exit = Portable2DFlowExit.None }).ToHashSet();
        }
    }
}
