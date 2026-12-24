namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// A tile <c>SetTile</c> draws (#1502) as one world holds it: the name the game gives it, its global id in
/// the world's map, whose picture each target loads among the world's tiles (<see cref="WorldTileChanges.Pictures"/>),
/// and its flags byte (its collision flags, with its kind in the high bits when the game declares kinds).
/// </summary>
public sealed record WorldSetTile(string Name, uint Gid, WorldTileFlags Flags)
{
    /// <summary>
    /// For a tile of a kind the game collects (#3710), the number of the tile a changed cell that shows it shows once
    /// Scene.Collect takes it, the tile its Tiled <c>collected</c> property names; null for another tile.
    /// </summary>
    public int? Collected { get; init; }
}

/// <summary>A name the program's <c>SetTile</c> calls draw a tile by, and the argument that first writes it.</summary>
public sealed record WorldSetTileName(string Name, SourceSpan Use);

/// <summary>
/// The tiles one world can take from <c>SetTile</c> (#1502), the target-neutral table every target reads
/// them from. The game names each tile by the string property <c>name</c> of a tileset tile; the program numbers
/// the names it uses in the order its calls first name them, and <see cref="Tiles"/> holds, by that number, the
/// tile of this world with that name, or null when the world has none. A change covers one authored Tiled cell:
/// <see cref="CellWidth"/> by <see cref="CellHeight"/> 8x8 world cells.
/// </summary>
/// <remarks>
/// The game keeps its changes in a fixed list of <see cref="Capacity"/> entries, each the authored column, the
/// authored row and the tile's number, one byte each, after a byte that counts them. Activating a world empties
/// the list.
/// </remarks>
public sealed class WorldTileChanges
{
    /// <summary>The call the game changes tiles with, as diagnostics name it.</summary>
    public const string Call = "Scene.SetTile";

    /// <summary>The calls that share the NES animation buffer, as its capacity diagnostics name them.</summary>
    public const string RuntimeWrites = "Scene.Collect, " + Call + " or " + SdkRuntimeTilemapSets.Call;

    /// <summary>
    /// The refusal of a world, named <paramref name="world"/>, whose changed tiles a target cannot redraw, with the
    /// target's hardware <paramref name="reason"/>, a clause that goes on from the world's name, placed
    /// <paramref name="at"/> the author's call.
    /// </summary>
    public static CompilerDiagnosticException Undrawn(string world, string reason, SourceSpan at) =>
        Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget, $"{Call} changes tiles of {world}, {reason}.");

    /// <summary>
    /// The refusal of <paramref name="call"/> in a program that shows no world whose tiles it could read and change: a
    /// target's, for the calls that change tiles, placed <paramref name="at"/> the author's call, and the message of
    /// the one refusal of a Scene.Collect without a scene (<see cref="WorldlessRefusal"/>,
    /// <see cref="WorldCollectiblePlan.RequireScene"/>).
    /// </summary>
    public static CompilerDiagnosticException Worldless(string call, SourceSpan at) =>
        Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget, WorldlessRefusal(call));

    /// <summary>The message of <see cref="Worldless"/>.</summary>
    public static string WorldlessRefusal(string call) =>
        $"{call} changes the tiles of a scene, and the program shows none; load one from a Tiled map.";

    /// <summary>The changes a program keeps at once: the length of its change list.</summary>
    public const int Capacity = 25;

    /// <summary>The changes each step of a binary search of the list passes, from the longest: powers of two below its length.</summary>
    public static IEnumerable<int> SearchSteps => Enumerable.Range(0, int.Log2(Capacity - 1) + 1).Reverse().Select(bit => 1 << bit);

    /// <summary>The bytes of one change: the authored column, the authored row and the tile's number.</summary>
    public const int EntryBytes = 3;

    /// <summary>The RAM bytes of the change list: its count, then its entries.</summary>
    public const int StateBytes = 1 + Capacity * EntryBytes;

    /// <summary>The most tiles a program names in its SetTile calls.</summary>
    public const int MaxTiles = 32;

    /// <summary>
    /// The limit a capacity report shows for the tiles <see cref="Call"/> names, of at most <see cref="MaxTiles"/>, with
    /// the note a target writes from its figures: the change list's RAM from <paramref name="start"/> in a block of
    /// <paramref name="blockBytes"/>, what else that block holds (<paramref name="blockHolds"/>), a clause on what it
    /// shares (<paramref name="beside"/>).
    /// </summary>
    public static CapacityLimit Limit(int start, int blockBytes, string blockHolds, string beside) =>
        new(
            "tile-changes",
            "tiles",
            "tile",
            MaxTiles,
            $"tile-changes counts the tiles {Call} names, of at most {MaxTiles}. {Call} keeps at most " +
            $"{Capacity} changes, {StateBytes} bytes of RAM " +
            $"with their count, from ${start:X4} among {blockBytes} bytes {blockHolds}, {beside}. " +
            "With box queries the SDK keeps four pixel bounds in eight bytes of static storage. Box queries skip empty or distant lists, " +
            "then search by row and read the map between changed cells. " +
            $"A program that never calls {Call} has none of it.",
            $"Name fewer different tiles in the {Call} calls: the program keeps the flags of each tile it names, " +
            $"and each scene a picture of each, and names at most {MaxTiles}.");

    /// <summary>The Tiled property that gives a tile the name SetTile refers to.</summary>
    public const string NameProperty = TiledTileNames.NameProperty;

    /// <summary>
    /// The name under which a program that changes tiles publishes its change list for tools
    /// (<see cref="SdkPluginLinkedOutput.LibraryStorage"/>, #4280).
    /// </summary>
    public const string PublishedName = Call;

    /// <summary>
    /// The change list as a tool reads it, for a program whose SetTile calls use <paramref name="names"/>, published under
    /// <see cref="PublishedName"/>: <c>count</c>, the changes in use, and <c>changes</c>, the list's <see cref="Capacity"/>
    /// entries, each the changed cell's authored <c>column</c> and <c>row</c> and its <c>tile</c>, whose enum members
    /// name the tiles by their numbers, at <paramref name="listAddress"/> in <paramref name="region"/>. The changes are the
    /// active scene's (<see cref="WorldStatePublication"/>). Nothing for a program that changes no tile.
    /// </summary>
    public static IReadOnlyDictionary<string, SdkPluginLinkedStorage> Published(
        SdkPluginMemoryRegion region,
        ushort? listAddress,
        IReadOnlyList<WorldSetTileName> names)
    {
        if (names.Count == 0)
        {
            return new Dictionary<string, SdkPluginLinkedStorage>();
        }

        var address = listAddress ?? throw new InternalCompilerError("A program that changes tiles publishes its change list, whose RAM no target reserved.");

        SdkPluginLinkedStorage Byte(string type, int at, bool inList, IEnumerable<SdkPluginLinkedEnumMember>? members = null) => new(
            SdkPluginLinkedStorageKind.Scalar,
            type,
            region,
            checked((ushort)at),
            1,
            length: inList ? Capacity : null,
            stride: inList ? EntryBytes : null,
            wireType: "u8",
            enumMembers: members?.ToArray());

        var tiles = names.Select((name, number) => new SdkPluginLinkedEnumMember(number, name.Name));
        var entry = new SdkPluginLinkedStorage(
            SdkPluginLinkedStorageKind.Struct,
            "TileChange",
            region,
            checked((ushort)(address + 1)),
            EntryBytes,
            length: Capacity,
            stride: EntryBytes,
            fields:
            [
                new("column", Byte("u8", address + 1, inList: true)),
                new("row", Byte("u8", address + 2, inList: true)),
                new("tile", Byte("TileName", address + 3, inList: true, tiles)),
            ]);
        return new Dictionary<string, SdkPluginLinkedStorage>(StringComparer.Ordinal)
        {
            [PublishedName] = new(
                SdkPluginLinkedStorageKind.Struct,
                PublishedName,
                region,
                address,
                StateBytes,
                fields:
                [
                    new("count", Byte("u8", address, inList: false)),
                    new("changes", new SdkPluginLinkedStorage(
                        SdkPluginLinkedStorageKind.Array, "TileChange[]", region, entry.Address, Capacity * EntryBytes, length: Capacity, stride: EntryBytes, element: entry)),
                ]),
        };
    }

    private WorldTileChanges(int cellWidth, int cellHeight, int columns, int rows, IReadOnlyList<WorldSetTile?> tiles, string map, IReadOnlyList<(int Column, int Row)> remembered, SourceSpan sceneLayerAt)
    {
        Map = map;
        Remembered = remembered;
        SceneLayerAt = sceneLayerAt;
        CellWidth = cellWidth;
        CellHeight = cellHeight;
        Columns = columns;
        Rows = rows;
        Tiles = tiles;
    }

    /// <summary>8x8 world cells across one authored cell, a power of two.</summary>
    public int CellWidth { get; }

    /// <summary>8x8 world cells down one authored cell, a power of two.</summary>
    public int CellHeight { get; }

    /// <summary>Shift from a world cell column to its authored column.</summary>
    public int ShiftX => int.Log2(CellWidth);

    /// <summary>Shift from a world cell row to its authored row.</summary>
    public int ShiftY => int.Log2(CellHeight);

    /// <summary>Authored columns of the world.</summary>
    public int Columns { get; }

    /// <summary>Authored rows of the world.</summary>
    public int Rows { get; }

    /// <summary>The world's height in 8x8 tiles.</summary>
    public int Height => Rows * CellHeight;

    /// <summary>The file name of the world's Tiled map, as diagnostics name it.</summary>
    public string Map { get; }

    /// <summary>
    /// The world's remembered cells (#3329), whose tile its tileset marks 'remembered': authored columns and rows, which
    /// the program keeps as SetTile last left them and puts back into the change list when it activates the world.
    /// </summary>
    public IReadOnlyList<(int Column, int Row)> Remembered { get; }

    /// <summary>Where the map's scene layer lies, for an error about the remembered cells it places or about its size.</summary>
    public SourceSpan SceneLayerAt { get; }

    /// <summary>The world's tile of each name the program uses, by its number, or null when it has none.</summary>
    public IReadOnlyList<WorldSetTile?> Tiles { get; }

    /// <summary>Whether a tile of the world the program draws is of a kind the game collects, so a changed cell may be a collectible (#3710).</summary>
    public bool DrawsCollectibles => Tiles.Any(tile => tile?.Collected is not null);

    /// <summary>
    /// The tiles <paramref name="map"/> holds with the names the program's SetTile calls use
    /// (<paramref name="names"/>, in their numbering), or null when the program sets no tile or the world holds
    /// none of them. Each name is the <c>name</c> of at most one tile of the map's tilesets; the map need not place it. A
    /// tile of a kind the game collects (<paramref name="collectibleCodes"/>) names the tile a collected cell shows as a
    /// placed collectible does (<see cref="WorldCollectibles"/>), which <paramref name="names"/> holds
    /// (<see cref="WithCollectedTiles"/>). The cells must be a power of two of 8x8 cells each way, at most 255 authored
    /// cells each way.
    /// </summary>
    public static WorldTileChanges? Create(
        LogicalTiledMap map,
        string displayName,
        IReadOnlyList<WorldSetTileName> names,
        IReadOnlyList<string>? tileKinds,
        IReadOnlyCollection<int>? collectibleCodes = null)
    {
        if (names.Count == 0)
        {
            return null;
        }

        var geometry = map.Geometry;
        var tiles = new WorldSetTile?[names.Count];
        for (var index = 0; index < names.Count; index++)
        {
            var name = names[index].Name;
            if (Named(map, displayName, name) is not var (tileset, localId))
            {
                continue;
            }

            var where = $"Tiled map '{displayName}' tileset '{tileset.Name}' tile {localId} ('{name}')";
            var flags = tileset.FlagsForTile(localId);
            int? collected = null;
            if (tileset.KindForTile(localId) is { } kind && tileKinds is { Count: > 0 })
            {
                var code = Code(tileKinds, kind);
                if (collectibleCodes?.Contains(code) == true)
                {
                    // A changed cell that shows it is a collectible, which Scene.Collect changes into its replacement (#3710).
                    var replacement = WorldCollectibles.Kind(tileset, localId, code, kind, where, tileKinds).ReplacementGid;
                    var replacementName = tileset.TileNames[checked((int)(replacement - tileset.FirstGid))];
                    collected = names.Select(each => each.Name).ToList().IndexOf(replacementName) is var number and >= 0
                        ? number
                        : throw new InternalCompilerError($"The tile '{replacementName}' a collected '{name}' shows has no number; the names come from WithCollectedTiles.");
                }

                flags = WorldTileKinds.With(flags, code);
            }

            tiles[index] = new WorldSetTile(name, checked((uint)(tileset.FirstGid + localId)), flags) { Collected = collected };
        }

        if (tiles.All(tile => tile is null))
        {
            return null;
        }

        if (!IsChangeScale(geometry.TileScaleX) || !IsChangeScale(geometry.TileScaleY))
        {
            throw new InvalidOperationException(
                $"Tiled map '{displayName}' has tiles {Call} draws on {geometry.TileScaleX * 8}x{geometry.TileScaleY * 8} tiles; {Call} takes tiles of 8, 16 or 32 pixels each way.");
        }

        if (geometry.SourceWidth > 255 || geometry.WorldHeight > 255)
        {
            throw new InvalidOperationException(
                $"Tiled map '{displayName}' is {geometry.SourceWidth}x{geometry.WorldHeight} tiles; a scene whose tiles {Call} changes is at most 255 tiles each way.");
        }

        // A remembered cell's change goes back into the change list when the world is activated (#3329).
        var remembered = map.RememberedCells.Select(cell => (cell.Column, cell.Row)).ToArray();
        if (remembered.Length > Capacity)
        {
            throw Diagnostics.Error(map.WorldLayerAt, DiagnosticCodes.ResourceLimitExceeded,
                $"{Call} puts a scene's remembered cells back into its change list, which holds {Capacity} changes; Tiled map '{displayName}' marks {remembered.Length}; mark at most {Capacity} remembered cells in a scene.");
        }

        return new WorldTileChanges(geometry.TileScaleX, geometry.TileScaleY, geometry.SourceWidth, geometry.WorldHeight, tiles, displayName, remembered, map.WorldLayerAt);
    }

    /// <summary>
    /// The names the program's SetTile calls use (<paramref name="names"/>, in their numbering), then the name of each
    /// tile a cell they change shows once Scene.Collect takes it (#3710): the <c>collected</c> name of a tile of
    /// <paramref name="maps"/>, the program's scenes, with one of the names and of a kind the game collects
    /// (<paramref name="collectibleCodes"/>, codes in <paramref name="tileKinds"/>), which the names do not hold yet, in
    /// the order of the names, then of the scenes. No call writes such a number: a collected cell's change shows that
    /// tile by it, so each scene loads its picture as it loads the named tiles'. Stops the build when they pass
    /// <see cref="MaxTiles"/>, at the argument that names the tile whose replacement passes it.
    /// </summary>
    public static IReadOnlyList<WorldSetTileName> WithCollectedTiles(
        IReadOnlyList<WorldSetTileName> names,
        IEnumerable<LogicalTiledMap> maps,
        IReadOnlyList<string> tileKinds,
        IReadOnlyCollection<int> collectibleCodes)
    {
        if (names.Count == 0 || collectibleCodes.Count == 0)
        {
            return names;
        }

        var all = names.ToList();
        var scenes = maps.ToArray();
        // A replacement may itself be of a kind the game collects, so the names appended are walked too.
        for (var index = 0; index < all.Count; index++)
        {
            var name = all[index];
            var replacements = scenes
                .SelectMany(map => map.Tilesets)
                .SelectMany(tileset => tileset.TileNames
                    .Where(entry => string.Equals(entry.Value, name.Name, StringComparison.Ordinal)
                        && tileset.KindForTile(entry.Key) is { } kind
                        && collectibleCodes.Contains(Code(tileKinds, kind)))
                    .Select(entry => tileset.CollectedTiles.GetValueOrDefault(entry.Key)))
                .OfType<string>();
            foreach (var replacement in replacements)
            {
                if (all.All(each => !string.Equals(each.Name, replacement, StringComparison.Ordinal)))
                {
                    all.Add(new WorldSetTileName(replacement, name.Use));
                }
            }
        }

        if (all.Count > MaxTiles)
        {
            throw Diagnostics.Error(all[MaxTiles].Use, DiagnosticCodes.SdkArgumentOutOfRange,
                $"{Call} draws {names.Count} different tiles, and Scene.Collect turns those of a kind it collects into {DiagnosticText.Count(all.Count - names.Count, "tile")} more; a program names at most {MaxTiles}.");
        }

        return all;
    }

    /// <summary>
    /// The flags byte of each tile the program names, by its number, the same in every world that holds it:
    /// each target answers a changed cell's collision and kind from one table, whatever world is active. Stops
    /// the build on a name no world holds or whose tile collides or is of a kind differently in two worlds (at the
    /// argument that first writes it), and on worlds of different tile sizes (at the first SetTile call in
    /// <paramref name="operations"/>).
    /// </summary>
    public static IReadOnlyList<WorldTileFlags> ProgramFlags(
        IReadOnlyList<WorldSetTileName> names,
        IEnumerable<(string World, WorldTileChanges? Changes)> worlds,
        IEnumerable<SdkTileChangeOperation> operations)
    {
        var list = worlds.ToArray();
        var flags = new WorldTileFlags[names.Count];
        for (var index = 0; index < names.Count; index++)
        {
            var holders = list
                .Where(world => world.Changes?.Tiles[index] is not null)
                .Select(world => (world.World, Tile: world.Changes!.Tiles[index]!))
                .ToArray();
            if (holders.Length == 0)
            {
                throw Diagnostics.Error(names[index].Use, DiagnosticCodes.SdkArgumentOutOfRange,
                    $"{Call} draws the tile named '{names[index].Name}', and no tile of the program's scenes has that name; give the tile a string property '{NameProperty}' with the value '{names[index].Name}' in Tiled.");
            }

            var first = holders[0];
            if (holders.FirstOrDefault(holder => holder.Tile.Flags != first.Tile.Flags) is { Tile: not null } other)
            {
                throw Diagnostics.Error(
                    names[index].Use,
                    DiagnosticCodes.SdkOperationTarget,
                    $"{Call} draws the tile named '{names[index].Name}', which collides as {Describe(first.Tile.Flags)} in scene '{first.World}' and as {Describe(other.Tile.Flags)} in scene '{other.World}'; give the tile one collision and one kind in every scene.");
            }

            flags[index] = first.Tile.Flags;
        }

        var sizes = list.Where(world => world.Changes is not null).Select(world => (world.World, world.Changes!.CellWidth, world.Changes.CellHeight)).Distinct().ToArray();
        if (sizes.Select(size => (size.CellWidth, size.CellHeight)).Distinct().Count() > 1)
        {
            throw Diagnostics.Error(
                WorldRedrawTarget.SetTileCall(operations, names),
                DiagnosticCodes.SdkOperationTarget,
                $"{Call} changes the tiles of scenes of different tile sizes ({string.Join(", ", sizes.Select(size => $"'{size.World}' {size.CellWidth * 8}x{size.CellHeight * 8}"))}); give the scenes whose tiles it draws one tile size.");
        }

        return flags;
    }

    private static string Describe(WorldTileFlags flags)
    {
        var collision = (WorldTileFlags)((int)flags & ~WorldTileKinds.Mask);
        var kind = WorldTileKinds.CodeOf(flags);
        return kind == 0 ? $"{collision}" : $"{collision} with kind {kind}";
    }

    /// <summary>
    /// The gids of the tiles of <paramref name="map"/>, named <paramref name="displayName"/>, with the names the
    /// program's SetTile calls use (<paramref name="names"/>, none when it sets no tile): the tiles a target loads among
    /// the scene's beside those its map places, whose pictures <see cref="Pictures"/> then reads.
    /// </summary>
    public static IReadOnlyList<uint> Gids(LogicalTiledMap map, string displayName, IReadOnlyList<WorldSetTileName>? names) =>
        NamedTiles(map, displayName, names).Select(tile => tile.Gid).ToArray();

    /// <summary>
    /// The target's tiles that show each tile of <see cref="Gids"/>, one per 8x8 cell of the scene's tiles, row by row,
    /// which <paramref name="tilesFor"/> gives for a gid once the map's own tiles are loaded, or null when the target has
    /// no room left for it. Stops the build on a tile the target has no room for, which it names with the scene,
    /// <paramref name="displayName"/>, and <paramref name="room"/>, the target's background tiles.
    /// </summary>
    public static IReadOnlyDictionary<uint, IReadOnlyList<int>> Pictures(
        LogicalTiledMap map,
        string displayName,
        IReadOnlyList<WorldSetTileName>? names,
        string room,
        Func<uint, IReadOnlyList<int>?> tilesFor)
    {
        var pictures = new Dictionary<uint, IReadOnlyList<int>>();
        foreach (var (tileset, localId, gid, use) in NamedTiles(map, displayName, names))
        {
            pictures[gid] = tilesFor(gid) ?? throw NoRoomError(map, displayName, tileset, localId, room, use);
        }

        return pictures;
    }

    private static CompilerDiagnosticException NoRoomError(
        LogicalTiledMap map,
        string displayName,
        LogicalTileset tileset,
        int localId,
        string room,
        SourceSpan use)
    {
        var error = Diagnostics.Error(
            use,
            DiagnosticCodes.ResourceLimitExceeded,
            $"Scene '{displayName}' has no room for tile {localId} ('{tileset.TileNames[localId]}') of tileset '{tileset.Name}', which {Call} draws: with the tiles its map draws it passes {room}.");
        return map.WorldLayerAt.Document is null
            ? error
            : error.WithNotes([new DiagnosticNote(map.WorldLayerAt, $"scene '{displayName}' defined here")]);
    }

    /// <summary>
    /// For a build error on <paramref name="scenes"/> whose tiles together do not fit: the sentences that say which tiles
    /// SetTile draws in them, which load in each scene whose tilesets name them, and what to write instead; empty when
    /// it draws none.
    /// </summary>
    public static string Cost(IEnumerable<WorldTileChanges?> scenes) =>
        Cost(scenes.SelectMany(changes => changes?.Tiles.OfType<WorldSetTile>() ?? []).Select(tile => tile.Name));

    /// <summary>The sentences of <see cref="Cost(IEnumerable{WorldTileChanges?})"/> for the one scene <paramref name="map"/>.</summary>
    public static string Cost(LogicalTiledMap map, string displayName, IReadOnlyList<WorldSetTileName>? names) =>
        Cost(NamedTiles(map, displayName, names).Select(tile => tile.Tileset.TileNames[tile.LocalId]));

    private static string Cost(IEnumerable<string> tiles) =>
        tiles.Select(name => $"'{name}'").Distinct().ToArray() is { Length: > 0 } names
            ? $" Tiles {string.Join(", ", names)}, which {Call} draws, load in each scene whose tilesets name them, beside the tiles its map draws. Draw fewer tiles with {Call}, or draw the scenes with fewer tiles."
            : string.Empty;

    // The tiles of the map's tilesets with the names, in the names' order: one tile per name, and a tile has one name.
    private static IEnumerable<(LogicalTileset Tileset, int LocalId, uint Gid, SourceSpan Use)> NamedTiles(LogicalTiledMap map, string displayName, IReadOnlyList<WorldSetTileName>? names)
    {
        foreach (var name in names ?? [])
        {
            if (Named(map, displayName, name.Name) is var (tileset, localId))
            {
                yield return (tileset, localId, checked((uint)(tileset.FirstGid + localId)), name.Use);
            }
        }
    }

    // The one tile of the map's tilesets with the name, or null when none has it; stops the build on two.
    private static (LogicalTileset Tileset, int LocalId)? Named(LogicalTiledMap map, string displayName, string name)
    {
        var named = map.Tilesets
            .SelectMany(tileset => tileset.TileNames
                .Where(entry => string.Equals(entry.Value, name, StringComparison.Ordinal))
                .Select(entry => (Tileset: tileset, LocalId: entry.Key)))
            .ToArray();
        return named.Length switch
        {
            0 => null,
            1 => named[0],
            _ => throw new InvalidOperationException(
                $"Tiled map '{displayName}' names {string.Join(" and ", named.Select(tile => $"tile {tile.LocalId} of tileset '{tile.Tileset.Name}'"))} '{name}'; {Call} draws the one tile with that name, so give each tile a name of its own."),
        };
    }

    private static int Code(IReadOnlyList<string> tileKinds, string kind)
    {
        for (var code = 0; code < tileKinds.Count; code++)
        {
            if (string.Equals(tileKinds[code], kind, StringComparison.Ordinal))
            {
                return code;
            }
        }

        // The import that gives cells their kinds stops the build on an undeclared name.
        return 0;
    }

    private static bool IsChangeScale(int scale) => scale is 1 or 2 or 4;
}
