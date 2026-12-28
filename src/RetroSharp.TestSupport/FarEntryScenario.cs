namespace RetroSharp.TestSupport;

using System.Text.RegularExpressions;

/// <summary>
/// An entry into a wide world under <c>Camera.Follow</c> (#1507, #1509): a game shows runner-lift's 320-column level
/// for a second, then a door puts its player at a column of the level and activates it again. The commit keeps the
/// display off until the camera is on the player, and the camera goes there without walking the whole way, so the
/// level shows again within <see cref="MaximumDarkFrames"/> of the request. The entries: <see cref="NearX"/>, which a
/// short walk from the level's start reaches; <see cref="PlayerX"/>, about 2,200 pixels in; and <see cref="EndX"/>,
/// past the last screen, where the camera stops at the level's end.
/// </summary>
internal static class FarEntryScenario
{
    /// <summary>The far entry.</summary>
    public const int PlayerX = 2300;

    /// <summary>An entry a screen or less from the level's start.</summary>
    public const int NearX = 150;

    /// <summary>An entry past the level's last screen.</summary>
    public const int EndX = 2550;

    /// <summary>
    /// The frames from the request to the level's first picture the change allows: two seconds at 60 frames
    /// a second (#1509). Walking to <see cref="PlayerX"/> took 277 frames on the Game Boy, 280 on the Master System,
    /// 286 on the Game Gear and 403 on the NES.
    /// </summary>
    public const int MaximumDarkFrames = 120;

    /// <summary>The game steps the player stands still once the level shows.</summary>
    public const int StandFrames = 30;

    /// <summary>The game steps the player then walks right, 2 pixels a step.</summary>
    public const int RightFrames = 40;

    /// <summary>The game steps the player then walks left, 2 pixels a step.</summary>
    public const int LeftFrames = 160;

    /// <summary>
    /// The program, its door putting the player at <paramref name="playerX"/>. Once the level shows, the player stands
    /// still for <see cref="StandFrames"/> steps, walks right for <see cref="RightFrames"/> and then left for
    /// <see cref="LeftFrames"/>, so the camera streams both ways from where it entered.
    /// </summary>
    public static string Source(int playerX) => SourceTemplate
        .Replace("player.x = 2300;", $"player.x = {playerX};", StringComparison.Ordinal)
        .Replace("StandFrames", StandFrames.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("RightFrames", RightFrames.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("LeftFrames", LeftFrames.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>
    /// The camera x that centres the player at <paramref name="playerX"/> on a screen <paramref name="screenWidth"/> pixels
    /// wide, within a level <paramref name="levelWidth"/> pixels wide.
    /// </summary>
    public static int CentredX(int playerX, int screenWidth, int levelWidth) =>
        Math.Clamp(playerX - screenWidth / 2, 0, levelWidth - screenWidth);

    private const string SourceTemplate = """
                                 import RetroSharp.Portable2D;

                                 SceneAsset Stage1 = Scene.Load("stage1.tmx");
                                 SceneAsset Stage2 = Scene.Load("stage2.tmx");

                                 struct Player : ICameraTarget
                                 {
                                     i16 x;
                                     i16 y;

                                     pure i16 X() => x;
                                     pure i16 Y() => y;
                                 }

                                 struct FarGame : IGame
                                 {
                                     Player player;
                                     u8 phase;
                                     u8 wait;

                                     void Start()
                                     {
                                         player.x = 16;
                                         player.y = 120;
                                         Scene.Activate(Stage2);
                                         Camera.Follow(player);
                                     }

                                     void Update()
                                     {
                                         if (phase == 0) { wait += 1; if (wait == 60) { phase = 1; player.x = 2300; Scene.Activate(Stage1); } return; }
                                         if (phase == 1) { phase = 2; wait = 0; return; }
                                         wait += 1;
                                         if (wait > StandFrames && wait <= StandFrames + RightFrames) { player.x += 2; }
                                         if (wait > StandFrames + RightFrames && wait <= StandFrames + RightFrames + LeftFrames) { player.x -= 2; }
                                     }

                                     void Draw()
                                     {
                                     }
                                 }

                                 void Main()
                                 {
                                     FarGame game;
                                     Game.Run(ref game);
                                 }
                                 """;

    /// <summary>
    /// runner-lift's level twice, as stage1.tmx and stage2.tmx, with still tiles: the Game Boy, the Master
    /// System and the Game Gear animate no tiles of more than one world. Returns the directory, which the
    /// caller deletes.
    /// </summary>
    public static string WriteStillWideWorlds()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-far-entry-").FullName;
        var maps = TestRepository.Path("benchmarks/runner-lift/assets/maps");
        File.Copy(Path.Combine(maps, "Part2_tiles.png"), Path.Combine(directory, "Part2_tiles.png"));
        File.WriteAllText(
            Path.Combine(directory, "Part2_still.tsx"),
            Regex.Replace(File.ReadAllText(Path.Combine(maps, "Part2.tsx")), "<animation>.*?</animation>", string.Empty, RegexOptions.Singleline));
        var level = File.ReadAllText(Path.Combine(maps, "Part2.tmx")).Replace("source=\"Part2.tsx\"", "source=\"Part2_still.tsx\"", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(directory, "stage1.tmx"), level);
        File.WriteAllText(Path.Combine(directory, "stage2.tmx"), level);
        return directory;
    }
}
