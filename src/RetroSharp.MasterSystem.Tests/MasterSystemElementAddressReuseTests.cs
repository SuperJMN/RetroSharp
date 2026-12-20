namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// On the Master System and Game Gear the language core follows the array element address HL
/// holds and moves HL to the next access through the same index (#1166). Each
/// case runs a shape that reuses the address, or one where it must be computed again because the
/// index was written, a call ran, a loop came round, two paths joined or the index lives in an
/// array that a store may write, and checks the value the program computed. Since #1374 the
/// address also survives a push and pop around a right side, a <c>while</c> head whose condition
/// reads it and the end of an inline call, and a byte combined into a word field is widened in
/// registers; the cases cover each, and the jumps back that must compute the address again.
/// </summary>
public sealed class MasterSystemElementAddressReuseTests
{
    private const string Elements = """
                                    Walker walkers[3];
                                    walkers[0].x = 100;
                                    walkers[0].step = 9;
                                    walkers[0].y = 1;
                                    walkers[0].z = 3;
                                    walkers[1].x = 1000;
                                    walkers[1].step = -7;
                                    walkers[1].y = 40;
                                    walkers[1].z = 2;
                                    walkers[2].x = 300;
                                    walkers[2].step = 5;
                                    walkers[2].y = 7;
                                    walkers[2].z = 4;
                                    u8 values[3];
                                    u8 codes[3];
                                    u8 slots[2];
                                    Cursor cursor;
                                    u8 index = 1;
                                    u8 other = 2;
                                    """;

    public static TheoryData<string, int> Cases => new()
    {
        // Reuse within a statement, across statements, and by stores.
        { "u8 r = walkers[index].y + walkers[index].z;", 42 },
        { "u8 r = walkers[index].y; r = r + walkers[index].z;", 42 },
        { "walkers[index].y = 5; u8 r = walkers[index].y + walkers[index].z;", 7 },
        { "walkers[index].y += walkers[index].z; walkers[index].y -= 1; walkers[index].z ^= walkers[index].y; u8 r = walkers[index].z;", 43 },
        { "walkers[index].y |= 1; walkers[index].y &= 0x0F; u8 r = walkers[index].y;", 9 },
        { "walkers[index].y = other == 2 ? walkers[index].z : 9; u8 r = walkers[index].y;", 2 },

        // The index is written between accesses, directly, on one path, or by a call.
        { "u8 a = walkers[index].y + walkers[index].z; index = 2; u8 r = walkers[index].y + a;", 49 },
        { "u8 a = walkers[index].y + walkers[index].z; if (a > 10) { index = 0; } u8 r = walkers[index].z;", 3 },
        { "u8 a = walkers[index].y + walkers[index].z; if (a > 100) { index = 0; } u8 r = walkers[index].z;", 2 },
        { "if (walkers[index].y > 10) { index = 2; } u8 r = walkers[index].z + walkers[index].y;", 11 },
        { "cursor.at = 1; u8 a = walkers[cursor.at].y + walkers[cursor.at].z; cursor.Next(); u8 r = walkers[cursor.at].y + walkers[cursor.at].z;", 11 },

        // Loops come round with another index.
        { "u8 r = 0; for (u8 i = 0; i < 3; i++) { r = r + walkers[i].y + walkers[i].z; }", 57 },
        { "u8 a = walkers[index].y + walkers[index].z; u8 r = 0; u8 n = 0; while (n < 3) { r = r + walkers[index].z; index = n; n++; }", 7 },

        // An index held in an array element changes through a store into that array, so it is
        // never kept in IX.
        { "slots[0] = 1; u8 k = 0; u8 a = walkers[slots[0]].y + walkers[slots[0]].z; slots[k] = 2; u8 r = walkers[slots[0]].y + walkers[slots[0]].z;", 11 },

        // Conditions that stop early, and joins of paths.
        { "u8 r = 0; if (walkers[index].y == 40 && walkers[index].z == 2 && walkers[index].step == -7) { r = 1; }", 1 },
        { "u8 r = 0; if (walkers[index].y == 40 && walkers[index].z == 3 && walkers[index].step == -7) { r = 1; }", 0 },
        { "u8 r = 0; if (other == 2) { r = walkers[index].y; } else { r = walkers[index].z; } r = r + walkers[index].z;", 42 },

        // Another array through the same index, another index, and 16-bit fields.
        { "values[1] = 5; codes[1] = 6; u8 r = values[index] + codes[index];", 11 },
        { "walkers[index].y = walkers[other].z; u8 r = walkers[index].y + walkers[other].y;", 11 },
        { "u8 a = walkers[index].y + walkers[index].z; u8 b = walkers[other].z; walkers[index].z = walkers[other].y; u8 r = walkers[index].z;", 7 },
        { "u8 a = walkers[index].y + walkers[index].z; i16 r = walkers[index].x + walkers[index].step;", 993 },
        { "u8 a = walkers[index].y + walkers[index].z; walkers[index].x += 5; i16 r = walkers[index].x;", 1005 },
        { "i16 w = walkers[index].x; u8 r = walkers[index].y;", 40 },

        // #1374: the address waits on the stack while the right side reads another element.
        { "walkers[index].y += walkers[other].z; u8 r = walkers[index].y + walkers[index].z;", 46 },

        // #1374: a word field combined with a byte, widened in registers.
        { "walkers[index].x += walkers[index].step; i16 r = walkers[index].x;", 993 },
        { "walkers[index].x -= walkers[index].step; i16 r = walkers[index].x;", 1007 },
        { "walkers[index].x += walkers[other].step; i16 r = walkers[index].x + walkers[index].z;", 1007 },
        { "walkers[index].x = walkers[other].step; walkers[other].x -= walkers[index].step; i16 r = walkers[index].x + walkers[other].x;", 312 },
        { "walkers[index].x += other; i16 r = walkers[index].x;", 1002 },
        { "i8 d = -3; walkers[index].x += d; i16 r = walkers[index].x;", 997 },

        // #1374: a loop head that keeps the entry address, through jumps back that hold it, move to
        // it, follow a continue, or compute it again after the index or HL changed.
        { "u8 n = 0; u8 a = walkers[index].z; while (walkers[index].y < 45) { walkers[index].y += 2; n++; } u8 r = walkers[index].y + n;", 49 },
        { "u8 n = 0; u8 a = walkers[index].z; while (walkers[index].y < 50) { walkers[index].y += 2; n++; if (n < 3) { index = 1; continue; } walkers[index].z += 1; } u8 r = walkers[index].z + n;", 10 },
        { "u8 n = 0; u8 a = walkers[index].z; while (walkers[index].y < 45) { walkers[index].y += 4; index = 2; n++; } u8 r = walkers[index].y + n;", 58 },
        { "u8 n = 0; u8 a = walkers[index].z; while (walkers[index].y < 45) { walkers[index].y += 2; n += walkers[other].z; } u8 r = walkers[index].y + n;", 58 },
        { "u8 n = 0; u8 a = walkers[index].z; while (walkers[index].y < 44) { walkers[index].y += 2; while (walkers[index].z < 6) { walkers[index].z += 3; n++; } } u8 r = walkers[index].z + walkers[index].y + n;", 54 },
        { "u8 n = 0; u8 a = walkers[index].y; while (n < 3) { n++; } u8 r = walkers[index].z + n;", 5 },

        // #1374: an inline call no return statement leaves keeps the address past its end.
        { "cursor.at = 1; u8 a = walkers[index].y; cursor.Next(); u8 r = walkers[index].z + a + cursor.at;", 44 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_element_reached_through_an_index_has_the_value_the_program_computed(string statements, int expected)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(Source(statements, portable2D: false));

        Assert.Equal(expected, Run(compiled, "r"));
    }

    [Theory]
    [InlineData("u8 r = walkers[index].y + walkers[index].z;", 42)]
    [InlineData("walkers[index].y = 5; walkers[index].z = 221; u8 r = walkers[index].z - walkers[index].y;", 216)]
    [InlineData("walkers[index].x += walkers[index].step; i16 r = walkers[index].x;", 993)]
    [InlineData("u8 n = 0; u8 a = walkers[index].z; while (walkers[index].y < 45) { walkers[index].y += 2; n++; } u8 r = walkers[index].y + n;", 49)]
    public void The_game_gear_reaches_the_same_values(string statements, int expected)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(Source(statements, portable2D: false), profile: MasterSystemProfile.GameGear);

        Assert.Equal(expected, Run(compiled, "r", gameGear: true));
    }

    // A variable at $C0DD, whose address carries the IX prefix byte, as an operand of the stores.
    [Fact]
    public void An_operand_byte_221_or_an_address_at_c0dd_is_only_data()
    {
        // Arrays live in user-storage; pad user-locals with scalar words so v lands at $C0DD after cursor, index and other (3 bytes).
        var source = Source("walkers[index].y = 5; walkers[index].z = v; walkers[index].x = 221; u8 r = walkers[index].z + walkers[index].y;", portable2D: false, padding: 0xDD - 3);
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(source);

        Assert.Equal(0xC0DD, compiled.UserVariables.Single(variable => variable.Name == "v").Address);
        Assert.Equal(8, Run(compiled, "r"));
        Assert.Equal(221, Run(compiled, "walkers[1].x"));
    }

    [Fact]
    public void Two_accesses_through_one_index_load_the_index_once()
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(Source("u8 r = walkers[index].y + walkers[index].z;", portable2D: false));
        var index = compiled.UserVariables.Single(variable => variable.Name == "index").Address;

        // LD A,(index), only for the first access.
        Assert.Equal(1, CountSequence(compiled.Rom, [0x3A, (byte)index, (byte)(index >> 8)]));
    }

    [Theory]
    [InlineData(false, 22)]
    [InlineData(true, 12)]
    public void An_sdk_call_between_accesses_leaves_the_element_value_right(bool aHeld, int expected)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            Source("u8 a = walkers[index].y + walkers[index].z; u8 b = Input.IsDown(Button.A) ? 10 : 20; u8 r = walkers[index].z + b;", portable2D: true),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        Assert.Equal(expected, Run(compiled, "r", aHeld));
    }

    private static int Run(MasterSystemCompileResult compiled, string destination, bool aHeld = false, bool gameGear = false)
    {
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        if (aHeld)
        {
            // The pad calls the A button 2.
            machine.Held.Add("2");
        }

        machine.RunFrames(12);

        Assert.Equal(1, machine.Peek(variables["done"].Address));
        var address = variables[destination].Address;
        return machine.Peek(address) | (variables[destination].Size == 2 ? machine.Peek((ushort)(address + 1)) << 8 : 0);
    }

    private static string Source(string statements, bool portable2D, int padding = 0) => $$"""
        {{(portable2D ? "import RetroSharp.Portable2D;" : string.Empty)}}

        class Walker
        {
            i16 x;
            i8 step;
            u8 y;
            u8 z;
        }

        class Cursor
        {
            u8 at;

            void Next()
            {
                at = at + 1;
            }
        }

        void Main()
        {
            {{(portable2D ? "Video.Init();" : string.Empty)}}
            {{ScalarPadding(padding)}}
            {{Elements}}
            {{(padding > 0 ? "u8 v = 3;" : string.Empty)}}
            {{(portable2D ? "Input.Poll();" : string.Empty)}}
            {{statements}}
            u8 done = 1;
            while (true) { }
        }
        """;

    private static string ScalarPadding(int bytes) =>
        bytes <= 0
            ? string.Empty
            : string.Join(
                "\n            ",
                Enumerable.Range(0, bytes / 2).Select(index => $"u16 pad{index} = 0;")
                    .Concat(bytes % 2 == 1 ? ["u8 padOdd = 0;"] : []));
}
