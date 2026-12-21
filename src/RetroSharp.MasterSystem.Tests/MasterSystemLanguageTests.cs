namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestSupport;
using Xunit;

// The Master System runs these shared language scenarios as they are; what its Z80 shows its own way
// (cycles, the bytes of its loops) stays beside them. Not yet run here: FixedUnionTests and
// ConstrainedGenericTests need the CPU work a build reports (CpuWorkUpper), which this backend does not
// give; InPlaceOperandTests and KinematicControllerTests use SDK calls this target does not take
// (a world that starts below the top row) or a fixture of their own.

public sealed class MasterSystemBoolHelperConditionTests : BoolHelperConditionTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemBoolValueTests : BoolValueTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    // Each statement costs a few instructions: XOR 1 negates a bool, a compare leaves the result in
    // carry for SBC A,A to turn into 0 or 1, two bools combine with the bitwise instruction alone, and
    // OR A or the bitwise result tests for zero. Each budget, in T-states and with the store that
    // closes the span, is today's cost plus less than the longer form would add: 7 for a value, where
    // a branch to materialize 0 or 1 adds 12 or more, and 2 for a zero test or a bitwise result,
    // where CP 0 for OR A or a test after it adds 3 or more.
    [Theory]
    [InlineData("r = !a;", "r=0", 60)]
    [InlineData("v = x < y;", "v=1", 85)]
    [InlineData("v = x >= 3;", "v=1", 68)]
    [InlineData("v = x > 3;", "v=0", 68)]
    [InlineData("v = x == 3;", "v=1", 75)]
    [InlineData("r = a & b;", "r=0", 69)]
    [InlineData("r = a | b;", "r=1", 69)]
    [InlineData("r = a ^ b;", "r=1", 69)]
    [InlineData("if (a) { v = 1; }", "v=1", 69)]
    [InlineData("if (a & b) { v = 1; }", "v=0", 66)]
    [InlineData("if ((x & 4) != 0) { v = 1; }", "v=0", 52)]
    public void Boolean_values_and_zero_tests_take_a_few_instructions(string statement, string expected, int budget)
    {
        var run = MasterSystemCodegenRun.Run(BoolValueCodegenProgram.Source(statement));

        run.AssertValues(expected);
        run.AssertSpanWithin(budget, statement);
    }
}

public sealed class MasterSystemConstantBranchPruningTests : ConstantBranchPruningTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemElementCallSelectionTests : ElementCallSelectionTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemElementReceiverCallTests : ElementReceiverCallTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemLanguageCoreTests : LanguageCoreTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemLanguageFunctionTests : LanguageFunctionTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>
/// Each Portable2D <c>Random</c> call stays within the per-call cost the SDK reference documents
/// for the Master System; <see cref="RandomTests"/> holds what every target draws.
/// </summary>
public sealed class MasterSystemRandomTests : RandomTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    [Fact]
    public void Each_call_stays_within_its_documented_cost()
    {
        var build = Target.Build(RandomCases.CostSource);
        var phase = (ushort)build.Variables.Single(variable => variable.Name == "phase").Address;
        var machine = new MasterSystemTestMachine(build.Rom);
        RunUntil(machine, phase, 1);
        var costs = new long[RandomCases.CostedOperations.Length];
        for (var i = 0; i < costs.Length; i++)
        {
            var start = machine.Debugger.GetState().Cycles;
            RunUntil(machine, phase, (byte)(i + 2));
            costs[i] = machine.Debugger.GetState().Cycles - start;
        }

        RandomCases.AssertWithinBudget(costs, RandomCases.MasterSystemBudget);
    }

    // The machine's own breakpoints and watchpoints also stop a run, so resume until the value lands.
    private static void RunUntil(MasterSystemTestMachine machine, ushort address, byte value)
    {
        for (var attempt = 0; attempt < 64 && machine.Peek(address) != value; attempt++)
        {
            machine.Debugger.RunUntilCondition($"[0x{address:X4}] == {value}");
        }

        Assert.Equal(value, machine.Peek(address));
    }
}

public sealed class MasterSystemRelationalConditionTests : RelationalConditionTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

/// <summary>
/// <see cref="RuntimeArithmeticTests"/> on the Master System, read from the Z80 division loops in the ROM.
/// </summary>
public sealed class MasterSystemRuntimeArithmeticTests : RuntimeArithmeticTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    // SLA E; RLA opens the byte division loop, PUSH AF; SLA E; RL D; RL L; RL H the word one.
    protected override int?[] ByteDivideLoop => [0xCB, 0x23, 0x17];

    protected override int?[] WordDivideLoop => [0xF5, 0xCB, 0x23, 0xCB, 0x12, 0xCB, 0x15, 0xCB, 0x14];
}

public sealed class MasterSystemRuntimeIndexedArrayTests : RuntimeIndexedArrayTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class GameGearRuntimeIndexedArrayTests : RuntimeIndexedArrayTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}

public sealed class MasterSystemRuntimeIndexedFieldTests : RuntimeIndexedFieldTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemSdkStorageIdentityTests : SdkStorageIdentityTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemSignedWordStateTests : SignedWordStateTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemStaticInterfaceTests : StaticInterfaceTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemTrivialAccessorCostTests : TrivialAccessorCostTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class GameGearTrivialAccessorCostTests : TrivialAccessorCostTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}

public sealed class MasterSystemWordAssignmentSelfReadTests : WordAssignmentSelfReadTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemWordHelperComparisonTests : WordHelperComparisonTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemWordScratchArithmeticTests : WordScratchArithmeticTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    // 16-bit word operations on the Z80 use direct 16-bit transfers/arithmetic and keep cast/bitwise
    // chains in DE without spilling to WordScratch. Each budget includes mark writes (20 T) and
    // headroom above today's count while still failing if the code falls back to byte-by-byte or WordScratch paths.
    [Theory]
    [InlineData("r = a + b;", "r=410", 110)]
    [InlineData("r = a - b;", "r=190", 118)]
    [InlineData("r = a + 2;", "r=302", 82)]
    [InlineData("r = a - 1;", "r=299", 80)]
    [InlineData("r = a + 100;", "r=400", 88)]
    [InlineData("r = a - 100;", "r=200", 88)]
    [InlineData("a += b; r = a;", "r=410", 140)]
    [InlineData("a -= b; r = a;", "r=190", 145)]
    [InlineData("a = b - a; r = a;", "r=65346", 145)]
    [InlineData("r = a;", "r=300", 64)]
    [InlineData("r = 0x1234;", "r=4660", 54)]
    [InlineData("if ((u16)(a - b) < 200) { f = 1; }", "f=1", 162)]
    [InlineData("if ((u16)(a - b) < 100) { f = 1; }", "f=0", 162)]
    [InlineData("f = (u8)((((a & 7) + 18) - 1) >> 3);", "f=2", 164)]
    [InlineData("r = a & 0xFFF8;", "r=296", 90)]
    [InlineData("r = a | 0x00FF;", "r=511", 88)]
    [InlineData("r = ((u16)hi << 8) + lo;", "r=1031", 150)]
    [InlineData("r = a + lo;", "r=307", 125)]
    [InlineData("r = a - lo;", "r=293", 125)]
    [InlineData("r = a + delta;", "r=295", 145)]
    [InlineData("r = a - delta;", "r=305", 145)]
    [InlineData("if (z == 0) { f += 1; } if (z == 0) { f += 1; }", "f=2", 188)]
    [InlineData("if (lo < 10) { f = lo + 1; }", "f=8", 88)]
    public void Word_operations_use_z80_16bit_paths_and_stay_within_budget(string statement, string expected, int budget)
    {
        var source = $$"""
            void Main() {
                u16 a = 300;
                u16 b = 110;
                u16 z = 0;
                u16 r = 0;
                u8 hi = 4;
                u8 lo = 7;
                i8 delta = -5;
                u8 f = 0;
                u8 mark = 0;
                u8 done = 0;
                mark = 1;
                {{statement}}
                mark = 2;
                done = 1;
            }
            """;
        var run = MasterSystemCodegenRun.Run(source);

        run.AssertValues(expected);
        run.AssertSpanWithin(budget, statement);
    }

    [Fact]
    public void Word_optimizations_preserve_live_hl_element_addresses_and_saved_c_in_indexed_stores()
    {
        const string source = """
            struct Point {
                i16 x;
                i16 y;
            }

            void Main() {
                Point pts[3];
                pts[0].x = 100;
                pts[0].y = 200;
                pts[1].x = 500;
                pts[1].y = 320;
                pts[2].x = 50;
                pts[2].y = 60;
                u8 bytes[3];
                bytes[0] = 10;
                bytes[1] = 20;
                bytes[2] = 90;
                i16 camX = 120;
                i16 camY = 50;
                i16 a = 300;
                i16 b = 110;
                i8 delta = -5;
                u8 i = 1;
                u8 j = 1;
                u8 done = 0;

                // Element address in HL must survive subtraction, copy, immediate store, and DE+2 for pts[i].y reuse.
                u8 mark = 0;
                mark = 1;
                i16 sx = (pts[i].x + 2) - camX;
                mark = 2;
                i16 copy = a;
                i16 imm = 0x1234;
                i16 sy = pts[i].y - camY;
                // Computed index leaves ElementAddresses.Hl null while HL holds the target pointer (liveHlStoreDepth).
                pts[i + j].x = a + b;
                pts[i + j].y = a - b;
                // PreservesHl is true here, so C holds bytes[i] across a BC word step and an i8 hoist (savedCDepth);
                // the shift stores below also exercise the word-width byte path with and without a saved C.
                bytes[i] += ((a + b) < 500 ? 3 : 7);
                bytes[i] -= ((a + delta) < 300 ? 4 : 9);
                bytes[2] += (u8)(a >> 3);
                u8 k = 2;
                bytes[k] -= (u8)((a & 0x00FF) >> 2);
                i16 outX = pts[2].x;
                i16 outY = pts[2].y;
                u8 outB1 = bytes[1];
                u8 outB2 = bytes[2];
                done = 1;
            }
            """;
        var run = MasterSystemCodegenRun.Run(source);

        // bytes[1]: 20 + 3 - 4 = 19; bytes[2]: 90 + (300 >> 3 = 37) - ((300 & 255 = 44) >> 2 = 11) = 116.
        run.AssertValues("sx=382 sy=270 copy=300 imm=4660 outX=410 outY=190 outB1=19 outB2=116");
        // Includes index computation (pts[i].x), INC DE x2, LoadBcAbsolute (20T vs 34T), direct store, and mark writes.
        run.AssertSpanWithin(178, "(pts[i].x + 2) - camX");
    }

    [Fact]
    public void Runtime_indexed_constant_steps_handle_carry_borrow_and_expression_values()
    {
        const string source = """
            struct Entry { u16 x; i16 y; u8 tag; }
            void Main()
            {
                Entry entries[2];
                entries[0].x = 0x00FF;
                entries[0].y = 0x0100;
                entries[0].tag = 40;
                entries[1].x = 0xFFFF;
                entries[1].y = 0x0000;
                entries[1].tag = 10;
                u8 bytes[2];
                bytes[0] = 5;
                bytes[1] = 200;
                u8 i = 0;
                u8 mark = 0;
                u8 done = 0;

                // Carry / borrow / wrap on runtime-indexed words and INC/DEC (HL) on runtime-indexed bytes.
                mark = 1;
                entries[i].x += 1;      // 0x00FF -> 0x0100 (carry)
                entries[i].y -= 1;      // 0x0100 -> 0x00FF (borrow)
                entries[i].tag += 1;    // 40 -> 41 (INC (HL))
                mark = 2;

                u16 x0a = entries[0].x; // 0x0100 (carry)
                i16 y0a = entries[0].y; // 0x00FF (borrow)
                entries[i].x += 1;      // 0x0101 (no carry)
                entries[i].y -= 1;      // 0x00FE (no borrow)
                entries[i].x += 16;     // 0x0111 (no carry)
                entries[i].x += 245;    // 0x0206 (carry)
                entries[i].y -= 16;     // 0x00EE (no borrow)
                entries[i].y -= 240;    // 0xFFFE (-2, borrow)
                entries[i].tag += 255;  // 40 (DEC (HL))
                entries[i].tag -= 255;  // 41 (INC (HL))
                u8 tagExpr = (entries[i].tag -= 1); // 40 via EmitAssignmentValueToA
                u8 byteExpr = (bytes[i] += 1);      // 6 via EmitAssignmentValueToA
                bytes[i] -= 1;                      // 5

                i = 1;
                u16 wExpr = (entries[i].x += 1);    // 0x0000 (wrap from 0xFFFF)
                entries[i].y -= 1;                  // -1 (wrap from 0x0000)

                u16 x0 = entries[0].x;
                i16 y0 = entries[0].y;
                u8 t0 = entries[0].tag;
                u8 b0 = bytes[0];
                u16 x1 = entries[1].x;
                i16 y1 = entries[1].y;
                done = 1;
            }
            """;
        var run = MasterSystemCodegenRun.Run(source);

        run.AssertValues("x0a=256 y0a=255 x0=518 y0=-2 t0=40 tagExpr=40 byteExpr=6 b0=5 wExpr=0 x1=0 y1=-1");
        // Fast INC/DEC (HL) + JR NZ/NC paths + element address reuse + mark writes.
        run.AssertSpanWithin(189, "runtime-indexed word/byte constant steps");
    }
}

public sealed class GameGearWordScratchArithmeticTests : WordScratchArithmeticTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}

public sealed class MasterSystemRefLocalTests : RefLocalTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemRefReturnTests : RefReturnTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class GameGearRefReturnTests : RefReturnTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}

public sealed class MasterSystemStaticFieldTests : StaticFieldTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class GameGearStaticFieldTests : StaticFieldTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}

public sealed class MasterSystemSetupCallPositionTests : SetupCallPositionTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class GameGearSetupCallPositionTests : SetupCallPositionTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}

public sealed class MasterSystemTextSinkTests : TextSinkTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemCompileTimeOperandTests : CompileTimeOperandTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class GameGearCompileTimeOperandTests : CompileTimeOperandTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
