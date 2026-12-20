namespace RetroSharp.GameBoy.Lowering;

using RetroSharp.Sdk;

/// <summary>
/// Inputs handed to <see cref="GameBoyMachineExtension.CreateBackgroundImage"/> while the Game Boy builds a program's
/// video: the object patterns the background shares the tile table with, whose tenant is the library's own and knows
/// the program it was made from.
/// </summary>
public sealed class GameBoyBackgroundSetup
{
    private readonly string baseDirectory;

    internal GameBoyBackgroundSetup(
        string baseDirectory,
        IGameBoyObjectPatterns objectPatterns,
        bool padsAnimatedTiles)
    {
        this.baseDirectory = baseDirectory;
        ObjectPatterns = objectPatterns;
        PadsAnimatedTiles = padsAnimatedTiles;
    }

    /// <summary>
    /// The file a path the program names resolves to, from the program's directory: the static setup resolves it here,
    /// without the frontend's call reader (StaticSetupArchitectureTests).
    /// </summary>
    public string PathOf(string path) => SdkHostPathResolver.Resolve(path, baseDirectory);

    /// <summary>
    /// The tenant of the object patterns of the same build, which the background's tiles place: their first tile
    /// follows the background's, and past the table's 256 tiles they split from it (<see cref="GameBoyObjectPatternWindow"/>).
    /// </summary>
    public IGameBoyObjectPatterns ObjectPatterns { get; }

    /// <summary>
    /// Whether animated tiles that would span background tiles 127 and 128 start at 128 instead, after blank tiles: a
    /// split background's 127 and 128 are not consecutive in video memory (#4485). Set on the Game Boy's second build,
    /// when the first split the background with one (<see cref="GameBoyBackgroundImage.AnimatedTileSpans"/>).
    /// </summary>
    public bool PadsAnimatedTiles { get; }
}
