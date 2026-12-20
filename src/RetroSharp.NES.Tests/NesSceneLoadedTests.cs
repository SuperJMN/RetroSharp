namespace RetroSharp.NES.Tests;

/// <summary>ISceneLoaded on the NES: the cases every target shares come from <see cref="SceneLoadedTests"/>.</summary>
public sealed class NesSceneLoadedTests : SceneLoadedTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
