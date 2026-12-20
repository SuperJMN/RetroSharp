namespace RetroSharp.AI.Host;

using System.Globalization;

/// <summary>
/// What a player does to a game's RAM by the fields its manifest describes, as the measurement and the tests of the
/// samples do: puts the hero at a place, reads the hero's and companion's places and room, finds and puts the placed
/// actors live in his room, sets a field, steps toward a door, and finds the presses that type on AIDialogue's
/// keyboard.
/// </summary>
public sealed class GamePlayer(AIManifest manifest, Func<ushort, byte> read, Action<ushort, byte> write)
{
    /// <summary>AIDialogue's keyboard (<c>AIDialogue.Keys</c> in <c>sdk/RetroSharp.AI/src/dialogue.rcs</c>).</summary>
    public const string KeyboardKeys = "ABCDEFGHIJKLMNOPQRSTUVWXYZ.,!?' ";

    // Eight keys a row, four rows of keys, then the send row.
    private const int KeyColumns = 8;
    private const int KeyRows = 4;

    /// <summary>The room the hero is in, by its scene's name.</summary>
    public string Room
    {
        get
        {
            var value = Read(manifest.Perception!.Player.Room);
            return manifest.Assets.Scenes.FirstOrDefault(scene => scene.Value == value)?.Name ?? value.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The hero's place.</summary>
    public (int X, int Y) Hero => (Read(manifest.Perception!.Player.X), Read(manifest.Perception.Player.Y));

    /// <summary>The companion's place.</summary>
    public (int X, int Y) Companion => (Read(manifest.Perception!.Companion!.X), Read(manifest.Perception.Companion.Y));

    /// <summary>
    /// The buttons that type <paramref name="text"/> on AIDialogue's keyboard from the key at <paramref name="cursor"/>:
    /// down then right to each key, both wrapping (down over the rows of keys and the send row), and A.
    /// </summary>
    public static IEnumerable<string> KeyboardPresses((int Row, int Column) cursor, string text)
    {
        foreach (var character in text)
        {
            var key = KeyboardKeys.IndexOf(character, StringComparison.Ordinal);
            if (key < 0)
            {
                throw new ArgumentException($"The keyboard has no key '{character}': it types {KeyboardKeys.Trim()} and space.", nameof(text));
            }

            var (row, column) = (key / KeyColumns, key % KeyColumns);
            for (var i = 0; i < (row - cursor.Row + KeyRows + 1) % (KeyRows + 1); i++)
            {
                yield return "down";
            }

            for (var i = 0; i < (column - cursor.Column + KeyColumns) % KeyColumns; i++)
            {
                yield return "right";
            }

            yield return "a";
            cursor = (row, column);
        }
    }

    /// <summary>Puts the hero at a place of his room, facing a way (a name of the player's facing: Up, Down...).</summary>
    public void PlaceHero(int x, int y, string facing)
    {
        var player = manifest.Perception!.Player;
        Write(player.X, x);
        Write(player.Y, y);
        if (player.Facing is { } faced)
        {
            var codes = faced.Storage.EnumValues.Where(value => value.Value == facing).Select(value => (int?)value.Key).ToList();
            Write(faced.Storage, codes.SingleOrDefault()
                ?? throw new InvalidDataException($"The hero has no facing '{facing}': {string.Join(", ", faced.Storage.EnumValues.Values)}."));
        }
    }

    /// <summary>Sets the field at a path from a resource (player, body, hp).</summary>
    public void Set(IReadOnlyList<string> path, int value) => Write(Field(path), value);

    /// <summary>Each live slot of the placed actors: its live field set and its union in the actor's case.</summary>
    public IEnumerable<(AIPlacedActor Actor, int Slot)> LiveActors() =>
        from actor in manifest.Placed ?? []
        from slot in Enumerable.Range(0, actor.X.Length ?? 1)
        where Read(actor.Active, slot) != 0 && actor.When.All(each => Read(each.Tag, slot) == each.Value)
        select (actor, slot);

    /// <summary>A placed actor's place.</summary>
    public (int X, int Y) At(AIPlacedActor actor, int slot) => (Read(actor.X, slot), Read(actor.Y, slot));

    /// <summary>Puts a placed actor at a place.</summary>
    public void Put(AIPlacedActor actor, int slot, int x, int y)
    {
        Write(actor.X, x, slot);
        Write(actor.Y, y, slot);
    }

    /// <summary>
    /// The button that walks the hero a step toward a door at (<paramref name="doorX"/>, <paramref name="doorY"/>) and
    /// into it, <paramref name="direction"/> (up, down, left, right): along the door's side until he is in line with it,
    /// then through.
    /// </summary>
    public string DoorStep(int doorX, int doorY, string direction)
    {
        var (x, y) = Hero;
        return direction is "up" or "down"
            ? (x != doorX ? (x > doorX ? "left" : "right") : direction)
            : (y != doorY ? (y > doorY ? "up" : "down") : direction);
    }

    // The manifest's field at a path from a resource.
    private AIStorageNode Field(IReadOnlyList<string> path)
    {
        var node = (manifest.FindResource(path[0]) ?? throw new InvalidDataException($"The game exposes no '{path[0]}'.")).Storage;
        foreach (var name in path.Skip(1))
        {
            node = node.Fields.SingleOrDefault(field => field.Name == name)?.Storage
                ?? throw new InvalidDataException($"The game's {string.Join(", ", path)} does not exist.");
        }

        return node;
    }

    private int Read(AIStorageNode node, int slot = 0) =>
        checked((int)AIStorageCodec.ReadScalar(node, read, slot).RawValue);

    private void Write(AIStorageNode node, int value, int slot = 0) =>
        AIStorageCodec.WriteScalar(node, value, write, slot);
}
