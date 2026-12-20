namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

/// <summary>Screen.Play on the Master System: the cases every target shares come from <see cref="ScreenEffectTests"/>.</summary>
public sealed class MasterSystemScreenEffectTests : ScreenEffectTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>Screen.Play on the Game Gear, whose colors have 4-bit components.</summary>
public sealed class GameGearScreenEffectTests : ScreenEffectTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
