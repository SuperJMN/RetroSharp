namespace RetroSharp.AI.Measure;

using System.Text.Json;

/// <summary>
/// A game's scenes to measure, as its JSON file holds them: the question the player types unless a scene asks another,
/// the companion's tool that puts her at a place of a room (<c>room</c>, <c>targetX</c>, <c>targetY</c>), which
/// brings her behind the hero, in his room, at each scene; the fields held at a value while the hero stands at a
/// scene's place (his hearts whole, no hurt), the doors between rooms, of which a stage walks the fewest that lead to its
/// room, and the scenes in the order they are played.
/// </summary>
public sealed record SightScenes(
    string Question,
    string Teleport,
    IReadOnlyList<SightField> Hold,
    IReadOnlyList<SightDoor> Doors,
    IReadOnlyList<SightScene> Scenes)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static SightScenes Load(string path)
    {
        var scenes = JsonSerializer.Deserialize<SightScenes>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException($"{path}: no scenes.");
        if (scenes.Scenes is not { Count: > 0 } || string.IsNullOrWhiteSpace(scenes.Question) || string.IsNullOrWhiteSpace(scenes.Teleport))
        {
            throw new InvalidDataException($"{path}: a question, the companion's teleport tool and at least one scene are required.");
        }

        return scenes with { Hold = scenes.Hold ?? [], Doors = scenes.Doors ?? [] };
    }
}

/// <summary>A field of the game, by its path from an exposed resource (<c>player</c>, <c>body</c>, <c>hp</c>), and a value.</summary>
public sealed record SightField(IReadOnlyList<string> Field, int Value);

/// <summary>The measurement cannot go on: the game, its scenes or the runner did not do what a scene needs.</summary>
public sealed class MeasureException(string message) : Exception(message);

/// <summary>
/// A door from a room to another: the hero is put at (<paramref name="X"/>, <paramref name="Y"/>) and walks
/// <paramref name="Walk"/> (a facing's name, <c>Up</c>...) until he is in <paramref name="To"/>.
/// </summary>
public sealed record SightDoor(string From, string To, int X, int Y, string Walk);

/// <summary>
/// A place to ask about: the hero at (<paramref name="X"/>, <paramref name="Y"/>) of <paramref name="Room"/>, facing
/// <paramref name="Facing"/>; a <paramref name="Foe"/>, one of the game's placed actors, put in front of him; the
/// <paramref name="Question"/> typed, the file's when null; and the words, any of which a right answer holds.
/// </summary>
public sealed record SightScene(
    string Name,
    string Room,
    int X,
    int Y,
    string Facing,
    IReadOnlyList<string> Right,
    SightFoe? Foe = null,
    string? Question = null);

/// <summary>A placed actor of the game, by its name (<c>Bat</c>), put <paramref name="Ahead"/> pixels in front of the hero.</summary>
public sealed record SightFoe(string Name, int Ahead);
