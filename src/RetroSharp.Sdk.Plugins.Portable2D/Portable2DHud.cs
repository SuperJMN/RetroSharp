namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// The HUD (#3236): its rows are the highest row a Hud.Print names, plus one, which the analyzer declares to the host with
/// the call that names it, so the HUD's height is fixed at build, before the program's helpers run. A row is therefore a constant
/// written at the call (or a <c>const</c> generic type parameter resolved at each reached specialization), and any other is an
/// error there, in every arm. Uncalled author functions (such as handlers only a generated document calls) count, whereas
/// uncalled SDK library functions and functions reached only through arms a constant condition leaves out
/// (<see cref="SdkPluginFlow.IsReachable"/>) do not: a game that prints another HUD under <c>if (Hud.UsesSprites)</c>, there or
/// in a helper only that arm calls, has that arm's rows where it holds and the other's elsewhere (#3375). It declares too the
/// playfield's height, <c>Viewport.Height</c>, which the HUD's rows shorten (#3237), with the screen's last rows a television
/// may crop, which the HUD stands above (#3477), and which a row may read (#3370).
/// </summary>
internal static class Portable2DHud
{
    public static SdkPluginProgramAnalyzer Descriptor { get; } = new("RetroSharp.Portable2D.Hud", Analyze);

    private static void Analyze(SdkPluginProgramAnalysis analysis)
    {
        var view = analysis.View;
        var sdk = new Portable2DViewSymbols(view);
        if (sdk.Find("Hud.Print") is not [var print])
        {
            return;
        }

        var row = print.Parameters[2];
        var functions = sdk.Functions.ToList();
        var called = functions
            .SelectMany(caller => Portable2DViewSymbols.CallNodes(caller).Select(node => node.Call!.Target))
            .OfType<SdkPluginSymbol>()
            .ToHashSet();

        // Roots: Main plus every uncalled non-generic author function (such as Tiled triggers or OnSceneLoaded
        // handlers); uncalled SDK library functions are excluded so unused library helpers never force a HUD.
        var baseRoots = new List<SdkPluginRun>();
        if (view.Main is { } main)
        {
            baseRoots.Add(main);
        }

        foreach (var function in functions.Where(function =>
            function.Package is null
            && function.TypeParameters.Count == 0
            && function.Body is not null
            && !called.Contains(function)))
        {
            var run = view.Run(function, []);
            if (!baseRoots.Contains(run))
            {
                baseRoots.Add(run);
            }
        }

        var walk = new Portable2DCallWalk(sdk.Frames);
        var initialRuns = walk.Runs(baseRoots, live: false);
        var reachedFunctions = initialRuns.Select(run => run.Function).ToHashSet();

        // Uncalled generic author functions are never instantiated by the walk, so root their non-generic callees
        // (all callees for row validation; only reachable calls for HUD sizing) without overriding the liveness
        // of helpers reached only from called generic specializations.
        var uncalledGenerics = functions
            .Where(function => function.Package is null && function.TypeParameters.Count > 0 && !reachedFunctions.Contains(function))
            .OrderBy(f => f.Span?.Path ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(f => f.Span?.Start ?? int.MaxValue)
            .ToList();

        var allRoots = new List<SdkPluginRun>(baseRoots);
        var liveRoots = new List<SdkPluginRun>(baseRoots);
        foreach (var function in uncalledGenerics)
        {
            foreach (var callNode in Portable2DViewSymbols.CallNodes(function))
            {
                if (callNode.Call?.Target is { TypeParameters.Count: 0, Body: not null } callee)
                {
                    var calleeRun = view.Run(callee, []);
                    if (!allRoots.Contains(calleeRun))
                    {
                        allRoots.Add(calleeRun);
                    }

                    if (callNode.IsReachable && !liveRoots.Contains(calleeRun))
                    {
                        liveRoots.Add(calleeRun);
                    }
                }
            }
        }

        var allRuns = allRoots.Count == baseRoots.Count ? initialRuns : walk.Runs(allRoots, live: false);
        var liveRuns = walk.Runs(liveRoots, live: true);

        var (rows, tallest) = (0, (SdkPluginSourceSpan?)null);
        var reportedSpans = new HashSet<SdkPluginSourceSpan>();

        void InspectPrint(SdkPluginFlow node, bool runLive)
        {
            var call = node.Call!;
            if (call.Arguments.FirstOrDefault(argument => argument.Parameter == row) is not { } argument)
            {
                return;
            }

            if (argument.Constant is not int value || value < 0)
            {
                if (reportedSpans.Add(argument.Span))
                {
                    analysis.Report(argument.Span, argument.Constant is int negative
                        ? $"Hud.Print's row is {negative}; the HUD's rows count from 0, its top one, down."
                        : "Hud.Print's row must be a constant written at the call, such as Hud.Print(Ui, 0, 1, \"LINES\"), since the HUD's height is fixed when the game is built; "
                          + "write the row as a number or a constant, with one Hud.Print for each row a value can take.");
                }
            }
            else if (runLive && node.IsReachable && value + 1 > rows)
            {
                (rows, tallest) = (value + 1, call.Span);
            }
        }

        foreach (var run in allRuns.OrderBy(r => r.Function.Span?.Path ?? string.Empty, StringComparer.Ordinal).ThenBy(r => r.Function.Span?.Start ?? int.MaxValue))
        {
            var runLive = liveRuns.Contains(run);
            foreach (var runCall in run.Calls.Where(runCall => runCall.Node.Call?.Target == print))
            {
                InspectPrint(runCall.Node, runLive);
            }
        }

        // Uncalled generic author functions still count any constant-row Hud.Print written directly inside them
        // (rows that depend on a const type parameter only exist at reached specializations).
        foreach (var function in uncalledGenerics)
        {
            foreach (var node in Portable2DViewSymbols.CallNodes(function).Where(node => node.Call!.Target == print))
            {
                if (node.Call!.Arguments.FirstOrDefault(argument => argument.Parameter == row) is { Constant: int })
                {
                    InspectPrint(node, runLive: true);
                }
            }
        }

        if (tallest is null)
        {
            return;
        }

        analysis.DeclareFact(Portable2DPlugin.HudRowsFactId, rows, tallest);
        analysis.DeclareConstant("", "__rs_hud_rows", rows, tallest);

        // The playfield, which Viewport.Height measures, is the screen less the HUD's rows (#3237) and the rows below them a
        // television may crop (#3477), where those leave it a row; the host reports a HUD that leaves none.
        var screen = analysis.TargetConstant("Viewport", "Height");
        var taken = (rows + analysis.TargetConstant("", "__rs_cropped_rows")) * RowPixels;
        if (taken < screen)
        {
            analysis.DeclareConstant("Viewport", "Height", screen - taken, tallest);
        }
    }

    // The pixels of a HUD row, a background row.
    private const int RowPixels = 8;
}
