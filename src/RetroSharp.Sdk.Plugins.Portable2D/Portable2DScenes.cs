namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Globalization;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// A request of a scene the flow leaves: the declaration the request names, null when its value names none, and the
/// author's call that leads to it; <see cref="None"/> before any request.
/// </summary>
internal sealed record Portable2DSceneRequest(SdkPluginSymbol? Scene, SdkPluginSourceSpan? At)
{
    public static readonly Portable2DSceneRequest None = new(null, null);
}

/// <summary>
/// The requests Start may leave (<see cref="Portable2DPendingWorld.Check"/>), and whether the program reads Scene.Width or
/// Scene.Height before Start returns, where the scene it starts in answers.
/// </summary>
internal sealed record Portable2DStartRequests(IReadOnlySet<Portable2DSceneRequest> Left, bool Read)
{
    /// <summary>Those of a program that runs its own loop, which has no Start.</summary>
    public static readonly Portable2DStartRequests NoStart = new(new HashSet<Portable2DSceneRequest>(), false);
}

/// <summary>
/// The game's scenes as the game analyzer reads them, once for the triggers, the camera and Game.Run's services: the
/// top-level <c>SceneAsset</c> resources in declaration order, the one a <c>Scene.Load</c> statement loads among them
/// (#4946), the Tiled map each loads, read once, whether the
/// program activates a scene, the scene it starts in, and the <c>scene</c> document that gives Scene.Width and
/// Scene.Height the active scene's size.
/// </summary>
internal sealed class Portable2DScenes
{
    // The type of a scene, as of every resource: the language's, which no declaration of the program names.
    private static readonly SdkPluginTypeReference SceneAsset = new("SceneAsset", null, []);

    // A world coordinate is an i16.
    private const int MaxPixels = short.MaxValue;

    private readonly SdkPluginProgramAnalysis analysis;
    private readonly Dictionary<SdkPluginSymbol, Portable2DTiledMap> maps = [];
    private bool? fits;
    private bool sized;
    private SdkPluginSymbol? starting;

    public Portable2DScenes(SdkPluginProgramAnalysis analysis)
    {
        this.analysis = analysis;
        Globals = analysis.View.Declarations.Where(declaration => declaration.Kind == SdkPluginSymbolKind.Global).ToArray();
        Worlds = Globals.Where(IsScene).ToArray();
    }

    /// <summary>The program's top-level resources.</summary>
    public IReadOnlyList<SdkPluginSymbol> Globals { get; }

    /// <summary>
    /// The top-level <c>SceneAsset</c> resources, in declaration order, or the one a <c>Scene.Load("level.tmj");</c>
    /// statement loads, which the view gives as the declaration the compiler writes for it and no source can name, where
    /// the program declares none.
    /// </summary>
    public IReadOnlyList<SdkPluginSymbol> Worlds { get; }

    private static bool IsScene(SdkPluginSymbol global) => global.Type is { } type && Portable2DTypes.Same(type, SceneAsset);

    /// <summary>The Tiled map a scene loads, read the first time it is asked.</summary>
    public Portable2DTiledMap Map(SdkPluginSymbol scene)
    {
        if (!maps.TryGetValue(scene, out var map))
            maps[scene] = map = Portable2DTiledMap.Read(analysis, scene);
        return map;
    }

    /// <summary>A scene's width and height in pixels, from the map it loads, whose size is in 8-pixel tiles.</summary>
    public (int Width, int Height) Pixels(SdkPluginSymbol scene)
    {
        var map = Map(scene);
        return (map.Width * 8, map.Height * 8);
    }

    /// <summary>
    /// The scene the program starts in, whose size Scene.Width and Scene.Height answer before the first activation
    /// completes and whose bounds the camera's follow starts with, decided by the first call from the requests Start may
    /// leave (<see cref="Portable2DPendingWorld.Check"/>; none for a program that runs its own loop). A path that leaves
    /// none adds no scene, as no scene is active before a commit; a request whose scene is known only at run time may be
    /// any. When the scenes it may be have one size, the first declared of them, else the first declared scene; and when
    /// they differ in size and the program reads Scene.Width or Scene.Height before Start returns, a warning at each
    /// request, as that read may be wrong. Nothing reads the follow's starting bounds before the first commit resets them.
    /// </summary>
    public SdkPluginSymbol Starting(Portable2DStartRequests start)
    {
        if (starting is { } known) return known;
        var requests = start.Left.Where(request => request != Portable2DSceneRequest.None).ToArray();
        var possible = requests.SelectMany(request => request.Scene is { } scene && Worlds.Contains(scene) ? [scene] : Worlds).ToHashSet();
        if (possible.Select(Pixels).Distinct().Count() <= 1 || !start.Read)
            return starting = Worlds.FirstOrDefault(possible.Contains) ?? Worlds[0];

        var names = string.Join(" or ", requests.Select(request => request.Scene is { } scene && Worlds.Contains(scene) ? scene.Name : "a scene known only at run time").Distinct());
        foreach (var at in requests.Select(request => request.At!).Distinct())
            analysis.Warn(at, $"Portable2D scene: the scene the game starts in is not known at build time: Start may leave {names} requested, so " +
                $"Scene.Width and Scene.Height read before the first activation commits answer {Worlds[0].Name}'s size; " +
                "request one declared scene on every path of Start.");
        return starting = Worlds[0];
    }

    /// <summary>
    /// Whether every declared scene fits i16 world coordinates, reporting each that does not at its declaration the
    /// first time it is asked.
    /// </summary>
    public bool Fit(Portable2DReporter reporter)
    {
        if (fits is { } known) return known;
        var oversized = Worlds.Where(scene => Pixels(scene) is var size && (size.Width > MaxPixels || size.Height > MaxPixels)).ToArray();
        foreach (var scene in oversized)
            reporter.Report(scene.Span!, "Tiled dimensions must fit positive i16 world coordinates.");
        fits = oversized.Length == 0;
        return fits.Value;
    }

    /// <summary>
    /// A conditional expression choosing each scene's literal value by <c>Scene.IsActive</c>, defaulting to
    /// <paramref name="starting"/>'s value, or that single literal when every scene shares it.
    /// </summary>
    public string ByActiveScene(Portable2DViewSymbols sdk, SdkPluginSymbol starting, Func<SdkPluginSymbol, string> value)
    {
        var fallback = value(starting);
        var differing = Worlds.Where(scene => value(scene) != fallback).ToArray();
        if (differing.Length == 0) return fallback;
        var isActive = sdk.Find("Scene.IsActive").Single().GlobalName;
        return differing.Reverse()
            .Aggregate(fallback, (rest, scene) => $"{isActive}({scene.GlobalName}) ? {value(scene)} : {rest}");
    }

    /// <summary>
    /// Adds, once, the <c>scene</c> document that implements Scene.Width and Scene.Height: per axis, the size of the
    /// scene the program starts in (<paramref name="starting"/>) unless a Scene.IsActive choice over the scenes of
    /// another size, in declaration order, answers first; one literal when every scene has that size. Every scene must
    /// fit (<see cref="Fit"/>).
    /// </summary>
    public void AddSize(Portable2DViewSymbols sdk, SdkPluginSymbol starting)
    {
        if (sized) return;
        sized = true;
        string Size(Func<(int Width, int Height), int> axis) =>
            ByActiveScene(sdk, starting, scene => axis(Pixels(scene)).ToString(CultureInfo.InvariantCulture));
        analysis.AddSource("scene",
            $"pure i16 __rs_scene_Width() {{ return {Size(size => size.Width)}; }}\n" +
            $"pure i16 __rs_scene_Height() {{ return {Size(size => size.Height)}; }}\n");
    }

    /// <summary>
    /// The declared <c>SceneAsset</c> resources marked with a live <c>Scene.RepeatHorizontally(scene)</c> call,
    /// refusing any non-constant argument whose scene is not known at build time before selector lowering can expand
    /// it into a runtime branch (#4016).
    /// </summary>
    public IReadOnlySet<SdkPluginSymbol> RepeatedHorizontally(
        Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main, Portable2DReporter reporter)
    {
        var repeatX = sdk.Find("Scene.RepeatHorizontally").ToHashSet();
        var liveEdges = walk.Edges(main, live: true);
        var repeating = new HashSet<SdkPluginSymbol>();
        if (Worlds.Count == 1 && liveEdges.Any(edge => repeatX.Contains(edge.Callee.Function)))
            repeating.Add(Worlds[0]);
        foreach (var edge in liveEdges.Where(edge => repeatX.Contains(edge.Callee.Function) && edge.Call.Arguments.Count == 1))
        {
            var argument = Portable2DCalls.Argument(edge.Call, 0);
            foreach (var resolved in walk.ResolveArguments(argument, edge.Caller, liveEdges))
            {
                if (resolved.Symbol is { } world && Worlds.Contains(world))
                    repeating.Add(world);
                else if (resolved.Symbol is null && resolved.Constant is null && Worlds.Count != 0)
                    reporter.Report(resolved.Span,
                        $"Scene.RepeatHorizontally needs the scene known at build time; {Named(Worlds[0])}.");
            }
        }

        return repeating;

        // A declared scene has a name the author writes; the scene a statement loads has none, and is the one a call
        // that names no scene marks.
        static string Named(SdkPluginSymbol scene) => scene.Value is null
            ? "leave the argument out to mark the scene the program loads (Scene.RepeatHorizontally())"
            : $"pass a declared SceneAsset (such as Scene.RepeatHorizontally({scene.Name}))";
    }

    /// <summary>
    /// Whether the program activates a scene: the functions the walk from Main reaches, every arm included, hold the
    /// extern both Scene.Activate and Scene.BeginActivate call.
    /// </summary>
    public static bool Activates(IReadOnlySet<SdkPluginSymbol> reached) =>
        reached.Any(function => function.IntrinsicId == Portable2DPlugin.WorldBeginActivateOperationId);
}
