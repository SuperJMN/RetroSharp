namespace RetroSharp.NES.Lowering;

using RetroSharp.Sdk;

/// <summary>
/// Inputs handed to <see cref="NesMachineExtension.CreateBackgroundImage"/> while the NES builds a program's video: the
/// object patterns the background's tiles and palettes are placed beside, whose tenant is the library's own and knows
/// the program it was made from, and the files the program names. The background's patterns take the room <see cref="NesBackgroundPatternTable"/> describes.
/// </summary>
public sealed class NesBackgroundSetup
{
    private readonly string baseDirectory;

    internal NesBackgroundSetup(string baseDirectory, INesObjectPatterns objectPatterns)
    {
        this.baseDirectory = baseDirectory;
        ObjectPatterns = objectPatterns;
    }

    /// <summary>
    /// The tenant of the object patterns of the same build: a program without scenes reads its background tiles from
    /// tile <see cref="NesBackgroundPatternTable.FirstTile"/> (<see cref="INesObjectPatterns.BackgroundTileCount"/>), and
    /// the object palettes it asks for are placed in palette RAM.
    /// </summary>
    public INesObjectPatterns ObjectPatterns { get; }

    /// <summary>
    /// The file a path the program names resolves to, from the program's directory: the static setup resolves it here,
    /// without the frontend's call reader (StaticSetupArchitectureTests).
    /// </summary>
    public string PathOf(string path) => SdkHostPathResolver.Resolve(path, baseDirectory);
}
