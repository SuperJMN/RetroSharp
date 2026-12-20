namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using Xunit;

// A held element offset is loaded into X once for the accesses that follow it (#1277): the builder
// leaves out an LDX of the byte X already holds, and loads it again after anything that could
// change X or the byte or that another path could reach.
public sealed class NesXRegisterContentsTests
{
    private const byte Offset = 0x63;

    [Fact]
    public void Accesses_that_leave_x_alone_share_one_load()
    {
        var bytes = Emit(builder =>
        {
            builder.LoadXZeroPageUnlessHeld(Offset);
            builder.LoadAZeroPageX(0x3C);
            builder.CompareImmediate(3);
            builder.BranchRelative(0xF0, "elsewhere");
            builder.LoadXZeroPageUnlessHeld(Offset);
            builder.LoadAImmediate(0);
            builder.StoreAZeroPageX(0x42);
            builder.LoadXZeroPageUnlessHeld(Offset);
            builder.Label("elsewhere");
        });

        Assert.Equal(1, CountSequence(bytes, [0xA6, Offset]));
    }

    [Theory]
    [InlineData("label")]
    [InlineData("call")]
    [InlineData("x")]
    [InlineData("store")]
    [InlineData("increment")]
    [InlineData("pointer")]
    public void Anything_that_could_change_x_or_its_byte_loads_it_again(string between)
    {
        var bytes = Emit(builder =>
        {
            builder.LoadXZeroPageUnlessHeld(Offset);
            switch (between)
            {
                case "label":
                    builder.Label("join");
                    break;
                case "call":
                    builder.CallSubroutine("helper");
                    builder.Label("helper");
                    break;
                case "x":
                    builder.IncrementX();
                    break;
                case "store":
                    builder.StoreAZeroPage(Offset);
                    break;
                case "increment":
                    builder.IncrementZeroPage(Offset);
                    break;
                case "pointer":
                    builder.StoreAIndirectY(0x10);
                    break;
            }

            builder.LoadXZeroPageUnlessHeld(Offset);
        });

        Assert.Equal(2, CountSequence(bytes, [0xA6, Offset]));
    }

    private static byte[] Emit(Action<PrgBuilder> emit)
    {
        var builder = new PrgBuilder();
        emit(builder);
        return builder.Build();
    }
}
