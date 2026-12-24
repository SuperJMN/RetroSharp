using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.GameBoy;

/// <summary>
/// The worst-case LR35902 T-cycles of each runtime multiply, divide and shift loop the Game Boy
/// emits. <c>GameBoyRuntimeArithmeticCostTests</c> measures every row on
/// <c>GameBoyTestCpu</c> with the operands that drive the longest path, and Architecture checks
/// that the language specification (§5) prints the same numbers.
/// </summary>
internal static class GameBoyRuntimeArithmeticCosts
{
    internal static RuntimeArithmeticCostTable Table { get; } = new(
        "t-cycles",
        new Dictionary<RuntimeArithmeticOperation, long>
        {
            [RuntimeArithmeticOperation.Multiply8] = 380,
            [RuntimeArithmeticOperation.UnsignedDivide8] = 520,
            [RuntimeArithmeticOperation.SignedDivide8] = 640,
            [RuntimeArithmeticOperation.Multiply16] = 1_032,
            [RuntimeArithmeticOperation.UnsignedDivide16] = 2_320,
            [RuntimeArithmeticOperation.SignedDivide16] = 2_490,
            [RuntimeArithmeticOperation.Shift8] = 288,
            [RuntimeArithmeticOperation.Shift16] = 650,
        });
}
