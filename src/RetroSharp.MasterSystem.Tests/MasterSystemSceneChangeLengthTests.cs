namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A change of scene on the Master System (#3331): the cases every target shares come from
/// <see cref="SceneChangeLengthTests"/>.
/// </summary>
public sealed class MasterSystemSceneChangeLengthTests : SceneChangeLengthTests
{
    // A quarter of a second. The sample's changes take 6 frames into the hall, where the camera stays at its start, and
    // 10 into the field and the tower (9 on the Game Gear), wherever the player arrives: the activation's copy, the
    // commit, the follow's settle and the name table written once at the camera's place
    // (docs/SceneActivation.md, "Master System Runtime Adapter").
    internal const int QuarterOfASecond = 15;

    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    protected override int MaximumDarkFrames => QuarterOfASecond;

    internal override IReadOnlyList<int> ShownBackground(ProgramRun run) => MasterSystemUnderTest.MasterSystem.ShownBackground(run);
}

/// <summary>A change of scene on the Game Gear (#3331).</summary>
public sealed class GameGearSceneChangeLengthTests : SceneChangeLengthTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;

    protected override int MaximumDarkFrames => MasterSystemSceneChangeLengthTests.QuarterOfASecond;

    internal override IReadOnlyList<int> ShownBackground(ProgramRun run) => MasterSystemUnderTest.GameGear.ShownBackground(run);
}
