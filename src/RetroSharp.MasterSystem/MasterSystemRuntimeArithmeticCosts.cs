using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.MasterSystem;

/// <summary>
/// The worst-case Z80 T-states of each runtime multiply, divide and shift loop the Master System
/// (and the Game Gear) emits. <c>MasterSystemRuntimeArithmeticCostTests</c>
/// measures every row on <c>MasterSystemTestMachine</c> with the operands that drive the longest
/// path, and Architecture checks that the language specification (§5) prints the same numbers.
/// </summary>
internal static class MasterSystemRuntimeArithmeticCosts
{
    internal static RuntimeArithmeticCostTable Table { get; } = new(
        "t-states",
        new Dictionary<RuntimeArithmeticOperation, long>
        {
            [RuntimeArithmeticOperation.Multiply8] = 370,
            [RuntimeArithmeticOperation.UnsignedDivide8] = 490,
            [RuntimeArithmeticOperation.SignedDivide8] = 600,
            [RuntimeArithmeticOperation.Multiply16] = 1_090,
            [RuntimeArithmeticOperation.UnsignedDivide16] = 2_150,
            [RuntimeArithmeticOperation.SignedDivide16] = 2_300,
            [RuntimeArithmeticOperation.Shift8] = 280,
            [RuntimeArithmeticOperation.Shift16] = 630,
        });
}
