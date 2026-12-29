namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The program's camera, described once per build from its SDK operations and its scenes' sizes, which every decision of
/// the build reads (#3620): any camera use, column streaming for horizontal positioning, row streaming for vertical
/// positioning, diagonal streaming when one placement moves both axes, and the axes on which the camera starts off 0. An
/// axis moves when a call sets it to a value other than the constant 0, or sets it at all where the camera does not start
/// at 0 on it (#3609): how a value is written decides only whether the camera can stay still on an axis, never where a
/// call puts it. A call that keeps the camera within the scene on an axis, as the follow does, moves it there only over a
/// scene larger than the playfield on that axis (#3654), so the answer is per scene (<see cref="MovesOver"/>). Where the
/// camera starts off 0 and does not move, the image holds the start (#3631); where the camera and the image start over
/// each scene, and whether that start is one for every scene, are its answers too (<see cref="StartOver"/>,
/// <see cref="StartVariesOn"/>, #3683).
/// </summary>
public sealed record SdkCameraStreamingFeatures
{
    private SdkCameraStreamingFeatures(
        bool usesCamera,
        bool streamsDiagonally,
        SourceSpan scrollsAt,
        ScrollAxes startsOffOrigin,
        ScrollAxes movingAxes,
        ScrollAxes overEveryScene,
        ScrollAxes overLargerScenes,
        Size2D playfield,
        int startCells,
        IEnumerable<SdkSceneShape> scenes,
        bool unnamedRepeatsHorizontally)
    {
        var shapes = scenes.ToArray();
        horizontalRepeat = HorizontalRepeatSet.From(shapes, unnamedRepeatsHorizontally);
        UsesCamera = usesCamera;
        StreamsDiagonally = streamsDiagonally;
        ScrollsAt = scrollsAt;
        StartsOffOrigin = startsOffOrigin;
        MovingAxes = movingAxes;
        this.overEveryScene = overEveryScene;
        this.overLargerScenes = overLargerScenes;
        // Only the axes a call keeps within the scene and a start off 0 read the playfield, and only such a start the
        // cells it is a multiple of: without them, two descriptions that answer the same facts are equal whatever those
        // are, as a program with no camera call equals None.
        this.playfield = overLargerScenes == ScrollAxes.None && startsOffOrigin == ScrollAxes.None ? default : playfield;
        this.startCells = startsOffOrigin == ScrollAxes.None ? 1 : startCells;
        var starts = shapes.Select(scene => StartOver(scene.Cells, scene.StreamRow)).ToArray();
        StartVariesOn = (starts.Select(start => start.Column).Distinct().Count() > 1 ? ScrollAxes.Horizontal : ScrollAxes.None)
                        | (starts.Select(start => start.Row).Distinct().Count() > 1 ? ScrollAxes.Vertical : ScrollAxes.None);
    }

    /// <summary>A program without camera operations, whose camera starts at 0.</summary>
    public static SdkCameraStreamingFeatures None { get; } = new(false, false, default, ScrollAxes.None, ScrollAxes.None, ScrollAxes.None, ScrollAxes.None, default, 1, [], false);

    // The axes some call moves the camera on over every scene, and those a call that keeps it within the scene moves it on
    // over a scene larger than the playfield, of the playfield's cells.
    private readonly ScrollAxes overEveryScene;
    private readonly ScrollAxes overLargerScenes;
    private readonly Size2D playfield;

    // The cells a centred start is a multiple of (Target2DCapabilities.CentredStartCells), which a start off 0 reads.
    private readonly int startCells;

    // Value-equatable per-scene horizontal repeat facts (Scene.RepeatHorizontally, #4016).
    private readonly HorizontalRepeatSet horizontalRepeat;

    public bool UsesCamera { get; }

    /// <summary>
    /// Whether the unnamed scene (<paramref name="sceneSymbol"/> is null) or the declared <c>SceneAsset</c> named by
    /// <paramref name="sceneSymbol"/> repeats every width columns (<c>Scene.RepeatHorizontally</c>,
    /// <see cref="SdkHorizontalRepeat"/>, #4016), so past its last column the camera shows its first ones again and the
    /// camera's boxes read them. Otherwise that scene shows once: the blank tile left of its first column and past its
    /// last, where the camera's boxes find nothing.
    /// </summary>
    public bool RepeatsHorizontally(string? sceneSymbol = null) => horizontalRepeat.Repeats(sceneSymbol);

    /// <summary>Whether at least one scene of the program repeats horizontally.</summary>
    public bool RepeatsAnySceneHorizontally => horizontalRepeat.RepeatsAny;

    /// <summary>Whether at least one scene of the program shows once horizontally (does not declare horizontal repeat).</summary>
    public bool ShowsAnySceneOnceHorizontally => horizontalRepeat.ShowsAnyOnce;

    /// <summary>Whether the program activates both a scene that repeats horizontally and one that shows once.</summary>
    public bool MixesHorizontalRepeat => RepeatsAnySceneHorizontally && ShowsAnySceneOnceHorizontally;

    public bool StreamsColumns => MovingAxes.HasFlag(ScrollAxes.Horizontal);

    public bool StreamsRows => MovingAxes.HasFlag(ScrollAxes.Vertical);

    /// <summary>One camera placement moves both axes, so a column and a row can be due together.</summary>
    public bool StreamsDiagonally { get; }

    /// <summary>Whether the camera scrolls the map: it streams columns or rows.</summary>
    public bool Scrolls => StreamsColumns || StreamsRows;

    /// <summary>The program's first camera placement that scrolls the map; <c>default</c> where none does.</summary>
    public SourceSpan ScrollsAt { get; }

    /// <summary>The first placement that moves the camera vertically, even if a horizontal scroll comes first.</summary>
    public SourceSpan StreamsRowsAt { get; private init; }

    /// <summary>
    /// The axes on which the camera starts off 0 whatever the calls: left of a scene narrower than the screen, above one
    /// shorter than the playfield (<see cref="SdkSceneShape.StartRow"/>), which show centred.
    /// </summary>
    public ScrollAxes StartsOffOrigin { get; }

    /// <summary>
    /// Where the camera and the image start over a scene of <paramref name="scene"/> cells whose band starts at
    /// background row <paramref name="streamRow"/> (#3683): on the axes the camera starts off 0 on, left of a scene
    /// narrower than the screen (<see cref="SdkCameraStreamPlan.StartColumn"/>, #3524) and above one shorter than the
    /// playfield (<see cref="SdkSceneShape.StartRow"/>, #3635); else 0. Vertical repeat is the program's, not one
    /// scene's (<see cref="SdkStaticSetupPlan.SceneShapes"/>): the camera starts off 0 vertically only where the
    /// program's scenes do not repeat, so the scene asked about does not either.
    /// </summary>
    public SdkCameraStart StartOver(Size2D scene, int streamRow = 0) => new(
        StartsOffOrigin.HasFlag(ScrollAxes.Horizontal) ? SdkCameraStreamPlan.StartColumn(scene.Width, playfield.Width, startCells) : 0,
        StartsOffOrigin.HasFlag(ScrollAxes.Vertical) ? new SdkSceneShape(scene, streamRow).StartRow(playfield.Height, startCells) : 0,
        ImageHoldsStartOn);

    /// <summary>
    /// The axes on which the program's scenes give the camera different starts (<see cref="StartOver"/>): on the others
    /// the start is one constant, any scene's.
    /// </summary>
    public ScrollAxes StartVariesOn { get; }

    /// <summary>
    /// The axes the camera moves on over some scene of the program: a call stores its position on those of them it sets.
    /// </summary>
    public ScrollAxes MovingAxes { get; }

    /// <summary>
    /// The axes on which the image, not the scroll, shows the camera's start (#3631): those it starts off 0 on and no call
    /// moves it on. There tilemap cell <c>c</c> shows the scene's cell <c>start + c</c> and the scroll stays at the
    /// screen's origin, so the cells a program writes at screen positions stay there; on an axis the camera moves on,
    /// the scroll shows the start, as it shows every later position.
    /// </summary>
    public ScrollAxes ImageHoldsStartOn => StartsOffOrigin & ~MovingAxes;

    /// <summary>
    /// The axes the camera moves on over a scene of <paramref name="scene"/> cells (#3654): those a call moves it on over
    /// every scene, and those a call that keeps it within the scene moves it on where the scene is larger than the
    /// playfield, the only scenes whose camera range holds more than one position there.
    /// </summary>
    public ScrollAxes MovesOver(Size2D scene) => overEveryScene | (overLargerScenes & Larger(scene, playfield));

    /// <summary>Whether the camera streams rows over a scene of <paramref name="scene"/> cells: it moves vertically over it.</summary>
    public bool StreamsRowsOver(Size2D scene) => MovesOver(scene).HasFlag(ScrollAxes.Vertical);

    /// <summary>
    /// Whether some call moves the camera freely on <paramref name="axis"/> (outside a bounded follow or constant 0).
    /// </summary>
    public bool MovesFreely(ScrollAxes axis) => overEveryScene.HasFlag(axis);

    /// <summary>
    /// Whether every placement on <paramref name="axis"/> keeps the camera within the scene (from its origin, with no
    /// centred negative start): no call sets the axis outside a bounded follow or the constant 0.
    /// </summary>
    public bool StaysWithinScene(ScrollAxes axis) => !overEveryScene.HasFlag(axis) && !StartsOffOrigin.HasFlag(axis);

    /// <summary>
    /// Whether the camera moves on <paramref name="axis"/> and its scroll may stand before the scene's origin (either
    /// through a free placement or a centred negative start), rather than staying at or past 0.
    /// </summary>
    public bool ScrollsBeforeOrigin(ScrollAxes axis) => MovingAxes.HasFlag(axis) && !StaysWithinScene(axis);

    /// <param name="cameraOperations">The program's Portable2D camera operations (<see cref="SdkCameraProgram.EachOnce"/>).</param>
    /// <param name="scenes">The program's scenes (<see cref="SdkStaticSetupPlan.SceneShapes"/>).</param>
    /// <param name="target">The target's capabilities: its screen, and the cells a centred start is a multiple of.</param>
    /// <param name="playfieldRows">
    /// The rows of the screen the scene shows in, which the follow's vertical range counts: the screen's less a HUD's
    /// (<see cref="SdkHud.PlayfieldRows"/>); the screen's when not given. Its columns are the screen's.
    /// </param>
    /// <param name="unnamedRepeatsHorizontally">The program declares 0-argument Scene.RepeatHorizontally() for its unnamed scene (<see cref="RepeatsHorizontally"/>).</param>
    public static SdkCameraStreamingFeatures From(
        IEnumerable<SdkCameraOperation> cameraOperations,
        IEnumerable<SdkSceneShape> scenes,
        Target2DCapabilities target,
        int? playfieldRows = null,
        bool unnamedRepeatsHorizontally = false)
    {
        ArgumentNullException.ThrowIfNull(cameraOperations);
        var shapes = scenes.ToArray();
        var sizes = shapes.Select(scene => scene.Cells).ToArray();
        var playfield = target.ScreenTiles with { Height = playfieldRows ?? target.ScreenTiles.Height };
        var startsOffOrigin = (sizes.Any(scene => SdkCameraStreamPlan.StartColumn(scene.Width, target.ScreenTiles.Width, target.CentredStartCells) < 0) ? ScrollAxes.Horizontal : ScrollAxes.None)
                              | (shapes.Any(scene => scene.StartRow(playfield.Height, target.CentredStartCells) < 0) ? ScrollAxes.Vertical : ScrollAxes.None);
        // The axes of each scene larger than the playfield on them.
        var larger = sizes.Select(scene => Larger(scene, playfield)).Distinct().ToArray();
        bool usesCamera = false, diagonal = false;
        ScrollAxes moving = ScrollAxes.None, overEveryScene = ScrollAxes.None, overLargerScenes = ScrollAxes.None;
        SourceSpan scrollsAt = default, streamsRowsAt = default;
        foreach (var operation in cameraOperations)
        {
            if (operation is SdkCameraApplyCall)
            {
                usesCamera = true;
                continue;
            }

            if (operation is not SdkCameraSetPositionCall position)
            {
                continue;
            }

            usesCamera = true;
            var moves = position.MovesFrom(startsOffOrigin);
            var free = moves & ~position.Within;
            var within = moves & position.Within;
            overEveryScene |= free;
            overLargerScenes |= within;
            // What the call moves over each of the program's scenes, or over every scene when it has none.
            ScrollAxes[] overScenes = larger.Length == 0 ? [free] : larger.Select(axes => free | (within & axes)).ToArray();
            var moved = overScenes.Aggregate(ScrollAxes.None, (all, axes) => all | axes);
            if (!moving.HasFlag(ScrollAxes.Vertical) && moved.HasFlag(ScrollAxes.Vertical))
            {
                streamsRowsAt = position.Span;
            }

            moving |= moved;
            diagonal |= overScenes.Any(axes => axes == (ScrollAxes.Horizontal | ScrollAxes.Vertical));
            if (scrollsAt == default && moved != ScrollAxes.None)
            {
                scrollsAt = position.Span;
            }
        }

        return new SdkCameraStreamingFeatures(
            usesCamera, diagonal, scrollsAt, startsOffOrigin, moving, overEveryScene, overLargerScenes, playfield, target.CentredStartCells, shapes, unnamedRepeatsHorizontally)
        {
            StreamsRowsAt = streamsRowsAt,
        };
    }

    // The axes on which a scene of `scene` cells is larger than a playfield of `playfield` cells.
    private static ScrollAxes Larger(Size2D scene, Size2D playfield) =>
        (scene.Width > playfield.Width ? ScrollAxes.Horizontal : ScrollAxes.None)
        | (scene.Height > playfield.Height ? ScrollAxes.Vertical : ScrollAxes.None);

    private sealed class HorizontalRepeatSet : IEquatable<HorizontalRepeatSet>
    {
        private readonly bool unnamedRepeats;
        private readonly int declaredCount;
        private readonly string[] repeatingSymbols;

        private HorizontalRepeatSet(bool unnamedRepeats, int declaredCount, string[] repeatingSymbols)
        {
            this.unnamedRepeats = unnamedRepeats;
            this.declaredCount = declaredCount;
            this.repeatingSymbols = repeatingSymbols;
        }

        public static HorizontalRepeatSet From(SdkSceneShape[] shapes, bool unnamedRepeatsHorizontally)
        {
            var declared = shapes.Where(scene => scene.Symbol is not null).ToArray();
            var repeating = declared
                .Where(scene => scene.RepeatsHorizontally)
                .Select(scene => scene.Symbol!)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            var unnamed = unnamedRepeatsHorizontally || shapes.Any(scene => scene.Symbol is null && scene.RepeatsHorizontally);
            return new(unnamed, declared.Length, repeating);
        }

        public bool Repeats(string? sceneSymbol) =>
            sceneSymbol is null
                ? unnamedRepeats
                : Array.BinarySearch(repeatingSymbols, sceneSymbol, StringComparer.Ordinal) >= 0;

        public bool RepeatsAny => unnamedRepeats || repeatingSymbols.Length != 0;

        public bool ShowsAnyOnce => declaredCount > 0
            ? repeatingSymbols.Length < declaredCount
            : !unnamedRepeats;

        public bool Equals(HorizontalRepeatSet? other) =>
            other is not null
            && unnamedRepeats == other.unnamedRepeats
            && declaredCount == other.declaredCount
            && repeatingSymbols.AsSpan().SequenceEqual(other.repeatingSymbols);

        public override bool Equals(object? obj) => Equals(obj as HorizontalRepeatSet);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(unnamedRepeats);
            hash.Add(declaredCount);
            foreach (var symbol in repeatingSymbols)
            {
                hash.Add(symbol, StringComparer.Ordinal);
            }

            return hash.ToHashCode();
        }
    }
}

/// <summary>
/// Where the camera starts over a scene, and where its image does (<see cref="SdkCameraStreamingFeatures.StartOver"/>).
/// </summary>
/// <param name="Column">The column the camera starts at, from the scene's first: 0, or left of it.</param>
/// <param name="Row">The row the camera starts at, from the scene's first: 0, or above it.</param>
/// <param name="ImageHolds">The axes on which the image, not the scroll, shows the start (<see cref="SdkCameraStreamingFeatures.ImageHoldsStartOn"/>).</param>
public readonly record struct SdkCameraStart(int Column, int Row, ScrollAxes ImageHolds)
{
    /// <summary>The scene column the image's column 0 shows: the start where the image holds it, else 0.</summary>
    public int ImageColumn => ImageHolds.HasFlag(ScrollAxes.Horizontal) ? Column : 0;

    /// <summary>The scene row the first row of the image's band shows: the start where the image holds it, else 0.</summary>
    public int ImageRow => ImageHolds.HasFlag(ScrollAxes.Vertical) ? Row : 0;

    /// <summary>The column the scroll shows at the start: the start where the camera moves horizontally, else 0.</summary>
    public int ScrollColumn => Column - ImageColumn;

    /// <summary>The row the scroll shows at the start: the start where the camera moves vertically, else 0.</summary>
    public int ScrollRow => Row - ImageRow;
}
