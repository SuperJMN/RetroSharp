namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// The one-way platform sample on one target, the same on every target: the player jumps up through
/// the platform, lands on its top, walks off its edge and falls to the floor, without a gameplay reset.
/// Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class OneWayPlatformFunctionalAcceptanceTests
{
    private const int PositionTolerance = 8;
    private const int FloorY = 273;
    private const int PlatformY = 225;

    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void One_way_platform_passes_from_below_lands_on_top_then_falls_off_the_edge()
    {
        var sampleDirectory = TestRepository.Path("samples/oneway-platform");
        var build = Target.Build(File.ReadAllText(Path.Combine(sampleDirectory, "src", "main.rcs")), sampleDirectory);
        var variables = build.Variables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        AssertVariable(variables, "player.x", "i16", 2);
        AssertVariable(variables, "player.y", "i16", 2);
        AssertVariable(variables, "player.grounded", "bool", 1);
        AssertVariable(variables, "player.landingCount", "u8", 1);

        var run = Target.Run(build);
        var snapshots = new Dictionary<int, Snapshot>();
        for (var frame = 1; frame <= 360; frame++)
        {
            run.Held.Clear();
            if (frame is >= 91 and <= 130) run.Held.Add("a");
            if (frame is >= 171 and <= 320) run.Held.Add("right");
            run.RunFrames(frame);
            snapshots[frame] = new(
                run.Word("player.x"),
                run.Word("player.y"),
                run.Byte("player.grounded"),
                run.Byte("player.jumpCount"),
                run.Byte("player.landingCount"),
                run.Byte("player.gameplayResetCount"),
                run.Byte("player.supportProbeCount"),
                run.Byte("player.wallContactCount"));
        }

        // Grounded on the solid floor before the jump.
        Assert.Equal(1, snapshots[90].Grounded);
        Assert.InRange(snapshots[90].PlayerY, FloorY - PositionTolerance, FloorY + PositionTolerance);
        Assert.Equal(0, snapshots[90].JumpCount);
        Assert.Equal(0, snapshots[90].LandingCount);

        // Passes up through the one-way platform: the rising feet cross above the
        // platform top (world Y 256) without landing while ascending.
        var jumpArc = snapshots.Where(item => item.Key is >= 91 and <= 135).Select(item => item.Value).ToArray();
        Assert.Contains(jumpArc, snapshot => snapshot.Grounded == 0);
        Assert.True(
            jumpArc.Min(snapshot => snapshot.PlayerY) < PlatformY,
            "The jump never carried the feet above the one-way platform top.");

        // Lands on top of the platform when descending: grounded distinctly above
        // the floor, with exactly one jump-driven landing and no wall contact.
        Assert.Equal(1, snapshots[168].Grounded);
        Assert.InRange(snapshots[168].PlayerY, PlatformY - PositionTolerance, PlatformY + PositionTolerance);
        Assert.True(snapshots[168].PlayerY < FloorY - PositionTolerance, "Landed on the floor instead of the one-way platform.");
        Assert.Equal(1, snapshots[168].JumpCount);
        Assert.Equal(1, snapshots[168].LandingCount);
        Assert.Equal(0, snapshots[168].WallContactCount);

        // Walking off the platform edge drops support and the actor falls.
        Assert.Contains(
            snapshots.Where(item => item.Key is > 168 and <= 320),
            item => item.Value.Grounded == 0 && item.Value.PlayerY >= PlatformY + 24);

        // Falls to the solid floor below and stays grounded there, having advanced right.
        Assert.Equal(1, snapshots[320].Grounded);
        Assert.InRange(snapshots[320].PlayerY, FloorY - PositionTolerance, FloorY + PositionTolerance);
        Assert.True(snapshots[320].PlayerX > 150, "The actor did not walk right off the platform.");
        Assert.Equal(1, snapshots[320].JumpCount);

        // The one-way traversal never triggers a hazard/fall reset or a console reset, and always probes support.
        Assert.All(snapshots.Values, snapshot => Assert.Equal(0, snapshot.GameplayResetCount));
        Assert.Equal(0, run.Resets);
        Assert.True(snapshots[360].SupportProbeCount > 0);
    }

    private static void AssertVariable(IReadOnlyDictionary<string, CodegenVariable> variables, string name, string type, int size)
    {
        var variable = Assert.Contains(name, variables);
        Assert.Equal(type, variable.Type);
        Assert.Equal(size, variable.Size);
    }

    private sealed record Snapshot(
        int PlayerX,
        int PlayerY,
        int Grounded,
        int JumpCount,
        int LandingCount,
        int GameplayResetCount,
        int SupportProbeCount,
        int WallContactCount);
}
