namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>What the library's reader gives of a sprite's file (<c>SpriteArt.ReadForGame</c>).</summary>
internal sealed record Portable2DSprite(
    string File, int Width, int Height, int Frames,
    IReadOnlyList<Portable2DSpritePoint> Points, IReadOnlyList<Portable2DSpriteTag> Tags, IReadOnlyList<Portable2DSpriteOver> Overs);

internal sealed record Portable2DSpritePoint(string Name, int[] X, int[] Y, string? Problem);

internal sealed record Portable2DSpriteTag(string Name, int First, int Count);

internal sealed record Portable2DSpriteOver(string Over, string Under, IReadOnlyList<Portable2DSpritePoint> Points, string? Problem);

/// <summary>
/// The sprites of the program as the game analyzer reads them, each from its file for the console being built, and the
/// animations it plays over another (<see cref="Portable2DAnimationsOver"/>), whose frames follow the file's own in this order.
/// </summary>
internal sealed class Portable2DSprites(SdkPluginProgramAnalysis analysis)
{
    public const string SpriteType = "SpriteAsset";

    // The frame of a call is a byte.
    public const int MostFrames = 256;

    private readonly Dictionary<SdkPluginSymbol, Portable2DSprite?> read = [];

    public List<(SdkPluginSymbol Sprite, Portable2DSpriteOver Over)> Played { get; } = [];

    /// <summary>The file of a sprite, or null when the build refuses it at its declaration.</summary>
    public Portable2DSprite? Read(SdkPluginSymbol sprite) =>
        read.TryGetValue(sprite, out var file) ? file : read[sprite] = Portable2DReadings.Read<Portable2DSprite>(analysis, sprite);

    /// <summary>The points of a pair's frames that follow those of the sprite's own.</summary>
    public IEnumerable<Portable2DSpritePoint> PointsAfter(SdkPluginSymbol sprite, string point) =>
        Played.Where(pair => pair.Sprite == sprite).Select(pair => pair.Over.Points.Single(each => each.Name == point));

    /// <summary>The top-level variables of a type of the plugin's.</summary>
    public IEnumerable<SdkPluginSymbol> Declared(string type) =>
        analysis.View.Declarations.Where(symbol => symbol.Kind == SdkPluginSymbolKind.Global && symbol.Type?.Name == type);
}
