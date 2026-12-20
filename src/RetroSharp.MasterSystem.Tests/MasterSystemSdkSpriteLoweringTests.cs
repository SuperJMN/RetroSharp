namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestSupport;

/// <summary>Sprite draws on the Master System: the cases every target shares come from <see cref="SdkSpriteLoweringTests"/>;
/// the Master System's own sprite rules stay in <see cref="MasterSystemSpriteDrawTests"/>.</summary>
public sealed class MasterSystemSdkSpriteLoweringTests : SdkSpriteLoweringTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>The same shared sprite draw cases on the Game Gear.</summary>
public sealed class GameGearSdkSpriteLoweringTests : SdkSpriteLoweringTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
