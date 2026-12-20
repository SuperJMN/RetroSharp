namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;

/// <summary>
/// <see cref="RuntimeArithmeticTests"/> on the NES, read from the NES division loops in the ROM.
/// </summary>
public sealed class NesRuntimeArithmeticTests : RuntimeArithmeticTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // ASL zp; ROL A; BCS opens the byte division loop, ASL zp; ROL zp; ROL zp; ROL zp; BCS the word one.
    protected override int?[] ByteDivideLoop => [0x06, null, 0x2A, 0xB0];

    protected override int?[] WordDivideLoop => [0x06, null, 0x26, null, 0x26, null, 0x26, null, 0xB0];
}
