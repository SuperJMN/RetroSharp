namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Globalization;
using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// Tiled spawns (ADR 0014, decision 7): <c>pool.SpawnLayer(scene, "layer", cameraX)</c>,
/// <c>pool.SpawnWindow(scene, "layer", cameraX, left, width)</c> and <c>pool.Defeat(slot)</c> on an
/// <c>ActorSlots&lt;T, N&gt;</c> pool fill it from a Tiled object layer through the lifecycle of actor-spawns.rcs.
/// <para>
/// The game analyzer reads, in the program view, the calls Main reaches. A pool type is a group, whose one spawn state, an
/// <c>ActorSpawns&lt;N, S, L&gt;</c>, lives in a static field of the document, so the group fills one storage place: the
/// place each call's receiver resolves to, through the parameters that pass it, is the same for every call of the group,
/// or the call that names another is reported. A call's constant scene and layer are its key. Each key's layer, read when
/// the game compiles, becomes data: each object's kind names a case of the pool's union, or its single type, its other
/// properties set that case's fields of the same name, and the generated code builds the case from its zero value, calls
/// its <c>Spawn(x, y)</c> last and stores it in the slot the lifecycle claimed. The document specializes the points the
/// calls forward to for each pool type, with a branch per key, which the call's constant scene and layer select. A branch
/// runs only while no activation is pending in a program that activates a scene, and with several scenes only while its
/// own is active. Under Game.Run, a scene activation empties the group's place and arms its spawns again once it
/// completes, by the statements it gives Portable2DSceneLoaded, but for those an object's bool property
/// <c>remembered</c> marks that the game defeated (#3707): pool.Defeat sets such a spawn's bit in the scenes' memory
/// (<see cref="Portable2DMemory"/>), and the reset makes the spawns whose bit is set defeated again.
/// </para>
/// The Spawn functions each key runs are its <see cref="Portable2DLayerDispatch"/>, which the game analyzer's walk enters
/// at the call, since the view holds no document.
/// </summary>
internal sealed class Portable2DSpawns
{
    private const string LayerPoint = "__rs_spawns_Layer";
    private const string WindowPoint = "__rs_spawns_Window";
    private const string DefeatPoint = "__rs_spawns_Defeat";
    private const string Prefix = "__rs_spawns_";
    private const string State = "__rs_spawns_State";

    // The bytes of the scenes' memory that hold the marked spawns' bits (Portable2DMemory).
    private const string MemorySpawns = Portable2DMemory.SpawnBits;
    // origin = spawn + 1 must stay below 255, which marks a slot waiting to be emptied.
    private const int MaxSpawns = 254;
    private const int MaxCoordinate = short.MaxValue;
    private const string RememberedProperty = "remembered";

    // The retention margin of a layer whose objects are no larger (Layer.MarginX).
    private const int MinimumMargin = 16;

    // A marked spawn takes a bit of the RAM a program's globals share, up to 248 bytes on the NES and 224 on the others: 64
    // take 8 bytes, as 8 of the scenes' 64 remembered cells would.
    private const int MaxMarks = 64;
    private static readonly string[] Scalars = ["u8", "i8", "u16", "i16", "bool"];

    // The tallest screen on which a layer whose spawns lie in more than one band of 256 rows is scanned band by band
    // (actor-spawns.rcs, Bands): a window of H rows reaches a second band at (H - 1) / 256 of its positions, which pays
    // a second pass. Measured on the frozen benchmarks and the Emberwick AI walk, bands gain at 144 rows (Game Boy, Game
    // Gear) and lose at 192 (Master System), where a scene's spawns mostly lie in the two bands the window reaches.
    private const int BandedScreenRows = 160;

    private readonly SdkPluginProgramAnalysis analysis;
    private readonly Portable2DViewSymbols sdk;
    private readonly Portable2DRomColumns columns;
    private readonly Portable2DScenes scenes;
    private IReadOnlyList<Portable2DEdge> edges = [];
    private Portable2DCallWalk walk = new(new HashSet<SdkPluginSymbol>());
    private readonly Portable2DReporter reporter;

    private Portable2DSpawns(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DScenes scenes)
    {
        this.analysis = analysis;
        this.sdk = sdk;
        this.scenes = scenes;
        columns = new Portable2DRomColumns(analysis.DeclareRomTable);
        reporter = new Portable2DReporter(analysis, "Portable2D actor spawns");
    }

    /// <summary>
    /// Reads the program's spawn calls, reports what does not fit, and adds the document that runs them; the dispatch it
    /// returns says which Spawn functions each call runs, and whether it reported an error.
    /// </summary>
    public static Portable2DLayerDispatch Analyze(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DScenes scenes, SdkPluginRun main,
        IPortable2DDispatch loaded, IPortable2DDispatch triggers, Portable2DGameRun? run, out string resets, out int marks)
    {
        var spawns = new Portable2DSpawns(analysis, sdk, scenes);
        var dispatch = spawns.Run(main, loaded, triggers, run);
        resets = spawns.resets.ToString();
        marks = spawns.marks;
        return dispatch;
    }

    // The statements by which Game.Run empties the pools once an activation completes (Portable2DSceneLoaded).
    private readonly StringBuilder resets = new();

    // The spawns marked 'remembered' that the pools' activation resets keep defeated, one bit each of the scenes' memory
    // (Portable2DMemory), numbered pool type after pool type.
    private int marks;

    private Portable2DLayerDispatch Run(SdkPluginRun main, IPortable2DDispatch loaded, IPortable2DDispatch triggers, Portable2DGameRun? run)
    {
        var fills = sdk.Find("SpawnLayer").Concat(sdk.Find("SpawnWindow")).ToHashSet();
        var defeats = sdk.Find("Defeat").ToHashSet();
        walk = new Portable2DCallWalk(sdk.Frames, loaded, triggers);
        edges = walk.Edges(main);
        var calls = edges.Where(edge => fills.Contains(edge.Callee.Function) || defeats.Contains(edge.Callee.Function))
            .OrderBy(edge => edge.Call.Span.Path, StringComparer.Ordinal).ThenBy(edge => edge.Call.Span.Start).ToArray();
        if (calls.Length == 0)
            return Portable2DLayerDispatch.None;

        var groups = new List<Group>();
        foreach (var edge in calls)
        {
            if (edge.Call.TypeArguments is not [var element, var capacity])
                throw new SdkPluginContractException($"Portable2D actor spawns: {edge.Callee.Function.Name} is entered without its pool's type arguments.");
            var group = groups.FirstOrDefault(each => each.Is(element, capacity));
            if (group is null)
                groups.Add(group = new Group(groups.Count, element, capacity));
            group.Calls.Add(edge);
        }

        foreach (var group in groups)
            reporter.Guard(() => Read(group, fills));
        if (reporter.Reported)
            return new Portable2DLayerDispatch(fills, [], Reported: true);

        var dispatch = new Portable2DLayerDispatch(fills,
            groups.SelectMany(group => group.Layers.Select(layer => new Portable2DLayerKey(layer.Scene, layer.Name, group.Element,
                layer.Spawns.SelectMany(spawn => group.Cases[spawn.Case].Spawns).Distinct().ToArray()))).ToArray(),
            Reported: false);
        var reached = new Portable2DCallWalk(sdk.Frames, loaded, triggers, dispatch).Reached(main);
        var guard = new Portable2DWorldGuard(Portable2DScenes.Activates(reached), scenes.Worlds.Count);
        var game = guard.Activates ? run : null;
        var document = new StringBuilder();
        var state = new List<string>();
        foreach (var group in groups)
            reporter.Guard(() => Document(group, guard, game, document, state));
        if (reporter.Reported)
            return dispatch with { Reported = true };

        document.Insert(0, $"static class {State} {{ {string.Join(" ", state)} }}{Environment.NewLine}");
        analysis.AddSource("spawns", document.ToString());
        DeclareSpawnFacts(groups);
        return dispatch;
    }

    // Publishes each Tiled-filled pool's storage path and per-scene spawned actor types so
    // Portable2D's sprite residency planner classifies scene-resident assets without re-reading Tiled maps (#4569).
    private void DeclareSpawnFacts(IReadOnlyList<Group> groups)
    {
        foreach (var group in groups)
        {
            var anchor = group.Calls[0].Call.Span;
            var place = group.Place!;
            analysis.DeclareFact(Portable2DPlugin.SpawnPoolFactId, group.Index, anchor, [place.Root, .. place.Fields]);
            foreach (var pair in group.Layers
                .SelectMany(layer => layer.Spawns.Select(spawn => (layer.Scene, group.Cases[spawn.Case].Type)))
                .Distinct())
            {
                analysis.DeclareFact(Portable2DPlugin.SpawnPoolSceneActorFactId, group.Index, pair.Scene.Span ?? anchor, [pair.Scene, pair.Type]);
            }
        }
    }

    // The group's place, cases and layers, checked against what the SDK can build.
    private void Read(Group group, IReadOnlySet<SdkPluginSymbol> fills)
    {
        var spawning = group.Calls.Where(edge => fills.Contains(edge.Callee.Function)).ToArray();
        if (spawning.Length == 0)
            throw new Portable2DError(group.Calls[0].Call.Span, $"Defeat names a pool of type {group.Display}, which no SpawnLayer or SpawnWindow fills.");

        foreach (var edge in group.Calls)
        {
            var places = PlacesOf(edge.Caller, Portable2DCalls.Argument(edge.Call, 0), edge.Call);
            foreach (var place in places)
            {
                group.Place ??= place;
                if (!group.Place.Same(place))
                    throw new Portable2DError(edge.Call.Span, $"this call fills the pool {place.Display}, but another call fills {group.Place.Display}, a pool of the same type {group.Display}; the SDK keeps one spawn state per pool type, so give each pool that Tiled fills an actor type or a capacity of its own.");
            }
        }

        group.Cases = Cases(group, spawning[0].Call);
        foreach (var edge in spawning)
        {
            var (world, name, layerSpan) = SceneLayer(edge.Call, edge.Callee.Function.Name);
            if (group.Layers.Any(known => known.Scene == world && known.Name == name))
                continue;
            group.Layers.Add(ReadLayer(group, edge.Call, world, name, layerSpan));
            if (group.Layers.Sum(known => known.Spawns.Count) is var total && total > MaxSpawns)
                throw new Portable2DError(edge.Call.Span, $"the layers that fill the pool of type {group.Display} hold {total} spawns; one pool takes at most {MaxSpawns}.");
        }
    }

    // The storage places a pool argument names: its root and fields when the root is a local or a static field; through a
    // parameter, the places the argument each call of the function passes it names, with the fields after it.
    private List<Place> PlacesOf(SdkPluginRun function, SdkPluginArgument argument, SdkPluginCall at)
    {
        if (argument.Path is not { } path)
            throw new Portable2DError(argument.Span, "Tiled spawns run on an ActorSlots pool held in a field, a local or a static field, which the call names.");
        return PlacesOf(function, path, at, []);
    }

    private List<Place> PlacesOf(SdkPluginRun function, SdkPluginFieldPath path, SdkPluginCall at, HashSet<(SdkPluginRun, SdkPluginSymbol)> visiting)
    {
        if (path.Indexed)
            throw new Portable2DError(at.Span, "this call fills a pool held in an element of an array; the SDK keeps one spawn state per pool type, so fill a pool held in a field, a local or a static field, through no array element.");
        var root = path.Root;
        if (root.Kind is SdkPluginSymbolKind.Local or SdkPluginSymbolKind.Global || root is { Kind: SdkPluginSymbolKind.Field, IsStatic: true })
            return [new Place(root, path.Fields)];
        if (root.Kind != SdkPluginSymbolKind.Parameter)
            throw Unresolved(at);
        // A copy's slots are lost when the function returns, while the spawn state still holds their actors.
        if (!root.IsRef && !root.IsReceiver)
            throw new Portable2DError(at.Span, $"the pool reaches this call through '{root.Name}', a parameter passed by value, so the call would fill a copy of it; pass it by ref.");
        if (!visiting.Add((function, root)))
            return [];

        var places = new List<Place>();
        foreach (var edge in edges.Where(edge => edge.Callee == function))
        {
            if (walk.Bound(edge.Call, edge.Callee.Function, root)?.Path is not { } outer)
                throw Unresolved(at);
            places.AddRange(PlacesOf(edge.Caller, outer, at, visiting).Select(place => new Place(place.Root, [.. place.Fields, .. path.Fields])));
        }

        return places.Count != 0 || visiting.Count > 1 ? places : throw Unresolved(at);
    }

    private static Portable2DError Unresolved(SdkPluginCall at) =>
        new(at.Span, "the SDK cannot tell which pool this call fills; pass the pool from a field, a local or a static field, by ref through the functions in between.");

    // The cases a slot of the pool can hold: those of its union, or its single type, each with its fields and the
    // Spawn a call through it runs.
    private IReadOnlyList<ActorCase> Cases(Group group, SdkPluginCall at)
    {
        if (group.Element.Symbol is not { Kind: SdkPluginSymbolKind.Type, TypeKind: SdkPluginTypeKind.Class or SdkPluginTypeKind.Struct or SdkPluginTypeKind.Union } element)
            throw new Portable2DError(at.Span, $"Tiled spawns fill a pool of a declared class, struct or union; this pool holds '{group.Element.Name}'.");
        var types = element.TypeKind == SdkPluginTypeKind.Union ? element.Members.Where(member => member.Kind == SdkPluginSymbolKind.Type).ToArray() : [element];
        return types.Select(type =>
        {
            // The Spawn a call through the case runs, written or taken from an interface; two interfaces' bodies are the
            // language's to report, at the type.
            var spawns = sdk.View.RunsNamed(type, "Spawn");
            if (spawns.Count == 0)
                throw new Portable2DError(at.Span, $"Tiled spawns call {type.Name}.Spawn(x, y) last, with the object's world position; declare 'void Spawn(i16 x, i16 y)' in {type.Name}.");
            return new ActorCase(type, type.Members.Where(member => member is { Kind: SdkPluginSymbolKind.Field, IsStatic: false }).ToArray(), spawns);
        }).ToArray();
    }

    // The scene and the layer a call reads when the game compiles: the declared scene its argument after the pool names
    // and the string literal of the next one, else an error at the argument.
    private (SdkPluginSymbol Scene, string Layer, SdkPluginSourceSpan LayerSpan) SceneLayer(SdkPluginCall call, string caller)
    {
        var scene = Portable2DCalls.Argument(call, 1);
        if (scene.Symbol is not { } world || !scenes.Worlds.Contains(world))
            throw new Portable2DError(scene.Span, $"{caller} reads the spawns of its scene when the game compiles, so it takes a SceneAsset the game declares, such as Stage in SceneAsset Stage = Scene.Load(\"stage.tmj\").");
        var layer = Portable2DCalls.Argument(call, 2);
        if (layer.Constant is not string name)
            throw new Portable2DError(layer.Span, $"{caller} takes the layer name as a string literal.");
        return (world, name, layer.Span);
    }

    private Layer ReadLayer(Group group, SdkPluginCall call, SdkPluginSymbol scene, string name, SdkPluginSourceSpan layerSpan)
    {
        var map = scenes.Map(scene);
        var file = Path.GetFileName(map.Path);
        if (!map.ObjectLayers.TryGetValue(name, out var objects))
            throw new Portable2DError(layerSpan, $"Tiled map '{file}' has no object layer named '{name}'.");

        var cases = group.Cases;
        var spawns = new List<Spawn>();
        foreach (var obj in objects)
        {
            var where = $"Tiled map '{file}' layer '{name}' object {obj.Id}";
            var named = cases.Select((item, index) => (item, index)).Where(pair => Portable2DTypes.Names(obj.Kind, pair.item.Type)).ToArray();
            if (named.Length != 1)
                throw new Portable2DError(call.Span, $"{where} has kind '{obj.Kind}', which is not {(cases.Count == 1 ? $"the pool's type {cases[0].Type.Name}" : $"a case of the pool's union ({string.Join(", ", cases.Select(item => item.Type.Name))})")}.");
            if (obj.X is < 0 or > MaxCoordinate || obj.Y is < 0 or > MaxCoordinate)
                throw new Portable2DError(call.Span, $"{where} lies at ({obj.X}, {obj.Y}); a spawn's world position runs from 0 to {MaxCoordinate}.");
            var (actorCase, index) = named[0];
            var values = new Dictionary<string, int>(StringComparer.Ordinal);
            var remembered = false;
            foreach (var (property, text) in obj.Properties)
            {
                // The SDK's mark, not a field: a defeated spawn so marked stays defeated when its scene is activated again.
                if (property == RememberedProperty)
                {
                    var (flag, notBool) = Portable2DRomColumns.ScalarValue(where, RememberedProperty, "bool", "bool", text);
                    remembered = notBool is null ? flag != 0
                        : throw new Portable2DError(call.Span, $"{where} has a '{RememberedProperty}' property that is not a bool; make it a bool property, true on a spawn that stays defeated when its scene is activated again.");
                    continue;
                }

                var field = actorCase.Fields.FirstOrDefault(field => field.Name == property)
                    ?? throw new Portable2DError(call.Span, $"{where} sets '{property}', which is not a field of {actorCase.Type.Name}.");
                if (Scalar(field) is not { } scalar)
                    throw new Portable2DError(call.Span, $"{where} sets '{property}', a field of {actorCase.Type.Name} of type {field.Type?.Name}; Tiled properties set integer and bool fields.");
                var (value, error) = Portable2DRomColumns.ScalarValue($"{where} property '{property}'", field.Name, field.Type!.Name, scalar, text);
                values[property] = error is null ? value : throw new Portable2DError(call.Span, error);
            }

            spawns.Add(new Spawn(index, obj.X, obj.Y, obj.Width, obj.Height, values, remembered, obj.Y >> 8));
        }

        // A band is Y / 256, and a spawn's row in it Y % 256. Bands skip spawns only when they lie in more than one, and
        // pay a pass each, and the window's rows decide only in a scene taller than the screen (Axes in actor-spawns.rcs),
        // so on a tall screen, in a scene no taller than the screen, or with every spawn in one band, the layer keeps a
        // single band, band 0, whose scan reads each spawn's Y.
        var screen = analysis.TargetConstant("Viewport", "Height");
        if (screen > BandedScreenRows || scenes.Pixels(scene).Height <= screen || spawns.Select(spawn => spawn.Band).Distinct().Count() < 2)
            spawns = spawns.Select(spawn => spawn with { Band = 0 }).ToList();

        // By band of 256 rows, then in world X order: the scan reads only the bands the window's rows reach, and stops at
        // the first spawn of each past the window.
        var ordered = spawns.OrderBy(spawn => spawn.Band).ThenBy(spawn => spawn.X).ToArray();
        return new Layer(scene, name, group.Layers.Count, group.Layers.Sum(layer => layer.Spawns.Count), ordered);
    }

    private static string? Scalar(SdkPluginSymbol field) =>
        field is { IsArray: false, Type: { Symbol: null } type } && Scalars.Contains(type.Name) ? type.Name : null;

    // The fields from the game Game.Run runs to a place under it, which Game.Run's Loaded point reaches through its game
    // parameter; null for a place outside the game. Main passes the game, so its place is a local, a static field or a
    // field path from one.
    private static IEnumerable<SdkPluginSymbol>? UnderGame(Portable2DGameRun run, Place place) =>
        Portable2DCalls.Argument(run.Call, 0).Path is { } game && game.Root == place.Root
        && place.Fields.Take(game.Fields.Count).SequenceEqual(game.Fields)
            ? place.Fields.Skip(game.Fields.Count)
            : null;

    // The group's ROM columns, layer types, helpers, state and specializations, and its reset under Game.Run.
    private void Document(Group group, Portable2DWorldGuard guard, Portable2DGameRun? game, StringBuilder document, List<string> state)
    {
        var prefix = $"{Prefix}g{group.Index}";
        var spawns = group.Layers.SelectMany(layer => layer.Spawns).ToArray();
        var capacity = group.Capacity.GlobalName;
        // The ranges of the spawn state, one for each layer of one band and two for each of several (actor-spawns.rcs).
        var starts = group.Layers.Select(layer => layer.Starts()).ToArray();
        var ranges = starts.Sum(layer => layer.Bands > 1 ? 2 : 1);
        var counts = $"{capacity}, {Math.Max(1, spawns.Length)}, {ranges}";
        var element = group.Element.GlobalName;
        var pool = $"ActorSlots<{element}, {capacity}>";
        var spawnState = $"{State}.g{group.Index}";
        state.Add($"static ActorSpawns<{counts}> g{group.Index};");

        document.AppendLine(CultureInfo.InvariantCulture, $"// Tiled spawns of the ActorSlots pool {group.Place!.Display}.");
        var x = columns.Word($"{prefix}_x", spawns.Select(spawn => spawn.X).ToArray(), signed: true, "spawn");
        var y = columns.Word($"{prefix}_y", spawns.Select(spawn => spawn.Y).ToArray(), signed: true, "spawn");
        var page = columns.High($"{prefix}_x", spawns.Select(spawn => spawn.X).ToArray(), "spawn");
        var offset = columns.Low($"{prefix}_x", spawns.Select(spawn => spawn.X).ToArray(), "spawn");
        // Each spawn's row in its band, which a layer of several bands reads: the low byte of Y.
        var row = columns.Low($"{prefix}_y", spawns.Select(spawn => spawn.Y).ToArray(), "spawn");
        var layers = new List<(Layer Layer, string Type)>();
        // The window's rows decide only in a scene taller than the playfield (Axes in actor-spawns.rcs, a constant the
        // language folds, as it does the window's height): only such a layer's calls store the window's first row, in a
        // static of the pool type that its WindowY reads, and the language leaves out every branch of another layer
        // that would reach it.
        var windowY = $"{State}.windowY{group.Index}";
        state.Add($"static i16 windowY{group.Index};");
        var spawnY = y.Statements.Length == 0 ? $"=> {y.Expression};" : $"{{ u8 low = 0; u8 high = 0; {y.Statements}return {y.Expression}; }}";
        var range = 1;
        foreach (var layer in group.Layers)
        {
            var (bands, cells, shift, table) = starts[layer.Ordinal];
            var start = columns.Byte($"{prefix}_layer{layer.Ordinal}_start", table, "at", "low");
            var type = $"{prefix}_Layer{layer.Ordinal}";
            var height = scenes.Pixels(layer.Scene).Height;
            document.AppendLine(CultureInfo.InvariantCulture, $$"""
                struct {{type}} : IActorSpawnLayer
                {
                    const u8 Axes = {{height}} > Viewport.Height ? 2 : 1;
                    const u8 Range = {{range}};
                    const u8 Ranges = {{(bands > 1 ? 2 : 1)}};
                    const u8 Bands = {{bands}};
                    const u8 Cells = {{cells}};
                    const u8 Pages = {{1 << shift}};
                    const u8 End = {{layer.First + layer.Spawns.Count}};
                    const i16 MarginX = {{layer.MarginX}};
                    const i16 MarginY = {{layer.MarginY}};
                    u8 Start(u8 at) => {{start.Value}};
                    u8 SpawnPage(u8 spawn) => {{page.Value}};
                    u8 SpawnOffset(u8 spawn) => {{offset.Value}};
                    i16 SpawnY(u8 spawn) {{spawnY}}
                    u8 SpawnRow(u8 spawn) => {{row.Value}};
                    i16 WindowY() => {{windowY}};
                }
                """);
            range += bands > 1 ? 2 : 1;
            state.Add($"static {type} layer{group.Index}_{layer.Ordinal};");
            layers.Add((layer, type));
        }

        // A branch per scene and layer for a window from windowX, width pixels wide, and from windowY, the playfield's
        // height tall. A layer without spawns fills no slot. The window's width plus both of the layer's margins is what
        // Release keeps, and Scan adds the width a byte at a time. Guarding Empty and Place at the call site avoids entering
        // a shared body on frames with nothing to empty or place.
        string Branches(string windowX, string top, string width, string widthPage, string widthOffset) => string.Join(" else ", layers.Select(item =>
        {
            var (layer, type) = item;
            var run = layer.Spawns.Count == 0 ? "" : guard.Guarded(layer.Scene,
                $"if ({type}.Axes > 1) {{ {windowY} = {top}; }} "
                + $"ActorSpawning.Release<{element}, {counts}, {layer.First + 1}, {layer.Spawns.Count}, {type}.Axes, {type}.MarginX, {type}.MarginY, {type}>(ref pool, ref {spawnState}, {State}.layer{group.Index}_{layer.Ordinal}, {windowX}, {width} + 2 * {type}.MarginX); "
                + $"if ({spawnState}.emptying != 0) {{ {prefix}_Empty(ref pool, ref {spawnState}); }} "
                + $"ActorSpawning.Scan<{element}, {counts}, {type}.Range, {type}.Ranges, {type}.Axes, {type}.Bands, {type}.Cells, {type}.Pages, {type}.End, {type}>"
                + $"(ref pool, ref {spawnState}, {State}.layer{group.Index}_{layer.Ordinal}, {windowX}, {widthPage}, {widthOffset}); "
                + $"if ({spawnState}.claimed != 0) {{ {prefix}_Place(ref pool, ref {spawnState}); }}");
            return $"if (scene == {layer.Scene.GlobalName} && layer == {Portable2DRomColumns.Literal(layer.Name)}) {{ {run} }}";
        }));

        PlaceAndEmpty(document, prefix, pool, counts, group, spawns, x, y);
        // SpawnLayer's width is the viewport's, a constant written in place so that the language folds it; a parameter
        // would be a value the language computes at run time.
        document.AppendLine(CultureInfo.InvariantCulture, $"void {LayerPoint}(ref {pool} pool, SceneAsset scene, string layer, i16 cameraX, i16 cameraY) {{ {Branches("cameraX", "cameraY", "Viewport.Width", "Viewport.Width / 256", "Viewport.Width % 256")} }}");
        document.AppendLine(CultureInfo.InvariantCulture, $"void {WindowPoint}(ref {pool} pool, SceneAsset scene, string layer, i16 windowX, i16 windowY, i16 width) {{ {Branches("windowX", "windowY", "width", "(u8)(width >> 8)", "(u8)width")} }}");
        // Marks count only where Game.Run's reset arms the spawns again at an activation: elsewhere a defeat lasts.
        int[] marked = game is null ? [] : spawns.Select((spawn, at) => (spawn, at)).Where(pair => pair.spawn.Remembered).Select(pair => pair.at + 1).ToArray();
        var first = marks;
        marks += marked.Length;
        if (marks > MaxMarks)
            throw new Portable2DError(group.Calls[0].Call.Span, $"the scenes' maps mark {marks} spawns 'remembered', and a program remembers at most {MaxMarks}, one bit each of the RAM its globals share; mark fewer spawns 'remembered' in Tiled.");
        // Each marked spawn's origin (its number plus 1), whose bit, from the pool type's first, the scenes' memory keeps.
        var origins = columns.Byte($"{prefix}_marked", marked.Length == 0 ? [0] : marked, "mark", "origin", declare: true);
        string EachMark(string body) =>
            $"u8 mark = 0; while (mark < {marked.Length}) {{ {origins.Statements}u8 bit = {first} + mark; u8 at = bit >> 3; u8 mask = (u8)(1 << (bit & 7)); {body} mark += 1; }}";
        // Defeating a marked spawn's actor sets the spawn's bit.
        var (defeated, keep) = marked.Length == 0 ? ("", "")
            : ($"u8 defeated = {spawnState}.origin[slot]; ", $"if (defeated != 0) {{ {EachMark($"if ({origins.Expression} == defeated) {{ {MemorySpawns}[at] |= mask; }}")} }} ");
        document.AppendLine(CultureInfo.InvariantCulture, $"void {DefeatPoint}(ref {pool} pool, u8 slot) {{ {defeated}ActorSpawning.Defeat<{counts}>(ref {spawnState}, slot); {keep}}}");
        if (game is null)
            return;

        // An activation empties every slot as Empty and Retire empty one, and returns the spawns to the map: a small
        // spawn state takes the zero value of its every byte, which is the map's state, and a large one runs
        // ActorSpawning.Reset's loops. The capacity may be a named constant, so the language decides between them
        // unless the state is too large with a single slot.
        // A union's value has no field of a case to reach the pool through.
        var place = group.Place!;
        var path = UnderGame(game, place) is { } fields
            ? game.Game.Symbol?.TypeKind == SdkPluginTypeKind.Union
                ? throw new Portable2DError(group.Calls[0].Call.Span, $"Game.Run runs '{game.Game.Name}', a union, so it cannot empty the ActorSlots pool {place.Display} that one of its cases holds when a scene activates; hold the pool in a static field, or run a class or struct that holds the union in a field.")
                : string.Join(".", fields.Select(field => field.Name).Prepend("game"))
            : place.Root is { Kind: SdkPluginSymbolKind.Field, IsStatic: true } ? string.Join(".", place.Fields.Select(field => field.Name).Prepend(place.Root.GlobalName))
            : throw new Portable2DError(group.Calls[0].Call.Span, $"Game.Run cannot reach the ActorSlots pool {place.Display} from the game it runs, so it cannot empty the pool when a scene activates; hold the pool in a field of the game's class, or of a class or struct that one of its fields holds, or in a static field.");
        var stateBytes = Math.Max(1, spawns.Length) + 2 * ranges + 2;
        var loops = $"ActorSpawning.Reset<{counts}>(ref spawns);";
        var resetSpawns = 1 + stateBytes > WrittenOutSpawnState
            ? loops
            : $"if ({capacity} + {stateBytes} <= {WrittenOutSpawnState}) {{ __rs_zero(spawns); }} else {{ {loops} }}";
        // The marked spawns the game defeated stay defeated: their bits make them so again over the map's state.
        var kept = marked.Length == 0 ? "" : EachMark($"if (({MemorySpawns}[at] & mask) != 0) {{ spawns.state[{origins.Expression} - 1] = 4; }}");
        document.AppendLine(CultureInfo.InvariantCulture, $"void {prefix}_Reset(ref {pool} pool, ref ActorSpawns<{counts}> spawns) {{ {ForEachSlot(group, ZeroSlotAt, ZeroSlot)} {resetSpawns} {kept} }}");
        resets.Append(CultureInfo.InvariantCulture, $"{prefix}_Reset(ref {path}, ref {spawnState}); ");
    }

    // The statement that gives pool.slots[slot] the zero value of the pool's type: the compiler's zero form, which the
    // language frontend lowers to one store per field, so a field of a library type, such as a Kinematics piece, is
    // cleared too, and a union slot has its payload bytes and tag stored zero, its first case with every field zero. The
    // zero value must not be active.
    private const string ZeroSlot = "__rs_zero(pool.slots[slot]);";

    // The same for a constant slot index, whose stores address every field directly.
    private static string ZeroSlotAt(int slot) => $"__rs_zero(pool.slots[{slot}]);";

    // The capacity up to which a pool's generated loops over its slots are written out slot by slot.
    private const int UnrolledSlots = 2;

    // The spawn state, N + S + 2 * R + 2 bytes, up to which a world activation stores zero over each of its bytes, as the
    // zero form does, instead of running ActorSpawning.Reset's loops. Each store takes 3 to 4 bytes of code, while the
    // loops take about 100 bytes whatever the state's size, so the stores take less code up to about 24 bytes on NES,
    // where they cost most, and always less CPU; a larger state keeps the loops, whose code does not grow with it.
    private const int WrittenOutSpawnState = 16;

    // Statements for each slot of a pool, written out slot by slot for a capacity of up to UnrolledSlots and a loop over
    // the slots otherwise: only the slots the pool holds, since the language judges every arm and a slot past the
    // capacity is an index outside the pool's arrays.
    private static string ForEachSlot(Group group, Func<int, string> written, string looped) =>
        group.Slots is { } slots && slots <= UnrolledSlots
            ? string.Join(" ", Enumerable.Range(0, slots).Select(written))
            : $"for (u8 slot in 0..{group.Capacity.GlobalName}) {{ {looped} }}";

    // Place builds the actor of each claimed spawn in its slot; Empty empties the slots the release marked (origin 255).
    private void PlaceAndEmpty(StringBuilder document, string prefix, string pool, string counts, Group group, IReadOnlyList<Spawn> spawns, Portable2DRead x, Portable2DRead y)
    {
        var body = new StringBuilder();
        var isUnion = group.Element.Symbol!.TypeKind == SdkPluginTypeKind.Union;
        var kinds = spawns.Select(spawn => spawn.Case).Distinct().OrderBy(index => index).ToArray();
        var kind = kinds.Length > 1 ? columns.Byte($"{prefix}_kind", spawns.Select(spawn => spawn.Case).ToArray(), "spawn", "low") : null;
        for (var k = 0; k < kinds.Length; k++)
        {
            var actorCase = group.Cases[kinds[k]];
            var ofCase = spawns.Where(spawn => spawn.Case == kinds[k]).ToArray();

            // A union slot takes a whole case value, built in a local; a slot of a single type is written in place, field
            // by field, as whole-class element copies are not supported.
            var target = isUnion ? $"actor{k}" : "pool.slots[slot]";
            var statements = new StringBuilder(isUnion ? $"{actorCase.Type.GlobalName} {target}; " : ZeroSlot + " ");
            for (var f = 0; f < actorCase.Fields.Count; f++)
            {
                var field = actorCase.Fields[f];
                if (!ofCase.Any(spawn => spawn.Values.ContainsKey(field.Name)))
                    continue;

                // Spawns of another case never read this column, so they take this case's first value.
                var fallback = ofCase.Select(spawn => spawn.Values.GetValueOrDefault(field.Name)).First();
                var values = spawns.Select(spawn => spawn.Case == kinds[k] ? spawn.Values.GetValueOrDefault(field.Name) : fallback).ToArray();
                var value = columns.Scalar($"{prefix}_c{kinds[k]}_f{f}", Scalar(field)!, values, "spawn", "low", "low", "high");
                statements.Append(CultureInfo.InvariantCulture, $"{value.Statements}{target}.{field.Name} = {value.Expression}; ");
            }

            statements.Append(CultureInfo.InvariantCulture, $"{target}.Spawn(x, y);");
            if (isUnion)
                statements.Append(CultureInfo.InvariantCulture, $" pool.slots[slot] = {target};");
            body.Append(kind is null ? $"        {statements}\n" : $"        {(k == 0 ? "" : "else ")}if (kind == {kinds[k]}) {{ {statements} }}\n");
        }

        var readKind = kind is null ? "" : $"        {kind.Statements}u8 kind = {kind.Expression};\n";
        document.AppendLine(CultureInfo.InvariantCulture, $$"""
            void {{prefix}}_Place(ref {{pool}} pool, ref ActorSpawns<{{counts}}> spawns)
            {
                do
                {
                    u8 low = 0;
                    u8 high = 0;
                    i8 claim = ActorSpawning.TakeClaim<{{counts}}>(ref spawns);
                    u8 slot = (u8)claim;
                    u8 spawn = spawns.origin[slot] - 1;
                    {{x.Statements}}i16 x = {{x.Expression}};
                    {{y.Statements}}i16 y = {{y.Expression}};
            {{readKind}}{{body}}    } while (spawns.claimed != 0);
            }
            """);

        // Up to UnrolledSlots slots each get their own code, which addresses every field directly instead of through a
        // runtime index.
        var empty = ForEachSlot(group,
            slot => $"if (spawns.origin[{slot}] == 255) {{ {ZeroSlotAt(slot)} spawns.origin[{slot}] = 0; }}",
            $"if (spawns.origin[slot] == 255) {{ {ZeroSlot} spawns.origin[slot] = 0; }}");
        document.AppendLine(CultureInfo.InvariantCulture, $$"""
            void {{prefix}}_Empty(ref {{pool}} pool, ref ActorSpawns<{{counts}}> spawns)
            {
                {{empty}}
                spawns.emptying = 0;
            }
            """);
    }

    // A pool type, the calls that fill or defeat a pool of it, the one place they name, its cases and its layers.
    private sealed class Group(int index, SdkPluginTypeReference element, SdkPluginTypeReference capacity)
    {
        public int Index { get; } = index;
        public SdkPluginTypeReference Element { get; } = element;
        public SdkPluginTypeReference Capacity { get; } = capacity;
        public List<Portable2DEdge> Calls { get; } = [];
        public Place? Place { get; set; }
        public IReadOnlyList<ActorCase> Cases { get; set; } = [];
        public List<Layer> Layers { get; } = [];

        public string Display => $"ActorSlots<{Element.Name}, {Value(Capacity)?.ToString(CultureInfo.InvariantCulture) ?? Capacity.Name}>";

        // The capacity's value, a literal or a named constant; null when it is neither.
        public int? Slots => Value(Capacity);

        // The same element type, and the same capacity, a literal or a named constant compared by value.
        public bool Is(SdkPluginTypeReference other, SdkPluginTypeReference otherCapacity) =>
            Portable2DTypes.Same(Element, other) && (Value(Capacity) is { } value ? value == Value(otherCapacity) : Portable2DTypes.Same(Capacity, otherCapacity));

        private static int? Value(SdkPluginTypeReference capacity) =>
            int.TryParse(capacity.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var literal) ? literal
            : capacity.Symbol is { Kind: SdkPluginSymbolKind.Constant, Value: { } constant } ? Convert.ToInt32(constant, CultureInfo.InvariantCulture)
            : null;
    }

    // A storage place: a local, a global or a static field, and the fields from it to the pool.
    private sealed record Place(SdkPluginSymbol Root, IReadOnlyList<SdkPluginSymbol> Fields)
    {
        public string Display => "'" + string.Join(".", Fields.Select(each => each.Name).Prepend(Root.Name)) + "'";

        public bool Same(Place other) => Root == other.Root && Fields.SequenceEqual(other.Fields);
    }

    private sealed record ActorCase(SdkPluginSymbol Type, IReadOnlyList<SdkPluginSymbol> Fields, IReadOnlyList<SdkPluginRun> Spawns);

    // A spawn, with its Tiled object's size and its band of 256 rows (ReadLayer).
    private sealed record Spawn(int Case, int X, int Y, int Width, int Height, IReadOnlyDictionary<string, int> Values, bool Remembered, int Band);

    // A layer's spawns, from the pool type's First-th, by band and then X.
    private sealed record Layer(SdkPluginSymbol Scene, string Name, int Ordinal, int First, IReadOnlyList<Spawn> Spawns)
    {
        // How far past the window its actors stay, on each axis (actor-spawns.rcs, Release): the largest width or height
        // of its Tiled objects, which an actor drawn from its top left corner fills, and at least 16 px.
        public int MarginX => Spawns.Select(spawn => spawn.Width).Append(MinimumMargin).Max();

        public int MarginY => Spawns.Select(spawn => spawn.Height).Append(MinimumMargin).Max();

        // Where the scan of each band starts, by group of pages of X, the band's last entry its end: the first spawn of
        // the band whose page is the group's first or more. A ROM table holds at most 256 bytes, so a group holds
        // 2^shift pages, the fewest that fit; the scan then starts at most a group less one page left of the window.
        // Cells is the entries of a band, its groups of pages and its end.
        public (int Bands, int Cells, int Shift, int[] Starts) Starts()
        {
            var bands = Spawns.Count == 0 ? 1 : Spawns.Max(spawn => spawn.Band) + 1;
            var pages = Spawns.Count == 0 ? 1 : (Spawns.Max(spawn => spawn.X) >> 8) + 1;
            var shift = 0;
            while (bands * (((pages - 1) >> shift) + 2) > 256)
                shift++;
            var groups = ((pages - 1) >> shift) + 1;
            var starts = Enumerable.Range(0, bands).SelectMany(band => Enumerable.Range(0, groups + 1).Select(at =>
                First + Spawns.Count(spawn => spawn.Band < band || (spawn.Band == band && (at == groups || (spawn.X >> 8) < at << shift))))).ToArray();
            return (bands, groups + 1, shift, starts);
        }
    }
}
