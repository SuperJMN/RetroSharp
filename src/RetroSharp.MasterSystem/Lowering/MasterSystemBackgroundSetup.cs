namespace RetroSharp.MasterSystem.Lowering;

using RetroSharp.Sdk;

/// <summary>
/// Inputs handed to <see cref="MasterSystemMachineExtension.CreateBackgroundImage"/> while the Master System or Game Gear
/// builds a program's video: the machine, the object patterns the background shares the sprite palette with, whose
/// tenant is the library's own and knows the program it was made from, and where the files the program names resolve
/// from. The background's own patterns start at <see cref="MasterSystemBackgroundImage.FirstTile"/>.
/// </summary>
public sealed class MasterSystemBackgroundSetup
{
    private readonly string? baseDirectory;

    internal MasterSystemBackgroundSetup(
        MasterSystemProfile profile,
        string? baseDirectory,
        IMasterSystemObjectPatterns objectPatterns)
    {
        Profile = profile;
        this.baseDirectory = baseDirectory;
        ObjectPatterns = objectPatterns;
    }

    /// <summary>The machine the background is for, the Master System or the Game Gear.</summary>
    public MasterSystemProfile Profile { get; }

    /// <summary>
    /// The tenant of the object patterns of the same build, placed by the setup before the scenes, whose tiles may show
    /// the sprite palette's free entries (#4157).
    /// </summary>
    public IMasterSystemObjectPatterns ObjectPatterns { get; }

    /// <summary>
    /// The file a path the program names resolves to, from the program's directory: the static setup resolves it here,
    /// without the frontend's call reader (StaticSetupArchitectureTests).
    /// </summary>
    public string PathOf(string path) => SdkHostPathResolver.Resolve(path, baseDirectory);
}
