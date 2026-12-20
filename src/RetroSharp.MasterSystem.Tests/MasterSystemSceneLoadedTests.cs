namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

/// <summary>ISceneLoaded on the Master System: the cases every target shares come from <see cref="SceneLoadedTests"/>.</summary>
public sealed class MasterSystemSceneLoadedTests : SceneLoadedTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>ISceneLoaded on the Game Gear: the cases every target shares come from <see cref="SceneLoadedTests"/>.</summary>
public sealed class GameGearSceneLoadedTests : SceneLoadedTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
