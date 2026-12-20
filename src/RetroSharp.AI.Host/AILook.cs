namespace RetroSharp.AI.Host;

/// <summary>
/// The picture a look asks for (<see cref="AIHostRuntime.LookAsync"/>): the whole screen at twice its size, a window of
/// 64 by 64 of the scene's pixels around a point at four times, or a close-up of 32 by 32 at eight times.
/// </summary>
public enum AILookForm
{
    Screen,
    Around,
    Closeup,
}

/// <summary>The point a window or a close-up is around: the hero, the companion, or a position of the hero's room.</summary>
public enum AILookCentre
{
    Hero,
    Companion,
    Position,
}

/// <summary>A look's form, and its point: the position (<see cref="X"/>, <see cref="Y"/>) when it is one.</summary>
public sealed record AILookRequest(AILookForm Form, AILookCentre Centre = AILookCentre.Hero, int X = 0, int Y = 0);

/// <summary>Where a look's picture comes from: the console's video memory, the screen as it shows it, or the scene's map drawn with its art.</summary>
public enum AILookSource
{
    Screen,
    Map,
}

/// <summary>
/// What a look got: <see cref="Picture"/>, the view in the form asked, or, when it is null, <see cref="Missing"/>, why
/// there is none; with a picture, where it comes from (<see cref="Source"/>) and the scene it shows (<see cref="Room"/>);
/// and its caption, what the host knows about it: <see cref="Hero"/>
/// and <see cref="Companion"/>, the live actors the game places (<see cref="Actors"/>), what lies in front of the hero
/// (<see cref="Ahead"/>: the map cell he faces, null when he faces no way or his room has no map or the cell is off it),
/// and the terrain in the picture with where it lies (<see cref="Terrain"/>, in the picture's pixels).
/// </summary>
public sealed record AILook(
    AILookForm Form,
    AIScreenView? Picture,
    string? Missing,
    AILookSource Source,
    string? Room,
    AILookActor Hero,
    AILookActor? Companion,
    IReadOnlyList<AILookPlaced> Actors,
    AILookAhead? Ahead,
    IReadOnlyList<TiledTerrainBox> Terrain);

/// <summary>
/// What lies in front of the hero (#4495): the map cell in front of his body along the way he faces, the one an
/// observation's <c>ahead</c> reads; its Tiled classes, as perception reads them (empty when none names it), and its box in
/// the picture's pixels, clipped to the picture (null when the picture does not show it): the pixels a question about
/// what is in front of him is about, named or not.
/// </summary>
public sealed record AILookAhead(IReadOnlyList<string> Classes, AILookBox? InPicture);

/// <summary>A box of a picture: its top-left pixel and its size, in the picture's pixels.</summary>
public readonly record struct AILookBox(int X, int Y, int Width, int Height);

/// <summary>
/// A live actor the game places (<see cref="AIPlacedActor"/>): the game's name for it, the resource that holds it and
/// its slot there (null for one outside an array), its position, where the game draws it, and the pixel of the picture
/// that position falls on, when it is in it.
/// </summary>
public sealed record AILookPlaced(string Name, string Resource, int? Slot, int X, int Y, (int X, int Y)? InPicture);

/// <summary>
/// Where a perceived actor stands: its position and its room's scene (null for a room of no scene), the way the hero
/// faces, by the label of the game's enum, and the pixel of the picture its position falls on, when it is in it.
/// </summary>
public sealed record AILookActor(int X, int Y, string? Room, string? Facing, (int X, int Y)? InPicture);
