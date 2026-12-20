using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>Where a box query's box starts: at world pixels, or at a screen X over a world Y.</summary>
public enum SdkAabbQueryOrigin
{
    World,
    Camera,
}

/// <summary>
/// How a box query finds the columns of its box: from world pixels, with no column past the world's
/// edges, or counted from the camera's column, wrapping round the world's width as the screen does.
/// </summary>
public enum SdkAabbColumns
{
    World,
    Camera,
}

/// <summary>How a box query finds the rows of its box, and which rows have no world.</summary>
public enum SdkAabbRows
{
    /// <summary>From world pixels: no row above or below the world.</summary>
    World,

    /// <summary>Counted from the camera's row in a world that repeats vertically: every row is a world row.</summary>
    Camera,
}

/// <summary>How a target's scenes repeat horizontally for camera box queries.</summary>
public enum SdkAabbHorizontalRepeat
{
    /// <summary>Every scene the camera may show displays once (never wraps horizontally).</summary>
    ShowOnce,

    /// <summary>Every scene the camera may show repeats horizontally round its width.</summary>
    Repeat,

    /// <summary>Activatable scenes mix repeating and shown-once; the active scene decides at run time.</summary>
    PerActiveScene,
}

/// <summary>
/// How a box query maps its horizontal pixel span to scene columns, read by both the box query
/// emitter and its changed-cell guard so the two can never disagree.
/// </summary>
public enum SdkAabbColumnWrap
{
    /// <summary>World X is bounded to <c>[0, activeWidth * 8)</c>; pixels outside read no tile.</summary>
    Bounded,

    /// <summary>World X counts round the active scene's width both ways (negative and past width).</summary>
    CountedRound,

    /// <summary>Activatable scenes mix repeating and shown-once: counted round when the active scene repeats, bounded otherwise.</summary>
    PerActiveScene,
}

/// <summary>
/// The single box coordinate description owned by <see cref="SdkAabbQueryPlan"/>: where world X comes from
/// (world pixel directly, or <c>camera X + signed screen X</c>), how columns map to the active scene
/// (<see cref="ColumnWrap"/>), and how rows map (<see cref="Rows"/>). Both the collision query emitter and
/// its changed-cell guard read this one description.
/// </summary>
public sealed record SdkAabbBoxCoordinates(
    SdkAabbQueryOrigin Origin,
    SdkAabbColumnWrap ColumnWrap,
    SdkAabbRows Rows)
{
    /// <summary>Whether world X is derived as <c>camera X + signed screen X</c>.</summary>
    public bool IsCameraRelative => Origin == SdkAabbQueryOrigin.Camera;

    /// <summary>Whether the query's columns may count round the active scene's width (always or per active scene).</summary>
    public bool CountsColumnsRound => ColumnWrap != SdkAabbColumnWrap.Bounded;

    /// <summary>Whether the active scene decides at run time between counted-round and bounded columns.</summary>
    public bool MixesColumnWrap => ColumnWrap == SdkAabbColumnWrap.PerActiveScene;
}

/// <summary>What a box query answers: whether it hit, or the top of the first row it hit in world pixels.</summary>
public enum SdkAabbAnswer
{
    /// <summary>A byte: 1 on a hit, 0 otherwise.</summary>
    Hit,

    /// <summary>A word: the world pixel of the hit row's top, -1 (0xFFFF) without a hit.</summary>
    WorldTop,
}

/// <summary>
/// The target-neutral reading of a box query operation (Scene.Aabb* and Camera.Aabb*): the family
/// of calls it comes from, as diagnostics name it, where its box starts, whether it answers a hit
/// top, the world it reads, its box and flags, the screen X a camera query takes when it is a constant (<see cref="ConstantScreenX"/>), whether it answers the tile's kind, and whether its world pixels
/// are bytes (<see cref="BytePixels"/>).
/// </summary>
public sealed record SdkAabbQuery(
    string Call,
    SdkAabbQueryOrigin Origin,
    bool HitTop,
    string WorldId,
    SdkAabbExtent Width,
    int Height,
    WorldTileFlags Flags,
    int? ConstantScreenX,
    bool ReadsKind = false,
    bool BytePixels = false)
{
    /// <summary>The world a query reads when it names none.</summary>
    public const string DefaultWorldId = "default";

    /// <summary>The author's call the query reads, where its plan places its refusals; <c>default</c> for a query no call wrote.</summary>
    public SourceSpan At { get; init; }

    /// <summary>
    /// Every collision query (<see cref="SdkCollisionOperation"/>) has its neutral reading here. Each cell of the
    /// box behind Scene.TileKindAt and Scene.TouchTiles reads as a one-pixel world box over the kind bits that answers
    /// the tile's kind (<see cref="ReadsKind"/>), and the Game Boy's Scene.TileFlagsAt reads as a one-pixel world box
    /// over the collision flags that answers the tile's flags (#1772).
    /// </summary>
    public static SdkAabbQuery Of(SdkCollisionOperation operation) => Read(operation) with { At = operation.Span };

    private static SdkAabbQuery Read(SdkCollisionOperation operation) => operation switch
    {
        // Scene.TileKindAt and the rows Scene.TouchTiles passes read each cell of their box as a one-pixel box (#3703).
        SdkWorldTileKindScanCall query => new("Scene.TileKindAt", SdkAabbQueryOrigin.World, false, query.WorldId, new SdkAabbExtent.Constant(1), 1, (WorldTileFlags)WorldTileKinds.Mask, null, ReadsKind: true),
        SdkWorldTileFlagsCall query => new("Scene.TileFlagsAt", SdkAabbQueryOrigin.World, false, query.WorldId, new SdkAabbExtent.Constant(1), 1, WorldTileFlags.Solid | WorldTileFlags.Hazard | WorldTileFlags.Platform, null, BytePixels: true),
        SdkWorldAabbCall query => new("Scene.Aabb", SdkAabbQueryOrigin.World, query.HitTop, query.WorldId, query.Width, query.Height, query.Flags, null),
        SdkCameraAabbCall query => new("Camera.Aabb", SdkAabbQueryOrigin.Camera, query.HitTop, query.WorldId, query.Width, query.Height, query.Flags, query.ScreenX.ConstantValue),
        _ => throw new InternalCompilerError($"'{operation.GetType().Name}' is not a box query."),
    };

    /// <summary>
    /// The farthest tile the query reaches on an axis it reads from world pixels: a one-pixel box at byte pixels
    /// (Scene.TileFlagsAt) reaches none past the tile under pixel 255; none for word pixels, which reach any tile.
    /// </summary>
    public int? FarthestTile => BytePixels ? byte.MaxValue >> SdkAabbWorldTiles.Shift : null;

    /// <summary>The probes of the box, with the sprite width the target compiled for a sprite extent.</summary>
    public SdkAabbProbePlan Probes(Func<string, int> spriteWidth) => SdkAabbProbePlan.Create(Width, Height, spriteWidth);

    /// <summary>A world query reads world columns; a camera query counts its column from the camera's.</summary>
    public SdkAabbColumns Columns => Origin == SdkAabbQueryOrigin.World ? SdkAabbColumns.World : SdkAabbColumns.Camera;

    /// <summary>
    /// How the query finds its rows over the target's world. A world query reads world rows. A camera
    /// query reads the world row under its world Y, which a world that repeats vertically has
    /// everywhere, counted from the camera's row.
    /// </summary>
    public SdkAabbRows Rows(SdkAabbQueryTarget target) =>
        Origin == SdkAabbQueryOrigin.Camera && target.RepeatsVertically ? SdkAabbRows.Camera : SdkAabbRows.World;

    /// <summary>
    /// How the query maps its horizontal pixel span to scene columns over <paramref name="target"/>: world queries
    /// are always bounded; camera queries follow <see cref="SdkAabbQueryTarget.HorizontalRepeat"/>.
    /// </summary>
    public SdkAabbColumnWrap ColumnWrap(SdkAabbQueryTarget target) =>
        Origin == SdkAabbQueryOrigin.World
            ? SdkAabbColumnWrap.Bounded
            : SdkAabbQueryPlan.ColumnWrapOf(target.HorizontalRepeat);

    /// <summary>The unified box coordinate description for this query over <paramref name="target"/>.</summary>
    public SdkAabbBoxCoordinates Coordinates(SdkAabbQueryTarget target) =>
        new(Origin, ColumnWrap(target), Rows(target));

    /// <summary>What the query answers: whether it hit, or the world pixel of the hit row's top.</summary>
    public SdkAabbAnswer Answer => HitTop ? SdkAabbAnswer.WorldTop : SdkAabbAnswer.Hit;

    /// <summary>The answer without a hit: 0, or the word -1 (0xFFFF).</summary>
    public int NoHit => Answer == SdkAabbAnswer.Hit ? 0 : ushort.MaxValue;
}

/// <summary>
/// How a box query finds the world tile under a world pixel, on each axis it reads from world pixels:
/// the columns of a world query (<see cref="SdkAabbColumns.World"/>) and the rows of a world or camera query
/// (<see cref="SdkAabbRows.World"/>). A tile is 8 pixels (<see cref="Shift"/>) and a pixel is an unsigned word,
/// so a box left of or above the world reads none of it. A pixel has no tile, and adds no flag to the
/// query, past the world's last tile, the same on every target: a box that reaches into the world from
/// outside it finds the tiles of its part inside. A target with a limit (<see cref="Limit"/>, the most
/// tiles per axis it finds under a pixel; none without a limit) reads only worlds within it on each axis
/// it reads from world pixels (<see cref="SdkAabbQueryPlan"/> refuses a larger one to a query whose pixels may
/// reach the limit, <see cref="SdkAabbQuery.FarthestTile"/>), and no pixel from the
/// limit's first (<see cref="LimitPixel"/>) has a tile.
/// </summary>
public sealed record SdkAabbWorldTiles(int? Limit)
{
    /// <summary>A pixel's tile is the pixel shifted right by this many bits.</summary>
    public const int Shift = 3;

    /// <summary>The first pixel past the target's limit, from which no pixel has a tile; none without a limit.</summary>
    public int? LimitPixel => Limit << Shift;

    /// <summary>The first pixel past a world of <paramref name="tiles"/> tiles on an axis.</summary>
    public static int EndPixel(int tiles) => tiles << Shift;

    /// <summary>
    /// A world of <paramref name="tiles"/> tiles ends before the target's limit, so a target compares a tile
    /// with the world's end as well; a world at the limit ends where the limit does.
    /// </summary>
    public bool EndsBeforeLimit(int tiles) => Limit is not { } limit || tiles < limit;

    /// <summary>Whether every tile of a world of <paramref name="tiles"/> tiles lies under the target's limit.</summary>
    public bool Reaches(int tiles) => Limit is not { } limit || tiles <= limit;

    /// <summary>
    /// The tile under <paramref name="pixel"/> in a world of <paramref name="tiles"/> tiles, or none: past the
    /// world's last tile or the target's limit.
    /// </summary>
    public int? TileAt(int pixel, int tiles) =>
        (ushort)pixel >> Shift is var tile && tile < tiles && (Limit is not { } limit || tile < limit) ? tile : null;
}

/// <summary>
/// A world a box query may read: its size in tiles, every collision flag its tiles carry, and the
/// name of a world the program activates (none for the program's one world).
/// </summary>
public sealed record SdkCollisionWorld(string? Name, int Width, int Height, WorldTileFlags Flags)
{
    /// <summary>
    /// The world of <paramref name="map"/>: the flags its cells carry and those of the tiles <c>SetTile</c> may draw
    /// into it (<paramref name="changes"/>), which a changed cell carries whatever the map's collision says (#1769).
    /// </summary>
    public static SdkCollisionWorld Of(WorldMap2D map, string? name = null, WorldTileChanges? changes = null) =>
        Of(name, map.Width, map.Height, map.PresentFlags, changes);

    /// <summary>
    /// A world of <paramref name="width"/> by <paramref name="height"/> tiles whose cells carry
    /// <paramref name="flags"/>, with the flags of the tiles <c>SetTile</c> may draw into it (<paramref name="changes"/>).
    /// </summary>
    public static SdkCollisionWorld Of(string? name, int width, int height, WorldTileFlags flags, WorldTileChanges? changes) =>
        new(name, width, height, flags | FlagsOf(changes?.Tiles.OfType<WorldSetTile>().Select(tile => tile.Flags) ?? []));

    /// <summary>Every flag some tile carries.</summary>
    public static WorldTileFlags FlagsOf(IEnumerable<WorldTileFlags> tiles) =>
        tiles.Aggregate(WorldTileFlags.Empty, (present, tile) => present | tile);

    /// <summary>Whether some tile carries one of <paramref name="flags"/>.</summary>
    public bool HasAny(WorldTileFlags flags) => (Flags & flags) != WorldTileFlags.Empty;
}

/// <summary>
/// What a target tells the box-query plan: its id for diagnostics, the visible width a box at a
/// constant screen X must fit, the sprite width it compiled for a sprite extent, the most tiles per
/// axis it finds under a world pixel, when it has such a limit (<see cref="SdkAabbWorldTiles.Limit"/>;
/// a query refuses a world larger on an axis it reads from world pixels), the limits of its probes,
/// and what the program's world is, which a query's rows follow (<see cref="SdkAabbQuery.Rows"/>).
/// </summary>
public sealed record SdkAabbQueryTarget(string Id, int ScreenWidth, Func<string, int> SpriteWidth, int? WorldTileLimit = null)
{
    /// <summary>The widest and tallest box, in pixels, the target probes, when it has such a limit; the plan refuses a larger box.</summary>
    public int? MaxBoxPixels { get; init; }

    /// <summary>The program's world repeats vertically, so it has a row under every world Y.</summary>
    public bool RepeatsVertically { get; init; }

    /// <summary>How the program's scenes repeat horizontally for camera box queries.</summary>
    public SdkAabbHorizontalRepeat HorizontalRepeat { get; init; }

    /// <summary>
    /// The rows the camera's top row counts round over a world that repeats vertically, when the
    /// target's background holds the world's rows repeated down more rows than its height, a multiple
    /// of it; none when the camera counts round the world's height (<see cref="SdkAabbRepeatingRows"/>).
    /// </summary>
    public int? CameraRowCycle { get; init; }

    /// <summary>
    /// The program activates worlds and none of them is active at boot (<see cref="SdkWorldCatalog.StartupWorld"/>):
    /// none is until its first activation commits.
    /// </summary>
    public bool StartsWithoutWorld { get; init; }
}

/// <summary>
/// The world a box query reads, whichever of the program's worlds is active, the same for every query
/// of the program. No tile lies at or past the largest size an active world has (<see cref="Width"/>
/// by <see cref="Height"/>), and, where the activatable worlds differ in size (<see cref="SizeVaries"/>),
/// none past the active world's own edges either: a box past the smaller world's edge finds nothing
/// there while it is active, though a larger world has tiles there. A camera query over a world that
/// repeats vertically counts its rows from the camera's row (<see cref="RepeatingRows"/>). While no world is
/// active (<see cref="MayBeNone"/>), a box finds no tile.
/// </summary>
public sealed class SdkAabbActiveWorld
{
    private SdkAabbActiveWorld(int width, int height, bool sizeVaries, SdkAabbRepeatingRows? repeatingRows, bool mayBeNone)
    {
        Width = width;
        Height = height;
        SizeVaries = sizeVaries;
        RepeatingRows = repeatingRows;
        MayBeNone = mayBeNone;
    }

    /// <summary>The tiles across the widest world the program may activate.</summary>
    public int Width { get; }

    /// <summary>The tiles down the tallest world the program may activate.</summary>
    public int Height { get; }

    /// <summary>
    /// The activatable worlds differ in size, so the target bounds a tile by the active world's size: it reads
    /// that size at runtime, or reads a world padded to <see cref="Width"/> by <see cref="Height"/> with tiles
    /// that carry no flag.
    /// </summary>
    public bool SizeVaries { get; }

    /// <summary>The rows of the program's world that repeats vertically, counted from the camera's row; none when it does not repeat.</summary>
    public SdkAabbRepeatingRows? RepeatingRows { get; }

    /// <summary>
    /// No world is active until the program's first activation commits (<see cref="SdkAabbQueryTarget.StartsWithoutWorld"/>),
    /// so the target checks at run time that one is and answers "no hit" while none is, whatever world its data
    /// would otherwise read.
    /// </summary>
    public bool MayBeNone { get; }

    /// <summary>
    /// The active world of a program that may show <paramref name="worlds"/>. A world that repeats vertically is
    /// the program's one world: no target activates worlds that repeat.
    /// </summary>
    public static SdkAabbActiveWorld Of(SdkAabbQueryTarget target, IReadOnlyList<SdkCollisionWorld> worlds)
    {
        if (target.RepeatsVertically && worlds.Count > 1)
        {
            throw new InternalCompilerError($"Target '{target.Id}' repeats one scene vertically, not {worlds.Count} activatable scenes.");
        }

        var shape = SdkWorldSetShape.Of(worlds.Select(world => (world.Width, world.Height)));
        return new SdkAabbActiveWorld(
            shape.Width,
            shape.Height,
            shape.SizeVaries,
            target.RepeatsVertically ? new SdkAabbRepeatingRows(shape.Height, target.CameraRowCycle ?? shape.Height) : null,
            target.StartsWithoutWorld);
    }
}

/// <summary>
/// How a camera query finds the row of a world that repeats vertically every <see cref="Height"/> rows: the signed
/// tile rows from the camera's top tile to its world Y, plus the camera's top row, which counts round
/// <see cref="CameraRows"/>, modulo the height (<see cref="SdkVerticalRepeat"/>). A power-of-two height wraps by a
/// mask (<see cref="WrapsByMask"/>); any other adds <see cref="Bias"/> and divides by the steps of
/// <see cref="DivisionSteps"/>, enough for a biased row up to <see cref="Maximum"/>.
/// </summary>
public sealed record SdkAabbRepeatingRows(int Height, int CameraRows)
{
    /// <summary>The height is a power of two, so a two's complement row wraps with a mask, without the bias.</summary>
    public bool WrapsByMask => SdkVerticalRepeat.WrapsByMask(Height);

    /// <summary>The multiple of the height added to the row so it is non-negative.</summary>
    public int Bias => SdkVerticalRepeat.RowBias(Height);

    /// <summary>The largest biased row.</summary>
    public int Maximum => SdkVerticalRepeat.RowMaximum(Height, CameraRows);

    /// <summary>The steps, largest first, of the long division of a biased row by the height.</summary>
    public IReadOnlyList<int> DivisionSteps => SdkVerticalRepeat.DivisionSteps(Height, Maximum);
}

/// <summary>
/// The target-neutral decisions of a box query, in one order on every target: a camera
/// query has a camera; the query reads the default world; it has a world to read; a
/// query fits the target's world limit in every world it may read, on each axis it reads from world
/// pixels (a world query's columns and rows, a camera query's rows over a world that does not repeat
/// vertically), unless no pixel it reads reaches the limit (<see cref="SdkAabbQuery.FarthestTile"/>,
/// so a byte-pixel Scene.TileFlagsAt reads a wider world's first columns); a camera box
/// at a constant screen X fits the visible width; then whether it always misses (no probe, no flag asked, or no world carries one of them), which a
/// target lowers to its constant "no hit" instead of a probe loop; and, for a query that may hit, that
/// its box fits the target's probes (<see cref="SdkAabbQueryTarget.MaxBoxPixels"/>). The plan also says how the query
/// finds its columns and rows, the tile under a world pixel (<see cref="WorldTiles"/>), the world it
/// reads, whichever is active (<see cref="ActiveWorld"/>), and what it answers without a hit
/// (<see cref="SdkAabbQuery"/>), so a target only encodes them. Each target
/// emits the probes.
/// </summary>
/// <remarks>
/// A program that activates worlds passes every world it may activate, named: the query reads
/// whichever is active, so each is held to the limit and asked for the flags, and the plan bounds
/// a tile by the active world's size.
/// </remarks>
public sealed class SdkAabbQueryPlan
{
    private SdkAabbQueryPlan(SdkAabbQuery query, SdkAabbBoxCoordinates coordinates, SdkAabbWorldTiles worldTiles, SdkAabbActiveWorld world, SdkAabbProbePlan probes, bool alwaysMisses)
    {
        Query = query;
        Coordinates = coordinates;
        WorldTiles = worldTiles;
        ActiveWorld = world;
        Probes = probes;
        AlwaysMisses = alwaysMisses;
    }

    public SdkAabbQuery Query { get; }

    /// <summary>
    /// The unified box coordinate description: world X source (<see cref="SdkAabbBoxCoordinates.Origin"/>),
    /// horizontal column wrap (<see cref="SdkAabbBoxCoordinates.ColumnWrap"/>), and vertical row mode
    /// (<see cref="SdkAabbBoxCoordinates.Rows"/>), shared by both the query emitter and its <c>SetTile</c> guard.
    /// </summary>
    public SdkAabbBoxCoordinates Coordinates { get; }

    /// <summary>How the query finds its rows over the target's world (<see cref="SdkAabbQuery.Rows"/>).</summary>
    public SdkAabbRows Rows => Coordinates.Rows;

    /// <summary>The tile under a world pixel, and which pixels have none, on the target's world.</summary>
    public SdkAabbWorldTiles WorldTiles { get; }

    /// <summary>The world the query reads, whichever is active: its bounds and the rows of a repeating world.</summary>
    public SdkAabbActiveWorld ActiveWorld { get; }

    public SdkAabbProbePlan Probes { get; }

    /// <summary>The query answers "no hit" whatever the box's position.</summary>
    public bool AlwaysMisses { get; }

    /// <summary>
    /// Derives the single <see cref="SdkAabbHorizontalRepeat"/> mode from a program's camera horizontal-repeat flags
    /// so every target and changed-cell guard reads the same classification.
    /// </summary>
    public static SdkAabbHorizontalRepeat HorizontalRepeatOf(bool mixesHorizontalRepeat, bool repeatsAnySceneHorizontally) =>
        mixesHorizontalRepeat
            ? SdkAabbHorizontalRepeat.PerActiveScene
            : repeatsAnySceneHorizontally
                ? SdkAabbHorizontalRepeat.Repeat
                : SdkAabbHorizontalRepeat.ShowOnce;

    /// <summary>Maps a program's horizontal-repeat mode to the camera box column wrap mode.</summary>
    public static SdkAabbColumnWrap ColumnWrapOf(SdkAabbHorizontalRepeat horizontalRepeat) =>
        horizontalRepeat switch
        {
            SdkAabbHorizontalRepeat.Repeat => SdkAabbColumnWrap.CountedRound,
            SdkAabbHorizontalRepeat.PerActiveScene => SdkAabbColumnWrap.PerActiveScene,
            _ => SdkAabbColumnWrap.Bounded,
        };

    public static SdkAabbQueryPlan Create(SdkCollisionOperation operation, SdkAabbQueryTarget target, IReadOnlyList<SdkCollisionWorld> worlds) =>
        Create(SdkAabbQuery.Of(operation), target, worlds);

    public static SdkAabbQueryPlan Create(SdkAabbQuery query, SdkAabbQueryTarget target, IReadOnlyList<SdkCollisionWorld> worlds)
    {
        if (query.WorldId != SdkAabbQuery.DefaultWorldId)
        {
            throw Refusal(query, $"Target '{target.Id}' {query.Call} reads the default scene only, not scene '{query.WorldId}'.");
        }

        if (worlds.Count == 0)
        {
            throw Refusal(query, NoWorldRefusal(target.Id, query.Call));
        }

        var probes = query.Probes(target.SpriteWidth);
        var coordinates = query.Coordinates(target);
        if (coordinates.Rows == SdkAabbRows.World && target.WorldTileLimit is { } limit
            && (query.FarthestTile is not { } farthest || farthest >= limit))
        {
            RequireWorldsWithin(query, target.Id, limit, worlds);
        }

        if (!probes.FitsScreenSpan(query.ConstantScreenX, target.ScreenWidth))
        {
            throw Refusal(
                query,
                $"Target '{target.Id}' {query.Call} screen span must fit within the visible width of {target.ScreenWidth} pixels.");
        }

        var alwaysMisses = AlwaysMiss(probes, query.Flags, worlds);
        if (!alwaysMisses && target.MaxBoxPixels is { } largest && (probes.Width > largest || probes.Height > largest))
        {
            throw Refusal(
                query,
                $"Target '{target.Id}' {query.Call} probes boxes at most {largest} pixels wide and tall, not {probes.Width}x{probes.Height}; use a smaller box.");
        }

        return new SdkAabbQueryPlan(query, coordinates, new SdkAabbWorldTiles(target.WorldTileLimit), SdkAabbActiveWorld.Of(target, worlds), probes, alwaysMisses);
    }

    // A refusal of what the target cannot read or probe for the query, placed on the author's call.
    private static CompilerDiagnosticException Refusal(SdkAabbQuery query, string message) =>
        Diagnostics.Error(query.At, DiagnosticCodes.SdkOperationTarget, message);

    /// <summary>
    /// The refusal of <paramref name="call"/> in a program without a world to read, which the target's own
    /// flag reads (its transitional calls) give as well.
    /// </summary>
    public static string NoWorldRefusal(string target, string call) =>
        $"Target '{target}' {call} needs a scene with collision flags: declare one with Scene.Map and Scene.Flags, or load one from a Tiled map.";

    /// <summary>
    /// Whether a query with these probes and flags always misses over these worlds. A target that plans
    /// its routines or data before it emits a query asks this, which never throws.
    /// </summary>
    public static bool AlwaysMiss(SdkAabbProbePlan probes, WorldTileFlags flags, IEnumerable<SdkCollisionWorld> worlds) =>
        probes.IsEmpty || flags == WorldTileFlags.Empty || !worlds.Any(world => world.HasAny(flags));

    // A query that reads world rows holds every world's height to the limit, and one that reads world
    // columns as well its width; a camera query counts its columns from the camera's.
    private static void RequireWorldsWithin(SdkAabbQuery query, string target, int limit, IReadOnlyList<SdkCollisionWorld> worlds)
    {
        var readsColumns = query.Columns == SdkAabbColumns.World;
        if (worlds.FirstOrDefault(world => world.Height > limit || (readsColumns && world.Width > limit)) is not { } tooLarge)
        {
            return;
        }

        var bound = readsColumns ? $"no larger than {limit} tiles per axis" : $"no taller than {limit} tiles";
        throw Refusal(query, tooLarge.Name is { } name
            ? $"Target '{target}' {query.Call} needs every activatable scene to be {bound}; SceneAsset '{name}' is {tooLarge.Width}x{tooLarge.Height} tiles."
            : $"Target '{target}' {query.Call} needs a scene {bound}; the scene is {tooLarge.Width}x{tooLarge.Height} tiles.");
    }
}
