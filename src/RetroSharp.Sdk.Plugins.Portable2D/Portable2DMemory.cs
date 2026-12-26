namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Globalization;
using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The scenes' memory (#3329, #3480, #4074), part of the game analyzer: the cells a scene keeps as the game last left
/// them when it is activated again, those whose tile the tileset marks with the bool Tiled property <c>remembered</c>,
/// as Scene.SetTile last drew them or Scene.Collect took them (including a collectible Scene.SetTile drew and
/// Scene.Collect then replaced). A program that activates scenes, and changes tiles or collects the collectibles of
/// such a cell, and declares a scene with one gets the <c>memory</c> document: one byte per remembered cell of every
/// declared scene (only its collectibles' in a program that changes no tile), in a static array: 0 while the cell shows
/// its authored tile, the number of the tile its current change holds plus 1, or <see cref="Collected"/> plus the
/// number of its kind once the game took an authored collectible there; and ROM columns of each cell's tile column and
/// row and of its kind's number, the cells of each scene in a run of their own, scene after scene in declaration order.
/// It specializes the SDK's extension points (scene.rcs): nothing runs when Scene.SetTile or Scene.Collect changes a
/// cell; instead, each scene request and Save.Store read the active scene's remembered cells from where the target
/// already keeps them, its change list (through world_tile_change) and its collectible bits (through
/// world_tile_kind_scan); Scene.Forget empties the array and snapshots the active scene's live non-zero cells with the
/// <see cref="Forgotten"/> bit, so the next request or store ignores them unless they change again; Save.Load reads the
/// array back, clears any <see cref="Forgotten"/> cells to 0, and sets a flag so the next scene request skips recording
/// the pre-load scene; and the restore puts the active scene's kept changes and collections back after its commit, each
/// through world_set_tile with its run-time number, or world_collect of the cell with its kind, and vblank_cell_flush,
/// which draws it at once, while the display is still held off. The memory also holds a bit for each Tiled spawn marked
/// <c>remembered</c> (#3707), which <see cref="Portable2DSpawns"/> sets when the game defeats it and reads when Game.Run
/// arms the spawns again at an activation, after the cells' bytes: Scene.Forget clears them and a save holds them with
/// the cells, and a program with such spawns gets the document for them alone. The kinds it remembers are those of the
/// Scene.Collect calls the program makes, read from each call's kind argument (<see cref="CollectedKinds"/>), since the
/// restore's collect names each. Game.Run runs it first in the work at the commit (<see cref="Portable2DSceneLoaded"/>),
/// so the change list and the collectibles hold the remembered cells before OnSceneLoaded reads the scene or changes it;
/// a program's own loop runs it in Scene.AdvanceActivation once it answers the commit. In a program that follows a
/// target its follow holds the display and shows it once its settle has built the picture, the restored cells with it;
/// otherwise the document holds the display before each scene request (world_hold, once) and shows it after the restore.
/// A program without the document keeps the SDK's defaults, which are Scene.AdvanceActivation's own body and nothing
/// else, so its build is unchanged. A memory that keeps cells is published for tools, each byte with the cell it stands
/// for and the tile each of its values shows (<see cref="Published"/>, #4307).
/// </summary>
internal static class Portable2DMemory
{
    private const string State = "__rs_scene_Memory";
    private const string Restore = "__rs_scene_Restore";

    /// <summary>The memory's state type, whose static field the build report lists as the scenes' memory.</summary>
    public const string StateType = State + "Cells";

    /// <summary>The memory's bytes of the bits of the spawns marked 'remembered', from the first spawn's.</summary>
    public const string SpawnBits = State + ".kept.spawns";

    // A cell keeps its tile in a byte of the RAM a program's globals share, up to 248 bytes on the NES and 224 on the others,
    // of which games use 85 to 188: at most 64 leaves most of it to the game on every target.
    private const int MaxCells = 64;

    // Bit 6 (Forgotten) marks a cell's live state snapshotted when Scene.Forget ran, disjoint from tile numbers plus 1
    // (1..32, WorldTileChanges.MaxTiles) and taken collectibles (Collected + kind number, 128..159). NoKind numbers a
    // kept cell that is no collectible.
    private const int Forgotten = 64;
    private const int Collected = 128;
    private const int NoKind = 255;

    /// <summary>
    /// Adds the document for a program that needs it and answers the restore's call for the work at a commit of a game
    /// Game.Run runs, empty without the document or without remembered cells: <paramref name="follows"/> says whether a
    /// follow holds the display, <paramref name="ownLoop"/> whether the program runs its own loop, and
    /// <paramref name="marks"/> how many spawns marked 'remembered' its pools keep defeated (<see cref="Portable2DSpawns"/>).
    /// </summary>
    public static string Analyze(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DScenes scenes, Portable2DCallWalk walk, SdkPluginRun main, IReadOnlySet<SdkPluginSymbol> reached, bool follows, bool ownLoop, int marks)
    {
        if (!Portable2DScenes.Activates(reached))
            return "";
        var spawnBytes = (marks + 7) / 8;

        // A program that changes tiles keeps every remembered cell; one that collects keeps those of the kinds it collects.
        var sets = reached.Any(function => function.IntrinsicId == Portable2DPlugin.WorldSetTileOperationId);
        var (members, unread) = CollectedKinds(sdk, walk, main);
        if (unread is { } at && scenes.Worlds.SelectMany(scene => scenes.Map(scene).Remembered).Any(cell => cell.CollectedKind is not null))
        {
            analysis.Report(at,
                "Portable2D scene memory: the scenes' maps mark collectibles 'remembered', and the kind this Scene.Collect takes is a number, not a TileKind member written in the call or passed down to it, so the build cannot tell which remembered collectibles it takes; write the member, such as TileKind.Coin.");
            return "";
        }

        // A program that neither changes tiles nor collects remembers no cell, and reads no map for it.
        var kinds = new Dictionary<string, SdkPluginSymbol>(StringComparer.Ordinal);
        foreach (var member in members)
            kinds.TryAdd(member.Name, member);
        bool Kept(Portable2DTiledCell cell) => sets || cell.CollectedKind is { } kind && kinds.ContainsKey(kind);
        var kept = !sets && kinds.Count == 0 ? [] : scenes.Worlds.Select(scene => (Scene: scene, Cells: scenes.Map(scene).Remembered.Where(Kept).ToArray(), Map: scenes.Map(scene)))
            .Where(scene => scene.Cells.Length != 0).ToArray();
        if (kept.Length == 0 && spawnBytes == 0)
            return "";
        var all = kept.SelectMany(scene => scene.Cells).ToArray();
        var cells = all.Length;
        if (cells > MaxCells)
        {
            analysis.Report(kept[^1].Scene.Span!,
                $"Portable2D scene memory: the scenes' maps mark {cells} remembered cells ({string.Join(", ", kept.Select(scene => $"{scene.Scene.Name} {scene.Cells.Length}"))}), and a program remembers at most {MaxCells}, one byte each of the RAM its globals share; mark fewer tiles 'remembered' in Tiled.");
            return "";
        }

        // The spawns' bits alone: no cell to change, restore or record, only the bytes Scene.Forget clears and a save holds.
        var forgetSpawns = string.Concat(Enumerable.Range(0, spawnBytes).Select(at => $"{SpawnBits}[{at}] = 0; "));
        if (cells == 0)
        {
            AddDocument(analysis, cells, spawnBytes, follows: true, "", "", $"void __rs_scene_Forget() {{ {forgetSpawns}}}\n");
            return "";
        }

        // The kinds of the kept collectibles, numbered in a column: a taken cell's byte is Collected plus its number.
        var names = all.Select(cell => cell.CollectedKind).OfType<string>().Where(kinds.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
        var collected = names.Select(kind => kinds[kind].GlobalName).ToArray();
        var columns = new Portable2DRomColumns(analysis.DeclareRomTable);
        // Words: a scene SetTile does not change may be wider or taller than 255 tiles; its cells' high bytes cost no ROM
        // when every one is zero.
        var column = columns.Word("__rs_scene_memory_column", all.Select(cell => cell.Column).ToArray(), signed: false, "i", "column", "columnHigh", declare: true);
        var row = columns.Word("__rs_scene_memory_row", all.Select(cell => cell.Row).ToArray(), signed: false, "i", "row", "rowHigh", declare: true);
        var kind = columns.Byte("__rs_scene_memory_kind", all.Select(cell => cell.CollectedKind is { } name && kinds.ContainsKey(name) ? names.IndexOf(name) : NoKind).ToArray(), "i", "kind", declare: true);
        var isActive = sdk.Find("Scene.IsActive").Single().GlobalName;

        // The active scene's run of cells and its tiles' shifts, a choice by Scene.IsActive in declaration order; a scene
        // with no remembered cell leaves an empty run. Shifts shared by every kept scene stay constants so no loop holds
        // locals for them or runs a variable shift.
        var sameWidth = kept.Select(scene => scene.Map.TileWidth).Distinct().Count() == 1;
        var sameHeight = kept.Select(scene => scene.Map.TileHeight).Distinct().Count() == 1;
        var shiftX = sameWidth ? Shift(kept[0].Map.TileWidth).ToString(CultureInfo.InvariantCulture) : "shiftX";
        var shiftY = sameHeight ? Shift(kept[0].Map.TileHeight).ToString(CultureInfo.InvariantCulture) : "shiftY";
        var choice = new StringBuilder("u8 i = 0; u8 end = 0; ");
        if (!sameWidth) choice.Append("u8 shiftX = 0; ");
        if (!sameHeight) choice.Append("u8 shiftY = 0; ");
        var start = 0;
        foreach (var (scene, sceneCells, map) in kept)
        {
            var end = start + sceneCells.Length;
            choice.Append(CultureInfo.InvariantCulture,
                $"{(start == 0 ? "" : "else ")}if ({isActive}({scene.GlobalName})) {{ i = {start}; end = {end}; "
                + $"{(sameWidth ? "" : $"shiftX = {Shift(map.TileWidth)}; ")}{(sameHeight ? "" : $"shiftY = {Shift(map.TileHeight)}; ")}}} ");
            start = end;
        }

        // A cell's top-left world pixel, from its tile column and row.
        var place = $"{column.Statements}{row.Statements}i16 x = (i16){column.Expression} << {shiftX}; i16 y = (i16){row.Expression} << {shiftY}; ";
        var text = new StringBuilder();

        // One read path for every remembered cell of the active scene (#4074): its entry in the target's change list
        // (tile + 1, or 0) when the program changes tiles, else its collectible bit through kind scan when it is a kept
        // authored collectible. Scene.SetTile and Scene.Collect run without any memory wrapper.
        var readTile = sets ? $"{place}u8 live = portable2d_world_tile_change(x, y); " : "u8 live = 0; ";
        var readCollected = collected.Length == 0 ? "" :
            $"{kind.Statements}if ({(sets ? "live == 0 && " : "")}{kind.Expression} != {NoKind}) {{ {(sets ? "" : place)}i16 read = (u8)portable2d_world_tile_kind_scan(x, y, 1, 1); "
            + $"if ({string.Join(" || ", collected.Select((member, number) => $"({kind.Expression} == {number} && read != (i16){member})"))}) {{ live = (u8)({Collected} + {kind.Expression}); }} }} ";
        string Scan(string update) =>
            $"{choice}while (i < end) {{ {readTile}{readCollected}{update}i += 1; }} ";
        var leaveBody = Scan(
            $"u8 cur = {State}.kept.tiles[i]; "
            + $"if ((cur & {Forgotten}) != 0) {{ if (cur != (u8)(live | {Forgotten})) {{ {State}.kept.tiles[i] = live; }} else {{ {State}.kept.tiles[i] = 0; }} }} "
            + $"else {{ {State}.kept.tiles[i] = live; }} ");
        var storeBody = Scan(
            $"u8 cur = {State}.kept.tiles[i]; "
            + $"if ((cur & {Forgotten}) == 0 || cur != (u8)(live | {Forgotten})) {{ {State}.kept.tiles[i] = live; }} ");
        var forgetBody = Scan(
            $"if (live != 0) {{ {State}.kept.tiles[i] = (u8)(live | {Forgotten}); }} ");

        var record = $"if (!portable2d_world_is_activating()) {{ if ({State}.loaded) {{ {State}.loaded = false; }} else {{ {leaveBody}}} }} ";
        var hold = follows ? "" : $"if (!{State}.held) {{ {State}.held = true; portable2d_world_hold(); }} ";
        text.AppendLine(CultureInfo.InvariantCulture, $"void __rs_scene_Hold() {{ {record}{hold}}}");

        // The restore: a kept tile back into the change list, or a kept collectible taken again, each drawn at once.
        var restoreTile = "i16 tile = (i16)kept - 1; if (portable2d_world_set_tile(x, y, tile) != 0) { portable2d_cell_flush(); }";
        var restoreCollected = string.Concat(collected.Select((member, number) =>
            $"if (kept == {Collected + number}) {{ if (portable2d_world_collect(x, y, 1, 1, {member}) != 0) {{ portable2d_cell_flush(); }} }}"));
        var restoreCell = (sets, collected.Length != 0) switch
        {
            (true, true) => $"if (kept < {Forgotten}) {{ {restoreTile} }} {restoreCollected}",
            (true, false) => restoreTile,
            _ => restoreCollected,
        };
        var bounds = sets ? $"{sdk.Find("ChangedBox.Refresh").Single().GlobalName}(); " : "";
        text.AppendLine(
            $"void {Restore}() {{ {State}.loaded = false; {choice}"
            + $"while (i < end) {{ u8 kept = {State}.kept.tiles[i]; if (kept != 0) {{ {place}{restoreCell} }} i += 1; }} "
            + $"{bounds}{(follows ? "" : "portable2d_world_show(); ")}}}");
        // Scene.Forget empties every byte and snapshots the active scene's live changes and taken collectibles with
        // Forgotten so the next request or store ignores them unless they change again.
        text.AppendLine(CultureInfo.InvariantCulture,
            $"void __rs_scene_Forget() {{ {State}.loaded = false; {{ u8 forget = 0; while (forget < {cells}) {{ {State}.kept.tiles[forget] = 0; forget += 1; }} }} {forgetSpawns}if (!portable2d_world_is_activating()) {{ {forgetBody}}} }}");
        // A save holds the memory after the game's value (save.rcs), so the memory is a struct's field, a storage the
        // cartridge RAM's hardware work copies whole. A store first records the active scene's remembered cells unless
        // a load just replaced the memory, leaving cells Scene.Forget marked as they are for the scene's next request.
        // A load turns any such cell of the saved memory back to 0 and sets loaded so the activation the game asks for
        // next skips recording the pre-load scene. Both are routines of the state's class, since Save.Store and
        // Save.Load reach each from the branch of either copy.
        var stored = $"if (!portable2d_world_is_activating() && !{State}.loaded) {{ {storeBody}}} ";
        var loaded =
            $"u8 cell = 0; while (cell < {cells}) {{ if (({State}.kept.tiles[cell] & {Forgotten}) != 0) {{ {State}.kept.tiles[cell] = 0; }} cell += 1; }} {State}.loaded = true; ";
        if (ownLoop)
            text.AppendLine(CultureInfo.InvariantCulture, $"bool __rs_scene_Advance() {{ bool committed = portable2d_world_advance_activation(); if (committed) {{ {Restore}(); }} return committed; }}");
        AddDocument(analysis, cells, spawnBytes, follows, stored, loaded, text.ToString());
        analysis.PublishStorage(PublishedName, Place, (linked, memory) => Published(
            linked, memory, [.. kept.SelectMany(scene => scene.Cells.Select(cell => (scene.Scene, cell)))], names));
        return $"{Restore}(); ";
    }

    /// <summary>The name under which the memory's cells are published for tools (SdkPluginLinkedOutput.LibraryStorage).</summary>
    public const string PublishedName = "Scene.Memory";

    // The memory's static field, as its document declares it in the library's namespace.
    private const string Place = "RetroSharp.Portable2D." + State + ".kept";

    // The change list Portable2D's targets publish (WorldTileChanges.PublishedName), whose tile numbers a cell's byte holds
    // plus 1.
    private const string TileChanges = "Scene.SetTile";

    /// <summary>
    /// The memory's cells as a tool reads them (#4307), published under <see cref="PublishedName"/>: a struct of one field
    /// per byte of the memory, in order, named by its index, each a <c>RememberedCell</c> of its <c>scene</c>, a constant
    /// of the scene's <c>SceneAsset</c> value whose enum member names it, its authored <c>column</c> and its <c>row</c>
    /// from the scene's first, constants, and <c>tile</c>, the byte, whose enum members name the tile each value shows:
    /// the tile a change holds, by its Tiled name, for its number plus 1, and the tile a kept collectible is collected
    /// into for <see cref="Collected"/> plus its kind's number. A byte of no member, 0 or one marked
    /// <see cref="Forgotten"/>, shows the cell's authored tile when the scene is activated again.
    /// </summary>
    private static SdkPluginLinkedStorage Published(
        SdkPluginLinkedOutput linked,
        SdkPluginLinkedStorage memory,
        IReadOnlyList<(SdkPluginSymbol Scene, Portable2DTiledCell Cell)> cells,
        List<string> kinds)
    {
        var bytes = memory.Field("tiles") ?? throw new SdkPluginContractException("The scenes' memory has no tiles.");
        var tiles = linked.LibraryStorage.TryGetValue(TileChanges, out var changes)
            ? changes.Field("changes")?.Element?.Field("tile")?.EnumMembers ?? []
            : [];
        var shown = tiles.Select(tile => new SdkPluginLinkedEnumMember(tile.Value + 1, tile.Name)).ToArray();
        SdkPluginLinkedStorage Constant(int value) => SdkPluginLinkedStorage.Constant("u16", value);
        var fields = cells.Select((entry, index) =>
        {
            var (scene, cell) = entry;
            var value = scene.Value as int? ?? throw new SdkPluginContractException($"SceneAsset '{scene.QualifiedName}' has no selector value.");
            IEnumerable<SdkPluginLinkedEnumMember> members = cell is { CollectedKind: { } kind, Collected: { } collected } && kinds.IndexOf(kind) is var number and >= 0
                ? [.. shown, new SdkPluginLinkedEnumMember(Collected + number, collected)]
                : shown;
            var tile = new SdkPluginLinkedStorage(
                SdkPluginLinkedStorageKind.Scalar,
                "u8",
                bytes.Region,
                checked((ushort)(bytes.Address!.Value + index)),
                1,
                wireType: "u8",
                enumMembers: [.. members]);
            return new SdkPluginLinkedField(index.ToString(CultureInfo.InvariantCulture), new SdkPluginLinkedStorage(
                SdkPluginLinkedStorageKind.Struct,
                "RememberedCell",
                bytes.Region,
                tile.Address,
                1,
                fields:
                [
                    new("scene", SdkPluginLinkedStorage.Constant("SceneAsset", value, [new SdkPluginLinkedEnumMember(value, scene.Name)])),
                    new("column", Constant(cell.Column)),
                    new("row", Constant(cell.Row)),
                    new("tile", tile),
                ]));
        }).ToArray();
        return new SdkPluginLinkedStorage(SdkPluginLinkedStorageKind.Struct, PublishedName, bytes.Region, bytes.Address, cells.Count, fields: fields);
    }

    // The memory document: its state, a byte for each remembered cell and a bit for each marked spawn, in a struct, a
    // storage the cartridge RAM's hardware work copies whole and the build report lists (StateType), then the routines,
    // then Save.Store's and Save.Load's points, which put the state after the game's value in the save. Stored and Loaded
    // are routines of the state's class, since Save.Store and Save.Load reach each from the branch of either copy.
    private static void AddDocument(SdkPluginProgramAnalysis analysis, int cells, int spawnBytes, bool follows, string stored, string loaded, string routines)
    {
        var fields = (cells == 0 ? "" : $"u8 tiles[{cells}]; ") + (spawnBytes == 0 ? "" : $"u8 spawns[{spawnBytes}]; ");
        var loadedField = cells == 0 ? "" : "static bool loaded; ";
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture,
            $"struct {StateType} {{ {fields}}} static class {State} {{ static {StateType} kept; {(follows ? "" : "static bool held; ")}{loadedField}static void Stored() {{ {stored}}} static void Loaded() {{ {loaded}}} }}");
        text.Append(routines);
        text.AppendLine(CultureInfo.InvariantCulture, $"u16 __rs_scene_SaveSize() {{ return {cells + spawnBytes}; }}");
        text.AppendLine(CultureInfo.InvariantCulture, $"void __rs_scene_SaveOut(u16 at) {{ {State}.Stored(); portable2d_battery_ram_out(at, {State}.kept); }}");
        text.AppendLine(CultureInfo.InvariantCulture, $"void __rs_scene_SaveIn(u16 at) {{ portable2d_battery_ram_in(at, ref {State}.kept); {State}.Loaded(); }}");
        analysis.AddSource("memory", text.ToString());
    }

    /// <summary>
    /// The enum members the program's Scene.Collect calls take as their kind, each read from the call's kind argument, or
    /// back through the parameters of the functions that pass it down to the calls that give them their argument; and
    /// where one is a constant that names no member, such as a literal, the first such argument. Any other kind the host
    /// refuses (Portable2DAnalysis), and so does a parameter its function changes, whatever this reads for it.
    /// </summary>
    private static (IReadOnlySet<SdkPluginSymbol> Members, SdkPluginSourceSpan? Unread) CollectedKinds(Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main)
    {
        var edges = walk.Edges(main);
        var collects = sdk.Find("Scene.Collect").ToHashSet();
        var members = new HashSet<SdkPluginSymbol>();
        SdkPluginSourceSpan? unread = null;

        foreach (var edge in edges.Where(edge => collects.Contains(edge.Callee.Function)))
            foreach (var resolved in walk.ResolveArguments(walk.Bound(edge.Call, edge.Callee.Function, edge.Callee.Function.Parameters[4]), edge.Caller, edges))
            {
                if (resolved.Symbol is { Kind: SdkPluginSymbolKind.EnumMember } member)
                    members.Add(member);
                else if (resolved.Constant is not null)
                    unread ??= resolved.Span;
            }

        return (members, unread);
    }

    // The shift from a world pixel to a tile column or row of tiles of `pixels`, a power of two the import checks.
    private static int Shift(int pixels) => int.Log2(pixels);
}
