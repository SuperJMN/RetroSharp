using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

/// <summary>
/// The worst-case 6502 cycles of each runtime multiply, divide and shift loop the NES emits, at
/// any placement. <c>NesRuntimeArithmeticCostTests</c> measures every row on <c>NesTestCpu</c>
/// with the operands that drive the longest path, and Architecture checks that the language
/// specification (§5) prints the same numbers.
/// </summary>
internal static class NesRuntimeArithmeticCosts
{
    internal static RuntimeArithmeticCostTable Table { get; } = new(
        "cpu-cycles",
        new Dictionary<RuntimeArithmeticOperation, long>
        {
            [RuntimeArithmeticOperation.Multiply8] = 220,
            [RuntimeArithmeticOperation.UnsignedDivide8] = 290,
            [RuntimeArithmeticOperation.SignedDivide8] = 350,
            [RuntimeArithmeticOperation.Multiply16] = 870,
            [RuntimeArithmeticOperation.UnsignedDivide16] = 1_180,
            [RuntimeArithmeticOperation.SignedDivide16] = 1_250,
            [RuntimeArithmeticOperation.Shift8] = 190,
            [RuntimeArithmeticOperation.Shift16] = 440,
        });

    /// <summary>
    /// The most branches each loop can take in one run. A taken branch costs one more cycle when it
    /// crosses a page, and where the linker places a loop decides which branches do, so every price
    /// includes one cycle per branch: two per iteration for a multiply or divide step (its skip and
    /// its loop branch), one per iteration for a shift, and the sign and count checks around them.
    /// </summary>
    internal static IReadOnlyDictionary<RuntimeArithmeticOperation, long> TakenBranches { get; } =
        new Dictionary<RuntimeArithmeticOperation, long>
        {
            [RuntimeArithmeticOperation.Multiply8] = 16,
            [RuntimeArithmeticOperation.UnsignedDivide8] = 16,
            [RuntimeArithmeticOperation.SignedDivide8] = 19,
            [RuntimeArithmeticOperation.Multiply16] = 32,
            [RuntimeArithmeticOperation.UnsignedDivide16] = 32,
            [RuntimeArithmeticOperation.SignedDivide16] = 35,
            [RuntimeArithmeticOperation.Shift8] = 10,
            [RuntimeArithmeticOperation.Shift16] = 19,
        };
}
