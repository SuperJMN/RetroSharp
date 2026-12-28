namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Globalization;
using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// Tiled triggers (#1445, #3020): doors, signs, traps and any other object a game places in a Tiled object layer and
/// programs itself. The game declares one struct per kind of object, conforming to <c>ITrigger</c>
/// (triggers.rcs), with fields Tiled properties set and any of the handlers <c>void OnEnter(ref P player)</c>,
/// <c>void OnExit(ref P player)</c> and <c>void OnInteract(ref P player)</c>, which take one player type: written in the
/// type or taken from an interface it conforms to, as the language's lookup finds them (#3057). Each frame it
/// calls <c>Triggers.Update(ref player, body, interact)</c> once per player, with the body its box is read from.
/// <para>
/// The game analyzer reads, in the program view, the player types of the calls Main reaches, and when the game
/// compiles the objects of every object layer of every declared scene whose Tiled class names a trigger type: per scene
/// and player type (a key), the objects whose type's handlers take that player, in Tiled object id order. It turns each
/// key into data: ROM columns of the objects' edges, type and field values, a literal where every object agrees, and
/// one loop over the objects that tests the player's box and, by a compare on the object's type, calls the one helper
/// of that type and handler, which builds a local of the type from the object's columns and calls the handler. It
/// writes them in a document that specializes <c>__rs_triggers_Update</c>, the point Triggers.Update forwards to, for
/// each player type, with one block per scene, which runs while its scene is active and no activation is pending
/// (<see cref="Portable2DWorldGuard"/>). An asset field takes the declared handle the property names. No dispatch
/// table, delegate or object identity exists; the only RAM is one bit per object whose type has OnEnter or OnExit, in a
/// static field of the document per key, so two calls of one player type share it, which says whether the player was
/// inside; it clears while the key's scene is not active or an activation is pending. Once a handler requests a scene
/// activation the objects after it wait for the next frame.
/// </para>
/// The handlers each call runs are its <see cref="Portable2DTriggerDispatch"/>, which the game analyzer's walk enters at
/// the call, since the view holds no document. An object with a type that names no trigger type is no trigger; the
/// dispatch keeps it, so that the game analyzer warns about it unless a spawn call reads its layer.
/// </summary>
internal sealed class Portable2DTriggers
{
    private const string Point = "__rs_triggers_Update";
    private const string Prefix = "__rs_triggers_";
    private const string State = "__rs_triggers_State";
    private const int MaxCoordinate = short.MaxValue;
    // A column is a ROM table of 1..255 bytes, one per object.
    private const int MaxObjects = 255;
    private static readonly string[] Handlers = ["OnEnter", "OnExit", "OnInteract"];

    private readonly SdkPluginProgramAnalysis analysis;
    private readonly Portable2DViewSymbols sdk;
    private readonly Portable2DRomColumns columns;
    private readonly Portable2DScenes scenes;

    private readonly SdkPluginSymbol? targetType;
    private readonly IReadOnlyList<SdkPluginSymbol> globals;
    private readonly Portable2DReporter reporter;

    private Portable2DTriggers(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DScenes scenes)
    {
        this.analysis = analysis;
        this.sdk = sdk;
        this.scenes = scenes;
        columns = new Portable2DRomColumns(analysis.DeclareRomTable);
        targetType = sdk.Find("TriggerTarget").FirstOrDefault();
        globals = scenes.Globals;
        reporter = new Portable2DReporter(analysis, "Portable2D triggers");
    }

    /// <summary>
    /// Reads the program's Triggers.Update calls, reports what does not fit, and adds the document that runs them; the
    /// dispatch it returns says which handlers each call runs, which objects are no triggers, and whether it reported
    /// an error.
    /// </summary>
    public static Portable2DTriggerDispatch Analyze(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DScenes scenes, SdkPluginRun main, IPortable2DDispatch loaded) =>
        new Portable2DTriggers(analysis, sdk, scenes).Run(main, loaded);

    private Portable2DTriggerDispatch Run(SdkPluginRun main, IPortable2DDispatch loaded)
    {
        var update = sdk.Find("Triggers.Update").ToHashSet();
        var calls = new Portable2DCallWalk(sdk.Frames, loaded).Calls(main, update.Contains);
        if (calls.Count == 0)
            return Portable2DTriggerDispatch.None;

        // What a map's objects get wrong is reported at the first call, which reads them.
        var at = calls.OrderBy(call => call.Span.Path, StringComparer.Ordinal).ThenBy(call => call.Span.Start).First().Span;
        var players = new List<SdkPluginTypeReference>();
        foreach (var call in calls)
            if (call.TypeArguments is [var player, ..] && !players.Any(known => Portable2DTypes.Same(known, player)))
                players.Add(player);

        var types = reporter.Guard(TriggerTypes) ?? [];
        if (reporter.Reported)
            return Portable2DTriggerDispatch.None with { Calls = update, Reported = true };

        var keys = new List<Key>();
        var strays = new List<Portable2DStrayObject>();
        foreach (var scene in scenes.Worlds)
        {
            reporter.Guard(() => ReadScene(scene, types, players, at, keys, strays));
            if (reporter.Reported)
                return Portable2DTriggerDispatch.None with { Calls = update, Reported = true };
        }

        var dispatch = new Portable2DTriggerDispatch(update,
            players.Select(player => new Portable2DTriggerHandlers(player,
                keys.Where(key => Portable2DTypes.Same(key.Player, player)).SelectMany(key => key.Kinds.SelectMany(kind => kind.Handlers)).Distinct().ToArray())).ToArray(),
            strays, at, Reported: false);
        var reached = new Portable2DCallWalk(sdk.Frames, loaded, dispatch).Reached(main);
        var document = new Document(this, new Portable2DWorldGuard(Portable2DScenes.Activates(reached), scenes.Worlds.Count));
        for (var k = 0; k < keys.Count; k++)
            document.Add(k, keys[k]);
        if (document.Text() is { Length: > 0 } text)
            analysis.AddSource("triggers", text);
        return dispatch;
    }

    // The trigger objects of a scene, a key per player type that has some, and the objects with a type that names no
    // trigger type.
    private void ReadScene(SdkPluginSymbol scene, IReadOnlyList<TriggerType> types, IReadOnlyList<SdkPluginTypeReference> players,
        SdkPluginSourceSpan at, List<Key> keys, List<Portable2DStrayObject> strays)
    {
        var map = Map(scene);
        var file = Path.GetFileName(map.Path);
        var objects = new List<TriggerObject>();
        foreach (var (layer, obj) in map.ObjectLayers.SelectMany(layer => layer.Value.Select(obj => (layer.Key, obj))).OrderBy(item => item.obj.Id))
        {
            if (obj.Class.Length == 0)
                continue;
            var where = $"Tiled map '{file}' layer '{layer}' object {obj.Id}";
            if (KindType(types, obj.Class, where, at) is not { } type)
            {
                strays.Add(new Portable2DStrayObject(layer, map.Path, obj.Id,
                    $"{where} has class '{obj.Class}', which is no trigger type of the game ({(types.Count == 0 ? "it declares none" : string.Join(", ", types.Select(each => each.Name)))}), and no SpawnLayer or SpawnWindow reads its layer, so it does nothing; a trigger type is a struct that conforms to ITrigger."));
                continue;
            }

            // Objects whose type has no handler do nothing, so they take no data and no code.
            if (type.Player is null)
                continue;
            objects.Add(Read(scene, at, where, type, obj));
        }

        foreach (var type in objects.Select(obj => obj.Type).Distinct())
            if (!players.Any(player => Portable2DTypes.Same(player, type.Player!)))
                throw new Portable2DError(at, $"{type.Name}.{type.Handlers[0].Function.Name} takes a {type.Player!.Name}, but no Triggers.Update passes one; the calls pass {string.Join(", ", players.Select(player => player.Name))}.");

        foreach (var player in players)
        {
            var active = objects.Where(obj => Portable2DTypes.Same(obj.Type.Player!, player)).ToArray();
            if (active.Length == 0)
                continue;
            if (active.Length > MaxObjects)
                throw new Portable2DError(at, $"Tiled map '{file}' holds {active.Length} trigger objects for {player.Name}; a scene takes at most {MaxObjects}, since each of its columns is a ROM table of at most {MaxObjects} bytes.");
            keys.Add(new Key(scene, player, file, active, active.Select(obj => obj.Type).Distinct().ToArray()));
        }
    }

    // An object of a trigger type, with its box and the values its properties give its type's fields.
    private TriggerObject Read(SdkPluginSymbol scene, SdkPluginSourceSpan at, string where, TriggerType type, Portable2DTiledObject obj)
    {
        if (obj.Width <= 0 || obj.Height <= 0)
            throw new Portable2DError(at, $"{where} has no size; draw a trigger as a rectangle in Tiled, whose box the player enters.");
        if (obj.Rotation != 0)
            throw new Portable2DError(at, $"{where} is rotated by {obj.Rotation.ToString(CultureInfo.InvariantCulture)} degrees; a trigger's box is an unrotated rectangle, so clear its rotation in Tiled.");

        // Tiled writes a tile object's y at its bottom edge.
        var top = obj.IsTile ? obj.Y - obj.Height : obj.Y;
        if (obj.X < 0 || top < 0 || obj.X + obj.Width > MaxCoordinate || top + obj.Height > MaxCoordinate)
            throw new Portable2DError(at, $"{where} spans ({obj.X}, {top}) to ({obj.X + obj.Width}, {top + obj.Height}); a trigger's box lies within world pixels 0 to {MaxCoordinate}.");

        foreach (var name in obj.Properties.Keys.Where(name => type.Fields.All(field => field.Name != name)))
            throw new Portable2DError(at, $"{where} sets '{name}', which is not a field of {type.Name}{FieldList(type)}.");
        var values = new List<FieldValue>();
        foreach (var field in type.Fields)
        {
            if (!obj.Properties.TryGetValue(field.Name, out var text))
                throw new Portable2DError(at, $"{where} does not set '{field.Name}', a field of {type.Name}; give the object a property for each field of its type{FieldList(type)}.");
            values.Add(Value(scene, at, $"{where} property '{field.Name}'", type, field, text));
        }

        return new TriggerObject(type, obj.X, top, obj.Width, obj.Height, values);
    }

    private Portable2DTiledMap Map(SdkPluginSymbol scene) => scenes.Map(scene);

    private static string FieldList(TriggerType type) =>
        type.Fields.Count == 0 ? ", which has none" : $" ({string.Join(", ", type.Fields.Select(field => field.Name))})";

    // The value a property gives a field: a number for an integer or bool field, the named declared handle for an asset
    // field, a scene and a corner for a TriggerTarget.
    private FieldValue Value(SdkPluginSymbol scene, SdkPluginSourceSpan at, string where, TriggerType type, SdkPluginSymbol field, string text)
    {
        var fieldType = field.Type!;
        if (fieldType.Symbol is { } named && named == targetType)
            return Target(scene, at, where, text);
        if (fieldType.Symbol is null && fieldType.Name is "u8" or "i8" or "u16" or "i16" or "bool")
        {
            var (value, error) = Portable2DRomColumns.ScalarValue(where, field.Name, fieldType.Name, fieldType.Name, text);
            return error is null ? new FieldValue(value, null) : throw new Portable2DError(at, error);
        }

        var declared = globals.Where(global => global.Type is { } declaredType && Portable2DTypes.Same(declaredType, fieldType)).ToArray();
        if (declared.Length == 0)
            throw new Portable2DError(at, $"{where}: field '{field.Name}' of {type.Name} is a {fieldType.Name}; Tiled properties set integer, bool and asset fields, and the game declares no {fieldType.Name}.");
        if (declared.FirstOrDefault(global => global.Name == text) is { } handle)
            return new FieldValue(0, handle);
        throw new Portable2DError(at, globals.FirstOrDefault(global => global.Name == text) is { } other
            ? $"{where} is '{text}', a {other.Type?.Name}; field '{field.Name}' is a {fieldType.Name} ({string.Join(", ", declared.Select(global => global.Name))})."
            : $"{where} is '{text}', which is not a declared {fieldType.Name}; field '{field.Name}' takes one of {string.Join(", ", declared.Select(global => global.Name))}.");
    }

    // The object a TriggerTarget property names, written <map>/<object>, or <object> for the trigger's own map: the
    // scene whose map holds it, and the object's top-left corner.
    private FieldValue Target(SdkPluginSymbol own, SdkPluginSourceSpan at, string where, string text)
    {
        var parts = text.Split('/');
        if (parts.Length > 2 || parts.Any(part => part.Trim().Length == 0))
            throw new Portable2DError(at, $"{where} is '{text}', which does not name an object; write <map>/<object>, such as cave/arriba (the map's file name without .tmx and the object's Name in Tiled), or just the object's Name for an object of the same map.");

        var scene = own;
        if (parts.Length == 2)
        {
            var worlds = scenes.Worlds;
            var named = worlds.Where(global => Path.GetFileNameWithoutExtension(Map(global).Path) == parts[0]).ToArray();
            if (named.Length != 1)
                throw new Portable2DError(at, named.Length == 0
                    ? $"{where} is '{text}', but no SceneAsset of the game loads a map named '{parts[0]}'; the maps are {string.Join(", ", worlds.Select(global => Path.GetFileNameWithoutExtension(Map(global).Path)).Distinct())}."
                    : $"{where} is '{text}', but {named.Length} WorldAssets load a map named '{parts[0]}' ({string.Join(", ", named.Select(global => $"{global.Name}: {Path.GetFileName(Map(global).Path)}"))}); give the maps different file names.");
            scene = named[0];
        }

        var wanted = parts[^1];
        var layers = Map(scene).ObjectLayers;
        var file = Path.GetFileName(Map(scene).Path);
        var found = layers.SelectMany(layer => layer.Value.Select(obj => (Layer: layer.Key, Object: obj))).Where(item => item.Object.Name == wanted).ToArray();
        if (found.Length == 0)
        {
            var names = layers.SelectMany(layer => layer.Value).Select(obj => obj.Name).Where(name => name.Length != 0).Distinct().Take(8).ToArray();
            throw new Portable2DError(at, $"{where} is '{text}', but Tiled map '{file}' has no object named '{wanted}'; set the Name field of the object in Tiled{(names.Length == 0 ? ", none of its objects has one" : $" (its named objects: {string.Join(", ", names)})")}.");
        }

        if (found.Length > 1)
            throw new Portable2DError(at, $"{where} is '{text}', but Tiled map '{file}' has {found.Length} objects named '{wanted}' ({string.Join(", ", found.Select(item => $"layer '{item.Layer}' object {item.Object.Id}"))}); give each object a Name of its own.");

        var (targetLayer, target) = found[0];
        var top = target.IsTile ? target.Y - target.Height : target.Y;
        if (target.X < 0 || top < 0 || target.X > MaxCoordinate || top > MaxCoordinate)
            throw new Portable2DError(at, $"{where} is '{text}', the object at ({target.X}, {top}) of layer '{targetLayer}' of '{file}'; a target lies within world pixels 0 to {MaxCoordinate}.");
        return new FieldValue(target.X, scene, top);
    }

    // The trigger type a type names, by its name or its qualified name; null for none.
    private static TriggerType? KindType(IReadOnlyList<TriggerType> types, string kind, string where, SdkPluginSourceSpan at)
    {
        var named = types.Where(type => Portable2DTypes.Names(kind, type.Symbol)).ToArray();
        return named.Length switch
        {
            0 => null,
            1 => named[0],
            _ => throw new Portable2DError(at, $"{where} has class '{kind}', which names {named.Length} trigger types ({string.Join(", ", named.Select(type => type.Symbol.QualifiedName))}); give the type's namespace too."),
        };
    }

    // The class and struct types that conform to the SDK's ITrigger, with the fields Tiled sets, their handlers and the
    // player those take. A function that assigns one of its type's fields through its receiver, a method of the type or
    // one a handler reaches, a struct's receiver function included, is reported: the SDK builds the object from its Tiled
    // properties each time it calls a handler, so the change would be lost. A union is no trigger type: no Tiled object
    // says which of its cases it is.
    private IReadOnlyList<TriggerType> TriggerTypes()
    {
        var trigger = sdk.Find("ITrigger").ToHashSet();
        var types = new List<TriggerType>();
        foreach (var type in sdk.View.Declarations.Where(declaration =>
                     declaration.TypeKind is SdkPluginTypeKind.Struct && Portable2DTypes.Conforms(declaration, trigger)))
        {
            var fields = type.Members.Where(member => member is { Kind: SdkPluginSymbolKind.Field, IsStatic: false, IsArray: false }).ToArray();

            // Each handler is the run a call through a value of the type enters, written or taken from an interface.
            var handlers = Handlers.SelectMany(name => sdk.View.RunsNamed(type, name)).ToArray();
            foreach (var handler in handlers.Select(handler => handler.Function).Where(handler => handler.IsStatic || handler.Parameters is not [{ IsReceiver: true }, { IsRef: true, Type: not null }] || handler.Type is not (null or { Name: "void" })))
                throw new Portable2DError(handler.Span!, $"{type.Name}.{handler.Name} is a trigger handler, declared as void {handler.Name}(ref Player player): it takes the player Triggers.Update passes, by reference, and returns nothing.");
            foreach (var handler in handlers.Skip(1).Where(handler => !Portable2DTypes.Same(PlayerOf(handler), PlayerOf(handlers[0]))))
                throw new Portable2DError(handler.Function.Span!, $"{type.Name}.{handler.Function.Name} takes a {PlayerOf(handler).Name}, but {type.Name}.{handlers[0].Function.Name} takes a {PlayerOf(handlers[0]).Name}; the handlers of a trigger type take one player.");

            var methods = type.Members.Where(member => member.Kind == SdkPluginSymbolKind.Function).Select(method => (Function: method, method.Body))
                .Concat(new Portable2DCallWalk(sdk.Frames).Runs(handlers).Select(run => (Function: run.Function, run.Body)));
            foreach (var (method, body) in methods.Where(method => method.Body is not null))
                foreach (var write in Portable2DViewSymbols.Flows(body!).Select(flow => (flow.Write, flow.Span)))
                    if (write.Write is { Root: { IsReceiver: true } root, Fields: [var field, ..] } && method.Parameters is [var receiver, ..] && root == receiver && fields.Contains(field))
                        throw new Portable2DError(write.Span ?? method.Span!, $"{type.Name}.{method.Name} assigns '{field.Name}', a field of the trigger type {type.Name}; a trigger's fields hold its Tiled properties, which the SDK sets again each time it calls a handler, so they are read-only. Keep what a handler changes in the player (ref Player player) or the game.");

            // The game's own type of the SDK's name wins, as in C#, where a field needs the SDK's.
            foreach (var field in fields.Where(field => field.Type?.Symbol is { Package: null, Name: "TriggerTarget" } && targetType is not null))
                throw new Portable2DError(field.Type!.Symbol!.Span!, $"Cannot declare '{Keyword(field.Type.Symbol!)} TriggerTarget': RetroSharp.Portable2D declares 'TriggerTarget', which trigger field {type.Name}.{field.Name} needs; choose another name.");
            types.Add(new TriggerType(type, fields, handlers));
        }

        return types;
    }

    // The type of the player a handler takes.
    private static SdkPluginTypeReference PlayerOf(SdkPluginRun handler) => handler.Function.Parameters[1].Type!;

    private static string Keyword(SdkPluginSymbol type) => type.TypeKind switch
    {
        SdkPluginTypeKind.Struct => "struct",
        SdkPluginTypeKind.Enum => "enum",
        SdkPluginTypeKind.Union => "union",
        SdkPluginTypeKind.Interface => "interface",
        SdkPluginTypeKind.StaticClass => "static class",
        _ => "type",
    };

    // The document: per player type, the point's specialization with a block per scene, then the helpers and the state.
    private sealed class Document(Portable2DTriggers owner, Portable2DWorldGuard guard)
    {
        private readonly bool activates = guard.Activates;

        private readonly List<(SdkPluginTypeReference Player, List<string> Blocks)> points = [];
        private readonly StringBuilder helpers = new();
        private readonly List<string> state = [];

        public void Add(int k, Key key)
        {
            var prefix = $"{Prefix}{k}";
            var kinds = key.Kinds;
            var active = key.Active;
            int Kind(TriggerObject obj) => Array.IndexOf(kinds, obj.Type);
            bool Stateful(TriggerType type) => type.Handlers.Any(handler => handler.Function.Name is "OnEnter" or "OnExit");
            var columns = owner.columns;

            // The box test reads one edge and compares it before it reads the next, so an object the player is
            // nowhere near costs one read and one compare. An edge is two byte columns, its high byte biased by 128
            // as the player's edges are (Text), so that its high bytes compare unsigned in the order of the signed
            // words and its low bytes are read only when the high ones are equal.
            var tests = new[]
            {
                ("x0", active.Select(obj => obj.X), "right", '>'), ("x1", active.Select(obj => obj.X + obj.Width), "left", '<'),
                ("y0", active.Select(obj => obj.Y), "bottom", '>'), ("y1", active.Select(obj => obj.Y + obj.Height), "top", '<'),
            };
            var box = string.Join(" && ", tests.Select(test =>
            {
                var (name, values, edge, compare) = test;
                var high = columns.Byte($"{prefix}_{name}1", values.Select(value => (value >> 8) ^ 0x80).ToArray(), "o", $"{name}h").Value;
                var low = columns.Byte($"{prefix}_{name}0", values.Select(value => value & 0xFF).ToArray(), "o", $"{name}l").Value;
                return $"({edge}High {compare} {high} || ({edge}High == {high} && {edge}Low {compare} {low}))";
            }));

            var body = new StringBuilder();

            // When a type has OnEnter or OnExit, one bit per object in the key's static array, bit o % 8 of byte
            // o / 8, which the loop walks with a mask, so no table says where an object's bit is. The bits clear while
            // the scene is not active or an activation is pending, so a player who comes back starts outside every
            // object.
            var stateful = kinds.Any(Stateful);
            var bits = $"{State}.inside{k}";
            var bytes = (active.Length + 7) / 8;
            var clear = stateful ? string.Concat(Enumerable.Range(0, bytes).Select(index => $"{bits}[{index}] = 0; ")) : "";
            var walk = "";

            // An object's type is read only where a handler is called. Once a handler requests a scene activation,
            // the bits clear and the loop ends: the objects after it, and this object's OnInteract after its OnEnter,
            // wait for the next frame. That clear runs once an activation, so it is a loop, where the clear of each
            // frame the scene is not active is written out.
            var kind = columns.Byte($"{prefix}_kind", active.Select(Kind).ToArray(), "o", "kind", declare: true);
            var leave = !stateful ? "" : $"u8 b = 0; while (b < {bytes}) {{ {bits}[b] = 0; b += 1; }} ";
            string Call(string handler) =>
                kinds.Any(type => type.Has(handler))
                    ? $"{kind.Statements}{Dispatch(prefix, kinds, handler)} {(activates ? $"if (Scene.IsActivating()) {{ {leave}break; }} " : "")}"
                    : "";
            var interact = kinds.Any(type => type.Has("OnInteract")) ? $"if (interact) {{ {Call("OnInteract")}}} " : "";
            if (stateful)
            {
                var element = bytes == 1 ? $"{bits}[0]" : $"{bits}[slot]";
                body.Append(CultureInfo.InvariantCulture, $"if ({box}) {{ if (({element} & mask) == 0) {{ {element} = (u8)({element} | mask); {Call("OnEnter")}}} {interact}}} ")
                    .Append(CultureInfo.InvariantCulture, $"else if (({element} & mask) != 0) {{ {element} = (u8)({element} & (255 - mask)); {Call("OnExit")}}} ")
                    .Append(bytes == 1 ? "mask = (u8)(mask << 1); " : "mask = (u8)(mask << 1); if (mask == 0) { mask = 1; slot += 1; } ");
                walk = bytes == 1 ? "u8 mask = 1; " : "u8 mask = 1; u8 slot = 0; ";
                state.Add($"static u8 inside{k}[{bytes}];");
            }
            else
            {
                body.Append(CultureInfo.InvariantCulture, $"if ({box}) {{ {interact}}} ");
            }

            for (var index = 0; index < kinds.Length; index++)
                foreach (var handler in kinds[index].Handlers)
                    Helper(prefix, key.Player, kinds[index], handler.Function.Name, active, Kind, index);

            // The loop runs while the key's scene may run, and the bits clear while it may not.
            var loop = $"{walk}for (u8 o in 0..{active.Length}) {{ {body}}}";
            var run = guard.Guarded(key.Scene, loop, clear);

            var block = $$"""
                    // Tiled triggers of '{{key.File}}' for {{key.Player.Name}}: {{active.Length}} objects.
                    {{run}}
                """;
            var point = points.FirstOrDefault(each => Portable2DTypes.Same(each.Player, key.Player));
            if (point.Blocks is null)
                points.Add(point = (key.Player, []));
            point.Blocks.Add(block);
        }

        public string Text()
        {
            if (points.Count == 0)
                return "";
            var text = new StringBuilder();
            if (state.Count != 0)
                text.AppendLine(CultureInfo.InvariantCulture, $"static class {State} {{ {string.Join(" ", state)} }}");
            foreach (var (player, blocks) in points)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"void {Point}(ref {player.GlobalName} player, i16 x, i16 y, i16 width, i16 height, bool interact)");
                text.AppendLine("{");
                text.AppendLine("    i16 right = x + width;");
                text.AppendLine("    i16 bottom = y + height;");
                // Each edge's high byte biased by 128, and its low byte, which the objects' edges compare with.
                foreach (var (edge, value) in new[] { ("left", "x"), ("top", "y"), ("right", "right"), ("bottom", "bottom") })
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"    u8 {edge}High = (u8)(((u16){value} >> 8) ^ 128);");
                    text.AppendLine(CultureInfo.InvariantCulture, $"    u8 {edge}Low = (u8){value};");
                }
                text.AppendLine(string.Join(Environment.NewLine, blocks));
                text.AppendLine("}");
            }

            text.Append(helpers);
            return text.ToString();
        }

        // The call of the helper of the object's type for the handler, by compares on its type.
        private static string Dispatch(string prefix, IReadOnlyList<TriggerType> kinds, string handler)
        {
            var handling = Enumerable.Range(0, kinds.Count).Where(index => kinds[index].Has(handler)).ToArray();
            if (kinds.Count == 1)
                return $"{HelperName(prefix, 0, handler)}(ref player, o);";
            return string.Join(" else ", handling.Select(index => $"if (kind == {index}) {{ {HelperName(prefix, index, handler)}(ref player, o); }}"));
        }

        private static string HelperName(string prefix, int index, string handler) => $"{prefix}_k{index}_{handler}";

        // The one helper of a type and handler: it builds a local of the type from the columns of object o and calls the
        // handler on it.
        private void Helper(string prefix, SdkPluginTypeReference player, TriggerType type, string handler, IReadOnlyList<TriggerObject> active, Func<TriggerObject, int> kind, int index)
        {
            var columns = owner.columns;
            const string local = "trigger";
            var body = new StringBuilder($"{type.Symbol.GlobalName} {local}; ");
            var ofType = active.Where(obj => obj.Type == type).ToArray();
            for (var f = 0; f < type.Fields.Count; f++)
            {
                var field = type.Fields[f];
                // The objects of another type never read this column, so they take this type's first value.
                var fallback = ofType[0].Values[f];
                var values = active.Select(obj => kind(obj) == index ? obj.Values[f] : fallback).ToArray();
                var column = $"{prefix}_c{index}_f{f}";
                var target = $"{local}.{field.Name}";
                if (values[0].Handle is not null)
                {
                    // A TriggerTarget is a scene handle and a position; any other asset field is the handle alone.
                    var place = field.Type!.Symbol == owner.targetType;
                    Handle(body, column, place ? $"{target}.scene" : target, values, ofType.Select(obj => obj.Values[f].Handle!), $"f{f}");
                    if (place)
                        foreach (var (axis, number) in new[] { ("x", values.Select(value => value.Number).ToArray()), ("y", values.Select(value => value.Y).ToArray()) })
                        {
                            var position = columns.Word($"{column}_{axis}", number, signed: true, "o", $"f{f}{axis}l", $"f{f}{axis}h", declare: true);
                            body.Append(CultureInfo.InvariantCulture, $"{position.Statements}{target}.{axis} = {position.Expression}; ");
                        }

                    continue;
                }

                var numbers = values.Select(value => value.Number).ToArray();
                var read = columns.Scalar(column, field.Type!.Name, numbers, "o", $"f{f}", $"f{f}l", $"f{f}h", declare: true);
                body.Append(CultureInfo.InvariantCulture, $"{read.Statements}{target} = {read.Expression}; ");
            }

            body.Append(CultureInfo.InvariantCulture, $"{local}.{handler}(ref p);");
            helpers.AppendLine(CultureInfo.InvariantCulture, $"void {HelperName(prefix, index, handler)}(ref {player.GlobalName} p, u8 o) {{ {body} }}");
        }

        // Assigns to the target the declared handle that the object's column selects among the handles the key names
        // for the field, by compares on the column.
        private void Handle(StringBuilder body, string column, string target, FieldValue[] values, IEnumerable<SdkPluginSymbol> ofType, string local)
        {
            var handles = ofType.Distinct().ToArray();
            var code = owner.columns.Byte(column, values.Select(value => Array.IndexOf(handles, value.Handle)).ToArray(), "o", local, declare: true);
            var chain = $"{target} = {handles[^1].GlobalName};";
            for (var h = handles.Length - 2; h >= 0; h--)
                chain = $"if ({code.Expression} == {h}) {{ {target} = {handles[h].GlobalName}; }} else {{ {chain} }}";
            body.Append(CultureInfo.InvariantCulture, $"{code.Statements}{chain} ");
        }
    }

    /// <summary>
    /// A scene and a player type, with the scene's map file, its trigger objects whose handlers take that player and
    /// their types: the calls of one player type share whether the player is inside each object.
    /// </summary>
    private sealed record Key(SdkPluginSymbol Scene, SdkPluginTypeReference Player, string File, TriggerObject[] Active, TriggerType[] Kinds);

    private sealed record TriggerType(SdkPluginSymbol Symbol, IReadOnlyList<SdkPluginSymbol> Fields, IReadOnlyList<SdkPluginRun> Handlers)
    {
        public string Name => Symbol.Name;

        /// <summary>The player its handlers take, null when it has none.</summary>
        public SdkPluginTypeReference? Player => Handlers.Count == 0 ? null : PlayerOf(Handlers[0]);

        public bool Has(string handler) => Handlers.Any(each => each.Function.Name == handler);
    }

    // A field's value for one object: a number, or the declared handle of an asset field, with a TriggerTarget's y.
    private sealed record FieldValue(int Number, SdkPluginSymbol? Handle, int Y = 0);

    // An object with its box's top-left corner and size in world pixels.
    private sealed record TriggerObject(TriggerType Type, int X, int Y, int Width, int Height, IReadOnlyList<FieldValue> Values);
}

/// <summary>The handlers the Triggers.Update calls with one player type run, in every scene.</summary>
internal sealed record Portable2DTriggerHandlers(SdkPluginTypeReference Player, IReadOnlyList<SdkPluginRun> Handlers);

/// <summary>
/// An object of a map's object layer whose class names no trigger type, and the warning that says it does nothing,
/// which the game analyzer gives unless a spawn call reads its layer in a scene that loads the map.
/// </summary>
internal sealed record Portable2DStrayObject(string Layer, string Map, int Id, string Message);

/// <summary>
/// What the Triggers.Update calls run through the triggers document: at a call under a player type, every handler that
/// takes it, each with the call's player argument for its player parameter, by ref. It keeps the objects that are no
/// triggers, to warn about at the first call (<see cref="At"/>), and whether the generator reported an error.
/// </summary>
internal sealed record Portable2DTriggerDispatch(
    IReadOnlySet<SdkPluginSymbol> Calls,
    IReadOnlyList<Portable2DTriggerHandlers> Players,
    IReadOnlyList<Portable2DStrayObject> Strays,
    SdkPluginSourceSpan? At,
    bool Reported) : IPortable2DDispatch
{
    public static Portable2DTriggerDispatch None { get; } = new(new HashSet<SdkPluginSymbol>(), [], [], null, Reported: false);

    public IEnumerable<Portable2DDispatched> Dispatched(SdkPluginCall call)
    {
        if (call.Target is not { } target || !Calls.Contains(target) || call.TypeArguments is not [var player, ..]
            || Players.FirstOrDefault(each => Portable2DTypes.Same(each.Player, player)) is not { } handlers)
            return [];
        var argument = Portable2DCalls.Argument(call, 0);
        return handlers.Handlers.Select(handler => new Portable2DDispatched(handler,
            new Dictionary<SdkPluginSymbol, SdkPluginArgument> { [handler.Function.Parameters[1]] = argument }));
    }

    /// <summary>
    /// Warns, at the first call, about each object that is no trigger and lies in a layer that no spawn call
    /// (<paramref name="spawns"/>) reads in a scene that loads its map; an object of a map that two scenes load is
    /// warned about once.
    /// </summary>
    public void Warn(SdkPluginProgramAnalysis analysis, Portable2DScenes scenes, IReadOnlyList<Portable2DLayerKey> spawns)
    {
        foreach (var stray in Strays.Where(stray => !spawns.Any(key => key.Layer == stray.Layer && scenes.Map(key.Scene).Path == stray.Map))
                     .DistinctBy(stray => (stray.Map, stray.Layer, stray.Id)))
            analysis.Warn(At!, $"Portable2D triggers: {stray.Message}");
    }
}
