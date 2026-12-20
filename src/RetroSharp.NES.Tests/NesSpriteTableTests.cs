namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;

/// <summary>The PPU takes the first 8 sprites in OAM order that cover a line.</summary>
public sealed class NesSpriteTableTests : SpriteTableTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    protected override int LineLimit => 8;
}
