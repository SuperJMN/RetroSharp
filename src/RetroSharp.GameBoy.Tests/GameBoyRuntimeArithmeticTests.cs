namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;

/// <summary>
/// <see cref="RuntimeArithmeticTests"/> on the Game Boy, read from the Game Boy division loops in the ROM.
/// </summary>
public sealed class GameBoyRuntimeArithmeticTests : RuntimeArithmeticTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    // SLA E; RLA opens the byte division loop, PUSH AF; SLA E; RL D; RL L; RL H the word one.
    protected override int?[] ByteDivideLoop => [0xCB, 0x23, 0x17];

    protected override int?[] WordDivideLoop => [0xF5, 0xCB, 0x23, 0xCB, 0x12, 0xCB, 0x15, 0xCB, 0x14];
}
