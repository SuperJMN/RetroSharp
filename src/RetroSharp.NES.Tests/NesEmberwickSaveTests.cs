namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;

/// <summary>Emberwick's save on the NES: the cases every target shares come from <see cref="EmberwickSaveTests"/>.</summary>
public sealed class NesEmberwickSaveTests : EmberwickSaveTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;
}
