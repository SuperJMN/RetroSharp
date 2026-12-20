namespace RetroSharp.TestSupport;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A scene narrower than the screen is centred (#3524), and the camera a game follows a target with holds it where it
/// starts on every target: each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class NarrowSceneFollowTests
{
    internal abstract ITargetUnderTest Target { get; }

    /// <summary>
    /// The background cells the target's centred start is a multiple of (<c>Target2DCapabilities.CentredStartCells</c>):
    /// 1, or 2 where the background's palettes cover 16-pixel cells.
    /// </summary>
    protected virtual int StartCells => 1;

    /// <summary>
    /// The centred start over a scene of <paramref name="columns"/> columns: the camera X that leaves half the columns
    /// the scene does not fill left of it, at the multiple of the target's cells nearest it, a tie going left.
    /// </summary>
    protected int Centred(int columns = CameraFollowFixture.NarrowColumns) =>
        -(((Target.ScreenWidth / 8) - columns + StartCells - 1) / (2 * StartCells) * StartCells) * 8;

    /// <summary>
    /// The follow holds the camera at the program's one narrow scene's centred start, however the target walks: over
    /// the 11-column scene, and over the 14-column one, whose free columns halve to an odd number on the widest screens,
    /// where a target that starts at an even column and a follow that asked for the odd one would never settle (#3666).
    /// </summary>
    [Theory]
    [InlineData("narrow.tmj", CameraFollowFixture.NarrowColumns)]
    [InlineData(CameraFollowFixture.OddScene, CameraFollowFixture.OddColumns)]
    public void A_followed_scene_narrower_than_the_screen_holds_the_camera_centred(string scene, int columns)
    {
        var run = Walk(activate: false, scene);
        Assert.Equal((Centred(columns), Centred(columns)), (run.Signed("game.startX"), run.Signed("game.walkedX")));
    }

    /// <summary>
    /// Over a narrow scene an activation brings, in a program with no scene wider than the widest screen, the follow
    /// holds the camera where the target starts it, however the target walks; the 32-column scene activated next takes
    /// the camera back within its bounds, to its last X with the target past its right end.
    /// </summary>
    [Fact]
    public void A_followed_activated_scene_narrower_than_the_screen_holds_the_camera_at_its_start()
    {
        var run = Walk(activate: true);
        Assert.Equal((Centred(), Centred()), (run.Signed("game.startX"), run.Signed("game.walkedX")));
        Assert.Equal(256 - Target.ScreenWidth, run.Signed("game.wideX"));
    }

    private protected ProgramRun Walk(bool activate, string scene = "narrow.tmj", string beside = "small.tmj", int enemyY = 8, bool declaredFirst = false)
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.NarrowSource(activate, scene, beside, enemyY, declaredFirst), fixture.DirectoryPath);
        run.RunUntil("game.done", 1);
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
        return run;
    }
}
